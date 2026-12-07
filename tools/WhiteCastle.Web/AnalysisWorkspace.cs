using System.Threading.Channels;

namespace WhiteCastle.Web;

sealed record SetupRequest(int Seed, int Hand);
sealed record ChoiceRequest(int Revision, string Id);
sealed record SearchRequest(int Revision, Guid Id, string OpponentStrategy = null, string OwnStrategy = null, int[] Path = null, TreeOptions Options = null);
sealed record ComparisonRequest(int Revision, Guid Id, string[] Actions, int Samples,
    string OpponentStrategy = null, string OwnStrategy = null, int[] Path = null, TreeOptions Options = null);
sealed record TerminalResult(string Id, long Samples, double? Own, double? Opponent, double? Margin,
    double? WinRate, double? MarginDeviation, double? MarginConfidence = null);
sealed record SearchVisit(string Id, long Visits);
sealed record AnalysisFrame(string Status = "running", long Iterations = 0, SearchVisit[] Actions = null,
    TerminalResult[] Comparison = null, string Error = null, TreeView Tree = null, long Completed = 0, long? Target = null);

sealed class AnalysisWorkspace(AiPreset preset, AnalysisConfigurations configurations)
{
    readonly object gate = new();
    Rules rules = PositionEditor.Generate(42, 1);
    int revision;
    int[] bridgeBeforePlacement;
    Guid searchId;
    CancellationTokenSource searchCancellation;
    AnalysisTree tree;
    DuelGoal treeOwn, treeOpponent;
    int treeRevision = -1;

    public PositionView View()
    {
        lock (gate) return PositionEditor.View(rules, revision, bridgeBeforePlacement);
    }

    public PositionView Setup(SetupRequest request)
    {
        lock (gate)
        {
            RequireIdle();
            rules = PositionEditor.Generate(request.Seed, request.Hand);
            bridgeBeforePlacement = null;
            tree = null;
            return PositionEditor.View(rules, ++revision, bridgeBeforePlacement);
        }
    }

    public PositionView ApplyEdits(PositionEdits edits)
    {
        lock (gate)
        {
            RequireIdle(edits.Revision);
            rules = PositionEditor.Apply(rules, edits);
            bridgeBeforePlacement = null;
            tree = null;
            return PositionEditor.View(rules, ++revision, bridgeBeforePlacement);
        }
    }

    public PositionView Choose(ChoiceRequest request)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            var previousBridge = rules.State.phase == Phase.Playing && !rules.State.placed
                ? rules.State.bridge.Select(die => die.id).ToArray() : null;
            rules.Apply(request.Id);
            tree = null;
            if (rules.State.phase != Phase.Playing || !rules.State.placed) bridgeBeforePlacement = null;
            else if (previousBridge != null) bridgeBeforePlacement = previousBridge;
            return PositionEditor.View(rules, ++revision, bridgeBeforePlacement);
        }
    }

    public ConfigurationInfo SaveConfiguration(SaveConfigurationRequest request)
    {
        if (request.Setup == null || request.Setup.Hand is < 0 or > 18)
            throw new ArgumentException("无效的局面手数。");
        State state;
        int[] bridgeLayout;
        lock (gate)
        {
            RequireIdle(request.Revision);
            var source = request.Edits == null ? rules : PositionEditor.Apply(rules, request.Edits);
            state = source.State.Copy();
            bridgeLayout = request.Edits == null ? bridgeBeforePlacement : null;
        }
        return configurations.Save(request.Name, state, bridgeLayout, request.Setup);
    }

    public LoadedConfiguration LoadConfiguration(LoadConfigurationRequest request)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            var saved = configurations.Load(request.Id);
            try
            {
                var restored = new Rules(saved.State, resume:false, simplifyActions:true);
                var view = PositionEditor.View(restored, revision + 1, saved.BridgeBeforePlacement);
                rules = restored;
                bridgeBeforePlacement = saved.BridgeBeforePlacement;
                revision++;
                tree = null;
                return new LoadedConfiguration(view, saved.Setup);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NullReferenceException or KeyNotFoundException)
            {
                throw new InvalidOperationException("配置中的局面无效。", error);
            }
        }
    }

    AnalysisTree GetTree(string own, string opponent)
    {
        var ownGoal = ParseGoal(own);
        var opponentGoal = ParseGoal(opponent);
        if (tree == null || treeRevision != revision || treeOwn != ownGoal || treeOpponent != opponentGoal)
        {
            tree = new AnalysisTree(rules.State, preset, ownGoal, opponentGoal);
            treeRevision = revision;
            treeOwn = ownGoal;
            treeOpponent = opponentGoal;
        }
        return tree;
    }

    public TreeView Inspect(TreeRequest request)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            return GetTree(request.OwnStrategy, request.OpponentStrategy).View(request.Path);
        }
    }

    static TreeOptions ValidateOptions(TreeOptions options)
    {
        options ??= new TreeOptions();
        if (options.MinimumSamples is < 1 or > 100000 || !(options.ExplorationRate >= 0 && options.ExplorationRate <= 1))
            throw new InvalidOperationException("最低采样次数须为 1–100000，强制探索比例须为 0–100%。");
        return options;
    }

    public ChannelReader<AnalysisFrame> Start(SearchRequest request, CancellationToken disconnected)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            var options = ValidateOptions(request.Options);
            var search = GetTree(request.OwnStrategy, request.OpponentStrategy);
            if (search.View(request.Path).Kind == "terminal")
                throw new InvalidOperationException("当前节点已到终局。");
            return StartJob(request.Id, disconnected, (report, token) =>
                search.Run(request.Path, options, null, 0, report, token));
        }
    }

    public ChannelReader<AnalysisFrame> StartComparison(ComparisonRequest request, CancellationToken disconnected)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            if (request.Samples < 1) throw new InvalidOperationException("每个动作至少模拟一次。");
            var options = ValidateOptions(request.Options);
            var search = GetTree(request.OwnStrategy, request.OpponentStrategy);
            var view = search.View(request.Path);
            var legal = view.Actions.Select(action => action.Id).ToHashSet(StringComparer.Ordinal);
            var actions = request.Actions;
            if (view.Kind != "decision" || actions == null || actions.Length == 0 || actions.Length > legal.Count ||
                actions.Distinct(StringComparer.Ordinal).Count() != actions.Length || !actions.All(legal.Contains))
                throw new InvalidOperationException("请选择当前决策节点的合法动作，每个动作只能选一次。");

            return StartJob(request.Id, disconnected, (report, token) =>
                search.Run(request.Path, options, actions, request.Samples, report, token));
        }
    }

    public void Stop(Guid id)
    {
        lock (gate)
            if (id == searchId) searchCancellation?.Cancel();
    }

    static DuelGoal ParseGoal(string value) => value switch
    {
        null or "normal" => DuelGoal.Normal,
        "lower-rival-score" => DuelGoal.LowerRivalScore,
        "raise-own-score" => DuelGoal.RaiseOwnScore,
        _ => throw new InvalidOperationException("请选择有效的策略。")
    };

    ChannelReader<AnalysisFrame> StartJob(Guid id, CancellationToken disconnected,
        Action<Action<AnalysisFrame>, CancellationToken> run)
    {
        var frames = Channel.CreateBounded<AnalysisFrame>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true
        });
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(disconnected);
        searchCancellation = cancellation;
        searchId = id;
        _ = Task.Run(() => RunJob(run, frames.Writer, cancellation));
        return frames.Reader;
    }

    void RunJob(Action<Action<AnalysisFrame>, CancellationToken> run, ChannelWriter<AnalysisFrame> writer,
        CancellationTokenSource cancellation)
    {
        var latest = new AnalysisFrame();
        try
        {
            run(frame =>
            {
                latest = frame;
                writer.TryWrite(latest);
            }, cancellation.Token);
            latest = latest with { Status = cancellation.IsCancellationRequested ? "stopped" : "complete" };
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            latest = latest with { Status = "stopped" };
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            latest = latest with { Status = "error", Error = "分析中断。详情见本机服务日志。" };
        }
        finally
        {
            lock (gate)
            {
                searchCancellation = null;
                cancellation.Dispose();
            }
            writer.TryWrite(latest);
            writer.TryComplete();
        }
    }

    void RequireIdle(int? expectedRevision = null)
    {
        if (searchCancellation != null) throw new InvalidOperationException("请先停止正在运行的分析。");
        if (expectedRevision.HasValue && expectedRevision.Value != revision)
            throw new InvalidOperationException("局面已在另一个页面修改，请刷新后重试。");
    }
}

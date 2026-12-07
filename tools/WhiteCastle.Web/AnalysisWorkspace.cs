using System.Threading.Channels;

namespace WhiteCastle.Web;

sealed record SetupRequest(int Seed, int Hand);
sealed record ChoiceRequest(int Revision, string Id);
sealed record SearchRequest(int Revision, Guid Id, string OpponentStrategy = null, string OwnStrategy = null);
sealed record SearchVisit(string Id, long Visits);
sealed record AnalysisFrame(string Status = "running", long Iterations = 0, SearchVisit[] Actions = null,
    TerminalResult[] Comparison = null, string Error = null);

sealed class AnalysisWorkspace(AiPreset preset, AnalysisConfigurations configurations)
{
    readonly object gate = new();
    Rules rules = PositionEditor.Generate(42, 1);
    int revision;
    int[] bridgeBeforePlacement;
    Guid searchId;
    CancellationTokenSource searchCancellation;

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
                return new LoadedConfiguration(view, saved.Setup);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NullReferenceException or KeyNotFoundException)
            {
                throw new InvalidOperationException("配置中的局面无效。", error);
            }
        }
    }

    public ChannelReader<AnalysisFrame> Start(SearchRequest request, CancellationToken disconnected)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            var actions = rules.Choices().Select(choice => choice.id).ToArray();
            if (actions.Length == 0) throw new InvalidOperationException("当前局面没有合法行动。");

            var ownGoal = ParseGoal(request.OwnStrategy);
            var opponentGoal = ParseGoal(request.OpponentStrategy);
            var search = CaptureSearch(ownGoal, opponentGoal);
            var comparison = new TerminalComparison(CaptureSearch(ownGoal, opponentGoal), actions);
            return StartJob(request.Id, disconnected, (report, token) =>
            {
                var results = comparison.View();
                search.AnalyzeWeakDuel(Random.Shared.Next(), (iterations, moves) =>
                {
                    try
                    {
                        if (!token.IsCancellationRequested)
                        {
                            comparison.Sample(token);
                            results = comparison.View();
                        }
                    }
                    finally
                    {
                        report(new AnalysisFrame(Iterations: iterations, Comparison: results,
                            Actions: moves.Select(move => new SearchVisit(move.Move.Id, move.Visits)).ToArray()));
                    }
                }, token);
            });
        }
    }

    public ChannelReader<AnalysisFrame> StartComparison(ComparisonRequest request, CancellationToken disconnected)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            if (request.Samples < 1) throw new InvalidOperationException("每个动作至少模拟一次。");
            var legal = rules.Choices().Select(choice => choice.id).ToHashSet(StringComparer.Ordinal);
            var actions = request.Actions;
            if (actions == null || actions.Length == 0 || actions.Length > legal.Count ||
                actions.Distinct(StringComparer.Ordinal).Count() != actions.Length || !actions.All(legal.Contains))
                throw new InvalidOperationException("请选择当前局面的合法动作，每个动作只能选一次。");

            var comparison = new TerminalComparison(CaptureSearch(ParseGoal(request.OwnStrategy), ParseGoal(request.OpponentStrategy)), actions);
            return StartJob(request.Id, disconnected, (report, token) =>
                comparison.Run(request.Samples,
                    results => report(new AnalysisFrame(Comparison: results)), token));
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

    CastleSearch CaptureSearch(DuelGoal ownGoal, DuelGoal opponentGoal)
    {
        var search = CastleSearch.ForAnalysis(preset, ownGoal, opponentGoal);
        search.Capture(rules.State);
        return search;
    }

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

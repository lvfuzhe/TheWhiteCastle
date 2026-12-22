using System.Threading.Channels;

namespace WhiteCastle.Web;

sealed record SetupRequest(int Seed, int Hand);
sealed record SearchRequest(int Revision, Guid Id, string OpponentStrategy = null, string OwnStrategy = null, int[] Path = null, TreeOptions Options = null);
sealed record ComparisonRequest(int Revision, Guid Id, string[] Actions, int Samples,
    string OpponentStrategy = null, string OwnStrategy = null, int[] Path = null, TreeOptions Options = null);
sealed record TerminalResult(string Id, long Samples, double? Own, double? Opponent, double? Margin,
    double? WinRate, double? MarginDeviation, double? MarginConfidence = null);
sealed record AnalysisFrame(string Status = "running", long Iterations = 0, string Error = null, TreeView Tree = null,
    long Completed = 0, long? Target = null);

sealed class AnalysisWorkspace(AiPreset preset, AnalysisConfigurations configurations, SearchArchives archives)
{
    readonly object gate = new();
    Rules rules = PositionEditor.Generate(42, 1);
    int revision;
    int[] bridgeBeforePlacement;
    Guid searchId;
    CancellationTokenSource searchCancellation;
    CastleAnalysisTree tree;
    DuelGoal treeOwn, treeOpponent;
    int treeRevision = -1;

    // Called under gate after a successful position change, while search is idle.
    void ReplacePositionTree(CastleAnalysisTree replacement)
    {
        bool hadTree = tree != null;
        tree = replacement;
        treeRevision = replacement == null ? -1 : revision;

        // Large searches can leave generations of nodes resident between positions.
        if (hadTree)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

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
            ReplacePositionTree(null);
            return PositionEditor.View(rules, ++revision, bridgeBeforePlacement);
        }
    }

    public PositionView PreviewStage(StagePreviewRequest request)
    {
        if (request.Edits == null || request.Stage == null) throw new ArgumentException("请选择局面阶段。");
        lock (gate)
        {
            RequireIdle(request.Edits.Revision);
            var (source, _) = PositionAt(request.Edits.Path);
            var preview = PositionEditor.Apply(source, request.Edits, request.Stage);
            return PositionEditor.View(preview, revision, null);
        }
    }

    public PositionView ApplyEdits(PositionEdits edits)
    {
        lock (gate)
        {
            RequireIdle(edits.Revision);
            var (source, _) = PositionAt(edits.Path);
            rules = PositionEditor.Apply(source, edits);
            bridgeBeforePlacement = null;
            ReplacePositionTree(null);
            return PositionEditor.View(rules, ++revision, bridgeBeforePlacement);
        }
    }

    public async Task<BgaImportResult> ImportBga(BgaImportRequest request, BgaLogin login, CancellationToken cancellation)
    {
        lock (gate) RequireIdle(request.Revision);
        string table = BgaClient.TableId(request.Url);
        int seed = (int)(long.Parse(table, System.Globalization.CultureInfo.InvariantCulture) % int.MaxValue);
        var imported = await login.Read(request, table, seed, cancellation);
        cancellation.ThrowIfCancellationRequested();
        lock (gate)
        {
            RequireIdle(request.Revision);
            var view = PositionEditor.View(imported, revision + 1, null);
            rules = imported;
            bridgeBeforePlacement = null;
            ReplacePositionTree(null);
            revision++;
            return new BgaImportResult(table, seed, view);
        }
    }

    (Rules Rules, int[] BridgeBeforePlacement) PositionAt(int[] path)
    {
        if (path is not { Length: > 0 }) return (rules, bridgeBeforePlacement);
        if (tree == null || treeRevision != revision)
            throw new InvalidOperationException("搜索路径已失效，请返回根节点。");
        var (snapshot, bridgeLayout) = tree.CopyPosition(path, bridgeBeforePlacement);
        // Public search omits hidden rolls. A saved position needs the remaining dice schedule to load.
        snapshot.upcomingDice = rules.State.upcomingDice.Skip(
            (snapshot.round - rules.State.round) * State.DicePerRound(2)).ToList();
        return (PositionEditor.Open(snapshot, rules.SimplifiesCourtierActions,
            rules.CollapsesEquivalentCourtierChoices, stopAtChance: true), bridgeLayout);
    }

    public ConfigurationInfo SaveConfiguration(SaveConfigurationRequest request)
    {
        if (request.Setup == null || request.Setup.Hand is < 0 or > 18)
            throw new ArgumentException("无效的局面手数。");
        Rules saved;
        int[] bridgeLayout;
        lock (gate)
        {
            RequireIdle(request.Revision);
            var (source, layout) = PositionAt(request.Path);
            saved = request.Edits == null ? source : PositionEditor.Apply(source, request.Edits);
            bridgeLayout = request.Edits == null ? layout : null;
        }
        return configurations.Save(request.Name, saved.State.Copy(), bridgeLayout,
            request.Setup with { Hand = PositionEditor.Hand(saved.State) },
            saved.SimplifiesCourtierActions, saved.CollapsesEquivalentCourtierChoices);
    }

    public LoadedConfiguration LoadConfiguration(LoadConfigurationRequest request)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            var saved = configurations.Load(request.Id);
            RequirePairedDraft(saved.State);
            try
            {
                var restored = PositionEditor.Open(saved.State, saved.SimplifyCourtierActions,
                    saved.CollapseEquivalentCourtierChoices, stopAtChance: true);
                var view = PositionEditor.View(restored, revision + 1, saved.BridgeBeforePlacement);
                rules = restored;
                bridgeBeforePlacement = saved.BridgeBeforePlacement;
                revision++;
                ReplacePositionTree(null);
                return new LoadedConfiguration(view, saved.Setup);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NullReferenceException or KeyNotFoundException)
            {
                throw new InvalidOperationException("配置中的局面无效。", error);
            }
        }
    }

    public SearchInfo SaveSearch(SaveSearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 64)
            throw new ArgumentException("请输入 1–64 个字符的搜索名称。");
        if (request.Setup == null) throw new ArgumentException("缺少搜索局面的设置。");
        var settings = ValidateSettings(request.Settings);
        SearchArchive archive;
        long samples;
        lock (gate)
        {
            RequireIdle(request.Revision);
            if (tree == null || treeRevision != revision || treeOwn != ParseGoal(settings.OwnStrategy) ||
                treeOpponent != ParseGoal(settings.OpponentStrategy))
                throw new InvalidOperationException("当前局面与策略还没有可保存的搜索结果。");
            var view = tree.View(request.Path);
            samples = view.RootSamples;
            if (samples == 0) throw new InvalidOperationException("至少完成一次终局模拟后才能保存搜索。");
            archive = new SearchArchive(rules.State.Copy(), bridgeBeforePlacement,
                request.Setup with { Hand = PositionEditor.Hand(rules.State) }, settings, view.Path, tree.CaptureCheckpoint());
        }
        return archives.Save(request.Name, samples, archive);
    }

    public LoadedSearch LoadSearch(LoadSearchRequest request)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            var saved = archives.Load(request.Id);
            RequirePairedDraft(saved.State);
            try
            {
                var settings = ValidateSettings(saved.Settings);
                var ownGoal = ParseGoal(settings.OwnStrategy);
                var opponentGoal = ParseGoal(settings.OpponentStrategy);
                var restored = PositionEditor.Open(saved.State, saved.Checkpoint.SimplifyCourtierActions,
                    saved.Checkpoint.CollapseEquivalentCourtierChoices, stopAtChance: true);
                var restoredTree = CastleAnalysisTree.Restore(restored.State, preset, ownGoal, opponentGoal, saved.Checkpoint);
                var view = restoredTree.View(saved.Path, options: settings.Options, revision: revision + 1,
                    rootBridgeBeforePlacement: saved.BridgeBeforePlacement);
                rules = restored;
                bridgeBeforePlacement = saved.BridgeBeforePlacement;
                revision++;
                ReplacePositionTree(restoredTree);
                treeOwn = ownGoal;
                treeOpponent = opponentGoal;
                return new LoadedSearch(view.Position, saved.Setup, settings, view);
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException or
                NullReferenceException or KeyNotFoundException or IndexOutOfRangeException)
            {
                throw new InvalidOperationException("搜索存档已损坏，或与当前规则不兼容。", error);
            }
        }
    }

    static void RequirePairedDraft(State state)
    {
        if (state is { phase: Phase.Draft, independentDraft: true })
            throw new InvalidOperationException("这份存档来自旧版 BGA 开局选牌导入，请重新导入盘面以恢复起始组合。");
    }

    static SearchSettings ValidateSettings(SearchSettings settings)
    {
        if (settings == null || settings.Samples < 1) throw new ArgumentException("每个动作至少模拟一次。");
        return settings with
        {
            OwnStrategy = settings.OwnStrategy ?? "normal",
            OpponentStrategy = settings.OpponentStrategy ?? "normal",
            Options = ValidateOptions(settings.Options)
        };
    }

    CastleAnalysisTree GetTree(string own, string opponent)
    {
        var ownGoal = ParseGoal(own);
        var opponentGoal = ParseGoal(opponent);
        if (tree == null || treeRevision != revision || treeOwn != ownGoal || treeOpponent != opponentGoal)
        {
            tree = new CastleAnalysisTree(rules.State, preset, ownGoal, opponentGoal,
                simplifyCourtierActions: rules.SimplifiesCourtierActions,
                collapseEquivalentCourtierChoices: rules.CollapsesEquivalentCourtierChoices);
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
            return GetTree(request.OwnStrategy, request.OpponentStrategy).View(request.Path, request.Fold,
                ValidateOptions(request.Options), revision, bridgeBeforePlacement);
        }
    }

    public TreeView SetRoundRoll(RoundRollRequest request)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            return GetTree(request.OwnStrategy, request.OpponentStrategy).SetRoundRoll(request.Path,
                request.Dice, revision, bridgeBeforePlacement, ValidateOptions(request.Options));
        }
    }

    public TreeView SetBranchClosed(TreeBranchRequest request)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            return GetTree(request.OwnStrategy, request.OpponentStrategy)
                .SetBranchClosed(request.Path, request.Id, request.Closed, ValidateOptions(request.Options),
                    request.CloseBelow, request.Below, revision, bridgeBeforePlacement);
        }
    }

    public TreeView SetPlacementFilter(PlacementFilterRequest request)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            return GetTree(request.OwnStrategy, request.OpponentStrategy).SetPlacementFilter(request.Path,
                request.Actions, ValidateOptions(request.Options), revision, bridgeBeforePlacement);
        }
    }

    static TreeOptions ValidateOptions(TreeOptions options)
    {
        options ??= new TreeOptions();
        if (options.MinimumSamples is < 1 or > 100000 || !(options.ExplorationRate >= 0 && options.ExplorationRate <= 1))
            throw new InvalidOperationException("最低采样次数须为 1–100000，强制探索比例须为 0–100%。");
        if (options.SubactionMinimumSamples is < 1 or > 100000 ||
            !(options.SubactionExplorationRate >= 0 && options.SubactionExplorationRate <= 1))
            throw new InvalidOperationException("子动作最低采样次数须为 1–100000，强制探索比例须为 0–100%。");
        if (options.ReplyReviewPercent is < 0 or > 100 || options.ReplyReviewSamples is < 1 or > 100000)
            throw new InvalidOperationException("应手复查比例须为 0–100%，每个应手的复查目标须为 1–100000。");
        return options;
    }

    public ChannelReader<AnalysisFrame> Start(SearchRequest request, CancellationToken disconnected)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            var options = ValidateOptions(request.Options);
            var search = GetTree(request.OwnStrategy, request.OpponentStrategy);
            var view = search.View(request.Path);
            if (view.PathClosed)
                throw new InvalidOperationException("请先重新开启路径上的动作分支。");
            if (view.PathFiltered)
                throw new InvalidOperationException("请将路径上的主行动加入筛选范围，或先清除该手的筛选。");
            if (view.Kind == "terminal")
                throw new InvalidOperationException("当前节点已到终局。");
            return StartJob(request.Id, disconnected, (report, token) =>
                search.Run(view.Path, options, null, 0, report, token));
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
            if (view.PathClosed)
                throw new InvalidOperationException("请先重新开启路径上的动作分支。");
            if (view.PathFiltered)
                throw new InvalidOperationException("请将路径上的主行动加入筛选范围，或先清除该手的筛选。");
            var open = view.Actions.Where(action => !action.Closed && !action.FilteredOut).Select(action => action.Id)
                .ToHashSet(StringComparer.Ordinal);
            var actions = request.Actions;
            if (view.Kind != "decision" || actions == null || actions.Length == 0 || actions.Length > open.Count ||
                actions.Distinct(StringComparer.Ordinal).Count() != actions.Length || !actions.All(open.Contains))
                throw new InvalidOperationException("请选择当前决策节点已开启的动作，每个动作只能选一次。");

            return StartJob(request.Id, disconnected, (report, token) =>
                search.Run(view.Path, options, actions, request.Samples, report, token));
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
        "win-rate" => DuelGoal.WinRate,
        _ => throw new InvalidOperationException("请选择有效的策略。")
    };

    ChannelReader<AnalysisFrame> StartJob(Guid id, CancellationToken disconnected,
        Func<Action<AnalysisFrame>, CancellationToken, AnalysisFrame> run)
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

    void RunJob(Func<Action<AnalysisFrame>, CancellationToken, AnalysisFrame> run, ChannelWriter<AnalysisFrame> writer,
        CancellationTokenSource cancellation)
    {
        var latest = new AnalysisFrame();
        try
        {
            latest = run(frame =>
            {
                latest = frame;
                writer.TryWrite(latest);
            }, cancellation.Token);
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

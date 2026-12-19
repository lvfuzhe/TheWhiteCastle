using System.Diagnostics;

namespace WhiteCastle.Web
{
    sealed record TreeRequest(int Revision, int[] Path, string OpponentStrategy = null, string OwnStrategy = null,
        bool Fold = false, TreeOptions Options = null);
    sealed record TreeBranchRequest(int Revision, int[] Path, string Id, bool Closed,
        string OpponentStrategy = null, string OwnStrategy = null, TreeOptions Options = null, bool CloseBelow = false,
        string[] Below = null);
    sealed record PlacementFilterRequest(int Revision, int[] Path, string[] Actions,
        string OpponentStrategy = null, string OwnStrategy = null, TreeOptions Options = null);
    sealed record TreeAction(int Link, string Id, string Label, string Asset, long Visits, long NaturalVisits,
        TerminalResult Result, bool Closed = false, BestReply Reply = null, bool ReducedExploration = false,
        bool LeadsToRoundRoll = false, bool FilteredOut = false);
    sealed record ReplyCoverage(int Covered, int Total, int Target, bool Conditional);
    sealed record BestReply(double? WinRate, double? Margin, bool Pending, int[] Path, string[] Moves, string OpponentMove, bool SampledOutcome,
        ReplyCoverage Coverage = null, bool StopsAtRoundRoll = false, double? UnexpandedRollWeight = null,
        double? EffectiveSamples = null, double? RefillMarginMin = null, double? RefillMarginMax = null);
    sealed record ExactEndgame(double WinRate, string Action);
    sealed record GardenSettlement(int Round, bool Complete, bool FromRoot, int BeforeMargin, int Own, int Opponent,
        int OwnCourtiers, int OpponentCourtiers);
    sealed record TreeColumnBranch(int Link, string Id, string Label, string Asset, long Visits, long NaturalVisits,
        bool Closed, bool FilteredOut);
    sealed record TreeColumnView(int[] Path, int Seat, string Kind, int Hand, bool RoundRoll, TreeColumnBranch[] Actions);
    sealed record TreeView(int[] Path, int[] ParentPath, string[] Breadcrumbs, int Seat, string Kind, int Hand,
        long RootSamples, long Samples, long OutgoingVisits, long NaturalVisits, TreeAction[] Actions,
        TerminalResult Result, bool PathClosed, int OwnSeat, BestReply Reply, ExactEndgame Exact, bool RoundRoll,
        int? RoundRollOutcomes, GardenSettlement Settlement, PositionView Position, string[] PlacementFilter,
        bool PathFiltered, bool CanFilterPlacements, TreeColumnView[] Ancestors, long BorrowedTurns, long VerifiedTurns);
}

namespace WhiteCastle
{
    using Web;

    internal sealed partial class CastleAnalysisTree
    {
        const int RoundRollPreviewLimit = 50;
        CastleSimulation settlementReplay;

        public CastleAnalysisTree(State state, AiPreset preset, DuelGoal ownGoal, DuelGoal opponentGoal,
            bool prepareRoot = true, bool prioritizeParallelIncome = true, bool simplifyCourtierActions = true,
            bool collapseEquivalentCourtierChoices = true)
            : this(state, preset, ownGoal, opponentGoal, (ulong)Random.Shared.NextInt64(),
                (ulong)Random.Shared.NextInt64(), prepareRoot: prepareRoot,
                actionLabel: PositionEditor.ActionLabel, chanceLabel: ChanceLabel,
                prioritizeParallelIncome: prioritizeParallelIncome, simplifyCourtierActions: simplifyCourtierActions,
                collapseEquivalentCardChoices: true,
                collapseEquivalentCourtierChoices: collapseEquivalentCourtierChoices, trackRefillMarginRange: true) { }

        static string ChanceLabel(State state, int room) => room < 0
            ? "新一轮骰点 · " + string.Join(" / ", state.bridge.GroupBy(die => die.color)
                .Select(group => string.Join(",", group.Select(die => die.value))))
            : "补牌 · 房间 " + (room + 1) + " · #" + state.rooms[room];

        public TreeView View(int[] path, bool fold = false, TreeOptions options = null,
            int? revision = null, int[] rootBridgeBeforePlacement = null)
        {
            var trail = new List<Step>();
            var node = Replay(path, trail);
            // Uncompressed archives can still contain single-action decision nodes.
            if (fold) node = FollowForced(node, trail, onlyLegal: true);
            return Describe(node, trail, options, revision, rootBridgeBeforePlacement);
        }

        public TreeView SetBranchClosed(int[] path, string id, bool closed, TreeOptions options,
            bool closeBelow = false, string[] below = null, int? revision = null, int[] rootBridgeBeforePlacement = null)
        {
            var trail = new List<Step>();
            var node = Replay(path, trail);
            if (node.Kind != "decision")
                throw new InvalidOperationException("只有决策节点可以关闭动作分支。");
            var edge = node.Edges.Find(candidate => candidate.Id == id);
            if (edge == null)
                throw new InvalidOperationException("找不到要修改的动作分支。");
            if (closeBelow)
            {
                if (!closed || edge.Closed)
                    throw new InvalidOperationException("请从开启的动作批量关闭下方分支。");
                Edge[] targets;
                if (below != null)
                {
                    var ids = below.ToHashSet(StringComparer.Ordinal);
                    targets = node.Edges.Where(candidate => ids.Contains(candidate.Id)).ToArray();
                    if (ids.Contains(id) || targets.Length != ids.Count)
                        throw new InvalidOperationException("动作分支已更新，请重新选择要关闭的范围。");
                }
                else
                {
                    targets = node.Edges.OrderByDescending(candidate =>
                            candidate.Target is { Estimate.Weight: > 0 } target ? target.Estimate.Margin : double.NegativeInfinity)
                        .SkipWhile(candidate => candidate != edge).Skip(1).ToArray();
                }
                bool changed = false;
                foreach (var candidate in targets)
                {
                    if (candidate.Closed) continue;
                    SetClosed(node, candidate, true);
                    changed = true;
                }
                if (changed) RefreshAncestors(new HashSet<Node> { node });
            }
            else if (edge.Closed != closed)
            {
                if (closed && node.Edges.All(candidate => candidate.Closed || candidate == edge))
                    throw new InvalidOperationException("至少保留一个开启的动作分支。");
                SetClosed(node, edge, closed);
                RefreshAncestors(new HashSet<Node> { node });
            }
            return Describe(node, trail, options, revision, rootBridgeBeforePlacement);
        }

        public TreeView SetPlacementFilter(int[] path, string[] actions, TreeOptions options,
            int revision, int[] rootBridgeBeforePlacement)
        {
            var trail = new List<Step>();
            var node = Replay(path, trail);
            if (!node.Placement)
                throw new InvalidOperationException("请在放骰主行动节点设置筛选。");
            if (actions == null || actions.Length > node.Edges.Count)
                throw new InvalidOperationException("请选择当前节点的主行动。");
            var selected = actions.ToHashSet(StringComparer.Ordinal);
            var placements = node.Edges.Where(edge => !edge.Closed && edge.Placement.HasValue && selected.Contains(edge.Id)).ToArray();
            if (placements.Length != actions.Length)
                throw new InvalidOperationException("请选择当前节点已开启的主行动，每个动作只能选一次。");
            var filter = placements.Length == 0 ? null : placements.Select(edge => edge.Placement.Value).ToHashSet();
            var scope = (node.Hand, node.Seat);
            ResetSurveys();
            if (filter == null) placementFilters.Remove(scope);
            else placementFilters[scope] = filter;

            var affected = new HashSet<Node>();
            foreach (var candidate in positions.Values)
            {
                if (!candidate.Placement || !candidate.Prepared || (candidate.Hand, candidate.Seat) != scope) continue;
                candidate.PlacementFilter = filter;
                candidate.UpdatePlacementFilter();
                affected.Add(candidate);
            }
            RefreshAncestors(affected);
            return Describe(node, trail, options, revision, rootBridgeBeforePlacement);
        }

        internal (State State, int[] BridgeBeforePlacement) CopyPosition(int[] path, int[] rootBridgeBeforePlacement)
        {
            var trail = new List<Step>();
            Replay(path, trail);
            return (simulation.State.Copy(), BridgeBeforePlacement(trail, rootBridgeBeforePlacement));
        }

        int[] BridgeBeforePlacement(List<Step> trail, int[] rootBridgeBeforePlacement)
        {
            var board = simulation.State;
            if (board.phase != Phase.Playing || !board.placed) return null;
            // During settlement keep the unplayed dice in the same bridge slots as before the placement.
            for (int step = trail.Count - 1; step >= 0; step--)
            {
                var edge = trail[step].Edge;
                if (edge.ForcedMoves != null)
                    for (int i = edge.ForcedMoves.Length - 1; i >= 0; i--)
                        if (edge.ForcedMoves[i].Is("place")) return WithPlacedDie(edge.ForcedMoves[i].First);
                if (edge.Move.Is("place")) return WithPlacedDie(edge.Move.First);
            }
            return rootBridgeBeforePlacement;

            int[] WithPlacedDie(int id) => board.bridge.Select(die => die.id).Append(id).ToArray();
        }

        TreeView Describe(Node node, List<Step> trail, TreeOptions options, int? revision = null,
            int[] rootBridgeBeforePlacement = null)
        {
            var path = trail.Select(step => step.Edge.Link).ToArray();
            int parentLength = Math.Max(0, path.Length - 1);
            while (parentLength > 0 && trail[parentLength].Node.Kind == "decision" &&
                trail[parentLength].Node.Edges.Count == 1)
                parentLength--;
            int minimum = options == null ? 0 : MinimumFor(node, options);
            bool maximize = node.Seat == ownSeat;
            bool reduce = options != null && ReducesExploration(node, options);
            double bound = reduce ? CompetitiveBound(node.Edges.Where(node.Allows), minimum, maximize) : 0;
            var solved = GetSolvedEndgame(node);
            var exact = solved == null ? null : new ExactEndgame(solved.WinRate, solved.Moves.Length == 0 ? null :
                node.Edges.Find(edge => edge.Move.Equals(solved.Moves[0]))?.Label);
            var visibleEdges = VisibleEdges(node);
            int? roundRollOutcomes = node.RoundRoll ? visibleEdges.Count() : null;
            if (roundRollOutcomes > RoundRollPreviewLimit)
                visibleEdges = visibleEdges.OrderByDescending(edge => edge.RoundDice != null)
                    .ThenByDescending(edge => edge.NaturalVisits).Take(RoundRollPreviewLimit);
            return new TreeView(path, path[..parentLength],
                trail.Select(step => step.Edge.LineLabel).ToArray(), node.Seat, node.Kind, node.Hand,
                root.Samples, node.Samples, node.Edges.Where(node.Allows).Sum(edge => edge.Visits),
                node.Edges.Sum(edge => edge.NaturalVisits),
                visibleEdges
                    .Select(edge => new TreeAction(edge.Link, edge.Id, edge.LineLabel, edge.Asset, edge.Visits,
                        edge.NaturalVisits, Result(edge), edge.Closed,
                        options == null ? null : DescribeReply(edge.Target, options, edge, node),
                        reduce && node.Allows(edge) && IsBehind(edge, minimum, maximize, bound),
                        edge.Target?.RoundRoll == true, !edge.Closed && !node.Allows(edge))).ToArray(),
                ViewStats(node.Estimate, "node", node.Samples), trail.Any(step => step.Edge.Closed), ownSeat,
                options == null ? null : DescribeReply(node, options), exact, node.RoundRoll, roundRollOutcomes,
                DescribeGardenSettlement(node, trail), revision.HasValue ? PositionEditor.View(simulation.State,
                    revision.Value, BridgeBeforePlacement(trail, rootBridgeBeforePlacement)) : null,
                node.PlacementFilter == null ? null : node.Edges.Where(node.MatchesFilter).Select(edge => edge.Id).ToArray(),
                trail.Any(step => !step.Edge.Closed && !step.Node.Allows(step.Edge)), node.Placement,
                revision.HasValue ? DescribeAncestors(path, trail) : null, borrowedTurns, verifiedTurns);
        }

        static IEnumerable<Edge> VisibleEdges(Node node) => node.Edges.Where(edge =>
            node.Kind != "chance" || edge.NaturalVisits > 0 || edge.RoundDice != null);

        static TreeColumnView[] DescribeAncestors(int[] path, List<Step> trail)
        {
            var columns = new List<TreeColumnView>(trail.Count);
            for (int depth = 0; depth < trail.Count; depth++)
            {
                var step = trail[depth];
                var node = step.Node;
                if (depth > 0 && node.Kind == "decision" && node.Edges.Count == 1) continue;
                var edges = VisibleEdges(node);
                if (node.RoundRoll)
                    edges = edges.OrderByDescending(edge => edge == step.Edge)
                        .ThenByDescending(edge => edge.RoundDice != null).ThenByDescending(edge => edge.NaturalVisits)
                        .Take(RoundRollPreviewLimit);
                columns.Add(new TreeColumnView(path[..depth], node.Seat, node.Kind, node.Hand, node.RoundRoll,
                    edges.Select(edge => new TreeColumnBranch(edge.Link, edge.Id, edge.LineLabel, edge.Asset,
                        edge.Visits, edge.NaturalVisits, edge.Closed, !edge.Closed && !node.Allows(edge))).ToArray()));
            }
            return columns.ToArray();
        }

        GardenSettlement DescribeGardenSettlement(Node node, List<Step> trail)
        {
            var board = simulation.State;
            if (board.phase != Phase.RoundEnd) return null;
            int round = board.round;
            bool fromRoot = rootState.State.phase == Phase.RoundEnd && rootState.State.round == round;
            var start = fromRoot ? rootState : ReplayGardenSettlementStart(round, trail);
            if (start == null) return null;

            start.Score(ownSeat, score);
            int beforeOwn = score.total;
            start.Score(1 - ownSeat, score);
            int beforeMargin = beforeOwn - score.total;
            simulation.Score(ownSeat, score);
            int own = score.total;
            simulation.Score(1 - ownSeat, score);
            return new GardenSettlement(round, node.RoundRoll, fromRoot, beforeMargin, own, score.total,
                CountAdvancedCourtiers(start.State.players[ownSeat], board.players[ownSeat]),
                CountAdvancedCourtiers(start.State.players[1 - ownSeat], board.players[1 - ownSeat]));
        }

        CastleSimulation ReplayGardenSettlementStart(int round, List<Step> trail)
        {
            settlementReplay ??= new CastleSimulation(2, preset, simplifyActions: true, combineCardRewards: true,
                useSeatPolicy: false, simplifyCourtierActions: simplifyCourtierActions,
                collapseEquivalentCourtierChoices: collapseEquivalentCourtierChoices);
            settlementReplay.CopyFrom(rootState);
            bool AtStart() => settlementReplay.State.phase == Phase.RoundEnd && settlementReplay.State.round == round;
            // Compacted edges can include both the last turn's confirmation and the first garden activation.
            foreach (var step in trail)
            {
                if (step.Node.Kind == "chance") ReplayChance(settlementReplay, step.Edge);
                else settlementReplay.Apply(step.Edge.Move);
                if (AtStart()) return settlementReplay;
                if (step.Edge.ForcedMoves == null) continue;
                foreach (var move in step.Edge.ForcedMoves)
                {
                    settlementReplay.Apply(move);
                    if (AtStart()) return settlementReplay;
                }
            }
            return null;
        }

        static int CountAdvancedCourtiers(Player before, Player after)
        {
            int count = 0;
            for (int piece = 0; piece < before.courtiers.Length; piece++)
                if (after.courtiers[piece] > before.courtiers[piece]) count++;
            return count;
        }

        static TerminalResult Result(Edge edge) => edge.Target == null
            ? new(edge.Id, 0, null, null, null, null, null)
            : ViewStats(edge.Target.Estimate, edge.Id, edge.Target.Samples);

        AnalysisFrame Frame(int[] path, TreeOptions options, long completed, long? target)
            => new(Iterations: root.Samples, Tree: View(path, options: options), Completed: completed, Target: target);

        // The web workspace retains the entire tree between requests. Leave room for
        // the browser, temporary simulations and a second copy during save/restore.
        static readonly long SearchMemoryLimit = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4;

        static bool SearchMemoryLimitReached()
        {
            var info = GC.GetGCMemoryInfo();
            return SearchMemoryLimit > 0 && info.HeapSizeBytes - info.FragmentedBytes >= SearchMemoryLimit;
        }

        public AnalysisFrame Run(int[] path, TreeOptions options, string[] actions, int samples,
            Action<AnalysisFrame> report, CancellationToken cancellation)
        {
            path ??= Array.Empty<int>();
            var trail = new List<Step>();
            var focus = Replay(path, trail);
            Edge[] selected = actions == null ? null : actions.Select(id => focus.Edges.Single(edge => edge.Id == id)).ToArray();
            var batch = selected == null ? null : new Sample[selected.Length];
            var opening = selected == null ? OpeningChoices(focus) : Array.Empty<Edge>();
            long completed = 0;
            long? target = selected == null ? null : (long)samples * selected.Length;
            long nextReport = 0;
            int reviewCredit = 0;
            bool reviewChallenger = false;
            var budget = new SearchBudget();
            AnalysisFrame MemoryStop() => Frame(path, options, completed, target) with
            {
                Status = "memory-limit", MemoryLimitMiB = SearchMemoryLimit / (1024 * 1024)
            };
            try
            {
                if (SearchMemoryLimitReached())
                {
                    // The last GC may still count a discarded tree. Recheck once
                    // on restart, never force a collection in the sampling loop.
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                    if (SearchMemoryLimitReached()) return MemoryStop();
                }
                if (selected == null) ProveEndgame(focus, long.MaxValue, cancellation);
                while (!target.HasValue || completed < target.Value)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (TrySampleOpeningBatch(path, focus, options, opening, int.MaxValue, long.MaxValue, cancellation))
                        completed += opening.Length;
                    else
                    {
                        if (selected == null)
                        {
                            Commit(AutomaticSample(path, focus, options, ref budget, cancellation));
                            completed++;
                        }
                        else
                        {
                            int seed = NextTrial(options, ref reviewCredit, ref reviewChallenger, out bool reviewReplies);
                            // Commit an entire paired batch so a stopped comparison keeps equal additions.
                            for (int i = 0; i < selected.Length; i++)
                                batch[i] = TakeSample(path, options, seed, selected[i], cancellation, reviewReplies);
                            foreach (var sample in batch) Commit(sample);
                            completed += selected.Length;
                        }
                    }
                    if (completed == target || focus.Kind == "terminal") break;
                    if (Stopwatch.GetTimestamp() < nextReport) continue;
                    if (SearchMemoryLimitReached()) return MemoryStop();
                    report(Frame(path, options, completed, target));
                    nextReport = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            // Only publish the final frame after the workspace is available for navigation.
            return Frame(path, options, completed, target) with
            {
                Status = cancellation.IsCancellationRequested ? "stopped" : "complete"
            };
        }

        BestReply DescribeReply(Node node, TreeOptions options, Edge action = null, Node parent = null)
        {
            if (action?.Closed == true) return null;
            if (node == null || action?.Visits == 0) return new(null, null, true, [], [], null, false);
            var estimate = parent?.Kind == "decision" && action != null ? DecisionReply(parent, action) : node.Reply;
            long coverage = action == null ? estimate.Coverage : Coverage(action);
            double samples = action == null ? estimate.Samples : ReplySamples(parent, action);
            bool exactTerminal = estimate.Coverage == long.MaxValue;
            bool rollWeighted = node.RoundRoll || estimate.UnexpandedRollWeight.HasValue;
            // Send a suffix so the browser can join it to the visible path, including at shared nodes.
            var path = new List<int>();
            var moves = new List<string>();
            bool canNavigate = parent?.RoundRoll != true;
            if (action != null && canNavigate)
            {
                path.Add(action.Link);
                moves.Add(action.LineLabel);
            }
            string opponentMove = action?.ForcedOpponentMove;
            bool sampledOutcome = false;
            bool stopsAtRoundRoll = false;
            ReplyCoverage coverageAtReply = null;
            while (true)
            {
                if (node.RoundRoll && canNavigate)
                {
                    stopsAtRoundRoll = true;
                    canNavigate = false;
                }
                if (coverageAtReply == null && node.Kind == "decision" && node.Seat != ownSeat && node.Prepared)
                {
                    int total = 0, covered = 0;
                    foreach (var edge in node.Edges)
                    {
                        if (!node.Allows(edge)) continue;
                        total++;
                        if (edge.Visits >= options.ReplyReviewSamples) covered++;
                    }
                    if (total > 1)
                        coverageAtReply = new(covered, total, options.ReplyReviewSamples, parent?.Kind == "chance" || sampledOutcome);
                }
                if (node.Reply.Next is not { } next) break;
                sampledOutcome |= node.Kind == "chance";
                if (node.Kind == "decision" && node.Seat != ownSeat)
                    opponentMove ??= next.Label;
                opponentMove ??= next.ForcedOpponentMove;
                if (canNavigate)
                {
                    path.Add(next.Link);
                    moves.Add(next.LineLabel);
                }
                node = next.Target;
            }

            bool showEstimate = estimate.HasReply || action?.ForcedOpponentMove != null || node.Kind == "terminal" ||
                estimate.UnexpandedRollWeight.HasValue || estimate.RefillMarginRange.HasValue ||
                parent != null && (parent.RoundRoll || parent.RoomRefill);
            double? winRate = showEstimate ? estimate.WinRate : null;
            bool pending = winRate == null || !exactTerminal &&
                (samples < Math.Max(options.MinimumSamples, MinimumReliableReplySamples) ||
                    !rollWeighted && coverage < options.MinimumSamples);
            return new(winRate, showEstimate ? estimate.Margin : null, pending, path.ToArray(), moves.ToArray(),
                opponentMove, sampledOutcome, coverageAtReply, stopsAtRoundRoll, estimate.UnexpandedRollWeight,
                showEstimate && !exactTerminal ? samples : null,
                estimate.RefillMarginRange?.Min, estimate.RefillMarginRange?.Max);
        }

        static TerminalResult ViewStats(Stats stats, string id, long samples)
        {
            if (stats.Weight == 0) return new(id, 0, null, null, null, null, null);
            double? deviation = stats.EffectiveSamples > 1 ? Math.Sqrt(stats.MarginVariance * stats.EffectiveSamples / (stats.EffectiveSamples - 1)) : null;
            return new(id, samples, stats.Own / stats.Weight, stats.Opponent / stats.Weight, stats.Margin, stats.Wins / stats.Weight, deviation,
                deviation.HasValue ? 1.96 * deviation.Value / Math.Sqrt(stats.EffectiveSamples) : null);
        }
    }
}

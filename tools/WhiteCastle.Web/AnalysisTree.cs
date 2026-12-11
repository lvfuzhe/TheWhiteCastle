using System.Diagnostics;

namespace WhiteCastle.Web;

sealed record TreeOptions(int MinimumSamples = 16, double ExplorationRate = .1,
    int ReplyReviewPercent = 15, int ReplyReviewSamples = 32);
sealed record TreeRequest(int Revision, int[] Path, string OpponentStrategy = null, string OwnStrategy = null,
    bool Fold = false, TreeOptions Options = null);
sealed record TreeBranchRequest(int Revision, int[] Path, string Id, bool Closed,
    string OpponentStrategy = null, string OwnStrategy = null, TreeOptions Options = null, bool CloseBelow = false);
sealed record TreeAction(int Link, string Id, string Label, string Asset, long Visits, long NaturalVisits,
    TerminalResult Result, bool Closed = false, BestReply Reply = null, bool ReducedExploration = false);
sealed record ReplyCoverage(int Covered, int Total, int Target, bool Conditional);
sealed record BestReply(double? WinRate, bool Pending, int[] Path, string[] Moves, string OpponentMove, bool SampledOutcome,
    ReplyCoverage Coverage = null);
sealed record TreeView(int[] Path, int[] ParentPath, string[] Breadcrumbs, int Seat, string Kind, int Hand,
    long RootSamples, long Samples, long OutgoingVisits, long NaturalVisits, TreeAction[] Actions,
    TerminalResult Result, bool PathClosed, int OwnSeat, BestReply Reply);

// The web analysis owns a persistent public-state tree. The game AI keeps its existing search.
sealed partial class AnalysisTree
{
    readonly CastleSimulation rootState, simulation;
    readonly AiPreset preset;
    readonly CastlePositionKeys positionKeys = new();
    readonly Dictionary<(int Depth, CastlePosition Position), Node> positions = new();
    readonly Dictionary<int, int> closedBranchesByDepth = new();
    readonly List<Choice> choices = new();
    readonly CastleMove[] moves = new CastleMove[512];
    ulong randomState = (ulong)Random.Shared.NextInt64();
    ulong trialSalt = (ulong)Random.Shared.NextInt64();
    readonly double[] utilities = new double[2];
    readonly Score score = new();
    readonly Node root;
    readonly int ownSeat;
    readonly DuelGoal ownGoal, opponentGoal;
    int nextLink, nextNode;

    sealed class Node(int id, int depth, CastleSimulation state)
    {
        public readonly int Id = id, Depth = depth, Seat = state.PlayerToMove, Hand = PositionEditor.Hand(state.State);
        public readonly string Kind = state.IsTerminal ? "terminal" : state.IsChance ? "chance" : "decision";
        public readonly List<Edge> Edges = new();
        public readonly HashSet<Node> Parents = new();
        public Dictionary<CastlePosition, Edge> Outcomes;
        public Stats Direct, Estimate;
        public ReplyEstimate Reply;
        public long Samples;
        public bool Prepared, RestorePriorities;
    }

    sealed class Edge(int link, string id, string label, string asset = null, CastleMove move = default)
    {
        public readonly int Link = link;
        public readonly string Id = id, Label = label, Asset = asset;
        public readonly CastleMove Move = move;
        public CastleMove[] ForcedMoves;
        public string LineLabel = label;
        public string ForcedOpponentMove;
        public Node Target;
        public int ChanceSeed;
        public long Visits, NaturalVisits;
        public double Priority;
        public bool Open, Closed;
    }

    readonly record struct Step(Node Node, Edge Edge, bool Natural = false);
    sealed record Sample(Node Leaf, List<Step> Trail, Stats Result);

    // Weighted first and second moments of real terminal scores and both players' utilities.
    internal struct Stats
    {
        public double Weight, Own, Opponent, MarginSquared, Wins, Utility0, Utility1, Utility0Squared, Utility1Squared;
        public double SampleWeightSquared;
        public double EffectiveSamples => Weight > 0 && SampleWeightSquared > 0 ? Weight * Weight / SampleWeightSquared : 0;
        public double Margin => Weight == 0 ? 0 : (Own - Opponent) / Weight;
        public double Mean(int seat) => Weight == 0 ? 0 : (seat == 0 ? Utility0 : Utility1) / Weight;
        public double MarginVariance => Weight == 0 ? 0 : Math.Max(0, MarginSquared / Weight - Margin * Margin);
        public double UtilityError(int seat)
        {
            if (EffectiveSamples < 2) return double.PositiveInfinity;
            double second = (seat == 0 ? Utility0Squared : Utility1Squared) / Weight;
            return Math.Sqrt(Math.Max(0, second - Mean(seat) * Mean(seat)) / (EffectiveSamples - 1));
        }

        public void Add(int own, int opponent, bool won, double[] utilities)
        {
            Weight++;
            Own += own;
            Opponent += opponent;
            MarginSquared += (double)(own - opponent) * (own - opponent);
            Wins += won ? 1 : 0;
            Utility0 += utilities[0];
            Utility1 += utilities[1];
            Utility0Squared += utilities[0] * utilities[0];
            Utility1Squared += utilities[1] * utilities[1];
            SampleWeightSquared++;
        }

        public void Mix(Stats source, long count)
        {
            if (count == 0 || source.Weight == 0) return;
            double scale = count / source.Weight;
            Weight += count;
            Own += source.Own * scale;
            Opponent += source.Opponent * scale;
            MarginSquared += source.MarginSquared * scale;
            Wins += source.Wins * scale;
            Utility0 += source.Utility0 * scale;
            Utility1 += source.Utility1 * scale;
            Utility0Squared += source.Utility0Squared * scale;
            Utility1Squared += source.Utility1Squared * scale;
            SampleWeightSquared += count * (double)count / Math.Min(count, source.EffectiveSamples);
        }

        public TerminalResult View(string id, long samples)
        {
            if (Weight == 0) return new(id, 0, null, null, null, null, null);
            double? deviation = EffectiveSamples > 1 ? Math.Sqrt(MarginVariance * EffectiveSamples / (EffectiveSamples - 1)) : null;
            return new(id, samples, Own / Weight, Opponent / Weight, Margin, Wins / Weight, deviation,
                deviation.HasValue ? 1.96 * deviation.Value / Math.Sqrt(EffectiveSamples) : null);
        }
    }

    public AnalysisTree(State state, AiPreset preset, DuelGoal ownGoal, DuelGoal opponentGoal, bool prepareRoot = true)
    {
        this.preset = preset;
        this.ownGoal = ownGoal;
        this.opponentGoal = opponentGoal;
        var goals = ownGoal == DuelGoal.Normal && opponentGoal == DuelGoal.Normal
            ? null : new CastleAnalysisGoals(ownGoal, opponentGoal, preset, simplifyActions: true,
                combineCardRewards: true);
        rootState = new CastleSimulation(2, preset, simplifyActions: true, combineCardRewards: true);
        rootState.State.CopyFrom(state, includeHidden: false);
        rootState.ForgetHiddenOrder();
        goals?.Capture(rootState);
        simulation = new CastleSimulation(2, preset, simplifyActions: true, analysisGoals: goals,
            combineCardRewards: true);
        simulation.CopyFrom(rootState);
        ownSeat = simulation.PlayerToMove;
        root = FindNode(0);
        if (prepareRoot) Prepare(root);
    }

    Node FindNode(int depth, CastlePosition position = null)
    {
        var key = (depth, position ?? positionKeys.ReadPublic(simulation.State));
        if (!positions.TryGetValue(key, out var node))
        {
            node = new Node(++nextNode, depth, simulation);
            positions.Add(key, node);
        }
        return node;
    }

    void Prepare(Node node)
    {
        if (node.Prepared) return;
        node.Prepared = true;
        if (node.Kind != "decision") return;
        simulation.FillAnalysisChoices(choices);
        bool refine = choices.Count > 1 && simulation.HasAnalysisContinuation();
        foreach (var choice in choices)
        {
            var move = new CastleMove(choice);
            node.Edges.Add(new Edge(++nextLink, choice.id, PositionEditor.ActionLabel(simulation.State, choice), choice.asset, move)
            {
                Priority = choices.Count > 1 ? simulation.MoveValue(move) +
                    (refine ? simulation.AnalysisContinuationAdjustment(move) : 0) : 0
            });
        }
    }

    Node Follow(Node node, Edge edge)
    {
        if (node.Kind == "chance") simulation.ResolveChance(new Random(edge.ChanceSeed));
        else simulation.Apply(edge.Move);
        if (edge.Target == null)
            Connect(node, edge);
        else
            ReplayForced(edge);
        return edge.Target;
    }

    void ReplayForced(Edge edge)
    {
        if (edge.ForcedMoves == null) return;
        foreach (var move in edge.ForcedMoves) simulation.Apply(move);
    }

    void Connect(Node parent, Edge edge, CastlePosition outcome = null)
    {
        int folded = FoldInto(edge);
        edge.Target = FindNode(parent.Depth + 1 + folded, folded == 0 ? outcome : null);
        edge.Target.Parents.Add(parent);
    }

    int FoldInto(Edge edge, int? savedLength = null)
    {
        if (savedLength == 0) return 0;
        List<CastleMove> forced = null;
        List<string> labels = null;
        // Depth counts rules actions so rollouts and transpositions use the same keys.
        while (!simulation.IsTerminal && !simulation.IsChance)
        {
            simulation.FillAnalysisChoices(choices);
            if (choices.Count != 1) break;
            var choice = choices[0];
            var move = new CastleMove(choice);
            string label = PositionEditor.ActionLabel(simulation.State, choice);
            (forced ??= new List<CastleMove>()).Add(move);
            (labels ??= new List<string> { edge.Label }).Add(label);
            if (simulation.PlayerToMove != ownSeat) edge.ForcedOpponentMove ??= label;
            simulation.Apply(move);
        }
        int length = forced?.Count ?? 0;
        if (savedLength.HasValue && length != savedLength)
            throw new InvalidDataException("Incompatible forced continuation.");
        if (length > 0)
        {
            edge.ForcedMoves = forced.ToArray();
            edge.LineLabel = string.Join(" → ", labels);
        }
        return length;
    }

    Node Replay(int[] path, List<Step> trail)
    {
        simulation.CopyFrom(rootState);
        Node node = root;
        foreach (int link in path ?? Array.Empty<int>())
        {
            Prepare(node);
            var edge = node.Edges.Find(item => item.Link == link)
                ?? throw new InvalidOperationException("搜索路径已失效，请返回根节点。");
            trail.Add(new Step(node, edge));
            node = Follow(node, edge);
        }
        Prepare(node);
        return node;
    }

    public TreeView View(int[] path, bool fold = false, TreeOptions options = null)
    {
        var trail = new List<Step>();
        var node = Replay(path, trail);
        // Uncompressed archives can still contain single-action decision nodes.
        if (fold) node = FollowForced(node, trail, onlyLegal: true);
        return Describe(node, trail, options);
    }

    Node FollowForced(Node node, List<Step> trail, CancellationToken cancellation = default, bool onlyLegal = false)
    {
        while (node.Kind == "decision")
        {
            cancellation.ThrowIfCancellationRequested();
            Prepare(node);
            var edge = node.Edges.Count == 1 ? node.Edges[0] : null;
            if (edge == null && !onlyLegal)
            {
                foreach (var candidate in node.Edges)
                {
                    if (candidate.Closed) continue;
                    if (edge != null) return node;
                    edge = candidate;
                }
            }
            if (edge == null) return node;
            trail.Add(new Step(node, edge));
            node = Follow(node, edge);
        }
        return node;
    }

    public TreeView SetBranchClosed(int[] path, string id, bool closed, TreeOptions options, bool closeBelow = false)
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
            var below = node.Edges.OrderByDescending(candidate =>
                    candidate.Target is { Estimate.Weight: > 0 } target ? target.Estimate.Margin : double.NegativeInfinity)
                .SkipWhile(candidate => candidate != edge).Skip(1).Where(candidate => !candidate.Closed).ToArray();
            foreach (var candidate in below) SetClosed(node, candidate, true);
            if (below.Length > 0) RefreshAncestors(new HashSet<Node> { node });
        }
        else if (edge.Closed != closed)
        {
            if (closed && node.Edges.All(candidate => candidate.Closed || candidate == edge))
                throw new InvalidOperationException("至少保留一个开启的动作分支。");
            SetClosed(node, edge, closed);
            RefreshAncestors(new HashSet<Node> { node });
        }
        return Describe(node, trail, options);
    }

    void SetClosed(Node node, Edge edge, bool closed)
    {
        edge.Closed = closed;
        int count = closedBranchesByDepth.GetValueOrDefault(node.Depth) + (closed ? 1 : -1);
        if (count == 0) closedBranchesByDepth.Remove(node.Depth);
        else closedBranchesByDepth[node.Depth] = count;
    }

    TreeView Describe(Node node, List<Step> trail, TreeOptions options)
    {
        var path = trail.Select(step => step.Edge.Link).ToArray();
        int parentLength = Math.Max(0, path.Length - 1);
        while (parentLength > 0 && trail[parentLength].Node.Kind == "decision" &&
            trail[parentLength].Node.Edges.Count == 1)
            parentLength--;
        int minimum = options?.MinimumSamples ?? 0;
        double bestReplyUpper = options != null && PrunesReplies(node)
            ? BestReplyUpperBound(node.Edges, minimum) : 1;
        return new TreeView(path, path[..parentLength],
            trail.Select(step => step.Edge.LineLabel).ToArray(), node.Seat, node.Kind, node.Hand,
            root.Samples, node.Samples, node.Edges.Where(edge => !edge.Closed).Sum(edge => edge.Visits),
            node.Edges.Sum(edge => edge.NaturalVisits),
            node.Edges.Where(edge => node.Kind != "chance" || edge.NaturalVisits > 0)
                .Select(edge => new TreeAction(edge.Link, edge.Id, edge.LineLabel, edge.Asset, edge.Visits,
                    edge.NaturalVisits, Result(edge), edge.Closed,
                    options == null ? null : DescribeReply(edge.Target, options, edge, node.Kind == "chance"),
                    bestReplyUpper < 1 && ReplyLowerBound(edge, minimum) > bestReplyUpper)).ToArray(),
            node.Estimate.View("node", node.Samples), trail.Any(step => step.Edge.Closed), ownSeat,
            options == null ? null : DescribeReply(node, options));
    }

    static TerminalResult Result(Edge edge) => edge.Target == null
        ? new(edge.Id, 0, null, null, null, null, null)
        : edge.Target.Estimate.View(edge.Id, edge.Target.Samples);

    AnalysisFrame Frame(int[] path, TreeOptions options, long completed, long? target)
        => new(Iterations: root.Samples, Tree: View(path, options: options), Completed: completed, Target: target);

    public void Run(int[] path, TreeOptions options, string[] actions, int samples,
        Action<AnalysisFrame> report, CancellationToken cancellation)
    {
        path ??= Array.Empty<int>();
        var trail = new List<Step>();
        var focus = Replay(path, trail);
        Edge[] selected = actions == null ? null : actions.Select(id => focus.Edges.Single(edge => edge.Id == id)).ToArray();
        var batch = selected == null ? null : new Sample[selected.Length];
        long completed = 0;
        long? target = selected == null ? null : (long)samples * selected.Length;
        long nextReport = 0;
        int reviewCredit = 0;
        bool reviewChallenger = false;
        try
        {
            while (!target.HasValue || completed < target.Value)
            {
                cancellation.ThrowIfCancellationRequested();
                int seed = (int)(NextRandom() >> 33);
                reviewCredit += opponentGoal == DuelGoal.WinRate ? options.ReplyReviewPercent : 0;
                bool reviewReplies = reviewCredit >= 100;
                if (reviewReplies)
                {
                    reviewCredit -= 100;
                    reviewChallenger = !reviewChallenger;
                }
                if (selected == null)
                {
                    Commit(TakeSample(path, options, seed, null, cancellation, reviewReplies, reviewChallenger));
                    completed++;
                }
                else
                {
                    // Commit an entire paired batch so a stopped comparison keeps equal additions.
                    for (int i = 0; i < selected.Length; i++)
                        batch[i] = TakeSample(path, options, seed, selected[i], cancellation, reviewReplies);
                    foreach (var sample in batch) Commit(sample);
                    completed += selected.Length;
                }
                if (Stopwatch.GetTimestamp() < nextReport) continue;
                report(Frame(path, options, completed, target));
                nextReport = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
                if (focus.Kind == "terminal") break;
            }
        }
        finally { report(Frame(path, options, completed, target)); }
    }

    Sample TakeSample(int[] path, TreeOptions options, int seed, Edge forced, CancellationToken cancellation,
        bool reviewReplies = false, bool reviewChallenger = false)
    {
        var trail = new List<Step>();
        var node = Replay(path, trail);
        var focus = node;
        int rolloutSeed = seed;
        bool seekReply = reviewReplies && (forced == null || node.Seat == ownSeat);
        bool deepReview = seekReply && (forced != null || node.Kind != "decision" || node.Seat != ownSeat ||
            HasReviewCoverage(node, options));
        bool reachedOpponent = false;
        int reviewDecisions = 0;
        if (forced != null)
        {
            trail.Add(new Step(node, forced));
            node = Follow(node, forced);
        }

        if (forced == null || seekReply)
        {
            while (node.Kind != "terminal")
            {
                cancellation.ThrowIfCancellationRequested();
                node = FollowForced(node, trail, cancellation);
                if (node.Kind == "terminal") break;
                if (node.Kind == "chance")
                {
                    var edge = SampleChance(node, ChanceSeed(seed));
                    trail.Add(new Step(node, edge, Natural: true));
                    node = edge.Target;
                    if (node.Samples == 0) break;
                    continue;
                }
                Edge chosen = null;
                if (seekReply)
                {
                    if (deepReview && reviewDecisions++ == ReplyReviewDepth) break;
                    RestorePriorities(node);
                    if (PrunesReplies(node))
                    {
                        if (!deepReview)
                        {
                            seekReply = false;
                            var probe = ReviewReply(node, options, competitive: false);
                            if (probe != null)
                            {
                                trail.Add(new Step(node, probe));
                                node = Follow(node, probe);
                                break;
                            }
                        }
                        reachedOpponent = true;
                        if (deepReview) chosen = ReviewReply(node, options, competitive: true) ?? node.Reply.Next;
                    }
                    else if (deepReview && ownGoal == DuelGoal.WinRate && node.Seat == ownSeat)
                        chosen = node == focus && forced == null
                            ? ReviewRootAction(node, options, reviewChallenger)
                            : node.Reply.Next;
                }
                chosen ??= Select(node, options);
                if (!seekReply && chosen.Visits < options.MinimumSamples)
                    rolloutSeed = (int)(Mix(trialSalt ^ ((ulong)node.Id << 32) ^ Mix((ulong)chosen.Visits)) >> 33);
                bool warmup = chosen.Visits < options.MinimumSamples || chosen.Target == null;
                trail.Add(new Step(node, chosen));
                node = Follow(node, chosen);
                if (seekReply ? deepReview && reachedOpponent && chosen.Target.Samples == 0 : warmup) break;
            }
        }

        node = FollowForced(node, trail, cancellation);
        // Expose an immediate public event even when the decision stopped at a rollout leaf.
        while (node.Kind == "chance")
        {
            cancellation.ThrowIfCancellationRequested();
            var edge = SampleChance(node, ChanceSeed(rolloutSeed));
            trail.Add(new Step(node, edge, Natural: true));
            node = FollowForced(edge.Target, trail, cancellation);
        }
        Rollout(node.Depth, rolloutSeed, cancellation);
        simulation.Score(ownSeat, score);
        int own = score.total;
        simulation.Score(1 - ownSeat, score);
        int rival = score.total;
        simulation.Evaluate(utilities);
        var result = new Stats();
        result.Add(own, rival, own > rival || own == rival && simulation.State.order[0] == ownSeat, utilities);
        return new Sample(node, trail, result);
    }

    void Commit(Sample sample)
    {
        sample.Leaf.Direct.Mix(sample.Result, 1);
        sample.Leaf.Samples++;
        foreach (var step in sample.Trail)
        {
            step.Node.Samples++;
            step.Edge.Visits++;
            step.Edge.Open = true;
            if (step.Natural) step.Edge.NaturalVisits++;
        }
        RefreshAncestors(sample.Leaf, sample.Trail);
    }

    // Chance frequencies come only from natural draws. Manual conditional samples
    // improve an outcome's estimate without changing its probability at the parent.
    void RefreshAncestors(Node leaf, List<Step> trail)
    {
        var affected = new HashSet<Node> { leaf };
        foreach (var step in trail) affected.Add(step.Node);
        RefreshAncestors(affected);
    }

    void RefreshAncestors(HashSet<Node> affected)
    {
        var pending = new Queue<Node>(affected);
        while (pending.TryDequeue(out var node))
            foreach (var parent in node.Parents)
                if (affected.Add(parent)) pending.Enqueue(parent);

        foreach (var node in affected.OrderByDescending(node => node.Depth)) RefreshEstimate(node);
    }

    void RefreshEstimate(Node node)
    {
        node.Estimate = node.Direct;
        foreach (var edge in node.Edges)
            if (!edge.Closed && edge.Target != null)
                node.Estimate.Mix(edge.Target.Estimate, node.Kind == "chance" ? edge.NaturalVisits : edge.Visits);
        node.Reply = EstimateReply(node);
    }

    Edge Select(Node node, TreeOptions options)
    {
        RestorePriorities(node);
        int width = Math.Min(node.Edges.Count, 3 + (int)(1.6 * Math.Sqrt(node.Samples)));
        var candidates = node.Edges.Where(edge => !edge.Closed && edge.Open).ToList();
        if (candidates.Count < width)
        {
            var unopened = node.Edges.Where(edge => !edge.Closed && !edge.Open).OrderByDescending(edge => edge.Priority)
                .Take(width - candidates.Count);
            candidates.AddRange(unopened);
        }
        var least = LeastVisited(candidates);
        if (least.Visits < options.MinimumSamples)
            return least;

        if (PrunesReplies(node))
        {
            var revisit = KeepCompetitiveReplies(candidates, options.MinimumSamples);
            if (revisit != null)
            {
                if (node.Samples % ReplyRevisitInterval == 0) return revisit;
                least = LeastVisited(candidates);
            }
        }
        if ((NextRandom() >> 11) * (1.0 / (1UL << 53)) < options.ExplorationRate) return least;

        var goal = node.Seat == ownSeat ? ownGoal : opponentGoal;
        double Mean(Edge edge) => goal == DuelGoal.WinRate
            ? ReplyUtility(node.Seat, edge, options.MinimumSamples)
            : edge.Target.Estimate.Mean(node.Seat);
        double Error(Edge edge) => edge.Target.Estimate.UtilityError(node.Seat);
        var best = candidates.MaxBy(Mean);
        // With overlapping intervals, give uncertain alternatives a larger exploration bonus.
        double lower = Mean(best) - 1.96 * Error(best);
        double log = Math.Log(Math.Max(2, node.Samples));
        return candidates.MaxBy(edge =>
        {
            double bonus = preset.exploration * Math.Sqrt(log / edge.Visits);
            double error = Error(edge);
            if (edge != best && Mean(edge) + 1.96 * error >= lower && double.IsFinite(error))
                bonus += Math.Min(.5, error);
            return Mean(edge) + bonus;
        });
    }

    void RestorePriorities(Node node)
    {
        if (!node.RestorePriorities) return;
        // Refresh the archived heuristic order as each decision is reached.
        node.RestorePriorities = false;
        if (node.Edges.Count > 1 && simulation.HasAnalysisContinuation())
            foreach (var edge in node.Edges)
                edge.Priority = simulation.MoveValue(edge.Move) + simulation.AnalysisContinuationAdjustment(edge.Move);
    }

    static Edge LeastVisited(List<Edge> candidates) =>
        candidates.MinBy(edge => (edge.Visits, -edge.Priority));

    int ChanceSeed(int seed)
    {
        var state = simulation.State;
        ulong key = ((ulong)seed << 32) | ((ulong)state.round << 24);
        if (state.tasks.Count > 0)
        {
            bool steward = state.tasks[0].arg < 3;
            key |= (steward ? 1UL : 2UL) << 16;
            key |= (uint)(steward ? state.stewardDeck.Count : state.diplomatDeck.Count);
        }
        return (int)(Mix(key) >> 33);
    }

    // SplitMix64 keeps the search and paired trial stream stable across restarts.
    ulong NextRandom() => Mix(randomState = unchecked(randomState + 0x9e3779b97f4a7c15UL));

    static ulong Mix(ulong value)
    {
        value = unchecked((value ^ (value >> 30)) * 0xbf58476d1ce4e5b9UL);
        value = unchecked((value ^ (value >> 27)) * 0x94d049bb133111ebUL);
        return value ^ (value >> 31);
    }

    Edge SampleChance(Node node, int seed)
    {
        int room = simulation.State.tasks.Count == 0 ? -1 : simulation.State.tasks[0].arg;
        simulation.ResolveChance(new Random(seed));
        var outcome = positionKeys.ReadPublic(simulation.State);
        node.Outcomes ??= new Dictionary<CastlePosition, Edge>();
        if (node.Outcomes.TryGetValue(outcome, out var edge))
        {
            ReplayForced(edge);
            return edge;
        }
        int link = ++nextLink;
        edge = DescribeChance(link, "chance:" + link, room, seed);
        Connect(node, edge, outcome);
        node.Edges.Add(edge);
        node.Outcomes.Add(outcome, edge);
        return edge;
    }

    Edge DescribeChance(int link, string id, int room, int seed)
    {
        string label = room < 0
            ? "新一轮骰点 · " + string.Join(" / ", simulation.State.bridge.GroupBy(die => die.color)
                .Select(group => string.Join(",", group.Select(die => die.value))))
            : "补牌 · 房间 " + (room + 1) + " · #" + simulation.State.rooms[room];
        string asset = room >= 0 && Catalog.Cards.TryGetValue(simulation.State.rooms[room], out var card) ? card.Asset : null;
        return new Edge(link, id, label, asset) { ChanceSeed = seed };
    }

    int ReadRolloutMoves(int depth)
    {
        int count = simulation.WriteMoves(moves, rollout: true);
        if (!closedBranchesByDepth.ContainsKey(depth) ||
            !positions.TryGetValue((depth, positionKeys.ReadPublic(simulation.State)), out var node))
            return count;

        int remaining = 0;
        for (int i = 0; i < count; i++)
        {
            var move = moves[i];
            if (!node.Edges.Exists(edge => edge.Closed && edge.Move.Equals(move)))
                moves[remaining++] = move;
        }
        if (remaining == 0)
            foreach (var edge in node.Edges)
                if (!edge.Closed) moves[remaining++] = edge.Move;
        return remaining;
    }

    void Rollout(int depth, int seed, CancellationToken cancellation)
    {
        var noise = new Random(seed);
        Span<int> indices = stackalloc int[4];
        Span<double> values = stackalloc double[4];
        for (; !simulation.IsTerminal; depth++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (simulation.IsChance)
            {
                simulation.ResolveChance(new Random(ChanceSeed(seed)));
                continue;
            }
            int count = ReadRolloutMoves(depth);
            if (count == 0) throw new InvalidOperationException("模拟局面没有合法动作。");
            bool analysisRefine = count > 1 && simulation.HasAnalysisContinuation();
            bool refine = analysisRefine || count > 1 && simulation.HasContinuation(true);
            bool noisy = noise.NextDouble() < preset.noiseProbability;
            int length = 0, limit = refine ? 4 : 1;
            for (int i = 0; i < count; i++)
            {
                double value = simulation.MoveValue(moves[i]) + (noisy ? preset.noiseAmplitude * noise.NextDouble() : 0);
                int slot = Math.Min(length, limit - 1);
                if (length == limit && values[slot] >= value) continue;
                while (slot > 0 && value > values[slot - 1])
                {
                    indices[slot] = indices[slot - 1];
                    values[slot] = values[slot - 1];
                    slot--;
                }
                indices[slot] = i;
                values[slot] = value;
                length = Math.Min(length + 1, limit);
            }
            int best = indices[0];
            double bestValue = double.NegativeInfinity;
            for (int i = 0; i < length; i++)
            {
                var move = moves[indices[i]];
                double adjustment = analysisRefine ? simulation.AnalysisContinuationAdjustment(move) :
                    refine ? simulation.ContinuationAdjustment(move, thorough: false) : 0;
                double value = values[i] + adjustment;
                if (value <= bestValue) continue;
                best = indices[i];
                bestValue = value;
            }
            simulation.Apply(moves[best]);
        }
    }
}

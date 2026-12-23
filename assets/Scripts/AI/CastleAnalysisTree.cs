using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class TreeOptions
    {
        // The web archive serializer skips read-only properties.
        public int MinimumSamples { get; set; }
        public double ExplorationRate { get; set; }
        public int ReplyReviewPercent { get; set; }
        public int ReplyReviewSamples { get; set; }
        public bool HierarchicalSearch { get; set; }
        public int SubactionMinimumSamples { get; set; }
        public double SubactionExplorationRate { get; set; }

        public TreeOptions(int minimumSamples = 16, double explorationRate = .1,
            int replyReviewPercent = 15, int replyReviewSamples = 32, bool hierarchicalSearch = true,
            int subactionMinimumSamples = 4, double subactionExplorationRate = .15)
        {
            MinimumSamples = minimumSamples;
            ExplorationRate = explorationRate;
            ReplyReviewPercent = replyReviewPercent;
            ReplyReviewSamples = replyReviewSamples;
            HierarchicalSearch = hierarchicalSearch;
            SubactionMinimumSamples = subactionMinimumSamples;
            SubactionExplorationRate = subactionExplorationRate;
        }
    }

    internal sealed partial class CastleAnalysisTree
    {
        readonly CastleSimulation rootState, simulation;
        readonly AiPreset preset;
        readonly bool prioritizeParallelIncome, simplifyCourtierActions, collapseEquivalentCardChoices,
            collapseEquivalentCourtierChoices;
        readonly bool trackRefillMarginRange;
        readonly Func<State, Choice, string> actionLabel;
        readonly Func<State, int, string> chanceLabel;
        readonly HashSet<string> actionText;
        readonly CastlePositionKeys positionKeys = new();
        readonly Dictionary<(int Depth, CastlePosition Position), Node> positions = new();
        readonly Dictionary<int, int> closedBranchesByDepth = new();
        readonly Dictionary<(int Hand, int Seat), HashSet<(int Color, int Value, int Space)>> placementFilters = new();
        readonly List<Choice> choices = new();
        readonly CastleMove[] moves = new CastleMove[512];
        ulong randomState, trialSalt;
        readonly double[] utilities = new double[2];
        readonly Score score = new();
        readonly Node root;
        readonly int ownSeat;
        readonly DuelGoal ownGoal, opponentGoal;
        int nextLink, nextNode;

        sealed class Node
        {
            public readonly int Id, Depth, Seat, Hand;
            public readonly string Kind;
            public readonly bool FinalDraft, ResourceOrGarden, RoundRoll, RoomRefill, Placement, Subaction;
            public readonly List<Edge> Edges = new();
            public Node Parent;
            public HashSet<Node> OtherParents;
            public Dictionary<CastlePosition, Edge> Outcomes;
            public HashSet<(int Color, int Value, int Space)> PlacementFilter;
            // A rollout can end at the next placement without taking any of its
            // actions. Keep only the data needed for filters and reply coverage.
            public (int Color, int Value, int Space)?[] DeferredPlacements;
            public bool HasActiveFilter;
            public Stats Direct, Estimate;
            public ReplyEstimate Reply;
            public long Samples;
            public bool Prepared, RestorePriorities, PlacementOrderRefined;

            public Node(int id, int depth, CastleSimulation state)
            {
                Id = id;
                Depth = depth;
                Seat = state.PlayerToMove;
                var board = state.State;
                Hand = board.phase == Phase.Draft ? 0 : (board.round - 1) * 6 + Math.Min(6, board.turn + 1);
                FinalDraft = board.phase == Phase.Draft && board.draftIndex == board.players.Length - 1;
                if (board.tasks.Count > 0)
                {
                    var task = board.tasks[0];
                    ResourceOrGarden = Rules.IsFlexibleGain(task) || task.kind is "gardener" or "round-gardens" ||
                        task.kind == "principal-choice" && task.amount == 0;
                }
                Kind = state.IsTerminal ? "terminal" : state.IsChance ? "chance" : "decision";
                Placement = Kind == "decision" && CastleDuelTurn.AtPlacement(board);
                Subaction = Kind == "decision" && board.placed && board.phase is Phase.Playing or Phase.Draft;
                RoundRoll = Kind == "chance" && board.tasks.Count == 0;
                RoomRefill = Kind == "chance" && !RoundRoll;
            }

            public void AddParent(Node parent)
            {
                // Only transpositions need a collection.
                if (Parent == null) Parent = parent;
                else if (Parent != parent) (OtherParents ??= new HashSet<Node>()).Add(parent);
            }

            public bool Allows(Edge edge) => !edge.Closed &&
                (!HasActiveFilter || MatchesFilter(edge));

            public Edge OnlyAllowedEdge()
            {
                Edge only = null;
                foreach (var edge in Edges)
                {
                    if (!Allows(edge)) continue;
                    if (only != null) return null;
                    only = edge;
                }
                return only;
            }

            public bool MatchesFilter(Edge edge) =>
                edge.Placement is { } placement && PlacementFilter?.Contains(placement) == true;

            public int DeferredChoiceCount => DeferredPlacements == null ? 0 :
                HasActiveFilter ? DeferredPlacements.Count(MatchesPlacement) : DeferredPlacements.Length;

            bool MatchesPlacement((int Color, int Value, int Space)? placement) =>
                placement.HasValue && PlacementFilter.Contains(placement.Value);

            public void UpdatePlacementFilter() =>
                HasActiveFilter = PlacementFilter != null && (DeferredPlacements != null
                    ? Array.Exists(DeferredPlacements, MatchesPlacement)
                    : Edges.Exists(edge => !edge.Closed && MatchesFilter(edge)));
        }

        sealed class Edge
        {
            public readonly int Link;
            public readonly string Id, Label, Asset;
            public readonly CastleMove Move;
            public (int Color, int Value, int Space)? Placement;
            public PlacementEffect Effects;
            public CastleMove[] ForcedMoves;
            public string LineLabel;
            public bool ForcedOpponent;
            public string ForcedOpponentMove;
            public Node Target;
            public int ChanceSeed;
            public int[] RoundDice;
            public long Visits, NaturalVisits;
            public double Priority;
            public double? SettlementPriority;
            public double OrderPriority => SettlementPriority ?? Priority;
            public bool Open, Closed;

            public Edge(int link, string id, string label, string asset = null, CastleMove move = default)
            {
                Link = link;
                Id = id;
                Label = LineLabel = label;
                Asset = asset;
                Move = move;
            }
        }

        readonly struct Step
        {
            public readonly Node Node;
            public readonly Edge Edge;
            public readonly bool Natural;
            public readonly TurnLine Hint;

            public Step(Node node, Edge edge, bool natural = false, TurnLine hint = null)
            {
                Node = node;
                Edge = edge;
                Natural = natural;
                Hint = hint;
            }
        }

        readonly struct Sample
        {
            public readonly Node Leaf;
            public readonly List<Step> Trail;
            public readonly Stats Result;
            public readonly bool TrackTurns, Review;

            public Sample(Node leaf, List<Step> trail, Stats result, bool trackTurns, bool review = false)
            {
                Leaf = leaf;
                Trail = trail;
                Result = result;
                TrackTurns = trackTurns;
                Review = review;
            }
        }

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
        }

        internal CastleAnalysisTree(State state, AiPreset preset, DuelGoal ownGoal, DuelGoal opponentGoal,
            ulong seed, ulong salt, bool prepareRoot = true,
            Func<State, Choice, string> actionLabel = null, Func<State, int, string> chanceLabel = null,
            bool prioritizeParallelIncome = true, bool simplifyCourtierActions = false,
            bool collapseEquivalentCardChoices = false, bool collapseEquivalentCourtierChoices = true,
            bool trackRefillMarginRange = false)
        {
            this.preset = preset;
            this.prioritizeParallelIncome = prioritizeParallelIncome;
            this.simplifyCourtierActions = simplifyCourtierActions;
            this.collapseEquivalentCardChoices = collapseEquivalentCardChoices;
            this.collapseEquivalentCourtierChoices = collapseEquivalentCourtierChoices;
            this.trackRefillMarginRange = trackRefillMarginRange;
            this.actionLabel = actionLabel;
            if (actionLabel != null) actionText = new HashSet<string>(StringComparer.Ordinal);
            this.chanceLabel = chanceLabel;
            randomState = seed;
            trialSalt = salt;
            this.ownGoal = ownGoal;
            this.opponentGoal = opponentGoal;
            var goals = ownGoal == DuelGoal.Normal && opponentGoal == DuelGoal.Normal
                ? null : new CastleAnalysisGoals(ownGoal, opponentGoal, preset, simplifyActions: true,
                    combineCardRewards: true, simplifyCourtierActions: simplifyCourtierActions,
                    collapseEquivalentCourtierChoices: collapseEquivalentCourtierChoices);
            rootState = new CastleSimulation(2, preset, simplifyActions: true, combineCardRewards: true,
                useSeatPolicy: false, simplifyCourtierActions: simplifyCourtierActions,
                collapseEquivalentCourtierChoices: collapseEquivalentCourtierChoices);
            rootState.State.CopyFrom(state, includeHidden: false);
            rootState.ForgetHiddenOrder();
            rootState.NormalizePendingCardRewards();
            goals?.Capture(rootState);
            simulation = new CastleSimulation(2, preset, simplifyActions: true, analysisGoals: goals,
                combineCardRewards: true, useSeatPolicy: false, simplifyCourtierActions: simplifyCourtierActions,
                collapseEquivalentCardChoices: collapseEquivalentCardChoices,
                collapseEquivalentCourtierChoices: collapseEquivalentCourtierChoices);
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

        // Scope shared immutable strings to this tree. Never intern generated
        // descriptions for the lifetime of the web process.
        string ShareText(string text)
        {
            if (text == null || actionText == null) return text;
            if (actionText.TryGetValue(text, out var previous)) return previous;
            if (actionText.Count < 8192) actionText.Add(text);
            return text;
        }

        Edge DecisionEdge(Node node, int link, Choice choice)
        {
            choice.id = ShareText(choice.id);
            var move = new CastleMove(choice);
            return new Edge(link, move.Id, ShareText(actionLabel?.Invoke(simulation.State, choice)), ShareText(choice.asset), move)
            {
                Placement = node.Placement ? PlacementOf(move) : null,
                Effects = node.Placement && UsesSettlementOrder(node) ? PlacementEffects(move, choice) : default
            };
        }

        void DeferPlacements(Node node)
        {
            node.DeferredPlacements = new (int, int, int)?[choices.Count];
            for (int i = 0; i < choices.Count; i++)
                node.DeferredPlacements[i] = PlacementOf(new CastleMove(choices[i]));
        }

        void Prepare(Node node, bool forRollout = false)
        {
            if (node.Prepared) return;
            if (node.Kind != "decision")
            {
                node.Prepared = true;
                return;
            }
            // A matching filter or a single legal choice must still be followed
            // in the tree. Browsing and selection always materialize every move.
            bool defer = forRollout && node.Placement && !placementFilters.ContainsKey((node.Hand, node.Seat));
            if (defer && node.DeferredPlacements != null) return;
            simulation.FillAnalysisChoices(choices, prioritizeParallelIncome);
            if (defer && choices.Count > 1)
            {
                DeferPlacements(node);
                return;
            }
            node.Prepared = true;
            node.DeferredPlacements = null;
            node.Edges.Capacity = choices.Count;
            bool refine = choices.Count > 1 && simulation.HasAnalysisContinuation();
            foreach (var choice in choices)
            {
                var edge = DecisionEdge(node, ++nextLink, choice);
                if (choices.Count > 1) edge.Priority = simulation.MoveValue(edge.Move) +
                    (refine ? simulation.AnalysisContinuationAdjustment(edge.Move) : 0);
                node.Edges.Add(edge);
            }
            if (node.Placement && placementFilters.TryGetValue((node.Hand, node.Seat), out var filter))
            {
                node.PlacementFilter = filter;
                node.UpdatePlacementFilter();
            }
            PrioritizeSettlementAlternative(node);
        }

        (int Color, int Value, int Space)? PlacementOf(CastleMove move)
        {
            if (move.Is("place"))
                foreach (var die in simulation.State.bridge)
                    if (die.id == move.First) return (die.color, die.value, move.Second);
            return null;
        }

        Node Follow(Node node, Edge edge)
        {
            if (node.Kind == "chance") ReplayChance(simulation, edge);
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
            edge.Target.AddParent(parent);
        }

        int FoldInto(Edge edge, int? savedLength = null)
        {
            if (savedLength == 0) return 0;
            List<CastleMove> forced = null;
            List<string> labels = null;
            // Depth counts rules actions so rollouts and transpositions use the same keys.
            // A previously saved decision may now have a single legal order. Keep its original node.
            while (!simulation.IsTerminal && !simulation.IsChance && (!savedLength.HasValue || (forced?.Count ?? 0) < savedLength.Value))
            {
                simulation.FillAnalysisChoices(choices, prioritizeParallelIncome);
                if (choices.Count != 1) break;
                var choice = choices[0];
                choice.id = ShareText(choice.id);
                var move = new CastleMove(choice);
                string label = ShareText(actionLabel?.Invoke(simulation.State, choice));
                (forced ??= new List<CastleMove>()).Add(move);
                if (actionLabel != null) (labels ??= new List<string> { edge.Label }).Add(label);
                if (simulation.PlayerToMove != ownSeat)
                {
                    edge.ForcedOpponent = true;
                    edge.ForcedOpponentMove ??= label;
                }
                simulation.Apply(move);
            }
            int length = forced?.Count ?? 0;
            if (savedLength.HasValue && length != savedLength)
                throw new InvalidDataException("Incompatible forced continuation.");
            if (length > 0)
            {
                edge.ForcedMoves = forced.ToArray();
                if (labels != null) edge.LineLabel = ShareText(string.Join(" → ", labels));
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

        Node FollowForced(Node node, List<Step> trail, CancellationToken cancellation = default, bool onlyLegal = false,
            bool stopAtPlacement = false, bool forRollout = false)
        {
            while (node.Kind == "decision")
            {
                cancellation.ThrowIfCancellationRequested();
                Prepare(node, forRollout);
                if (!node.Prepared) return node;
                if (onlyLegal && node.Edges.Count != 1 || stopAtPlacement && node.Placement) return node;
                var edge = node.OnlyAllowedEdge();
                if (edge == null) return node;
                trail.Add(new Step(node, edge));
                node = Follow(node, edge);
            }
            return node;
        }

        void SetClosed(Node node, Edge edge, bool closed)
        {
            edge.Closed = closed;
            if (!closed) ResetSurveys();
            if (node.PlacementFilter != null) node.UpdatePlacementFilter();
            closedBranchesByDepth.TryGetValue(node.Depth, out int count);
            count += closed ? 1 : -1;
            if (count == 0) closedBranchesByDepth.Remove(node.Depth);
            else closedBranchesByDepth[node.Depth] = count;
        }

        int NextTrial(TreeOptions options, ref int reviewCredit, ref bool reviewChallenger, out bool reviewReplies)
        {
            int seed = (int)(NextRandom() >> 33);
            reviewCredit += opponentGoal == DuelGoal.WinRate ? options.ReplyReviewPercent : 0;
            reviewReplies = reviewCredit >= 100;
            if (reviewReplies)
            {
                reviewCredit -= 100;
                reviewChallenger = !reviewChallenger;
            }
            return seed;
        }

        static void CheckSampleBudget(CancellationToken cancellation, long deadline)
        {
            cancellation.ThrowIfCancellationRequested();
            if (deadline != long.MaxValue && Stopwatch.GetTimestamp() >= deadline)
                throw new TimeoutException();
        }

        Sample TakeSample(int[] path, TreeOptions options, int seed, Edge forced, CancellationToken cancellation,
            bool reviewReplies = false, bool reviewChallenger = false, long deadline = long.MaxValue,
            bool includeFirstPlacement = false, int discovery = -1, bool validateTurn = false)
        {
            var trail = new List<Step>();
            var node = Replay(path, trail);
            var focus = node;
            if (forced == null) RefinePlacementOrder(focus, cancellation, deadline);
            int rolloutSeed = seed;
            bool seekReply = reviewReplies && (forced == null || node.Seat == ownSeat);
            bool deepReview = seekReply && (forced != null || node.Kind != "decision" || node.Seat != ownSeat ||
                HasReviewCoverage(node, options));
            bool reachedOpponent = false;
            int reviewDecisions = 0;
            if (forced != null)
            {
                var phase = simulation.State.phase;
                trail.Add(new Step(node, forced));
                node = Follow(node, forced);
                if (!seekReply)
                    node = FinishExpansion(focus, phase, node, compareTurn: true);
            }

            // A special trial is still a single real sample, starting at the requested focus.
            bool verify = false;
            bool discover = discovery >= 0;
            if ((discover || validateTurn) && node.Hand == 0)
                node = RouteOpening(node, trail, discover, options, cancellation, deadline);
            if ((validateTurn || seekReply && forced == null && UsesHierarchy(node, options)) &&
                node.Hand > 0 && node.Kind == "decision" && node.Reply.Next != null && !node.Reply.IsExact &&
                (seekReply || Grade(node, node.Reply.Next, options.MinimumSamples) < Confidence.Trusted) &&
                CanVerifyLine(node, options))
            {
                verify = true;
                node = VerifyPrincipalLine(node, options, seed, trail, cancellation, deadline,
                    attack: seekReply, deeper: reviewChallenger);
            }
            else if (discover && node == focus && (!node.Placement || !NeedsDiscovery(node)) &&
                VerificationCandidate(focus, options, discovery) is { } candidate)
            {
                verify = true;
                node = VerifyLine(focus, candidate, options, seed, discovery, trail, cancellation, deadline);
            }
            else if (forced == null || seekReply)
            {
                while (node.Kind != "terminal")
                {
                    CheckSampleBudget(cancellation, deadline);
                    node = FollowForced(node, trail, cancellation, stopAtPlacement: discover || validateTurn);
                    if (node.Kind == "terminal") break;
                    if (node.Kind == "chance")
                    {
                        var edge = SampleChance(node, ChanceSeed(seed));
                        trail.Add(new Step(node, edge, natural: true));
                        node = edge.Target;
                        if (node.Samples == 0) break;
                        continue;
                    }
                    Edge chosen = null;
                    if (seekReply)
                    {
                        if (deepReview && reviewDecisions == ReplyReviewDepth) break;
                        if (deepReview) reviewDecisions++;
                        RestorePriorities(node);
                        if (PrunesReplies(node))
                        {
                            if (!deepReview)
                            {
                                seekReply = false;
                                var probe = ReviewReply(node, options, competitive: false);
                                if (probe != null)
                                {
                                    var replyPhase = simulation.State.phase;
                                    trail.Add(new Step(node, probe));
                                    var target = Follow(node, probe);
                                    node = UsesHierarchy(node, options) ? FinishExpansion(node, replyPhase, target) : target;
                                    break;
                                }
                            }
                            reachedOpponent = true;
                            if (deepReview) chosen = ReviewReply(node, options, competitive: true) ?? node.Reply.Next;
                        }
                        else if (deepReview && ownGoal == DuelGoal.WinRate && node.Seat == ownSeat &&
                            (!node.ResourceOrGarden || HasSettlementCoverage(node, options)))
                            chosen = node == focus && forced == null
                                ? ReviewRootAction(node, options, reviewChallenger)
                                : node.Reply.Next;
                    }
                    TurnLine line = null;
                    bool placement = node.Placement && UsesHierarchy(node, options);
                    bool lowerRank = placement && validateTurn;
                    if (placement && (discover || validateTurn))
                    {
                        RestorePriorities(node);
                        chosen = ScheduleTurn(node, discover, cancellation, deadline, out line);
                        // Fall back to the lower-ranked probe only once.
                        validateTurn = false;
                    }
                    if (chosen == null)
                        chosen = Select(node, options, lowerRank, !seekReply && forced == null, out line);
                    int minimum = MinimumFor(node, options);
                    if (forced == null && !seekReply && chosen.Visits < minimum)
                        rolloutSeed = (int)(Mix(trialSalt ^ ((ulong)node.Id << 32) ^ Mix((ulong)chosen.Visits)) >> 33);
                    bool warmup = chosen.Visits < minimum || chosen.Target == null;
                    var parent = node;
                    var phase = simulation.State.phase;
                    trail.Add(new Step(node, chosen, hint: line));
                    node = Follow(node, chosen);
                    if (seekReply)
                    {
                        if (deepReview && reachedOpponent && node.Samples == 0)
                        {
                            if (UsesHierarchy(parent, options)) node = FinishExpansion(parent, phase, node);
                            break;
                        }
                    }
                    else if (warmup || line != null)
                    {
                        node = FinishExpansion(parent, phase, node, line: line);
                        break;
                    }
                }
            }

            node = FollowForced(node, trail, cancellation, forRollout: true);
            // Record the chosen edge at public events and filtered decisions before starting the rollout.
            while (node.Kind == "chance" || node.HasActiveFilter)
            {
                CheckSampleBudget(cancellation, deadline);
                bool chance = node.Kind == "chance";
                var phase = simulation.State.phase;
                var edge = chance ? SampleChance(node, ChanceSeed(rolloutSeed)) : Select(node, options);
                trail.Add(new Step(node, edge, natural: chance));
                var next = chance ? edge.Target : Follow(node, edge);
                if (!chance && UsesHierarchy(node, options)) next = FinishExpansion(node, phase, next);
                node = FollowForced(next, trail, cancellation, forRollout: true);
            }
            bool reuse = UsesHierarchy(focus, options);
            if (reuse) RememberTurns(trail, cancellation, deadline);
            Rollout(node.Depth, rolloutSeed, cancellation, deadline, reuse);
            simulation.Score(ownSeat, score);
            int own = score.total;
            simulation.Score(1 - ownSeat, score);
            int rival = score.total;
            simulation.Evaluate(utilities);
            var result = new Stats();
            result.Add(own, rival, own > rival || own == rival && simulation.State.order[0] == ownSeat, utilities);
            return new Sample(node, trail, result, reuse, verify);

            Node FinishExpansion(Node start, Phase phase, Node next, bool compareTurn = false, TurnLine line = null)
            {
                bool hierarchical = UsesHierarchy(start, options);
                int remaining = deepReview ? ReplyReviewDepth - reviewDecisions : int.MaxValue;
                if (start.FinalDraft && (includeFirstPlacement || hierarchical))
                    return FollowOpeningPlacement(next, start.Seat, options, trail, cancellation, deadline, remaining,
                        suggestTurn: !seekReply && forced == null);
                return SampleSettlement(start, phase, next, options, trail, cancellation, deadline,
                    compareTurn || hierarchical && (phase == Phase.Playing || phase == Phase.Draft), remaining, line);
            }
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
            if (sample.TrackTurns) RecordTurnResults(sample);
            if (sample.TrackTurns && sample.Review) RecordReviews(sample.Trail);
            RefreshAncestors(sample.Leaf, sample.Trail, sample.TrackTurns);
        }

        // Chance frequencies come only from natural draws. Manual conditional samples
        // improve an outcome's estimate without changing its probability at the parent.
        void RefreshAncestors(Node leaf, List<Step> trail, bool trackTurns)
        {
            var affected = new HashSet<Node> { leaf };
            foreach (var step in trail) affected.Add(step.Node);
            RefreshAncestors(affected, trackTurns);
        }

        void RefreshAncestors(HashSet<Node> affected, bool trackTurns = true, bool restrictionsChanged = false)
        {
            var pending = new Queue<Node>(affected);
            while (pending.Count > 0)
            {
                var current = pending.Dequeue();
                if (current.Parent != null && affected.Add(current.Parent)) pending.Enqueue(current.Parent);
                if (current.OtherParents == null) continue;
                foreach (var parent in current.OtherParents)
                    if (affected.Add(parent)) pending.Enqueue(parent);
            }

            foreach (var node in affected.OrderByDescending(node => node.Depth))
            {
                if (restrictionsChanged && node.Placement)
                {
                    turnTrials.Remove(node);
                    if (replyBooks.TryGetValue(node, out var book))
                    {
                        book.LastReview = 0;
                        book.Reviews = 0;
                    }
                }
                RefreshEstimate(node);
                if (trackTurns || node.Placement && replyBooks.ContainsKey(node)) UpdateBook(node);
            }
        }

        void RefreshEstimate(Node node)
        {
            // Direct rollouts from older samples may have used actions outside the current filter.
            node.Estimate = node.HasActiveFilter ? default : node.Direct;
            foreach (var edge in node.Edges)
                if (node.Allows(edge) && edge.Target != null)
                    node.Estimate.Mix(edge.Target.Estimate, node.Kind == "chance" ? edge.NaturalVisits : edge.Visits);
            node.Reply = EstimateReply(node);
        }

        List<Edge> SelectionCandidates(Node node, TreeOptions options)
        {
            double visits = node.Samples;
            if (node.Placement && UsesHierarchy(node, options)) visits /= options.MinimumSamples;
            int width = node.Subaction && UsesHierarchy(node, options)
                ? 2 + (int)Math.Sqrt(visits / options.SubactionMinimumSamples)
                : node.ResourceOrGarden && node.Edges.Count <= 10 ? node.Edges.Count :
                Math.Min(node.Edges.Count, 3 + (int)(1.6 * Math.Sqrt(visits)));
            var candidates = node.Edges.Where(edge => node.Allows(edge) && edge.Open).ToList();
            if (node.HasActiveFilter)
            {
                candidates.AddRange(node.Edges.Where(edge => node.Allows(edge) && !edge.Open));
            }
            else if (candidates.Count < width)
            {
                var unopened = node.Edges.Where(edge => node.Allows(edge) && !edge.Open).OrderByDescending(edge => edge.OrderPriority);
                if (node.Placement && UsesHierarchy(node, options))
                    AddDiversePlacements(node, candidates, unopened.ToList(), width);
                else candidates.AddRange(unopened.Take(width - candidates.Count));
            }
            return candidates;
        }

        int MinimumFor(Node node, TreeOptions options) =>
            node.Subaction && UsesHierarchy(node, options) ? options.SubactionMinimumSamples : options.MinimumSamples;

        Edge Select(Node node, TreeOptions options, bool exploreLowerRank = false) =>
            Select(node, options, exploreLowerRank, false, out _);

        Edge Select(Node node, TreeOptions options, bool exploreLowerRank, bool suggestTurn, out TurnLine line)
        {
            line = null;
            RestorePriorities(node);
            var candidates = SelectionCandidates(node, options);
            var least = LeastVisited(candidates);
            if (suggestTurn && !exploreLowerRank && least.Visits == 0 && node.Placement && UsesHierarchy(node, options))
                return TryTurnLine(node, candidates, out line) ?? least;
            int minimum = MinimumFor(node, options);
            if (least.Visits < minimum)
                return least;

            if (ReducesExploration(node, options))
            {
                var revisit = KeepCompetitive(candidates, minimum, node.Seat == ownSeat);
                if (revisit != null)
                {
                    if (node.Samples % ReplyRevisitInterval == 0) return revisit;
                    least = LeastVisited(candidates);
                }
            }
            if (exploreLowerRank)
                return candidates.OrderBy(edge => edge.OrderPriority).Take((candidates.Count + 2) / 3)
                    .OrderBy(edge => edge.Visits).First();
            double exploration = node.Subaction && UsesHierarchy(node, options)
                ? options.SubactionExplorationRate : options.ExplorationRate;
            if ((NextRandom() >> 11) * (1.0 / (1UL << 53)) < exploration) return least;

            var endgame = GetSolvedEndgame(node);
            if (endgame?.Moves.Length > 0)
                return node.Edges.Find(edge => edge.Move.Equals(endgame.Moves[0]));

            // A newly filtered child may have visits but no compatible results yet.
            var unmeasured = candidates.Find(edge => edge.Target.Estimate.Weight == 0);
            if (unmeasured != null) return unmeasured;

            var goal = node.Seat == ownSeat ? ownGoal : opponentGoal;
            double Mean(Edge edge) => goal == DuelGoal.WinRate
                ? ReplyUtility(node, edge)
                : edge.Target.Estimate.Mean(node.Seat);
            double Error(Edge edge) => edge.Target.Estimate.UtilityError(node.Seat);
            bool BetterTiedReply(Edge edge, Edge incumbent)
            {
                if (goal != DuelGoal.WinRate) return false;
                var reply = DecisionReply(node, edge);
                var other = DecisionReply(node, incumbent);
                return reply.WinRate is double rate && rate == other.WinRate &&
                    CompareReplyMargins(reply, other, node.Seat == ownSeat) > 0;
            }
            var best = candidates[0];
            double bestMean = Mean(best);
            foreach (var edge in candidates)
            {
                double mean = Mean(edge);
                if (mean > bestMean || mean == bestMean && BetterTiedReply(edge, best))
                {
                    best = edge;
                    bestMean = mean;
                }
            }
            // With overlapping intervals, give uncertain alternatives a larger exploration bonus.
            double lower = bestMean - 1.96 * Error(best);
            double log = Math.Log(Math.Max(2, node.Samples));
            double BestValue(Edge edge)
            {
                double bonus = preset.exploration * Math.Sqrt(log / edge.Visits);
                double error = Error(edge);
                if (edge != best && Mean(edge) + 1.96 * error >= lower && !double.IsInfinity(error) && !double.IsNaN(error))
                    bonus += Math.Min(.5, error);
                return Mean(edge) + bonus;
            }
            Edge selected = candidates[0];
            double selectedValue = BestValue(selected);
            foreach (var edge in candidates)
            {
                double value = BestValue(edge);
                if (value <= selectedValue && !(value == selectedValue && BetterTiedReply(edge, selected))) continue;
                selected = edge;
                selectedValue = value;
            }
            return selected;
        }

        bool ReducesExploration(Node node, TreeOptions options) =>
            PrunesReplies(node) || node.Placement && UsesHierarchy(node, options);

        void RestorePriorities(Node node)
        {
            if (!node.RestorePriorities) return;
            // Refresh the archived heuristic order as each decision is reached.
            node.RestorePriorities = false;
            if (node.Edges.Count > 1)
            {
                bool refine = simulation.HasAnalysisContinuation();
                if (refine || node.ResourceOrGarden && node.Hand is >= 1 and <= 12)
                    foreach (var edge in node.Edges)
                        edge.Priority = simulation.MoveValue(edge.Move) +
                            (refine ? simulation.AnalysisContinuationAdjustment(edge.Move) : 0);
            }
            PrioritizeSettlementAlternative(node);
        }

        static Edge LeastVisited(List<Edge> candidates)
        {
            var least = candidates[0];
            foreach (var edge in candidates)
                if (LessVisited(edge, least)) least = edge;
            return least;
        }

        static bool LessVisited(Edge edge, Edge other) =>
            (edge.Visits, -edge.OrderPriority).CompareTo((other.Visits, -other.OrderPriority)) < 0;

        int ChanceSeed(int seed) => ChanceSeed(simulation.State, seed);

        static int ChanceSeed(State state, int seed)
        {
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
            return ConnectChance(node, room, seed);
        }

        Edge ConnectChance(Node node, int room, int seed, int[] roundDice = null)
        {
            var outcome = positionKeys.ReadPublic(simulation.State);
            node.Outcomes ??= new Dictionary<CastlePosition, Edge>();
            if (node.Outcomes.TryGetValue(outcome, out var edge))
            {
                ReplayForced(edge);
                return edge;
            }
            int link = ++nextLink;
            edge = DescribeChance(link, "chance:" + link, room, seed, roundDice);
            Connect(node, edge, outcome);
            node.Edges.Add(edge);
            node.Outcomes.Add(outcome, edge);
            return edge;
        }

        static void ReplayChance(CastleSimulation target, Edge edge)
        {
            if (edge.RoundDice == null) target.ResolveChance(new Random(edge.ChanceSeed));
            else target.ResolveRoundRoll(edge.RoundDice);
        }

        Edge DescribeChance(int link, string id, int room, int seed, int[] roundDice = null)
        {
            string label = chanceLabel?.Invoke(simulation.State, room);
            string asset = chanceLabel != null && room >= 0 &&
                Catalog.Cards.TryGetValue(simulation.State.rooms[room], out var card) ? card.Asset : null;
            return new Edge(link, id, label, asset) { ChanceSeed = seed, RoundDice = roundDice };
        }

        int ReadRolloutMoves(int depth, bool settleGardens)
        {
            Node node = null;
            if (closedBranchesByDepth.ContainsKey(depth))
                positions.TryGetValue((depth, positionKeys.ReadPublic(simulation.State)), out node);
            if (node?.HasActiveFilter == true)
            {
                int allowed = 0;
                foreach (var edge in node.Edges)
                    if (node.Allows(edge)) moves[allowed++] = edge.Move;
                return allowed;
            }

            if (placementFilters.Count > 0 && CastleDuelTurn.AtPlacement(simulation.State))
            {
                var state = simulation.State;
                int hand = (state.round - 1) * 6 + state.turn + 1;
                if (placementFilters.TryGetValue((hand, state.active), out var filter))
                {
                    simulation.FillAnalysisChoices(choices, prioritizeParallelIncome);
                    int allowed = 0;
                    foreach (var choice in choices)
                    {
                        var move = new CastleMove(choice);
                        if (PlacementOf(move) is { } placement && filter.Contains(placement) &&
                            (node == null || !node.Edges.Exists(edge => edge.Closed && edge.Move.Equals(move))))
                            moves[allowed++] = move;
                    }
                    if (allowed > 0) return allowed;
                }
            }

            int count;
            if (settleGardens)
            {
                simulation.FillAnalysisChoices(choices, prioritizeParallelIncome);
                count = choices.Count;
                for (int i = 0; i < count; i++) moves[i] = new CastleMove(choices[i]);
            }
            else count = simulation.WriteMoves(moves, rollout: true);
            if (node == null || !closedBranchesByDepth.ContainsKey(depth)) return count;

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

        void Rollout(int depth, int seed, CancellationToken cancellation, long deadline, bool reuse)
        {
            var noise = new Random(seed);
            gardenPlan.Clear();
            int gardenMove = 0;
            Span<int> indices = stackalloc int[4];
            Span<double> values = stackalloc double[4];
            for (; !simulation.IsTerminal; depth++)
            {
                CheckSampleBudget(cancellation, deadline);
                if (simulation.IsChance)
                {
                    simulation.ResolveChance(new Random(ChanceSeed(seed)));
                    continue;
                }
                bool settleGardens = ownGoal == DuelGoal.WinRate && opponentGoal == DuelGoal.WinRate &&
                    (gardenMove < gardenPlan.Count || CastleRoundGardenSettlement.Applies(simulation.State));
                int count = ReadRolloutMoves(depth, settleGardens);
                if (count == 0) throw new InvalidOperationException("模拟局面没有合法动作。");
                if (settleGardens && TryApplyGardenPlan(count, ref gardenMove, cancellation, deadline)) continue;
                bool analysisRefine = count > 1 && simulation.HasAnalysisContinuation();
                bool refine = analysisRefine || count > 1 && simulation.HasContinuation(true);
                var prices = reuse && count > 1 && CastleDuelTurn.AtPlacement(simulation.State)
                    ? PlacementValues(count) : null;
                var position = reuse && refine ? positionKeys.ReadPublic(simulation.State) : null;
                bool noisy = noise.NextDouble() < preset.noiseProbability;
                int length = 0, limit = refine ? 4 : 1;
                for (int i = 0; i < count; i++)
                {
                    double value = (prices == null ? simulation.MoveValue(moves[i]) : prices[i]) +
                        (noisy ? preset.noiseAmplitude * noise.NextDouble() : 0);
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
                    double adjustment = refine ? ContinuationValue(position, move, analysisRefine) : 0;
                    double value = values[i] + adjustment;
                    if (value <= bestValue) continue;
                    best = indices[i];
                    bestValue = value;
                }
                simulation.Apply(moves[best]);
            }
        }

        bool TryApplyGardenPlan(int count, ref int index, CancellationToken cancellation, long deadline)
        {
            var legal = moves.AsSpan(0, count);
            if (index < gardenPlan.Count)
            {
                var planned = gardenPlan[index++];
                foreach (var move in legal)
                {
                    if (!move.Equals(planned)) continue;
                    simulation.Apply(move);
                    return true;
                }
            }

            index = 0;
            gardenPlan.Clear();
            if (count < 2) return false;
            gardenSettlement ??= new CastleRoundGardenSettlement(preset, simplifyCourtierActions,
                collapseEquivalentCardChoices, collapseEquivalentCourtierChoices);
            if (!gardenSettlement.Plan(simulation, legal, gardenPlan, cancellation, deadline, prioritizeParallelIncome))
                return false;
            simulation.Apply(gardenPlan[index++]);
            return true;
        }
    }
}

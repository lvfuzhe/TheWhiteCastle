using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace PortableBoardAi
{
    public interface IMctsState<TState, TMove>
    {
        bool IsTerminal { get; }
        bool IsChance { get; }
        int PlayerToMove { get; }
        void CopyFrom(TState source);
        void SampleHidden(Random random);
        void ResolveChance(Random random);
        int WriteMoves(TMove[] destination);
        void Apply(TMove move);
        double MoveValue(TMove move);
        void Evaluate(double[] utilities);
    }

    public sealed class MctsSearch<TState, TMove>
        where TState : class, IMctsState<TState, TMove>
        where TMove : struct, IEquatable<TMove>
    {
        private struct Node
        {
            public int Scope, FirstEdge, EdgeCount, Visits;
        }

        private struct Edge
        {
            public TMove Move;
            public int Target, Next, Visits;
        }

        internal readonly struct RootCandidate
        {
            public readonly TMove Move;
            public readonly double Heuristic, OrderBonus;
            public readonly int? ExpansionOrder;
            public readonly int Visits;
            public readonly double? MeanReturn;

            internal RootCandidate(TMove move, double heuristic, double bonus, int? order, int visits, double? mean)
            {
                Move = move;
                Heuristic = heuristic;
                OrderBonus = bonus;
                ExpansionOrder = order;
                Visits = visits;
                MeanReturn = mean;
            }
        }

        private readonly TState simulation;
        private readonly TMove[] moves;
        private readonly int[] path;
        private readonly Func<TState, object> positionKey;
        private readonly Func<TMove, bool> endsTurn;
        private readonly Func<TState, TMove, TMove, bool> preferWhenClose;
        private readonly Func<TState, bool, bool> canRefine;
        private readonly Func<TState, TMove, double> refineMove;
        private readonly Func<TState, TMove, double> refineRootMove;
        private readonly Func<TState, TMove, double> orderRootMove;
        private readonly Dictionary<(int Scope, int Depth, object Position), int> transpositions =
            new Dictionary<(int Scope, int Depth, object Position), int>();
        private readonly double[] utilities;
        private readonly int playerCount, treeDepth, rolloutSteps;
        private readonly double exploration, noiseProbability, noiseAmplitude;
        private Node[] nodes = Array.Empty<Node>();
        private Edge[] edges = Array.Empty<Edge>();
        private double[] totals = Array.Empty<double>();
        private int nodeCount, edgeCount;
        public int CompletedIterations { get; private set; }
        internal int TranspositionHits { get; private set; }
        internal int MaximumDepth { get; private set; }

        public MctsSearch(Func<TState> createBuffer, int playerCount, int maxMoves,
            int treeDepth = 16, int rolloutSteps = 22, double exploration = 0.75,
            double noiseProbability = 0.10, double noiseAmplitude = 0.5,
            Func<TState, object> positionKey = null, Func<TMove, bool> endsTurn = null,
            Func<TState, TMove, TMove, bool> preferWhenClose = null,
            Func<TState, bool, bool> canRefine = null, Func<TState, TMove, double> refineMove = null,
            Func<TState, TMove, double> refineRootMove = null, Func<TState, TMove, double> orderRootMove = null)
        {
            if (createBuffer == null) throw new ArgumentNullException(nameof(createBuffer));
            if (playerCount < 2) throw new ArgumentOutOfRangeException(nameof(playerCount));
            if (maxMoves < 1) throw new ArgumentOutOfRangeException(nameof(maxMoves));
            if (treeDepth < 1) throw new ArgumentOutOfRangeException(nameof(treeDepth));
            if (rolloutSteps < 0) throw new ArgumentOutOfRangeException(nameof(rolloutSteps));
            if (!(exploration >= 0) || double.IsInfinity(exploration))
                throw new ArgumentOutOfRangeException(nameof(exploration));
            if (!(noiseProbability >= 0 && noiseProbability <= 1))
                throw new ArgumentOutOfRangeException(nameof(noiseProbability));
            if (!(noiseAmplitude >= 0) || double.IsInfinity(noiseAmplitude))
                throw new ArgumentOutOfRangeException(nameof(noiseAmplitude));

            simulation = createBuffer() ?? throw new ArgumentException("The state buffer is missing.", nameof(createBuffer));
            this.playerCount = playerCount;
            this.treeDepth = treeDepth;
            this.rolloutSteps = rolloutSteps;
            this.exploration = exploration;
            this.noiseProbability = noiseProbability;
            this.noiseAmplitude = noiseAmplitude;
            this.positionKey = positionKey;
            this.endsTurn = endsTurn;
            this.preferWhenClose = preferWhenClose;
            this.canRefine = canRefine;
            this.refineMove = refineMove;
            this.refineRootMove = refineRootMove;
            this.orderRootMove = orderRootMove;
            moves = new TMove[maxMoves];
            path = new int[checked(treeDepth + 1)];
            utilities = new double[playerCount];
        }

        public bool TryFindMove(TState snapshot, int iterations, int seed, out TMove move,
            bool sampleHidden = true, int milliseconds = 0, CancellationToken cancellation = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (ReferenceEquals(snapshot, simulation)) throw new ArgumentException("Use a detached snapshot.", nameof(snapshot));
            if (iterations < 0) throw new ArgumentOutOfRangeException(nameof(iterations));
            if (milliseconds < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
            cancellation.ThrowIfCancellationRequested();
            CompletedIterations = 0;
            TranspositionHits = MaximumDepth = nodeCount = edgeCount = 0;
            transpositions.Clear();
            move = default;
            if (snapshot.IsTerminal || snapshot.IsChance) return false;

            var started = Stopwatch.GetTimestamp();
            long deadline = milliseconds == 0 ? long.MaxValue :
                started + (long)(milliseconds * (Stopwatch.Frequency / 1000.0));
            var random = new Random(seed);
            var rootPlayer = snapshot.PlayerToMove;
            simulation.CopyFrom(snapshot);
            var count = ReadMoves();
            move = BestHeuristicMove(count, random, false);
            if (count == 1 || iterations == 0) return true;

            var requiredNodes = checked(iterations + 1);
            if (nodes.Length < requiredNodes)
            {
                nodes = new Node[requiredNodes];
                edges = new Edge[requiredNodes];
                totals = new double[checked(requiredNodes * playerCount)];
            }
            nodeCount = 1;
            nodes[0] = default;
            for (var iteration = 0; iteration < iterations; iteration++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (Stopwatch.GetTimestamp() >= deadline) break;

                simulation.CopyFrom(snapshot);
                if (sampleHidden) simulation.SampleHidden(random);

                var node = 0;
                var depth = 0;
                while (depth < treeDepth && !simulation.IsTerminal && !simulation.IsChance)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (Stopwatch.GetTimestamp() >= deadline) break;
                    var wideningLimit = 3 + (int)(1.6 * Math.Sqrt(nodes[node].Visits));
                    var edge = nodes[node].EdgeCount < wideningLimit ? Expand(node, depth + 1) : 0;
                    if (edge != 0)
                    {
                        path[depth++] = edge;
                        break;
                    }
                    edge = BestEdge(node, simulation.PlayerToMove);
                    simulation.Apply(edges[edge].Move);
                    path[depth++] = edge;
                    node = edges[edge].Target;
                }

                for (var step = 0; step < rolloutSteps && !simulation.IsTerminal; step++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (Stopwatch.GetTimestamp() >= deadline) break;
                    if (simulation.IsChance) simulation.ResolveChance(random);
                    else simulation.Apply(BestHeuristicMove(ReadMoves(), random, true));
                }
                if (Stopwatch.GetTimestamp() >= deadline) break;
                simulation.Evaluate(utilities);
                CompletedIterations++;
                MaximumDepth = Math.Max(MaximumDepth, depth);
                nodes[0].Visits++;
                for (var index = 0; index < depth; index++)
                {
                    var visited = path[index];
                    edges[visited].Visits++;
                    nodes[edges[visited].Target].Visits++;
                    for (var seat = 0; seat < playerCount; seat++)
                        totals[visited * playerCount + seat] += utilities[seat];
                }
            }

            simulation.CopyFrom(snapshot);
            var best = PlanEdge(0, rootPlayer);
            if (best != 0) move = edges[best].Move;
            return true;
        }

        internal void AppendPlan(TState snapshot, TMove first, List<TMove> plan, Func<TMove, bool> endsTurn,
            int maxMoves, CancellationToken cancellation)
        {
            simulation.CopyFrom(snapshot);
            int player = simulation.PlayerToMove;
            int edge = nodeCount == 0 ? 0 : FindEdge(0, first);
            int node = edge == 0 ? -1 : edges[edge].Target;
            AppendLine(first,node,player,plan,endsTurn,maxMoves,cancellation);
        }

        void AppendLine(TMove first,int node,int player,List<TMove> plan,Func<TMove,bool> endsTurn,
            int maxMoves,CancellationToken cancellation)
        {
            TMove move = first;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                plan.Add(move);
                if (endsTurn(move) || plan.Count >= maxMoves) return;
                simulation.Apply(move);
                if (simulation.IsTerminal || simulation.IsChance || simulation.PlayerToMove != player) return;
                int count = ReadMoves();
                int child = node < 0 ? 0 : PlanEdge(node, player);
                // The plan is built from the observed position. Only use a
                // cached branch when its action is still available here.
                if (child != 0 && Array.IndexOf(moves, edges[child].Move, 0, count) >= 0)
                {
                    move = edges[child].Move;
                    node = edges[child].Target;
                }
                else
                {
                    move = BestHeuristicMove(count, null, false);
                    node = -1;
                }
            }
        }

        internal readonly struct PlanChoice
        {
            public readonly TMove Move;
            public readonly int Visits;
            public readonly double? MeanReturn;

            internal PlanChoice(TMove move,int visits,double? mean)
            {
                Move = move;
                Visits = visits;
                MeanReturn = mean;
            }
        }

        internal PlanChoice[] ReadPlanChoices(TState root,IReadOnlyList<TMove> prefix)
        {
            int node = ReplayPlanPrefix(root,prefix);
            int count = ReadMoves();
            var choices = new PlanChoice[count];
            for (int i=0; i<count; i++)
            {
                int edge = node < 0 ? 0 : FindEdge(node,moves[i]);
                int visits = edge == 0 ? 0 : edges[edge].Visits;
                choices[i] = new PlanChoice(moves[i],visits,visits == 0 ? (double?)null : Mean(edge,root.PlayerToMove));
            }
            return choices;
        }

        internal bool TryAppendAlternative(TState root,IReadOnlyList<TMove> prefix,TMove move,List<TMove> plan,
            Func<TMove,bool> endsTurn,int maxMoves,CancellationToken cancellation)
        {
            int node = ReplayPlanPrefix(root,prefix);
            int edge = node < 0 ? 0 : FindEdge(node,move);
            int count = ReadMoves();
            if (edge == 0 || edges[edge].Visits == 0 || Array.IndexOf(moves,move,0,count) < 0) return false;
            AppendLine(move,edges[edge].Target,root.PlayerToMove,plan,endsTurn,maxMoves,cancellation);
            return true;
        }

        int ReplayPlanPrefix(TState root,IReadOnlyList<TMove> prefix)
        {
            simulation.CopyFrom(root);
            int node = nodeCount == 0 ? -1 : 0;
            foreach (var move in prefix)
            {
                int count = ReadMoves();
                if (Array.IndexOf(moves,move,0,count) < 0)
                    throw new InvalidOperationException("The plan prefix contains an unavailable move.");
                int edge = node < 0 ? 0 : FindEdge(node,move);
                node = edge == 0 ? -1 : edges[edge].Target;
                simulation.Apply(move);
                if (simulation.IsTerminal || simulation.IsChance || simulation.PlayerToMove != root.PlayerToMove)
                    throw new InvalidOperationException("The plan prefix crossed a turn boundary.");
            }
            return node;
        }

        internal RootCandidate[] ReadRoot(TState root)
        {
            simulation.CopyFrom(root);
            int count = ReadMoves();
            var order = new Dictionary<int,int>();
            if (nodeCount > 0)
            {
                int ordinal = nodes[0].EdgeCount;
                for (int edge = nodes[0].FirstEdge; edge != 0; edge = edges[edge].Next)
                    order.Add(edge,ordinal--);
            }
            var result = new RootCandidate[count];
            for (int i = 0; i < count; i++)
            {
                var move = moves[i];
                int edge = nodeCount > 0 ? FindEdge(0,move) : 0;
                int visits = edge == 0 ? 0 : edges[edge].Visits;
                result[i] = new RootCandidate(move,simulation.MoveValue(move),orderRootMove?.Invoke(simulation,move) ?? 0,
                    edge == 0 ? (int?)null : order[edge],visits,visits == 0 ? (double?)null : Mean(edge,root.PlayerToMove));
            }
            return result;
        }

        private int FindEdge(int parent, TMove move)
        {
            for (int edge = nodes[parent].FirstEdge; edge != 0; edge = edges[edge].Next)
                if (edges[edge].Move.Equals(move)) return edge;
            return 0;
        }

        private int PlanEdge(int parent, int player)
        {
            int best = 0;
            for (int edge = nodes[parent].FirstEdge; edge != 0; edge = edges[edge].Next)
                if (edges[edge].Visits != 0 && (best == 0 || edges[edge].Visits > edges[best].Visits ||
                    (edges[edge].Visits == edges[best].Visits && Mean(edge, player) > Mean(best, player))))
                    best = edge;
            if (preferWhenClose == null || best == 0 || edges[best].Visits < 8) return best;
            for (int edge = nodes[parent].FirstEdge; edge != 0; edge = edges[edge].Next)
                if (edges[edge].Visits >= 8 && Math.Abs(Mean(edge, player) - Mean(best, player)) <= .015 &&
                    preferWhenClose(simulation, edges[edge].Move, edges[best].Move))
                    return edge;
            return best;
        }

        private int ReadMoves()
        {
            var count = simulation.WriteMoves(moves);
            if (count < 1 || count > moves.Length)
                throw new InvalidOperationException("A decision state must write one or more legal moves within the buffer.");
            return count;
        }

        private TMove BestHeuristicMove(int count, Random random, bool allowNoise)
        {
            var useNoise = allowNoise && noiseProbability > 0 && random.NextDouble() < noiseProbability;
            return moves[SelectHeuristic(count, -1, useNoise ? random : null, allowNoise)];
        }

        private int SelectHeuristic(int count, int parent, Random noise, bool rollout)
        {
            // Only the shortlist needs rule lookahead. Other moves remain available
            // as later expansions, and rollout work is bounded independently of branching.
            int limit = count > 1 && refineMove != null && canRefine(simulation, rollout) ? 4 : 1;
            Span<int> indices = stackalloc int[4];
            Span<double> values = stackalloc double[4];
            int shortlisted = 0;
            for (var index = 0; index < count; index++)
            {
                var move = moves[index];
                if (parent >= 0 && FindEdge(parent, move) != 0) continue;
                var value = simulation.MoveValue(move);
                if (parent == 0 && orderRootMove != null)
                    value += orderRootMove(simulation,move);
                if (noise != null) value += noiseAmplitude * noise.NextDouble();
                int slot = Math.Min(shortlisted, limit - 1);
                if (shortlisted == limit && value <= values[slot]) continue;
                while (slot > 0 && value > values[slot - 1])
                {
                    indices[slot] = indices[slot - 1];
                    values[slot] = values[slot - 1];
                    slot--;
                }
                indices[slot] = index;
                values[slot] = value;
                shortlisted = Math.Min(shortlisted + 1, limit);
            }
            if (shortlisted == 0) return -1;
            int bestIndex = indices[0];
            if (limit == 1 || shortlisted == 1) return bestIndex;
            var refine = !rollout && parent <= 0 && refineRootMove != null ? refineRootMove : refineMove;
            double bestValue = double.NegativeInfinity;
            for (int slot = 0; slot < shortlisted; slot++)
            {
                int index = indices[slot];
                double value = values[slot] + refine(simulation, moves[index]);
                if (value <= bestValue) continue;
                bestValue = value;
                bestIndex = index;
            }
            return bestIndex;
        }

        private int Expand(int parent, int depth)
        {
            var count = ReadMoves();
            if (nodes[parent].EdgeCount >= count) return 0;
            int bestIndex = SelectHeuristic(count, parent, null, false);
            if (bestIndex < 0) return 0;

            var selected = moves[bestIndex];
            simulation.Apply(selected);
            int scope = nodes[parent].Scope;
            int target = nodeCount;
            if (endsTurn?.Invoke(selected) == true) scope = target;
            else if (positionKey != null && !simulation.IsTerminal && !simulation.IsChance)
            {
                // Equal-depth keys keep the graph acyclic and give shared
                // decisions the same remaining search horizon.
                var key = (scope, depth, positionKey(simulation));
                if (transpositions.TryGetValue(key, out target)) TranspositionHits++;
                else
                {
                    target = nodeCount;
                    transpositions.Add(key, target);
                }
            }
            if (target == nodeCount) nodes[nodeCount++] = new Node { Scope = scope };
            var created = ++edgeCount;
            edges[created] = new Edge { Move = selected, Target = target, Next = nodes[parent].FirstEdge };
            Array.Clear(totals, created * playerCount, playerCount);
            nodes[parent].FirstEdge = created;
            nodes[parent].EdgeCount++;
            return created;
        }

        private int BestEdge(int parent, int player)
        {
            var best = 0;
            var bestValue = double.NegativeInfinity;
            var parentLog = Math.Log(nodes[parent].Visits);
            for (var edge = nodes[parent].FirstEdge; edge != 0; edge = edges[edge].Next)
            {
                var value = Mean(edge, player) + exploration * Math.Sqrt(parentLog / edges[edge].Visits);
                if (value <= bestValue) continue;
                bestValue = value;
                best = edge;
            }
            if (best == 0) throw new InvalidOperationException("A visited decision node has no selectable child.");
            return best;
        }

        private double Mean(int edge, int player) => totals[edge * playerCount + player] / edges[edge].Visits;
    }
}

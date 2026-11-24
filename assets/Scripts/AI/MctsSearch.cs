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
            public TMove Move;
            public int FirstChild, NextSibling, ChildCount, Visits;
        }

        private readonly TState simulation;
        private readonly TMove[] moves;
        private readonly int[] path;
        private readonly double[] utilities;
        private readonly int playerCount, treeDepth, rolloutSteps;
        private readonly double exploration, noiseProbability, noiseAmplitude;
        private Node[] nodes = Array.Empty<Node>();
        private double[] totals = Array.Empty<double>();
        private int nodeCount;
        public int CompletedIterations { get; private set; }

        public MctsSearch(Func<TState> createBuffer, int playerCount, int maxMoves,
            int treeDepth = 16, int rolloutSteps = 22, double exploration = 0.75,
            double noiseProbability = 0.10, double noiseAmplitude = 0.5)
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
            nodeCount = 0;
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
                totals = new double[checked(requiredNodes * playerCount)];
            }
            nodeCount = 1;
            nodes[0] = default;
            Array.Clear(totals, 0, playerCount);
            path[0] = 0;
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
                    var child = nodes[node].ChildCount < wideningLimit ? Expand(node) : 0;
                    var expanded = child != 0;
                    if (!expanded) child = BestChild(node, simulation.PlayerToMove);
                    simulation.Apply(nodes[child].Move);
                    path[++depth] = child;
                    node = child;
                    if (expanded) break;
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
                for (var index = 0; index <= depth; index++)
                {
                    var visited = path[index];
                    nodes[visited].Visits++;
                    for (var seat = 0; seat < playerCount; seat++)
                        totals[visited * playerCount + seat] += utilities[seat];
                }
            }

            var best = MostVisitedChild(0, rootPlayer);
            if (best != 0) move = nodes[best].Move;
            return true;
        }

        internal void AppendPlan(TState snapshot, TMove first, List<TMove> plan, Func<TMove, bool> endsTurn,
            int maxMoves, CancellationToken cancellation)
        {
            simulation.CopyFrom(snapshot);
            int player = simulation.PlayerToMove;
            int node = nodeCount == 0 ? -1 : FindChild(0, first);
            TMove move = first;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                plan.Add(move);
                if (endsTurn(move) || plan.Count >= maxMoves) return;
                simulation.Apply(move);
                if (simulation.IsTerminal || simulation.IsChance || simulation.PlayerToMove != player) return;
                int count = ReadMoves();
                int child = node < 0 ? 0 : MostVisitedChild(node, player);
                // The plan is built from the observed position. Only use a
                // cached branch when its action is still available here.
                if (child != 0 && Array.IndexOf(moves, nodes[child].Move, 0, count) >= 0)
                {
                    move = nodes[child].Move;
                    node = child;
                }
                else
                {
                    move = BestHeuristicMove(count, null, false);
                    node = -1;
                }
            }
        }

        private int FindChild(int parent, TMove move)
        {
            for (int child = nodes[parent].FirstChild; child != 0; child = nodes[child].NextSibling)
                if (nodes[child].Move.Equals(move)) return child;
            return -1;
        }

        private int MostVisitedChild(int parent, int player)
        {
            int best = 0;
            for (int child = nodes[parent].FirstChild; child != 0; child = nodes[child].NextSibling)
                if (nodes[child].Visits != 0 && (best == 0 || nodes[child].Visits > nodes[best].Visits ||
                    (nodes[child].Visits == nodes[best].Visits && Mean(child, player) > Mean(best, player))))
                    best = child;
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
            var bestIndex = 0;
            var bestValue = double.NegativeInfinity;
            for (var index = 0; index < count; index++)
            {
                var value = simulation.MoveValue(moves[index]);
                if (useNoise) value += noiseAmplitude * random.NextDouble();
                if (value <= bestValue) continue;
                bestValue = value;
                bestIndex = index;
            }
            return moves[bestIndex];
        }

        private int Expand(int parent)
        {
            var count = ReadMoves();
            if (nodes[parent].ChildCount >= count) return 0;
            var bestIndex = -1;
            var bestValue = double.NegativeInfinity;
            for (var index = 0; index < count; index++)
            {
                var move = moves[index];
                if (FindChild(parent, move) >= 0) continue;
                var value = simulation.MoveValue(move);
                if (value <= bestValue) continue;
                bestValue = value;
                bestIndex = index;
            }
            if (bestIndex < 0) return 0;

            var created = nodeCount++;
            nodes[created] = new Node { Move = moves[bestIndex], NextSibling = nodes[parent].FirstChild };
            Array.Clear(totals, created * playerCount, playerCount);
            nodes[parent].FirstChild = created;
            nodes[parent].ChildCount++;
            return created;
        }

        private int BestChild(int parent, int player)
        {
            var best = 0;
            var bestValue = double.NegativeInfinity;
            var parentLog = Math.Log(nodes[parent].Visits);
            for (var child = nodes[parent].FirstChild; child != 0; child = nodes[child].NextSibling)
            {
                var value = Mean(child, player) + exploration * Math.Sqrt(parentLog / nodes[child].Visits);
                if (value <= bestValue) continue;
                bestValue = value;
                best = child;
            }
            if (best == 0) throw new InvalidOperationException("A visited decision node has no selectable child.");
            return best;
        }

        private double Mean(int node, int player) => totals[node * playerCount + player] / nodes[node].Visits;
    }
}

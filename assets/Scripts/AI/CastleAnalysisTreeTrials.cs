using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        const int InitialTurnSamples = 4;
        const int IntermediateTurnSamples = 16;
        const int FinalTurnSamples = 64;
        const int TrialsPerNode = 4;

        sealed class TurnTrial
        {
            public Edge Edge;
            public TurnLine Line;
            public int Played, Won;
            public bool Validated;
            public int Target = InitialTurnSamples;

            // Compare the local acting player's results with this node only.
            // Between checkpoints, finish the current stage. Ordinary search
            // can still revisit any line, even after it loses dedicated trials.
            public bool Pending(double baseline) => Played < Target ||
                Played < FinalTurnSamples && (Won + 1.0) / (Played + 2) + .5 / Math.Sqrt(Played) >= baseline;

            public void StartStage()
            {
                if (Played >= Target) Target = Played < IntermediateTurnSamples ? IntermediateTurnSamples : FinalTurnSamples;
            }
        }

        readonly Dictionary<Node, List<TurnTrial>> turnTrials = new();

        bool NeedsDiscovery(Node node) => !surveyed.Contains(node) ||
            turnTrials.TryGetValue(node, out var trials) && trials.Exists(t => t.Played < InitialTurnSamples && node.Allows(t.Edge));

        TurnTrial PendingTrial(Node node)
        {
            if (!turnTrials.TryGetValue(node, out var trials)) return null;
            double baseline = node.Estimate.Weight == 0 ? .5 : node.Estimate.Wins / node.Estimate.Weight;
            if (node.Seat != ownSeat) baseline = 1 - baseline;
            TurnTrial best = null;
            foreach (var trial in trials)
                if (node.Allows(trial.Edge) && trial.Pending(baseline) &&
                    (best == null || trial.Played < best.Played)) best = trial;
            return best;
        }

        Edge ScheduleTurn(Node node, bool discover, CancellationToken cancellation, long deadline,
            out TurnLine line)
        {
            line = null;
            if (discover && !NeedsDiscovery(node)) return null;
            if (discover && !surveyed.Contains(node)) DiscoverTurns(node, cancellation, deadline);
            while (PendingTrial(node) is { } trial)
            {
                // Repeated trials start at the identical public node. Replay the
                // scratch check again when a subaction could have been closed.
                if (trial.Validated && closedBranchesByDepth.Count == 0 ||
                    EvaluateTurn(node, trial.Edge, trial.Line, ActingMargin(simulation, node.Seat), out _))
                {
                    trial.Validated = true;
                    trial.StartStage();
                    line = trial.Line;
                    return trial.Edge;
                }
                // A closure or filter may have changed since the first visit.
                turnTrials[node].Remove(trial);
            }

            if (turnTrials.TryGetValue(node, out var trials) && trials.Count >= TrialsPerNode) return null;
            var edge = TryTurnLine(node, node.Edges, out line, validate: true);
            if (edge != null) AddTrial(node, edge, line);
            return edge;
        }

        void AddTrial(Node node, Edge edge, TurnLine line)
        {
            if (!turnTrials.TryGetValue(node, out var trials))
                turnTrials.Add(node, trials = new List<TurnTrial>());
            if (trials.Count < TrialsPerNode && !trials.Exists(t => t.Edge == edge &&
                    t.Line.Commands.AsSpan(1).SequenceEqual(line.Commands.AsSpan(1))))
                trials.Add(new TurnTrial { Edge = edge, Line = line });
        }

        // During the draft, a placement cannot be discovered by widening the
        // placement node alone. Route one real trial through an uncovered stock
        // allocation, or revisit a sampled line that still needs local evidence.
        Node RouteOpening(Node node, List<Step> trail, bool discover, TreeOptions options,
            CancellationToken cancellation, long deadline)
        {
            while (node.Hand == 0 && node.Kind == "decision")
            {
                CheckSampleBudget(cancellation, deadline);
                Prepare(node);
                Edge next = null;
                (int Stage, double Score, long Visits, int Concentration) best = default;
                bool maximize = node.Seat == ownSeat;
                double bound = discover ? 0 : CompetitiveBound(node.Edges, options.MinimumSamples, maximize);
                foreach (var edge in node.Edges)
                {
                    if (!node.Allows(edge)) continue;
                    var (stage, score) = Demand(edge.Target);
                    if (stage == 0) continue;
                    if (!discover)
                    {
                        // Only the deeper verification stages can be pruned by
                        // the draft estimate. A new counter may change it.
                        if (IsBehind(edge, options.MinimumSamples, maximize, bound)) continue;
                        score = -Math.Log(1 + edge.Visits) - Math.Min(options.ReplyReviewSamples, edge.Target.Reply.Samples);
                        if (edge == node.Reply.Next) score += options.ReplyReviewSamples;
                    }
                    var rank = (stage, score, -edge.Visits, Concentration(edge));
                    if (next == null || rank.CompareTo(best) > 0)
                    {
                        best = rank;
                        next = edge;
                    }
                }
                if (next == null) break;
                trail.Add(new Step(node, next));
                node = Follow(node, next);
            }
            return node;

            // Cover new stocks first, then each runner-up. Spend remaining
            // discovery slots getting promising lines to four local samples
            // before returning to principal-line checks deeper in the tree.
            (int Stage, double Score) Demand(Node current)
            {
                if (current == null) return discover ? (3, 0) : default;
                if (current.Kind != "decision") return default;
                if (current.Hand != 0)
                {
                    if (!current.Placement) return default;
                    if (!discover) return PendingTrial(current) == null ? default : (1, 0);
                    if (!surveyed.Contains(current)) return (3, 0);
                    if (!turnTrials.TryGetValue(current, out var trials)) return default;
                    double priority = double.NegativeInfinity;
                    foreach (var trial in trials)
                    {
                        if (trial.Played >= InitialTurnSamples || !current.Allows(trial.Edge)) continue;
                        if (trial.Played == 0) return (2, 0);
                        priority = Math.Max(priority, trial.Line.Priority);
                    }
                    return double.IsNegativeInfinity(priority) ? default : (1, priority);
                }
                if (!current.Prepared) return discover ? (3, 0) : default;
                (int Stage, double Score) result = default;
                foreach (var edge in current.Edges)
                {
                    if (!current.Allows(edge)) continue;
                    var demand = Demand(edge.Target);
                    if (demand.Stage == 3 || !discover && demand.Stage > 0) return demand;
                    if (demand.CompareTo(result) > 0) result = demand;
                }
                return result;
            }

            static int Concentration(Edge edge)
            {
                var move = edge.Move;
                return move.Is("resources") ? move.First * move.First + move.Second * move.Second +
                    move.Third * move.Third : 0;
            }
        }
    }
}

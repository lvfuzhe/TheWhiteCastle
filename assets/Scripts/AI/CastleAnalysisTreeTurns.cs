using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        // A turn is a hint for opening a new branch. No search statistics travel
        // with it. Endpoints distinguish the two sides even for equal die faces.
        sealed class TurnLine
        {
            public int Origin;
            public string[] Commands;
            public double Gain;
        }

        readonly Dictionary<(int Hand, int Seat, int Endpoint, int Value, int Space), TurnLine> turnLines = new();
        readonly Dictionary<CastlePosition, double> turnMargins = new();

        static (int, int, int, int, int) TurnKey(Node start, Edge edge)
        {
            var placement = edge.Placement.Value;
            return (start.Hand, start.Seat, edge.Move.BridgeEndpoint, placement.Value, placement.Space);
        }

        double ActingMargin(CastleSimulation board, int seat)
        {
            // A turn ends where the next one starts. Cache a fixed perspective
            // so both players can reuse that evaluation without swapping signs.
            var key = positionKeys.ReadPublic(board.State);
            if (!turnMargins.TryGetValue(key, out double margin))
            {
                margin = board.EstimatedScore(0) - board.EstimatedScore(1);
                if (turnMargins.Count >= 4096) turnMargins.Clear();
                turnMargins.Add(key, margin);
            }
            return seat == 0 ? margin : -margin;
        }

        // Learn only at the first traversal of a new settlement edge, before
        // drawing a card or rolling dice. Replay on the probe preserves the live
        // simulation, the trial RNG and all visits.
        void RememberTurns(List<Step> trail, CancellationToken cancellation, long deadline)
        {
            for (int last = trail.Count - 1; last >= 0; last--)
            {
                var step = trail[last];
                if (step.Node.Kind != "decision" || step.Edge.Visits != 0) continue;
                var end = step.Edge.Target;
                if (!end.Placement && end.Kind != "chance" && end.Kind != "terminal") continue;
                int first = last;
                while (first > 0 && !trail[first].Node.Placement && trail[first - 1].Node.Kind == "decision" &&
                    trail[first - 1].Node.Hand == step.Node.Hand && trail[first - 1].Node.Seat == step.Node.Seat)
                    first--;
                var start = trail[first].Node;
                var main = trail[first].Edge;
                if (!main.Placement.HasValue || start.Hand > 16 || end.Depth - start.Depth > PlacementProbeActions)
                    continue;

                CheckSampleBudget(cancellation, deadline);
                PreparePlacementProbe();
                placementProbe.CopyFrom(rootState);
                for (int i = 0; i < first; i++)
                {
                    CheckSampleBudget(cancellation, deadline);
                    var prior = trail[i];
                    if (prior.Node.Kind == "chance") ReplayChance(placementProbe, prior.Edge);
                    else placementProbe.Apply(prior.Edge.Move);
                    if (prior.Edge.ForcedMoves != null)
                        foreach (var move in prior.Edge.ForcedMoves) placementProbe.Apply(move);
                }
                double before = ActingMargin(placementProbe, start.Seat);
                var commands = new List<string>(end.Depth - start.Depth);
                for (int i = first; i <= last; i++)
                {
                    var edge = trail[i].Edge;
                    if (!Apply(edge.Move)) break;
                    if (edge.ForcedMoves != null)
                        foreach (var move in edge.ForcedMoves)
                            if (!Apply(move)) break;
                }
                if (!TurnEnded(start)) continue;
                double gain = ActingMargin(placementProbe, start.Seat) - before;
                var key = TurnKey(start, main);
                if (!turnLines.TryGetValue(key, out var previous) || gain > previous.Gain)
                    turnLines[key] = new TurnLine { Origin = start.Id, Commands = commands.ToArray(), Gain = gain };
                last = first;

                bool Apply(CastleMove move)
                {
                    if (TurnEnded(start)) return false;
                    placementProbe.Apply(move);
                    commands.Add(move.Id);
                    return true;
                }
            }
        }

        // Only consider unopened legal candidates. The foreign score nominates
        // up to two lines; their ranking is recomputed from this board.
        Edge TryTurnLine(Node node, List<Edge> candidates, out TurnLine selected)
        {
            selected = null;
            if (turnLines.Count == 0) return null;
            Edge first = null, second = null;
            TurnLine leader = null, other = null;
            foreach (var edge in candidates)
            {
                if (edge.Visits != 0 || !edge.Placement.HasValue || !node.Allows(edge) ||
                    !turnLines.TryGetValue(TurnKey(node, edge), out var line) || line.Origin == node.Id) continue;
                if (leader == null || line.Gain > leader.Gain)
                {
                    second = first;
                    other = leader;
                    first = edge;
                    leader = line;
                }
                else if (other == null || line.Gain > other.Gain)
                {
                    second = edge;
                    other = line;
                }
            }
            if (first == null) return null;

            double before = ActingMargin(simulation, node.Seat);
            double best = 0;
            Edge result = null;
            if (EvaluateTurn(node, first, leader, before, out double gain) && gain > best)
            {
                best = gain;
                result = first;
                selected = leader;
            }
            if (second != null && EvaluateTurn(node, second, other, before, out gain) && gain > best)
            {
                result = second;
                selected = other;
            }
            return result;
        }

        bool EvaluateTurn(Node node, Edge placement, TurnLine line, double before, out double gain)
        {
            gain = 0;
            if (!node.Allows(placement)) return false;
            PreparePlacementProbe();
            placementProbe.CopyFrom(simulation);
            placementProbe.Apply(placement.Move);
            for (int i = 1; i < line.Commands.Length; i++)
            {
                if (TurnEnded(node)) return false;
                int depth = node.Depth + i;
                if (closedBranchesByDepth.ContainsKey(depth) &&
                    positions.TryGetValue((depth, positionKeys.ReadPublic(placementProbe.State)), out var existing) &&
                    existing.Prepared && !existing.Edges.Exists(e => e.Id == line.Commands[i] && existing.Allows(e))) return false;
                placementProbe.FillAnalysisChoices(placementChoices, prioritizeParallelIncome);
                var choice = placementChoices.Find(c => c.id == line.Commands[i]);
                if (choice == null) return false;
                placementProbe.Apply(new CastleMove(choice));
            }
            if (!TurnEnded(node)) return false;
            gain = ActingMargin(placementProbe, node.Seat) - before;
            return true;
        }

        bool TurnEnded(Node node) => placementProbe.IsChance || placementProbe.IsTerminal ||
            placementProbe.PlayerToMove != node.Seat || placementProbe.State.phase != Phase.Playing ||
            CastleDuelTurn.Hand(placementProbe.State) != node.Hand;
    }
}

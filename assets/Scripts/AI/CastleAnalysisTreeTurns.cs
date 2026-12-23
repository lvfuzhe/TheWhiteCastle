using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        // Shared evidence only orders proposals. It never enters Stats or ReplyEstimate.
        // Match bridge endpoints even when equal dice have different rule IDs.
        sealed class TurnLine
        {
            public int Origin;
            public string[] Commands;
            public double Gain, Bonus;
            public long Played, Won;
            public int Slot = -1;
            public Confidence Confidence;
            public bool TrustedHint => Slot >= 0 && Confidence >= Confidence.Trusted;
            public double Priority => Slot < 0 ? Gain + Bonus + 2 * (Won - .5 * Played) / (Played + 16) :
                4 * (int)Confidence + 3 - Slot;
        }

        const int TurnsPerPlacement = 4;
        long borrowedTurns, verifiedTurns;
        readonly Dictionary<(int Hand, int Seat, int Endpoint, int Value, int Space), List<TurnLine>> turnLines = new();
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
                // The hint was already scored and stored on the scratch board.
                if (trail[first].Hint is { } hint && MatchesTurn(trail, first, hint))
                {
                    last = first;
                    continue;
                }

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
                RememberLine(start, main, new TurnLine { Origin = start.Id, Commands = commands.ToArray(), Gain = gain });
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

        void RememberLine(Node node, Edge edge, TurnLine line)
        {
            var key = TurnKey(node, edge);
            if (!turnLines.TryGetValue(key, out var pool))
                turnLines.Add(key, pool = new List<TurnLine>(TurnsPerPlacement));
            int weakest = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                var old = pool[i];
                if (old.Commands.AsSpan(1).SequenceEqual(line.Commands.AsSpan(1)))
                {
                    old.Gain = Math.Max(old.Gain, line.Gain);
                    old.Bonus = Math.Max(old.Bonus, line.Bonus);
                    return;
                }
                if (old.Priority < pool[weakest].Priority) weakest = i;
            }
            if (pool.Count < TurnsPerPlacement) pool.Add(line);
            else if (line.Priority > pool[weakest].Priority) pool[weakest] = line;
        }

        // A highly ranked line may be unaffordable here. Keep a few backups
        // so two invalid lines cannot repeatedly block the rest of the pool.
        readonly (Edge Edge, TurnLine Line)[] turnShortlist = new (Edge, TurnLine)[8];

        Edge TryTurnLine(Node node, List<Edge> candidates, out TurnLine selected, bool validate = false)
        {
            selected = null;
            if (turnLines.Count == 0 && replyHints.Count == 0) return null;
            int count = 0;
            foreach (var edge in candidates)
            {
                if ((!validate && edge.Visits != 0) || !edge.Placement.HasValue || !node.Allows(edge)) continue;
                var key = TurnKey(node, edge);
                if (replyHints.TryGetValue(key, out var hints)) Consider(edge, hints);
                if (turnLines.TryGetValue(key, out var pool)) Consider(edge, pool);
            }

            void Consider(Edge edge, List<TurnLine> pool)
            {
                foreach (var line in pool)
                {
                    if (line.Origin == node.Id || validate && AlreadyPlayed(edge, line)) continue;
                    bool duplicate = false;
                    for (int i = 0; i < count; i++)
                        if (turnShortlist[i].Edge == edge &&
                            turnShortlist[i].Line.Commands.AsSpan(1).SequenceEqual(line.Commands.AsSpan(1)))
                        {
                            duplicate = true;
                            break;
                        }
                    if (duplicate) continue;
                    int at = count;
                    while (at > 0)
                    {
                        var previous = turnShortlist[at - 1].Line;
                        if (previous.TrustedHint != line.TrustedHint ? previous.TrustedHint : previous.Priority >= line.Priority) break;
                        at--;
                    }
                    if (at == turnShortlist.Length) continue;
                    count = Math.Min(turnShortlist.Length, count + 1);
                    for (int i = count - 1; i > at; i--) turnShortlist[i] = turnShortlist[i - 1];
                    turnShortlist[at] = (edge, line);
                }
            }
            if (count == 0) return null;
            double before = ActingMargin(simulation, node.Seat);
            double best = 0;
            Edge result = null;
            for (int i = 0, legal = 0; i < count && legal < 2; i++)
            {
                var (edge, line) = turnShortlist[i];
                if (!EvaluateTurn(node, edge, line, before, out double gain)) continue;
                legal++;
                if (line.TrustedHint)
                {
                    selected = line;
                    return edge;
                }
                if (gain <= best) continue;
                best = gain;
                result = edge;
                selected = line;
            }
            return result;
        }

        static bool AlreadyPlayed(Edge edge, TurnLine line, int minimum = 1)
        {
            // A visited prefix is insufficient. Every command, including folded
            // rewards, must have been reached through the same settlement.
            int index = 1;
            while (edge != null && edge.Visits >= minimum)
            {
                if (edge.ForcedMoves != null)
                    foreach (var move in edge.ForcedMoves)
                    {
                        if (index == line.Commands.Length) return true;
                        if (move.Id != line.Commands[index++]) return false;
                    }
                if (index == line.Commands.Length) return true;
                string id = line.Commands[index++];
                edge = edge.Target.Edges.Find(e => e.Id == id);
            }
            return false;
        }

        // Credit only complete, committed trails. A prefix, a cancelled rollout,
        // or a probe on the scratch board cannot supply a win or a local visit.
        void RecordTurnResults(Sample sample)
        {
            var trail = sample.Trail;
            for (int i = 0; i < trail.Count; i++)
            {
                var step = trail[i];
                if (!step.Edge.Placement.HasValue || step.Node.Hand > 16) continue;
                bool won = (sample.Result.Wins == 1) == (step.Node.Seat == ownSeat);
                if (step.Hint != null && step.Hint.Origin != step.Node.Id && MatchesTurn(trail, i, step.Hint))
                    borrowedTurns++;
                if (turnLines.TryGetValue(TurnKey(step.Node, step.Edge), out var pool))
                    foreach (var line in pool)
                        if (MatchesTurn(trail, i, line))
                        {
                            line.Played++;
                            if (won) line.Won++;
                            break;
                        }
                if (turnTrials.TryGetValue(step.Node, out var trials))
                    foreach (var trial in trials)
                        if (trial.Edge == step.Edge && MatchesTurn(trail, i, trial.Line))
                        {
                            trial.Played++;
                            if (trial.Played == InitialTurnSamples) verifiedTurns++;
                            if (won) trial.Won++;
                            break;
                        }
            }
        }

        static bool MatchesTurn(List<Step> trail, int start, TurnLine line)
        {
            int index = 0;
            for (int i = start; i < trail.Count; i++)
            {
                var edge = trail[i].Edge;
                if (index != 0 && edge.Id != line.Commands[index]) return false;
                index++;
                if (edge.ForcedMoves != null)
                    foreach (var move in edge.ForcedMoves)
                    {
                        if (index == line.Commands.Length) return true;
                        if (move.Id != line.Commands[index++]) return false;
                    }
                if (index == line.Commands.Length) return true;
            }
            return false;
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
                if (!AllowedSettlement(node.Depth + i, line.Commands[i])) return false;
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

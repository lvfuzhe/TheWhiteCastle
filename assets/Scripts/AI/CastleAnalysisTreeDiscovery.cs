using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        // Keep a small, rotating set for the acting player's stock and board.
        // Another player's draft choice can change the value, so always replay.
        sealed class TurnSet
        {
            public readonly List<TurnLine> Lines = new(2);
            public int Next;
        }

        readonly Dictionary<CastlePosition, TurnSet> turnSets = new();
        readonly HashSet<Node> surveyed = new();
        readonly State[] turnBuffers = new State[PlacementProbeActions];
        readonly List<CastleMove>[] turnChoices = new List<CastleMove>[PlacementProbeActions];
        readonly string[] turnCommands = new string[PlacementProbeActions];

        void ResetSurveys()
        {
            surveyed.Clear();
            turnSets.Clear();
        }

        void DiscoverTurns(Node node, CancellationToken cancellation, long deadline)
        {
            var key = positionKeys.ReadSupply(simulation.State, node.Seat, includePlacements: true);
            if (!turnSets.TryGetValue(key, out var set))
            {
                set = SurveyPlacements(node, ActingMargin(simulation, node.Seat), cancellation, deadline);
                if (turnSets.Count >= 2048) turnSets.Clear();
                turnSets.Add(key, set);
            }
            surveyed.Add(node);
            for (int i = 0; i < set.Lines.Count; i++)
            {
                var line = set.Lines[(set.Next + i) % set.Lines.Count];
                var edge = node.Edges.Find(e => e.Id == line.Commands[0]);
                if (edge != null && node.Allows(edge) && !AlreadyPlayed(edge, line, InitialTurnSamples))
                    AddTrial(node, edge, line);
            }
            if (set.Lines.Count > 0) set.Next = (set.Next + 1) % set.Lines.Count;
        }

        TurnSet SurveyPlacements(Node node, double before, CancellationToken cancellation, long deadline)
        {
            PreparePlacementProbe();
            var set = new TurnSet();
            // The first hand shares its board across many drafts. Later boards
            // have less reuse and receive a smaller, strictly bounded search.
            int remaining = node.Hand == 1 ? 4800 : 480;
            var placements = node.Edges.FindAll(e => e.Placement.HasValue && node.Allows(e));
            placements.Sort((a, b) => b.OrderPriority.CompareTo(a.OrderPriority));
            var player = simulation.State.players[node.Seat];
            foreach (var edge in placements)
            {
                if (remaining <= 0) break;
                CheckSampleBudget(cancellation, deadline);
                placementProbe.CopyFrom(simulation);
                placementProbe.Apply(edge.Move);
                turnCommands[0] = edge.Id;
                int quota = Math.Min(remaining, node.Hand == 1 ? 240 : 32);
                TurnLine best = null;
                Explore(1);
                if (best == null) continue;
                RememberLine(node, edge, best);
                // Preserve distinct placements even if a single placement has
                // many equivalent reward orders.
                int at = set.Lines.FindIndex(item => item.Priority < best.Priority);
                if (at < 0) at = set.Lines.Count;
                if (at < 2)
                {
                    set.Lines.Insert(at, best);
                    if (set.Lines.Count > 2) set.Lines.RemoveAt(2);
                }

                void Explore(int depth)
                {
                    CheckSampleBudget(cancellation, deadline);
                    quota--;
                    remaining--;
                    if (TurnEnded(node))
                    {
                        var after = placementProbe.State.players[node.Seat];
                        int warriors = Deployed(player.warriors, after.warriors);
                        int gardens = Deployed(player.gardeners, after.gardeners);
                        int courtiers = Deployed(player.courtiers, after.courtiers);
                        int count = warriors + gardens + courtiers;
                        if (count == 0 && !UnlocksAction(simulation.State, player, after)) return;
                        // This bonus affects only nomination, never the margin.
                        bool repeated = warriors >= 2 || gardens >= 2 || courtiers >= 2;
                        double bonus = repeated ? 4 : count >= 2 ? 3 : 0;
                        double gain = ActingMargin(placementProbe, node.Seat) - before;
                        if (gain + bonus <= 0 || best != null && gain + bonus < best.Priority) return;
                        best ??= new TurnLine { Origin = node.Id };
                        best.Commands = new string[depth];
                        Array.Copy(turnCommands, best.Commands, depth);
                        best.Gain = gain;
                        best.Bonus = bonus;
                        return;
                    }
                    if (depth == PlacementProbeActions || quota <= 0) return;
                    placementProbe.FillAnalysisChoices(placementChoices, prioritizeParallelIncome);
                    var moves = turnChoices[depth] ??= new List<CastleMove>();
                    moves.Clear();
                    foreach (var choice in placementChoices) moves.Add(new CastleMove(choice));
                    if (moves.Count > 1)
                    {
                        turnBuffers[depth] ??= State.CreateBuffer(2);
                        turnBuffers[depth].CopyFrom(placementProbe.State);
                    }
                    for (int i = 0; i < moves.Count && quota > 0; i++)
                    {
                        if (i > 0) placementProbe.State.CopyFrom(turnBuffers[depth]);
                        var move = moves[i];
                        if (!AllowedSettlement(node.Depth + depth, move.Id)) continue;
                        placementProbe.Apply(move);
                        turnCommands[depth] = move.Id;
                        Explore(depth + 1);
                    }
                }
            }
            return set;
        }

        static bool UnlocksAction(State state, Player before, Player after)
        {
            for (int i = 0; i < before.courtiers.Length; i++)
                if (Rules.Floor(after.courtiers[i]) > Rules.Floor(before.courtiers[i])) return true;
            for (int resource = (int)Resource.Food; resource <= (int)Resource.Coin; resource++)
            {
                int change = after.resources[resource] - before.resources[resource];
                for (int amount = 1; amount <= change; amount++)
                    if (CastleDuelTurn.Threshold(state, before, resource, amount)) return true;
            }
            return false;
        }

        static int Deployed(int[] before, int[] after)
        {
            int count = 0;
            for (int i = 0; i < before.Length; i++)
                if (before[i] < 0 && after[i] >= 0) count++;
            return count;
        }

        bool AllowedSettlement(int depth, string id) =>
            !closedBranchesByDepth.ContainsKey(depth) ||
            !positions.TryGetValue((depth, positionKeys.ReadPublic(placementProbe.State)), out var existing) ||
            !existing.Prepared || existing.Edges.Exists(e => e.Id == id && existing.Allows(e));
    }
}

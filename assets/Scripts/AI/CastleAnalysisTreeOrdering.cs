using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        const int PlacementCandidates = 6;
        const int PlacementProbeMilliseconds = 40;
        const int PlacementProbeActions = 32;
        const int PlacementProbeSeed = 0x43b0f3;

        CastleSimulation placementProbe;
        State placementAlternative;
        readonly List<Choice> placementChoices = new();
        CastleRoundGardenSettlement gardenSettlement;
        readonly List<CastleMove> gardenPlan = new();
        readonly CastleMove[] placementGardenMoves = new CastleMove[512];

        Node SampleSettlement(Node start, Phase phase, Node node, TreeOptions options, List<Step> trail,
            CancellationToken cancellation, long deadline, bool compareTurn, int remaining, TurnLine line = null)
        {
            // Keep the actual edges for replay. Every decision here shares the
            // placement's single terminal sample, including in paired comparisons.
            for (int decisions = 0; decisions < Math.Min(line == null ? 8 : PlacementProbeActions, remaining); decisions++)
            {
                CheckSampleBudget(cancellation, deadline);
                node = FollowForced(node, trail, cancellation,
                    forRollout: node.Hand != start.Hand || node.Seat != start.Seat);
                if (node.Kind != "decision" || node.Hand != start.Hand || node.Seat != start.Seat ||
                    simulation.State.phase != phase || !(compareTurn || node.ResourceOrGarden)) break;

                // Recheck the hint against this node, including any manual closures.
                // Folded commands still consume one rule depth each.
                int index = node.Depth - start.Depth;
                Edge edge = null;
                if (line != null && index < line.Commands.Length)
                    edge = node.Edges.Find(e => e.Id == line.Commands[index] && node.Allows(e));
                if (edge == null)
                {
                    line = null;
                    edge = Select(node, options);
                }
                trail.Add(new Step(node, edge));
                node = Follow(node, edge);
            }
            return node;
        }

        bool HasSettlementCoverage(Node node, TreeOptions options)
        {
            int minimum = MinimumFor(node, options);
            return ReviewCandidates(node, options).All(edge => !node.Allows(edge) || edge.Visits >= minimum);
        }

        bool PublicWinRateSearch => !preset.Omniscient && ownGoal == DuelGoal.WinRate && opponentGoal == DuelGoal.WinRate;

        bool UsesSettlementOrder(Node node) => node.Hand >= 1 && node.Hand <= 16 && PublicWinRateSearch;

        bool UsesHierarchy(Node node, TreeOptions options) =>
            options.HierarchicalSearch && node.Hand <= 16 && PublicWinRateSearch;

        [Flags]
        enum PlacementEffect : byte
        {
            Warrior = 1, Gardener = 2, Courtier = 4, Domain = 8, Well = 16,
            Lantern = 32, Income = 64, GardenDenial = 128
        }

        // Classify the actions offered by public cards, including paid rows.
        // Affordability and the eventual choice are still decided during settlement.
        PlacementEffect PlacementEffects(CastleMove move, Choice choice)
        {
            if (!move.Is("place") || choice.bridgeEndpoint < 0) return default;
            var board = simulation.State;
            int space = move.Second, color = choice.bridgeEndpoint / 2;
            PlacementEffect effects = choice.bridgeEndpoint % 2 == 0 ? PlacementEffect.Lantern : default;
            if (CastleRoundGardenSettlement.DenialColor(board, move) >= 0) effects |= PlacementEffect.GardenDenial;
            if (space < 5)
            {
                var rows = Catalog.Cards[board.rooms[space]].rows;
                int tile = space < 3 ? space * 3 : 9 + (space - 3) * 2;
                for (int row = 0; row < rows.Length; row++)
                    if (board.roomColors[tile + row] == color) effects |= Classify(rows[row]);
            }
            else if (space == 5) effects |= PlacementEffect.Courtier | PlacementEffect.Gardener;
            else if (space == 6) effects |= PlacementEffect.Courtier | PlacementEffect.Warrior;
            else if (space == 7) effects |= PlacementEffect.Well;
            else effects |= PlacementEffect.Domain | PlacementEffect.Income |
                Classify(Rules.DomainCardRow(board.players[board.active], color));
            return effects;

            static PlacementEffect Classify(Effect effect)
            {
                PlacementEffect result = effect.kind switch
                {
                    "warrior" => PlacementEffect.Warrior,
                    "gardener" => PlacementEffect.Gardener,
                    "courtier" => PlacementEffect.Courtier,
                    "lantern" => PlacementEffect.Lantern,
                    "well" => PlacementEffect.Well,
                    "gain" => PlacementEffect.Income,
                    _ => default
                };
                foreach (var child in effect.children) result |= Classify(child);
                return result;
            }
        }

        void AddDiversePlacements(Node node, List<Edge> candidates, List<Edge> unopened, int width)
        {
            PlacementEffect covered = default;
            foreach (var edge in candidates) covered |= edge.Effects;
            while (candidates.Count < width && unopened.Count > 0)
            {
                int index = 0;
                if (candidates.Count % 3 == 2)
                {
                    index = unopened.FindIndex(edge => (edge.Effects & ~covered) != 0);
                    // Keep this choice stable across UI queries, reviews and checkpoint replay.
                    if (index < 0)
                        index = (int)(Mix(trialSalt ^ ((ulong)node.Id << 32) ^ (uint)candidates.Count) % (uint)unopened.Count);
                }
                var next = unopened[index];
                candidates.Add(next);
                covered |= next.Effects;
                unopened.RemoveAt(index);
            }
        }

        void RefinePlacementOrder(Node node, CancellationToken cancellation, long deadline)
        {
            if (node.PlacementOrderRefined || !UsesSettlementOrder(node) ||
                !CastleDuelTurn.AtPlacement(simulation.State)) return;
            node.PlacementOrderRefined = true;
            long stop = deadline;
            if (deadline != long.MaxValue)
            {
                long now = Stopwatch.GetTimestamp();
                long budget = Math.Min(PlacementProbeMilliseconds * Stopwatch.Frequency / 1000, (deadline - now) / 5);
                if (budget <= 0) return;
                stop = now + budget;
            }

            var ordered = node.Edges.OrderByDescending(edge => edge.OrderPriority).ToArray();
            var completed = new List<(int Index, Edge Edge, double Value)>(PlacementCandidates);
            int attempted = 0;
            for (int i = 0; i < ordered.Length && attempted < PlacementCandidates; i++)
            {
                var edge = ordered[i];
                if (!node.Allows(edge) || !edge.Move.Is("place")) continue;
                if (Stopwatch.GetTimestamp() >= stop) break;
                attempted++;
                if (TryRankPlacement(edge.Move, stop, cancellation, out double value))
                    completed.Add((i, edge, value + .25 * edge.Priority));
            }

            if (completed.Count < 2) return;
            int index = 0;
            foreach (var item in completed.OrderByDescending(item => item.Value))
                ordered[completed[index++].Index] = item.Edge;
            PrioritizeGardenDenial(ordered);
            SetSettlementOrder(ordered);
        }

        void PreparePlacementProbe()
        {
            placementProbe ??= new CastleSimulation(2, preset, simplifyActions: true, useSeatPolicy: false,
                combineCardRewards: true, simplifyCourtierActions: simplifyCourtierActions,
                collapseEquivalentCardChoices: collapseEquivalentCardChoices,
                collapseEquivalentCourtierChoices: collapseEquivalentCourtierChoices);
            placementProbe.LegacyCappedCardGains = simulation.LegacyCappedCardGains;
        }

        bool TryRankPlacement(CastleMove placement, long deadline, CancellationToken cancellation, out double value)
        {
            PreparePlacementProbe();
            placementProbe.CopyFrom(simulation);
            int seat = placementProbe.PlayerToMove;
            CastleMove alternative = default;
            placementProbe.Apply(placement);
            if (!TrySettlePlacement(seat, true, deadline, cancellation, ref alternative, out value))
                return false;

            if (alternative.Id != null)
            {
                placementProbe.State.CopyFrom(placementAlternative);
                placementProbe.Apply(alternative);
                if (TrySettlePlacement(seat, false, deadline, cancellation, ref alternative, out double second))
                    value = Math.Max(value, second);
            }
            return true;
        }

        bool TrySettlePlacement(int seat, bool findAlternative, long deadline, CancellationToken cancellation,
            ref CastleMove alternative, out double value)
        {
            value = 0;
            for (int step = 0; step < PlacementProbeActions; step++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (Stopwatch.GetTimestamp() >= deadline) return false;
                if (placementProbe.IsChance)
                {
                    placementProbe.ResolveChance(new Random(ChanceSeed(placementProbe.State, PlacementProbeSeed)));
                    continue;
                }

                placementProbe.FillAnalysisChoices(placementChoices, prioritizeParallelIncome);
                if (placementChoices.Count == 0) return false;
                var best = new CastleMove(placementChoices[0]);
                if (placementChoices.Count > 1)
                {
                    double bestValue = placementProbe.MoveValue(best);
                    foreach (var choice in placementChoices)
                    {
                        if (Stopwatch.GetTimestamp() >= deadline) return false;
                        var move = new CastleMove(choice);
                        if (move.Equals(best)) continue;
                        double rank = placementProbe.MoveValue(move);
                        if (rank <= bestValue) continue;
                        best = move;
                        bestValue = rank;
                    }

                    if (findAlternative && TryFindPlacementAlternative(best, out alternative))
                    {
                        placementAlternative ??= State.CreateBuffer(2);
                        placementAlternative.CopyFrom(placementProbe.State);
                        findAlternative = false;
                    }
                }
                placementProbe.Apply(best);
                if (!best.Is("confirm")) continue;
                if (placementProbe.State.phase == Phase.RoundEnd && !TrySettleGardenQueues(deadline, cancellation))
                    return false;
                value = placementProbe.EstimatedScore(seat) - placementProbe.EstimatedScore(1 - seat);
                return true;
            }
            return false;
        }

        bool TrySettleGardenQueues(long deadline, CancellationToken cancellation)
        {
            for (int step = 0; step < PlacementProbeActions; step++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (Stopwatch.GetTimestamp() >= deadline) return false;
                if (placementProbe.IsChance)
                {
                    if (placementProbe.State.tasks.Count == 0) return true;
                    placementProbe.ResolveChance(new Random(ChanceSeed(placementProbe.State, PlacementProbeSeed)));
                    continue;
                }

                placementProbe.FillAnalysisChoices(placementChoices, prioritizeParallelIncome);
                if (placementChoices.Count == 0) return false;
                int count = placementChoices.Count;
                for (int i = 0; i < count; i++) placementGardenMoves[i] = new CastleMove(placementChoices[i]);
                if (count > 1 && CastleRoundGardenSettlement.Applies(placementProbe.State))
                {
                    gardenSettlement ??= new CastleRoundGardenSettlement(preset, simplifyCourtierActions,
                        collapseEquivalentCardChoices, collapseEquivalentCourtierChoices);
                    if (gardenSettlement.Plan(placementProbe, placementGardenMoves.AsSpan(0, count), gardenPlan,
                        cancellation, deadline, prioritizeParallelIncome))
                    {
                        foreach (var move in gardenPlan) placementProbe.Apply(move);
                        continue;
                    }
                }
                var best = placementGardenMoves[0];
                double value = count > 1 ? placementProbe.MoveValue(best) : 0;
                for (int index = 1; index < count; index++)
                {
                    var move = placementGardenMoves[index];
                    double other = placementProbe.MoveValue(move);
                    if (other <= value) continue;
                    best = move;
                    value = other;
                }
                placementProbe.Apply(best);
            }
            return false;
        }

        bool TryFindPlacementAlternative(CastleMove best, out CastleMove alternative)
        {
            alternative = default;
            double rank = double.NegativeInfinity;
            foreach (var choice in placementChoices)
            {
                var move = new CastleMove(choice);
                if (move.Equals(best) || !CastleDuelTurn.RetainAlternative(placementProbe.State, best, move)) continue;
                double value = placementProbe.MoveValue(move);
                if (value <= rank) continue;
                alternative = move;
                rank = value;
            }
            return alternative.Id != null;
        }

        void PrioritizeSettlementAlternative(Node node)
        {
            if (!UsesSettlementOrder(node) || node.Edges.Count < 3) return;
            if (CastleDuelTurn.AtPlacement(simulation.State))
            {
                if (simulation.State.round < State.RoundCount && simulation.State.turn >= 4)
                {
                    var placements = node.Edges.OrderByDescending(edge => edge.Priority).ToArray();
                    if (PrioritizeGardenDenial(placements)) SetSettlementOrder(placements);
                }
                return;
            }
            Edge best = null, alternative = null;
            foreach (var edge in node.Edges)
                if (!edge.Closed && (best == null || edge.Priority > best.Priority)) best = edge;
            if (best == null) return;
            foreach (var edge in node.Edges)
                if (!edge.Closed && edge != best && CastleDuelTurn.RetainAlternative(simulation.State, best.Move, edge.Move) &&
                    (alternative == null || edge.Priority > alternative.Priority)) alternative = edge;
            if (alternative == null) return;

            var ordered = node.Edges.OrderByDescending(edge => edge.Priority).ToList();
            ordered.Remove(alternative);
            ordered.Insert(ordered.IndexOf(best) + 1, alternative);
            SetSettlementOrder(ordered);
        }

        bool PrioritizeGardenDenial(Edge[] ordered)
        {
            // The first visits compare a placement of the last matching die
            // with a placement that leaves the paid garden available.
            int first = Array.FindIndex(ordered, edge => !edge.Closed && edge.Move.Is("place"));
            if (first < 0) return false;
            bool denies = CastleRoundGardenSettlement.DenialColor(simulation.State, ordered[first].Move) >= 0;
            for (int index = first + 1; index < ordered.Length; index++)
            {
                var alternative = ordered[index];
                if (alternative.Closed || !alternative.Move.Is("place")) continue;
                bool alternativeDenies = CastleRoundGardenSettlement.DenialColor(simulation.State, alternative.Move) >= 0;
                if (denies == alternativeDenies) continue;
                Array.Copy(ordered, first + 1, ordered, first + 2, index - first - 1);
                ordered[first + 1] = alternative;
                return true;
            }
            return false;
        }

        static void SetSettlementOrder(IReadOnlyList<Edge> ordered)
        {
            // Keep all edges and their link IDs. Only the order in which the
            // existing progressive expansion first considers them changes.
            for (int i = 0; i < ordered.Count; i++) ordered[i].SettlementPriority = -i;
        }
    }
}

using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    internal sealed partial class CastleHeuristics
    {
        sealed class CastleContinuation
        {
            const int FollowUpSteps = 2;
            const int InvestmentFollowUpSteps = 6;
            readonly Rules probe;
            readonly CastleHeuristics scoring;
            readonly Score score = new Score();
            readonly List<Choice> options = new List<Choice>(32);

            internal CastleContinuation(AiPreset preset, int count)
            {
                probe = Rules.ForSimulation(count);
                scoring = new CastleHeuristics(probe, preset, count);
            }

            internal double Adjustment(CastleHeuristics source, CastleMove move, AiRoundWeights weights)
            {
                var state = source.S;
                bool resource = move.Is("resource");
                bool exchange = move.Is("trade");
                if (exchange && state.tasks.Count == 0) return 0;
                bool settle = move.Is("place") || move.Is("pay") || move.Is("pay-effect") ||
                    move.Is("card-row") || move.Is("tile") || move.Is("effect-tile");
                if (!settle && !resource && !exchange) return 0;

                int seat = state.active;
                int steps = weights.inventoryUse > 0 && settle ? InvestmentFollowUpSteps : FollowUpSteps;
                probe.State.CopyFrom(state);
                double initial = Material(seat,weights);
                probe.ApplySimulation(move.Id, stopAtChance:steps == FollowUpSteps || !scoring.preset.Omniscient);
                double immediate = settle ? 0 : Material(seat,weights);
                double future = Settle(seat,weights,steps);
                if (settle)
                {
                    double estimate;
                    if (move.Is("place"))
                    {
                        var die = state.bridge.Find(value=>value.id == move.First);
                        var space = state.spaces[move.Second];
                        estimate = source.PlacementGain(source.rules.Current,die,space,source.rules.Difference(die,space));
                    }
                    else source.MoveValue(move, out estimate);
                    double correction = (future - initial) - estimate;
                    double limit = 2+weights.inventoryUse*2;
                    return weights.actionChain*weights.immediate*Math.Max(-limit, Math.Min(limit, correction));
                }

                double incremental = future - immediate;
                if (exchange)
                {
                    probe.State.CopyFrom(state);
                    incremental -= Settle(seat,weights,steps) - initial;
                }
                else
                {
                    // Keep the reward queue produced by claiming a resource, but
                    // compare the continuation without the extra unit in stock.
                    probe.State.CopyFrom(state);
                    probe.ApplySimulation(move.Id, stopAtChance:true);
                    var stock = probe.State.players[seat].resources;
                    if (stock[move.First] <= state.players[seat].resources[move.First]) return 0;
                    stock[move.First]--;
                    double without = Material(seat,weights);
                    incremental -= Settle(seat,weights,steps) - without;
                }
                return weights.actionChain*weights.immediate*Math.Max(-3, Math.Min(3, incremental));
            }

            double Settle(int seat, AiRoundWeights weights, int steps)
            {
                for (int depth = 0; depth < steps && !probe.PendingChance &&
                    probe.State.active == seat && probe.State.tasks.Count > 0; depth++)
                {
                    probe.FillTaskChoices(options, probe.State.tasks[0]);
                    int best = -1;
                    double value = double.NegativeInfinity;
                    for (int index = 0; index < options.Count; index++)
                    {
                        double estimate = scoring.MoveValue(new CastleMove(options[index]));
                        if (estimate <= value) continue;
                        best = index;
                        value = estimate;
                    }
                    if (best < 0) break;
                    probe.ApplySimulation(options[best].id, stopAtChance:steps == FollowUpSteps || !scoring.preset.Omniscient);
                }
                return Material(seat,weights);
            }

            double Material(int seat, AiRoundWeights weights)
            {
                probe.ScorePlayer(seat, score);
                var player = probe.State.players[seat];
                double value = score.total - score.resources;
                for (int index = 0; index <= (int)Resource.Seal; index++)
                {
                    var resource = (Resource)index;
                    int amount = player.resources[index];
                    // Integrate diminishing unit values so taking a resource
                    // never decreases the value of the inventory itself.
                    value += resource == Resource.Coin
                        ? .67*Math.Min(amount,4) + .38*Math.Min(4,Math.Max(0,amount-4)) + .18*Math.Max(0,amount-8)
                        : resource == Resource.Seal
                            ? .73*Math.Min(amount,3) + .44*Math.Max(0,amount-3)
                            : .85*Math.Min(amount,3) + .64*Math.Min(3,Math.Max(0,amount-3)) + .36*Math.Max(0,amount-6);
                }
                if (weights.inventoryUse > 0 && weights.gardenIncome > 0)
                    value += weights.inventoryUse*weights.gardenIncome*scoring.GardenOutlook(player,seat);
                if (weights.lanternGrowth > 0)
                    value += weights.lanternGrowth*.45*scoring.RemainingPlacements(seat)*scoring.Lantern(player);
                if (weights.openingGarden > 0 || weights.openingCheapWarriorCost > 0)
                    value += scoring.OpeningPosition(player,seat,weights);
                return value;
            }
        }
    }
}

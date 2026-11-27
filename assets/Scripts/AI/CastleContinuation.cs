using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    internal sealed partial class CastleHeuristics
    {
        sealed class CastleContinuation
        {
            const int FollowUpSteps = 2;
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
                probe.State.CopyFrom(state);
                double initial = Material(seat);
                probe.ApplySimulation(move.Id, stopAtChance:true);
                double immediate = Material(seat);
                double future = Settle(seat);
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
                    return weights.actionChain*weights.immediate*Math.Max(-2, Math.Min(2, correction));
                }

                double incremental = future - immediate;
                if (exchange)
                {
                    probe.State.CopyFrom(state);
                    incremental -= Settle(seat) - initial;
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
                    double without = Material(seat);
                    incremental -= Settle(seat) - without;
                }
                return weights.actionChain*weights.immediate*Math.Max(-3, Math.Min(3, incremental));
            }

            double Settle(int seat)
            {
                for (int depth = 0; depth < FollowUpSteps && !probe.PendingChance &&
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
                    probe.ApplySimulation(options[best].id, stopAtChance:true);
                }
                return Material(seat);
            }

            double Material(int seat)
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
                return value;
            }
        }
    }
}

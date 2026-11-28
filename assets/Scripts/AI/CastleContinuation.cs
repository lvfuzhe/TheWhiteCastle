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
            const int PaymentFollowUpSteps = 8;
            const int SettlementDepth = 16, SettlementWidth = 4;
            readonly Rules probe;
            readonly CastleHeuristics scoring;
            readonly Score score = new Score();
            readonly List<Choice> options = new List<Choice>(32);
            readonly List<Choice> paymentOptions = new List<Choice>(32);
            Route[] frontier, next;
            readonly CastleMove[] bestMoves = new CastleMove[SettlementDepth];
            int bestMoveCount;

            sealed class Route
            {
                internal readonly State State;
                internal readonly CastleMove[] Moves = new CastleMove[SettlementDepth];
                internal bool Blocked;
                internal double Rank;

                internal Route(int players) => State = WhiteCastle.State.CreateBuffer(players);
            }

            internal CastleContinuation(AiPreset preset, int count)
            {
                probe = Rules.ForSimulation(count);
                scoring = new CastleHeuristics(probe, preset, count);
            }

            internal double Adjustment(CastleHeuristics source, CastleMove move, AiRoundWeights weights, bool thorough)
            {
                var state = source.S;
                if (weights.actionChain == 0) return PaymentAdjustment(state, move, weights);
                bool resource = move.Is("resource");
                bool exchange = move.Is("trade");
                if (exchange && state.tasks.Count == 0) return 0;
                bool rankDeployment = weights.deployment > 0 && weights.chainPaymentPenalty > 0;
                bool settle = move.Is("place") || move.Is("pay") || move.Is("pay-effect") ||
                    move.Is("card-row") || move.Is("tile") || move.Is("effect-tile") ||
                    rankDeployment && (move.Is("principal") || move.Is("domain") || IsChainDeployment(state, move));
                if (!settle && !resource && !exchange) return PaymentAdjustment(state, move, weights);

                int seat = state.active;
                int steps = weights.inventoryUse > 0 && settle ? InvestmentFollowUpSteps : FollowUpSteps;
                probe.State.CopyFrom(state);
                double initial = Material(seat,weights);
                if (settle && rankDeployment)
                {
                    double cost = weights.chainPaymentPenalty * (state.phase == Phase.RoundEnd ? .25 : 1);
                    double settled = 0;
                    bool blocked = false;
                    bool completed = thorough && scoring.preset.Duel && scoring.preset.Omniscient &&
                        TrySettleBranches(move, weights, cost, out settled, out blocked);
                    double penalty = completed ? (blocked ? -cost : 0) :
                        ProjectPayment(state, move, weights, weights, out settled);
                    Estimate(source, move, weights, out double gain, out double development);
                    double net = weights.immediate*(settled-initial-gain)-development;
                    double limit = (2+weights.inventoryUse*2)*weights.immediate;
                    bool allowFullGain = completed && state.round == State.RoundCount;
                    return penalty + weights.actionChain*Math.Max(-limit, allowFullGain ? net : Math.Min(limit, net));
                }
                probe.ApplySimulation(move.Id, stopAtChance:steps == FollowUpSteps || !scoring.preset.Omniscient);
                double immediate = settle ? 0 : Material(seat,weights);
                double future = Settle(seat,weights,steps);
                if (settle)
                {
                    Estimate(source, move, weights, out double estimate, out _);
                    double correction = (future - initial) - estimate;
                    double limit = 2+weights.inventoryUse*2;
                    return PaymentAdjustment(state, move, weights) +
                        weights.actionChain*weights.immediate*Math.Max(-limit, Math.Min(limit, correction));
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
                    if (stock[move.First] <= state.players[seat].resources[move.First])
                        return PaymentAdjustment(state, move, weights);
                    stock[move.First]--;
                    double without = Material(seat,weights);
                    incremental -= Settle(seat,weights,steps) - without;
                }
                return PaymentAdjustment(state, move, weights) +
                    weights.actionChain*weights.immediate*Math.Max(-3, Math.Min(3, incremental));
            }

            double Settle(int seat, AiRoundWeights weights, int steps)
            {
                for (int depth = 0; depth < steps && !probe.PendingChance &&
                    probe.State.active == seat && probe.State.tasks.Count > 0; depth++)
                {
                    probe.FillTaskChoices(options, probe.State.tasks[0]);
                    if (options.Count == 0) break;
                    bool flexible = false;
                    var choice = BestChoice(-1, ref flexible);
                    probe.ApplySimulation(choice.Id, stopAtChance:steps == FollowUpSteps || !scoring.preset.Omniscient);
                }
                return Material(seat,weights);
            }

            static bool IsChainDeployment(State state, CastleMove move) => move.Is("yard") && move.First > 0 ||
                move.Is("garden") && Gardens[state.gardens[move.First]-1].kind == "pay";

            static void Estimate(CastleHeuristics source, CastleMove move, AiRoundWeights weights,
                out double gain, out double development)
            {
                if (!move.Is("place"))
                {
                    source.MoveValue(move, out gain, out development);
                    return;
                }
                var die = source.S.bridge.Find(value => value.id == move.First);
                var space = source.S.spaces[move.Second];
                var player = source.rules.Current;
                int coins = source.rules.Difference(die,space);
                gain = source.PlacementGain(player,die,space,coins);
                development = source.PlacementGardenValue(player,die,coins,weights);
            }

            double PaymentAdjustment(State state, CastleMove move, AiRoundWeights weights)
            {
                if (weights.chainPaymentPenalty == 0) return 0;
                if (!(move.Is("place") || move.Is("principal") || move.Is("domain") || move.Is("effect") ||
                    move.Is("pay") || move.Is("pay-effect") || move.Is("card-row") || move.Is("tile") ||
                    move.Is("effect-tile") || move.Is("round-garden") ||
                    state.tasks.Count > 0 && (move.Is("trade") || move.Is("resource")) ||
                    IsChainDeployment(state, move))) return 0;

                return ProjectPayment(state, move, weights, null, out _);
            }

            double ProjectPayment(State state, CastleMove move, AiRoundWeights weights,
                AiRoundWeights materialWeights, out double value)
            {
                if (!LosesPayment(state, move, -1, materialWeights, out bool flexible, out value)) return 0;
                if (flexible)
                {
                    // Try alternate legal allocations of an earlier flexible reward.
                    for (int resource = 0; resource <= (int)Resource.Pearl; resource++)
                    {
                        if (LosesPayment(state, move, resource, materialWeights, out _, out double alternate)) continue;
                        value = alternate;
                        return 0;
                    }
                }
                return -weights.chainPaymentPenalty * (state.phase == Phase.RoundEnd ? .25 : 1);
            }

            internal void ReviewFinalChain(State state, List<CastleMove> plan, AiRoundWeights weights)
            {
                if (plan.Count < 3 || !plan[plan.Count-1].Is("confirm")) return;
                int placement = plan.FindIndex(move => move.Is("place"));
                if (placement < 0) return;

                probe.State.CopyFrom(state);
                for (int index = 0; index < plan.Count-1; index++)
                    probe.ApplySimulation(plan[index].Id, stopAtChance:false);
                double original = Material(state.active,weights);

                probe.State.CopyFrom(state);
                for (int index = 0; index < placement; index++)
                    probe.ApplySimulation(plan[index].Id, stopAtChance:false);
                if (!TrySettleBranches(plan[placement],weights,weights.chainPaymentPenalty,out double settled,
                    out _, retainMoves:true) || settled <= original) return;

                var confirm = plan[plan.Count-1];
                plan.RemoveRange(placement+1,plan.Count-placement-1);
                for (int index = 0; index < bestMoveCount; index++) plan.Add(bestMoves[index]);
                plan.Add(confirm);
            }

            bool TrySettleBranches(CastleMove move, AiRoundWeights weights, double penalty,
                out double value, out bool blocked, bool retainMoves = false)
            {
                int seat = probe.State.active;
                int players = probe.State.players.Length;
                bestMoveCount = 0;
                probe.ApplySimulation(move.Id, stopAtChance:false);
                value = 0;
                blocked = false;
                if (probe.State.active != seat || probe.State.tasks.Count == 0)
                {
                    value = Material(seat,weights);
                    return true;
                }
                if (frontier == null)
                {
                    frontier = new Route[SettlementWidth];
                    next = new Route[SettlementWidth];
                    for (int index = 0; index < SettlementWidth; index++)
                    {
                        frontier[index] = new Route(players);
                        next[index] = new Route(players);
                    }
                }
                double penaltyInMaterial = penalty/(weights.actionChain*weights.immediate);
                double best = double.NegativeInfinity;
                frontier[0].State.CopyFrom(probe.State);
                frontier[0].Blocked = false;
                int count = 1;
                Span<int> candidates = stackalloc int[SettlementWidth];
                Span<double> grades = stackalloc double[SettlementWidth];
                for (int depth = 0; depth < SettlementDepth && count > 0; depth++)
                {
                    int nextCount = 0;
                    for (int path = 0; path < count; path++)
                    {
                        var route = frontier[path];
                        probe.State.CopyFrom(route.State);
                        probe.FillTaskChoices(options,probe.State.tasks[0]);
                        int selected = RankOptions(candidates,grades);
                        for (int index = 0; index < selected; index++)
                        {
                            if (index > 0) probe.State.CopyFrom(route.State);
                            var choice = new CastleMove(options[candidates[index]]);
                            bool lostPayment = ResolveChoice(choice,out string exchange);
                            bool routeBlocked = route.Blocked || lostPayment;
                            if (exchange != null) choice = new CastleMove(exchange);
                            probe.ApplySimulation(choice.Id, stopAtChance:false);
                            double settled = Material(seat,weights);
                            double rank = settled - (routeBlocked ? penaltyInMaterial : 0);
                            if (probe.State.active != seat || probe.State.tasks.Count == 0)
                            {
                                if (rank > best)
                                {
                                    best = rank;
                                    value = settled;
                                    blocked = routeBlocked;
                                    if (retainMoves)
                                    {
                                        Array.Copy(route.Moves,bestMoves,depth);
                                        bestMoves[depth] = choice;
                                        bestMoveCount = depth+1;
                                    }
                                }
                                continue;
                            }
                            // Pending rewards guide pruning. Only settled material scores a completed route.
                            rank += .65*scoring.Reward(probe.State.tasks[0],probe.Current);
                            int slot = nextCount;
                            if (nextCount == SettlementWidth)
                            {
                                slot = 0;
                                for (int other = 1; other < nextCount; other++)
                                    if (next[other].Rank < next[slot].Rank) slot = other;
                                if (rank <= next[slot].Rank) continue;
                            }
                            else nextCount++;
                            next[slot].State.CopyFrom(probe.State);
                            next[slot].Blocked = routeBlocked;
                            next[slot].Rank = rank;
                            if (retainMoves)
                            {
                                Array.Copy(route.Moves,next[slot].Moves,depth);
                                next[slot].Moves[depth] = choice;
                            }
                        }
                    }
                    (frontier,next) = (next,frontier);
                    count = nextCount;
                }
                return !double.IsNegativeInfinity(best);
            }

            int RankOptions(Span<int> candidates, Span<double> grades)
            {
                int count = 0;
                for (int index = 0; index < options.Count; index++)
                {
                    double grade = scoring.MoveValue(new CastleMove(options[index]));
                    int slot = Math.Min(count,candidates.Length-1);
                    if (count == candidates.Length && grade <= grades[slot]) continue;
                    while (slot > 0 && grade > grades[slot-1])
                    {
                        grades[slot] = grades[slot-1];
                        candidates[slot] = candidates[slot-1];
                        slot--;
                    }
                    grades[slot] = grade;
                    candidates[slot] = index;
                    count = Math.Min(count+1,candidates.Length);
                }
                return count;
            }

            bool LosesPayment(State state, CastleMove move, int preferredResource,
                AiRoundWeights materialWeights, out bool flexible, out double value)
            {
                flexible = false;
                bool blocked = false;
                value = 0;
                int seat = state.active;
                probe.State.CopyFrom(state);
                probe.ApplySimulation(move.Id, stopAtChance:!scoring.preset.Omniscient);
                for (int depth = 0; depth < PaymentFollowUpSteps && !probe.PendingChance &&
                    probe.State.active == seat && probe.State.tasks.Count > 0; depth++)
                {
                    var task = probe.State.tasks[0];
                    probe.FillTaskChoices(options, task);
                    if (options.Count == 0) break;
                    var choice = BestChoice(preferredResource, ref flexible);
                    if (ResolveChoice(choice,out string exchange))
                    {
                        blocked = true;
                        if (materialWeights == null) return true;
                    }
                    probe.ApplySimulation(exchange ?? choice.Id, stopAtChance:!scoring.preset.Omniscient);
                }
                if (materialWeights != null) value = Material(seat, materialWeights);
                return blocked;
            }

            bool ResolveChoice(CastleMove choice, out string exchange)
            {
                exchange = null;
                var task = probe.State.tasks[0];
                if (choice.Is("skip")) return PaymentBlocked(task,out exchange);
                if (!choice.Is("skip-effect")) return false;
                var skipped = task.children[choice.First];
                if (task.kind == "round-gardens") skipped = Gardens[probe.State.gardens[skipped.arg]-1];
                return PaymentBlocked(skipped,out exchange);
            }

            CastleMove BestChoice(int preferredResource, ref bool flexible)
            {
                CastleMove best = default;
                double value = double.NegativeInfinity;
                foreach (var option in options)
                {
                    var move = new CastleMove(option);
                    if (move.Is("resource"))
                    {
                        flexible |= options.Count > 1;
                        if (move.First == preferredResource) return move;
                    }
                    double estimate = scoring.MoveValue(move);
                    if (estimate <= value) continue;
                    best = move;
                    value = estimate;
                }
                return best;
            }

            bool PaymentBlocked(Effect task, out string exchange)
            {
                exchange = null;
                if (task.kind == "courtier" && task.arg != 0) return false;
                if (task.kind is not ("pay" or "gardener" or "warrior" or "courtier" or "card-actions") &&
                    (!task.kind.StartsWith("tile-", StringComparison.Ordinal) || task.kind == "tile-color")) return false;
                if (HasPayment(task)) return false;

                var stock = probe.Current.resources;
                Span<int> saved = stackalloc int[(int)Resource.Seal+1];
                var balances = stock.AsSpan(0, saved.Length);
                balances.CopyTo(saved);
                try
                {
                    // Use the real choice generator to distinguish a missing payment from
                    // an unavailable piece, board destination or personal domain action.
                    for (int i = 0; i < saved.Length; i++)
                        stock[i] = i == (int)Resource.Coin ? Math.Max(8, saved[i]) : Rules.ResourceLimit((Resource)i);
                    if (!HasPayment(task)) return false;
                    if (task.kind == "pay" && task.children[0].kind is "gardener" or "warrior" or "courtier" &&
                        !HasPayment(task.children[0])) return false;
                    saved.CopyTo(balances);

                    int seals = saved[(int)Resource.Seal];
                    for (int i = 0; i < (int)Resource.Seal; i++)
                    {
                        int rate = i == (int)Resource.Coin ? 1 : 2;
                        int limit = Math.Min(seals/rate, Rules.ResourceLimit((Resource)i)-saved[i]);
                        for (int units = 1; units <= limit; units++)
                        {
                            stock[i] = saved[i]+units;
                            stock[(int)Resource.Seal] = seals-units*rate;
                            if (!HasPayment(task)) continue;
                            exchange = "trade:"+i;
                            return false;
                        }
                        stock[i] = saved[i];
                        stock[(int)Resource.Seal] = seals;
                    }
                    return true;
                }
                finally { saved.CopyTo(balances); }
            }

            bool HasPayment(Effect task)
            {
                probe.FillTaskChoices(paymentOptions, task);
                foreach (var option in paymentOptions)
                    if (option.id != "skip") return true;
                return false;
            }

            double Material(int seat, AiRoundWeights weights)
            {
                probe.ScorePlayer(seat, score);
                if (weights.inventoryUse > 0 && weights.chainPaymentPenalty > 0 && scoring.IsLastPlacement(seat))
                    return score.total;
                var player = probe.State.players[seat];
                double value = score.total - score.resources;
                for (int index = 0; index <= (int)Resource.Seal; index++)
                {
                    var resource = (Resource)index;
                    int amount = player.resources[index];
                    if (resource <= Resource.Pearl && weights.inventoryUse > 0 && weights.chainPaymentPenalty > 0)
                    {
                        for (int stock = 0; stock < amount; stock++)
                            value += scoring.InventoryReward(player, resource, 1, stock);
                        continue;
                    }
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
                    value += scoring.OpeningPosition(player,seat,weights, includeFoodStock:weights.chainPaymentPenalty == 0);
                return value;
            }
        }
    }
}

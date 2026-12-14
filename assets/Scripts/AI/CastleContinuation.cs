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
            readonly CastleDeploymentChoices deploymentChoices;
            readonly Score score = new Score();
            readonly List<Choice> options = new List<Choice>(32);
            readonly List<Choice> paymentOptions = new List<Choice>(32);
            Route[] frontier, next;

            sealed class Route
            {
                internal readonly State State;
                internal bool Blocked;
                internal double Rank;

                internal Route(int players) => State = WhiteCastle.State.CreateBuffer(players);
            }

            internal CastleContinuation(AiPreset preset, int count, bool simplifyActions = false,
                bool combineCardRewards = false, bool simplifyCourtierActions = false,
                bool collapseEquivalentCourtierChoices = true)
            {
                probe = Rules.ForSimulation(count,simplifyActions,preset.SimplifyForSeat,combineCardRewards,
                    simplifyCourtierActions,collapseEquivalentCourtierChoices);
                scoring = new CastleHeuristics(probe, preset, count);
                deploymentChoices = new CastleDeploymentChoices(probe);
            }

            internal double AnalysisAdjustment(CastleHeuristics source, CastleMove move, AiRoundWeights weights,
                bool resource)
            {
                var state = source.S;
                int seat = state.active;
                probe.State.CopyFrom(state);
                if (!resource)
                {
                    double before = Material(seat, weights);
                    probe.ApplySimulation(move.Id, stopAtChance: true);
                    Estimate(source, move, weights, out double gain, out double development);
                    double net = weights.immediate * (SettleAnalysis(seat, weights) - before - gain) - development;
                    double limit = 3 * weights.immediate;
                    return weights.actionChain * Math.Max(-limit, Math.Min(limit, net));
                }

                // Compare the same pending actions with and without the resource just gained.
                probe.ApplySimulation(move.Id, stopAtChance: true);
                double after = Material(seat, weights);
                double funded = SettleAnalysis(seat, weights) - after;
                probe.State.CopyFrom(state);
                probe.ApplySimulation(move.Id, stopAtChance: true);
                var stock = probe.State.players[seat].resources;
                Span<int> received = stackalloc int[3];
                received.Clear();
                if (move.Is("resource")) received[move.First] = 1;
                else
                {
                    received[0] = move.First;
                    received[1] = move.Second;
                    received[2] = move.Third;
                }
                for (int index = 0; index < received.Length; index++)
                    stock[index] -= Math.Min(received[index], Math.Max(0, stock[index] - state.players[seat].resources[index]));
                double unfunded = Material(seat, weights);
                double correction = funded - (SettleAnalysis(seat, weights) - unfunded);
                return weights.actionChain * weights.immediate * Math.Max(-3, Math.Min(3, correction));
            }

            double SettleAnalysis(int seat, AiRoundWeights weights)
            {
                for (int depth = 0; depth < FollowUpSteps && !probe.PendingChance &&
                    probe.State.active == seat && probe.State.tasks.Count > 0; depth++)
                {
                    probe.FillChoices(options);
                    if (options.Count == 0) break;
                    scoring.ResetOpponentChoices();
                    bool flexible = false;
                    var choice = BestChoice(-1, ref flexible);
                    probe.ApplySimulation(choice.Id, stopAtChance: true);
                }
                return Material(seat, weights);
            }

            internal double Adjustment(CastleHeuristics source, CastleMove move, AiRoundWeights weights, bool thorough)
            {
                var state = source.S;
                if (weights.actionChain == 0) return PaymentAdjustment(state, move, weights);
                bool allocation = move.Is("resources");
                bool resource = allocation || move.Is("resource");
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
                    bool completed = thorough && scoring.preset.Duel &&
                        (scoring.preset.Omniscient || scoring.preset.publicDuelSearch) &&
                        TrySettleBranches(move, weights, cost, out settled, out blocked);
                    double penalty = completed ? (blocked ? -cost : 0) :
                        ProjectPayment(state, move, weights, weights, out settled);
                    Estimate(source, move, weights, out double gain, out double development);
                    double net = weights.immediate*(settled-initial-gain)-development;
                    double limit = (2+weights.inventoryUse*2)*weights.immediate;
                    bool allowFullGain = completed && state.round == State.RoundCount;
                    return penalty + weights.actionChain*Math.Max(-limit, allowFullGain ? net : Math.Min(limit, net));
                }
                ApplyMaterial(move.Id, stopAtChance:steps == FollowUpSteps || !scoring.preset.Omniscient);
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
                    // compare the continuation without the new stock.
                    probe.State.CopyFrom(state);
                    ApplyMaterial(move.Id, stopAtChance:true);
                    var stock = probe.State.players[seat].resources;
                    var before = state.players[seat].resources;
                    if (allocation)
                    {
                        Span<int> amounts = stackalloc int[] { move.First, move.Second, move.Third };
                        for (int index = 0; index < amounts.Length; index++)
                            stock[index] -= Math.Min(amounts[index], Math.Max(0, stock[index] - before[index]));
                    }
                    else
                    {
                        if (stock[move.First] <= before[move.First])
                            return PaymentAdjustment(state, move, weights);
                        stock[move.First]--;
                    }
                    double without = Material(seat,weights);
                    incremental -= Settle(seat,weights,steps) - without;
                }
                return PaymentAdjustment(state, move, weights) +
                    weights.actionChain*weights.immediate*Math.Max(-3, Math.Min(3, incremental));
            }

            double Settle(int seat, AiRoundWeights weights, int steps)
            {
                bool stopAtChance = steps == FollowUpSteps || !scoring.preset.Omniscient;
                SkipHeronStops(stopAtChance);
                for (int depth = 0; depth < steps && !probe.PendingChance &&
                    probe.State.active == seat && probe.State.tasks.Count > 0; depth++)
                {
                    FillMaterialChoices();
                    if (options.Count == 0) break;
                    bool flexible = false;
                    var choice = BestChoice(-1, ref flexible);
                    ApplyMaterial(choice.Id,stopAtChance);
                }
                return Material(seat,weights);
            }

            static bool IsChainDeployment(State state, CastleMove move) => move.Is("yard") ||
                move.Is("garden") && Gardens[state.gardens[move.First]-1].kind == "pay";

            static void Estimate(CastleHeuristics source, CastleMove move, AiRoundWeights weights,
                out double gain, out double development)
            {
                if (!move.Is("place") || move.Exchange.Seals > 0)
                {
                    source.MoveValue(move, out gain, out development, assessHeron:false);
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

            bool TrySettleBranches(CastleMove move, AiRoundWeights weights, double penalty,
                out double value, out bool blocked)
            {
                int seat = probe.State.active;
                int players = probe.State.players.Length;
                bool stopAtChance = !scoring.preset.Omniscient;
                ApplyMaterial(move.Id,stopAtChance);
                value = 0;
                blocked = false;
                if (stopAtChance && probe.PendingChance) return false;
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
                        FillMaterialChoices();
                        int selected = RankOptions(candidates,grades);
                        for (int index = 0; index < selected; index++)
                        {
                            if (index > 0) probe.State.CopyFrom(route.State);
                            var choice = new CastleMove(options[candidates[index]]);
                            bool lostPayment = ResolveChoice(choice,out string exchange);
                            bool routeBlocked = route.Blocked || lostPayment;
                            if (exchange != null) choice = new CastleMove(exchange);
                            ApplyMaterial(choice.Id,stopAtChance);
                            if (stopAtChance && probe.PendingChance) continue;
                            double settled = Material(seat,weights);
                            double rank = settled - (routeBlocked ? penaltyInMaterial : 0);
                            if (probe.State.active != seat || probe.State.tasks.Count == 0)
                            {
                                if (rank > best)
                                {
                                    best = rank;
                                    value = settled;
                                    blocked = routeBlocked;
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
                    double grade = scoring.MoveValue(new CastleMove(options[index]),out _,out _,assessHeron:false);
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
                bool stopAtChance = !scoring.preset.Omniscient;
                ApplyMaterial(move.Id,stopAtChance);
                for (int depth = 0; depth < PaymentFollowUpSteps && !probe.PendingChance &&
                    probe.State.active == seat && probe.State.tasks.Count > 0; depth++)
                {
                    FillMaterialChoices();
                    if (options.Count == 0) break;
                    var choice = BestChoice(preferredResource, ref flexible);
                    if (ResolveChoice(choice,out string exchange))
                    {
                        blocked = true;
                        if (materialWeights == null) return true;
                    }
                    ApplyMaterial(exchange ?? choice.Id,stopAtChance);
                }
                if (materialWeights != null) value = Material(seat, materialWeights);
                return blocked;
            }

            void FillMaterialChoices()
            {
                probe.FillTaskChoices(options,probe.State.tasks[0]);
                deploymentChoices.Filter(options, addFundingTrades:true);
                scoring.PruneRewardChoices(options);
            }

            void ApplyMaterial(string id, bool stopAtChance)
            {
                probe.ApplySimulation(id,stopAtChance);
                SkipHeronStops(stopAtChance);
            }

            void SkipHeronStops(bool stopAtChance)
            {
                // Crossings are settled by the track evaluator, outside the payment horizon.
                while (!probe.PendingChance && probe.State.tasks.Count > 0 && probe.State.tasks[0].kind == "influence")
                    probe.ApplySimulation("stop",stopAtChance);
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
                    double estimate = scoring.MoveValue(move,out _,out _,assessHeron:false);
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
                var paidDeployment = CastleDeploymentChoices.DeploymentPayment(task);
                if (paidDeployment == null ? HasPayment(task) : deploymentChoices.CanFund(paidDeployment)) return false;

                var stock = probe.Current.resources;
                int budget = probe.ExchangeBudget;
                Span<int> saved = stackalloc int[(int)Resource.Seal+1];
                var balances = stock.AsSpan(0, saved.Length);
                balances.CopyTo(saved);
                try
                {
                    // Use the real choice generator to distinguish a missing payment from
                    // an unavailable piece, board destination or personal domain action.
                    for (int i = 0; i < saved.Length; i++)
                        stock[i] = i == (int)Resource.Coin ? Math.Max(8, saved[i]) : Rules.ResourceLimit((Resource)i);
                    if (paidDeployment != null) return deploymentChoices.CanFund(paidDeployment);
                    if (!HasPayment(task)) return false;
                    saved.CopyTo(balances);

                    int seals = saved[(int)Resource.Seal];
                    for (int i = 0; i < (int)Resource.Seal; i++)
                    {
                        int rate = i == (int)Resource.Coin ? 1 : 2;
                        int limit = Math.Min(budget/rate, Rules.ResourceLimit((Resource)i)-saved[i]);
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
                var player = probe.State.players[seat];
                double value = score.total - score.resources - score.influence;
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
                return value;
            }
        }
    }

    // Use the same deployment policy in search, simulated replies and final plan review.
    internal sealed class CastleDeploymentChoices
    {
        const int Unavailable = -1;
        readonly Rules rules;
        readonly List<Choice> deployments = new List<Choice>(24);
        readonly List<Effect> protectedActions = new List<Effect>(5);
        static readonly Effect Courtier = Catalog.Do("courtier");
        static readonly Effect Gardener = Catalog.Do("gardener");
        static readonly Effect Warrior = Catalog.Do("warrior");

        internal CastleDeploymentChoices(Rules rules) => this.rules = rules;

        internal void Filter(List<Choice> choices, bool addFundingTrades = false)
        {
            if (rules.State.tasks.Count == 0 ||
                rules.SimplifyActions && choices.Exists(choice => choice.exchange.Seals > 0)) return;
            var task = rules.State.tasks[0];
            if (rules.SimplifiesCourtierActions && task.kind == "courtier") return;
            int requiredTrades = 0;
            protectedActions.Clear();
            if (IsDeployment(task) || IsPaidDeployment(task))
            {
                int funding = Funding(task);
                if (funding != Unavailable)
                {
                    choices.RemoveAll(choice => choice.id == "skip");
                    if (funding == 0 && IsDeployment(task)) return;
                    requiredTrades |= funding;
                    protectedActions.Add(task);
                }
                else if (IsPaidDeployment(task))
                    choices.RemoveAll(choice => choice.id == "pay");
            }
            else if (task.kind == "principal-choice")
            {
                var other = task.amount == 0 ? Gardener : Warrior;
                int courtier = Funding(Courtier), alternative = Funding(other);
                if (courtier == Unavailable && alternative == Unavailable) return;
                for (int index = choices.Count-1; index >= 0; index--)
                {
                    var move = new CastleMove(choices[index]);
                    if (move.Is("skip") || move.Is("principal") &&
                        (move.Id == "principal:courtier" ? courtier : alternative) == Unavailable) choices.RemoveAt(index);
                }
                return;
            }
            else if (task.kind is "card-actions" or "order" or "round-gardens")
            {
                for (int index = 0; index < task.children.Count; index++)
                {
                    var child = task.children[index];
                    var action = task.kind == "card-actions" ? child.children[0] :
                        task.kind == "round-gardens" ? Catalog.Garden(rules.State.gardens[child.arg]) : child;
                    if (!IsPaidDeployment(action)) continue;
                    int funding = Funding(action);
                    if (funding != Unavailable)
                    {
                        requiredTrades |= funding;
                        protectedActions.Add(action);
                        if (task.kind == "card-actions" && task.children.Count == 1)
                            choices.RemoveAll(choice => choice.id == "skip");
                        else
                            choices.RemoveAll(choice => choice.id == $"skip-effect:{index}");
                    }
                    else if (task.kind != "card-actions")
                        choices.RemoveAll(choice => choice.id == $"pay-effect:{index}");
                    else if (task.children.Count == 1 && choices.Exists(choice => choice.id == "skip"))
                        choices.RemoveAll(choice => choice.id == $"card-row:{child.amount}");
                }
            }
            if (protectedActions.Count == 0) return;

            var stock = rules.Current.resources;
            for (int index = choices.Count-1; index >= 0; index--)
            {
                var move = new CastleMove(choices[index]);
                if (!move.Is("trade")) continue;
                int resource = move.First;
                if ((requiredTrades & (1 << resource)) != 0) continue;
                int cost = ExchangeCost(resource);
                stock[resource]++;
                stock[(int)Resource.Seal] -= cost;
                bool affordable = true;
                try
                {
                    foreach (var action in protectedActions)
                        if (!CanFund(action)) { affordable = false; break; }
                }
                finally
                {
                    stock[resource]--;
                    stock[(int)Resource.Seal] += cost;
                }
                if (!affordable) choices.RemoveAt(index);
            }
            if (addFundingTrades)
                for (int resource = 0; resource < (int)Resource.Seal; resource++)
                    if ((requiredTrades & (1 << resource)) != 0)
                        choices.Add(new Choice("trade:"+resource,""));
        }

        internal bool CanFund(Effect action) => Funding(action) != Unavailable;

        internal static Effect DeploymentPayment(Effect task)
        {
            var action = task.kind == "card-actions" && task.children.Count == 1 ? task.children[0].children[0] : task;
            return IsPaidDeployment(action) ? action : null;
        }

        int Funding(Effect action)
        {
            if (!IsPaidDeployment(action)) return DeploymentFunding(action);
            var stock = rules.Current.resources;
            int resource = action.arg;
            int missing = Math.Max(0,action.amount-stock[resource]);
            int budget = rules.SimplifyActions ? stock[(int)Resource.Seal] : rules.ExchangeBudget;
            if (missing > 0 && (resource == (int)Resource.Seal ||
                budget < missing*ExchangeCost(resource))) return Unavailable;
            stock[resource] += missing-action.amount;
            stock[(int)Resource.Seal] -= missing*ExchangeCost(resource);
            try
            {
                if (DeploymentFunding(action.children[0]) == Unavailable) return Unavailable;
                return missing == 0 || rules.SimplifyActions ? 0 : 1 << resource;
            }
            finally
            {
                stock[(int)Resource.Seal] += missing*ExchangeCost(resource);
                stock[resource] += action.amount-missing;
            }
        }

        int DeploymentFunding(Effect action)
        {
            if (HasDeployment(action)) return 0;
            if (action.kind == "courtier" && action.arg != 0) return Unavailable;
            if (action.kind == "courtier")
                return CombineFunding(ExchangeFor(action,Resource.Coin),ExchangeFor(action,Resource.Pearl));
            return ExchangeFor(action,action.kind == "gardener" ? Resource.Food : Resource.Iron);
        }

        int ExchangeFor(Effect action, Resource resource)
        {
            var stock = rules.Current.resources;
            int index = (int)resource;
            int cost = ExchangeCost(index);
            int units = Math.Min(rules.ExchangeBudget/cost,Rules.ResourceLimit(resource)-stock[index]);
            if (units <= 0) return Unavailable;
            stock[index] += units;
            try { return HasDeployment(action) ? 1 << index : Unavailable; }
            finally { stock[index] -= units; }
        }

        bool HasDeployment(Effect action)
        {
            rules.FillTaskChoices(deployments,action);
            return deployments.Count > 1;
        }

        static bool IsDeployment(Effect action) => action.kind is "courtier" or "gardener" or "warrior";
        static bool IsPaidDeployment(Effect action) => action.kind == "pay" && IsDeployment(action.children[0]);
        static int ExchangeCost(int resource) => resource == (int)Resource.Coin ? 1 : 2;
        static int CombineFunding(int first, int second) =>
            first == Unavailable ? second : second == Unavailable ? first : first | second;
    }
}

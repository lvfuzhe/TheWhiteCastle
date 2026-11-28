using System;

namespace WhiteCastle
{
    internal sealed partial class CastleHeuristics
    {
        int RemainingInRound(int seat)
        {
            if (S.phase == Phase.RoundEnd || S.phase == Phase.Finished) return 0;
            if (S.phase == Phase.Draft) return 3;
            int count = S.players.Length;
            int used = S.turn / count + (Array.IndexOf(S.order, seat) < S.turn % count ? 1 : 0);
            if (S.active == seat && S.placed) used++;
            return Math.Max(0, 3-used);
        }

        int RemainingPlacements(int seat) => RemainingInRound(seat) + 3*(State.RoundCount-S.round);

        internal bool IsLastPlacement(int seat) => S.phase == Phase.Playing && S.round == State.RoundCount &&
            S.active == seat && RemainingInRound(seat) == (S.placed ? 0 : 1);

        internal bool CanReviewWarriorDeployment() => S.phase == Phase.Playing && S.round == State.RoundCount &&
            RemainingInRound(S.active) == 2 && rules.Current.Get(Resource.Iron) >= 3 &&
            Count(rules.Current.warriors) < 5 && Count(rules.Current.courtiers,1) > 0;

        int CountBridge(int color)
        {
            int count = 0;
            foreach (var die in S.bridge) if (die.color == color) count++;
            return count;
        }

        static double LeaveDiceProbability(int matching, int dice, int picks)
        {
            if (matching == 0) return 0;
            if (picks < matching) return 1;
            double empty = 1;
            for (int index = 0; index < matching; index++)
                empty *= (picks-index)/(double)(dice-index);
            return Math.Max(0, 1-empty);
        }

        int RoundPicks()
        {
            int picks = 0;
            foreach (int seat in S.order) picks += RemainingInRound(seat);
            return picks;
        }

        double GardenActivations(int garden, int seat, int matching)
        {
            if (S.round == State.RoundCount) return 0;
            int count = S.players.Length;
            int futureRewards = State.RoundCount-S.round-1;
            double future = futureRewards*.65*LeaveDiceProbability(count+1, 3*(count+1), 3*count);
            double current = S.phase == Phase.RoundEnd ? PendingGardenActivation(seat,garden) :
                LeaveDiceProbability(matching,S.bridge.Count,RoundPicks());
            return current+future;
        }

        double ProjectedGarden(Player player, int garden, int seat, int matching) =>
            GardenActivations(garden,seat,matching)*Math.Max(0,GardenReward(player,garden));

        double GardenPickChange(Player player, int color, int coins, bool left)
        {
            if (S.round == State.RoundCount) return 0;
            bool paidOutlook = preset.ForRound(S.round).chainPaymentPenalty > 0;
            if (paidOutlook && left)
                foreach (var effect in player.lantern)
                    if (effect.kind == "gain" && effect.arg == (int)Resource.Coin) coins += effect.amount;
            double change = 0;
            int dice = S.bridge.Count, picks = RoundPicks();
            foreach (int garden in player.gardeners)
            {
                if (garden < 0 || !paidOutlook && garden/2 != color) continue;
                int matching = CountBridge(garden/2);
                double before = GardenReward(player,garden);
                double after = paidOutlook ? GardenReward(player,garden,coins) : before;
                change += after*LeaveDiceProbability(matching-(garden/2 == color ? 1 : 0),dice-1,picks-1) -
                    before*LeaveDiceProbability(matching,dice,picks);
            }
            return change;
        }

        double GardenReward(Player player, int garden, int coinChange = 0)
        {
            var reward = Gardens[S.gardens[garden]-1];
            if (reward.kind != "pay" || preset.ForRound(S.round).chainPaymentPenalty == 0)
                return Reward(reward,player);

            int coins = player.Get(Resource.Coin);
            int seals = player.Get(Resource.Seal);
            int cash = coins+coinChange;
            int exchange = Math.Max(0,reward.amount-cash);
            if (exchange > seals) return 0;
            int slot = Array.IndexOf(player.gardeners,garden) < 0 ? Array.IndexOf(player.gardeners,-1) : -1;
            int food = player.Get(Resource.Food);
            if (slot >= 0)
            {
                player.gardeners[slot] = garden;
                player.resources[(int)Resource.Food] -= Catalog.GardenCost[S.gardens[garden]-1];
            }
            player.resources[(int)Resource.Coin] = cash+exchange-reward.amount;
            player.resources[(int)Resource.Seal] = seals-exchange;
            try
            {
                var action = reward.children[0];
                double gain = 0;
                if (action.kind == "tile-any")
                {
                    foreach (int card in S.rooms)
                        if (card != 0)
                            foreach (var row in Catalog.Cards[card].rows) gain = Math.Max(gain,Reward(row,player));
                }
                else if (action.kind == "domain" && player.actionCard != 0)
                {
                    for (int color = 0; color < 3; color++)
                        if (S.phase != Phase.RoundEnd || rules.CanUseDomainBonus(color))
                            gain = Math.Max(gain,Destination(player,color,8));
                }
                else gain = Reward(action,player);
                return Math.Max(0,gain-reward.amount*Unit(Resource.Coin,cash));
            }
            finally
            {
                player.resources[(int)Resource.Coin] = coins;
                player.resources[(int)Resource.Seal] = seals;
                if (slot >= 0)
                {
                    player.gardeners[slot] = -1;
                    player.resources[(int)Resource.Food] = food;
                }
            }
        }

        bool CanReplaceCard(int room) => (room <= 3 ? S.stewardDeck : S.diplomatDeck).Count > 0;

        double LanternGrowth(Player player, int turns)
        {
            if (turns <= 0 || player.actionCard == 0) return 0;
            // Roughly half the remaining placements can use a left endpoint.
            // The card pays repeatedly, so price a single copy at a usable stock level.
            var card = Catalog.Cards[player.actionCard];
            var resource = (Resource)card.back.arg;
            return .45*turns*card.back.amount*Unit(resource,Math.Min(3,player.Get(resource)));
        }

        double AudienceOutlook(Player player)
        {
            int turns = RemainingPlacements(S.active) - (S.placed ? 0 : 1);
            if (turns <= 1 || S.stewardDeck.Count+S.diplomatDeck.Count == 0) return 0;
            double readiness = Math.Min(2,player.Get(Resource.Pearl))/2.0;
            return .45*readiness*LanternGrowth(player,turns-1);
        }

        static int SpendableStock(Player player, Resource resource, int turns)
        {
            if (turns == 0) return 0;
            int actions = (turns+2)/3;
            return resource switch
            {
                Resource.Food => Math.Min(5-Count(player.gardeners),actions)*3,
                Resource.Iron => Math.Min(5-Count(player.warriors),actions)*5,
                _ => Count(player.courtiers,6) == 5 ? 0 : 2+2*actions
            };
        }

        double InventoryReward(Player player, Resource resource, int amount, int stock)
        {
            int gained = Math.Min(amount,Rules.ResourceLimit(resource)-stock);
            double unit = Unit(resource,stock);
            if (resource > Resource.Pearl || gained <= 0) return gained*unit;
            var weights = preset.ForRound(S.round);
            double openingFood = resource == Resource.Food ? weights.openingGarden : 0;
            if (weights.inventoryUse == 0 && openingFood == 0) return gained*unit;

            // Keep the first deployable payment valuable and taper speculative stock.
            int turns = 3*(State.RoundCount+1-S.round) - S.turn/S.players.Length;
            int budget = SpendableStock(player,resource,turns);
            int speculative = Math.Min(gained,Math.Max(0,stock+gained-Math.Min(5,budget)));
            int surplus = Math.Min(speculative,Math.Max(0,stock+gained-budget));
            double value = unit*(gained-weights.inventoryUse*(.35*speculative+.45*surplus));
            if (openingFood > 0)
            {
                int needed = OpeningFoodBudget(player);
                int extra = Math.Min(gained,Math.Max(0,stock+gained-needed));
                value *= 1-openingFood*.85*extra/gained;
            }
            return value;
        }

        int OpeningFoodBudget(Player player)
        {
            if (Array.IndexOf(player.gardeners,-1) < 0) return 0;
            int cheapest = int.MaxValue;
            for (int garden = 1; garden < S.gardens.Length; garden += 2)
                if (Array.IndexOf(player.gardeners,garden) < 0)
                    cheapest = Math.Min(cheapest,Catalog.GardenCost[S.gardens[garden]-1]);
            // Beyond the next free garden, keep a small reserve for later access.
            return cheapest == int.MaxValue ? 3 : cheapest+1;
        }

        double FlexibleResourceValue(Player player, int amount)
        {
            Span<int> stock = stackalloc int[3];
            player.resources.AsSpan(0,stock.Length).CopyTo(stock);
            double value = 0;
            for (int unit = 0; unit < amount; unit++)
            {
                int best = -1;
                double marginal = 0;
                for (int index = 0; index < stock.Length; index++)
                {
                    double reward = InventoryReward(player,(Resource)index,1,stock[index]);
                    if (reward <= marginal) continue;
                    marginal = reward;
                    best = index;
                }
                if (best < 0) break;
                value += marginal;
                stock[best]++;
            }
            return value;
        }

        double OpeningGardenBonus(Player player, int garden, int seat)
        {
            if (garden%2 == 0) return 0;
            double reward = Reward(Gardens[S.gardens[garden]-1],player,false);
            return (1.0+.85*GardenActivations(garden,seat,CountBridge(garden/2)))*reward;
        }

        static int CheapWarriors(Player player)
        {
            int count = 0;
            foreach (int yard in player.warriors) if (yard == 0) count++;
            return count;
        }

        static double CheapWarriorCost(int alreadyPlaced) => 1.1 + .8*alreadyPlaced;

        double OpeningPosition(Player player, int seat, AiRoundWeights weights, bool includeFoodStock = true)
        {
            double value = 0;
            if (weights.openingGarden > 0)
            {
                if (includeFoodStock)
                {
                    int extra = Math.Max(0,player.Get(Resource.Food)-OpeningFoodBudget(player));
                    value -= weights.openingGarden*.32*extra;
                }
                foreach (int garden in player.gardeners)
                    if (garden >= 0)
                        value += weights.openingGarden*OpeningGardenBonus(player,garden,seat);
            }
            if (weights.openingCheapWarriorCost > 0)
            {
                int cheap = CheapWarriors(player);
                value -= weights.openingCheapWarriorCost*cheap*(.7+.4*cheap);
            }
            return value;
        }

        int PendingGardenActivation(int seat, int garden)
        {
            foreach (int queued in S.roundGardeners)
                if (queued/5 == seat && S.players[seat].gardeners[queued%5] == garden) return 1;
            if (seat == S.active)
                foreach (var task in S.tasks)
                    if (task.kind == "round-gardens")
                        foreach (var child in task.children)
                            if (child.arg == garden) return 1;
            return 0;
        }

        internal double GardenOutlook(Player player, int seat)
        {
            if (S.round == State.RoundCount) return 0;
            double value = 0;
            foreach (int garden in player.gardeners)
                if (garden >= 0) value += ProjectedGarden(player,garden,seat,CountBridge(garden/2));
            return value;
        }

        double WarriorOutlookChange(Player player, int courtier = -1, int room = -1, int yard = -1)
        {
            int turns = RemainingPlacements(S.active);
            return WarriorOutlook(player,turns,courtier,room,yard) - WarriorOutlook(player,turns);
        }

        internal double TrainingOutlook(int seat)
        {
            var player = S.players[seat];
            int turns = RemainingPlacements(seat);
            double future = ProjectedPromotions(player,turns);
            return future*WarriorMultiplier(player) + Count(player.warriors,2)*OpeningTrainingPremium(player,turns,future);
        }

        internal double DevelopmentOutlook(int seat)
        {
            var player = S.players[seat];
            int turns = RemainingPlacements(seat);
            var weights = preset.ForRound(S.round);
            return StrategicTrainingOutlook(seat) + .45*turns*weights.lanternGrowth*Lantern(player,false) +
                OpeningPosition(player,seat,weights,includeFoodStock:false);
        }

        bool UsesOpeningTraining(AiRoundWeights weights) => S.round == 1 && preset.PlansResourceUse(weights);

        bool UsesTerminalTraining(AiRoundWeights weights) => weights.terminalTraining > 0 && preset.PlansResourceUse(weights);

        internal bool UseIndependentScore(int seat) => UseIndependentScore(S.players[seat],seat);

        bool UseIndependentScore(Player player)
        {
            int seat = Array.IndexOf(S.players,player);
            return seat >= 0 && UseIndependentScore(player,seat);
        }

        bool UseIndependentScore(Player player, int seat)
        {
            if (!UsesTerminalTraining(preset.ForRound(Math.Min(S.round,State.RoundCount-1)))) return false;
            int turns = RemainingPlacements(seat);
            if (S.phase == Phase.Playing && S.active == seat && S.placed && S.tasks.Count > 0) turns++;
            int promotions = 4-Count(player.courtiers,1);
            if (promotions <= 0 || turns >= 4) return false;
            if (promotions > turns+1) return true;
            if (turns > 2) return false;
            int audiences = Math.Max(0,4-Count(player.courtiers));
            int seals = player.Get(Resource.Seal);
            int coin = Math.Max(0,2*audiences-player.Get(Resource.Coin));
            int coinTrade = Math.Min(coin,seals);
            int pearl = Math.Max(0,2*promotions-player.Get(Resource.Pearl)-(seals-coinTrade)/2);
            // One extra promotion can come from a training or garden chain.
            int fundingTurns = Math.Max(0,turns-promotions+1);
            return coin-coinTrade+pearl > 2+3*fundingTurns;
        }

        double WarriorBias(Player player, AiRoundWeights weights) =>
            UseIndependentScore(player) ? 0 : weights.warrior*(1-weights.warriorPotential);

        internal double StrategicTrainingOutlook(int seat)
        {
            var weights = preset.ForRound(S.round);
            if (UseIndependentScore(seat)) return 0;
            double original = TrainingOutlook(seat);
            return UsesTerminalTraining(weights) ?
                (1-weights.terminalTraining)*original + weights.terminalTraining*TerminalTrainingOutlook(seat) : original;
        }

        internal readonly struct TrainingProjection
        {
            internal readonly int Iron, Coin, Pearl, Actions;
            internal readonly int WarriorGain, CourtierGain;
            internal readonly double Value;

            internal TrainingProjection(int iron, int coin, int pearl, int actions,
                int warriorGain, int courtierGain, double value)
            {
                Iron = iron;
                Coin = coin;
                Pearl = pearl;
                Actions = actions;
                WarriorGain = warriorGain;
                CourtierGain = courtierGain;
                Value = value;
            }
        }

        internal bool TryTrainingTarget(int seat, int promotedTarget, int heavyTarget, out TrainingProjection projection)
        {
            var p = S.players[seat];
            return TryTrainingTarget(p,RemainingPlacements(seat),Count(p.courtiers,1),Count(p.warriors,2),
                Count(p.warriors),WarriorMultiplier(p),promotedTarget,heavyTarget,out projection);
        }

        static bool TryTrainingTarget(Player p, int turns, int promoted, int heavy, int trained, int multiplier,
            int promotedTarget, int heavyTarget, out TrainingProjection projection)
        {
            projection = default;
            int missingHeavy = Math.Max(0,heavyTarget-heavy);
            int promotions = Math.Max(0,promotedTarget-promoted);
            int audiences = Math.Max(0,promotions-Count(p.courtiers)+promoted);
            int actions = missingHeavy+promotions;
            if (turns == 0 || missingHeavy > p.warriors.Length-trained || Math.Max(missingHeavy,promotions) > turns+1)
                return false;

            int iron = Rules.YardCost(2)*missingHeavy, coin = 2*audiences, pearl = 2*promotions;
            int warriorGain = (promoted+promotions)*(multiplier+2*missingHeavy)-promoted*multiplier;
            int courtierGain = promotions*(Rules.CourtierPoints(1)-Rules.CourtierPoints(0)) +
                audiences*Rules.CourtierPoints(0);

            // Count likely lantern receipts once per resource. Seals can fund only one payment each.
            double ironIncome = 0, coinIncome = 0, pearlIncome = 0;
            foreach (var reward in p.lantern)
            {
                if (reward.kind != "gain") continue;
                if (reward.arg == (int)Resource.Iron) ironIncome += reward.amount;
                if (reward.arg == (int)Resource.Coin) coinIncome += reward.amount;
                if (reward.arg == (int)Resource.Pearl) pearlIncome += reward.amount;
            }
            double leftPicks = .35*turns;
            double missingIron = Math.Max(0,iron-p.Get(Resource.Iron)-leftPicks*ironIncome);
            double missingCoin = Math.Max(0,coin-p.Get(Resource.Coin)-leftPicks*coinIncome);
            double missingPearl = Math.Max(0,pearl-p.Get(Resource.Pearl)-leftPicks*pearlIncome);
            double seals = p.Get(Resource.Seal);
            double coinTrade = Math.Min(seals,missingCoin);
            missingCoin -= coinTrade;
            double missingGoods = Math.Max(0,missingIron+missingPearl-(seals-coinTrade)/2);

            // Allow overlap through chains while reserving placement capacity for gardening and income.
            double deploymentTurns = Math.Max(missingHeavy,promotions)+.5*Math.Min(missingHeavy,promotions);
            double pressure = Math.Max(0,deploymentTurns+(missingGoods+missingCoin)/3+.5-turns);
            double fundedValue = Math.Max(0,warriorGain+courtierGain-1.2*missingGoods-.65*missingCoin);
            double value = fundedValue/(4+deploymentTurns+2*pressure);
            projection = new TrainingProjection(iron,coin,pearl,actions,warriorGain,courtierGain,value);
            return true;
        }

        double TerminalTrainingOutlook(int seat)
        {
            var player = S.players[seat];
            int turns = RemainingPlacements(seat);
            if (turns == 0) return 0;
            int promoted = Count(player.courtiers,1), heavy = Count(player.warriors,2);
            int trained = Count(player.warriors), multiplier = trained+heavy;
            double best = 0;
            for (int target = 4; target <= 5; target++)
                for (int heavyTarget = 2; heavyTarget <= 3; heavyTarget++)
                    if (TryTrainingTarget(player,turns,promoted,heavy,trained,multiplier,target,heavyTarget,out var projection))
                        best = Math.Max(best, projection.Value);
            return best;
        }

        double OpeningTrainingValue(Player player, int yard, AiRoundWeights weights)
        {
            if (!UsesOpeningTraining(weights)) return 0;
            int seat = Array.IndexOf(S.players,player);
            if (seat < 0 || UseIndependentScore(player,seat)) return 0;
            int turns = RemainingPlacements(seat);
            double future = ProjectedPromotions(player,turns);
            return yard == 2 ? 2*future+OpeningTrainingPremium(player,turns,future) : future;
        }

        double OpeningTrainingPremium(Player player, int turns, double future)
        {
            if (!UsesOpeningTraining(preset.ForRound(S.round))) return 0;
            // Only price a constrained slot when the remaining turns could fill most of the roster.
            double scarcity = Math.Min(1,turns/8.0);
            return .5*(Count(player.courtiers,1)+future)*scarcity;
        }

        static double ProjectedPromotions(Player player, int turns)
        {
            int atGate = Count(player.courtiers)-Count(player.courtiers,1);
            return .55*ExpectedPromotions(turns,atGate,5-Count(player.courtiers),
                player.Get(Resource.Coin),player.Get(Resource.Pearl));
        }

        static double WarriorOutlook(Player player, int turns, int courtier = -1, int room = -1, int yard = -1)
        {
            if (turns == 0) return 0;
            int promotions = Count(player.courtiers,1);
            int warriors = Count(player.warriors);
            int multiplier = WarriorMultiplier(player);
            int atGate = Count(player.courtiers)-promotions;
            int reserveCourtiers = 5-atGate-promotions;
            int coins = player.Get(Resource.Coin);
            int pearl = player.Get(Resource.Pearl);
            int iron = player.Get(Resource.Iron);
            if (room == 0)
            {
                atGate++;
                reserveCourtiers--;
                coins -= 2;
            }
            else if (room > 0)
            {
                int previous = player.courtiers[courtier];
                if (previous == 0) { atGate--; promotions++; }
                pearl -= Rules.Floor(room)-Rules.Floor(previous) == 1 ? 2 : 5;
            }
            if (yard >= 0)
            {
                warriors++;
                multiplier += yard == 2 ? 2 : 1;
                iron -= Rules.YardCost(yard);
            }

            // Budget part of the remaining actions for obtaining missing resources,
            // and count only the gain over the already scored product.
            double futurePromotions = ExpectedPromotions(turns,atGate,reserveCourtiers,coins,pearl);
            double futureWarriors = Math.Min(5-warriors, Math.Min(turns*.32,Math.Max(0,iron)+turns*.20));
            double futureMultiplier = futureWarriors + Math.Min(futureWarriors,Math.Max(0,iron-3)/3.0);
            return .55*(promotions*futureMultiplier + multiplier*futurePromotions + futurePromotions*futureMultiplier);
        }

        static double ExpectedPromotions(int turns, int atGate, int reserveCourtiers, int coins, int pearl)
        {
            double join = Math.Min(reserveCourtiers,Math.Min(turns*.22,Math.Max(0,coins)/2.0));
            return Math.Min(atGate+join,Math.Min(turns*.32,(Math.Max(0,pearl)+turns*.20)/2));
        }

        // Scratch storage for reply estimates only while scoring a batch of legal moves.
        readonly OpponentChoices[] replyCache = new OpponentChoices[16];
        int replyCount;
        bool replyBeforeCached;
        OpponentChoices replyBefore;

        internal void ResetOpponentChoices()
        {
            replyCount = 0;
            replyBeforeCached = false;
        }

        struct OpponentChoices
        {
            internal int RemovedDie, BestSpace, FirstCost, SecondCost;
            internal double First, Second;

            internal void Include(int space, double value, int cost)
            {
                if (value > First || value == First && cost < FirstCost)
                {
                    if (space != BestSpace) { Second = First; SecondCost = FirstCost; }
                    BestSpace = space;
                    First = value;
                    FirstCost = cost;
                }
                else if (space != BestSpace && (value > Second || value == Second && cost < SecondCost))
                {
                    Second = value;
                    SecondCost = cost;
                }
            }
        }

        double OpponentPlacementValue(Die removed, Space occupied, AiRoundWeights weights)
        {
            int opponent = 1-S.active;
            if (RemainingInRound(opponent) == 0) return 0;
            if (!replyBeforeCached)
            {
                replyBefore = OpponentPlacements(opponent,null);
                replyBeforeCached = true;
            }
            int found = 0;
            while (found < replyCount && replyCache[found].RemovedDie != removed.id) found++;
            if (found == replyCount) replyCache[replyCount++] = OpponentPlacements(opponent,removed);
            var after = replyCache[found];
            bool blocksBest = occupied.id < 7 && after.BestSpace == occupied.id;
            double value = blocksBest ? after.Second : after.First;
            return weights.opponentSupply*(replyBefore.First-value) +
                weights.opponentCost*((blocksBest ? after.SecondCost : after.FirstCost)-replyBefore.FirstCost);
        }

        OpponentChoices OpponentPlacements(int seat, Die removed)
        {
            var choices = new OpponentChoices { RemovedDie = removed?.id ?? -1, BestSpace = -1,
                First = double.NegativeInfinity, Second = double.NegativeInfinity };
            var player = S.players[seat];
            int coins = player.Get(Resource.Coin);
            double unit = Unit(player,Resource.Coin);
            double lantern = Lantern(player);
            for (int color = 0; color < 3; color++)
            {
                Die low = null, high = null;
                foreach (var die in S.bridge)
                {
                    if (die.color != color || die.id == removed?.id) continue;
                    if (low == null || Earlier(die,low)) low = die;
                    if (high == null || Earlier(high,die)) high = die;
                }
                if (low == null) continue;
                bool left = low != high || (removed?.color == color
                    ? Earlier(low,removed) : !S.SingleBridgeDieOnRight(color));
                AddEndpoint(ref choices,low,left,seat,player,coins,unit,lantern);
                if (low != high) AddEndpoint(ref choices,high,false,seat,player,coins,unit,lantern);
            }
            if (double.IsNegativeInfinity(choices.First)) choices.First = 0;
            if (double.IsNegativeInfinity(choices.Second)) choices.Second = 0;
            return choices;
        }

        static bool Earlier(Die a, Die b) => a.value < b.value || a.value == b.value && a.id < b.id;

        void AddEndpoint(ref OpponentChoices choices, Die die, bool left, int seat, Player player,
            int coins, double unit, double lantern)
        {
            foreach (var space in S.spaces)
            {
                if (!rules.CanPlaceFor(die,space,seat,coins)) continue;
                int net = rules.Difference(die,space);
                choices.Include(space.id, net*unit + (left ? lantern : 0) + Destination(player,die.color,space.id,net,left),
                    Math.Max(0,-net));
            }
        }
    }
}

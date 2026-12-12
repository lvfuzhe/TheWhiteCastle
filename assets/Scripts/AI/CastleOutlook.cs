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
            double current = S.phase == Phase.RoundEnd ? PendingGardenActivation(seat,garden) :
                LeaveDiceProbability(matching,S.bridge.Count,RoundPicks());
            return current+FutureGardenActivations();
        }

        double FutureGardenActivations()
        {
            int count = S.players.Length;
            return (State.RoundCount-S.round-1)*.65*LeaveDiceProbability(count+1,3*(count+1),3*count);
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
            if (weights.inventoryUse == 0) return gained*unit;

            // Keep the first deployable payment valuable and taper speculative stock.
            int turns = 3*(State.RoundCount+1-S.round) - S.turn/S.players.Length;
            int budget = SpendableStock(player,resource,turns);
            int speculative = Math.Min(gained,Math.Max(0,stock+gained-Math.Min(5,budget)));
            int surplus = Math.Min(speculative,Math.Max(0,stock+gained-budget));
            return unit*(gained-weights.inventoryUse*(.35*speculative+.45*surplus));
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

        internal double DevelopmentOutlook(int seat) =>
            .45*RemainingPlacements(seat)*preset.ForRound(S.round).lanternGrowth*Lantern(S.players[seat],false);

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

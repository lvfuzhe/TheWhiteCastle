using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    internal sealed partial class CastleHeuristics
    {
        const int IncomeDeploymentDepth = 3;

        internal void PruneRewardChoices(List<Choice> choices, bool greedyLastReward = false,
            bool prioritizeParallelIncome = true)
        {
            if (choices.Count < 2 || S.phase == Phase.Draft) return;
            if (S.tasks.Count == 0)
            {
                if (S.placed)
                {
                    int confirm = choices.FindIndex(choice => choice.id == "confirm");
                    if (confirm >= 0) KeepOnly(choices,confirm);
                }
                return;
            }
            var task = S.tasks[0];
            if (IsParallelTask(task))
            {
                if (prioritizeParallelIncome) PrioritizeParallelIncome(choices);
                return;
            }
            if (task.kind == "gain")
            {
                if (greedyLastReward || task.arg == (int)Resource.Seal && S.tasks.Count == 1)
                    KeepBest(choices);
                else if (task.arg == (int)Resource.Any) PruneFlexibleReward(choices,task.amount);
                return;
            }
            if (!(task.kind is "light" or "domain" or "pay") &&
                !task.kind.StartsWith("tile-",StringComparison.Ordinal)) return;

            Span<bool> pure = stackalloc bool[choices.Count];
            pure.Clear();
            int best = -1;
            double bestRank = double.NegativeInfinity;
            bool hasHeronChoice = false;
            foreach (var choice in choices)
            {
                var reward = SelectedReward(task,new CastleMove(choice));
                if (reward == null || !ContainsHeron(reward,rules.Current)) continue;
                hasHeronChoice = true;
                break;
            }
            Span<int> pending = stackalloc int[3];
            pending.Clear();
            QueueCosts(S.tasks,1,pending,2);
            for (int index = 0; index < choices.Count; index++)
            {
                var move = new CastleMove(choices[index]);
                var reward = SelectedReward(task,move);
                if (reward == null || !IsPureReward(reward)) continue;
                if (S.tasks.Count > 1 && FundsPending(reward,pending)) continue;
                pure[index] = true;
                double rank = MoveValue(move);
                if (rank <= bestRank) continue;
                best = index;
                bestRank = rank;
            }
            if (best < 0) return;
            if (S.tasks.Count == 1 && task.kind != "pay" && OnlyFreeRewards(choices,pure))
            {
                KeepOnly(choices,best);
                return;
            }
            bool mandatoryFreeReward = task.kind == "tile-light" && S.tasks.Count == 1 && !hasHeronChoice;
            for (int index = choices.Count-1; index >= 0; index--)
            {
                if (index == best) continue;
                string id = choices[index].id;
                if (pure[index] || mandatoryFreeReward && id == "skip" ||
                    task.kind == "light" && S.tasks.Count == 1 && id.StartsWith("trade:",StringComparison.Ordinal))
                    choices.RemoveAt(index);
            }
        }

        static bool IsParallelTask(Effect task) => task.kind is "card-actions" or "order" or "round-gardens";

        internal bool PrioritizeParallelIncome(List<Choice> choices)
        {
            if (choices.Count < 2 || S.tasks.Count == 0 || !IsParallelTask(S.tasks[0])) return false;
            var task = S.tasks[0];
            // Analysis handles two matching rows with the same fixed-reward rule as the five-iron yard.
            if (rules.CombinesCardRewards && task.kind == "card-actions" && task.children.Count == 2) return false;
            Span<int> gains = stackalloc int[(int)Resource.Any];
            int best = -1;
            for (int index = 0; index < choices.Count; index++)
            {
                var move = new CastleMove(choices[index]);
                if (!move.Is("card-row") && !move.Is("round-garden") && !move.Is("effect")) continue;
                var reward = SelectedReward(task,move);
                if (reward == null || !IsPureReward(reward)) continue;
                gains.Clear();
                int flexible = 0;
                CountReward(reward,gains,ref flexible);
                if (flexible > 0) continue;

                bool coins = gains[(int)Resource.Coin] > 0;
                bool capped = gains[(int)Resource.Food] > 0 || gains[(int)Resource.Iron] > 0 ||
                    gains[(int)Resource.Pearl] > 0 || gains[(int)Resource.Seal] > 0;
                if (!coins && (!capped || best >= 0)) continue;
                if (capped && !FitsActionLine(gains)) continue;
                best = index;
                if (coins) break;
            }
            if (best < 0) return false;
            KeepOnly(choices,best);
            return true;
        }

        bool FitsActionLine(ReadOnlySpan<int> gains)
        {
            // Ignore payments when proving a gain fits. They may be optional or happen after this reward.
            var player = rules.Current;
            int seals = player.Get(Resource.Seal);
            int sealIncome = PotentialIncome(S.tasks,Resource.Seal,Rules.SealLimit+1,IncomeDeploymentDepth);
            bool sealOverflow = Rules.RewardOverflow(player, Resource.Seal, sealIncome) > 0;
            if (gains[(int)Resource.Seal] > 0 && sealOverflow) return false;

            // Seal overflow can also add a basic resource through a trade.
            int exchanges = 0;
            if (!rules.SimplifyActions || sealOverflow)
                exchanges = sealIncome > Rules.SealLimit ? Rules.ResourceLimit(Resource.Food) : (seals+sealIncome)/2;
            for (int index = 0; index <= (int)Resource.Pearl; index++)
            {
                if (gains[index] == 0) continue;
                var resource = (Resource)index;
                int room = Rules.RewardRoom(player, resource)-exchanges;
                if (gains[index] > room || PotentialIncome(S.tasks,resource,room+1,IncomeDeploymentDepth) > room)
                    return false;
            }
            return true;
        }

        int PotentialIncome(List<Effect> effects, Resource resource, int limit, int depth)
        {
            int total = 0;
            foreach (var effect in effects)
            {
                total += PotentialIncome(effect,resource,limit-total,depth);
                if (total >= limit) break;
            }
            return total;
        }

        int PotentialIncome(Effect effect, Resource resource, int limit, int depth)
        {
            switch (effect.kind)
            {
                case "gain":
                    return effect.arg == (int)resource || effect.arg == (int)Resource.Any && resource <= Resource.Pearl
                        ? Math.Min(effect.amount,limit) : 0;
                case "well":
                    return Math.Min(limit,(resource == Resource.Seal ? 1 : 0) +
                        WellIncome(0,resource) + WellIncome(1,resource));
                case "lantern": return PotentialIncome(rules.Current.lantern,resource,limit,depth);
                case "pay": case "card-row": case "all": case "sequence": case "order":
                case "card-actions": case "round-gardens":
                    return PotentialIncome(effect.children,resource,limit,depth);
                case "yard-reward": return PotentialIncome(Yards[S.yards[effect.arg]],resource,limit,depth);
                case "garden-repeat": return PotentialIncome(Gardens[S.gardens[effect.arg]-1],resource,limit,depth);
                case "warrior":
                    if (Array.IndexOf(rules.Current.warriors,-1) < 0) return 0;
                    if (depth == 0) return limit;
                    int upper = PotentialIncome(Yards[S.yards[2]],resource,limit,depth-1);
                    if (upper < limit) upper += PotentialIncome(Yards[S.yards[3]],resource,limit-upper,depth-1);
                    for (int index = 0; index < 2 && upper < limit; index++)
                        upper = Math.Max(upper,PotentialIncome(Yards[S.yards[index]],resource,limit,depth-1));
                    return upper;
                case "gardener":
                    if (Array.IndexOf(rules.Current.gardeners,-1) < 0) return 0;
                    if (depth == 0) return limit;
                    int best = 0;
                    for (int index = 0; index < S.gardens.Length && best < limit; index++)
                        if (Array.IndexOf(rules.Current.gardeners,index) < 0)
                            best = Math.Max(best,PotentialIncome(Gardens[S.gardens[index]-1],resource,limit,depth-1));
                    return best;
                case "influence": case "refill-room": case "reveal-room": return 0;
                default: return limit;
            }
        }

        int WellIncome(int slot, Resource resource)
        {
            var reward = rules.WellTileResource(slot);
            return reward == resource || reward == Resource.Any && resource <= Resource.Pearl ? 1 : 0;
        }

        static bool OnlyFreeRewards(List<Choice> choices, ReadOnlySpan<bool> pure)
        {
            for (int index = 0; index < choices.Count; index++)
            {
                if (pure[index]) continue;
                var move = new CastleMove(choices[index]);
                if (!move.Is("skip") && !move.Is("trade")) return false;
            }
            return true;
        }

        Effect SelectedReward(Effect task, CastleMove move)
        {
            if (move.Is("card-row"))
            {
                foreach (var row in task.children)
                    if (row.amount == move.First) return row.children[0];
            }
            else if (move.Is("light"))
                return Catalog.Cards[task.arg > 0 ? task.arg : rules.Current.actionCard].rows[move.First];
            else if (move.Is("domain"))
                return Rules.DomainCardRow(rules.Current,move.First);
            else if (move.Is("tile"))
                return Catalog.Cards[S.rooms[move.First]].rows[move.Second];
            else if (move.Is("effect-tile"))
                return Catalog.Cards[S.rooms[move.Second]].rows[move.Third];
            else if (move.Is("effect"))
                return task.kind == "round-gardens" ? Gardens[S.gardens[task.children[move.First].arg]-1] :
                    task.children[move.First];
            else if (move.Is("round-garden"))
                return Gardens[S.gardens[move.First]-1];
            return null;
        }

        bool IsPureReward(Effect effect)
        {
            if (effect.kind is "gain" or "lantern") return !ContainsHeron(effect,rules.Current);
            if (effect.kind == "well") return true;
            if (!(effect.kind is "all" or "sequence" or "order")) return false;
            foreach (var child in effect.children)
                if (!IsPureReward(child)) return false;
            return true;
        }

        bool FundsPending(Effect reward, ReadOnlySpan<int> costs)
        {
            Span<int> after = stackalloc int[(int)Resource.Any];
            var before = rules.Current.resources;
            before.AsSpan().CopyTo(after);
            int flexible = 0;
            CountReward(reward,after,ref flexible);
            if (after[(int)Resource.Coin] != before[(int)Resource.Coin] ||
                after[(int)Resource.Seal] != before[(int)Resource.Seal])
                return true;
            for (int resource = 0; resource < costs.Length; resource++)
                if (UnlocksCost(costs[resource],before[resource],after[resource]-before[resource]+flexible,
                    before[(int)Resource.Seal]/2))
                    return true;
            return false;
        }

        void CountReward(Effect reward, Span<int> stock, ref int flexible)
        {
            switch (reward.kind)
            {
                case "gain": Add(reward.arg,reward.amount,stock,ref flexible); break;
                case "well":
                    stock[(int)Resource.Seal]++;
                    Add((int)rules.WellTileResource(0),1,stock,ref flexible);
                    Add((int)rules.WellTileResource(1),1,stock,ref flexible);
                    break;
                case "lantern":
                    foreach (var effect in rules.Current.lantern) CountReward(effect,stock,ref flexible);
                    break;
                default:
                    foreach (var child in reward.children) CountReward(child,stock,ref flexible);
                    break;
            }
        }

        static void Add(int resource, int amount, Span<int> stock, ref int flexible)
        {
            if (resource == (int)Resource.Any) flexible += amount;
            else if (resource <= (int)Resource.Seal) stock[resource] += amount;
        }

        void PruneFlexibleReward(List<Choice> choices, int amount)
        {
            Span<int> costs = stackalloc int[3];
            costs.Clear();
            QueueCosts(S.tasks,1,costs,2);
            var stock = rules.Current.resources;
            int best = -1, useful = 0;
            double bestRank = double.NegativeInfinity;
            Span<bool> funding = stackalloc bool[3];
            for (int resource = 0; resource < funding.Length; resource++)
                funding[resource] = UnlocksCost(costs[resource],stock[resource],amount,stock[(int)Resource.Seal]/2);
            for (int index = 0; index < choices.Count; index++)
            {
                var move = new CastleMove(choices[index]);
                if (!move.Is("resource")) continue;
                if (funding[move.First]) useful++;
                double rank = MoveValue(move);
                if (rank <= bestRank) continue;
                best = index;
                bestRank = rank;
            }
            if (best < 0) return;
            if (useful == 0) { KeepOnly(choices,best); return; }
            for (int index = choices.Count-1; index >= 0; index--)
            {
                var move = new CastleMove(choices[index]);
                if (move.Is("resource") && !funding[move.First] || move.Is("trade")) choices.RemoveAt(index);
            }
        }

        static bool UnlocksCost(int costs, int stock, int amount, int trades)
        {
            if (costs == 0 || amount == 0) return false;
            int ceiling = Math.Min(7,stock+amount+trades);
            int reachable = ((1 << (ceiling+1))-1) ^ ((1 << (stock+1))-1);
            return (costs & reachable) != 0;
        }

        void QueueCosts(List<Effect> effects, int start, Span<int> costs, int depth)
        {
            Span<int> next = stackalloc int[3];
            for (int index = start; index < effects.Count; index++)
            {
                next.Clear();
                PendingCosts(effects[index],next,depth);
                for (int resource = 0; resource < costs.Length; resource++)
                {
                    if (next[resource] == 0) continue;
                    int previous = costs[resource], combined = previous | next[resource];
                    for (int amount = 1; amount < 7; amount++)
                        if ((next[resource] & (1 << amount)) != 0) combined |= previous << amount;
                    costs[resource] = combined & 0xfe;
                }
            }
        }

        void PendingCosts(Effect effect, Span<int> costs, int depth)
        {
            switch (effect.kind)
            {
                case "pay":
                    if (effect.arg <= (int)Resource.Pearl && effect.amount <= 7) costs[effect.arg] |= 1 << effect.amount;
                    break;
                case "warrior":
                    if (Array.IndexOf(rules.Current.warriors,-1) < 0) return;
                    costs[(int)Resource.Iron] |= (1 << 1) | (1 << 3) | (1 << 5);
                    if (depth > 0)
                        foreach (int yard in S.yards) PendingCosts(Yards[yard],costs,depth-1);
                    return;
                case "gardener":
                    if (Array.IndexOf(rules.Current.gardeners,-1) < 0) return;
                    for (int index = 0; index < S.gardens.Length; index++)
                    {
                        if (Array.IndexOf(rules.Current.gardeners,index) >= 0) continue;
                        int garden = S.gardens[index]-1;
                        costs[(int)Resource.Food] |= 1 << Catalog.GardenCost[garden];
                        if (depth > 0) PendingCosts(Gardens[garden],costs,depth-1);
                    }
                    return;
                case "climb": case "courtier":
                    if ((effect.arg & 2) == 0)
                        foreach (int room in rules.Current.courtiers)
                            if (room >= 0 && room < 6 ||
                                effect.kind == "courtier" && effect.arg == 0 && room < 0)
                            {
                                costs[(int)Resource.Pearl] |= 1 << 2;
                                if (Rules.Floor(room) < 2) costs[(int)Resource.Pearl] |= 1 << 5;
                            }
                    return;
                case "yard-reward": PendingCosts(Yards[S.yards[effect.arg]],costs,depth); return;
                case "garden-repeat": PendingCosts(Gardens[S.gardens[effect.arg]-1],costs,depth); return;
                case "principal-choice":
                    PendingCosts(CourtierAction,costs,depth);
                    PendingCosts(effect.amount == 0 ? GardenerAction : WarriorAction,costs,depth);
                    return;
                case "domain": case "tile-color":
                    if (rules.Current.actionCard != 0)
                        for (int color = 0; color < 3; color++)
                            if ((S.domainBonusMask & (1 << color)) == 0)
                                PendingCosts(Rules.DomainCardRow(rules.Current,color),costs,depth);
                    return;
                case "light":
                    int id = effect.arg > 0 ? effect.arg : rules.Current.actionCard;
                    if (id == 0) return;
                    var card = Catalog.Cards[id];
                    for (int row = 0; row < card.rows.Length; row++)
                        if (row != card.darkRow) PendingCosts(card.rows[row],costs,depth);
                    return;
                case "tile-any": case "tile-red": case "tile-black": case "tile-white":
                    for (int room = 0; room < S.rooms.Length; room++)
                    {
                        if (S.rooms[room] == 0) continue;
                        var target = Catalog.Cards[S.rooms[room]];
                        for (int row = 0; row < target.rows.Length; row++)
                            if (rules.TileRowMatches(effect.kind,room,row,target.darkRow))
                                PendingCosts(target.rows[row],costs,depth);
                    }
                    return;
                case "all": case "sequence": case "order": case "card-actions": case "round-gardens":
                    Span<int> groupCosts = stackalloc int[3];
                    groupCosts.Clear();
                    QueueCosts(effect.children,0,groupCosts,depth);
                    for (int resource = 0; resource < costs.Length; resource++) costs[resource] |= groupCosts[resource];
                    return;
            }
            foreach (var child in effect.children) PendingCosts(child,costs,depth);
        }

        static readonly Effect CourtierAction = Catalog.Do("courtier");
        static readonly Effect GardenerAction = Catalog.Do("gardener");
        static readonly Effect WarriorAction = Catalog.Do("warrior");

        void KeepBest(List<Choice> choices)
        {
            int best = 0;
            double rank = double.NegativeInfinity;
            for (int index = 0; index < choices.Count; index++)
            {
                double value = MoveValue(new CastleMove(choices[index]));
                if (value <= rank) continue;
                rank = value;
                best = index;
            }
            KeepOnly(choices,best);
        }

        static void KeepOnly(List<Choice> choices, int index)
        {
            var choice = choices[index];
            choices.Clear();
            choices.Add(choice);
        }
    }
}

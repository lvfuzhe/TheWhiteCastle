using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    internal sealed partial class CastleHeuristics
    {
        internal void PruneRewardChoices(List<Choice> choices)
        {
            if (choices.Count < 2 || S.phase == Phase.Draft) return;
            if (S.tasks.Count == 0)
            {
                if (S.placed && !IsLastPlacement(S.active))
                {
                    int confirm = choices.FindIndex(choice => choice.id == "confirm");
                    if (confirm >= 0) KeepOnly(choices,confirm);
                }
                return;
            }
            var task = S.tasks[0];
            if (task.kind == "gain")
            {
                if (task.arg == (int)Resource.Any) PruneFlexibleReward(choices,task.amount);
                else if (task.arg == (int)Resource.Seal && S.tasks.Count == 1 && !IsLastPlacement(S.active))
                    KeepBest(choices);
                return;
            }
            if (!(task.kind is "card-actions" or "order" or "round-gardens" or "light" or "domain" or "tile-color") &&
                !task.kind.StartsWith("tile-",StringComparison.Ordinal) && task.kind != "pay") return;

            Span<bool> pure = stackalloc bool[choices.Count];
            pure.Clear();
            int best = -1;
            double bestRank = double.NegativeInfinity;
            bool bestCollectFirst = false;
            bool ordered = task.kind is "card-actions" or "order" or "round-gardens";
            bool last = IsLastPlacement(S.active);
            Span<int> pending = stackalloc int[3];
            pending.Clear();
            QueueCosts(S.tasks,1,pending,2);
            bool hasCompetingAction = false;
            if (ordered)
                foreach (var choice in choices)
                {
                    var move = new CastleMove(choice);
                    var reward = SelectedReward(task,move);
                    bool paidTile = move.Is("effect-tile") && task.children[move.First].kind == "pay";
                    if (!paidTile && !move.Is("pay-effect") && (reward == null || IsPureReward(reward))) continue;
                    hasCompetingAction = true;
                    break;
                }
            for (int index = 0; index < choices.Count; index++)
            {
                var move = new CastleMove(choices[index]);
                var reward = SelectedReward(task,move);
                if (reward == null || !IsPureReward(reward)) continue;
                // Choosing a tile here also decides which queued action to settle first.
                if (move.Is("effect-tile") && task.children.Count > 1) continue;
                bool collectFirst = ordered && IsOrderedReward(move);
                if (collectFirst ? !CanCollectNow(reward,hasCompetingAction) : S.tasks.Count > 1 && FundsPending(reward,pending))
                    continue;
                pure[index] = true;
                double rank = MoveValue(move);
                if (last && S.tasks.Count == 1 && task.kind != "pay" && (move.Is("light") || move.Is("tile")))
                    rank = TerminalReward(reward) + .001*rank;
                if (bestCollectFirst && !collectFirst || bestCollectFirst == collectFirst && rank <= bestRank) continue;
                best = index;
                bestRank = rank;
                bestCollectFirst = collectFirst;
            }
            if (best < 0) return;
            if (bestCollectFirst ||
                !ordered && S.tasks.Count == 1 && task.kind != "pay" && !last && OnlyFreeRewards(choices,pure))
            {
                KeepOnly(choices,best);
                return;
            }
            bool mandatoryFreeReward = task.kind == "tile-light" && S.tasks.Count == 1;
            for (int index = choices.Count-1; index >= 0; index--)
            {
                if (index == best) continue;
                string id = choices[index].id;
                if (pure[index] || mandatoryFreeReward && id == "skip" ||
                    task.kind == "light" && S.tasks.Count == 1 && !last && id.StartsWith("trade:",StringComparison.Ordinal))
                    choices.RemoveAt(index);
            }
        }

        static bool IsOrderedReward(CastleMove move) =>
            move.Is("card-row") || move.Is("effect") || move.Is("round-garden");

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
                return task.children[move.First];
            else if (move.Is("round-garden"))
                return Gardens[S.gardens[move.First]-1];
            return null;
        }

        bool IsPureReward(Effect effect)
        {
            if (effect.kind is "gain" or "lantern" or "well") return true;
            if (!(effect.kind is "all" or "sequence" or "order")) return false;
            foreach (var child in effect.children)
                if (!IsPureReward(child)) return false;
            return true;
        }

        bool CanCollectNow(Effect reward, bool hasCompetingAction)
        {
            Span<int> stock = stackalloc int[(int)Resource.Any];
            rules.Current.resources.AsSpan().CopyTo(stock);
            int flexible = 0;
            CountReward(reward,stock,ref flexible);
            if (hasCompetingAction && flexible > 0) return false;
            for (int index = 0; index <= (int)Resource.Pearl; index++)
                if (stock[index]+flexible > Rules.ResourceLimit((Resource)index)) return false;
            return stock[(int)Resource.Seal] <= Rules.SealLimit &&
                stock[(int)Resource.Influence] == rules.Current.Get(Resource.Influence);
        }

        bool FundsPending(Effect reward, ReadOnlySpan<int> costs)
        {
            Span<int> after = stackalloc int[(int)Resource.Any];
            var before = rules.Current.resources;
            before.AsSpan().CopyTo(after);
            int flexible = 0;
            CountReward(reward,after,ref flexible);
            if (after[(int)Resource.Coin] != before[(int)Resource.Coin] ||
                after[(int)Resource.Seal] != before[(int)Resource.Seal] ||
                after[(int)Resource.Influence] != before[(int)Resource.Influence] && before[(int)Resource.Seal] > 0)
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
            else stock[resource] += amount;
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
            bool last = IsLastPlacement(S.active);
            Span<int> after = stackalloc int[3];
            for (int index = 0; index < choices.Count; index++)
            {
                var move = new CastleMove(choices[index]);
                if (!move.Is("resource")) continue;
                if (funding[move.First]) useful++;
                double rank = MoveValue(move);
                if (last)
                {
                    stock.AsSpan(0,3).CopyTo(after);
                    after[move.First]++;
                    rank = TerminalInventory(after,amount-1) + .001*rank;
                }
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

        internal bool HasPendingTraining()
        {
            Span<int> costs = stackalloc int[3];
            costs.Clear();
            foreach (var effect in S.tasks)
            {
                PendingCosts(effect,costs,3);
                if ((costs[(int)Resource.Iron] & (1 << 3 | 1 << 5)) != 0) return true;
            }
            return false;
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

        double TerminalReward(Effect reward)
        {
            Span<int> stock = stackalloc int[(int)Resource.Any];
            rules.Current.resources.AsSpan().CopyTo(stock);
            int flexible = 0;
            CountReward(reward,stock,ref flexible);
            int coins = stock[(int)Resource.Coin], seals = Math.Min(Rules.SealLimit,stock[(int)Resource.Seal]);
            int influence = rules.Current.Get(Resource.Influence);
            int finish = Math.Min(Rules.LastInfluenceSpace,stock[(int)Resource.Influence]);
            int track = Rules.InfluencePoints(influence) + (coins+seals)/5;
            while (influence < finish)
            {
                seals -= Rules.InfluenceCrossingCost(influence++);
                if (seals < 0) break;
                track = Math.Max(track,Rules.InfluencePoints(influence)+(coins+seals)/5);
            }
            return TerminalInventory(stock,flexible)+stock[(int)Resource.Point]+track;
        }

        static int TerminalInventory(ReadOnlySpan<int> stock, int amount)
        {
            int best = 0;
            int holdingFood = Math.Min(7,stock[0]), holdingIron = Math.Min(7,stock[1]);
            for (int food = 0; food <= Math.Min(amount,7-holdingFood); food++)
                for (int iron = 0; iron <= Math.Min(amount-food,7-holdingIron); iron++)
                    best = Math.Max(best,Rules.BasicResourcePoints(holdingFood+food)+Rules.BasicResourcePoints(holdingIron+iron)+
                        Rules.BasicResourcePoints(Math.Min(7,stock[2]+amount-food-iron)));
            return best;
        }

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

using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    internal sealed partial class CastleHeuristics
    {
        const double GardenPreparationDiscount = .5;
        GardenPathProbe gardenPathProbe;

        bool PricesGardenPaths(AiRoundWeights weights) => priceGardenPaths && S.round < State.RoundCount && weights.gardenIncome > 0;

        bool IsRightGarden(int garden) => garden % 2 == 0 && Gardens[S.gardens[garden]-1].kind == "pay";

        double CurrentGardenRepeatChance(int garden) =>
            LeaveDiceProbability(CountBridge(garden/2),S.bridge.Count,RoundPicks());

        (double Immediate, double Repeat) GardenPath(int garden, int seat, double chance, bool futurePlacement) =>
            (gardenPathProbe ??= new GardenPathProbe(preset,S.players.Length,rules.SimplifiesCourtierActions,
                rules.CollapsesEquivalentCourtierChoices))
                .Estimate(S,garden,seat,chance,futurePlacement);

        double GardenFundingGain(Player player, int food, int iron, int pearl)
        {
            double before = GardenFundingOutlook(player,S.active);
            int heldFood = player.Get(Resource.Food), heldIron = player.Get(Resource.Iron), heldPearl = player.Get(Resource.Pearl);
            player.resources[(int)Resource.Food] = Math.Min(Rules.ResourceLimit(Resource.Food),heldFood+food);
            player.resources[(int)Resource.Iron] = Math.Min(Rules.ResourceLimit(Resource.Iron),heldIron+iron);
            player.resources[(int)Resource.Pearl] = Math.Min(Rules.ResourceLimit(Resource.Pearl),heldPearl+pearl);
            try { return GardenFundingOutlook(player,S.active)-before; }
            finally
            {
                player.resources[(int)Resource.Food] = heldFood;
                player.resources[(int)Resource.Iron] = heldIron;
                player.resources[(int)Resource.Pearl] = heldPearl;
            }
        }

        double GardenFundingOutlook(Player player, int seat)
        {
            if (S.phase != Phase.Playing || Array.IndexOf(player.gardeners,-1) < 0 ||
                player.Get(Resource.Food) + player.Get(Resource.Seal)/2 < 3 ||
                player.Get(Resource.Coin) + player.Get(Resource.Seal) < 3) return 0;

            bool pending = seat == S.active && S.tasks.Exists(GrantsGardener);
            int placementColors = !pending && RemainingInRound(seat) > 0 ? GardenerPlacementColors(player,seat) : 0;
            if (!pending && placementColors == 0) return 0;

            double best = 0;
            int picks = RoundPicks(), dice = S.bridge.Count;
            for (int garden = 0; garden < S.gardens.Length; garden += 2)
            {
                if (!IsRightGarden(garden) || Array.IndexOf(player.gardeners,garden) >= 0) continue;
                int color = garden/2;
                int matching = CountBridge(color);
                if (matching == 0) continue;
                // Prefer a visible placement that can leave the target bridge alone.
                int removed = (placementColors & ~(1 << color)) == 0 ? 1 : 0;
                double chance = pending ? LeaveDiceProbability(matching,dice,picks) :
                    LeaveDiceProbability(matching-removed,dice-1,picks-1);
                if (chance <= 0) continue;
                var path = GardenPath(garden,seat,chance,futurePlacement: !pending);
                if (path.Immediate > 0) best = Math.Max(best,path.Repeat);
            }
            return GardenPreparationDiscount*preset.ForRound(S.round).gardenIncome*best;
        }

        int GardenerPlacementColors(Player player, int seat)
        {
            int colors = 0;
            foreach (var die in rules.Ends())
            {
                if ((colors & (1 << die.color)) != 0) continue;
                foreach (var space in S.spaces)
                {
                    // Do not promise resources from a future roll or a particular lantern choice.
                    if (rules.Difference(die,space) < 0 || !rules.CanPlaceFor(die,space,seat,player.Get(Resource.Coin))) continue;
                    bool grants = space.id == 5 || space.owner == seat && player.actionCard != 0 &&
                        GrantsGardener(Rules.DomainCardRow(player,die.color));
                    if (space.id < 5)
                    {
                        var rows = Catalog.Cards[S.rooms[space.id]].rows;
                        int first = space.id < 3 ? 3*space.id : 9+2*(space.id-3);
                        for (int row = 0; row < rows.Length && !grants; row++)
                            grants = S.roomColors[first+row] == die.color && GrantsGardener(rows[row]);
                    }
                    if (!grants) continue;
                    colors |= 1 << die.color;
                    break;
                }
            }
            return colors;
        }

        static bool GrantsGardener(Effect effect) => effect.kind == "gardener" ||
            effect.kind == "principal-choice" && effect.amount == 0 ||
            effect.kind is "order" or "sequence" or "all" or "card-actions" or "card-row" && effect.children.Exists(GrantsGardener);

        sealed class GardenPathProbe
        {
            const int MaxRewardActions = 16;
            readonly Rules probe;
            readonly CastleHeuristics scoring;
            readonly List<Choice> options = new();
            readonly Score score = new();

            internal GardenPathProbe(AiPreset preset, int players, bool simplifyCourtierActions,
                bool collapseEquivalentCourtierChoices)
            {
                probe = Rules.ForSimulation(players,simplifyActions:true,combineCardRewards:true,
                    simplifyCourtierActions:simplifyCourtierActions,
                    collapseEquivalentCourtierChoices:collapseEquivalentCourtierChoices);
                scoring = new CastleHeuristics(probe,preset,players,priceGardenPaths: false);
            }

            internal (double Immediate, double Repeat) Estimate(State source, int garden, int seat,
                double chance, bool futurePlacement)
            {
                var player = source.players[seat];
                var reward = Gardens[source.gardens[garden]-1];
                int foodShortfall = Math.Max(0,Catalog.GardenCost[source.gardens[garden]-1]-player.Get(Resource.Food));
                if (2*foodShortfall + Math.Max(0,reward.amount-player.Get(Resource.Coin)) > player.Get(Resource.Seal))
                    return default;

                var first = FollowPath(source,garden,seat,reward,chance,futurePlacement,false,out bool alternative);
                if (!alternative || first.Repeat > 0) return first;
                var second = FollowPath(source,garden,seat,reward,chance,futurePlacement,true,out _);
                return second.Immediate+second.Repeat > first.Immediate+first.Repeat ? second : first;
            }

            (double Immediate, double Repeat) FollowPath(State source, int garden, int seat, Effect reward,
                double chance, bool futurePlacement, bool alternate, out bool alternative)
            {
                var state = probe.State;
                state.CopyFrom(source);
                state.active = seat;
                state.placed = true;
                if (futurePlacement) state.domainBonusMask = 0;
                state.tasks.Clear();
                state.tasks.Add(Catalog.Do("gardener"));
                probe.ApplySimulation("garden:"+garden,stopAtChance:true);

                if (!TryActivate(alternate,out double immediate,out alternative) || immediate <= 0) return default;
                if (chance <= 0) return (immediate,0);

                // The bridge reward starts a new chain at the round boundary. Keep all
                // stock and pieces from the first chain, including the resources it earned.
                if (probe.Current.Get(Resource.Coin)+probe.Current.Get(Resource.Seal) < reward.amount)
                    return (immediate,0);
                state.phase = Phase.RoundEnd;
                state.domainBonusMask = 0;
                state.tasks.Add(reward.Copy());
                double repeat = TryActivate(false,out double second,out _) ? chance*Math.Max(0,second) : 0;
                return (immediate,repeat);
            }

            bool TryActivate(bool alternate, out double gain, out bool alternative)
            {
                var state = probe.State;
                double before = Material();
                gain = 0;
                alternative = false;
                for (int step = 0; step < MaxRewardActions && !probe.PendingChance && state.tasks.Count > 0; step++)
                {
                    probe.FillChoices(options);
                    if (options.Count == 1 || step == 0 && options.Count == 2 && options[1].id == "skip")
                    {
                        if (step == 0 && options[0].id == "skip") return false;
                        probe.ApplySimulation(options[0].id,stopAtChance:true);
                        continue;
                    }
                    scoring.ResetOpponentChoices();
                    Choice best = null, next = null;
                    double rank = double.NegativeInfinity, nextRank = double.NegativeInfinity;
                    foreach (var choice in options)
                    {
                        if (step == 0 && choice.id == "skip") continue;
                        double value = scoring.MoveValue(new CastleMove(choice));
                        if (value > rank)
                        {
                            next = best;
                            nextRank = rank;
                            best = choice;
                            rank = value;
                        }
                        else if (value > nextRank)
                        {
                            next = choice;
                            nextRank = value;
                        }
                    }
                    if (best == null) return false;
                    if (!alternative && next != null && next.id != "skip")
                    {
                        if (alternate) best = next;
                        alternative = true;
                    }
                    probe.ApplySimulation(best.id,stopAtChance:true);
                }
                if (state.tasks.Count != 0) return false;
                gain = Material()-before;
                return true;
            }

            double Material()
            {
                probe.ScorePlayer(probe.State.active,score);
                var player = probe.Current;
                double value = score.total-score.resources;
                for (int resource = 0; resource <= (int)Resource.Seal; resource++)
                {
                    for (int stock = 0; stock < Math.Min(10,player.resources[resource]); stock++)
                        value += Unit((Resource)resource,stock);
                    value += Math.Max(0,player.resources[resource]-10)*Unit((Resource)resource,10);
                }
                return value;
            }
        }
    }
}

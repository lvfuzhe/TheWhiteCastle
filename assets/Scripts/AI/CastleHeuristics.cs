using System;
using System.Collections.Generic;
using System.Linq;

namespace WhiteCastle
{
    internal sealed partial class CastleHeuristics
    {
        static readonly Effect[] Starts = Enumerable.Range(1,9).Select(Catalog.Starting).ToArray();
        static readonly Effect[] Gardens = Enumerable.Range(1,10).Select(Catalog.Garden).ToArray();
        static readonly Effect[] Yards = Enumerable.Range(0,16).Select(Catalog.Yard).ToArray();
        static readonly Effect[][] Favors = Enumerable.Range(1,9).Select(Catalog.Favors).ToArray();
        readonly Rules rules;
        readonly AiPreset preset;
        readonly bool priceGardenPaths;
        readonly Score scratch = new Score();
        readonly List<Choice> tradeChoices = new List<Choice>();
        readonly HashSet<string> choicesBeforeTrade = new HashSet<string>(StringComparer.Ordinal);
        readonly double[] position;
        CastleContinuation continuation, analysisContinuation;
        State S => rules.State;

        internal CastleHeuristics(Rules rules, AiPreset preset, int count, bool priceGardenPaths = true)
        {
            this.rules = rules;
            this.preset = preset;
            this.priceGardenPaths = priceGardenPaths && count == 2 && !preset.Omniscient;
            position = new double[count];
        }

        public double MoveValue(CastleMove move) => MoveValue(move, out _);

        internal double MoveValue(CastleMove move, out double gain) => MoveValue(move, out gain, out _);

        internal double MoveValue(CastleMove move, out double gain, out double development, bool assessOpponent = true,
            bool assessHeron = true)
        {
            var exchange = move.Exchange;
            if (exchange.Seals == 0) return EstimateMove(move,out gain,out development,assessOpponent,assessHeron);

            var player = rules.Current;
            var weights = preset.ForRound(S.round);
            if (move.Is("trade-claim"))
            {
                int seals = player.Get(Resource.Seal);
                int change = Math.Min(Rules.SealLimit,seals-exchange.Seals+S.tasks[0].amount)-seals;
                gain = InventoryReward(player,Resource.Food,exchange.Food,player.Get(Resource.Food)) +
                    InventoryReward(player,Resource.Iron,exchange.Iron,player.Get(Resource.Iron)) +
                    InventoryReward(player,Resource.Pearl,exchange.Pearl,player.Get(Resource.Pearl)) +
                    InventoryReward(player,Resource.Coin,exchange.Coins,player.Get(Resource.Coin)) +
                    change * (Unit(player,Resource.Seal) + weights.sealRetention) + .1;
                development = 0;
                double heron = assessHeron && weights.heron > 0 ? HeronChange(player,0,change,false) : 0;
                return weights.immediate * gain + weights.heron * heron;
            }

            var stock = player.resources.AsSpan(0,(int)Resource.Seal+1);
            Span<int> original = stackalloc int[stock.Length];
            stock.CopyTo(original);
            double cost = exchange.Food * Unit(player,Resource.Food) + exchange.Iron * Unit(player,Resource.Iron) +
                exchange.Pearl * Unit(player,Resource.Pearl) + exchange.Coins * Unit(player,Resource.Coin) -
                exchange.Seals * (Unit(player,Resource.Seal) + weights.sealRetention);
            try
            {
                stock[(int)Resource.Food] += exchange.Food;
                stock[(int)Resource.Iron] += exchange.Iron;
                stock[(int)Resource.Pearl] += exchange.Pearl;
                stock[(int)Resource.Coin] += exchange.Coins;
                stock[(int)Resource.Seal] -= exchange.Seals;
                double value = EstimateMove(move,out gain,out development,assessOpponent,assessHeron);
                gain += cost;
                return value + weights.immediate * cost;
            }
            finally { original.CopyTo(stock); }
        }

        double EstimateMove(CastleMove move, out double gain, out double development, bool assessOpponent, bool assessHeron)
        {
            var weights = preset.ForRound(S.round);
            var p = rules.Current;
            int a = move.First, b = move.Second;
            Effect task = S.tasks.Count == 0 ? null : S.tasks[0];
            gain = development = 0;
            double heronWeight = assessHeron ? weights.heron : 0;
            double opportunity = 0, risk = 0, futureRisk = 0, forecast = 0, opponent = 0, heron = 0;
            if (move.Is("confirm")) return .20;
            if (move.Is("stop")) return 0;
            if (move.Is("skip") || move.Is("skip-effect")) return -.35;
            if (move.Is("cross")) return heronWeight > 0 ? heronWeight*HeronCrossing(p,task.amount) : 0;
            if (move.Is("draft"))
            {
                gain = Reward(Starts[S.draftResources[a]-1], p);
                opportunity = .6 + .35 * Reward(Catalog.Cards[S.draftActions[a]].rows[0], p);
            }
            else if (move.Is("place"))
            {
                Die die = null;
                foreach (var onBridge in S.bridge) if (onBridge.id == a) { die = onBridge; break; }
                var space = S.spaces[b];
                int coins = rules.Difference(die, space);
                gain = PlacementGain(p,die,space,coins);
                if (heronWeight > 0) heron = HeronPlacement(p,die,space,coins);
                development = PlacementGardenValue(p,die,coins,weights);
                double exposure = S.players.Length == 2 ? 1 : .8;
                risk = exposure * Risk(p, p.Get(Resource.Coin)+coins, false);
                futureRisk = Risk(p, p.Get(Resource.Coin)+coins, true);
                opportunity = coins > 0 && p.Get(Resource.Coin) < 5 ? .35*coins : 0;
                if (assessOpponent && (weights.opponentSupply > 0 || weights.opponentCost > 0))
                {
                    if (weights.opponentPlacement < 1)
                    {
                        int next = S.order[(Array.IndexOf(S.order,S.active)+1)%S.players.Length];
                        if (preset.Duel || RemainingInRound(next) > 0)
                            opponent = (1-weights.opponentPlacement)*OpponentValue(S.players[next],die,space,weights);
                    }
                    if (weights.opponentPlacement > 0)
                        opponent += weights.opponentPlacement*OpponentPlacementValue(die, space, weights);
                }
            }
            else if (move.Is("trade"))
            {
                var resource = (Resource)a;
                int sealCost = resource == Resource.Coin ? 1 : 2;
                int overflow = Rules.PendingSealOverflow(p, task);
                int sealsLost = Math.Max(0, sealCost - overflow);
                gain = Unit(p,resource) - sealsLost * (Unit(p,Resource.Seal) + weights.sealRetention);
                if (resource == Resource.Coin && p.Get(Resource.Coin) == 0) opportunity = .55*(1-weights.actionChain);
                if (resource == Resource.Pearl && p.Get(Resource.Pearl) == 1 && Count(p.courtiers) > 0) opportunity = .75*(1-weights.actionChain);
                if (task == null && resource == Resource.Coin && S.phase == Phase.Playing && !S.placed)
                    opportunity = Math.Max(opportunity, PlacementTradeOpportunity(p));
                else if (task != null && task.kind != "gain" && weights.actionChain < 1)
                    opportunity = Math.Max(opportunity, (1-weights.actionChain)*TaskTradeOpportunity(p, task, resource, sealCost));
                risk = .1;
            }
            else if (move.Is("climb"))
            {
                int levels = Rules.Floor(b) - Rules.Floor(p.courtiers[a]);
                gain = Rules.CourtierPoints(b) - Rules.CourtierPoints(p.courtiers[a]) -
                    (levels == 1 ? 2 : 5)*Unit(p,Resource.Pearl);
                if (p.courtiers[a] == 0) gain += (1+weights.warrior)*WarriorMultiplier(p);
                if (b == 6) opportunity = Lantern(p) + (move.Third < 0 ? 0 : Reward(Favors[S.daimyo-1][move.Third],p));
                else
                {
                    var card = Catalog.Cards[S.rooms[b-1]];
                    double original = .9 + .4*Reward(card.rows[0],p);
                    opportunity = weights.deployment == 0 ? original :
                        original + weights.deployment*(BestLightRow(card,p) - original);
                }
                if (weights.forecast > 0 && b != 6) forecast = RefillValue(p,b-1);
                if (weights.lanternGrowth > 0 && b < 6 && CanReplaceCard(b))
                    development += weights.lanternGrowth*LanternGrowth(p, RemainingPlacements(S.active));
            }
            else if (move.Is("audience"))
            {
                gain = 1 - 2*Unit(p,Resource.Coin);
                opportunity = 1.1 + Math.Min(3,p.Get(Resource.Pearl))*.35;
                if (weights.lanternGrowth > 0 && Array.IndexOf(p.courtiers,0) < 0)
                    development += weights.lanternGrowth*AudienceOutlook(p);
            }
            else if (move.Is("garden"))
            {
                int card = S.gardens[a]-1;
                gain = Catalog.GardenPoints[card] - Catalog.GardenCost[card]*Unit(p,Resource.Food);
                if (PricesGardenPaths(weights) && S.phase == Phase.Playing && IsRightGarden(a))
                {
                    var path = GardenPath(a, S.active, CurrentGardenRepeatChance(a), futurePlacement: false);
                    gain += path.Immediate;
                    development = weights.gardenIncome*(path.Repeat + FutureGardenActivations()*Math.Max(0,GardenReward(p,a)));
                }
                else
                {
                    double reward = Reward(Gardens[card],p);
                    gain += reward;
                    opportunity = (1-weights.gardenIncome)*(3-S.round)*.55*reward;
                    if (weights.gardenIncome > 0)
                        development = weights.gardenIncome*ProjectedGarden(p, a, S.active, CountBridge(a/2));
                }
            }
            else if (move.Is("yard"))
            {
                int yard = Math.Min(a,2);
                double reward = Reward(Yards[S.yards[a]],p);
                gain = reward;
                if (task.kind == "warrior")
                {
                    int castle = Count(p.courtiers,1);
                    gain += (1+weights.warrior)*castle*(yard == 2 ? 2 : 1) - WarriorIronCost(p,Rules.YardCost(yard));
                    if (yard != 2) gain -= (1-weights.deployment)*reward;
                    else if (weights.deployment > 0)
                        gain += weights.deployment*Reward(Yards[S.yards[a == 2 ? 3 : 2]],p,false);
                }
            }
            else if (move.Is("resource"))
            {
                gain = InventoryReward(p,(Resource)a,1,p.resources[a]) + (p.resources[a] == 1 ? .25*(1-weights.actionChain) : 0);
                if (PricesGardenPaths(weights)) opportunity = GardenFundingGain(p, a == 0 ? 1 : 0, a == 1 ? 1 : 0, a == 2 ? 1 : 0);
            }
            else if (move.Is("resources"))
            {
                gain = InventoryReward(p,Resource.Food,a,p.Get(Resource.Food)) +
                    InventoryReward(p,Resource.Iron,b,p.Get(Resource.Iron)) +
                    InventoryReward(p,Resource.Pearl,move.Third,p.Get(Resource.Pearl));
                if (PricesGardenPaths(weights)) opportunity = GardenFundingGain(p,a,b,move.Third);
            }
            else if (move.Is("claim-seals")) gain = Math.Min(task.amount,Rules.SealLimit-p.Get(Resource.Seal))*Unit(p,Resource.Seal)+.1;
            else if (move.Is("domain")) gain = Destination(p,a,8+S.active*3+a);
            else if (move.Is("favor")) gain = Reward(Favors[S.daimyo-1][a],p);
            else if (move.Is("light"))
                gain = Reward(Catalog.Cards[task.arg > 0 ? task.arg : p.actionCard].rows[a],p);
            else if (move.Is("card-row"))
            {
                foreach (var row in task.children) if (row.amount == a) gain = Reward(row.children[0],p);
            }
            else if (move.Is("tile") || move.Is("effect-tile"))
            {
                bool compound = move.Is("effect-tile");
                var source = compound ? task.children[a] : task;
                gain = Reward(Catalog.Cards[S.rooms[compound ? b : a]].rows[compound ? move.Third : b],p);
                if (source.kind == "pay") gain -= source.amount*Unit(p,(Resource)source.arg);
            }
            else if (move.Is("round-garden")) gain = Reward(Gardens[S.gardens[a]-1],p);
            else if (move.Is("effect") || move.Is("pay-effect"))
                gain = Reward(task.kind == "round-gardens" ? Gardens[S.gardens[task.children[a].arg]-1] : task.children[a],p);
            else if (move.Is("pay")) gain = Reward(task,p);
            else if (move.Is("principal"))
                gain = Principal(move.Id == "principal:courtier" ? "courtier" :
                    move.Id == "principal:gardener" ? "gardener" : "warrior",p);
            if (heronWeight > 0 && !move.Is("place")) heron = HeronAction(p,move,task);
            return weights.immediate*gain + weights.opportunity*opportunity -
                weights.nextMoveRisk*risk - weights.nextRoundRisk*futureRisk + weights.forecast*forecast +
                opponent + development + heronWeight*heron;
        }

        double PlacementGain(Player player, Die die, Space space, int coins)
        {
            bool left = rules.IsLow(die);
            double deployment = preset.ForRound(S.round).deployment;
            double coinGain = coins*Unit(player,Resource.Coin);
            if (deployment == 0)
                return coinGain + Destination(player,die.color,space.id,coins,left) + (left ? Lantern(player) : 0);

            double original = deployment < 1
                ? Destination(player,die.color,space.id,coins,left) + (left ? Lantern(player) : 0) : 0;
            var stock = player.resources.AsSpan(0,(int)Resource.Seal+1);
            Span<int> previous = stackalloc int[stock.Length];
            stock.CopyTo(previous);
            try
            {
                stock[(int)Resource.Coin] += coins;
                double lantern = 0;
                if (left)
                    foreach (var effect in player.lantern)
                    {
                        if (effect.kind == "gain" && effect.arg <= (int)Resource.Seal)
                        {
                            var resource = (Resource)effect.arg;
                            int amount = Math.Min(effect.amount,Rules.ResourceLimit(resource)-stock[effect.arg]);
                            lantern += InventoryReward(player,resource,amount,stock[effect.arg]);
                            stock[effect.arg] += amount;
                        }
                        else lantern += Reward(effect,player);
                    }
                return coinGain + (1-deployment)*original + deployment*(lantern+Destination(player,die.color,space.id));
            }
            finally { previous.CopyTo(stock); }
        }

        double PlacementGardenValue(Player player, Die die, int coins, AiRoundWeights weights) =>
            weights.inventoryUse > 0 && weights.gardenIncome > 0
                ? weights.inventoryUse*weights.gardenIncome*GardenPickChange(player,die.color,coins,rules.IsLow(die)) : 0;

        internal bool HasContinuation(bool rollout)
        {
            var weights = preset.ForRound(S.round);
            if (weights.actionChain == 0 && weights.chainPaymentPenalty == 0) return false;
            if (!rollout) return S.tasks.Count > 0 || !S.placed && S.phase == Phase.Playing;
            if (weights.chainPaymentPenalty > 0 && S.tasks.Count > 0 &&
                S.tasks[0].kind is "warrior" or "gardener" or "principal-choice" or "domain" or "tile-color") return true;
            // Rollout already walks the action chain. Only inventory choices with
            // a pending effect get extra lookahead at every rollout decision.
            return S.tasks.Count > 1 && S.tasks[0].kind == "gain" && S.tasks[0].arg == (int)Resource.Any;
        }

        internal double ContinuationAdjustment(CastleMove move, bool thorough = true)
        {
            continuation ??= new CastleContinuation(preset, S.players.Length, rules.SimplifyAllActions,
                simplifyCourtierActions: rules.SimplifiesCourtierActions,
                collapseEquivalentCourtierChoices: rules.CollapsesEquivalentCourtierChoices);
            var weights = preset.ForRound(S.round);
            return continuation.Adjustment(this, move, weights, thorough);
        }

        internal bool HasAnalysisContinuation()
        {
            if (S.tasks.Count == 0 || preset.ForRound(S.round).actionChain == 0) return false;
            var task = S.tasks[0];
            if (IsDomainOrTileChoice(task) || task.kind == "order" && task.children.Any(IsDomainOrTileChoice))
                return true;
            if (!Rules.IsFlexibleGain(task) || S.tasks.Count == 1) return false;

            Span<int> costs = stackalloc int[3];
            costs.Clear();
            QueueCosts(S.tasks, 1, costs, depth: 2);
            var player = rules.Current;
            for (int resource = 0; resource < costs.Length; resource++)
                if (UnlocksCost(costs[resource], player.resources[resource], task.amount, player.Get(Resource.Seal) / 2))
                    return true;
            return false;
        }

        static bool IsDomainOrTileChoice(Effect task)
        {
            if (task.kind == "pay") task = task.children[0];
            return task.kind == "domain" || task.kind.StartsWith("tile-", StringComparison.Ordinal);
        }

        internal double AnalysisContinuationAdjustment(CastleMove move)
        {
            bool resource = move.Is("resource") || move.Is("resources");
            if (!resource && !move.Is("domain") && !move.Is("tile") && !move.Is("effect-tile")) return 0;
            analysisContinuation ??= new CastleContinuation(preset, S.players.Length, rules.SimplifyAllActions,
                rules.CombinesCardRewards, rules.SimplifiesCourtierActions,
                rules.CollapsesEquivalentCourtierChoices);
            return analysisContinuation.AnalysisAdjustment(this, move, preset.ForRound(S.round), resource);
        }

        double PlacementTradeOpportunity(Player player)
        {
            int coins = player.Get(Resource.Coin);
            int seals = player.Get(Resource.Seal);
            Span<double> best = stackalloc double[seals + 1];
            best.Fill(double.NegativeInfinity);
            double coinValue = Unit(player, Resource.Coin);
            double lantern = Lantern(player);
            foreach (var die in rules.Ends())
            {
                bool left = rules.IsLow(die);
                double lanternValue = left ? lantern : 0;
                foreach (var space in S.spaces)
                {
                    int difference = rules.Difference(die, space);
                    int needed = Math.Max(0, -difference - coins);
                    if (needed > seals || !rules.CanPlace(die, space, coins + needed)) continue;
                    double value = difference * coinValue + lanternValue +
                        Destination(player, die.color, space.id, needed + difference, left, needed);
                    best[needed] = Math.Max(best[needed], value);
                }
            }
            // Compare with placing immediately and discount multi-exchange paths.
            double opportunity = 0;
            if (double.IsNegativeInfinity(best[0])) return opportunity;
            for (int needed = 1; needed <= seals; needed++)
                opportunity = Math.Max(opportunity, (best[needed] - best[0]) / needed);
            return opportunity;
        }

        double TaskTradeOpportunity(Player player, Effect task, Resource resource, int sealCost)
        {
            rules.FillTaskChoices(tradeChoices, task);
            choicesBeforeTrade.Clear();
            double bestBefore = double.NegativeInfinity;
            foreach (var choice in tradeChoices)
            {
                choicesBeforeTrade.Add(choice.id);
                bestBefore = Math.Max(bestBefore, MoveValue(new CastleMove(choice),out _,out _,assessHeron:false));
            }
            if (double.IsNegativeInfinity(bestBefore)) return 0;

            int seals = player.Get(Resource.Seal);
            int amount = player.Get(resource);
            player.resources[(int)Resource.Seal] = seals - sealCost;
            player.resources[(int)resource] = amount + 1;
            try
            {
                rules.FillTaskChoices(tradeChoices, task);
                double improvement = 0;
                foreach (var choice in tradeChoices)
                {
                    if (choicesBeforeTrade.Contains(choice.id)) continue;
                    improvement = Math.Max(improvement, MoveValue(new CastleMove(choice),out _,out _,assessHeron:false) - bestBefore);
                }
                return improvement;
            }
            finally
            {
                player.resources[(int)Resource.Seal] = seals;
                player.resources[(int)resource] = amount;
            }
        }

        internal double EstimatedScore(int seat) => Points(PositionEstimate(seat));

        internal double NextPlacementOutlook(int seat) => RemainingInRound(seat) <= 0 ? 0 :
            PublicSupply(S.players[seat],null,null,out int cost) - .5*cost;

        double Points(double estimate) => S.phase == Phase.Finished ? estimate : estimate/preset.ForRound(S.round).score;

        double PositionEstimate(int seat)
        {
            rules.ScorePlayer(seat,scratch);
            if (S.phase == Phase.Finished) return scratch.total;
            var weights = preset.ForRound(S.round);
            int count = S.players.Length;
            var p = S.players[seat];
            int coins = p.Get(Resource.Coin);
            double turns = 3*(4-S.round) - (S.phase == Phase.Draft ? 0 : S.turn/(double)count);
            int ownTurns = weights.inventoryUse > 0 || weights.lanternGrowth > 0 ? RemainingPlacements(seat) : 0;
            double resources = 0;
            for (int i = 0; i <= (int)Resource.Seal; i++)
            {
                resources += Math.Min(p.resources[i], i == 3 ? 9 : 6)*Unit(p,(Resource)i);
                if (weights.inventoryUse > 0 && i <= (int)Resource.Pearl)
                {
                    var resource = (Resource)i;
                    int useful = SpendableStock(p,resource,ownTurns);
                    int stock = Math.Min(6,p.resources[i]);
                    resources -= weights.inventoryUse*Math.Max(0,stock-useful)*Unit(p,resource);
                }
            }
            var pending = seat == S.active && S.tasks.Count > 0 ? S.tasks[0] : null;
            int reserve = Math.Max(0, p.Get(Resource.Seal) - Rules.PendingSealOverflow(p, pending));
            resources += weights.sealRetention * reserve;
            double lantern = Lantern(p);
            double estimate = weights.score*(scratch.total-scratch.influence) + weights.warrior*scratch.warrior +
                weights.opportunity*(Math.Min(1,turns/3)*resources*.65 +
                turns*(.20*lantern + (1-weights.gardenIncome)*.28*Count(p.gardeners) +
                .14*Count(p.courtiers))) -
                weights.nextMoveRisk*Risk(p,coins,false) - weights.nextRoundRisk*Risk(p,coins,true);
            if (weights.heron > 0) estimate += weights.heron*HeronPosition(seat);
            if (weights.lanternGrowth > 0)
                estimate += weights.opportunity*weights.lanternGrowth*(ownTurns*.45-turns*.20)*lantern;
            if (weights.gardenIncome > 0) estimate += weights.gardenIncome*GardenOutlook(p,seat);
            if (PricesGardenPaths(weights)) estimate += GardenFundingOutlook(p,seat);
            if (weights.forecast > 0) estimate += weights.forecast*ForecastSupply(p);
            if (weights.opponentSupply > 0) estimate += weights.opponentSupply*.2*PublicSupply(p,null,null,out _);
            estimate -= weights.opponentCost*.25*Risk(p,coins,false);
            if (pending != null)
                estimate += .28*Math.Max(0,Reward(pending,p));
            return estimate;
        }

        public int Evaluate(double[] utilities, Span<double> scores = default)
        {
            int count = S.players.Length;
            bool finished = S.phase == Phase.Finished;
            for (int seat = 0; seat < count; seat++)
                position[seat] = PositionEstimate(seat);
            int winner = -1;
            if (finished)
            {
                winner = S.order[0];
                foreach (int seat in S.order)
                    if (position[seat] > position[winner]) winner = seat;
            }
            for (int seat = 0; seat < count; seat++)
            {
                if (finished && count > 2 && seat != winner)
                {
                    utilities[seat] = HybridUtility(-1, 0);
                    continue;
                }
                double leader = double.NegativeInfinity;
                for (int opponent = 0; opponent < count; opponent++)
                    if (opponent != seat) leader = Math.Max(leader,position[opponent]);
                double margin = position[seat] - leader;
                utilities[seat] = finished ? HybridUtility(seat == winner ? 1 : -1, margin) : WinUtility(margin);
            }
            for (int seat = 0; seat < scores.Length; seat++)
                scores[seat] = Points(position[seat]);
            return winner;
        }

        // Incomplete simulations use the estimated position margin.
        internal static double WinUtility(double margin) => Math.Tanh(margin/12);
        internal static double HybridUtility(int outcome, double margin) => .25*outcome + .75*WinUtility(margin);

        // The game's deductions are costs, lost opportunities and wasted capped
        // resources. There is no generic negative-VP penalty track.
        double Risk(Player p, int coins, bool nextRound)
        {
            if (nextRound && S.round == 3) return 0;
            double reserve = nextRound ? 3 : 2;
            double liquidity = Math.Max(0,reserve-coins);
            double overflow = Math.Max(0,p.Get(Resource.Seal)-3)*.18;
            for (int r = 0; r < 3; r++) overflow += Math.Max(0,p.resources[r]-5)*.10;
            return liquidity + overflow;
        }

        // Scoped to one batch of placements. The caller keys these reward prices
        // by the opponent's inventory and public rewards, never by move ID alone.
        double[] supplyPrices;
        double supplyBefore;
        int costBefore;

        internal void ScorePlacements(CastleMove[] moves, double[] values, double[] prices)
        {
            supplyPrices = prices;
            try
            {
                supplyBefore = PublicSupply(S.players[1 - S.active], null, null, out costBefore);
                for (int i = 0; i < values.Length; i++) values[i] = MoveValue(moves[i]);
            }
            finally { supplyPrices = null; }
        }

        double OpponentValue(Player opponent, Die removed, Space occupied, AiRoundWeights weights)
        {
            int cost = costBefore;
            double before = supplyPrices == null ? PublicSupply(opponent,null,null,out cost) : supplyBefore;
            double after = PublicSupply(opponent,removed,occupied,out int costAfter);
            return weights.opponentSupply*(before-after) + weights.opponentCost*
                (costAfter-cost);
        }

        double PublicSupply(Player p, Die removed, Space occupied, out int bestCost)
        {
            // Exposed low/high faces are enough to approximate the next seat's
            // best return. The newly exposed endpoint is included after removal.
            double best = double.NegativeInfinity;
            int costOfBest = 0;
            void Consider(double value,int cost)
            {
                if (value < best || (value == best && Math.Max(0,cost) >= costOfBest)) return;
                best=value; costOfBest=Math.Max(0,cost);
            }
            int capacity = S.players.Length == 2 ? 1 : 2;
            int coins = p.Get(Resource.Coin);
            for (int color = 0; color < 3; color++)
            {
                int high = 0;
                foreach (var die in S.bridge)
                    if (die.color == color && die.id != removed?.id) high = Math.Max(high,die.value);
                if (high == 0) continue;
                Consider((high-1)*.3 + .45,1-high);
                for (int location = 0; location < 7; location++)
                {
                    var space = S.spaces[location];
                    bool added = space == occupied;
                    int diceCount = space.dice.Count;
                    if (diceCount+(added ? 1 : 0) >= capacity || location < 5 && S.rooms[location] == 0) continue;
                    int price = added ? removed.value : diceCount == 0 ? space.value : space.dice[diceCount-1].value;
                    int cost = price-high;
                    if (cost > coins) continue;
                    int slot = color * 7 + location;
                    double priceAtSpace;
                    if (supplyPrices == null) priceAtSpace = Destination(p,color,location);
                    else if (double.IsNaN(priceAtSpace = supplyPrices[slot]))
                        supplyPrices[slot] = priceAtSpace = Destination(p,color,location);
                    Consider(priceAtSpace-cost*.36,cost);
                }
            }
            bestCost=costOfBest;
            return double.IsNegativeInfinity(best) ? 0 : best;
        }

        double ForecastSupply(Player p)
        {
            double value = 0;
            if (Count(p.courtiers) > 0 && p.Get(Resource.Pearl) >= 2)
                value += .25*(RefillValue(p,0)+RefillValue(p,3));
            if (S.round < State.RoundCount)
            {
                int perColor = S.players.Length+1;
                int coins = p.Get(Resource.Coin);
                if (!preset.Omniscient)
                {
                    // Sum the probability of reaching each of the three capped gain levels.
                    for (int gain = 1; gain <= 3; gain++)
                        value += .42*(1-Math.Pow(Math.Max(0,Math.Min(6,5+gain-coins))/6.0,perColor));
                    return value;
                }
                for (int color = 0; color < 3; color++)
                {
                    int high = 0;
                    int start = color*perColor;
                    for (int i = start; i < start+perColor; i++) high = Math.Max(high,S.upcomingDice[i]);
                    value += .14*Math.Min(3,Math.Max(0,high+coins-6));
                }
            }
            return value;
        }

        double RefillValue(Player p, int room)
        {
            var deck = room < 3 ? S.stewardDeck : S.diplomatDeck;
            if (deck.Count == 0) return 0;
            if (preset.Omniscient) return .3*BestRefillReward(deck[0],p,assessDeployment:true);
            double total = 0;
            foreach (int card in deck) total += BestRefillReward(card,p,assessDeployment:false);
            return .3*total/deck.Count;
        }

        double BestRefillReward(int card, Player player, bool assessDeployment)
        {
            double best = 0;
            foreach (var effect in Catalog.Cards[card].rows)
                best = Math.Max(best,Reward(effect,player,assessDeployment));
            return best;
        }

        double Destination(Player p, int color, int space, int coins = 0, bool left = false, int sealsSpent = 0)
        {
            if (space < 5)
            {
                if (S.rooms[space] == 0) return 0;
                var card = Catalog.Cards[S.rooms[space]];
                int tile = space < 3 ? space*3 : 9+(space-3)*2;
                double sum = 0;
                for (int r = 0; r < card.rows.Length; r++)
                    if (S.roomColors[tile+r] == color) sum += Reward(card.rows[r],p);
                return sum;
            }
            if (space < 7) return Math.Max(Principal("courtier",p), Principal(space == 5 ? "gardener" : "warrior",p));
            if (space == 7) return WellValue(p, coins, left, sealsSpent);
            int[] members = color == 0 ? p.courtiers : color == 1 ? p.gardeners : p.warriors;
            int amount = 1 + Math.Min(2,Count(members));
            var resource = (Resource)color;
            var weights = preset.ForRound(S.round);
            double result = weights.inventoryUse > 0
                ? InventoryReward(p,resource,amount,p.Get(resource))
                : amount*Unit(p,resource);
            if (p.actionCard != 0)
                result += Reward(Rules.DomainCardRow(p,color),p);
            return result;
        }

        double Reward(Effect effect, Player p, bool deployment = true)
        {
            switch (effect.kind)
            {
                case "gain":
                    var resource = (Resource)effect.arg;
                    if (resource == Resource.Any)
                        return preset.ForRound(S.round).inventoryUse > 0
                            ? FlexibleResourceValue(p,effect.amount) : effect.amount*.72;
                    return InventoryReward(p,resource,effect.amount,p.Get(resource));
                case "pay":
                    return p.resources[effect.arg] < effect.amount ? 0 :
                        Math.Max(0,Reward(effect.children[0],p,deployment)-effect.amount*Unit(p,(Resource)effect.arg));
                case "all": case "sequence": case "order": case "card-actions": case "card-row":
                    double sum = 0;
                    foreach (var child in effect.children) sum += Reward(child,p,deployment);
                    return sum;
                case "lantern": return Lantern(p,deployment);
                case "well": return WellValue(p);
                case "garden-repeat": return Reward(Gardens[S.gardens[effect.arg]-1],p,deployment);
                case "courtier": case "audience": case "climb": case "gardener": case "warrior":
                    return Principal(effect.kind,p,deployment);
                case "domain": case "tile-color": return S.domainBonusMask == State.AllDomainBonusColumns ? 0 : 2.1;
                case "tile-light":
                    var weight = preset.ForRound(S.round).deployment;
                    return deployment && weight > 0 ? (1-weight)*1.8 + weight*BestCastleLight(p) : 1.8;
                case "tile-red": case "tile-black": case "tile-white": case "tile-any": return 1.8;
                case "principal-choice": return Math.Max(Principal("courtier",p,deployment),
                    Principal(effect.amount == 0 ? "gardener" : "warrior",p,deployment));
                default: return 0;
            }
        }

        double Principal(string kind, Player p, bool deployment = true)
        {
            var weights = preset.ForRound(S.round);
            if (deployment && weights.deployment == 1) return DeploymentValue(kind,p,weights);
            double original = OriginalPrincipal(kind,p);
            if (!deployment || weights.deployment == 0) return original;
            return original + weights.deployment*(DeploymentValue(kind,p,weights)-original);
        }

        double OriginalPrincipal(string kind, Player p)
        {
            if (kind == "gardener")
            {
                if (Count(p.gardeners) == 5) return 0;
                double best = 0;
                for (int i = 0; i < 6; i++)
                {
                    int card = S.gardens[i]-1, cost = Catalog.GardenCost[card];
                    if (p.Get(Resource.Food) >= cost && Array.IndexOf(p.gardeners,i) < 0)
                        best = Math.Max(best,Catalog.GardenPoints[card]-cost*Unit(p,Resource.Food)+1);
                }
                return best;
            }
            double warriorScale = 1+preset.ForRound(S.round).warrior;
            if (kind == "warrior")
                return Count(p.warriors) == 5 || p.Get(Resource.Iron) == 0 ? 0 :
                    warriorScale*(.65 + Count(p.courtiers,1)*(p.Get(Resource.Iron) >= 5 ? 1.5 : .8));
            double audience = Count(p.courtiers) < 5 && p.Get(Resource.Coin) >= 2 ? 1.25 : 0;
            double climb = Array.Exists(p.courtiers,room => room >= 0 && room < 6) && p.Get(Resource.Pearl) >= 2
                ? 1.5 + warriorScale*.6*WarriorMultiplier(p) : 0;
            return kind == "audience" ? audience : kind == "climb" ? climb : audience + climb;
        }

        double BestLightRow(Card card, Player player)
        {
            double best = 0;
            for (int row = 0; row < card.rows.Length; row++)
                if (row != card.darkRow) best = Math.Max(best,Reward(card.rows[row],player,false));
            return best;
        }

        double BestCastleLight(Player player)
        {
            double best = 0;
            foreach (int card in S.rooms)
                if (card != 0)
                    best = Math.Max(best,BestLightRow(Catalog.Cards[card],player));
            return best;
        }

        // Use the shallow reward estimates for actions granted by a deployment.
        // A training tile or room can otherwise lead back to another deployment.
        double DeploymentValue(string kind, Player player, AiRoundWeights weights)
        {
            if (kind == "gardener")
            {
                if (Array.IndexOf(player.gardeners,-1) < 0) return 0;
                double best = 0;
                int food = player.Get(Resource.Food);
                for (int garden = 0; garden < S.gardens.Length; garden++)
                {
                    int card = S.gardens[garden]-1;
                    int cost = Catalog.GardenCost[card];
                    if (food < cost || Array.IndexOf(player.gardeners,garden) >= 0) continue;
                    double reward = Reward(Gardens[card],player,false);
                    double extra = weights.inventoryUse > 0 && weights.gardenIncome > 0
                        ? weights.inventoryUse*weights.gardenIncome*GardenActivations(garden,S.active,CountBridge(garden/2))
                        : 0;
                    double value = Catalog.GardenPoints[card]-cost*Unit(player,Resource.Food) + reward*
                        (1+(1-weights.inventoryUse*weights.gardenIncome)*.4*(State.RoundCount-S.round)+extra);
                    best = Math.Max(best,value);
                }
                return best;
            }
            if (kind == "warrior")
            {
                if (Array.IndexOf(player.warriors,-1) < 0) return 0;
                double best = 0;
                int iron = player.Get(Resource.Iron);
                double promotions = (1+weights.warrior)*Count(player.courtiers,1);
                for (int tile = 0; tile < S.yards.Length; tile++)
                {
                    int yard = Math.Min(tile,2);
                    int cost = Rules.YardCost(yard);
                    if (iron < cost) break;
                    var effect = Yards[S.yards[tile]];
                    double reward = effect.kind == "tile-light" ? BestCastleLight(player) : Reward(effect,player,false);
                    if (yard == 2) reward += Reward(Yards[S.yards[tile == 2 ? 3 : 2]],player,false);
                    best = Math.Max(best,reward+(yard == 2 ? 2 : 1)*promotions-WarriorIronCost(player,cost));
                }
                return best;
            }

            int pearl = player.Get(Resource.Pearl);
            bool recruit = kind != "climb" && Array.IndexOf(player.courtiers,-1) >= 0 && player.Get(Resource.Coin) >= 2;
            double audience = recruit ? Math.Max(0,1-2*Unit(player,Resource.Coin) +
                .3*(State.RoundCount-S.round)*Math.Min(2,pearl)) : 0;
            if (recruit && weights.lanternGrowth > 0 && Array.IndexOf(player.courtiers,0) < 0)
                audience += weights.lanternGrowth*AudienceOutlook(player);
            if (kind == "audience" || pearl < 2) return audience;
            int floors = kind == "courtier" && recruit ? 1 : 0;
            foreach (int room in player.courtiers)
                if (room >= 0 && room < 6) floors |= 1 << Rules.Floor(room);
            if (floors == 0) return audience;

            double multiplier = (1+weights.warrior)*WarriorMultiplier(player);
            double bestClimb = 0;
            for (int room = 1; room <= 6; room++)
            {
                if (room < 6 && S.rooms[room-1] == 0) continue;
                int floor = Rules.Floor(room);
                for (int levels = 1; levels <= 2 && levels <= floor; levels++)
                {
                    int from = floor-levels;
                    int cost = levels == 1 ? 2 : 5;
                    if ((floors & (1 << from)) == 0 || pearl < cost) continue;
                    int oldRoom = from == 0 ? 0 : from == 1 ? 1 : 4;
                    double gain = Rules.CourtierPoints(room)-Rules.CourtierPoints(oldRoom) -
                        cost*Unit(player,Resource.Pearl)+(from == 0 ? multiplier : 0);
                    double reward = room == 6 ? Lantern(player,false) : BestLightRow(Catalog.Cards[S.rooms[room-1]],player);
                    double growth = weights.lanternGrowth > 0 && room < 6 && CanReplaceCard(room)
                        ? weights.lanternGrowth*LanternGrowth(player, RemainingPlacements(S.active) - (S.placed ? 0 : 1))
                        : 0;
                    bestClimb = Math.Max(bestClimb,gain+.55*reward+growth);
                }
            }
            return audience+bestClimb;
        }

        double Lantern(Player p, bool deployment = true)
        {
            double value = 0;
            foreach (var effect in p.lantern) value += Reward(effect,p,deployment);
            return value;
        }

        double WarriorIronCost(Player player, int cost) => cost*Unit(Resource.Iron,player.Get(Resource.Iron));
        double WellValue(Player player, int coins = 0, bool left = false, int sealsSpent = 0)
        {
            Span<int> stock = stackalloc int[(int)Resource.Seal + 1];
            player.resources.AsSpan(0, stock.Length).CopyTo(stock);
            stock[(int)Resource.Coin] += coins;
            stock[(int)Resource.Seal] -= sealsSpent;
            if (left)
                foreach (var effect in player.lantern)
                    if (effect.kind == "gain" && effect.arg <= (int)Resource.Seal)
                        stock[effect.arg] = Math.Min(Rules.ResourceLimit((Resource)effect.arg), stock[effect.arg] + effect.amount);

            // The well's fixed rewards settle before any choice of food, iron or pearl.
            double value = CreditWellUnit(player,stock,Resource.Seal);
            int choices = 0;
            for (int slot = 0; slot < S.well.Length; slot++)
            {
                Resource resource = rules.WellTileResource(slot);
                if (resource == Resource.Any) choices++;
                else value += CreditWellUnit(player,stock,resource);
            }
            var weights = preset.ForRound(S.round);
            bool useInventory = weights.inventoryUse > 0;
            for (int choice = 0; choice < choices; choice++)
            {
                int best = -1;
                double bestValue = double.NegativeInfinity;
                for (int index = (int)Resource.Food; index <= (int)Resource.Pearl; index++)
                {
                    if (stock[index] >= Rules.ResourceLimit((Resource)index)) continue;
                    double marginal = useInventory ? InventoryReward(player,(Resource)index,1,stock[index]) :
                        Unit((Resource)index,stock[index]);
                    if (marginal > bestValue || marginal == bestValue && stock[index] < stock[best])
                    {
                        best = index;
                        bestValue = marginal;
                    }
                }
                if (best < 0) break;
                value += CreditWellUnit(player,stock,(Resource)best);
            }
            return value;
        }

        double CreditWellUnit(Player player, Span<int> stock, Resource resource)
        {
            int index = (int)resource;
            int amount = stock[index];
            if (amount >= Rules.ResourceLimit(resource)) return 0;
            stock[index] = amount + 1;
            return InventoryReward(player,resource,1,amount);
        }

        static double Unit(Player p, Resource r) => Unit(r, r == Resource.Any ? 0 : p.Get(r));
        static double Unit(Resource r, int amount)
        {
            if (r == Resource.Influence) return 0;
            if (r == Resource.Point) return 1;
            if (r == Resource.Any) return .75;
            if (r == Resource.Coin) return amount < 4 ? .67 : amount < 8 ? .38 : .18;
            if (r == Resource.Seal) return amount < 3 ? .73 : .44;
            return amount < 3 ? .85 : amount < 6 ? .64 : .36;
        }
        static int Count(int[] positions, int minimum = 0)
        {
            int count = 0;
            foreach (int spot in positions) if (spot >= minimum) count++;
            return count;
        }
        static int WarriorMultiplier(Player p) => Count(p.warriors) + Count(p.warriors,2);
    }
}

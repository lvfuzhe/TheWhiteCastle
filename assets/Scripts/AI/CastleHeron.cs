using System;

namespace WhiteCastle
{
    internal sealed partial class CastleHeuristics
    {
        const double FutureHeronPoints = .45;
        const double FirstInNextRound = 1.25;

        readonly struct HeronSupply
        {
            internal readonly int Turns, Steps, Peak;

            internal HeronSupply(int turns, int steps, int peak)
            {
                Turns = turns;
                Steps = steps;
                Peak = peak;
            }
        }

        internal double HeronValue(int seat)
        {
            double weight = preset.ForRound(S.round).heron;
            return weight == 0 ? 0 : weight*HeronPosition(seat);
        }

        double HeronPosition(int seat)
        {
            var player = S.players[seat];
            int position = player.Get(Resource.Influence);
            int seals = player.Get(Resource.Seal);
            int pending = 0;
            if (seat == S.active)
                foreach (var effect in S.tasks)
                    pending += HeronSteps(player,effect,player.Get(Resource.Coin),0);
            int projected = AdvanceHeron(position,pending,out _,ref seals);
            int now = RemainingInRound(seat);
            var roundSupply = VisibleHeronSupply(player,seat,now);
            var gameSupply = GameHeronSupply(player,seat,roundSupply);
            var rival = NextRoundRival(seat);
            return TrackValue(position,ProjectHeron(projected,seals,gameSupply)) +
                Initiative(seat,position,projected,seals,roundSupply,rival);
        }

        double HeronCrossing(Player player, int steps) => HeronChange(player,steps,0,false);

        double HeronPlacement(Player player, Die die, Space space, int coins)
        {
            int cash = player.Get(Resource.Coin)+coins;
            int steps = HeronDestination(player,space.id,die.color,cash,3);
            if (rules.IsLow(die)) steps += LanternHeronSteps(player,cash);
            int seals = space.id == 7 ? 1 : 0;
            return HeronChange(player,steps,seals,true);
        }

        double HeronAction(Player player, CastleMove move, Effect task)
        {
            int cash = player.Get(Resource.Coin), steps = 0, seals = 0, newLanternSteps = 0;
            int a = move.First;
            if (move.Is("draft")) steps = HeronSteps(player,Starts[S.draftResources[a]-1],cash,3);
            else if (move.Is("trade")) seals = a == (int)Resource.Coin ? -1 : -2;
            else if (move.Is("claim-seals")) seals = task.amount;
            else if (move.Is("pay")) steps = HeronSteps(player,task,cash,3);
            else if (move.Is("pay-effect")) steps = HeronSteps(player,task.children[a],cash,3);
            else if (move.Is("domain")) steps = DomainHeronSteps(player,a,cash,3);
            else if (move.Is("garden")) steps = HeronSteps(player,Gardens[S.gardens[a]-1],cash,3);
            else if (move.Is("yard"))
            {
                steps = HeronSteps(player,Yards[S.yards[a]],cash,3);
                if (task.kind == "warrior" && a >= 2)
                    steps += HeronSteps(player,Yards[S.yards[a == 2 ? 3 : 2]],cash,3);
            }
            else if (move.Is("climb"))
            {
                steps = move.Second < 6 ? LightHeronSteps(player,S.rooms[move.Second-1],cash,2) :
                    LanternHeronSteps(player,cash) +
                    (move.Third < 0 ? 0 : HeronSteps(player,Favors[S.daimyo-1][move.Third],cash,3));
                if (move.Second < 6 && player.actionCard > 0 && CanReplaceCard(move.Second))
                    newLanternSteps = HeronSteps(player,Catalog.Cards[player.actionCard].back,cash,0);
            }
            else if (move.Is("favor")) steps = HeronSteps(player,Favors[S.daimyo-1][a],cash,3);
            else if (move.Is("principal"))
                steps = PrincipalHeronSteps(player,move.Id == "principal:courtier" ? "courtier" :
                    move.Id == "principal:gardener" ? "gardener" : "warrior",cash,2);
            else if (task != null)
            {
                var source = move.Is("effect-tile") ? task.children[a] : task;
                if ((move.Is("tile") || move.Is("effect-tile")) && source.kind == "pay" && source.arg == (int)Resource.Coin)
                    cash -= source.amount;
                var effect = SelectedReward(task,move);
                if (effect != null) steps = HeronSteps(player,effect,cash,3);
            }
            return HeronChange(player,steps,seals,false,newLanternSteps);
        }

        double HeronChange(Player player, int steps, int sealChange, bool placement, int newLanternSteps = 0)
        {
            if (steps == 0 && sealChange == 0 && newLanternSteps == 0) return 0;
            int position = player.Get(Resource.Influence);
            if (position == Rules.LastInfluenceSpace) return 0;
            int seat = S.active;
            int beforeSeals = player.Get(Resource.Seal);
            int afterSeals = Math.Min(Rules.SealLimit,beforeSeals+sealChange);
            int advanced = AdvanceHeron(position,steps,out int spent,ref afterSeals);
            if (advanced == position && afterSeals == beforeSeals && newLanternSteps == 0) return 0;

            var roundSupply = VisibleHeronSupply(player,seat,Math.Max(0,RemainingInRound(seat)-(placement ? 1 : 0)));
            var gameSupply = GameHeronSupply(player,seat,roundSupply);
            int before = ProjectHeron(position,beforeSeals,gameSupply);
            int after = ProjectHeron(advanced,afterSeals,AddHeronSupply(gameSupply,newLanternSteps));
            double points = TrackValue(advanced,after)-TrackValue(position,before);
            var rival = NextRoundRival(seat);
            double initiative = Initiative(seat,position,advanced,afterSeals,AddHeronSupply(roundSupply,newLanternSteps),rival) -
                Initiative(seat,position,position,beforeSeals,roundSupply,rival);
            return points + initiative - spent*Unit(player,Resource.Seal);
        }

        static double TrackValue(int position, int reachable)
        {
            int awarded = Rules.InfluencePoints(position), projected = Rules.InfluencePoints(reachable);
            int start = position;
            if (projected > awarded)
                while (start > 0 && Rules.InfluencePoints(start-1) == awarded) start--;
            double progress = .12*(position-start);
            return awarded + FutureHeronPoints*(projected-awarded) + progress;
        }

        (int current, int projected) NextRoundRival(int seat)
        {
            if (S.round == State.RoundCount || S.phase == Phase.RoundEnd) return default;
            int current = 0, projected = 0;
            for (int offset = 0; offset < S.order.Length; offset++)
            {
                int opponent = S.order[offset];
                if (opponent == seat) continue;
                var rival = S.players[opponent];
                int rivalPosition = rival.Get(Resource.Influence);
                int rivalProjected = ProjectHeron(rivalPosition,rival.Get(Resource.Seal),
                    VisibleHeronSupply(rival,opponent,RemainingInRound(opponent)));
                int rivalStamp = rivalProjected > rivalPosition ? S.stamp+2+offset : rival.influenceStamp;
                current = Math.Max(current,HeronOrder(rivalPosition,rival.influenceStamp,offset));
                projected = Math.Max(projected,HeronOrder(rivalProjected,rivalStamp,offset));
            }
            return (current,projected);
        }

        double Initiative(int seat, int position, int advanced, int seals, HeronSupply supply, (int current, int projected) rival)
        {
            if (S.round == State.RoundCount) return 0;
            if (S.phase == Phase.RoundEnd) return S.order[0] == seat ? FirstInNextRound : 0;
            int offset = Array.IndexOf(S.order,seat);
            int stamp = advanced > position ? S.stamp+1 : S.players[seat].influenceStamp;
            int projected = ProjectHeron(advanced,seals,supply);
            int projectedStamp = projected > advanced ? S.stamp+2+offset : stamp;
            bool leads = HeronOrder(advanced,stamp,offset) > rival.current;
            bool projectedLead = HeronOrder(projected,projectedStamp,offset) > rival.projected;
            return FirstInNextRound*((leads ? .5 : 0)+(projectedLead ? .5 : 0));
        }

        int HeronOrder(int position, int stamp, int offset) =>
            (position*(S.stamp+S.players.Length+2)+stamp)*S.players.Length + S.players.Length-1-offset;

        static int AdvanceHeron(int position, int steps, out int spent, ref int seals)
        {
            spent = 0;
            for (int step = 0; step < steps && position < Rules.LastInfluenceSpace; step++)
            {
                int cost = Rules.InfluenceCrossingCost(position);
                if (cost > seals) break;
                seals -= cost;
                spent += cost;
                position++;
            }
            return position;
        }

        static int ProjectHeron(int position, int seals, HeronSupply supply)
        {
            if (supply.Steps == 0 || position == Rules.LastInfluenceSpace) return position;
            int best = position;
            // A placement at the well can fund a crossing in exchange for a turn of track gains.
            int wellTurns = Math.Min(supply.Turns-1,6-seals);
            for (int pickups = 0; pickups <= wellTurns; pickups++)
            {
                int available = seals+pickups;
                int steps = Math.Min(supply.Steps,(supply.Turns-pickups)*supply.Peak);
                best = Math.Max(best,AdvanceHeron(position,steps,out _,ref available));
            }
            return best;
        }

        static HeronSupply AddHeronSupply(HeronSupply supply, int lanternSteps) =>
            new HeronSupply(supply.Turns,Math.Min(2*supply.Turns,supply.Steps+lanternSteps*supply.Turns),
                Math.Min(2,supply.Peak+lanternSteps));

        HeronSupply VisibleHeronSupply(Player player, int seat, int turns)
        {
            if (turns == 0 || player.Get(Resource.Influence) == Rules.LastInfluenceSpace) return default;
            int cash = player.Get(Resource.Coin);
            int lantern = LanternHeronSteps(player,cash);
            if (lantern >= 2 && S.bridge.Count > 0) return new HeronSupply(turns,2*turns,2);
            Span<int> bySpace = stackalloc int[10];
            bySpace.Clear();
            foreach (var die in S.bridge)
            {
                for (int room = 0; room < 7; room++)
                {
                    if (bySpace[room] >= 2) continue;
                    if (!rules.CanPlaceFor(die,S.spaces[room],seat,cash)) continue;
                    int steps = HeronDestination(player,room,die.color,cash+rules.Difference(die,S.spaces[room]),1);
                    bySpace[room] = Math.Max(bySpace[room],steps);
                }
                var domain = S.spaces[8+seat*3+die.color];
                if (bySpace[7+die.color] < 2 && player.actionCard > 0 && rules.CanPlaceFor(die,domain,seat,cash))
                    bySpace[7+die.color] = DomainHeronSteps(player,die.color,cash+rules.Difference(die,domain),0);
            }
            int stepsAvailable = S.bridge.Count > 0 ? lantern*turns : 0;
            int peak = lantern;
            foreach (int steps in bySpace)
            {
                stepsAvailable += Math.Min(2,steps);
                peak = Math.Max(peak,steps+lantern);
            }
            return new HeronSupply(turns,Math.Min(2*turns,stepsAvailable),Math.Min(2,peak));
        }

        HeronSupply GameHeronSupply(Player player, int seat, HeronSupply round)
        {
            int later = RemainingPlacements(seat)-RemainingInRound(seat);
            if (later == 0) return round;
            int cash = player.Get(Resource.Coin);
            int best = Math.Max(round.Peak,LanternHeronSteps(player,cash));
            for (int room = 0; room < 5 && best < 2; room++)
                for (int color = 0; color < 3 && best < 2; color++)
                    best = Math.Max(best,HeronDestination(player,room,color,cash,0));
            if (player.actionCard > 0)
                for (int color = 0; color < 3 && best < 2; color++)
                    best = Math.Max(best,DomainHeronSteps(player,color,cash,0));
            return new HeronSupply(round.Turns+later,round.Steps+later*Math.Min(2,best),Math.Min(2,best));
        }

        static bool ContainsHeron(Effect effect, Player player)
        {
            if (effect.kind == "influence" || effect.kind == "gain" && effect.arg == (int)Resource.Influence) return true;
            var rewards = effect.kind == "lantern" ? player.lantern : effect.children;
            foreach (var child in rewards)
                if (ContainsHeron(child,player)) return true;
            return false;
        }

        int LanternHeronSteps(Player player, int cash)
        {
            int steps = 0;
            foreach (var effect in player.lantern) steps += HeronSteps(player,effect,cash,0);
            return steps;
        }

        int HeronSteps(Player player, Effect effect, int cash, int depth)
        {
            switch (effect.kind)
            {
                case "gain": return effect.arg == (int)Resource.Influence ? effect.amount : 0;
                case "influence": return effect.amount;
                case "lantern": return LanternHeronSteps(player,cash);
                case "all": case "sequence": case "order": case "card-actions": case "card-row": case "round-gardens":
                    int sum = 0;
                    foreach (var child in effect.children) sum += HeronSteps(player,child,cash,depth);
                    return sum;
                case "garden-repeat": return HeronSteps(player,Gardens[S.gardens[effect.arg]-1],cash,depth);
                case "pay":
                    int stock = effect.arg == (int)Resource.Coin ? cash : player.resources[effect.arg];
                    if (stock < effect.amount) return 0;
                    return HeronSteps(player,effect.children[0],cash-(effect.arg == (int)Resource.Coin ? effect.amount : 0),depth);
            }
            if (depth == 0) return 0;
            if (effect.kind is "domain" or "tile-color")
            {
                int best = 0;
                for (int color = 0; color < 3; color++)
                    if (rules.CanUseDomainBonus(color))
                        best = Math.Max(best,HeronDestination(player,8,color,cash,depth-1));
                return best;
            }
            if (effect.kind == "principal-choice")
                return Math.Max(PrincipalHeronSteps(player,"courtier",cash,depth-1),
                    PrincipalHeronSteps(player,effect.amount == 0 ? "gardener" : "warrior",cash,depth-1));
            if (effect.kind is "courtier" or "climb" or "gardener" or "warrior")
                return PrincipalHeronSteps(player,effect.kind,cash,depth-1);
            if (!effect.kind.StartsWith("tile-",StringComparison.Ordinal)) return 0;
            int tileBest = 0;
            for (int room = 0; room < 5; room++)
            {
                if (S.rooms[room] == 0) continue;
                var card = Catalog.Cards[S.rooms[room]];
                for (int row = 0; row < card.rows.Length; row++)
                    if (rules.TileRowMatches(effect.kind,room,row,card.darkRow))
                        tileBest = Math.Max(tileBest,HeronSteps(player,card.rows[row],cash,depth-1));
            }
            return tileBest;
        }

        int HeronDestination(Player player, int space, int color, int cash, int depth)
        {
            if (space < 5)
            {
                if (S.rooms[space] == 0) return 0;
                var card = Catalog.Cards[S.rooms[space]];
                int first = space < 3 ? space*3 : 9+(space-3)*2;
                int steps = 0;
                for (int row = 0; row < card.rows.Length; row++)
                    if (S.roomColors[first+row] == color)
                        steps += HeronSteps(player,card.rows[row],cash,depth);
                return steps;
            }
            if (space < 7 && depth > 0)
                return Math.Max(PrincipalHeronSteps(player,"courtier",cash,depth-1),
                    PrincipalHeronSteps(player,space == 5 ? "gardener" : "warrior",cash,depth-1));
            return space >= 8 ? DomainHeronSteps(player,color,cash,depth) : 0;
        }

        int DomainHeronSteps(Player player, int color, int cash, int depth)
        {
            if (player.actionCard == 0) return 0;
            int steps = HeronSteps(player,Rules.DomainCardRow(player,color),cash,depth);
            if (color == 1 && Count(player.gardeners) >= 3 || color == 2 && Count(player.warriors) == 5)
                steps += LanternHeronSteps(player,cash);
            return steps;
        }

        int LightHeronSteps(Player player, int cardId, int cash, int depth)
        {
            if (cardId == 0) return 0;
            var card = Catalog.Cards[cardId];
            int best = 0;
            for (int row = 0; row < card.rows.Length; row++)
                if (row != card.darkRow) best = Math.Max(best,HeronSteps(player,card.rows[row],cash,depth));
            return best;
        }

        int PrincipalHeronSteps(Player player, string kind, int cash, int depth)
        {
            int best = 0;
            if (kind == "gardener")
            {
                if (Array.IndexOf(player.gardeners,-1) < 0) return 0;
                for (int i = 0; i < S.gardens.Length; i++)
                    if (Array.IndexOf(player.gardeners,i) < 0 && player.Get(Resource.Food) >= Catalog.GardenCost[S.gardens[i]-1])
                        best = Math.Max(best,HeronSteps(player,Gardens[S.gardens[i]-1],cash,depth));
            }
            else if (kind == "warrior")
            {
                if (Array.IndexOf(player.warriors,-1) < 0) return 0;
                for (int tile = 0; tile < S.yards.Length; tile++)
                    if (player.Get(Resource.Iron) >= Rules.YardCost(Math.Min(tile,2)))
                    {
                        int steps = HeronSteps(player,Yards[S.yards[tile]],cash,depth);
                        if (tile >= 2) steps += HeronSteps(player,Yards[S.yards[tile == 2 ? 3 : 2]],cash,depth);
                        best = Math.Max(best,steps);
                    }
            }
            else
                foreach (int from in player.courtiers)
                {
                    if (from < 0 || from == 6) continue;
                    for (int to = 1; to <= 6; to++)
                    {
                        int floors = Rules.Floor(to)-Rules.Floor(from);
                        if (floors < 1 || floors > 2 || player.Get(Resource.Pearl) < (floors == 1 ? 2 : 5)) continue;
                        int steps = to < 6 ? LightHeronSteps(player,S.rooms[to-1],cash,depth) : LanternHeronSteps(player,cash);
                        if (to == 6)
                        {
                            int favor = 0;
                            for (int slot = 0; slot < S.favorOwners.Length; slot++)
                                if (S.favorOwners[slot] < 0)
                                    favor = Math.Max(favor,HeronSteps(player,Favors[S.daimyo-1][slot],cash,depth));
                            steps += favor;
                        }
                        best = Math.Max(best,steps);
                    }
                }
            return best;
        }
    }
}

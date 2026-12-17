using System;
using System.Collections.Generic;
using System.Linq;

namespace WhiteCastle
{
    // Pure, deterministic rules. UI and persistence must use Choices/Apply as the only mutation boundary.
    public sealed class Rules
    {
        public State State { get; private set; }
        public Player Current { get { return State.players[State.active]; } }
        internal bool SimplifyAllActions { get; }
        readonly Func<int,bool> simplifyForSeat;
        readonly bool combineCardRewards;
        internal bool CombinesCardRewards => combineCardRewards;
        internal bool LegacyCappedCardGains { get; set; }
        internal bool SimplifiesCourtierActions { get; }
        internal bool CollapsesEquivalentCourtierChoices { get; }
        internal bool SimplifyActions => SimplifyAllActions || simplifyForSeat?.Invoke(State.active) == true;
        public bool CanUseDomainBonus(int color) => (State.domainBonusMask & (1 << color)) == 0;
        bool HasAvailableDomainBonus => State.domainBonusMask != WhiteCastle.State.AllDomainBonusColumns;
        public const int LastInfluenceSpace = 20;
        internal const int SealLimit = 5;
        const int AudienceCompleted = 1, ClimbCompleted = 2, FromGateOnly = 4;
        static readonly Resource[] WellTileResources = { Resource.Coin, Resource.Any, Resource.Food, Resource.Pearl, Resource.Iron };
        static readonly int[] DuelExcludedCards = { 101,103,106,108,111,114,201,209,212 };
        List<(int player, Resource resource, int amount)> resourceChanges;

        public Rules(State state, bool resume = false) : this(state, resume, simplifyActions:false) { }

        internal Rules(State state, bool resume, bool simplifyActions, bool combineCardRewards = false,
            bool simplifyCourtierActions = false, bool collapseEquivalentCourtierChoices = false, bool stopAtChance = false)
        {
            SimplifyAllActions = simplifyActions;
            this.combineCardRewards = combineCardRewards;
            SimplifiesCourtierActions = simplifyCourtierActions;
            CollapsesEquivalentCourtierChoices = collapseEquivalentCourtierChoices;
            if (state?.version == WhiteCastle.State.LegacyDiceVersion)
            {
                state = state.Copy();
                UpgradeDiceSchedule(state);
                Validate(state);
                State = state;
            }
            else
            {
                Validate(state);
                State = state.Copy();
            }
            if (SimplifiesCourtierActions)
            {
                // Saved positions may already have queued the audience ahead of the refill.
                for (int i = 0; i + 1 < State.tasks.Count; i++)
                    if (State.tasks[i].kind == "courtier" && State.tasks[i].arg == ClimbCompleted &&
                        State.tasks[i + 1].kind == "refill-room")
                        (State.tasks[i], State.tasks[i + 1]) = (State.tasks[i + 1], State.tasks[i]);
            }
            if (State.tasks.Count > 0 && (resume || combineCardRewards)) Pump(stopAtChance);
        }
        // This rules instance belongs to one search or match worker.
        internal static Rules ForSimulation(int count, bool simplifyActions = false, Func<int,bool> simplifyForSeat = null,
            bool combineCardRewards = false, bool simplifyCourtierActions = false,
            bool collapseEquivalentCourtierChoices = true) =>
            new Rules(count, simplifyActions, simplifyForSeat, combineCardRewards, simplifyCourtierActions,
                collapseEquivalentCourtierChoices);
        Rules(int count, bool simplifyActions, Func<int,bool> simplifyForSeat, bool combineCardRewards,
            bool simplifyCourtierActions, bool collapseEquivalentCourtierChoices)
        {
            State = WhiteCastle.State.CreateBuffer(count);
            SimplifyAllActions = simplifyActions;
            this.simplifyForSeat = simplifyForSeat;
            this.combineCardRewards = combineCardRewards;
            SimplifiesCourtierActions = simplifyCourtierActions;
            CollapsesEquivalentCourtierChoices = collapseEquivalentCourtierChoices;
        }

        public static Rules NewGame(int count, int seed, string[] names = null, SeatControl[] controls = null)
        {
            if(count<2 || count>4) throw new ArgumentOutOfRangeException("count");
            var s = new State { random = (uint)seed == 0 ? 1u : (uint)seed, phase = Phase.Draft,
                players = Enumerable.Range(0,count).Select(i=>new Player { name = names!=null && i<names.Length &&
                    !string.IsNullOrWhiteSpace(names[i])?names[i]:"玩家 "+(i+1) }).ToArray(),
                order = new int[count], draftResources = new int[count+1], draftActions = new int[count+1] };
            if (controls != null && controls.Length < count) throw new ArgumentException("Missing seat controls.",nameof(controls));
            if (controls != null)
                for (int i = 0; i < count; i++) s.players[i].control = controls[i];
            // PlacePlayerBoard numbers the seats clockwise. Only the starting seat is random.
            // Draft still walks this ring backwards and later rounds use the influence track.
            int first = Next(s, count);
            for (int i = 0; i < count; i++) s.order[i] = (first + i) % count;
            for(int i=0;i<count;i++) s.players[s.order[i]].influenceStamp=count-i;
            s.stamp=count;
            FillCourtierDecks(s);
            Shuffle(s,s.stewardDeck); Shuffle(s,s.diplomatDeck);
            for(int retry=0;retry<100;retry++)
            {
                for(int i=0;i<5;i++) s.rooms[i]=Draw(i<3?s.stewardDeck:s.diplomatDeck);
                var principal=s.rooms.Select(x=>Catalog.Cards[x].rows[Catalog.Cards[x].darkRow]).Select(x=>x.kind=="pay"?x.children[0].kind:x.kind).Distinct().Count();
                if(principal>1) break;
                s.stewardDeck.AddRange(s.rooms.Take(3));s.diplomatDeck.AddRange(s.rooms.Skip(3));Shuffle(s,s.stewardDeck);Shuffle(s,s.diplomatDeck);
            }
            var gardenRock=Enumerable.Range(1,5).ToList(); Shuffle(s,gardenRock);
            var gardenPlant=Enumerable.Range(6,5).ToList(); Shuffle(s,gardenPlant);
            for(int i=0;i<3;i++) { s.gardens[i*2]=gardenRock[i]; s.gardens[i*2+1]=gardenPlant[i]; }
            var tiles=Enumerable.Range(0,8).ToList();Shuffle(s,tiles);
            for(int i=0;i<4;i++) s.yards[i]=tiles[i]+(i==0||i==3?8:0);
            SetupDieTiles(s);
            s.daimyo=1+Next(s,9);
            var resources=Enumerable.Range(1,9).ToList();Shuffle(s,resources);
            resources.Remove(4); // Keep the card ID and effects available for older saved matches.
            var actions=Enumerable.Range(0,9).Select(i=>301+i%3).ToList();Shuffle(s,actions);
            for(int i=0;i<s.draftResources.Length;i++) { s.draftResources[i]=resources[i];s.draftActions[i]=actions[i]; }
            for(int i=0;i<5;i++) s.spaces.Add(new Space { id=i,name=(i<3?"一层房间 ":"二层房间 ")+(i<3?i+1:i-2),value=i<3?3:4 });
            s.spaces.Add(new Space { id=5,name="城外 · 园丁 / 家臣",value=5 });
            s.spaces.Add(new Space { id=6,name="城外 · 家臣 / 武士",value=5 });
            s.spaces.Add(new Space { id=7,name="水井",value=1 });
            for(int p=0;p<count;p++) for(int c=0;c<3;c++) s.spaces.Add(new Space {
                id=8+p*3+c,name=s.players[p].name+" · "+Catalog.ColorNames[c]+"色领地",value=6,owner=p });
            PrepareDice(s,WhiteCastle.State.RoundCount);
            RevealDice(s);
            s.active=s.order[count-1];
            return new Rules(s);
        }
        static int Next(State s,int max)
            => Next(ref s.random, max);
        static int Next(ref uint random,int max)
        { uint x=random; x^=x<<13;x^=x>>17;x^=x<<5;random=x;return (int)(x%(uint)max); }
        static void Shuffle<T>(State s,List<T> list)
        { for(int i=list.Count-1;i>0;i--) { int j=Next(s,i+1);var t=list[i];list[i]=list[j];list[j]=t; } }
        static int Draw(List<int> deck) { if(deck.Count==0) return 0;int x=deck[0];deck.RemoveAt(0);return x; }

        static void FillCourtierDecks(State state)
        {
            state.stewardDeck.Clear();
            state.diplomatDeck.Clear();
            bool duel = state.players.Length == 2;
            for (int id = 101; id <= 115; id++)
                if (!duel || Array.IndexOf(DuelExcludedCards,id) < 0) state.stewardDeck.Add(id);
            for (int id = 201; id <= 212; id++)
                if (!duel || Array.IndexOf(DuelExcludedCards,id) < 0) state.diplomatDeck.Add(id);
        }

        internal static void ReconstructPublicCardPools(State state)
        {
            FillCourtierDecks(state);
            foreach (int card in state.rooms) RemoveSeen(card);
            foreach (var player in state.players)
            {
                RemoveSeen(player.actionCard);
                foreach (int card in player.lanternCards) RemoveSeen(card);
            }

            void RemoveSeen(int card)
            {
                if (card >= 201) state.diplomatDeck.Remove(card);
                else if (card >= 101) state.stewardDeck.Remove(card);
            }
        }
        static void SetupDieTiles(State s)
        {
            // Fifteen physical tiles: five resource backs for each die color.
            // Reserve one of each color for the three diamond slots, then fill printed 1..12 order.
            for(int attempt=0;attempt<1000;attempt++)
            {
                var pool=Enumerable.Range(0,15).ToList();Shuffle(s,pool);
                var diamond=new List<int>{0,1,2};Shuffle(s,diamond);
                for(int room=0;room<3;room++)
                {
                    int tile=pool.First(x=>x/5==diamond[room]);pool.Remove(tile);s.roomColors[room*3]=tile/5;
                }
                int[] slots={9,11,1,4,7,10,12,2,5,8};bool valid=true;
                foreach(int slot in slots)
                {
                    int room=slot<9?slot/3:3+(slot-9)/2;
                    int start=room<3?room*3:9+(room-3)*2;int length=room<3?3:2;
                    int index=pool.FindIndex(x=>slot!=start+length-1 || s.roomColors.Skip(start).Take(length-1).Any(c=>c!=x/5));
                    if(index<0) {valid=false;break;}
                    s.roomColors[slot]=pool[index]/5;pool.RemoveAt(index);
                }
                if(!valid) continue;
                s.well=pool.Select(x=>x%5).ToArray();return;
            }
            throw new InvalidOperationException("无法生成合法骰子板块布局");
        }
        internal static void PrepareDice(State state,int rounds)
        {
            state.upcomingDice.Clear();
            int count = WhiteCastle.State.DicePerRound(state.players.Length)*rounds;
            for (int i=0; i<count; i++) state.upcomingDice.Add(1+Next(state,6));
        }

        // Version 5 saved the RNG cursor immediately after the current roll.
        // Rolling all future rounds from that cursor preserves the old sequence.
        internal static void UpgradeDiceSchedule(State state)
        {
            if (state.version != WhiteCastle.State.LegacyDiceVersion) return;
            if (state.players == null || state.players.Length < 2 || state.players.Length > 4 ||
                state.round < 1 || state.round > WhiteCastle.State.RoundCount)
                throw new InvalidOperationException("无效的旧版骰子存档");
            state.upcomingDice = new List<int>();
            PrepareDice(state,WhiteCastle.State.RoundCount-state.round);
            state.version = WhiteCastle.State.CurrentVersion;
        }

        static void RevealDice(State s)
        {
            s.bridge.Clear();
            s.rightBridgeMask=0;
            foreach (var space in s.spaces) space.dice.Clear();
            int perColor = s.players.Length+1;
            int count = WhiteCastle.State.DicePerRound(s.players.Length);
            for (int i=0; i<count; i++)
                s.bridge.Add(new Die { id=s.nextDie++, color=i/perColor, value=s.upcomingDice[i] });
            s.upcomingDice.RemoveRange(0,count);
        }
        public IEnumerable<Die> Ends()
        {
            for(int color=0;color<3;color++)
            {
                var dice=State.bridge.Where(x=>x.color==color).OrderBy(x=>x.value).ThenBy(x=>x.id).ToArray();
                if(dice.Length==0) continue;
                yield return dice[0];if(dice.Length>1) yield return dice[dice.Length-1];
            }
        }
        public bool IsLow(Die die)
        {
            var dice = State.bridge.Where(d => d.color == die.color).OrderBy(d => d.value).ThenBy(d => d.id).ToArray();
            return dice.Length > 0 && dice[0].id == die.id &&
                (dice.Length > 1 || !State.SingleBridgeDieOnRight(die.color));
        }
        public int Difference(Die die,Space space) { return die.value-(space.id==7 || space.dice.Count==0?space.value:space.dice[space.dice.Count-1].value); }
        public bool CanPlace(Die die,Space space) => CanPlace(die,space,Current.Get(Resource.Coin));

        internal bool CanPlace(Die die,Space space,int coins) => CanPlaceFor(die,space,State.active,coins);

        internal bool CanPlaceFor(Die die,Space space,int seat,int coins)
        {
            if(space.owner>=0 && (space.owner!=seat || (space.id-8)%3!=die.color)) return false;
            if(space.id!=7 && space.dice.Count >= (space.owner>=0 || State.players.Length==2?1:2)) return false;
            if(space.id<5)
            {
                if(State.rooms[space.id]==0) return false;
                int start=space.id<3?space.id*3:9+(space.id-3)*2;
                int rows=space.id<3?3:2;
                int row=0;
                for(;row<rows;row++) if(State.roomColors[start+row]==die.color) break;
                if(row==rows) return false;
            }
            return Difference(die,space)>=-coins;
        }
        public List<Choice> Choices()
        {
            var options = new List<Choice>();
            FillChoices(options);
            return options;
        }
        internal void FillChoices(List<Choice> options, bool collapseEquivalentCardChoices = false, bool keepRewardOrders = false)
        {
            options.Clear();
            var s=State;var p=Current;
            if(s.phase==Phase.Finished) return;
            if(SimplifyActions && s.tasks.Count>0 && IsFlexibleGain(s.tasks[0]))
                FillResourceAllocations(options,s.tasks[0].amount);
            else if(s.tasks.Count>0)
            {
                FillTaskChoices(options,s.tasks[0],collapseEquivalentCardChoices);
                if (combineCardRewards && !keepRewardOrders) PreferFixedReward(s.tasks[0], options);
            }
            else if(s.phase==Phase.Draft)
            {
                if(s.placed) options.Add(new Choice("confirm","确定起始选择"));
                else for(int i=0;i<s.draftResources.Length;i++) if(s.draftResources[i]!=0)
                    options.Add(new Choice("draft:"+i,"组合 "+(i+1)+" · 起始资源 #"+s.draftResources[i]+" / "+Catalog.Describe(Catalog.Cards[s.draftActions[i]].rows[0]),
                        "Bga/cards/base/starting-resources/"+s.draftResources[i].ToString("00")+"-front"));
            }
            else if(s.phase==Phase.Playing)
            {
                if(!s.placed)
                {
                    foreach(var die in Ends())
                    {
                        bool left=IsLow(die);
                        foreach(var space in s.spaces)
                        {
                            int diff=Difference(die,space);
                            if (!TryPayment(Resource.Coin,Math.Max(0,-diff),out var exchange) ||
                                !CanPlace(die,space,p.Get(Resource.Coin)+exchange.Coins)) continue;
                            var choice = new Choice("place:"+die.id+":"+space.id,Catalog.ColorNames[die.color]+" "+die.value+" → "+space.name+
                                (diff==0?"":diff>0?" · 钱币 +"+diff:" · 支付 "+(-diff)+" 钱币")+(left?" · 灯笼":""),
                                "Bga/components/base/dice/"+Catalog.Colors[die.color]+"-"+die.value,space.id)
                            { bridgeEndpoint=2*die.color+(left?0:1) };
                            AddChoice(options,choice,exchange);
                        }
                    }
                }
                else
                {
                    var exchange = IsDuelFinalSettlement ? FinalExchange(p) : default;
                    string label = "确定本回合";
                    if (exchange.Seals > 0)
                        label += $" · 终局兑换 {exchange.Seals} 大名印 · {DescribeResourceGains(exchange.Food,exchange.Iron,exchange.Pearl)}";
                    options.Add(new Choice("confirm",label));
                }
            }
            else if(s.phase==Phase.RoundEnd && s.placed) options.Add(new Choice("confirm","确定轮末收益"));
            int seals=ExchangeBudget;
            if (seals > 0)
            {
                if(seals>=1) options.Add(new Choice("trade:3","1 大名印 → 1 钱币"));
                if(seals>=2) for(int i=0;i<3;i++) if(p.resources[i]<7)
                    options.Add(new Choice("trade:"+i,"2 大名印 → 1 "+Catalog.ResourceName((Resource)i)));
            }
        }

        internal int ExchangeBudget => SimplifyActions || IsDuelFinalSettlement ? 0 : Current.Get(Resource.Seal);

        bool IsDuelFinalSettlement =>
            State.players.Length == 2 && State.round == WhiteCastle.State.RoundCount && State.turn is 4 or 5 &&
            State.phase == Phase.Playing && State.placed && State.tasks.Count == 0;

        static SealExchange FinalExchange(Player player)
        {
            int coins = player.Get(Resource.Coin), seals = player.Get(Resource.Seal);
            if (seals < 2) return default;
            int first = -1, second = -1, same = -1;
            for (int resource = (int)Resource.Food; resource <= (int)Resource.Pearl; resource++)
            {
                int amount = player.resources[resource];
                int points = BasicResourcePoints(amount);
                if (BasicResourcePoints(amount+1) > points)
                {
                    if (first < 0) first = resource;
                    else { second = resource; break; }
                }
                else if (same < 0 && amount+2 <= ResourceLimit((Resource)resource) &&
                    BasicResourcePoints(amount+2) > points) same = resource;
            }

            int coinAndSealPoints = CoinAndSealPoints(coins,seals);
            if (second >= 0 && seals >= 4 && 2 + CoinAndSealPoints(coins,seals-4) > coinAndSealPoints)
                return ExchangeFor(first,second);
            if (first >= 0 && 1 + CoinAndSealPoints(coins,seals-2) > coinAndSealPoints)
                return ExchangeFor(first);
            if (same >= 0 && seals >= 4 && 1 + CoinAndSealPoints(coins,seals-4) > coinAndSealPoints)
                return ExchangeFor(same,same);
            return default;

            static SealExchange ExchangeFor(int resource, int additional = -1) => new SealExchange(
                (resource == (int)Resource.Food ? 1 : 0) + (additional == (int)Resource.Food ? 1 : 0),
                (resource == (int)Resource.Iron ? 1 : 0) + (additional == (int)Resource.Iron ? 1 : 0),
                (resource == (int)Resource.Pearl ? 1 : 0) + (additional == (int)Resource.Pearl ? 1 : 0),0);
        }

        internal static bool IsFlexibleGain(Effect task) => task.kind == "gain" && task.arg == (int)Resource.Any;

        bool TryPayment(Resource resource, int amount, out SealExchange exchange,
            Resource second = Resource.Any, int secondAmount = 0)
        {
            exchange = default;
            if (resource == second) { amount += secondAmount; secondAmount = 0; }
            int missing = amount == 0 ? 0 : Math.Max(0,amount - Current.Get(resource));
            int secondMissing = secondAmount == 0 ? 0 : Math.Max(0,secondAmount - Current.Get(second));
            if (missing == 0 && secondMissing == 0) return true;
            if (!SimplifyActions || missing > 0 && (resource > Resource.Coin || amount > ResourceLimit(resource)) ||
                secondMissing > 0 && (second > Resource.Coin || secondAmount > ResourceLimit(second))) return false;

            exchange = new SealExchange(
                (resource == Resource.Food ? missing : 0) + (second == Resource.Food ? secondMissing : 0),
                (resource == Resource.Iron ? missing : 0) + (second == Resource.Iron ? secondMissing : 0),
                (resource == Resource.Pearl ? missing : 0) + (second == Resource.Pearl ? secondMissing : 0),
                (resource == Resource.Coin ? missing : 0) + (second == Resource.Coin ? secondMissing : 0));
            int reservedSeals = resource == Resource.Seal ? amount : second == Resource.Seal ? secondAmount : 0;
            return exchange.Seals + reservedSeals <= Current.Get(Resource.Seal);
        }

        static void AddChoice(List<Choice> options, Choice choice, SealExchange exchange)
        {
            if (exchange.Seals > 0)
            {
                choice.exchange = exchange;
                choice.label += $" · 补足费用：{exchange.Seals} 大名印 → " +
                    DescribeResourceGains(exchange.Food,exchange.Iron,exchange.Pearl,exchange.Coins);
            }
            options.Add(choice);
        }

        void AddPaidChoice(List<Choice> options, string id, string label, Resource resource, int amount,
            string asset = null, int target = -1)
        {
            if (TryPayment(resource,amount,out var exchange))
                AddChoice(options,new Choice(id,label,asset,target),exchange);
        }

        static string DescribeResourceGains(int food, int iron, int pearl, int coins = 0)
        {
            var gains = new[] { food, iron, pearl, coins }.Select((units, resource) =>
                units == 0 ? null : Catalog.ResourceName((Resource)resource) + " +" + units);
            return string.Join(" · ", gains.Where(gain => gain != null));
        }

        void FillOverflowExchanges(List<Choice> options, int reward)
        {
            int seals = Current.Get(Resource.Seal);
            int overflow = RewardOverflow(Current, Resource.Seal, reward);
            if (overflow <= 0) return;

            int coins = Math.Min(overflow, Math.Min(seals, RewardRoom(Current, Resource.Coin)));
            if (coins > 0) AddExchange(new SealExchange(0,0,0,coins));
            if (seals < 2) return;

            if (RewardRoom(Current, Resource.Food) > 0) AddExchange(new SealExchange(1,0,0,0));
            if (RewardRoom(Current, Resource.Iron) > 0) AddExchange(new SealExchange(0,1,0,0));
            if (RewardRoom(Current, Resource.Pearl) > 0) AddExchange(new SealExchange(0,0,1,0));

            void AddExchange(SealExchange exchange)
            {
                var (food, iron, pearl, money) = (exchange.Food, exchange.Iron, exchange.Pearl, exchange.Coins);
                options.Add(new Choice($"trade-claim:{food}:{iron}:{pearl}:{money}",
                    $"兑换 {exchange.Seals} 大名印 · {DescribeResourceGains(food,iron,pearl,money)} · 领取 {reward} 大名印")
                    { exchange = exchange });
            }
        }

        void FillResourceAllocations(List<Choice> options, int amount)
        {
            Span<int> room = stackalloc int[3];
            for (int resource = 0; resource < room.Length; resource++)
                room[resource] = RewardRoom(Current, (Resource)resource);
            if (State.tasks.Count > 1) ReservePendingResourceGains(room,amount);

            int food = room[(int)Resource.Food], iron = room[(int)Resource.Iron], pearl = room[(int)Resource.Pearl];
            int count = Math.Min(amount, food + iron + pearl);
            if (count == 0)
            {
                options.Add(new Choice("skip", "资源已满"));
                return;
            }
            if (amount == 1)
            {
                for (int resource = 0; resource < room.Length; resource++)
                    if (room[resource] > 0)
                        options.Add(new Choice("resource:"+resource,"获得 1 "+Catalog.ResourceName((Resource)resource)));
                return;
            }

            for (int f = Math.Min(food, count); f >= Math.Max(0, count - iron - pearl); f--)
                for (int i = Math.Min(iron, count - f); i >= Math.Max(0, count - f - pearl); i--)
                {
                    int p = count - f - i;
                    options.Add(new Choice($"resources:{f}:{i}:{p}", DescribeResourceGains(f, i, p)));
                }
        }

        void ReservePendingResourceGains(Span<int> room, int amount)
        {
            Span<int> fixedGains = stackalloc int[3];
            Span<int> nextGains = stackalloc int[3];
            fixedGains.Clear();
            int flexible = amount;
            for (int index = 1; index < State.tasks.Count; index++)
            {
                fixedGains.CopyTo(nextGains);
                int nextFlexible = flexible;
                if (!CountRewardOnlyTask(State.tasks[index],nextGains,ref nextFlexible)) break;
                nextGains.CopyTo(fixedGains);
                flexible = nextFlexible;
            }

            int totalRoom = 0;
            for (int resource = 0; resource < room.Length; resource++)
            {
                if (fixedGains[resource] > room[resource]) return;
                totalRoom += room[resource] - fixedGains[resource];
            }
            if (totalRoom < flexible) return;
            for (int resource = 0; resource < room.Length; resource++)
                room[resource] -= fixedGains[resource];
        }

        bool CountRewardOnlyTask(Effect task, Span<int> fixedGains, ref int flexible)
        {
            foreach (var reward in ExpandRewards(task))
            {
                if (reward.kind == "gain" && reward.amount >= 0)
                {
                    if (reward.arg <= (int)Resource.Pearl) fixedGains[reward.arg] += reward.amount;
                    else if (reward.arg == (int)Resource.Any) flexible += reward.amount;
                    continue;
                }
                if (reward.kind == "yard-reward" || reward.kind == "claim-favor")
                {
                    var next = reward.kind == "yard-reward" ? Catalog.Yard(State.yards[reward.arg]) :
                        Catalog.Favors(State.daimyo)[reward.amount];
                    if (!CountRewardOnlyTask(next,fixedGains,ref flexible)) return false;
                    continue;
                }
                // Paid actions or uncertain rewards may change the available inventory space.
                if (reward.kind is not ("sequence" or "order" or "card-actions" or "card-row" or "round-gardens"))
                    return false;
                foreach (var child in reward.children)
                    if (!CountRewardOnlyTask(child,fixedGains,ref flexible)) return false;
            }
            return true;
        }

        internal void FillTaskChoices(List<Choice> options,Effect task,bool collapseEquivalentCardChoices = false)
        {
            options.Clear();
            var p=Current;var s=State;
            Action<string,string,string,int> add=(id,label,asset,target)=>options.Add(new Choice(id,label,asset,target));
            switch(task.kind)
            {
                case "card-actions":
                    foreach(var row in task.children)
                    {
                        var effect=row.children[0];
                        if (TryActionPayment(effect,out var exchange))
                            AddChoice(options,new Choice("card-row:"+row.amount,Catalog.Describe(effect),
                                Catalog.Cards[task.amount].Asset,task.arg),exchange);
                    }
                    if(options.Count==0 || (task.children.Count==1 && task.children[0].children[0].kind=="pay"))
                        add("skip","放弃这项行动",null,-1);
                    return;
                case "principal-choice":
                    options.Add(new Choice("principal:courtier","家臣行动"));
                    options.Add(new Choice(task.amount==0?"principal:gardener":"principal:warrior",task.amount==0?"园丁行动":"武士行动"));
                    break;
                case "gain":
                    if(task.arg==(int)Resource.Seal)
                    {
                        if (SimplifyActions) FillOverflowExchanges(options,task.amount);
                        if (!options.Exists(choice => choice.exchange.Coins > 0))
                            add("claim-seals","领取 "+task.amount+" 大名印",null,-1);
                        return;
                    }
                    for(int i=0;i<3;i++) if(p.resources[i]<7) add("resource:"+i,"获得 1 "+Catalog.ResourceName((Resource)i),null,-1);
                    if(options.Count==0) add("skip","资源已满",null,-1);
                    return;
                case "order":
                    for(int i=0;i<task.children.Count;i++)
                    {
                        var child=task.children[i];
                        if(CastleTileEffect(child)!=null)
                        {
                            if(!AddTileChoices(options,child,"effect-tile:"+i,collapseEquivalentCardChoices))
                                add("skip-effect:"+i,"放弃 "+Catalog.Describe(child),null,-1);
                        }
                        else if (child.kind == "pay")
                        {
                            if (TryActionPayment(child,out var exchange))
                                AddChoice(options,new Choice("pay-effect:"+i,Catalog.Describe(child)),exchange);
                            add("skip-effect:" + i, "放弃 " + Catalog.Describe(child.children[0]), null, -1);
                        }
                        else if(IsDomainBonus(child) && !HasAvailableDomainBonus)
                            add("skip-effect:"+i,"放弃 "+Catalog.Describe(child),null,-1);
                        else add("effect:"+i,Catalog.Describe(child),null,-1);
                    }
                    return;
                case "round-gardens":
                    for (int i = 0; i < task.children.Count; i++)
                    {
                        int location = task.children[i].arg;
                        int cardId = s.gardens[location];
                        var reward = Catalog.Garden(cardId);
                        if (reward.kind == "pay" && CastleTileEffect(reward) == null)
                        {
                            if (TryActionPayment(reward,out var exchange))
                                AddChoice(options,new Choice("pay-effect:"+i,Catalog.Describe(reward)),exchange);
                            add("skip-effect:"+i, "放弃 "+Catalog.Describe(reward.children[0]), null, -1);
                        }
                        else add("round-garden:"+location, Catalog.Describe(reward), Catalog.GardenAsset(cardId), location);
                    }
                    return;
                case "reveal-room":
                    add("reveal-room","翻开补充房间牌",null,task.arg);
                    return;
                case "pay":
                    if(CastleTileEffect(task)!=null) AddTileChoices(options,task,"tile",collapseEquivalentCardChoices);
                    else if(TryActionPayment(task,out var payment))
                        AddChoice(options,new Choice("pay",Catalog.Describe(task)),payment);
                    break;
                case "influence":
                    int price=InfluenceCrossingCost(p.Get(Resource.Influence));
                    if(p.Get(Resource.Seal)>=price) add("cross","支付 "+price+" 大名印，"+Catalog.CrossCheckpoint,null,-1);
                    add("stop","停在检查点，放弃剩余步数",null,-1);return;
                case "gardener":
                    if(p.gardeners.Contains(-1)) for(int i=0;i<6;i++) if(!p.gardeners.Contains(i))
                    {
                        int gardenCard = s.gardens[i], cost = Catalog.GardenCost[gardenCard-1];
                        AddPaidChoice(options,"garden:"+i,"花园 "+(i+1)+" · 支付 "+cost+" 粮食 · "+
                            Catalog.Describe(Catalog.Garden(gardenCard)),Resource.Food,cost,Catalog.GardenAsset(gardenCard),i);
                    }
                    break;
                case "warrior":
                    if(p.warriors.Contains(-1)) for(int tile=0;tile<s.yards.Length;tile++)
                    {
                        int yard=Math.Min(tile,2),cost=YardCost(yard);
                        AddPaidChoice(options,"yard:"+tile,"训练场 "+(yard+1)+" · 支付 "+cost+" 铁"+
                            (yard==2?" · 双倍终局乘数 · "+Catalog.Describe(Catalog.Yard(s.yards[tile])):""),
                            Resource.Iron,cost,target:yard);
                    }
                    break;
                case "yard-reward":
                    add("yard:"+task.arg,"训练场收益 · "+Catalog.Describe(Catalog.Yard(s.yards[task.arg])),null,2);
                    return;
                case "audience": case "climb": case "courtier":
                    if(task.kind!="climb" && (task.arg&AudienceCompleted)==0 && p.courtiers.Contains(-1))
                        AddPaidChoice(options,"audience","支付 2 钱币 · 家臣进入城门",Resource.Coin,2,target:0);
                    int audienceChoices = options.Count;
                    bool fromGateOnly = SimplifiesCourtierActions && IsGateOnlyPromotion(task);
                    int representedFloors = 0;
                    if(task.kind!="audience" && (task.arg&ClimbCompleted)==0)
                    for(int piece=0;piece<5;piece++)
                    {
                        if(p.courtiers[piece]<0 || p.courtiers[piece]==6) continue;
                        if(fromGateOnly && p.courtiers[piece]!=0) continue;
                        int floor=Floor(p.courtiers[piece]);
                        bool collapseFloor = CollapsesEquivalentCourtierChoices;
                        if (collapseFloor)
                        {
                            // Use the first eligible piece so its move ID also works in the live game.
                            int floorBit = 1 << floor;
                            if ((representedFloors & floorBit) != 0) continue;
                            representedFloors |= floorBit;
                        }
                        for(int levels=1;levels<=2;levels++)
                        {
                            int cost = levels==1 ? 2 : 5;
                            if (floor+levels>3 || !TryPayment(Resource.Pearl,cost,out var exchange)) continue;
                            for(int room=1;room<=6;room++) if(Floor(room)==floor+levels)
                            {
                                if (room != 6 && s.rooms[room-1] == 0) continue;
                                string id = "climb:"+piece+":"+room;
                                string courtier = collapseFloor
                                    ? floor switch { 0 => "城门家臣", 1 => "一层家臣", _ => "二层家臣" }
                                    : "家臣 "+(piece+1);
                                string label = courtier+" → "+RoomName(room)+" · 支付 "+cost+" 珍珠";
                                if (room != 6 || s.favorOwners.All(owner => owner >= 0))
                                    AddChoice(options,new Choice(id,label,target:room),exchange);
                                else
                                {
                                    var rewards = Catalog.Favors(s.daimyo);
                                    for (int slot = 0; slot < rewards.Length; slot++)
                                        if (s.favorOwners[slot] < 0)
                                            AddChoice(options,new Choice(id+":"+slot,label+" · "+Catalog.Describe(rewards[slot]),
                                                Catalog.DaimyoAsset(s.daimyo),room),exchange);
                                }
                            }
                        }
                    }
                    if (audienceChoices > 0 && options.Count > audienceChoices && PrefersCourtierClimb(task))
                    {
                        options.RemoveAt(0);
                        add("skip:climb","跳过晋升",null,-1);
                        return;
                    }
                    break;
                case "domain": case "tile-color": // The old name for the three-color Personal Domain icon.
                    for(int c=0;c<3;c++)
                        if (CanUseDomainBonus(c))
                            add("domain:"+c,Catalog.ColorNames[c]+"色领地 · "+Catalog.Describe(DomainReward(c)),null,8+s.active*3+c);
                    break;
                case "light":
                    var card=Catalog.Cards[task.arg>0?task.arg:p.actionCard];
                    for(int r=0;r<card.rows.Length;r++) if(r!=card.darkRow) add("light:"+r,Catalog.Describe(card.rows[r]),card.Asset,-1);
                    return;
                case "favor":
                    var favors=Catalog.Favors(s.daimyo);
                    for(int i=0;i<3;i++) if(s.favorOwners[i]<0) add("favor:"+i,"大名恩惠 "+(i+1)+" · "+Catalog.Describe(favors[i]),Catalog.DaimyoAsset(s.daimyo),i);
                    return;
                default:
                    if(CastleTileEffect(task)!=null) AddTileChoices(options,task,"tile",collapseEquivalentCardChoices);
                    break;
            }
            options.Add(new Choice("skip","放弃这项行动"));
        }
        static Effect CastleTileEffect(Effect effect)
        {
            var selection = effect.kind == "pay" ? effect.children[0] : effect;
            return selection.kind.StartsWith("tile-") && selection.kind != "tile-color" ? selection : null;
        }
        static bool IsDomainBonus(Effect effect) => effect.kind == "domain" || effect.kind == "tile-color";
        internal bool TileRowMatches(string kind, int room, int row, int darkRow)
        {
            if (kind == "tile-light") return row != darkRow;
            if (kind == "tile-any") return true;
            int firstTile = room < 3 ? room * 3 : 9 + (room - 3) * 2;
            return kind == "tile-" + Catalog.Colors[State.roomColors[firstTile + row]];
        }
        bool AddTileChoices(List<Choice> options, Effect source, string command, bool collapseEquivalentCardChoices)
        {
            if (source.kind == "pay" && !TryPayment((Resource)source.arg,source.amount,out _)) return false;
            int initialCount = options.Count;
            string kind = CastleTileEffect(source).kind;
            // This list is local to one source reward, so separate rewards can still be taken in either order.
            var effects = collapseEquivalentCardChoices ? new List<Effect>() : null;
            for (int room = 0; room < State.rooms.Length; room++)
            {
                if (State.rooms[room] == 0) continue;
                var card = Catalog.Cards[State.rooms[room]];
                for (int row = 0; row < card.rows.Length; row++)
                {
                    var effect = card.rows[row];
                    if (!TileRowMatches(kind,room,row,card.darkRow)) continue;
                    if (!TryActionPayment(effect,out var exchange,source)) continue;
                    if (!KeepCardEffect(effects,effect)) continue;
                    AddChoice(options,new Choice(command + ":" + room + ":" + row,
                        "房间 " + (room + 1) + " · " + Catalog.Describe(effect), card.Asset, room),exchange);
                }
            }
            return options.Count > initialCount;
        }

        static bool KeepCardEffect(List<Effect> effects, Effect effect)
        {
            if (effects == null) return true;
            foreach (var existing in effects)
                if (SameEffect(existing,effect)) return false;
            effects.Add(effect);
            return true;
        }

        static bool SameEffect(Effect left, Effect right)
        {
            if (ReferenceEquals(left,right)) return true;
            if (left.kind != right.kind || left.amount != right.amount || left.arg != right.arg ||
                left.children.Count != right.children.Count) return false;
            for (int i = 0; i < left.children.Count; i++)
                if (!SameEffect(left.children[i],right.children[i])) return false;
            return true;
        }
        public IReadOnlyList<(int player, Resource resource, int amount)> Apply(string id)
        {
            var choice = Choices().FirstOrDefault(x=>x.id==id);
            if(choice==null) throw new InvalidOperationException("非法行动："+id);
            // Roll back every failed command, including compound actions.
            var before=State.Copy();
            resourceChanges = new List<(int, Resource, int)>();
            try { State.last=choice.label; Execute(id); Pump(); Validate(State); return resourceChanges; }
            catch { State=before;throw; }
            finally { resourceChanges = null; }
        }
        internal void ApplySimulation(string id, bool stopAtChance)
        {
            Execute(id);
            Pump(stopAtChance);
        }

        internal void NormalizePendingCardRewards()
        {
            if (combineCardRewards && State.tasks.Count > 0 && State.tasks[0].kind == "card-actions")
                Pump(stopAtChance:true);
        }

        internal bool PendingChance => State.tasks.Count > 0 ? State.tasks[0].kind == "refill-room" :
            State.phase == Phase.RoundEnd && !State.placed && State.roundGardeners.Count == 0;

        internal List<int> PendingRefillPool => State.tasks.Count > 0 && State.tasks[0].kind == "refill-room" ?
            (State.tasks[0].arg < 3 ? State.stewardDeck : State.diplomatDeck) : null;

        internal void ResolvePublicRefill(int index)
        {
            var pool = PendingRefillPool;
            if (pool == null) throw new InvalidOperationException("No pending room refill.");
            State.rooms[State.tasks[0].arg] = pool[index];
            pool.RemoveAt(index);
            State.tasks.RemoveAt(0);
            Pump(true);
        }

        internal void RollPublicRound(Random random)
        {
            if (!PendingChance || State.tasks.Count != 0)
                throw new InvalidOperationException("No pending public roll.");
            int perColor = State.players.Length+1;
            State.upcomingDice.Clear();
            for (int color = 0; color < 3; color++)
            {
                int first = State.upcomingDice.Count;
                for (int i = 0; i < perColor; i++) State.upcomingDice.Add(random.Next(1,7));
                // Die IDs only break ties between equal faces. Assign canonical
                // IDs so all permutations of each bridge share one public state.
                State.upcomingDice.Sort(first,perColor,Comparer<int>.Default);
            }
            NextGardener();
            Pump(true);
        }

        internal void RollPublicRound(ReadOnlySpan<int> dice)
        {
            if (!PendingChance || State.tasks.Count != 0)
                throw new InvalidOperationException("No pending public roll.");
            int perColor = State.players.Length + 1;
            if (dice.Length != 3 * perColor) throw new ArgumentException("Invalid public dice count.", nameof(dice));
            foreach (int face in dice)
                if (face is < 1 or > 6) throw new ArgumentException("Invalid public die face.", nameof(dice));

            State.upcomingDice.Clear();
            foreach (int face in dice) State.upcomingDice.Add(face);
            for (int color = 0; color < 3; color++)
                State.upcomingDice.Sort(color * perColor, perColor, Comparer<int>.Default);
            NextGardener();
            Pump(true);
        }

        internal void ResolveSimulationChance()
        {
            if (!PendingChance) throw new InvalidOperationException("No pending chance event.");
            if (State.tasks.Count == 0) NextGardener();
            else
            {
                RefillRoom(State.tasks[0].arg);
                State.tasks.RemoveAt(0);
            }
            Pump(true);
        }

        void RefillRoom(int room) =>
            State.rooms[room] = Draw(room < 3 ? State.stewardDeck : State.diplomatDeck);

        void Execute(string id)
        {
            var s=State;var p=Current;var a=id.Split(':');
            if(a[0]=="trade") { int r=int.Parse(a[1]);Spend(Resource.Seal,r==3?1:2);Gain((Resource)r,1);return; }
            if(a[0]=="draft")
            {
                int i=int.Parse(a[1]);int resource=s.draftResources[i];
                p.startingResource=resource;p.actionCard=s.draftActions[i];
                p.lantern.AddRange(Catalog.StartingLantern(resource));
                s.draftResources[i]=0;s.placed=true;Push(Catalog.Starting(resource));return;
            }
            if(a[0]=="place")
            {
                var die=s.bridge.First(x=>x.id==int.Parse(a[1]));var space=s.spaces.First(x=>x.id==int.Parse(a[2]));
                bool low=IsLow(die);
                int diff = Difference(die,space);
                if (diff < 0) PayResource(Resource.Coin,-diff);
                else Gain(Resource.Coin,diff);
                var previousBridge=s.bridge.ToArray();
                s.bridge.Remove(die);s.UpdateBridgeSide(previousBridge,die.color);
                space.dice.Add(die);s.placed=true;
                var effects=new List<Effect>();if(low) effects.Add(Catalog.Do("lantern"));
                if(space.id<5)
                {
                    var card=Catalog.Cards[s.rooms[space.id]];var matches=new List<Effect>();
                    for(int row=0;row<card.rows.Length;row++)
                    {
                        int tile=space.id<3?space.id*3:9+(space.id-3)*2;
                        if(s.roomColors[tile+row]==die.color) matches.Add(new Effect("card-row",row,card.id,card.rows[row].Copy()));
                    }
                    effects.Add(new Effect("card-actions",card.id,space.id,matches.ToArray()));
                }
                else if(space.id==5) effects.Add(new Effect("principal-choice",0));
                else if(space.id==6) effects.Add(new Effect("principal-choice",1));
                else if(space.id==7) effects.Add(Catalog.Do("well"));
                else effects.Add(DomainReward(die.color));
                PushSequence(effects);return;
            }
            if(id=="confirm")
            {
                if(s.phase==Phase.Draft)
                {
                    s.draftIndex++;s.placed=false;
                    if(s.draftIndex==s.players.Length) {s.phase=Phase.Playing;s.active=s.order[0];}
                    else s.active=s.order[s.players.Length-1-s.draftIndex];
                }
                else if(s.phase==Phase.RoundEnd) s.placed=false;
                else EndTurn();
                return;
            }
            var task=s.tasks[0];s.tasks.RemoveAt(0);
            if(id=="skip" || id=="stop") return;
            if(id=="skip:climb") { ContinueCourtierAction(task, ClimbCompleted);return; }
            switch(a[0])
            {
                case "card-row":
                    var row=task.children.Single(e=>e.amount==int.Parse(a[1]));task.children.Remove(row);
                    if(task.children.Count>0) Push(task);
                    var action=row.children[0];
                    if(action.kind=="pay") PayForAction(action);
                    else Push(action);
                    break;
                case "resource": Gain((Resource)int.Parse(a[1]),1);if(task.amount>1) Push(new Effect("gain",task.amount-1,(int)Resource.Any));break;
                case "resources":
                    for (int resource = 0; resource < 3; resource++)
                    {
                        int amount = int.Parse(a[resource+1]);
                        if (amount > 0) Gain((Resource)resource,amount);
                    }
                    break;
                case "trade-claim":
                    ApplyExchange(new SealExchange(int.Parse(a[1]),int.Parse(a[2]),int.Parse(a[3]),int.Parse(a[4])));
                    goto case "claim-seals";
                case "claim-seals": Gain(Resource.Seal,task.amount);break;
                case "effect": case "pay-effect":
                    int index=int.Parse(a[1]);var chosen=task.children[index];task.children.RemoveAt(index);
                    if (task.children.Count > 0) Push(task);
                    if (a[0] == "pay-effect")
                        PayForAction(task.kind=="round-gardens"?Catalog.Garden(s.gardens[chosen.arg]):chosen);
                    else Push(chosen);
                    break;
                case "skip-effect":
                    task.children.RemoveAt(int.Parse(a[1]));
                    if(task.children.Count>0) Push(task);
                    break;
                case "reveal-room":
                    Push(new Effect("refill-room",1,task.arg));
                    break;
                case "round-garden":
                    var gardenReward = task.children.Single(garden => garden.arg == int.Parse(a[1]));
                    task.children.Remove(gardenReward);
                    if (task.children.Count > 0) Push(task);
                    Push(gardenReward);
                    break;
                case "pay": PayForAction(task);break;
                case "cross":
                    Spend(Resource.Seal,InfluenceCrossingCost(p.Get(Resource.Influence)));
                    Gain(Resource.Influence,1);if(task.amount>1) Push(new Effect("influence",task.amount-1));break;
                case "garden":
                    int garden=int.Parse(a[1]);PayResource(Resource.Food,Catalog.GardenCost[s.gardens[garden]-1]);
                    p.gardeners[Array.IndexOf(p.gardeners,-1)]=garden;
                    // Placement grants an activation even on a bridge with no dice left.
                    Push(Catalog.Garden(s.gardens[garden]));
                    break;
                case "yard":
                    int tile=int.Parse(a[1]);
                    if(task.kind=="warrior")
                    {
                        int yard=Math.Min(tile,2);
                        PayResource(Resource.Iron,YardCost(yard));
                        p.warriors[Array.IndexOf(p.warriors,-1)]=yard;
                        if(yard==2) Push(new Effect("yard-reward",1,tile==2?3:2));
                    }
                    Push(Catalog.Yard(s.yards[tile]));
                    break;
                case "audience":
                    // Existing courtiers could already climb before the audience. Keep both distances for the new one.
                    bool fromGateOnly = SimplifiesCourtierActions && task.kind == "courtier" && task.arg == 0 &&
                        !p.courtiers.Contains(0);
                    PayResource(Resource.Coin,2);p.courtiers[Array.IndexOf(p.courtiers,-1)]=0;
                    ContinueCourtierAction(task, AudienceCompleted, fromGateOnly);
                    break;
                case "climb":
                    int piece=int.Parse(a[1]),room=int.Parse(a[2]);int levels=Floor(room)-Floor(p.courtiers[piece]);
                    PayResource(Resource.Pearl,levels==1?2:5);p.courtiers[piece]=room;
                    ContinueCourtierAction(task, ClimbCompleted);
                    if(room==6)
                    {
                        s.daimyoArrivals.Add(s.active * 5 + piece);
                        if (a.Length == 4) Push(new Effect("claim-favor",int.Parse(a[3]),piece));
                        Push(Catalog.Do("lantern"));
                    }
                    else
                    {
                        var deck=room<=3?s.stewardDeck:s.diplomatDeck;
                        int lightCard=s.rooms[room-1];
                        if(deck.Count>0)
                        {
                            var old=Catalog.Cards[p.actionCard];p.lantern.Add(old.back.Copy());p.lanternCards.Add(old.id);
                            p.actionCard=lightCard;s.rooms[room-1]=0;
                            Push(new Effect("refill-room",1,room-1));
                            lightCard=0;
                        }
                        Push(new Effect("light",1,lightCard));
                    }
                    break;
                case "domain":
                    int column = int.Parse(a[1]);
                    s.domainBonusMask |= 1 << column;
                    Push(DomainReward(column));break;
                case "light": Push(Catalog.Cards[task.arg>0?task.arg:p.actionCard].rows[int.Parse(a[1])]);break;
                case "favor":
                    int favor=int.Parse(a[1]);
                    var occupied = s.DaimyoFavorCourtiers();
                    int courtier = s.DaimyoCourtiers().Where(id => id / 5 == s.active && !occupied.Contains(id)).DefaultIfEmpty(-1).Last();
                    ClaimFavor(favor,courtier < 0 ? -1 : courtier % 5);
                    break;
                case "effect-tile":
                    int selectedIndex = int.Parse(a[1]);
                    var source = task.children[selectedIndex];
                    task.children.RemoveAt(selectedIndex);
                    if(task.children.Count>0) Push(task);
                    SelectTileRow(source, int.Parse(a[2]), int.Parse(a[3]));
                    break;
                case "tile":
                    SelectTileRow(task, int.Parse(a[1]), int.Parse(a[2]));
                    break;
                case "principal": Push(Catalog.Do(a[1]));break;
                default: throw new InvalidOperationException(id);
            }
        }
        bool PrefersCourtierClimb(Effect task) => SimplifiesCourtierActions && task.kind == "courtier" && task.arg == 0 &&
            Current.courtiers.Contains(0);

        internal static bool IsGateOnlyPromotion(Effect task) => task.kind == "courtier" && (task.arg & FromGateOnly) != 0;

        void ContinueCourtierAction(Effect task, int completedStep, bool fromGateOnly = false)
        {
            const int allSteps = AudienceCompleted | ClimbCompleted;
            int completed = (task.arg | completedStep) & allSteps;
            if (task.kind == "courtier" && completed != allSteps)
                Push(new Effect("courtier", 1, completed | (fromGateOnly ? FromGateOnly : 0)));
        }
        void ClaimFavor(int slot, int piece)
        {
            State.favorOwners[slot]=State.active;
            State.favorPieces[slot]=piece;
            Push(Catalog.Favors(State.daimyo)[slot]);
        }
        void PayForAction(Effect payment)
        {
            PayResource((Resource)payment.arg,payment.amount);
            Push(payment.children[0]);
        }

        bool TryActionPayment(Effect effect, out SealExchange exchange, Effect source = null)
        {
            exchange = default;
            bool paid = effect.kind == "pay";
            if (paid && IsDomainBonus(effect.children[0]) && !HasAvailableDomainBonus) return false;
            return TryPayment(paid ? (Resource)effect.arg : Resource.Any,paid ? effect.amount : 0,out exchange,
                source?.kind == "pay" ? (Resource)source.arg : Resource.Any,source?.kind == "pay" ? source.amount : 0);
        }

        void PayResource(Resource resource, int amount)
        {
            if (SimplifyActions && Current.Get(resource) < amount)
            {
                if (!TryPayment(resource,amount,out var exchange)) throw new InvalidOperationException("无法支付费用");
                ApplyExchange(exchange);
            }
            Spend(resource,amount);
        }

        void ApplyExchange(SealExchange exchange)
        {
            if (exchange.Seals == 0) return;
            Spend(Resource.Seal,exchange.Seals);
            if (exchange.Food > 0) Gain(Resource.Food,exchange.Food);
            if (exchange.Iron > 0) Gain(Resource.Iron,exchange.Iron);
            if (exchange.Pearl > 0) Gain(Resource.Pearl,exchange.Pearl);
            if (exchange.Coins > 0) Gain(Resource.Coin,exchange.Coins);
        }

        void SelectTileRow(Effect source, int room, int row)
        {
            var effect = Catalog.Cards[State.rooms[room]].rows[row];
            if (SimplifyActions)
            {
                if (!TryActionPayment(effect,out var exchange,source)) throw new InvalidOperationException("无法支付费用");
                ApplyExchange(exchange);
            }
            if (source.kind == "pay") Spend((Resource)source.arg,source.amount);
            if (effect.kind == "pay") PayForAction(effect);
            else Push(effect);
        }
        public static int Floor(int room) { return room<=0?0:room<=3?1:room<=5?2:3; }
        public static string RoomName(int room) { return room==0?"城门":room==6?"大名房间":room<=3?"一层房间 "+room:"二层房间 "+(room-3); }
        public static int YardCost(int yard) { return yard==0?1:yard==1?3:5; }
        public static int InfluenceCrossingCost(int position) { return position==5?1:position==10?2:position==14?3:0; }
        internal Resource WellTileResource(int slot) => WellTileResources[State.well[slot]];
        Effect WellTile(int slot) => Catalog.Gain(WellTileResource(slot));
        Effect DomainReward(int color)
        {
            var player = Current;
            var members = color == 0 ? player.courtiers : color == 1 ? player.gardeners : player.warriors;
            int deployed = members.Count(location => location >= 0);
            var resource = Catalog.Gain(color == 0 ? Resource.Food : color == 1 ? Resource.Iron : Resource.Pearl);
            var third = color == 0 ? Catalog.Gain(Resource.Coin, 2) : color == 1 ? Catalog.Do("lantern") : Catalog.Gain(Resource.Seal);
            var fifth = color == 0 ? Catalog.Gain(Resource.Seal) : color == 1 ? Catalog.Gain(Resource.Coin, 2) : Catalog.Do("lantern");
            // The resource outside the reserve is always visible. Members uncover the five slots from left to right.
            var rewards = new List<Effect> { resource };
            rewards.AddRange(new[] { resource, resource, third, resource, fifth }.Take(deployed));
            return new Effect("sequence", 1, 0, Catalog.All(rewards.ToArray()), DomainCardRow(player,color));
        }
        internal static Effect DomainCardRow(Player player, int color)
        {
            var card=Catalog.Cards[player.actionCard];
            int row=card.rows.Length==1?0:card.rows.Length==3?color:
                card.id<=208?(color==0?0:1):(color<2?0:1);
            return card.rows[row];
        }
        void Gain(Resource resource, int amount) => ChangeResource(resource, amount);
        void Spend(Resource resource, int amount) => ChangeResource(resource, -amount);

        internal static int ResourceLimit(Resource resource) =>
            resource <= Resource.Pearl ? 7 : resource == Resource.Seal ? SealLimit :
            resource == Resource.Influence ? LastInfluenceSpace : int.MaxValue;

        internal static int RewardRoom(Player player, Resource resource) =>
            ResourceLimit(resource) - player.Get(resource);

        internal static int RewardOverflow(Player player, Resource resource, int amount) =>
            Math.Max(0, amount - RewardRoom(player, resource));

        internal static int PendingSealOverflow(Player player, Effect task) =>
            task?.kind == "gain" && task.arg == (int)Resource.Seal
                ? RewardOverflow(player, Resource.Seal, task.amount) : 0;

        // Only overflowing seals offer an exchange. Other fixed gains settle up to their limit.
        bool TryCollectFixedGain(Resource resource, int amount)
        {
            if (resource == Resource.Seal && RewardOverflow(Current, resource, amount) > 0) return false;
            Gain(resource, amount);
            return true;
        }

        void ChangeResource(Resource r,int amount)
        {
            int previous = Current.Get(r);
            int value = Math.Min(ResourceLimit(r), previous + amount);
            Current.resources[(int)r] = value;
            if (r <= Resource.Point && value != previous)
                resourceChanges?.Add((State.active, r, value - previous));
            if(r==Resource.Influence && amount>0) Current.influenceStamp=++State.stamp;
        }
        void Push(Effect effect) { State.tasks.Insert(0,effect.Copy()); }
        void PushSequence(IEnumerable<Effect> effects) { foreach(var e in effects.Reverse()) Push(e); }
        IEnumerable<Effect> ExpandRewards(Effect effect)
        {
            switch (effect.kind)
            {
                case "all": return effect.children.SelectMany(ExpandRewards);
                case "garden-repeat": return ExpandRewards(Catalog.Garden(State.gardens[effect.arg]));
                case "lantern": return Current.lantern.SelectMany(ExpandRewards);
                case "well": return new[] { Catalog.Gain(Resource.Seal), WellTile(0), WellTile(1) };
                default: return new[] { effect };
            }
        }
        void SettleRewardGroup(Effect group)
        {
            var choices = new List<Effect>();
            int seals = 0, influence = 0, resourcesToChoose = 0;
            foreach (var reward in group.children.SelectMany(ExpandRewards))
            {
                if (reward.kind != "gain")
                    choices.Add(reward);
                else if (reward.arg == (int)Resource.Any)
                    resourcesToChoose += reward.amount;
                else if (reward.arg == (int)Resource.Seal)
                    seals += reward.amount;
                else if (reward.arg == (int)Resource.Influence)
                    influence += reward.amount;
                else
                    TryCollectFixedGain((Resource)reward.arg, reward.amount);
            }
            if (resourcesToChoose > 0) choices.Add(Catalog.Gain(Resource.Any, resourcesToChoose));
            if (choices.Count == 1) Push(choices[0]);
            else if (choices.Count > 1) Push(new Effect("order", 1, 0, choices.ToArray()));
            // Aggregate seals before checking capacity. A paid crossing can make room for the pending gain.
            if (seals > 0 && !TryCollectFixedGain(Resource.Seal, seals)) Push(Catalog.Gain(Resource.Seal, seals));
            if (influence > 0) Push(Catalog.Gain(Resource.Influence, influence));
        }

        // Leave the chosen action intact so the normal payment, reward and replay paths are shared.
        void PreferFixedReward(Effect task, List<Choice> options)
        {
            if (task.kind == "card-actions" && task.children.Count == 2 && options.Count == 2)
            {
                // Both rows are legal and appear in card order. Two combinable gains already settled in Pump.
                if (FixedRewardFits(task.children[0].children[0])) options.RemoveAt(1);
                else if (FixedRewardFits(task.children[1].children[0])) options.RemoveAt(0);
            }
            else if (task.kind == "warrior")
            {
                int first = options.FindIndex(choice => choice.id == "yard:2");
                if (first < 0) return;
                int second = options.FindIndex(choice => choice.id == "yard:3");
                if (second < 0) return;
                var left = Catalog.Yard(State.yards[2]);
                var right = Catalog.Yard(State.yards[3]);
                var payment = options[first].exchange;
                if (FixedRewardFits(left, YardCost(2), payment, IsDomainBonus(right))) options.RemoveAt(second);
                else if (FixedRewardFits(right, YardCost(2), payment, IsDomainBonus(left))) options.RemoveAt(first);
            }
        }

        bool FixedRewardFits(Effect effect, int ironCost = 0, SealExchange payment = default, bool uncappedOnly = false)
        {
            Span<int> gains = stackalloc int[(int)Resource.Any];
            gains.Clear();
            // The five-iron payment can free both iron and seal capacity before a well or seal reward.
            gains[(int)Resource.Iron] = payment.Iron - ironCost;
            gains[(int)Resource.Seal] = -payment.Seals;
            foreach (var reward in ExpandRewards(effect))
            {
                if (reward.kind != "gain" || reward.arg == (int)Resource.Any || reward.amount < 0) return false;
                // A personal domain can change the available capacity. Only coins and points are uncapped.
                if (uncappedOnly && ResourceLimit((Resource)reward.arg) != int.MaxValue) return false;
                gains[reward.arg] += reward.amount;
            }
            return RewardsFit(gains);
        }

        bool RewardsFit(ReadOnlySpan<int> gains, int flexible = 0, bool legacyCappedGains = false)
        {
            int remaining = 0;
            for (int index = 0; index < gains.Length; index++)
            {
                // Old trees settled two gain-only rows even when basic resources or influence were capped.
                if (legacyCappedGains && flexible == 0 && index != (int)Resource.Seal) continue;
                var resource = (Resource)index;
                if (RewardOverflow(Current, resource, gains[index]) > 0) return false;
                if (resource <= Resource.Pearl) remaining += RewardRoom(Current, resource) - gains[index];
            }
            int start = Current.Get(Resource.Influence);
            for (int position = start; position < Math.Min(start + gains[(int)Resource.Influence], LastInfluenceSpace); position++)
                if (InfluenceCrossingCost(position) > 0) return false;
            return remaining >= flexible;
        }

        bool TryCombineCardRewards(Effect actions)
        {
            if (!combineCardRewards || ReadCombinableCardRewards(actions, out _) is not { } rewards) return false;
            State.tasks.RemoveAt(0);
            SettleRewardGroup(Catalog.All(rewards.ToArray()));
            return true;
        }

        internal bool TryGetCombinedCardRewardAllocations(out (int First, int Second) flexible)
        {
            flexible = default;
            return State.tasks.Count > 0 && State.tasks[0].kind == "card-actions" &&
                ReadCombinableCardRewards(State.tasks[0], out flexible) != null;
        }

        List<Effect> ReadCombinableCardRewards(Effect actions, out (int First, int Second) flexible)
        {
            flexible = default;
            if (actions.children.Count != 2) return null;
            var rewards = new List<Effect>();
            Span<int> gains = stackalloc int[(int)Resource.Any];
            gains.Clear();
            for (int row = 0; row < actions.children.Count; row++)
            {
                int flexibleInRow = 0;
                foreach (var reward in ExpandRewards(actions.children[row].children[0]))
                {
                    if (reward.kind != "gain" || reward.amount < 0) return null;
                    rewards.Add(reward);
                    if (reward.arg == (int)Resource.Any) flexibleInRow += reward.amount;
                    else gains[reward.arg] += reward.amount;
                }
                if (row == 0) flexible.First = flexibleInRow;
                else flexible.Second = flexibleInRow;
            }
            return RewardsFit(gains, flexible.First + flexible.Second, LegacyCappedCardGains) ? rewards : null;
        }

        void Pump(bool stopAtChance = false)
        {
            // Fixed rewards settle immediately. Pause for resource choices, seal overflow, or a paid crossing.
            for(int guard=0;guard<512;guard++)
            {
                if (stopAtChance && PendingChance) return;
                if(State.tasks.Count==0)
                {
                    if(State.phase==Phase.RoundEnd && !State.placed) { NextGardener();continue; }
                    return;
                }
                var task=State.tasks[0];bool forced=true;
                switch(task.kind)
                {
                    case "gain":
                        if(task.arg==(int)Resource.Any) forced=false;
                        else if(task.arg==(int)Resource.Influence) { State.tasks[0]=new Effect("influence",task.amount);continue; }
                        else forced = TryCollectFixedGain((Resource)task.arg, task.amount);
                        break;
                    case "influence":
                        int position=Current.Get(Resource.Influence);
                        if(position==LastInfluenceSpace || task.amount<=0) break;
                        if(InfluenceCrossingCost(position)>0) { forced=false;break; }
                        Gain(Resource.Influence,1);task.amount--;
                        if(task.amount>0) continue;
                        break;
                    case "card-actions":
                        if (TryCombineCardRewards(task)) continue;
                        return;
                    case "order":
                        // Older saves may still have fixed rewards waiting in an order menu.
                        if (!task.children.Any(child => child.kind == "all" || child.kind == "lantern" ||
                            child.kind == "well" || child.kind == "garden-repeat" ||
                            child.kind == "gain" && child.arg != (int)Resource.Any))
                            return;
                        goto case "all";
                    case "all":
                        State.tasks.RemoveAt(0);
                        SettleRewardGroup(task);continue;
                    case "sequence": State.tasks.RemoveAt(0);PushSequence(task.children);continue;
                    case "lantern":
                        State.tasks.RemoveAt(0);Push(new Effect("all",1,0,Current.lantern.ToArray()));continue;
                    case "well":
                        State.tasks.RemoveAt(0);Push(Catalog.All(Catalog.Gain(Resource.Seal),WellTile(0),WellTile(1)));continue;
                    case "principal-choice": forced=false;break;
                    case "round-gardens":
                        // A single garden still waits for the player to activate it.
                        if (task.children.Count > 0) return;
                        break;
                    case "refill-room":
                        RefillRoom(task.arg);
                        break;
                    case "claim-favor":
                        State.tasks.RemoveAt(0);
                        ClaimFavor(task.amount,task.arg);
                        continue;
                    case "garden-repeat":
                        State.tasks.RemoveAt(0);Push(Catalog.Garden(State.gardens[task.arg]));continue;
                    default: forced=false;break;
                }
                if(!forced) return;
                State.tasks.RemoveAt(0);
            }
            throw new InvalidOperationException("行动链超出安全上限");
        }
        void EndTurn()
        {
            if (IsDuelFinalSettlement) ApplyExchange(FinalExchange(Current));
            var s=State;s.turn++;s.placed=false;s.domainBonusMask=0;
            if(s.turn<3*s.players.Length) { s.active=s.order[s.turn%s.players.Length];return; }
            s.order=InfluenceOrder(s);
            if(s.round==WhiteCastle.State.RoundCount) { s.phase=Phase.Finished;s.active=s.order[0];return; }
            BeginGardenSettlement();
        }
        internal static int[] InfluenceOrder(State s) => s.order.OrderByDescending(i=>s.players[i].Get(Resource.Influence))
            .ThenByDescending(i=>s.players[i].influenceStamp).ToArray();

        internal void BeginGardenSettlement()
        {
            var s=State;
            s.phase=Phase.RoundEnd;
            foreach(int p in s.order) for(int i=0;i<5;i++)
            {
                int garden=s.players[p].gardeners[i];
                if(garden>=0 && s.bridge.Any(d=>d.color==garden/2)) s.roundGardeners.Add(p*5+i);
            }
            if(s.roundGardeners.Count>0) NextGardener();
        }
        void NextGardener()
        {
            var s=State;s.domainBonusMask=0;
            if(s.roundGardeners.Count>0)
            {
                s.placed=true;
                s.active=s.roundGardeners[0]/5;var pending=s.roundGardeners.Where(x=>x/5==s.active).ToArray();
                s.roundGardeners.RemoveAll(x=>x/5==s.active);
                Push(new Effect("round-gardens",1,0,pending.Select(x=>new Effect("garden-repeat",1,s.players[s.active].gardeners[x%5])).ToArray()));
            }
            else { s.round++;s.turn=0;s.active=s.order[0];s.phase=Phase.Playing;RevealDice(s); }
        }
        public Score[] Scores()
        {
            var s=State;var result=new List<Score>();
            for(int i=0;i<s.players.Length;i++)
            {
                var score=new Score();
                ScorePlayer(i,score);
                result.Add(score);
            }
            return result.OrderByDescending(x=>x.total).ThenBy(x=>Array.IndexOf(s.order,x.player)).ToArray();
        }
        public static int InfluencePoints(int influence) => influence < 6 ? 0 : influence < 11 ? 3 : influence < 15 ? 6 : influence-5;
        internal static int BasicResourcePoints(int amount) => amount == 7 ? 2 : amount >= 3 ? 1 : 0;
        internal static int CoinAndSealPoints(int coins, int seals) => (coins+seals)/5;
        static readonly int[] CastlePoints = { 1,3,6,10 };
        internal static int CourtierPoints(int room) => room < 0 ? 0 : CastlePoints[Floor(room)];

        internal void ScorePlayer(int seat, Score score, bool previewConfirmation = false)
        {
            var p=State.players[seat];
            var exchange = previewConfirmation && seat == State.active && IsDuelFinalSettlement ? FinalExchange(p) : default;
            score.player=seat; score.earned=p.Get(Resource.Point);
            score.resources=CoinAndSealPoints(p.Get(Resource.Coin),p.Get(Resource.Seal)-exchange.Seals) +
                BasicResourcePoints(p.Get(Resource.Food)+exchange.Food) +
                BasicResourcePoints(p.Get(Resource.Iron)+exchange.Iron) +
                BasicResourcePoints(p.Get(Resource.Pearl)+exchange.Pearl);
            score.influence=InfluencePoints(p.Get(Resource.Influence));
            score.castle=score.garden=score.warrior=0;
            int promotions=0;
            foreach(int room in p.courtiers)
            {
                score.castle+=CourtierPoints(room);
                if(room>0) promotions++;
            }
            foreach(int garden in p.gardeners) if(garden>=0) score.garden+=Catalog.GardenPoints[State.gardens[garden]-1];
            foreach(int yard in p.warriors) if(yard>=0) score.warrior+=promotions*(yard==2?2:1);
            score.total=score.earned+score.resources+score.influence+score.castle+score.garden+score.warrior;
        }
        public static void Validate(State s)
        {
            if(s==null || s.version!=WhiteCastle.State.CurrentVersion || s.players==null || s.players.Length<2 || s.players.Length>4)
                throw new InvalidOperationException("无效局面版本 / 人数");
            if ((s.domainBonusMask & ~WhiteCastle.State.AllDomainBonusColumns) != 0)
                throw new InvalidOperationException("无效领地状态");
            int count=s.players.Length;
            if(s.order==null || s.order.Length!=count || !s.order.OrderBy(x=>x).SequenceEqual(Enumerable.Range(0,count)) || s.active<0 || s.active>=count)
                throw new InvalidOperationException("无效行动顺序");
            if(s.round<1 || s.round>WhiteCastle.State.RoundCount || s.turn<0 || s.turn>3*count || !Enum.IsDefined(typeof(Phase),s.phase)) throw new InvalidOperationException("无效轮次");
            int dicePerRound = WhiteCastle.State.DicePerRound(count);
            if (s.upcomingDice == null || s.upcomingDice.Count != dicePerRound*(WhiteCastle.State.RoundCount-s.round))
                throw new InvalidOperationException("无效的预掷骰子数量");
            foreach (int face in s.upcomingDice)
                if (face<1 || face>6) throw new InvalidOperationException("无效的预掷骰子点数");
            if(s.rooms==null || s.rooms.Length!=5 ||
                s.rooms.Where((card, room) => card == 0
                    ? !s.tasks.Any(task => task.kind is "refill-room" or "reveal-room" && task.arg == room)
                    : !Catalog.Cards.ContainsKey(card)).Any() ||
                s.gardens==null || s.gardens.Length!=6 || s.gardens.Any(x=>x<1 || x>10))
                throw new InvalidOperationException("无效卡牌");
            if(s.spaces==null || s.spaces.Count!=8+count*3 || !s.spaces.Select(x=>x.id).SequenceEqual(Enumerable.Range(0,8+count*3))) throw new InvalidOperationException("无效放置区");
            if(s.roomColors==null || s.roomColors.Length!=13 || s.roomColors.Any(x=>x<0 || x>2) || s.well==null || s.well.Length!=2 || s.well.Any(x=>x<0 || x>4) ||
                s.yards==null || s.yards.Length!=4 || s.yards.Any(x=>x<0 || x>15) || s.daimyo<1 || s.daimyo>9) throw new InvalidOperationException("无效板块");
            foreach(var p in s.players)
            {
                if(p.control<SeatControl.Human || p.control>SeatControl.Weak) throw new InvalidOperationException("无效席位类型");
                if(p.resources==null || p.resources.Length!=7 || p.resources.Any(x=>x<0) || p.resources.Take(3).Any(x=>x>7) || p.resources[4]>5 || p.resources[6]>LastInfluenceSpace)
                    throw new InvalidOperationException("无效资源");
                if(p.courtiers==null || p.courtiers.Length!=5 || p.courtiers.Any(x=>x< -1 || x>6) || p.gardeners==null || p.gardeners.Length!=5 ||
                    p.gardeners.Any(x=>x< -1 || x>5) || p.gardeners.Where(x=>x>=0).Distinct().Count()!=p.gardeners.Count(x=>x>=0) ||
                    p.warriors==null || p.warriors.Length!=5 || p.warriors.Any(x=>x< -1 || x>2)) throw new InvalidOperationException("无效家族成员");
                if(p.actionCard!=0 && !Catalog.Cards.ContainsKey(p.actionCard)) throw new InvalidOperationException("无效个人卡牌");
            }
            var dice=s.bridge.Concat(s.spaces.SelectMany(x=>x.dice)).ToArray();
            if(dice.Length!=dicePerRound || dice.Select(x=>x.id).Distinct().Count()!=dice.Length || dice.Any(x=>x.value<1 || x.value>6 || x.color<0 || x.color>2))
                throw new InvalidOperationException("骰子守恒检查失败");
        }
    }
}

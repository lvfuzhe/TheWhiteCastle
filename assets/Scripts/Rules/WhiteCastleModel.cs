using System;
using System.Collections.Generic;
using System.Linq;

namespace WhiteCastle
{
    public enum Resource { Food, Iron, Pearl, Coin, Seal, Point, Influence, Any }
    public enum Phase { Draft, Playing, RoundEnd, Finished }
    public enum DieColor { Red, Black, White }
    public enum SeatControl { Human, Strong, Weak }

    [Serializable]
    public sealed class Effect
    {
        public string kind;
        public int amount;
        public int arg;
        public List<Effect> children = new List<Effect>();
        public Effect() { }
        public Effect(string kind, int amount = 1, int arg = 0, params Effect[] children)
        { this.kind = kind; this.amount = amount; this.arg = arg; this.children.AddRange(children); }
        public Effect Copy() { return new Effect(kind, amount, arg, children.Select(x => x.Copy()).ToArray()); }
    }

    [Serializable]
    public sealed class Player
    {
        public string name;
        public SeatControl control;
        public int[] resources = new int[7];
        // -1: domain; 0: gate; 1..3: first floor; 4..5: second floor; 6: daimyo.
        public int[] courtiers = { -1, -1, -1, -1, -1 };
        public int[] gardeners = { -1, -1, -1, -1, -1 };
        public int[] warriors = { -1, -1, -1, -1, -1 };
        public int actionCard;
        public int startingResource;
        public List<Effect> lantern = new List<Effect>();
        public List<int> lanternCards = new List<int>();
        public int influenceStamp;
        public Player Copy()
        {
            return new Player { name = name, control = control, resources = (int[])resources.Clone(),
                courtiers = (int[])courtiers.Clone(), gardeners = (int[])gardeners.Clone(),
                warriors = (int[])warriors.Clone(), actionCard = actionCard, startingResource = startingResource,
                lantern = lantern.Select(x => x.Copy()).ToList(), lanternCards = new List<int>(lanternCards),
                influenceStamp = influenceStamp };
        }
        public int Get(Resource resource) { return resources[(int)resource]; }
    }

    [Serializable]
    public sealed class Die
    {
        public int id, color, value;
        public Die Copy() { return (Die)MemberwiseClone(); }
    }

    [Serializable]
    public sealed class Space
    {
        public int id, value, owner = -1;
        public string name;
        public List<Die> dice = new List<Die>();
        public Space Copy() { return new Space { id = id, value = value, owner = owner, name = name,
            dice = dice.Select(x => x.Copy()).ToList() }; }
    }

    [Serializable]
    public sealed class State
    {
        public const int CurrentVersion = 6;
        internal const int LegacyDiceVersion = 5;
        internal const int RoundCount = 3;
        internal const int AllDomainBonusColumns = 0b111;
        public int version = CurrentVersion;
        public uint random;
        // Unrevealed faces, ordered by round, then red/black/white, then die ID.
        public List<int> upcomingDice = new List<int>();
        public Phase phase;
        public int round = 1, turn, active, draftIndex, stamp, nextDie;
        public int domainBonusMask;
        public bool placed;
        public Player[] players;
        public int[] order;
        public List<Die> bridge = new List<Die>();
        public int rightBridgeMask;
        public List<Space> spaces = new List<Space>();
        public List<int> stewardDeck = new List<int>();
        public List<int> diplomatDeck = new List<int>();
        public int[] rooms = new int[5];
        public int[] roomColors = new int[13];
        public int[] well = new int[2];
        public int[] gardens = new int[6];
        public int[] yards = new int[4];
        public int daimyo;
        public int[] favorOwners = { -1, -1, -1 };
        public int[] favorPieces = { -1, -1, -1 };
        public List<int> daimyoArrivals = new List<int>(); // Player index * 5 + reserve slot.
        public int[] draftResources;
        public int[] draftActions;
        // Identifies old analysis saves whose draft card pairings cannot be recovered.
        public bool independentDraft;
        public List<Effect> tasks = new List<Effect>();
        public List<int> roundGardeners = new List<int>();
        public string last = "";

        // Owned by this simulation buffer only. Resetting cursors recycles dice
        // and effect trees that rules may have removed or moved between lists.
        List<Die> dicePool;
        List<Effect> effectPool;
        int usedDice, usedEffects;

        public static State CreateBuffer(int count)
        {
            var buffer = new State {
                players = new Player[count], order = new int[count],
                draftResources = new int[count+1], draftActions = new int[count+1],
                bridge = new List<Die>(15), spaces = new List<Space>(8+3*count),
                upcomingDice = new List<int>(DicePerRound(count)*(RoundCount-1)),
                stewardDeck = new List<int>(15), diplomatDeck = new List<int>(12),
                tasks = new List<Effect>(16), roundGardeners = new List<int>(20),
                daimyoArrivals = new List<int>(20)
            };
            for (int i = 0; i < count; i++)
                buffer.players[i] = new Player { lantern = new List<Effect>(28), lanternCards = new List<int>(27) };
            for (int i = 0; i < 8+3*count; i++)
                buffer.spaces.Add(new Space { dice = new List<Die>(i == 7 ? 15 : 2) });
            return buffer;
        }

        public void CopyFrom(State source, bool includeHidden = true)
        {
            if (ReferenceEquals(this, source)) return;
            if (dicePool == null) dicePool = new List<Die>(15);
            if (effectPool == null) effectPool = new List<Effect>(48);
            version=source.version; random=includeHidden ? source.random : 1; phase=source.phase; round=source.round;
            turn=source.turn; active=source.active; draftIndex=source.draftIndex; stamp=source.stamp;
            nextDie=source.nextDie; domainBonusMask=source.domainBonusMask; placed=source.placed;
            rightBridgeMask=source.rightBridgeMask; daimyo=source.daimyo; last=source.last;
            usedDice=usedEffects=0;
            Array.Copy(source.order,order,order.Length);
            Array.Copy(source.rooms,rooms,rooms.Length);
            Array.Copy(source.roomColors,roomColors,roomColors.Length);
            Array.Copy(source.well,well,well.Length);
            Array.Copy(source.gardens,gardens,gardens.Length);
            Array.Copy(source.yards,yards,yards.Length);
            Array.Copy(source.favorOwners,favorOwners,favorOwners.Length);
            if (source.favorPieces?.Length == 3) Array.Copy(source.favorPieces,favorPieces,3);
            else for (int i=0; i<3; i++) favorPieces[i]=-1;
            Array.Copy(source.draftResources,draftResources,draftResources.Length);
            Array.Copy(source.draftActions,draftActions,draftActions.Length);
            CopyList(stewardDeck,includeHidden ? source.stewardDeck : null);
            CopyList(diplomatDeck,includeHidden ? source.diplomatDeck : null);
            CopyList(upcomingDice,includeHidden ? source.upcomingDice : null);
            CopyList(daimyoArrivals,source.daimyoArrivals); CopyList(roundGardeners,source.roundGardeners);
            CopyDice(bridge,source.bridge);
            CopyEffects(tasks,source.tasks);
            for (int i=0; i<spaces.Count; i++)
            {
                var from=source.spaces[i]; var to=spaces[i];
                to.id=from.id; to.value=from.value; to.owner=from.owner; to.name=from.name;
                CopyDice(to.dice,from.dice);
            }
            for (int i=0; i<players.Length; i++)
            {
                var from=source.players[i]; var to=players[i];
                to.name=from.name; to.control=from.control; to.actionCard=from.actionCard;
                to.startingResource=from.startingResource; to.influenceStamp=from.influenceStamp;
                Array.Copy(from.resources,to.resources,to.resources.Length);
                Array.Copy(from.courtiers,to.courtiers,to.courtiers.Length);
                Array.Copy(from.gardeners,to.gardeners,to.gardeners.Length);
                Array.Copy(from.warriors,to.warriors,to.warriors.Length);
                CopyList(to.lanternCards,from.lanternCards);
                CopyEffects(to.lantern,from.lantern);
            }
        }

        static void CopyList(List<int> target, List<int> source)
        {
            target.Clear();
            if (source != null) target.AddRange(source);
        }

        void CopyDice(List<Die> target, List<Die> source)
        {
            target.Clear();
            foreach (var from in source)
            {
                if (usedDice == dicePool.Count) dicePool.Add(new Die());
                var to = dicePool[usedDice++];
                to.id=from.id; to.color=from.color; to.value=from.value;
                target.Add(to);
            }
        }

        void CopyEffects(List<Effect> target, List<Effect> source)
        {
            target.Clear();
            foreach (var from in source)
            {
                if (usedEffects == effectPool.Count) effectPool.Add(new Effect());
                var to = effectPool[usedEffects++];
                to.kind=from.kind; to.amount=from.amount; to.arg=from.arg;
                CopyEffects(to.children,from.children);
                target.Add(to);
            }
        }

        // Update only when removing a die leaves its opposite end occupied.
        public void UpdateBridgeSide(IEnumerable<Die> previousBridge, int color)
        {
            var remaining = bridge.Where(d => d.color == color).ToArray();
            if (remaining.Length != 1) return;
            var previous = previousBridge.Where(d => d.color == color).OrderBy(d => d.value).ThenBy(d => d.id).ToArray();
            if (previous.Length != 2) return;
            if (previous[1].id == remaining[0].id) rightBridgeMask |= 1 << color;
            else rightBridgeMask &= ~(1 << color);
        }

        public bool SingleBridgeDieOnRight(int color) => (rightBridgeMask & (1 << color)) != 0;
        internal static int DicePerRound(int players) => 3*(players+1);

        public State Copy()
        {
            var copy = (State)MemberwiseClone();
            copy.dicePool=null; copy.effectPool=null; copy.usedDice=copy.usedEffects=0;
            copy.players = players.Select(x => x.Copy()).ToArray(); copy.order = (int[])order.Clone();
            copy.bridge = bridge.Select(x => x.Copy()).ToList(); copy.spaces = spaces.Select(x => x.Copy()).ToList();
            copy.upcomingDice = upcomingDice == null ? null : new List<int>(upcomingDice);
            copy.stewardDeck = new List<int>(stewardDeck); copy.diplomatDeck = new List<int>(diplomatDeck);
            copy.rooms = (int[])rooms.Clone(); copy.roomColors = (int[])roomColors.Clone(); copy.well = (int[])well.Clone();
            copy.gardens = (int[])gardens.Clone(); copy.yards = (int[])yards.Clone(); copy.favorOwners = (int[])favorOwners.Clone();
            copy.favorPieces = favorPieces?.Length == 3 ? (int[])favorPieces.Clone() : new[] { -1, -1, -1 };
            copy.daimyoArrivals = daimyoArrivals == null ? new List<int>() : new List<int>(daimyoArrivals);
            copy.draftResources = (int[])draftResources.Clone(); copy.draftActions = (int[])draftActions.Clone();
            copy.tasks = tasks.Select(x => x.Copy()).ToList(); copy.roundGardeners = new List<int>(roundGardeners);
            return copy;
        }

        public IEnumerable<int> DaimyoCourtiers()
        {
            var current = players.SelectMany((player, index) => player.courtiers.Select((room, piece) =>
                room == 6 ? index * 5 + piece : -1)).Where(id => id >= 0).ToArray();
            return current.Except(daimyoArrivals).Concat(daimyoArrivals.Intersect(current));
        }

        public int[] DaimyoFavorCourtiers()
        {
            var top = DaimyoCourtiers().ToArray();
            var slots = favorOwners.Select((owner, slot) => owner >= 0 && favorPieces[slot] >= 0 &&
                top.Contains(owner * 5 + favorPieces[slot]) ? owner * 5 + favorPieces[slot] : -1).ToArray();
            // Older saves recorded the owner but did not identify the individual piece.
            for (int slot = 0; slot < slots.Length; slot++)
                if (slots[slot] < 0 && favorOwners[slot] >= 0)
                    slots[slot] = top.Where(id => id / 5 == favorOwners[slot] && !slots.Contains(id)).DefaultIfEmpty(-1).First();
            return slots;
        }
    }

    public sealed class Choice
    {
        public string id, label, asset;
        public int target = -1;
        internal int bridgeEndpoint = -1;
        internal SealExchange exchange;
        public Choice(string id, string label, string asset = null, int target = -1)
        { this.id = id; this.label = label; this.asset = asset; this.target = target; }
    }

    internal readonly struct SealExchange
    {
        internal readonly int Food, Iron, Pearl, Coins;
        internal int Seals => 2 * (Food + Iron + Pearl) + Coins;

        internal SealExchange(int food, int iron, int pearl, int coins)
        { Food = food; Iron = iron; Pearl = pearl; Coins = coins; }
    }

    [Serializable]
    public sealed class Score
    {
        public int player, earned, resources, influence, castle, garden, warrior, total;
    }

    public sealed class Card
    {
        public int id;
        public string family;
        public Effect[] rows;
        public int darkRow = -1;
        public Effect back;
        public string Asset { get { return "Bga/cards/base/" + family + "/" + (id % 100).ToString("00") + "-front"; } }
    }
}

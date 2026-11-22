using System;
using System.Collections.Generic;
using System.Linq;

namespace WhiteCastle
{
    public enum Resource { Food, Iron, Pearl, Coin, Seal, Point, Influence, Any }
    public enum Phase { Draft, Playing, RoundEnd, Finished }
    public enum DieColor { Red, Black, White }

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
            return new Player { name = name, resources = (int[])resources.Clone(),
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
        public const int CurrentVersion = 4;
        public int version = CurrentVersion;
        public uint random;
        public Phase phase;
        public int round = 1, turn, active, draftIndex, stamp, nextDie;
        public int domainMask; // Legacy saves counted physical placements and icon rewards together.
        public bool domainBonusUsed;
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
        public List<Effect> tasks = new List<Effect>();
        public List<int> roundGardeners = new List<int>();
        public string last = "";

        public void RestoreLegacyDomainBonus(int placedDomainBit = 0)
        {
            if (version >= 4) return;
            domainBonusUsed |= (domainMask & ~placedDomainBit) != 0;
            domainMask = 0;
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
        public State Copy()
        {
            var copy = (State)MemberwiseClone();
            copy.players = players.Select(x => x.Copy()).ToArray(); copy.order = (int[])order.Clone();
            copy.bridge = bridge.Select(x => x.Copy()).ToList(); copy.spaces = spaces.Select(x => x.Copy()).ToList();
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
        public Choice(string id, string label, string asset = null, int target = -1)
        { this.id = id; this.label = label; this.asset = asset; this.target = target; }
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

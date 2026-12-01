using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    // An exact key for rules and evaluation, independent of presentation labels.
    internal sealed class CastlePosition : IEquatable<CastlePosition>
    {
        readonly int[] fields;
        readonly int hash;

        internal CastlePosition(List<int> fields)
        {
            this.fields = fields.ToArray();
            int value = 17;
            foreach (int field in this.fields) value = unchecked(value * 31 + field);
            hash = value;
        }

        public bool Equals(CastlePosition other) => other != null && hash == other.hash &&
            fields.AsSpan().SequenceEqual(other.fields);
        public override bool Equals(object other) => other is CastlePosition position && Equals(position);
        public override int GetHashCode() => hash;
    }

    internal sealed class CastlePositionKeys
    {
        readonly List<int> fields = new List<int>(320);
        readonly Dictionary<string, int> effectKinds = new Dictionary<string, int>(StringComparer.Ordinal);

        internal CastlePosition Read(State state, bool includeHidden) => Read(state,includeHidden,-1);

        internal CastlePosition ReadFinalReplyBoard(State state, int responder) => ReadReplyBoard(state,responder,replay:false);

        internal CastlePosition ReadFifthHandReplyBoard(State state) => ReadReplyBoard(state,state.active,replay:true);

        CastlePosition ReadReplyBoard(State state, int responder, bool replay)
        {
            // The responder and the fixed parts of the board are scoped to a single proof.
            fields.Clear();
            int blocked = 0;
            foreach (var space in state.spaces)
                if (space.id != 7 && (space.owner < 0 || space.owner == responder) && space.dice.Count > 0)
                    blocked |= 1 << space.id;
            fields.Add(blocked);

            if (replay)
            {
                // Cached placement commands contain the original die IDs.
                fields.Add(state.rightBridgeMask);
                AddDice(state.bridge);
            }
            else
            {
                for (int color = 0; color < 3; color++)
                {
                    int lowest = 7, highest = 0, count = 0;
                    foreach (var die in state.bridge)
                    {
                        if (die.color != color) continue;
                        lowest = Math.Min(lowest,die.value);
                        highest = Math.Max(highest,die.value);
                        count++;
                    }
                    bool right = count == 1 && state.SingleBridgeDieOnRight(color);
                    fields.Add(count == 0 || right ? 0 : lowest);
                    fields.Add(count >= 2 || right ? highest : 0);
                }
            }
            Add(state.rooms);
            Add(state.stewardDeck);
            Add(state.diplomatDeck);
            int occupiedFavors = 0;
            for (int slot = 0; slot < state.favorOwners.Length; slot++)
                if (state.favorOwners[slot] >= 0) occupiedFavors |= 1 << slot;
            fields.Add(occupiedFavors);
            return new CastlePosition(fields);
        }

        internal CastlePosition ReadLastHand(State state, bool compact = false) =>
            Read(state,includeHidden:true,state.active,compact && state.placed);

        CastlePosition Read(State state, bool includeHidden, int lastActor, bool omitDice = false)
        {
            fields.Clear();
            fields.Add(state.version);
            fields.Add((int)state.phase);
            fields.Add(state.round);
            fields.Add(state.turn);
            fields.Add(state.active);
            fields.Add(state.draftIndex);
            fields.Add(state.placed ? 1 : 0);
            // Only the remaining player's turn is evaluated. Their scoring and legal choices
            // need no opponent inventory, and a new heron stamp always moves ahead.
            fields.Add(lastActor < 0 ? state.stamp :
                state.players[lastActor].influenceStamp.CompareTo(state.players[1-lastActor].influenceStamp));
            fields.Add(state.nextDie);
            fields.Add(state.domainBonusMask);
            if (!omitDice) fields.Add(state.rightBridgeMask);
            fields.Add(state.daimyo);
            Add(state.order);
            Add(state.rooms);
            Add(state.roomColors);
            Add(state.well);
            Add(state.gardens);
            Add(state.yards);
            Add(state.favorOwners);
            Add(state.favorPieces);
            Add(state.daimyoArrivals);
            Add(state.draftResources);
            Add(state.draftActions);
            Add(state.roundGardeners);
            // After the final placement neither the bridge nor occupancy can affect a legal action or the score.
            if (!omitDice)
            {
                AddDice(state.bridge);
                fields.Add(state.spaces.Count);
                foreach (var space in state.spaces)
                {
                    fields.Add(space.id);
                    fields.Add(space.owner);
                    fields.Add(space.value);
                    AddDice(space.dice);
                }
            }
            fields.Add(state.players.Length);
            for (int index = 0; index < state.players.Length; index++)
            {
                if (lastActor >= 0 && index != lastActor) continue;
                var player = state.players[index];
                Add(player.resources);
                Add(player.courtiers);
                Add(player.gardeners);
                Add(player.warriors);
                fields.Add(player.actionCard);
                fields.Add(player.startingResource);
                if (lastActor < 0) fields.Add(player.influenceStamp);
                Add(player.lanternCards);
                AddEffects(player.lantern);
            }
            AddEffects(state.tasks);
            if (includeHidden)
            {
                fields.Add(unchecked((int)state.random));
                Add(state.upcomingDice);
                Add(state.stewardDeck);
                Add(state.diplomatDeck);
            }
            // Weak search stops tree traversal before a reveal. All samples
            // in that tree therefore share the original unseen card multiset.
            return new CastlePosition(fields);
        }

        void Add(IReadOnlyList<int> values)
        {
            fields.Add(values.Count);
            for (int index = 0; index < values.Count; index++) fields.Add(values[index]);
        }

        void AddDice(List<Die> dice)
        {
            fields.Add(dice.Count);
            foreach (var die in dice)
            {
                fields.Add(die.id);
                fields.Add(die.color);
                fields.Add(die.value);
            }
        }

        void AddEffects(List<Effect> effects)
        {
            fields.Add(effects.Count);
            foreach (var effect in effects)
            {
                if (!effectKinds.TryGetValue(effect.kind, out int kind))
                {
                    kind = effectKinds.Count;
                    effectKinds.Add(effect.kind, kind);
                }
                fields.Add(kind);
                fields.Add(effect.amount);
                fields.Add(effect.arg);
                AddEffects(effect.children);
            }
        }
    }
}

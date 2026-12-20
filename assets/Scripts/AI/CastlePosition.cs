using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    // An exact key for rules and evaluation, independent of presentation labels.
    internal sealed class CastlePosition : IEquatable<CastlePosition>
    {
        readonly byte[] fields;
        readonly int hash;

        internal CastlePosition(List<int> fields, byte[] buffer)
        {
            // Most board fields are -1 or small nonnegative integers. Bias by
            // one and use a self-delimiting encoding, retaining all 32 bits.
            int value = 17, length = 0;
            foreach (int field in fields)
            {
                value = unchecked(value * 31 + field);
                uint part = unchecked((uint)field + 1);
                while (part >= 128)
                {
                    buffer[length++] = (byte)((part & 127) | 128);
                    part >>= 7;
                }
                buffer[length++] = (byte)part;
            }
            this.fields = buffer.AsSpan(0, length).ToArray();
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
        byte[] buffer = Array.Empty<byte>();
        readonly Dictionary<string, int> effectKinds = new Dictionary<string, int>(StringComparer.Ordinal);

        CastlePosition Snapshot()
        {
            if (buffer.Length < 5 * fields.Count) buffer = new byte[5 * fields.Capacity];
            return new CastlePosition(fields, buffer);
        }

        internal CastlePosition Read(State state, bool includeHidden) => Read(state,includeHidden,-1);

        internal CastlePosition ReadPublic(State state) => Read(state,false,-1,includeCardPools:true);

        // Destination prices for rooms and outside spaces use this player's
        // inventory and the board rewards. Die faces, occupancy and affordability
        // are checked separately by PublicSupply for each proposed placement.
        internal CastlePosition ReadSupply(State state, int seat, bool includePlacements = false)
        {
            fields.Clear();
            fields.Add(state.round);
            fields.Add(state.turn);
            fields.Add(state.active);
            fields.Add(seat);
            fields.Add(state.domainBonusMask);
            Add(state.order);
            Add(state.rooms);
            Add(state.roomColors);
            Add(state.well);
            Add(state.gardens);
            Add(state.yards);
            fields.Add(state.stewardDeck.Count);
            fields.Add(state.diplomatDeck.Count);
            Span<int> counts = stackalloc int[3];
            counts.Clear();
            foreach (var die in state.bridge) counts[die.color]++;
            foreach (int count in counts) fields.Add(count);
            var player = state.players[seat];
            Add(player.resources);
            Add(player.courtiers);
            Add(player.gardeners);
            Add(player.warriors);
            fields.Add(player.actionCard);
            AddEffects(player.lantern);
            // Turn proposals can ignore the other player's inventory, but not
            // the actual dice, their endpoints, or the costs on occupied spaces.
            if (includePlacements)
            {
                fields.Add(state.rightBridgeMask);
                AddDice(state.bridge);
                Add(state.favorOwners);
                foreach (var space in state.spaces)
                {
                    fields.Add(space.id);
                    fields.Add(space.owner);
                    fields.Add(space.value);
                    AddDice(space.dice);
                }
            }
            return Snapshot();
        }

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
            return Snapshot();
        }

        internal CastlePosition ReadLastHand(State state) => Read(state,includeHidden:true,state.active);

        CastlePosition Read(State state, bool includeHidden, int lastActor, bool includeCardPools=false)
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
            fields.Add(state.rightBridgeMask);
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
            AddDice(state.bridge);
            fields.Add(state.spaces.Count);
            foreach (var space in state.spaces)
            {
                fields.Add(space.id);
                fields.Add(space.owner);
                fields.Add(space.value);
                AddDice(space.dice);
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
            }
            if (includeHidden || includeCardPools)
            {
                Add(state.stewardDeck);
                Add(state.diplomatDeck);
            }
            return Snapshot();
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

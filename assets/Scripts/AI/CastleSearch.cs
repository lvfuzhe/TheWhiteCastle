using System;
using System.Collections.Generic;
using System.Threading;
using PortableBoardAi;

namespace WhiteCastle
{
    public readonly struct CastleMove : IEquatable<CastleMove>
    {
        public readonly string Id;
        readonly int first, second, third, length;
        public CastleMove(string id)
        {
            Id = id;
            length = id.IndexOf(':');
            if (length < 0) length = id.Length;
            int next = length;
            first = Read(id, ref next);
            second = Read(id, ref next);
            third = Read(id, ref next);
        }
        static int Read(string id, ref int index)
        {
            if (index == id.Length) return -1;
            int result = 0;
            for (++index; index < id.Length && id[index] >= '0' && id[index] <= '9'; index++)
                result = result * 10 + id[index] - '0';
            return index < id.Length && id[index] != ':' ? -1 : result;
        }
        internal int First => first;
        internal int Second => second;
        internal int Third => third;
        internal bool Is(string verb) => length == verb.Length && string.CompareOrdinal(Id, 0, verb, 0, length) == 0;
        public bool Equals(CastleMove other) => string.Equals(Id, other.Id, StringComparison.Ordinal);
        public override bool Equals(object other) => other is CastleMove move && Equals(move);
        public override int GetHashCode() => Id == null ? 0 : Id.GetHashCode();
    }

    public sealed class CastleSearch
    {
        readonly AiPreset preset;
        readonly MctsSearch<CastleSimulation, CastleMove> search;
        readonly CastleSimulation snapshot;

        public CastleSearch(AiPreset preset, int players)
        {
            this.preset = preset.Copy();
            preset.Validate(AiPreset.Key(preset.Omniscient ? SeatControl.Strong : SeatControl.Weak, players));
            snapshot = new CastleSimulation(players, this.preset);
            search = new MctsSearch<CastleSimulation, CastleMove>(
                () => new CastleSimulation(players, this.preset), players, 512, preset.treeDepth,
                preset.rolloutSteps, preset.exploration, preset.noiseProbability, preset.noiseAmplitude);
        }

        // Call on the owner thread. Search only touches its private copy thereafter.
        public void Capture(State live)
        {
            snapshot.State.CopyFrom(live);
            if (!preset.Omniscient) snapshot.ForgetHiddenOrder();
        }

        public bool TryFindMove(int seed, out CastleMove move, CancellationToken cancellation = default,
            int? iterations = null, int? milliseconds = null) =>
            search.TryFindMove(snapshot, iterations ?? preset.iterations, seed, out move,
                !preset.Omniscient, milliseconds ?? preset.milliseconds, cancellation);

        public int CompletedIterations => search.CompletedIterations;
    }

    internal sealed class CastleSimulation : IMctsState<CastleSimulation, CastleMove>
    {
        readonly Rules rules;
        readonly AiPreset preset;
        readonly CastleHeuristics estimates;
        readonly List<Choice> choices = new List<Choice>(128);
        internal State State => rules.State;
        public int PlayerToMove => State.active;
        public bool IsTerminal => State.phase == Phase.Finished;
        public bool IsChance => rules.PendingChance;

        internal CastleSimulation(int count, AiPreset preset)
        {
            rules = Rules.ForSimulation(count);
            this.preset = preset;
            estimates = new CastleHeuristics(rules, preset, count);
        }
        public void CopyFrom(CastleSimulation source) => State.CopyFrom(source.State);
        internal void ForgetHiddenOrder()
        {
            // Taken and revealed cards, all dealt setup tiles and the current
            // dice remain public. Hide the remaining rolls, setup RNG and
            // card order. Remaining card identities follow from the deal.
            State.stewardDeck.Sort();
            State.diplomatDeck.Sort();
            State.upcomingDice.Clear();
            State.random = 1;
        }
        public void SampleHidden(Random random)
        {
            Shuffle(State.stewardDeck, random);
            Shuffle(State.diplomatDeck, random);
            State.random = (uint)random.Next(1, int.MaxValue);
            Rules.PrepareDice(State,WhiteCastle.State.RoundCount-State.round);
        }
        static void Shuffle(List<int> deck, Random random)
        {
            for (int i = deck.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                int top = deck[i]; deck[i] = deck[j]; deck[j] = top;
            }
        }
        public void ResolveChance(Random random) => rules.ResolveSimulationChance();
        public int WriteMoves(CastleMove[] destination)
        {
            rules.FillChoices(choices);
            if (choices.Count > destination.Length) throw new InvalidOperationException("Legal move buffer exceeded.");
            for (int i = 0; i < choices.Count; i++) destination[i] = new CastleMove(choices[i].id);
            return choices.Count;
        }
        public void Apply(CastleMove move) => rules.ApplySimulation(move.Id, !preset.Omniscient);
        public double MoveValue(CastleMove move) => estimates.MoveValue(move);
        public void Evaluate(double[] utilities) => estimates.Evaluate(utilities);
    }
}

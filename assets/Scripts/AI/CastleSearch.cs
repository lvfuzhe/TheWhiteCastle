using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using PortableBoardAi;

namespace WhiteCastle
{
    public readonly struct CastleMove : IEquatable<CastleMove>
    {
        const int PlacementSlots = 11;
        public const int PlacementActionCount = 6 * PlacementSlots;
        public const int IndexedActionCount = PlacementActionCount + 4;

        public readonly string Id;
        readonly int first, second, third, length;
        readonly int indexPlusOne;

        public CastleMove(string id) : this()
        {
            Id = id;
            length = id.IndexOf(':');
            if (length < 0) length = id.Length;
            int next = length;
            first = Read(id, ref next);
            second = Read(id, ref next);
            third = Read(id, ref next);
            indexPlusOne = Is("trade") ? PlacementActionCount + (first == (int)Resource.Coin ? 1 : first + 2) : 0;
        }

        internal CastleMove(Choice choice) : this(choice.id)
        {
            if (choice.bridgeEndpoint < 0) return;
            int slot = choice.target < 8 ? choice.target : 8 + (choice.target - 8) % 3;
            indexPlusOne = choice.bridgeEndpoint * PlacementSlots + slot + 1;
        }

        // Follow-up choices other than trades use their rule command IDs.
        public int ActionIndex => indexPlusOne - 1;
        internal bool IsLeftEndpoint => (ActionIndex / PlacementSlots & 1) == 0;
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
        internal enum PlanStage { Mcts, ExchangeDeferral, DevelopmentReview, ResourceReview, BeforeFourthHandProof }

        const int MaxPlanMoves = 128;
        const int FourthHandMctsMilliseconds = 2500;
        readonly AiPreset preset;
        readonly MctsSearch<CastleSimulation, CastleMove> search;
        readonly CastleSimulation snapshot, planningRoot;
        readonly CastleTurnPlan turnPlan;
        readonly CastleTurnReview turnReview;
        readonly CastleEndgameSearch endgame;
        readonly CastlePositionKeys positionKeys = new CastlePositionKeys();
        readonly CastleMove[] forcedMoves = new CastleMove[512];
        static readonly Func<CastleMove, bool> EndsTurn = move => move.Is("confirm");

        public CastleSearch(AiPreset preset, int players) : this(preset, players, true) { }

        internal CastleSearch(AiPreset preset, int players, bool mergePositions)
        {
            preset.Validate(AiPreset.Key(preset.Omniscient ? SeatControl.Strong : SeatControl.Weak, players));
            this.preset = preset.Copy();
            snapshot = new CastleSimulation(players, this.preset);
            planningRoot = new CastleSimulation(players, this.preset);
            turnPlan = new CastleTurnPlan(players, this.preset, positionKeys);
            if (!string.IsNullOrEmpty(this.preset.finalRoundSearch))
                endgame = new CastleEndgameSearch(this.preset);
            if (Array.Exists(this.preset.rounds, this.preset.PlansResourceUse))
                turnReview = new CastleTurnReview(players, this.preset, positionKeys);
            search = new MctsSearch<CastleSimulation, CastleMove>(
                () => new CastleSimulation(players, this.preset), players, 512, preset.treeDepth,
                preset.rolloutSteps, preset.exploration, preset.noiseProbability, preset.noiseAmplitude,
                mergePositions ? simulation => positionKeys.Read(simulation.State, this.preset.Omniscient) : null,
                EndsTurn, (simulation, choice, alternative) => choice.Is("confirm") && alternative.Is("trade") &&
                    turnPlan.CanDeferAtConfirmation(simulation, alternative, choice),
                (simulation, rollout) => simulation.HasContinuation(rollout),
                (simulation, move) => simulation.ContinuationAdjustment(move, thorough:false),
                (simulation, move) => simulation.ContinuationAdjustment(move),
                this.preset.placementPolicy?.strength > 0 ? (simulation, move) => simulation.PlacementOrderBonus(move) : null);
        }

        // Call on the owner thread. Search only touches its private copy thereafter.
        public void Capture(State live)
        {
            snapshot.State.CopyFrom(live);
            if (!preset.Omniscient) snapshot.ForgetHiddenOrder();
        }

        public bool TryFindMove(int seed, out CastleMove move, CancellationToken cancellation = default,
            int? iterations = null, int? milliseconds = null)
        {
            LastMctsMove = default;
            int round = snapshot.State.round;
            if (UsesEndgameSearch() || UsesFourthHandReview(iterations ?? preset.IterationsFor(round),
                milliseconds ?? preset.MillisecondsFor(round)))
            {
                var plan = new List<CastleMove>();
                PlanTurn(seed,plan,cancellation,iterations,milliseconds);
                move = plan.Count > 0 ? plan[0] : default;
                return plan.Count > 0;
            }
            bool found = search.TryFindMove(snapshot, iterations ?? preset.IterationsFor(round), seed, out move,
                !preset.Omniscient, milliseconds ?? preset.MillisecondsFor(round), cancellation);
            CompletedIterations = search.CompletedIterations;
            return found;
        }

        public int CompletedIterations { get; private set; }
        internal CastleMove LastMctsMove { get; private set; }
        internal Action<PlanStage, IReadOnlyList<CastleMove>> PlanObserver { get; set; }
        internal MctsSearch<CastleSimulation,CastleMove>.RootCandidate[] ReadPlannedTurnRoot() =>
            LastMctsMove.Id == null ? Array.Empty<MctsSearch<CastleSimulation,CastleMove>.RootCandidate>() :
                search.ReadRoot(planningRoot);
        internal MctsSearch<CastleSimulation,CastleMove>.PlanChoice[] ReadPlannedTurnChoices(IReadOnlyList<CastleMove> prefix) =>
            search.ReadPlanChoices(planningRoot,prefix);

        internal string[] ReadFourthHandPlacementOrder() => LastMctsMove.Id != null && !planningRoot.State.placed &&
            planningRoot.State.tasks.Count == 0
            ? ReadPlannedTurnChoices(Array.Empty<CastleMove>()).Where(choice=>choice.Visits > 0 && choice.Move.Is("place"))
                .OrderByDescending(choice=>choice.Visits).Select(choice=>choice.Move.Id).ToArray()
            : Array.Empty<string>();

        internal bool TryPlanAlternative(IReadOnlyList<CastleMove> prefix,CastleMove alternative,List<CastleMove> plan,
            CancellationToken cancellation)
        {
            plan.Clear();
            plan.AddRange(prefix);
            if (!search.TryAppendAlternative(planningRoot,prefix,alternative,plan,EndsTurn,MaxPlanMoves,cancellation) ||
                !EndsTurn(plan[plan.Count-1])) return false;
            turnPlan.DeferExchanges(snapshot,plan,cancellation);
            return true;
        }
        internal string EndgameAlgorithm { get; private set; }
        internal int EndgameNodes { get; private set; }
        internal int EndgameDepth { get; private set; }
        internal int TranspositionHits => search.TranspositionHits;
        internal int MaximumDepth => search.MaximumDepth;

        // Call on the owner thread after Capture, outside a running search.
        public void WriteActionMask(Span<bool> mask)
        {
            if (mask.Length != CastleMove.IndexedActionCount)
                throw new ArgumentException("The action mask must have 70 entries.", nameof(mask));
            mask.Clear();
            if (snapshot.IsTerminal || snapshot.IsChance) return;
            int count = snapshot.WriteMoves(forcedMoves, pruneRewards:false);
            for (int i = 0; i < count; i++)
            {
                int index = forcedMoves[i].ActionIndex;
                if (index >= 0) mask[index] = true;
            }
        }

        public void PlanTurn(int seed, List<CastleMove> plan, CancellationToken cancellation = default,
            int? iterations = null, int? milliseconds = null)
        {
            cancellation.ThrowIfCancellationRequested();
            var state = snapshot.State;
            int time = milliseconds ?? preset.MillisecondsFor(state.round);
            int visits = iterations ?? preset.IterationsFor(state.round);
            EndgameAlgorithm = null;
            EndgameNodes = 0;
            EndgameDepth = 0;
            CompletedIterations = 0;
            LastMctsMove = default;
            plan.Clear();
            if (UsesEndgameSearch() && TryPlanEndgame(plan,visits,ref time,cancellation)) return;

            bool proveFourth = UsesFourthHandReview(visits,time);
            long fourthDeadline = proveFourth ? Stopwatch.GetTimestamp() + (long)(time*(Stopwatch.Frequency/1000.0)) : 0;
            int mctsCap = preset.fourthHandMctsMilliseconds > 0 ? preset.fourthHandMctsMilliseconds : FourthHandMctsMilliseconds;
            int mctsTime = proveFourth ? Math.Min(mctsCap,time/2) : time;
            PlanMctsTurn(seed,plan,cancellation,visits,mctsTime);
            if (proveFourth && plan.Count > 0 && EndsTurn(plan[^1]))
            {
                PlanObserver?.Invoke(PlanStage.BeforeFourthHandProof,plan);
                var placementOrder = preset.orderFourthHandPlacements ? ReadFourthHandPlacementOrder() : null;
                var proof = endgame.ProveFourthHand(state,plan,fourthDeadline,cancellation,placementOrder:placementOrder);
                EndgameAlgorithm = proof switch
                {
                    CastleEndgameSearch.FourthHandProof.Exact => "fourth-hand-exact",
                    CastleEndgameSearch.FourthHandProof.Improved => "fourth-hand-improved",
                    _ => "fourth-hand-mcts"
                };
                EndgameNodes = endgame.Nodes;
                EndgameDepth = endgame.CompletedDepth;
            }
        }

        void PlanMctsTurn(int seed, List<CastleMove> plan, CancellationToken cancellation, int visits, int time)
        {
            var state = snapshot.State;
            var weights = preset.ForRound(state.round);
            bool canReview = turnReview != null && preset.PlansResourceUse(weights) && visits > 0 &&
                state.phase == Phase.Playing && !state.placed && state.tasks.Count == 0;
            bool reviewDevelopment = canReview && CastleTurnReview.CanReviewDevelopment(state);
            int reviewTime = canReview ? (reviewDevelopment ? Math.Min(500,time/6) : Math.Min(160,time/10)) : 0;
            long deadline = canReview && time > 0
                ? Stopwatch.GetTimestamp() + (long)(time * (Stopwatch.Frequency/1000.0)) : long.MaxValue;
            planningRoot.CopyFrom(snapshot);
            int player = planningRoot.PlayerToMove;
            while (!planningRoot.IsTerminal && !planningRoot.IsChance && planningRoot.PlayerToMove == player)
            {
                cancellation.ThrowIfCancellationRequested();
                if (planningRoot.WriteMoves(forcedMoves) != 1)
                {
                    if (search.TryFindMove(planningRoot, visits, seed, out var first,
                        !preset.Omniscient, time - reviewTime, cancellation))
                    {
                        LastMctsMove = first;
                        search.AppendPlan(planningRoot, first, plan, EndsTurn, MaxPlanMoves, cancellation);
                        PlanObserver?.Invoke(PlanStage.Mcts,plan);
                        turnPlan.DeferExchanges(snapshot, plan, cancellation);
                        PlanObserver?.Invoke(PlanStage.ExchangeDeferral,plan);
                        if (canReview && (reviewTime > 0 || time == 0))
                        {
                            long reviewDeadline = time == 0 ? deadline : Math.Min(deadline,
                                Stopwatch.GetTimestamp() + (long)(reviewTime * (Stopwatch.Frequency/1000.0)));
                            long developmentDeadline = time == 0 ? deadline : Math.Min(reviewDeadline,
                                Stopwatch.GetTimestamp() + (long)(reviewTime*.9*(Stopwatch.Frequency/1000.0)));
                            bool changed = reviewDevelopment && turnReview.ReviewDevelopment(snapshot,plan,weights,seed,
                                developmentDeadline,cancellation);
                            if (changed)
                                PlanObserver?.Invoke(PlanStage.DevelopmentReview,plan);
                            else
                            {
                                turnReview.ReviewResourceUse(snapshot,plan,weights,seed,reviewDeadline,cancellation);
                                PlanObserver?.Invoke(PlanStage.ResourceReview,plan);
                            }
                        }
                    }
                    CompletedIterations = search.CompletedIterations;
                    return;
                }
                CastleMove move = forcedMoves[0];
                plan.Add(move);
                if (EndsTurn(move) || plan.Count >= MaxPlanMoves) return;
                planningRoot.Apply(move);
            }
        }

        bool UsesFourthHandReview(int visits, int milliseconds)
        {
            var state = snapshot.State;
            return preset.finalRoundSearch == "placement" && visits > 0 && milliseconds > 1 &&
                state.round == State.RoundCount && state.phase == Phase.Playing && state.turn == 3 && !snapshot.IsChance;
        }

        bool UsesEndgameSearch()
        {
            var state = snapshot.State;
            return endgame != null && state.round == State.RoundCount && state.phase == Phase.Playing && !snapshot.IsChance &&
                (preset.finalRoundSearch == "minimax" || CanProveEndgame(state));
        }

        static bool CanProveEndgame(State state) => state.turn >= 2*state.players.Length;

        bool TryPlanEndgame(List<CastleMove> plan, int visits, ref int time, CancellationToken cancellation)
        {
            var state = snapshot.State;
            if (preset.finalRoundSearch == "placement")
            {
                endgame.PlanByPlacement(state,plan,cancellation);
                EndgameNodes = endgame.Nodes;
                EndgameAlgorithm = "placement-minimax";
                return true;
            }
            if (preset.finalRoundSearch == "exact")
            {
                if (!endgame.TryPlan(state,plan,true,int.MaxValue,long.MaxValue,cancellation))
                    throw new InvalidOperationException("Could not complete the exact endgame plan.");
                EndgameNodes = endgame.Nodes;
                EndgameAlgorithm = "alpha-beta";
                return true;
            }

            long started = Stopwatch.GetTimestamp();
            int nodes = checked(visits*32);
            bool minimax = preset.finalRoundSearch == "minimax";
            bool unlimited = time == 0;
            int allowance = Math.Min(2500,time/3);
            int exactNodes = minimax ? nodes/3 : nodes;
            bool tryExact = CanProveEndgame(state) && exactNodes > 0 && (unlimited || allowance > 0);
            if (tryExact)
            {
                bool solved = endgame.TryPlan(state,plan,true,exactNodes,Deadline(allowance),cancellation);
                EndgameNodes = endgame.Nodes;
                if (solved)
                {
                    EndgameAlgorithm = "alpha-beta";
                    return true;
                }
            }

            if (minimax)
            {
                endgame.TryPlan(state,plan,false,nodes-EndgameNodes,Deadline(time),cancellation);
                EndgameNodes += endgame.Nodes;
                EndgameDepth = endgame.CompletedDepth;
                EndgameAlgorithm = "minimax";
                return true;
            }

            if (tryExact)
            {
                EndgameAlgorithm = "mcts-fallback";
                if (time > 0)
                    time = Math.Max(1,time-(int)Math.Ceiling((Stopwatch.GetTimestamp()-started)*(1000.0/Stopwatch.Frequency)));
            }
            return false;

            long Deadline(int limit) => unlimited ? long.MaxValue : started + (long)(limit*(Stopwatch.Frequency/1000.0));
        }
    }

    internal sealed class CastleSimulation : IMctsState<CastleSimulation, CastleMove>
    {
        readonly Rules rules;
        readonly AiPreset preset;
        readonly CastleHeuristics estimates;
        readonly CastleDeploymentChoices deploymentChoices;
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
            deploymentChoices = new CastleDeploymentChoices(rules);
        }
        public void CopyFrom(CastleSimulation source)
        {
            State.CopyFrom(source.State);
            estimates.ResetOpponentChoices();
        }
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
            => WriteMoves(destination, pruneRewards:true);

        internal int WriteMoves(CastleMove[] destination, bool pruneRewards)
        {
            estimates.ResetOpponentChoices();
            rules.FillChoices(choices);
            deploymentChoices.Filter(choices);
            if (pruneRewards) estimates.PruneRewardChoices(choices);
            if (choices.Count > destination.Length) throw new InvalidOperationException("Legal move buffer exceeded.");
            for (int i = 0; i < choices.Count; i++) destination[i] = new CastleMove(choices[i]);
            return choices.Count;
        }
        public void Apply(CastleMove move)
        {
            rules.ApplySimulation(move.Id, !preset.Omniscient);
            estimates.ResetOpponentChoices();
        }
        internal bool TryApply(CastleMove move, out CastleMove legalMove, bool enforceDeployment = false)
        {
            rules.FillChoices(choices);
            if (enforceDeployment) deploymentChoices.Filter(choices);
            foreach (var choice in choices)
            {
                if (choice.id != move.Id) continue;
                legalMove = new CastleMove(choice);
                Apply(legalMove);
                return true;
            }
            legalMove = default;
            return false;
        }
        internal void Score(int seat, Score score) => rules.ScorePlayer(seat, score);
        internal double GardenIncome(int seat) => estimates.GardenOutlook(State.players[seat],seat);
        internal double DevelopmentOutlook(int seat) => estimates.DevelopmentOutlook(seat);
        internal bool HasContinuation(bool rollout) => estimates.HasContinuation(rollout);
        internal double ContinuationAdjustment(CastleMove move, bool thorough = true) =>
            estimates.ContinuationAdjustment(move, thorough);
        public double MoveValue(CastleMove move) => estimates.MoveValue(move);

        internal double PlacementOrderBonus(CastleMove move)
        {
            var policy = preset.placementPolicy;
            if (policy == null || State.round < policy.startRound || !move.Is("place")) return 0;
            foreach (var die in State.bridge)
                if (die.id == move.First)
                {
                    var space = State.spaces[move.Second];
                    return policy.Bonus(space.id,rules.Difference(die,space),move.IsLeftEndpoint,rules.Current);
                }
            return 0;
        }
        public void Evaluate(double[] utilities) => estimates.Evaluate(utilities);
    }
}

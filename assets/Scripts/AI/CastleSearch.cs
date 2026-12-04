using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        const int MaxPlanMoves = 128;
        const int FourthHandMctsMilliseconds = 2500;
        const int DuelPriorMilliseconds = 1500;
        readonly AiPreset preset;
        readonly MctsSearch<CastleSimulation, CastleMove> search;
        readonly CastleSimulation snapshot, planningRoot;
        readonly CastleTurnPlan turnPlan;
        readonly CastleTurnReview turnReview;
        readonly CastleEndgameSearch endgame;
        readonly CastleDuelSearch duelSearch;
        readonly CastleDuelPrior duelPrior;
        readonly CastlePublicEndgame publicEndgame;
        readonly List<CastleDuelTurn.Placement> duelCandidates=new List<CastleDuelTurn.Placement>(CastleDuelPrior.CandidateCount);
        readonly CastlePositionKeys positionKeys = new CastlePositionKeys();
        readonly CastleMove[] forcedMoves = new CastleMove[512];
        static readonly Func<CastleMove, bool> EndsTurn = move => move.Is("confirm");

        public CastleSearch(AiPreset preset, int players) : this(preset, players, true) { }

        internal CastleSearch(AiPreset preset, int players, bool mergePositions)
        {
            preset.Validate(AiPreset.Key(preset.Omniscient ? SeatControl.Strong : SeatControl.Weak, players));
            if (preset.publicDuelPolicy && preset.DuelPolicy == null)
                throw new ArgumentException("Public duel search requires a trained policy model.", nameof(preset));
            this.preset = preset.Copy();
            snapshot = new CastleSimulation(players, this.preset);
            planningRoot = new CastleSimulation(players, this.preset);
            turnPlan = new CastleTurnPlan(players, this.preset, positionKeys);
            if (preset.publicDuelSearch) publicEndgame = new CastlePublicEndgame(this.preset);
            if (!string.IsNullOrEmpty(this.preset.finalRoundSearch))
                endgame = new CastleEndgameSearch(this.preset);
            if (preset.duelSearchMilliseconds>0)
            {
                if (preset.DuelPolicy==null || preset.DuelValue==null)
                    throw new ArgumentException("Duel search requires both trained models.",nameof(preset));
                var ordering=preset.duelOrdering=="heuristic" ? DuelOrdering.Heuristic :
                    preset.duelOrdering=="diverse" ? DuelOrdering.Diverse : DuelOrdering.Mixed;
                duelSearch=new CastleDuelSearch(this.preset,preset.DuelPolicy,
                    preset.duelHeuristicLeaves ? null : preset.DuelValue,ordering);
                if (preset.duelSelfishPrior) duelPrior=new CastleDuelPrior(this.preset);
            }
            if (Array.Exists(this.preset.rounds, this.preset.PlansResourceUse))
                turnReview = new CastleTurnReview(players, this.preset, positionKeys);
            search = new MctsSearch<CastleSimulation, CastleMove>(
                () => new CastleSimulation(players, this.preset), players, 512, preset.treeDepth,
                preset.rolloutSteps, preset.exploration, preset.noiseProbability, preset.noiseAmplitude,
                mergePositions ? simulation => this.preset.publicDuelSearch ? positionKeys.ReadPublicDuel(simulation.State) :
                    positionKeys.Read(simulation.State, this.preset.Omniscient) : null,
                EndsTurn, (simulation, choice, alternative) => choice.Is("confirm") && alternative.Is("trade") &&
                    turnPlan.CanDeferAtConfirmation(simulation, alternative, choice),
                (simulation, rollout) => simulation.HasContinuation(rollout),
                (simulation, move) => simulation.ContinuationAdjustment(move, thorough:false),
                (simulation, move) => simulation.ContinuationAdjustment(move),
                chanceKey: publicEndgame == null ? null : simulation => positionKeys.ReadPublicDuel(simulation.State),
                solveLeaf: publicEndgame == null ? null : SolvePublicLeaf,
                rolloutMoves: publicEndgame == null ? null : (simulation,moves) =>
                    simulation.WriteMoves(moves,rollout:true),
                expansionPrior: preset.publicDuelPolicy ? (simulation, move) => simulation.PlacementPrior(move) : null);
        }

        // Call on the owner thread. Search only touches its private copy thereafter.
        public void Capture(State live)
        {
            snapshot.State.CopyFrom(live,includeHidden:!preset.publicDuelSearch);
            if (preset.publicDuelSearch) Rules.ReconstructDuelCardPools(snapshot.State);
            else if (!preset.Omniscient) snapshot.ForgetHiddenOrder();
        }

        public bool TryFindMove(int seed, out CastleMove move, CancellationToken cancellation = default,
            int? iterations = null, int? milliseconds = null)
        {
            int round = snapshot.State.round;
            if (publicEndgame != null || UsesDuelSearch(milliseconds) || UsesEndgameSearch() || UsesFourthHandReview(iterations ?? preset.IterationsFor(round),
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
        internal string EndgameAlgorithm { get; private set; }
        internal int EndgameNodes { get; private set; }
        internal int EndgameDepth { get; private set; }
        internal DuelSearchStats DuelStats { get; private set; }
        internal int TranspositionHits => search.TranspositionHits;
        internal int MaximumDepth => search.MaximumDepth;
        internal double? PublicWinProbability { get; private set; }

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
            int? iterations = null, int? milliseconds = null, bool unlimitedDuel = false)
        {
            cancellation.ThrowIfCancellationRequested();
            var state = snapshot.State;
            int time = milliseconds ?? preset.MillisecondsFor(state.round);
            int visits = iterations ?? preset.IterationsFor(state.round);
            EndgameAlgorithm = null;
            EndgameNodes = 0;
            EndgameDepth = 0;
            DuelStats = null;
            PublicWinProbability = null;
            CompletedIterations = 0;
            plan.Clear();
            if (publicEndgame != null)
            {
                PlanPublicDuel(seed,plan,visits,milliseconds,unlimitedDuel,cancellation);
                return;
            }
            bool stagedSearch=unlimitedDuel || milliseconds != 0;
            bool stagedEndgame=stagedSearch && (UsesMidgameSearch(state) ||
                UsesSelfishPriorPhase(state) && CastleDuelTurn.AtPlacement(state));
            if (!stagedEndgame && UsesEndgameSearch() && TryPlanEndgame(plan,visits,ref time,cancellation))
            {
                if (preset.duelFullSearch && state.round == 2 && duelSearch.BoundaryValue.SupportsLaterHands &&
                    stagedSearch)
                    RefineDuel(plan,14,DuelDeadline(DuelTime(milliseconds,unlimitedDuel)),cancellation);
                return;
            }

            if (preset.duelFullSearch && stagedSearch)
            {
                PlanFullDuel(seed,plan,visits,DuelTime(milliseconds,unlimitedDuel),milliseconds == null,cancellation);
                return;
            }

            if (UsesDuelSearch(unlimitedDuel ? null : milliseconds))
            {
                PlanDuel(seed,plan,visits,DuelTime(milliseconds,unlimitedDuel),cancellation);
                return;
            }

            bool proveFourth = UsesFourthHandReview(visits,time);
            if (proveFourth) time=Math.Min(time,30000);
            long fourthDeadline = proveFourth ? Stopwatch.GetTimestamp() + (long)(time*(Stopwatch.Frequency/1000.0)) : 0;
            int mctsTime = proveFourth ? Math.Min(FourthHandMctsMilliseconds,time/2) : time;
            PlanMctsTurn(seed,plan,cancellation,visits,mctsTime);
            if (proveFourth && plan.Count > 0 && EndsTurn(plan[^1]))
            {
                bool proved = endgame.TryProveFourthHand(state,plan,fourthDeadline,cancellation);
                EndgameAlgorithm = proved ? "fourth-hand-exact" : "fourth-hand-mcts";
                EndgameNodes = endgame.Nodes;
                EndgameDepth = endgame.CompletedDepth;
            }
        }

        void PlanPublicDuel(int seed,List<CastleMove> plan,int visits,int? milliseconds,bool unlimited,CancellationToken token)
        {
            var state = snapshot.State;
            if (snapshot.IsChance || snapshot.IsTerminal) return;
            publicEndgame.Clear();
            int time = unlimited ? 0 : milliseconds ?? 0;
            long deadline = DuelDeadline(time);
            bool endgame = state.round == State.RoundCount && state.phase == Phase.Playing && state.turn >= 3;
            if (endgame && visits > 0)
            {
                int limit = unlimited || !milliseconds.HasValue ? int.MaxValue :
                    (int)Math.Min(4_000_000L,visits*64L);
                long stop = time > 1 ? DuelDeadline(time-time/4) : deadline;
                if (publicEndgame.TryPlan(state,plan,stop,limit,token,out double probability))
                {
                    EndgameAlgorithm = "public-expectiminimax";
                    EndgameNodes = publicEndgame.Nodes;
                    EndgameDepth = 19-CastleDuelTurn.Hand(state);
                    PublicWinProbability = probability;
                    return;
                }
                EndgameNodes = publicEndgame.Nodes;
                if (time > 0) time = Math.Max(1,(int)((deadline-Stopwatch.GetTimestamp())*
                    (1000.0/Stopwatch.Frequency)));
            }
            PlanMctsTurn(seed,plan,token,visits,time);
            EndgameAlgorithm = "public-mcts";
        }

        bool SolvePublicLeaf(CastleSimulation simulation,double[] utilities,long deadline,CancellationToken token)
        {
            var state = simulation.State;
            if (state.phase != Phase.Playing || state.round != State.RoundCount || state.turn < 4 ||
                !publicEndgame.TryValue(state,deadline,96,token,out double value)) return false;
            utilities[0] = 2*value-1;
            utilities[1] = -utilities[0];
            return true;
        }

        int DuelTime(int? milliseconds, bool unlimited)
        {
            if (unlimited) return 0;
            int limit=UsesMidgameSearch(snapshot.State) ? preset.duelMidgameMilliseconds :
                preset.duelSearchMilliseconds;
            return Math.Min(milliseconds ?? limit,limit);
        }

        static long DuelDeadline(int time) => time == 0 ? long.MaxValue :
            Stopwatch.GetTimestamp()+(long)(Stopwatch.Frequency*(time/1000.0));

        void PlanFullDuel(int seed,List<CastleMove> plan,int visits,int time,bool live,CancellationToken cancellation)
        {
            var state=snapshot.State;
            int hand=CastleDuelTurn.Hand(state);
            bool midgame=UsesMidgameSearch(state);
            bool separateBudgets=live && !midgame;
            long deadline=separateBudgets ? long.MaxValue : DuelDeadline(time);
            int preview=time==0 || live && hand==16 ? 3000 : separateBudgets ? time : Math.Max(1,time/2);
            if (UsesDuelSearch(null)) PlanDuel(seed,plan,visits,preview,cancellation);
            else PlanMctsTurn(seed,plan,cancellation,visits,Math.Min(preview,preset.MillisecondsFor(state.round)));

            if (hand==16)
            {
                if (endgame.TryProveFourthHand(state,plan,live ? long.MaxValue : deadline,cancellation,winOnly:true))
                {
                    EndgameAlgorithm="duel-win-proof";
                    EndgameDepth=endgame.CompletedDepth;
                }
                EndgameNodes+=endgame.Nodes;
                return;
            }

            int boundary=state.round==3 || midgame && hand>=11 ? 19 :
                !midgame && state.round==2 && duelSearch.BoundaryValue.SupportsLaterHands ? 14 : 13;
            RefineDuel(plan,boundary,separateBudgets ? DuelDeadline(time) : deadline,cancellation);
        }

        void RefineDuel(List<CastleMove> plan,int boundary,long deadline,CancellationToken cancellation)
        {
            var value=boundary==19 ? null : duelSearch.BoundaryValue;
            if (endgame.TryPlanFullDuel(snapshot.State,plan,boundary,value,deadline,cancellation))
            {
                EndgameAlgorithm=boundary==19 ? "duel-win-proof" : "duel-full-boundary";
                EndgameDepth=endgame.CompletedDepth;
            }
            EndgameNodes+=endgame.Nodes;
        }

        bool UsesDuelSearch(int? milliseconds)
        {
            var state=snapshot.State;
            return duelSearch!=null && (!milliseconds.HasValue || milliseconds.Value>0) &&
                (CastleDuelTurn.AtPlacement(state) && CastleDuelTurn.Hand(state)<=15 ||
                    state.phase==Phase.RoundEnd && !snapshot.IsChance || UsesSelfishPriorPhase(state) ||
                    UsesMidgameSearch(state));
        }

        bool UsesMidgameSearch(State state) => preset.duelMidgameMilliseconds>0 &&
            state.phase==Phase.Playing && CastleDuelTurn.Hand(state) is >=10 and <=12;

        bool UsesSelfishPriorPhase(State state) => duelPrior!=null && state.phase==Phase.Playing &&
            CastleDuelTurn.Hand(state) is >=7 and <=16 && !snapshot.IsChance;

        void PlanDuel(int seed,List<CastleMove> plan,int visits,int time,CancellationToken cancellation)
        {
            var state=snapshot.State;
            bool midgame=UsesMidgameSearch(state);
            bool anchor=state.round<State.RoundCount && !midgame;
            int width=state.round==1 ? 3 : 5;
            int rootWidth=state.round==1 ? 6 : 8;
            long start=Stopwatch.GetTimestamp();
            long deadline=time==0 ? long.MaxValue : start+(long)(Stopwatch.Frequency*(time/1000.0));
            long softStop=time==0 || preset.duelWidenMilliseconds==0 ? deadline :
                start+(long)(Stopwatch.Frequency*(Math.Min(time,preset.duelWidenMilliseconds)/1000.0));
            int fallbackBudget=Math.Min(3000,Math.Max(1,time/8));
            long firstStop=time==0 ? deadline : deadline-(long)(Stopwatch.Frequency*(fallbackBudget/1000.0));
            List<CastleDuelTurn.Placement> prior=null;
            double priorMilliseconds=0;
            int priorNodes=0, priorScoredRoots=0;
            if (UsesSelfishPriorPhase(state) && CastleDuelTurn.AtPlacement(state))
            {
                int hand=CastleDuelTurn.Hand(state);
                bool priorUsesValue=hand<=9 || midgame && hand==10;
                long priorStop=deadline;
                if (time>0 && hand<=15)
                {
                    int priorLimit=hand switch
                    {
                        10 when !priorUsesValue => 25000,
                        11 => 6000,
                        12 => 3000,
                        _ => DuelPriorMilliseconds
                    };
                    int allowance=Math.Min(priorLimit,Math.Max(1,time/2));
                    priorStop=Math.Min(deadline,start+Stopwatch.Frequency*allowance/1000);
                }
                duelPrior.TryRank(state,duelCandidates,plan,priorStop,cancellation,
                    priorUsesValue ? duelSearch.BoundaryValue : null);
                if (duelCandidates.Count>0)
                {
                    prior=duelCandidates;
                    rootWidth=prior.Count;
                }
                if (plan.Count>0) firstStop=deadline;
                priorMilliseconds=CastleDuelSearch.Elapsed(start);
                priorNodes=duelPrior.Nodes;
                priorScoredRoots=duelPrior.ScoredRoots;
            }
            double fallback=0;
            if (duelSearch.TryPlan(state,plan,deadline,cancellation,anchor,width,rootWidth,softStop,firstStop:firstStop,prior:prior))
                EndgameAlgorithm=anchor ? "duel-anchor" : "duel-terminal";
            else if (plan.Count>0) EndgameAlgorithm="duel-prior";
            else
            {
                long fallbackStart=Stopwatch.GetTimestamp();
                int remaining=Math.Max(1,(int)(time-CastleDuelSearch.Elapsed(start)));
                PlanMctsTurn(seed,plan,cancellation,visits,Math.Min(fallbackBudget,remaining));
                fallback=CastleDuelSearch.Elapsed(fallbackStart);
                EndgameAlgorithm="duel-mcts";
            }
            EndgameNodes=duelSearch.Nodes;
            EndgameDepth=duelSearch.CompletedDepth;
            DuelStats=duelSearch.Stats(fallback);
            DuelStats.PriorMilliseconds=priorMilliseconds;
            DuelStats.PriorNodes=priorNodes;
            DuelStats.PriorCandidates=prior?.Count ?? 0;
            DuelStats.PriorScoredRoots=priorScoredRoots;
            if (DuelStats.Passes>0) DuelStats.FirstMilliseconds+=priorMilliseconds;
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
                        !preset.Omniscient && !preset.publicDuelSearch, time - reviewTime, cancellation))
                    {
                        search.AppendPlan(planningRoot, first, plan, EndsTurn, MaxPlanMoves, cancellation);
                        turnPlan.DeferExchanges(snapshot, plan, cancellation);
                        if (canReview && (reviewTime > 0 || time == 0))
                        {
                            long reviewDeadline = time == 0 ? deadline : Math.Min(deadline,
                                Stopwatch.GetTimestamp() + (long)(reviewTime * (Stopwatch.Frequency/1000.0)));
                            long developmentDeadline = time == 0 ? deadline : Math.Min(reviewDeadline,
                                Stopwatch.GetTimestamp() + (long)(reviewTime*.9*(Stopwatch.Frequency/1000.0)));
                            bool changed = reviewDevelopment && turnReview.ReviewDevelopment(snapshot,plan,weights,seed,
                                developmentDeadline,cancellation);
                            if (!changed)
                                turnReview.ReviewResourceUse(snapshot,plan,weights,seed,reviewDeadline,cancellation);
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
            if (endgame == null || snapshot.IsChance) return false;
            if (state.round == 2 && duelSearch != null)
                return state.phase == Phase.RoundEnd || state.phase == Phase.Playing && CanProveEndgame(state);
            return state.round == State.RoundCount && state.phase == Phase.Playing &&
                (preset.finalRoundSearch == "minimax" || CanProveEndgame(state));
        }

        static bool CanProveEndgame(State state) =>
            state.turn >= (state.round == 2 ? 3*state.players.Length-1 : 2*state.players.Length);

        bool TryPlanEndgame(List<CastleMove> plan, int visits, ref int time, CancellationToken cancellation)
        {
            var state = snapshot.State;
            if (preset.finalRoundSearch == "placement")
            {
                if (state.round == 2)
                {
                    endgame.PlanToValueBoundary(state,plan,duelSearch.BoundaryValue,cancellation);
                    EndgameDepth = 13-CastleDuelTurn.Hand(state);
                    EndgameAlgorithm = "duel-anchor-exact";
                }
                else
                {
                    endgame.PlanByPlacement(state,plan,cancellation);
                    EndgameAlgorithm = "placement-minimax";
                }
                EndgameNodes = endgame.Nodes;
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
        CastleDuelPolicy placementPolicy;
        double placementPolicyMean;
        bool placementPolicyReady;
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
        public void ResolveChance(Random random)
        {
            if (!preset.publicDuelSearch) rules.ResolveSimulationChance();
            else
            {
                var pool = rules.PendingRefillPool;
                if (pool == null) rules.RollPublicRound(random);
                else rules.ResolvePublicRefill(random.Next(pool.Count));
                estimates.ResetOpponentChoices();
            }
        }
        public int WriteMoves(CastleMove[] destination)
            => WriteMoves(destination, pruneRewards:true);

        internal int WriteMoves(CastleMove[] destination, bool pruneRewards = true, bool rollout = false)
        {
            estimates.ResetOpponentChoices();
            placementPolicyReady = false;
            rules.FillChoices(choices);
            if (!preset.publicDuelSearch || rollout)
            {
                deploymentChoices.Filter(choices);
                if (pruneRewards) estimates.PruneRewardChoices(choices);
            }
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
        internal void WriteDuelFeatures(int seat,float[] features,Score score,bool includeHidden=true) =>
            CastleDuelFeatures.Write(rules,seat,features,score,includeHidden);
        internal double EvaluateDuelValue(CastleDuelValue value,int seat) => value.Evaluate(rules,estimates,seat);
        internal int PlacementDifference(CastleMove move)
        {
            foreach (var die in State.bridge)
                if (die.id==move.First) return rules.Difference(die,State.spaces[move.Second]);
            throw new ArgumentException("Placement die is absent.",nameof(move));
        }
        internal double GardenIncome(int seat) => estimates.GardenOutlook(State.players[seat],seat);
        internal double DevelopmentOutlook(int seat) => estimates.DevelopmentOutlook(seat);
        internal bool HasContinuation(bool rollout) => estimates.HasContinuation(rollout);
        internal double ContinuationAdjustment(CastleMove move, bool thorough = true) =>
            estimates.ContinuationAdjustment(move, thorough);
        public double MoveValue(CastleMove move) => estimates.MoveValue(move);
        internal double PlacementValue(CastleMove move) => estimates.MoveValue(move,out _,out _,assessOpponent:false);

        // Called for the legal moves written by WriteMoves at this decision.
        internal double PlacementPrior(CastleMove move)
        {
            if (!move.Is("place")) return 0;
            if (!placementPolicyReady)
            {
                placementPolicy ??= new CastleDuelPolicy();
                placementPolicy.Predict(this, preset.DuelPolicy, includeHidden: false);
                double sum = 0;
                int placements = 0;
                foreach (var choice in choices)
                {
                    if (choice.bridgeEndpoint < 0) continue;
                    sum += placementPolicy[new CastleMove(choice).ActionIndex];
                    placements++;
                }
                // Center over legal placements so a common shift does not bias exchanges.
                placementPolicyMean = sum / placements;
                placementPolicyReady = true;
            }
            return (placementPolicy[move.ActionIndex] - placementPolicyMean) / CastleDuelTurn.PlacementHeuristicWeight;
        }

        internal const int PublicValueInputs = 4;
        readonly double[] publicValueFeatures = new double[PublicValueInputs];

        internal void WritePublicValueFeatures(double[] features)
        {
            estimates.Evaluate(features);
            double utility = Math.Min(.999999,Math.Max(-.999999,features[0]));
            features[0] = .5*Math.Log((1+utility)/(1-utility));
            Score(0,terminalScore);
            int score = terminalScore.total;
            Score(1,terminalScore);
            features[1] = (score-terminalScore.total)/12.0;
            features[2] = 0;
            if (State.phase == Phase.Playing)
                for (int turn = State.turn+(State.placed ? 1 : 0); turn < 6; turn++)
                    features[2] += State.order[turn%2] == 0 ? 1 : -1;
            features[3] = 0;
            for (int seat = 0; seat < 2; seat++)
                foreach (int garden in State.players[seat].gardeners)
                    if (garden >= 0) features[3] += seat == 0 ? 1 : -1;
        }

        public void Evaluate(double[] utilities)
        {
            bool calibrated = preset.publicDuelValue != null && preset.publicDuelValue.Length > 0;
            if (!preset.publicDuelSearch || (!IsTerminal && !calibrated))
            {
                estimates.Evaluate(utilities);
                return;
            }
            if (!IsTerminal)
            {
                WritePublicValueFeatures(publicValueFeatures);
                int offset = (State.round-1)*PublicValueInputs;
                double logit = 0;
                for (int i = 0; i < PublicValueInputs; i++) logit += publicValueFeatures[i]*preset.publicDuelValue[offset+i];
                utilities[0] = Math.Tanh(logit*.5);
                utilities[1] = -utilities[0];
                return;
            }
            Score(0,terminalScore);
            int first = terminalScore.total;
            Score(1,terminalScore);
            utilities[0] = first == terminalScore.total ? State.order[0] == 0 ? 1 : -1 :
                Math.Sign(first-terminalScore.total);
            utilities[1] = -utilities[0];
        }

        readonly Score terminalScore = new();
    }
}

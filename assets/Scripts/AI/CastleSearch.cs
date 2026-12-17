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
        internal readonly SealExchange Exchange;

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
            Exchange = choice.exchange;
            if (choice.bridgeEndpoint < 0) return;
            int slot = choice.target < 8 ? choice.target : 8 + (choice.target - 8) % 3;
            indexPlusOne = choice.bridgeEndpoint * PlacementSlots + slot + 1;
        }

        // Follow-up choices other than trades use their rule command IDs.
        public int ActionIndex => indexPlusOne - 1;
        internal int BridgeEndpoint => ActionIndex < 0 ? -1 : ActionIndex / PlacementSlots;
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
        const int GameDuelAnalysisMilliseconds = 2000;
        readonly AiPreset preset;
        readonly MctsSearch<CastleSimulation, CastleMove> search;
        readonly CastleSimulation snapshot, planningRoot;
        readonly CastleTurnPlan turnPlan;
        readonly CastleTurnReview turnReview;
        readonly CastleEndgameSearch endgame;
        readonly CastleDuelSearch duelSearch;
        readonly CastleDuelMcts duelMcts;
        readonly CastleDuelPrior duelPrior;
        readonly CastlePublicEndgame publicEndgame;
        readonly CastleAnalysisGoals analysisGoals;
        readonly List<CastleDuelTurn.Placement> duelCandidates=new List<CastleDuelTurn.Placement>(CastleDuelPrior.CandidateCount);
        readonly List<CastleMove> proofPlan=new List<CastleMove>();
        readonly CastlePositionKeys positionKeys = new CastlePositionKeys();
        readonly bool gameActions;
        readonly bool gameDuelAnalysis;
        readonly CastleMove[] forcedMoves = new CastleMove[512];
        readonly Score analysisScore = new Score();
        static readonly Func<CastleMove, bool> EndsTurn = move => move.Is("confirm");

        public CastleSearch(AiPreset preset, int players) : this(preset, players, true) { }

        internal static CastleSearch ForGame(AiPreset preset, int players) =>
            new CastleSearch(preset,players,mergePositions:true,gameActions:true);

        internal static CastleSearch ForAnalysis(AiPreset preset, DuelGoal ownGoal, DuelGoal opponentGoal) =>
            new CastleSearch(preset,2,mergePositions:true,simplifyActions:true,ownGoal:ownGoal,opponentGoal:opponentGoal);

        internal CastleSearch(AiPreset preset, int players, bool mergePositions, bool simplifyActions = false,
            bool gameActions = false, DuelGoal ownGoal = DuelGoal.Normal, DuelGoal opponentGoal = DuelGoal.Normal)
        {
            preset.Validate(AiPreset.Key(preset.Omniscient ? SeatControl.Strong : SeatControl.Weak, players));
            if (preset.publicDuelPolicy && preset.DuelPolicy == null)
                throw new ArgumentException("Public duel search requires a trained policy model.", nameof(preset));
            this.preset = preset.Copy();
            this.gameActions = gameActions;
            gameDuelAnalysis = gameActions && players == 2 && !preset.Omniscient &&
                !preset.publicDuelSearch && !preset.publicDuelPolicy;
            if (gameActions) this.preset.SimplifyForSeat = seat => seat == snapshot.PlayerToMove;
            snapshot = new CastleSimulation(players, this.preset, simplifyActions);
            if (ownGoal != DuelGoal.Normal || opponentGoal != DuelGoal.Normal)
                analysisGoals = new CastleAnalysisGoals(ownGoal,opponentGoal,this.preset,simplifyActions);
            planningRoot = new CastleSimulation(players, this.preset, simplifyActions);
            turnPlan = new CastleTurnPlan(players, this.preset, positionKeys, combineCardRewards:gameDuelAnalysis);
            if (preset.publicDuelSearch) publicEndgame = new CastlePublicEndgame(this.preset);
            if (!string.IsNullOrEmpty(this.preset.finalRoundSearch))
                endgame = new CastleEndgameSearch(this.preset);
            if (preset.duelSearchMilliseconds>0)
            {
                if (preset.DuelPolicy==null || preset.DuelValue==null)
                    throw new ArgumentException("Duel search requires both trained models.",nameof(preset));
                if (preset.duelHand13Policy && preset.Hand13Policy==null)
                    throw new ArgumentException("Duel search requires a hand 13 policy model.",nameof(preset));
                var ordering=preset.duelOrdering=="heuristic" ? DuelOrdering.Heuristic :
                    preset.duelOrdering=="diverse" ? DuelOrdering.Diverse : DuelOrdering.Mixed;
                duelSearch=new CastleDuelSearch(this.preset,preset.DuelPolicy,
                    preset.duelHeuristicLeaves ? null : preset.DuelValue,ordering);
                if (preset.duelCandidateMcts) duelMcts=new CastleDuelMcts(this.preset,duelSearch.BoundaryValue,ordering);
                if (preset.duelOpeningPriorOnly || preset.duelSelfishPrior || preset.duelDraftSearch)
                    duelPrior=new CastleDuelPrior(this.preset);
            }
            if (Array.Exists(this.preset.rounds, this.preset.PlansResourceUse))
                turnReview = new CastleTurnReview(players, this.preset, positionKeys);
            search = new MctsSearch<CastleSimulation, CastleMove>(
                () => new CastleSimulation(players, this.preset, simplifyActions, analysisGoals:analysisGoals),
                players, 512, preset.treeDepth,
                preset.rolloutSteps, preset.exploration, preset.noiseProbability, preset.noiseAmplitude,
                mergePositions ? simulation => this.preset.Omniscient ? positionKeys.Read(simulation.State,includeHidden:true) :
                    positionKeys.ReadPublic(simulation.State) : null,
                EndsTurn, (simulation, choice, alternative) => choice.Is("confirm") && alternative.Is("trade") &&
                    turnPlan.CanDeferAtConfirmation(simulation, alternative, choice),
                (simulation, rollout) => simulation.HasContinuation(rollout),
                (simulation, move) => simulation.ContinuationAdjustment(move, thorough:false),
                (simulation, move) => simulation.ContinuationAdjustment(move),
                // Weak search samples an outcome when it becomes observable in the tree.
                chanceKey: this.preset.Omniscient ? null : simulation => positionKeys.ReadPublic(simulation.State),
                solveLeaf: publicEndgame == null ? null : SolvePublicLeaf,
                rolloutMoves: publicEndgame == null ? null : (simulation,moves) =>
                    simulation.WriteMoves(moves,rollout:true),
                expansionPrior: preset.publicDuelPolicy ? (simulation, move) => simulation.PlacementPrior(move) : null);
        }

        // Call on the owner thread. Search only touches its private copy thereafter.
        public void Capture(State live)
        {
            snapshot.State.CopyFrom(live,includeHidden:preset.Omniscient);
            if (!preset.Omniscient) Rules.ReconstructPublicCardPools(snapshot.State);
            analysisGoals?.Capture(snapshot);
        }

        internal void AnalyzeWeakDuel(int seed, Action<long, (CastleMove Move, long Visits)[]> report,
            CancellationToken cancellation)
        {
            if (preset.id != "weak-2p" || publicEndgame != null)
                throw new InvalidOperationException("Live analysis requires the standard weak duel preset.");
            search.Analyze(snapshot, seed, sampleHidden:false, report, cancellation);
        }

        // The caller selects the first move from the live rules' legal choices.
        internal (int Own, int Opponent, bool Won) RolloutWeakDuel(CastleMove move, int seed, CancellationToken cancellation)
        {
            if (preset.id != "weak-2p" || publicEndgame != null)
                throw new InvalidOperationException("Terminal comparisons require the standard weak duel preset.");

            int seat = snapshot.PlayerToMove;
            var terminal = search.RolloutToTerminal(snapshot, move, new Random(seed), cancellation);
            terminal.Score(seat, analysisScore);
            int own = analysisScore.total;
            terminal.Score(1 - seat, analysisScore);
            int opponent = analysisScore.total;
            return (own, opponent, own > opponent || own == opponent && terminal.State.order[0] == seat);
        }

        public bool TryFindMove(int seed, out CastleMove move, CancellationToken cancellation = default,
            int? iterations = null, int? milliseconds = null)
        {
            int round = snapshot.State.round;
            if (gameActions || publicEndgame != null || UsesDuelSearch(milliseconds) || UsesEndgameSearch())
            {
                var plan = new List<CastleMove>();
                PlanTurn(seed,plan,cancellation,iterations,milliseconds);
                move = plan.Count > 0 ? plan[0] : default;
                return plan.Count > 0;
            }
            bool found = search.TryFindMove(snapshot, iterations ?? preset.IterationsFor(round), seed, out move,
                sampleHidden:false, milliseconds:milliseconds ?? MctsTime(round), cancellation:cancellation);
            CompletedIterations = search.CompletedIterations;
            EndgameAlgorithm = found ? MctsAlgorithm : null;
            return found;
        }

        public int CompletedIterations { get; private set; }
        internal string EndgameAlgorithm { get; private set; }
        internal int EndgameNodes { get; private set; }
        internal int EndgameDepth { get; private set; }
        internal DuelSearchStats DuelStats { get; private set; }
        internal int TranspositionHits => search.TranspositionHits;
        internal int MaximumDepth => search.MaximumDepth;
        internal int ChanceOutcomes => search.ChanceOutcomes;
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
            int? iterations = null, int? milliseconds = null, bool unlimitedDuel = false, bool capDuelBoundary = false,
            bool capDuelEndgame = false)
        {
            PlanSearchTurn(seed,plan,cancellation,iterations,milliseconds,unlimitedDuel,capDuelBoundary,capDuelEndgame);
            if (gameActions) turnPlan.ExpandGameActions(snapshot.State,plan,stopAtChance:!preset.Omniscient,cancellation);
        }

        void PlanSearchTurn(int seed, List<CastleMove> plan, CancellationToken cancellation,
            int? iterations, int? milliseconds, bool unlimitedDuel, bool capDuelBoundary, bool capDuelEndgame)
        {
            cancellation.ThrowIfCancellationRequested();
            var state = snapshot.State;
            int time = milliseconds ?? MctsTime(state.round);
            int visits = iterations ?? preset.IterationsFor(state.round);
            EndgameAlgorithm = null;
            EndgameNodes = 0;
            EndgameDepth = 0;
            DuelStats = null;
            PublicWinProbability = null;
            CompletedIterations = 0;
            plan.Clear();
            if (gameDuelAnalysis)
            {
                long deadline = DuelDeadline(milliseconds ?? GameDuelAnalysisMilliseconds);
                var tree = new CastleAnalysisTree(state, preset, DuelGoal.WinRate, DuelGoal.WinRate,
                    (uint)seed, (uint)seed ^ 0xd1b54a32d192ed03UL, prepareRoot:false);
                CompletedIterations = tree.PlanGame(plan,visits,deadline,MaxPlanMoves,cancellation, out double? exactWinRate);
                PublicWinProbability = exactWinRate;
                EndgameAlgorithm = exactWinRate.HasValue ? "analysis-exact-endgame" :
                    plan.Count > 0 ? "analysis-ismcts" : null;
                return;
            }
            if (publicEndgame != null)
            {
                PlanPublicDuel(seed,plan,visits,milliseconds,unlimitedDuel,cancellation);
                return;
            }
            bool stagedEndgame=(unlimitedDuel || milliseconds != 0) && (UsesMidgameSearch(state) ||
                UsesSelfishPriorPhase(state) && CastleDuelTurn.AtPlacement(state));
            if (!stagedEndgame && UsesEndgameSearch())
            {
                if (state.round==2)
                {
                    PlanDuelBoundary(seed,plan,visits,capDuelBoundary ? time : 0,cancellation);
                    return;
                }
                bool exact = preset.finalRoundSearch == "placement" || preset.finalRoundSearch == "exact";
                if (exact && capDuelEndgame && !unlimitedDuel && time>0)
                {
                    PlanCappedEndgame(seed,plan,visits,time,cancellation);
                    return;
                }
                if (TryPlanEndgame(plan,visits,ref time,cancellation)) return;
            }

            if (UsesDuelSearch(unlimitedDuel ? null : milliseconds))
            {
                PlanDuel(seed,plan,visits,DuelTime(milliseconds,unlimitedDuel),cancellation);
                return;
            }

            PlanMctsTurn(seed,plan,cancellation,visits,time);
            EndgameAlgorithm = plan.Count>0 ? MctsAlgorithm : null;
        }

        int MctsTime(int round) => preset.Duel && !preset.Omniscient ? 0 : preset.MillisecondsFor(round);
        string MctsAlgorithm => !preset.Omniscient ? "heuristic-ismcts" : preset.Duel ? null : "heuristic-mcts";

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

        internal int DuelTime(int? milliseconds, bool unlimited)
        {
            if (unlimited) return 0;
            var state=snapshot.State;
            int limit=UsesMidgameSearch(state) ? preset.duelMidgameMilliseconds : preset.duelSearchMilliseconds;
            if (state.phase==Phase.RoundEnd && preset.duelRoundEndMilliseconds>0)
                limit=preset.duelRoundEndMilliseconds;
            return Math.Min(milliseconds ?? limit,limit);
        }

        static long DuelDeadline(int time) => time == 0 ? long.MaxValue :
            Stopwatch.GetTimestamp()+(long)(Stopwatch.Frequency*(time/1000.0));

        bool UsesDuelSearch(int? milliseconds)
        {
            var state=snapshot.State;
            return duelSearch!=null && (!milliseconds.HasValue || milliseconds.Value>0) &&
                (CastleDuelTurn.AtPlacement(state) && CastleDuelTurn.Hand(state)<=15 ||
                    state.phase==Phase.RoundEnd && !snapshot.IsChance || UsesSelfishPriorPhase(state) ||
                    UsesMidgameSearch(state) || UsesOpeningPrior(state) || preset.duelDraftSearch && state.phase==Phase.Draft);
        }

        static bool FinalDraftChoice(State state) => state.draftIndex==state.players.Length-1;

        bool UsesOpeningPrior(State state) => preset.duelOpeningPriorOnly && state.phase==Phase.Playing &&
            CastleDuelTurn.Hand(state)<=preset.DuelOpeningPriorLastHand && !snapshot.IsChance;

        bool UsesMidgameSearch(State state) => preset.duelMidgameMilliseconds>0 &&
            state.phase==Phase.Playing && CastleDuelTurn.Hand(state)>=preset.DuelMidgameStartHand && CastleDuelTurn.Hand(state)<=12;

        bool UsesSelfishPriorPhase(State state) => preset.duelSelfishPrior && state.phase==Phase.Playing &&
            CastleDuelTurn.Hand(state)>=preset.DuelPriorStartHand && CastleDuelTurn.Hand(state)<=16 && !snapshot.IsChance;

        void PlanDuel(int seed,List<CastleMove> plan,int visits,int time,CancellationToken cancellation)
        {
            var state=snapshot.State;
            int hand=CastleDuelTurn.Hand(state);
            long start=Stopwatch.GetTimestamp();
            long deadline=time==0 ? long.MaxValue : start+(long)(Stopwatch.Frequency*(time/1000.0));
            if (state.phase==Phase.Draft)
            {
                bool combined=FinalDraftChoice(state);
                int candidates=duelPrior.PlanDraft(state,plan,combined,deadline,cancellation,duelSearch.BoundaryValue);
                EndgameAlgorithm=combined ? "duel-draft-first-hand" : "duel-draft";
                EndgameNodes=duelPrior.Nodes;
                EndgameDepth=duelPrior.ScoredRoots>0 ? 12 : 0;
                DuelStats=new DuelSearchStats
                {
                    FirstAction=-1, PriorMilliseconds=CastleDuelSearch.Elapsed(start), PriorNodes=duelPrior.Nodes,
                    PriorCandidates=candidates, PriorScoredRoots=duelPrior.ScoredRoots
                };
                return;
            }
            if (UsesOpeningPrior(state))
            {
                duelPrior.PlanOpening(state,plan,deadline,cancellation,duelSearch.BoundaryValue);
                EndgameAlgorithm="duel-opening-prior";
                EndgameNodes=duelPrior.Nodes;
                EndgameDepth=duelPrior.ScoredRoots>0 ? 13-hand : 0;
                DuelStats=new DuelSearchStats
                {
                    FirstAction=-1, PriorMilliseconds=CastleDuelSearch.Elapsed(start), PriorNodes=duelPrior.Nodes,
                    PriorCandidates=duelPrior.RootCandidates, PriorScoredRoots=duelPrior.ScoredRoots
                };
                return;
            }
            bool midgame=UsesMidgameSearch(state);
            bool anchor=state.round<State.RoundCount && !midgame;
            bool usePrior=UsesSelfishPriorPhase(state);
            bool narrow=state.round==1 && !usePrior;
            int width=narrow ? 3 : 5;
            int rootWidth=narrow ? 6 : 8;
            long softStop=time==0 || preset.duelWidenMilliseconds==0 ? deadline :
                start+(long)(Stopwatch.Frequency*(Math.Min(time,preset.duelWidenMilliseconds)/1000.0));
            int fallbackReserve=Math.Min(3000,Math.Max(1,time/8));
            long firstStop=time==0 ? deadline : deadline-(long)(Stopwatch.Frequency*(fallbackReserve/1000.0));
            List<CastleDuelTurn.Placement> prior=null;
            double priorMilliseconds=0;
            int priorNodes=0, priorScoredRoots=0;
            if (usePrior && CastleDuelTurn.AtPlacement(state))
            {
                duelPrior.TryRank(state,duelCandidates,plan,deadline,cancellation,
                    hand<preset.DuelMidgameStartHand ? duelSearch.BoundaryValue : null);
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
            bool completed;
            if (duelMcts==null)
            {
                completed=duelSearch.TryPlan(state,plan,deadline,cancellation,anchor,width,rootWidth,softStop,
                    firstStop:firstStop,prior:prior);
                EndgameNodes=duelSearch.Nodes;
                EndgameDepth=duelSearch.CompletedDepth;
                DuelStats=duelSearch.Stats();
            }
            else
            {
                completed=duelMcts.TryPlan(state,plan,deadline,firstStop,cancellation,anchor,width,rootWidth,visits,prior);
                CompletedIterations=duelMcts.CompletedIterations;
                EndgameNodes=duelMcts.Nodes;
                EndgameDepth=completed ? (anchor ? 13 : 19)-hand : 0;
                DuelStats=duelMcts.Stats;
            }
            if (completed)
                EndgameAlgorithm=duelMcts!=null ? "duel-candidate-mcts" : anchor ? "duel-anchor" : "duel-terminal";
            else if (plan.Count>0) EndgameAlgorithm="duel-prior";
            else
            {
                long fallbackStart=Stopwatch.GetTimestamp();
                int remaining=Math.Max(1,(int)(time-CastleDuelSearch.Elapsed(start)));
                PlanMctsTurn(seed,plan,cancellation,visits,remaining);
                fallback=CastleDuelSearch.Elapsed(fallbackStart);
                EndgameAlgorithm="duel-mcts";
            }
            DuelStats.FallbackMilliseconds=fallback;
            DuelStats.PriorMilliseconds=priorMilliseconds;
            DuelStats.PriorNodes=priorNodes;
            DuelStats.PriorCandidates=prior?.Count ?? 0;
            DuelStats.PriorScoredRoots=priorScoredRoots;
            if (completed) DuelStats.FirstMilliseconds+=priorMilliseconds;
            if (hand==16 && preset.duelHand16ProofMilliseconds>0 && plan.Count>0)
                ProveHand16(state,plan,deadline,cancellation);
        }

        void ProveHand16(State state,List<CastleMove> plan,long deadline,CancellationToken cancellation)
        {
            long start=Stopwatch.GetTimestamp();
            if (start>=deadline) return;
            long stop=Math.Min(deadline,start+Stopwatch.Frequency*preset.duelHand16ProofMilliseconds/1000);
            proofPlan.Clear();
            proofPlan.AddRange(plan);
            bool won=endgame.TryProveFourthHand(state,proofPlan,stop,cancellation,winOnly:true) && endgame.FourthHandResult>0;
            DuelStats.ProofMilliseconds=CastleDuelSearch.Elapsed(start);
            DuelStats.ProofNodes=endgame.Nodes;
            if (!won || CastleDuelSearch.SamePlan(proofPlan,plan)) return;
            plan.Clear();
            plan.AddRange(proofPlan);
            DuelStats.ProofChanged=true;
            EndgameAlgorithm="duel-proven-win";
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
                        sampleHidden:false, milliseconds:time-reviewTime, cancellation:cancellation))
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

        void PlanDuelBoundary(int seed,List<CastleMove> plan,int visits,int time,CancellationToken cancellation)
        {
            var state=snapshot.State;
            long start=Stopwatch.GetTimestamp();
            int exactTime=time-Math.Max(1,time/8);
            long stop=time==0 ? long.MaxValue : start+(long)(Stopwatch.Frequency*(exactTime/1000.0));
            bool solved=endgame.TryPlanToValueBoundary(state,plan,duelSearch.BoundaryValue,stop,cancellation);
            EndgameNodes=endgame.Nodes;
            if (solved)
            {
                EndgameDepth=13-CastleDuelTurn.Hand(state);
                EndgameAlgorithm="duel-anchor-exact";
                return;
            }
            if (time==0) throw new InvalidOperationException("Could not complete the exact third-round boundary plan.");
            int remaining=Math.Max(1,(int)(time-CastleDuelSearch.Elapsed(start)));
            PlanMctsTurn(seed,plan,cancellation,visits,remaining);
            EndgameAlgorithm="duel-boundary-mcts";
        }

        void PlanCappedEndgame(int seed,List<CastleMove> plan,int visits,int time,CancellationToken cancellation)
        {
            long start=Stopwatch.GetTimestamp();
            int exactTime=time-Math.Max(1,time/8);
            long stop=start+(long)(Stopwatch.Frequency*(exactTime/1000.0));
            bool placement=preset.finalRoundSearch=="placement";
            bool solved=placement ? endgame.PlanByPlacement(snapshot.State,plan,cancellation,stop) :
                endgame.TryPlan(snapshot.State,plan,true,int.MaxValue,stop,cancellation);
            EndgameNodes=endgame.Nodes;
            if (solved)
            {
                EndgameAlgorithm=placement ? "placement-minimax" : "alpha-beta";
                return;
            }
            if (plan.Count>0)
            {
                EndgameAlgorithm="placement-partial";
                return;
            }
            int remaining=Math.Max(1,(int)(time-CastleDuelSearch.Elapsed(start)));
            PlanMctsTurn(seed,plan,cancellation,visits,remaining);
            EndgameAlgorithm="duel-endgame-mcts";
        }

        bool TryPlanEndgame(List<CastleMove> plan, int visits, ref int time, CancellationToken cancellation)
        {
            var state = snapshot.State;
            if (preset.finalRoundSearch == "placement")
            {
                endgame.PlanByPlacement(state,plan,cancellation);
                EndgameAlgorithm = "placement-minimax";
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
        readonly CastleAnalysisGoals analysisGoals;
        readonly bool collapseEquivalentCardChoices;
        readonly List<Choice> choices = new List<Choice>(128);
        CastleDuelPolicy placementPolicy;
        double placementPolicyMean;
        bool placementPolicyReady;
        internal State State => rules.State;
        public int PlayerToMove => State.active;
        public bool IsTerminal => State.phase == Phase.Finished;
        public bool IsChance => rules.PendingChance;

        internal bool SimplifiesActions => rules.SimplifyActions;
        internal bool LegacyCappedCardGains
        {
            get => rules.LegacyCappedCardGains;
            set => rules.LegacyCappedCardGains = value;
        }
        internal void FillAnalysisChoices(List<Choice> destination, bool prioritizeParallelIncome = false,
            bool keepRewardOrders = false)
        {
            rules.FillChoices(destination, collapseEquivalentCardChoices, keepRewardOrders);
            if (prioritizeParallelIncome) estimates.PrioritizeParallelIncome(destination);
        }
        internal void NormalizePendingCardRewards() => rules.NormalizePendingCardRewards();

        internal CastleSimulation(int count, AiPreset preset, bool simplifyActions = false, bool useSeatPolicy = true,
            CastleAnalysisGoals analysisGoals = null, bool combineCardRewards = false,
            bool simplifyCourtierActions = false, bool collapseEquivalentCardChoices = false,
            bool collapseEquivalentCourtierChoices = true)
        {
            rules = Rules.ForSimulation(count, simplifyActions, useSeatPolicy ? preset.SimplifyForSeat : null,
                combineCardRewards, simplifyCourtierActions, collapseEquivalentCourtierChoices);
            this.preset = preset;
            this.analysisGoals = analysisGoals;
            this.collapseEquivalentCardChoices = collapseEquivalentCardChoices;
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
            Rules.ReconstructPublicCardPools(State);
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
            var pool = rules.PendingRefillPool;
            if (pool == null) rules.RollPublicRound(random);
            else rules.ResolvePublicRefill(random.Next(pool.Count));
            estimates.ResetOpponentChoices();
        }

        internal void ResolveRoundRoll(ReadOnlySpan<int> dice)
        {
            rules.RollPublicRound(dice);
            estimates.ResetOpponentChoices();
        }
        public int WriteMoves(CastleMove[] destination)
            => WriteMoves(destination, pruneRewards:true);

        internal int WriteMoves(CastleMove[] destination, bool pruneRewards = true, bool rollout = false)
        {
            estimates.ResetOpponentChoices();
            placementPolicyReady = false;
            rules.FillChoices(choices, collapseEquivalentCardChoices);
            bool incomeFirst = pruneRewards && estimates.PrioritizeParallelIncome(choices);
            if (!incomeFirst && !UsesCustomMoveGoal && (!preset.publicDuelSearch || rollout))
            {
                deploymentChoices.Filter(choices);
                bool keepSimplifiedChoices = rules.SimplifyActions &&
                    (choices.Exists(choice => choice.exchange.Seals > 0) ||
                        State.tasks.Count > 0 && Rules.IsFlexibleGain(State.tasks[0]));
                // Earlier rounds can settle an isolated reward greedily. Keep the
                // allocations for search when they can fund another action or score in round three.
                bool greedyLastReward = keepSimplifiedChoices && !rules.SimplifyAllActions &&
                    State.phase == Phase.Playing && State.round < State.RoundCount &&
                    State.tasks.Count == 1 && State.tasks[0].kind == "gain";
                if (pruneRewards && (!keepSimplifiedChoices || greedyLastReward))
                    estimates.PruneRewardChoices(choices,greedyLastReward,prioritizeParallelIncome:false);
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
        internal double HeronValue(int seat) => estimates.HeronValue(seat);
        internal double DevelopmentOutlook(int seat) => estimates.DevelopmentOutlook(seat);
        bool UsesCustomMoveGoal => analysisGoals?.HasCustomMoveGoal(PlayerToMove) == true;
        internal bool HasContinuation(bool rollout) => !UsesCustomMoveGoal && estimates.HasContinuation(rollout);
        internal bool HasAnalysisContinuation() => !UsesCustomMoveGoal && estimates.HasAnalysisContinuation();
        internal double AnalysisContinuationAdjustment(CastleMove move) => estimates.AnalysisContinuationAdjustment(move);
        internal double ContinuationAdjustment(CastleMove move, bool thorough = true) =>
            estimates.ContinuationAdjustment(move, thorough);
        public double MoveValue(CastleMove move) => UsesCustomMoveGoal
            ? analysisGoals.MoveValue(this,move) : estimates.MoveValue(move);
        internal double SelfInterestedMoveValue(CastleMove move) => estimates.MoveValue(move,out _,out _,assessOpponent:false);
        internal double PlacementValue(CastleMove move) => SelfInterestedMoveValue(move);
        internal double EstimatedScore(int seat) => estimates.EstimatedScore(seat);
        internal void ScorePlacements(CastleMove[] moves, double[] values, double[] prices) =>
            estimates.ScorePlacements(moves, values, prices);
        internal double NextPlacementOutlook(int seat) => estimates.NextPlacementOutlook(seat);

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
            int score = terminalScore.total-terminalScore.influence;
            Score(1,terminalScore);
            features[1] = (score-(terminalScore.total-terminalScore.influence))/12.0;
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
                if (analysisGoals == null) estimates.Evaluate(utilities);
                else
                {
                    Span<double> scores = stackalloc double[2];
                    int winner = estimates.Evaluate(utilities,scores);
                    analysisGoals.SetUtilities(scores,winner,utilities);
                }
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

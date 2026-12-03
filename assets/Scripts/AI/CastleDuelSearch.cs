using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class DuelSearchStats
    {
        public double FirstMilliseconds, FallbackMilliseconds, PriorMilliseconds;
        public int FirstAction, Passes, RootWidth, ReplyWidth, Changes, CacheHits, Leaves, Settlements, PriorNodes, PriorCandidates;
        public int PriorScoredRoots, Attempts, WideReplyDepth;
    }

    internal sealed class CastleDuelSearch
    {
        const int MaxCachedPositions=32768;
        const int MaxCachedLeaves=16384;
        enum Bound { Exact, Lower, Upper }
        sealed class SearchLimit : Exception { }

        sealed class Level
        {
            internal readonly CastleSimulation Position;
            internal readonly List<CastleDuelTurn.Placement> Moves=new List<CastleDuelTurn.Placement>(66);
            internal Level(AiPreset preset) => Position=new CastleSimulation(2,preset);
        }

        readonly CastleDuelTurn turns;
        readonly CastleDuelModel policy;
        readonly DuelOrdering ordering;
        readonly List<Level> levels=new List<Level>();
        readonly AiPreset preset;
        readonly CastlePositionKeys keys=new CastlePositionKeys();
        readonly Dictionary<(CastlePosition Position,int AlternativeLayers),(double Value,Bound Bound)> cache=new();
        readonly Dictionary<CastlePosition,double> boundaryValues=new();
        readonly List<CastleMove> candidate=new List<CastleMove>(), passPlan=new List<CastleMove>();
        readonly Score score=new Score();
        readonly double[] utilities=new double[2];
        int seat, width, wideReplyDepth, alternativeDepth;
        int firstAction, attempts, passes, lastRootWidth, lastReplyWidth, lastWideReplyDepth, changes, cacheHits, leaves, settlements, referenceHand;
        double firstMilliseconds;
        double[] referenceValues, referenceGreedy;
        IReadOnlyList<CastleDuelTurn.Placement> rootPrior;
        long deadline;
        CancellationToken cancellation;
        bool useValue;

        internal int Nodes { get; private set; }
        internal int CompletedDepth { get; private set; }
        internal double Value { get; private set; }
        internal CastleDuelValue BoundaryValue { get; }

        internal CastleDuelSearch(AiPreset preset,CastleDuelModel policy=null,CastleDuelModel value=null,
            DuelOrdering ordering=DuelOrdering.Mixed)
        {
            this.preset=preset;
            this.policy=policy;
            BoundaryValue=new CastleDuelValue(value);
            this.ordering=ordering;
            turns=new CastleDuelTurn(preset);
        }

        internal bool TryPlan(State state,List<CastleMove> plan,long stop,CancellationToken token,
            bool anchor,int width,int rootWidth,long softStop=long.MaxValue,int referenceDepth=0,
            double[] actionValues=null,double[] greedyValues=null,long firstStop=long.MaxValue,
            IReadOnlyList<CastleDuelTurn.Placement> prior=null)
        {
            long start=Stopwatch.GetTimestamp();
            seat=state.active;
            useValue=anchor;
            cancellation=token;
            deadline=Math.Min(stop,firstStop);
            Nodes=CompletedDepth=0;
            attempts=passes=lastRootWidth=lastReplyWidth=lastWideReplyDepth=changes=cacheHits=leaves=settlements=0;
            firstAction=-1;
            firstMilliseconds=0;
            referenceHand=referenceDepth==0 ? 0 : CastleDuelTurn.Hand(state)+referenceDepth;
            referenceValues=actionValues;
            referenceGreedy=greedyValues;
            rootPrior=prior;
            cache.Clear();
            boundaryValues.Clear();
            var root=At(0);
            root.Position.State.CopyFrom(state);
            int depth=referenceDepth>0 ? referenceDepth : (anchor ? 13 : 19)-CastleDuelTurn.Hand(state);
            // Obtain a complete line at the required horizon before widening deep replies.
            bool stagedPrior=actionValues==null && prior!=null && preset.duelPriorBudgetPercent>0;
            bool startNarrow=stagedPrior || actionValues==null && rootWidth>width && depth>=9;
            this.width=startNarrow ? 2 : width;
            wideReplyDepth=int.MaxValue;
            alternativeDepth=startNarrow ? 3 : int.MaxValue;
            try
            {
                if (actionValues!=null)
                {
                    Solve(rootWidth,default);
                    return true;
                }
                Solve(Math.Min(width,rootWidth),default);
                deadline=Math.Min(stop,softStop);
                if (rootWidth>width && CastleDuelTurn.AtPlacement(state))
                    Solve(rootWidth,plan.Find(move=>move.Is("place")));
                if (startNarrow)
                {
                    if ((stagedPrior || preset.duelProgressiveWiden) && depth>3)
                    {
                        ExpandReplies(2);
                        if (depth>5) ExpandReplies(4);
                    }
                    ExpandReplies(int.MaxValue);
                }
                return true;
            }
            catch (SearchLimit) { return passes!=0; }
            finally { cache.Clear(); boundaryValues.Clear(); referenceValues=referenceGreedy=null; rootPrior=null; }

            void ExpandReplies(int layers)
            {
                cache.Clear();
                this.width=width;
                wideReplyDepth=layers;
                alternativeDepth=layers==int.MaxValue ? int.MaxValue : 3;
                Solve(rootWidth,plan.Find(move=>move.Is("place")));
            }

            void Solve(int limit,CastleMove preferred)
            {
                attempts++;
                passPlan.Clear();
                double result=Search(0,double.NegativeInfinity,double.PositiveInfinity,limit,preferred);
                if (passPlan.Count==0) throw new InvalidOperationException("No settled White Castle move.");
                if (passes==0)
                {
                    firstMilliseconds=Elapsed(start);
                    firstAction=passPlan.Find(move=>move.Is("place")).ActionIndex;
                }
                else if (!SamePlan(plan,passPlan)) changes++;
                passes++;
                lastRootWidth=limit;
                lastReplyWidth=this.width;
                lastWideReplyDepth=wideReplyDepth;
                plan.Clear();
                plan.AddRange(passPlan);
                Value=result;
                CompletedDepth=depth;
            }
        }

        static bool SamePlan(List<CastleMove> left,List<CastleMove> right)
        {
            if (left.Count!=right.Count) return false;
            for (int i=0; i<left.Count; i++) if (!left[i].Equals(right[i])) return false;
            return true;
        }

        internal static double Elapsed(long start) => (Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;

        internal DuelSearchStats Stats(double fallback=0) => new DuelSearchStats
        {
            FirstMilliseconds=firstMilliseconds, FallbackMilliseconds=fallback,
            FirstAction=firstAction, Passes=passes, RootWidth=lastRootWidth, ReplyWidth=lastReplyWidth, Changes=changes,
            CacheHits=cacheHits, Leaves=leaves, Settlements=settlements, Attempts=attempts,
            WideReplyDepth=lastWideReplyDepth==int.MaxValue ? CompletedDepth-1 : lastWideReplyDepth
        };

        Level At(int index)
        {
            if (index==levels.Count) levels.Add(new Level(preset));
            return levels[index];
        }

        double Search(int index,double alpha,double beta,int rootWidth,CastleMove preferred)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Stopwatch.GetTimestamp()>=deadline) throw new SearchLimit();
            Nodes++;
            var level=At(index);
            var simulation=level.Position;
            var state=simulation.State;
            if (state.phase==Phase.Finished) { leaves++; return TerminalValue(simulation); }

            var key=(index==0 ? null : keys.Read(state,includeHidden:true),
                alternativeDepth==int.MaxValue ? -1 : Math.Max(0,alternativeDepth-index));
            if (key.Item1!=null && cache.TryGetValue(key,out var cached) &&
                (cached.Bound==Bound.Exact || cached.Bound==Bound.Lower && cached.Value>=beta ||
                    cached.Bound==Bound.Upper && cached.Value<=alpha)) { cacheHits++; return cached.Value; }
            if (useValue && CastleDuelTurn.AtValueBoundary(state) ||
                referenceHand>0 && CastleDuelTurn.Hand(state)>=referenceHand && CastleDuelTurn.AtPlacement(state))
            {
                if (key.Item1!=null && boundaryValues.TryGetValue(key.Item1,out double saved))
                { cacheHits++; return saved; }
                leaves++;
                double evaluation;
                if (referenceHand>0)
                {
                    simulation.Evaluate(utilities);
                    evaluation=utilities[seat];
                }
                else evaluation=simulation.EvaluateDuelValue(BoundaryValue,seat);
                if (key.Item1!=null && boundaryValues.Count<MaxCachedLeaves) boundaryValues[key.Item1]=evaluation;
                return evaluation;
            }

            bool placement=CastleDuelTurn.AtPlacement(state);
            if (index==0 && rootPrior!=null)
            {
                level.Moves.Clear();
                level.Moves.AddRange(rootPrior);
            }
            else if (placement) turns.Rank(state,policy,level.Moves,ordering);
            else
            {
                level.Moves.Clear();
                level.Moves.Add(default);
            }
            int count=Math.Min(level.Moves.Count,index==0 ? rootWidth : index<=wideReplyDepth ? width : 2);
            bool referenceRoot=index==0 && referenceValues!=null;
            if (preferred.Id!=null)
            {
                int hint=level.Moves.FindIndex(move=>move.Move.Equals(preferred));
                if (hint>0 && hint<count) (level.Moves[0],level.Moves[hint])=(level.Moves[hint],level.Moves[0]);
            }
            bool maximize=state.active==seat;
            double lower=alpha, upper=beta;
            double best=maximize ? double.NegativeInfinity : double.PositiveInfinity;
            var next=At(index+1).Position;
            var line=index==0 ? candidate : null;
            for (int i=0; i<count; i++)
            {
                var move=level.Moves[i];
                settlements++;
                bool hasAlternative=turns.Settle(state,move,next,false,line,cancellation) && index<alternativeDepth;
                var first=hasAlternative ? keys.Read(next.State,includeHidden:true) : null;
                double primary=SearchReply();
                Consider(primary);
                double alternative=primary;
                if (alpha>=beta) break;
                if (hasAlternative)
                {
                    settlements++;
                    if (turns.Settle(state,move,next,true,line,cancellation) &&
                        !first.Equals(keys.Read(next.State,includeHidden:true)))
                    {
                        alternative=SearchReply();
                        Consider(alternative);
                    }
                    if (alpha>=beta) break;
                }
                if (referenceRoot)
                {
                    referenceValues[move.Move.ActionIndex]=Math.Max(primary,alternative);
                    referenceGreedy[move.Move.ActionIndex]=primary;
                }
            }
            Store(key,best,best<=lower ? Bound.Upper : best>=upper ? Bound.Lower : Bound.Exact);
            return best;

            double SearchReply() => Search(index+1,referenceRoot ? double.NegativeInfinity : alpha,
                referenceRoot ? double.PositiveInfinity : beta,rootWidth,default);

            void Consider(double reply)
            {
                if (maximize ? reply<=best : reply>=best) return;
                best=reply;
                if (maximize) alpha=Math.Max(alpha,best);
                else beta=Math.Min(beta,best);
                if (index==0)
                {
                    passPlan.Clear();
                    passPlan.AddRange(candidate);
                }
            }
        }

        double TerminalValue(CastleSimulation simulation) => TerminalValue(simulation,seat,score);

        internal static double TerminalValue(CastleSimulation simulation,int seat,Score score)
        {
            simulation.Score(seat,score);
            int own=score.total;
            simulation.Score(1-seat,score);
            int difference=own-score.total;
            int outcome=difference!=0 ? Math.Sign(difference) : simulation.State.order[0]==seat ? 1 : -1;
            return CastleHeuristics.HybridUtility(outcome,difference);
        }

        void Store((CastlePosition Position,int AlternativeLayers) key,double result,Bound bound)
        {
            if (key.Position!=null && (cache.Count<MaxCachedPositions || cache.ContainsKey(key))) cache[key]=(result,bound);
        }
    }
}

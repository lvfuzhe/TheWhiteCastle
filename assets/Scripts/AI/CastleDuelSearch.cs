using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleDuelSearch
    {
        const int MaxCachedPositions=32768;
        enum Bound { Exact, Lower, Upper }
        sealed class SearchLimit : Exception { }

        sealed class Level
        {
            internal readonly CastleSimulation Position;
            internal readonly List<CastleDuelTurn.Placement> Moves=new List<CastleDuelTurn.Placement>(66);
            internal Level(AiPreset preset) => Position=new CastleSimulation(2,preset);
        }

        readonly CastleDuelTurn turns;
        readonly CastleDuelModel policy, value;
        readonly List<Level> levels=new List<Level>();
        readonly AiPreset preset;
        readonly CastlePositionKeys keys=new CastlePositionKeys();
        readonly Dictionary<CastlePosition,(double Value,Bound Bound)> cache=new Dictionary<CastlePosition,(double,Bound)>();
        readonly List<CastleMove> candidate=new List<CastleMove>(), passPlan=new List<CastleMove>();
        readonly float[] features=new float[CastleDuelFeatures.Count], activations=new float[256], estimate=new float[1];
        readonly Score score=new Score();
        int seat, width, alternativeDepth;
        long deadline;
        CancellationToken cancellation;
        bool useValue;

        internal int Nodes { get; private set; }
        internal int CompletedDepth { get; private set; }
        internal double Value { get; private set; }

        internal CastleDuelSearch(AiPreset preset,CastleDuelModel policy=null,CastleDuelModel value=null)
        {
            this.preset=preset;
            this.policy=policy;
            this.value=value;
            turns=new CastleDuelTurn(preset);
        }

        internal bool TryPlan(State state,List<CastleMove> plan,long stop,CancellationToken token,
            bool anchor,int width,int rootWidth)
        {
            seat=state.active;
            useValue=anchor;
            cancellation=token;
            deadline=stop;
            Nodes=CompletedDepth=0;
            cache.Clear();
            var root=At(0);
            root.Position.State.CopyFrom(state);
            int depth=(anchor ? 13 : 19)-CastleDuelTurn.Hand(state);
            // Obtain a complete line at the required horizon before widening deep replies.
            bool startNarrow=rootWidth>width && depth>=9;
            this.width=startNarrow ? 2 : width;
            alternativeDepth=startNarrow ? 3 : int.MaxValue;
            try
            {
                Solve(width,default);
                if (rootWidth>width && CastleDuelTurn.AtPlacement(state))
                    Solve(rootWidth,plan.Find(move=>move.Is("place")));
                if (startNarrow)
                {
                    cache.Clear();
                    this.width=width;
                    alternativeDepth=int.MaxValue;
                    Solve(rootWidth,plan.Find(move=>move.Is("place")));
                }
                return true;
            }
            catch (SearchLimit) { return CompletedDepth!=0; }
            finally { cache.Clear(); }

            void Solve(int limit,CastleMove preferred)
            {
                passPlan.Clear();
                double result=Search(0,double.NegativeInfinity,double.PositiveInfinity,limit,preferred);
                if (passPlan.Count==0) throw new InvalidOperationException("No settled White Castle move.");
                plan.Clear();
                plan.AddRange(passPlan);
                Value=result;
                CompletedDepth=depth;
            }
        }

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
            if (state.phase==Phase.Finished) return TerminalValue(simulation);

            var key=index==0 ? null : keys.Read(state,includeHidden:true);
            if (key!=null && cache.TryGetValue(key,out var cached) &&
                (cached.Bound==Bound.Exact || cached.Bound==Bound.Lower && cached.Value>=beta ||
                    cached.Bound==Bound.Upper && cached.Value<=alpha)) return cached.Value;
            if (useValue && CastleDuelTurn.AtValueBoundary(state))
            {
                CastleDuelFeatures.Write(simulation,state.active,features,score);
                value.Predict(features,activations,estimate);
                double evaluation=Math.Max(-1,Math.Min(1,estimate[0]))*(state.active==seat ? 1 : -1);
                Store(key,evaluation,Bound.Exact);
                return evaluation;
            }

            bool placement=CastleDuelTurn.AtPlacement(state);
            if (placement) turns.Rank(state,policy,level.Moves);
            else
            {
                level.Moves.Clear();
                level.Moves.Add(default);
            }
            int count=Math.Min(level.Moves.Count,index==0 ? rootWidth : width);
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
                bool hasAlternative=turns.Settle(state,move,next,false,line,cancellation) && index<alternativeDepth;
                var first=hasAlternative ? keys.Read(next.State,includeHidden:true) : null;
                Consider(Search(index+1,alpha,beta,rootWidth,default));
                if (alpha>=beta) break;
                if (hasAlternative && turns.Settle(state,move,next,true,line,cancellation) &&
                    !first.Equals(keys.Read(next.State,includeHidden:true)))
                {
                    Consider(Search(index+1,alpha,beta,rootWidth,default));
                    if (alpha>=beta) break;
                }
            }
            Store(key,best,best<=lower ? Bound.Upper : best>=upper ? Bound.Lower : Bound.Exact);
            return best;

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

        double TerminalValue(CastleSimulation simulation)
        {
            simulation.Score(seat,score);
            int own=score.total;
            simulation.Score(1-seat,score);
            int difference=own-score.total;
            int outcome=difference!=0 ? Math.Sign(difference) : simulation.State.order[0]==seat ? 1 : -1;
            return CastleHeuristics.HybridUtility(outcome,difference);
        }

        void Store(CastlePosition key,double result,Bound bound)
        {
            if (key!=null && (cache.Count<MaxCachedPositions || cache.ContainsKey(key))) cache[key]=(result,bound);
        }
    }
}

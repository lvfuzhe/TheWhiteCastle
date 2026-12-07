using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleDuelPrior
    {
        internal const int CandidateCount=5;
        internal const int SearchWidth=10;
        const int CacheLimit=32768;
        sealed class SearchLimit : Exception { }

        sealed class Level
        {
            internal readonly CastleSimulation Position;
            internal readonly List<CastleDuelTurn.Placement> Moves=new List<CastleDuelTurn.Placement>(66);
            internal Level(AiPreset preset) => Position=new CastleSimulation(2,preset);
        }

        readonly AiPreset preset;
        readonly CastleDuelTurn turns;
        readonly CastlePositionKeys keys=new CastlePositionKeys();
        readonly Dictionary<CastlePosition,double> cache=new Dictionary<CastlePosition,double>();
        readonly List<Level> levels=new List<Level>();
        readonly List<(CastleDuelTurn.Placement Move,double Value)> ranking=new List<(CastleDuelTurn.Placement,double)>(66);
        readonly List<CastleMove> rootPlan=new List<CastleMove>();
        readonly Score score=new Score();
        CancellationToken cancellation;
        CastleDuelValue boundaryValue;
        long deadline;
        int seat;
        bool limitPlacements;

        internal CastleDuelPrior(AiPreset preset)
        {
            this.preset=preset;
            turns=new CastleDuelTurn(preset);
        }

        internal int Nodes { get; private set; }
        internal int ScoredRoots => ranking.Count;

        internal void PlanOpening(State state,List<CastleMove> plan,long stop,CancellationToken token,CastleDuelValue value)
        {
            if (CastleDuelTurn.AtPlacement(state))
            {
                TryRank(state,null,plan,stop,token,value);
                return;
            }
            Nodes=0;
            ranking.Clear();
            turns.Settle(state,default,At(0).Position,false,plan,token,detectAlternative:false);
        }

        internal bool TryRank(State state,List<CastleDuelTurn.Placement> candidates,List<CastleMove> bestPlan,
            long stop,CancellationToken token,CastleDuelValue valueAtBoundary=null)
        {
            candidates?.Clear();
            bestPlan.Clear();
            ranking.Clear();
            Nodes=0;
            seat=state.active;
            limitPlacements=CastleDuelTurn.Hand(state)<=15;
            deadline=stop;
            cancellation=token;
            boundaryValue=valueAtBoundary;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (!limitPlacements) CheckBudget();
                var root=At(0);
                turns.Rank(state,null,root.Moves,DuelOrdering.Heuristic);
                int width=limitPlacements ? Math.Min(SearchWidth,root.Moves.Count) : root.Moves.Count;
                if (width==0) return false;
                var next=At(1).Position;
                if (limitPlacements)
                {
                    if (candidates!=null)
                        for (int i=0; i<Math.Min(CandidateCount,width); i++) candidates.Add(root.Moves[i]);
                    turns.Settle(state,root.Moves[0],next,false,bestPlan,cancellation,detectAlternative:false);
                }
                // A standalone prior keeps the best fully evaluated root even when the deadline interrupts ranking.
                bool keepBest=candidates==null || !limitPlacements;
                (CastleDuelTurn.Placement Move,double Value) best=default;
                for (int i=0; i<width; i++)
                {
                    CheckBudget();
                    var move=root.Moves[i];
                    turns.Settle(state,move,next,false,rootPlan,cancellation,detectAlternative:false);
                    var result=(Move:move,Value:Search(1));
                    if (keepBest && (ranking.Count==0 || Compare(result,best)<0))
                    {
                        best=result;
                        bestPlan.Clear();
                        bestPlan.AddRange(rootPlan);
                    }
                    ranking.Add(result);
                }
                if (candidates==null) return true;
                ranking.Sort(Compare);
                candidates.Clear();
                for (int i=0; i<Math.Min(CandidateCount,ranking.Count); i++) candidates.Add(ranking[i].Move);
                if (limitPlacements)
                    turns.Settle(state,candidates[0],next,false,bestPlan,cancellation,detectAlternative:false);
                return true;
            }
            catch (SearchLimit) { return false; }
            finally { cache.Clear(); boundaryValue=null; }
        }

        static int Compare((CastleDuelTurn.Placement Move,double Value) left,(CastleDuelTurn.Placement Move,double Value) right)
        {
            int value=right.Value.CompareTo(left.Value);
            if (value!=0) return value;
            int rank=right.Move.Rank.CompareTo(left.Move.Rank);
            return rank!=0 ? rank : left.Move.Move.ActionIndex.CompareTo(right.Move.Move.ActionIndex);
        }

        double Search(int index)
        {
            CheckBudget();
            Nodes++;
            var level=At(index);
            var state=level.Position.State;
            if (state.phase==Phase.Finished)
            {
                if (limitPlacements) return CastleDuelSearch.TerminalValue(level.Position,seat,score);
                level.Position.Score(seat,score);
                return score.total;
            }

            var key=keys.Read(state,includeHidden:true);
            if (cache.TryGetValue(key,out double best)) return best;
            if (boundaryValue!=null && CastleDuelTurn.AtValueBoundary(state))
                best=level.Position.EvaluateDuelValue(boundaryValue,seat);
            else
            {
                var next=At(index+1).Position;
                if (!CastleDuelTurn.AtPlacement(state)) best=After(state,default,next,index+1);
                else
                {
                    turns.Rank(state,null,level.Moves,DuelOrdering.Heuristic);
                    if (state.active!=seat) best=After(state,level.Moves[0],next,index+1);
                    else
                    {
                        best=double.NegativeInfinity;
                        int width=limitPlacements ? Math.Min(SearchWidth,level.Moves.Count) : level.Moves.Count;
                        for (int i=0; i<width; i++)
                            best=Math.Max(best,After(state,level.Moves[i],next,index+1));
                    }
                }
            }
            if (cache.Count<CacheLimit) cache.Add(key,best);
            return best;
        }

        double After(State state,CastleDuelTurn.Placement move,CastleSimulation next,int index)
        {
            CheckBudget();
            turns.Settle(state,move,next,false,null,cancellation,detectAlternative:false);
            return Search(index);
        }

        void CheckBudget()
        {
            cancellation.ThrowIfCancellationRequested();
            if (Stopwatch.GetTimestamp()>=deadline) throw new SearchLimit();
        }

        Level At(int index)
        {
            if (index==levels.Count) levels.Add(new Level(preset));
            return levels[index];
        }
    }
}

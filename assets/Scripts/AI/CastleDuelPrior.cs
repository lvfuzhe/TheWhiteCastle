using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleDuelPrior
    {
        internal const int CandidateCount=5;
        internal const int SearchWidth=10;
        const int CacheLimit=32768;
        static readonly int[] DraftWidths={1,3,SearchWidth};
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
        readonly List<CastleDuelTurn.Placement> policyMoves=new List<CastleDuelTurn.Placement>(CastleMove.PlacementActionCount);
        readonly CastleMove[] draftMoves=new CastleMove[512];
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
        internal int RootCandidates { get; private set; }
        internal int ScoredRoots { get; private set; }

        internal int PlanDraft(State state,List<CastleMove> plan,bool includeFirstHand,long stop,CancellationToken token,
            CastleDuelValue value)
        {
            Nodes=ScoredRoots=0;
            seat=state.active;
            limitPlacements=true;
            deadline=stop;
            cancellation=token;
            var root=At(0);
            var next=At(1).Position;
            root.Position.State.CopyFrom(state);
            int count=root.Position.WriteMoves(draftMoves,pruneRewards:false);
            var choices=draftMoves.Take(count).Where(move=>move.Is("draft")).ToArray();
            int placementWidth=preset.DuelOpeningWidth(1);
            int rootWidth=includeFirstHand && choices.Length==0 ? placementWidth : SearchWidth;
            if (choices.Length==0) choices=new[]{default(CastleMove)};
            var options=new List<(State Position,CastleMove[] Prefix,CastleDuelTurn.Placement Placement,double Rank,bool First)>(20);
            foreach (var choice in choices)
            {
                turns.SettleDraft(state,choice,next,rootPlan,token);
                var position=next.State.Copy();
                var prefix=rootPlan.ToArray();
                if (!includeFirstHand)
                {
                    options.Add((position,prefix,default,choice.Id==null ? 0 : root.Position.MoveValue(choice),true));
                    continue;
                }
                turns.Rank(position,null,root.Moves,DuelOrdering.Heuristic);
                for (int i=0; i<Math.Min(rootWidth,root.Moves.Count); i++)
                {
                    var placement=root.Moves[i];
                    options.Add((position,prefix,placement,placement.Rank,i==0));
                }
            }
            // Keep a placement for each available draft pair before filling the remaining shortlist by rank.
            var candidates=options.OrderByDescending(option=>option.First).ThenByDescending(option=>option.Rank)
                .Take(rootWidth).ToArray();
            var tail=new List<CastleMove>();
            ReadPlan(0,plan);
            if (!includeFirstHand && candidates.Length==1) return candidates.Length;
            var bestPlan=new List<CastleMove>();
            boundaryValue=value;
            try
            {
                foreach (int width in DraftWidths.Select(width=>Math.Min(width,placementWidth)).Distinct())
                {
                    cache.Clear();
                    double best=double.NegativeInfinity;
                    for (int index=0; index<candidates.Length; index++)
                    {
                        CheckBudget();
                        ReadPlan(index,rootPlan);
                        double score=Search(1,width);
                        if (width==1) ScoredRoots++;
                        if (score<=best) continue;
                        best=score;
                        bestPlan.Clear();
                        bestPlan.AddRange(rootPlan);
                    }
                    plan.Clear();
                    plan.AddRange(bestPlan);
                }
            }
            catch (SearchLimit) { }
            finally { cache.Clear(); boundaryValue=null; }
            return candidates.Length;

            void ReadPlan(int index,List<CastleMove> destination)
            {
                var option=candidates[index];
                destination.Clear();
                destination.AddRange(option.Prefix);
                if (includeFirstHand)
                {
                    turns.Settle(option.Position,option.Placement,next,false,tail,token,detectAlternative:false);
                    destination.AddRange(tail);
                }
                else next.State.CopyFrom(option.Position);
            }
        }

        internal void PlanOpening(State state,List<CastleMove> plan,long stop,CancellationToken token,CastleDuelValue value)
        {
            if (CastleDuelTurn.AtPlacement(state))
            {
                TryRank(state,null,plan,stop,token,value,preset.DuelOpeningWidth(CastleDuelTurn.Hand(state)));
                return;
            }
            Nodes=RootCandidates=ScoredRoots=0;
            ranking.Clear();
            turns.Settle(state,default,At(0).Position,false,plan,token,detectAlternative:false);
        }

        internal bool TryRank(State state,List<CastleDuelTurn.Placement> candidates,List<CastleMove> bestPlan,
            long stop,CancellationToken token,CastleDuelValue valueAtBoundary=null,int placementWidth=SearchWidth)
        {
            candidates?.Clear();
            bestPlan.Clear();
            ranking.Clear();
            Nodes=RootCandidates=ScoredRoots=0;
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
                RankRoots(state,root.Moves,placementWidth);
                int width=limitPlacements ? Math.Min(placementWidth,root.Moves.Count) : root.Moves.Count;
                RootCandidates=width;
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
                    var result=(Move:move,Value:Search(1,placementWidth));
                    if (keepBest && (ranking.Count==0 || Compare(result,best)<0))
                    {
                        best=result;
                        bestPlan.Clear();
                        bestPlan.AddRange(rootPlan);
                    }
                    ranking.Add(result);
                    ScoredRoots++;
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

        internal void RankRoots(State state,List<CastleDuelTurn.Placement> moves,int width)
        {
            turns.Rank(state,null,moves,DuelOrdering.Heuristic);
            int count=Math.Min(width,moves.Count);
            if (count<=CandidateCount || !preset.duelHand13Policy || !CastleDuelTurn.AtValueBoundary(state)) return;

            // Keep the complete heuristic fallback first. Use the policy to fill the remaining root slots.
            turns.Rank(state,preset.Hand13Policy,policyMoves,DuelOrdering.Mixed);
            Span<int> indices=stackalloc int[CastleMove.PlacementActionCount];
            for (int i=0;i<moves.Count;i++) indices[moves[i].Move.ActionIndex]=i;
            int next=CandidateCount;
            foreach (var move in policyMoves)
            {
                int index=indices[move.Move.ActionIndex];
                if (index<next) continue;
                indices[moves[next].Move.ActionIndex]=index;
                (moves[next],moves[index])=(moves[index],moves[next]);
                indices[move.Move.ActionIndex]=next;
                if (++next==count) break;
            }
        }

        static int Compare((CastleDuelTurn.Placement Move,double Value) left,(CastleDuelTurn.Placement Move,double Value) right)
        {
            int value=right.Value.CompareTo(left.Value);
            if (value!=0) return value;
            int rank=right.Move.Rank.CompareTo(left.Move.Rank);
            return rank!=0 ? rank : left.Move.Move.ActionIndex.CompareTo(right.Move.Move.ActionIndex);
        }

        double Search(int index,int placementWidth)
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
                if (!CastleDuelTurn.AtPlacement(state)) best=After(state,default,next,index+1,placementWidth);
                else
                {
                    turns.Rank(state,null,level.Moves,DuelOrdering.Heuristic);
                    if (state.active!=seat) best=After(state,level.Moves[0],next,index+1,placementWidth);
                    else
                    {
                        best=double.NegativeInfinity;
                        int width=limitPlacements ? Math.Min(placementWidth,level.Moves.Count) : level.Moves.Count;
                        for (int i=0; i<width; i++)
                            best=Math.Max(best,After(state,level.Moves[i],next,index+1,placementWidth));
                    }
                }
            }
            if (cache.Count<CacheLimit) cache.Add(key,best);
            return best;
        }

        double After(State state,CastleDuelTurn.Placement move,CastleSimulation next,int index,int width)
        {
            CheckBudget();
            turns.Settle(state,move,next,false,null,cancellation,detectAlternative:false);
            return Search(index,width);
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

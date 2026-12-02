using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleDuelPrior
    {
        const int CandidateCount=5, CacheLimit=32768;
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
        readonly Dictionary<CastlePosition,int> cache=new Dictionary<CastlePosition,int>();
        readonly List<Level> levels=new List<Level>();
        readonly List<(CastleDuelTurn.Placement Move,int Points)> ranking=new List<(CastleDuelTurn.Placement,int)>(66);
        readonly Score score=new Score();
        CancellationToken cancellation;
        long deadline;
        int seat;

        internal CastleDuelPrior(AiPreset preset)
        {
            this.preset=preset;
            turns=new CastleDuelTurn(preset);
        }

        internal int Nodes { get; private set; }

        internal bool TryRank(State state,List<CastleDuelTurn.Placement> candidates,long stop,CancellationToken token)
        {
            candidates.Clear();
            ranking.Clear();
            Nodes=0;
            seat=state.active;
            deadline=stop;
            cancellation=token;
            try
            {
                CheckBudget();
                var root=At(0);
                turns.Rank(state,null,root.Moves,DuelOrdering.Heuristic);
                var next=At(1).Position;
                foreach (var move in root.Moves)
                    ranking.Add((move,After(state,move,next,1)));
                ranking.Sort((left,right)=>
                {
                    int points=right.Points.CompareTo(left.Points);
                    if (points!=0) return points;
                    int rank=right.Move.Rank.CompareTo(left.Move.Rank);
                    return rank!=0 ? rank : left.Move.Move.ActionIndex.CompareTo(right.Move.Move.ActionIndex);
                });
                CheckBudget();
                for (int i=0; i<Math.Min(CandidateCount,ranking.Count); i++) candidates.Add(ranking[i].Move);
                return candidates.Count>0;
            }
            catch (SearchLimit) { return false; }
            finally { cache.Clear(); }
        }

        int Search(int index)
        {
            CheckBudget();
            Nodes++;
            var level=At(index);
            var state=level.Position.State;
            if (state.phase==Phase.Finished)
            {
                level.Position.Score(seat,score);
                return score.total;
            }

            var key=keys.Read(state,includeHidden:true);
            if (cache.TryGetValue(key,out int best)) return best;
            var next=At(index+1).Position;
            if (!CastleDuelTurn.AtPlacement(state)) best=After(state,default,next,index+1);
            else
            {
                turns.Rank(state,null,level.Moves,DuelOrdering.Heuristic);
                if (state.active!=seat) best=After(state,level.Moves[0],next,index+1);
                else
                {
                    best=int.MinValue;
                    foreach (var move in level.Moves) best=Math.Max(best,After(state,move,next,index+1));
                }
            }
            if (cache.Count<CacheLimit) cache.Add(key,best);
            return best;
        }

        int After(State state,CastleDuelTurn.Placement move,CastleSimulation next,int index)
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

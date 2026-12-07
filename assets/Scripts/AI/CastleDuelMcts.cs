using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleDuelMcts
    {
        sealed class Node
        {
            internal State Position;
            internal readonly int Seat;
            internal CastleDuelTurn.Placement[] Placements;
            internal List<Node> Children;
            internal CastlePosition PrimaryPosition;
            internal CastleMove[] Plan;
            internal int Next, Visits;
            internal double Total;
            internal double? Value;

            internal Node(State position) { Position=position; Seat=position.active; }

            internal Node Select(int seat,double exploration)
            {
                Node best=null;
                double bestValue=double.NegativeInfinity;
                double log=Math.Log(Visits);
                double sign=Seat==seat ? 1 : -1;
                foreach (var child in Children)
                {
                    double value=sign*child.Total/child.Visits+exploration*Math.Sqrt(log/child.Visits);
                    if (value<=bestValue) continue;
                    bestValue=value;
                    best=child;
                }
                return best;
            }
        }

        readonly CastleDuelTurn turns;
        readonly CastleDuelModel policy;
        readonly DuelOrdering ordering;
        readonly CastleDuelValue boundaryValue;
        readonly double exploration;
        readonly CastleSimulation settled, rollout;
        readonly CastlePositionKeys keys=new CastlePositionKeys();
        readonly List<CastleDuelTurn.Placement> ranked=new List<CastleDuelTurn.Placement>(66);
        readonly List<CastleMove> candidate=new List<CastleMove>();
        readonly List<Node> path=new List<Node>(24);
        readonly Score score=new Score();

        internal int Nodes { get; private set; }
        internal int CompletedIterations { get; private set; }
        internal DuelSearchStats Stats { get; private set; }

        internal CastleDuelMcts(AiPreset preset,CastleDuelValue boundaryValue,DuelOrdering ordering)
        {
            this.boundaryValue=boundaryValue;
            this.ordering=ordering;
            policy=preset.DuelPolicy;
            exploration=preset.exploration;
            turns=new CastleDuelTurn(preset);
            settled=new CastleSimulation(2,preset);
            rollout=new CastleSimulation(2,preset);
        }

        internal bool TryPlan(State state,List<CastleMove> plan,long stop,long firstStop,CancellationToken token,
            bool anchor,int width,int rootWidth,int iterations,IReadOnlyList<CastleDuelTurn.Placement> prior)
        {
            long start=Stopwatch.GetTimestamp();
            Nodes=CompletedIterations=0;
            Stats=new DuelSearchStats { FirstAction=-1, ReplyWidth=width };
            var root=new Node(state);
            bool AtBoundary(State position) => position.phase==Phase.Finished ||
                anchor && CastleDuelTurn.AtValueBoundary(position);

            try
            {
                while (CompletedIterations<iterations)
                {
                    long deadline=CompletedIterations==0 ? Math.Min(stop,firstStop) : stop;
                    bool HasTime()
                    {
                        token.ThrowIfCancellationRequested();
                        return Stopwatch.GetTimestamp()<deadline;
                    }

                    path.Clear();
                    var node=root;
                    path.Add(node);
                    while (!node.Value.HasValue && HasTime())
                    {
                        var child=Expand(node,node==root ? rootWidth : width,node==root ? prior : null,node==root,token);
                        node=child ?? node.Select(root.Seat,exploration);
                        path.Add(node);
                        if (child!=null) break;
                    }
                    if (!HasTime()) break;
                    double value;
                    if (node.Value.HasValue) value=node.Value.Value;
                    else
                    {
                        var position=node.Position;
                        // Roll out the same shortlist policy greedily to the same evaluation boundary as alpha-beta.
                        while (!AtBoundary(position) && HasTime())
                        {
                            turns.RankCandidates(position,policy,ranked,ordering,null);
                            var destination=position==settled.State ? rollout : settled;
                            turns.Settle(position,ranked[0],destination,false,null,token,detectAlternative:false);
                            Stats.Settlements++;
                            position=destination.State;
                        }
                        if (!HasTime()) break;
                        var leaf=position==rollout.State ? rollout : settled;
                        if (position!=leaf.State) leaf.State.CopyFrom(position);
                        value=position.phase==Phase.Finished ? CastleDuelSearch.TerminalValue(leaf,root.Seat,score) :
                            leaf.EvaluateDuelValue(boundaryValue,root.Seat);
                        if (AtBoundary(node.Position)) node.Value=value;
                    }
                    if (!HasTime()) break;
                    CompletedIterations++;
                    Stats.Leaves++;
                    foreach (var visited in path)
                    {
                        visited.Visits++;
                        visited.Total+=value;
                    }
                    if (CompletedIterations==1)
                    {
                        Stats.FirstMilliseconds=CastleDuelSearch.Elapsed(start);
                        Stats.FirstAction=Array.Find(path[1].Plan,move=>move.Is("place")).ActionIndex;
                    }
                }

                if (CompletedIterations==0) return false;
                Node best=root.Children[0];
                foreach (var child in root.Children)
                    if (child.Visits>best.Visits || child.Visits==best.Visits && child.Total>best.Total) best=child;
                Stats.RootWidth=root.Placements.Length;
                plan.Clear();
                plan.AddRange(best.Plan);
                return true;
            }
            finally { path.Clear(); }
        }

        Node Expand(Node node,int width,IReadOnlyList<CastleDuelTurn.Placement> prior,bool root,CancellationToken token)
        {
            if (node.Placements==null)
            {
                turns.RankCandidates(node.Position,policy,ranked,ordering,prior);
                int count=Math.Min(width,ranked.Count);
                node.Placements=new CastleDuelTurn.Placement[count];
                ranked.CopyTo(0,node.Placements,0,count);
                node.Children=new List<Node>(count);
            }
            while (node.Next<node.Placements.Length)
            {
                bool alternate=node.PrimaryPosition!=null;
                bool available=turns.Settle(node.Position,node.Placements[node.Next],settled,alternate,root ? candidate : null,token);
                Stats.Settlements++;
                if (!alternate && available) node.PrimaryPosition=keys.Read(settled.State,includeHidden:true);
                else
                {
                    bool duplicate=alternate && (!available || node.PrimaryPosition.Equals(keys.Read(settled.State,includeHidden:true)));
                    node.PrimaryPosition=null;
                    node.Next++;
                    if (duplicate) continue;
                }
                var child=new Node(settled.State.Copy());
                if (root) child.Plan=candidate.ToArray();
                node.Children.Add(child);
                Nodes++;
                return child;
            }
            node.Position=null;
            return null;
        }
    }
}

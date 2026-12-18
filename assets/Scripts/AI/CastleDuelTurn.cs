using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal enum DuelOrdering { Mixed, Heuristic, Diverse }

    internal sealed class CastleDuelTurn
    {
        internal const double PlacementHeuristicWeight = .4;

        internal readonly struct Placement
        {
            internal readonly CastleMove Move;
            internal readonly int Coins;
            internal readonly double Rank;

            internal Placement(CastleMove move,int coins,double rank)
            { Move=move; Coins=coins; Rank=rank; }
        }

        readonly CastleSimulation scratch;
        readonly CastleMove[] moves=new CastleMove[512];
        readonly CastleDuelPolicy placementPolicy = new CastleDuelPolicy();
        static readonly CastleMove CoinTrade=new CastleMove("trade:3");
        static readonly Comparison<Placement> ByRank=(a,b) =>
            b.Rank!=a.Rank ? b.Rank.CompareTo(a.Rank) : a.Move.ActionIndex.CompareTo(b.Move.ActionIndex);

        // Placement ranking already visits each funded destination once.
        internal CastleDuelTurn(AiPreset preset) => scratch=new CastleSimulation(2,preset,useSeatPolicy:false);

        internal static bool AtPlacement(State state) => state.phase==Phase.Playing && !state.placed && state.tasks.Count==0;
        internal static int Hand(State state) => 6*(state.round-1)+state.turn+1;
        internal static bool AtValueBoundary(State state) => state.round==3 && state.turn==0 && AtPlacement(state);

        internal void RankCandidates(State state,CastleDuelModel policy,List<Placement> placements,DuelOrdering ordering,
            IReadOnlyList<Placement> prior)
        {
            if (prior==null && AtPlacement(state))
            {
                Rank(state,policy,placements,ordering);
                return;
            }
            placements.Clear();
            if (prior==null) placements.Add(default);
            else placements.AddRange(prior);
        }

        internal void Rank(State state,CastleDuelModel policy,List<Placement> placements,
            DuelOrdering ordering=DuelOrdering.Mixed)
        {
            placements.Clear();
            scratch.State.CopyFrom(state);
            if (policy!=null || ordering==DuelOrdering.Heuristic)
            {
                if (ordering!=DuelOrdering.Heuristic)
                    placementPolicy.Predict(scratch,policy,includeHidden:true);
                int currentCoins=state.players[state.active].Get(Resource.Coin);
                int availableSeals=state.players[state.active].Get(Resource.Seal);
                var stock=scratch.State.players[state.active].resources;
                for (int i=0; i<availableSeals; i++) scratch.Apply(CoinTrade);
                int count=scratch.WriteMoves(moves);
                int heuristicIndex=-1;
                double bestHeuristic=double.NegativeInfinity;
                for (int i=0; i<count; i++)
                {
                    var move=moves[i];
                    if (!move.Is("place")) continue;
                    int coins=Math.Max(0,-scratch.PlacementDifference(move)-currentCoins);
                    stock[(int)Resource.Coin]=currentCoins+coins;
                    stock[(int)Resource.Seal]=availableSeals-coins;
                    double heuristic=PlacementHeuristicWeight*scratch.PlacementValue(move)-.5*coins;
                    double rank=ordering==DuelOrdering.Heuristic ? heuristic : placementPolicy[move.ActionIndex]+heuristic;
                    if (heuristic>bestHeuristic || heuristic==bestHeuristic && move.ActionIndex<heuristicIndex)
                    {
                        bestHeuristic=heuristic;
                        heuristicIndex=move.ActionIndex;
                    }
                    placements.Add(new Placement(move,coins,rank));
                }
                placements.Sort(ByRank);
                if (ordering==DuelOrdering.Diverse && placements.Count>2)
                {
                    int alternative=placements.FindIndex(move=>move.Move.ActionIndex==heuristicIndex);
                    if (alternative>1)
                    {
                        var reserved=placements[alternative];
                        placements.RemoveAt(alternative);
                        placements.Insert(1,reserved);
                    }
                }
                return;
            }
            ulong seen=0;
            int seenOverflow=0;
            int seals=state.players[state.active].Get(Resource.Seal);
            for (int coins=0; coins<=seals; coins++)
            {
                int count=scratch.WriteMoves(moves);
                for (int i=0; i<count; i++)
                {
                    var move=moves[i];
                    if (!move.Is("place")) continue;
                    int index=move.ActionIndex;
                    if (index<64)
                    {
                        ulong bit=1UL<<index;
                        if ((seen&bit)!=0) continue;
                        seen|=bit;
                    }
                    else
                    {
                        int bit=1<<(index-64);
                        if ((seenOverflow&bit)!=0) continue;
                        seenOverflow|=bit;
                    }
                    placements.Add(new Placement(move,coins,scratch.MoveValue(move)-1.25*coins));
                }
                if (coins<seals) scratch.Apply(CoinTrade);
            }
            placements.Sort(ByRank);
        }

        // The second line changes at most one choice before continuing greedily.
        internal bool Settle(State state,Placement placement,CastleSimulation destination,bool alternate,
            List<CastleMove> plan,CancellationToken cancellation,bool detectAlternative=true) =>
            Settle(state,placement.Move,placement.Coins,destination,alternate,plan,cancellation,detectAlternative);

        internal void SettleDraft(State state,CastleMove choice,CastleSimulation destination,List<CastleMove> plan,
            CancellationToken cancellation) => Settle(state,choice,0,destination,false,plan,cancellation,false);

        bool Settle(State state,CastleMove first,int coins,CastleSimulation destination,bool alternate,
            List<CastleMove> plan,CancellationToken cancellation,bool detectAlternative)
        {
            destination.State.CopyFrom(state);
            plan?.Clear();
            bool changed=false;
            bool hasAlternative=false;
            if (!destination.SimplifiesActions)
                for (int i=0; i<coins; i++) Apply(CoinTrade);
            if (first.Id!=null) Apply(first);
            for (int step=0; step<124; step++)
            {
                cancellation.ThrowIfCancellationRequested();
                int count=destination.WriteMoves(moves,pruneRewards:false);
                var best=moves[0];
                double bestRank=double.NegativeInfinity;
                for (int i=0; i<count; i++)
                {
                    var move=moves[i];
                    double rank=destination.MoveValue(move);
                    if (rank<=bestRank) continue;
                    bestRank=rank;
                    best=move;
                }
                if (alternate ? !changed : detectAlternative && !hasAlternative)
                {
                    double nextRank=double.NegativeInfinity;
                    var option=best;
                    for (int i=0; i<count; i++)
                    {
                        var move=moves[i];
                        if (move.Equals(best) || !RetainAlternative(destination.State,best,move)) continue;
                        hasAlternative=true;
                        if (!alternate) break;
                        double rank=destination.MoveValue(move);
                        if (rank<=nextRank) continue;
                        nextRank=rank;
                        option=move;
                    }
                    changed=!option.Equals(best);
                    best=option;
                }
                Apply(best);
                if (best.Is("confirm")) return alternate ? changed : hasAlternative;
            }
            throw new InvalidOperationException("Could not finish the White Castle action chain.");

            void Apply(CastleMove move)
            {
                destination.Apply(move);
                plan?.Add(move);
            }
        }

        internal static bool RetainAlternative(State state,CastleMove best,CastleMove move)
        {
            var player=state.players[state.active];
            if (best.Is("resource") && move.Is("resource"))
                return Threshold(state,player,best.First) || Threshold(state,player,move.First);
            if (best.Is("resources") && move.Is("resources"))
            {
                ReadOnlySpan<int> first = stackalloc[] { best.First,best.Second,best.Third };
                ReadOnlySpan<int> second = stackalloc[] { move.First,move.Second,move.Third };
                for (int resource = 0; resource < first.Length; resource++)
                    for (int gained = Math.Min(first[resource],second[resource])+1;
                        gained <= Math.Max(first[resource],second[resource]); gained++)
                        if (Threshold(state,player,resource,gained)) return true;
                return false;
            }
            if (best.Is("confirm") && move.Is("trade")) return Threshold(state,player,move.First);
            if (best.Is("climb") && move.Is("climb"))
                return best.Second != move.Second || best.Third != move.Third ||
                    Rules.Floor(player.courtiers[best.First]) != Rules.Floor(player.courtiers[move.First]);
            return best.Is("garden") && move.Is("garden") && best.First%2!=move.First%2 ||
                best.Is("yard") && move.Is("yard") && best.First!=move.First;
        }

        internal static bool Threshold(State state,Player player,int resource,int gained=1)
        {
            int after=player.resources[resource]+gained;
            switch ((Resource)resource)
            {
                case Resource.Food:
                    foreach (int garden in state.gardens)
                        if (Catalog.GardenCost[garden-1]==after) return true;
                    return false;
                case Resource.Iron: return after==1 || after==3 || after==5;
                case Resource.Pearl: return after==2 || after==5;
                case Resource.Coin: return after==2 || after==3 || after==5;
                default: return false;
            }
        }
    }
}

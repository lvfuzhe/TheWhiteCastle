using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleTurnReview
    {
        const double OpeningGardenMargin = 1;
        const double DevelopmentPreparationMargin = 1.5;
        const int DevelopmentCandidates = 3;
        static readonly Resource[] DevelopmentResources = { Resource.Food,Resource.Pearl,Resource.Coin,Resource.Seal };

        enum DevelopmentGoal { None, FreeGarden, PaidGarden, Advance, Prepare, Compare }

        readonly struct DevelopmentSearch
        {
            internal readonly DevelopmentGoal Goal;
            internal readonly int Seat;
            readonly Player reference;

            internal DevelopmentSearch(DevelopmentGoal goal, int seat, Player reference)
            {
                Goal = goal;
                Seat = seat;
                this.reference = reference;
            }

            internal bool Active => Goal != DevelopmentGoal.None;
            internal bool Preparing => Goal == DevelopmentGoal.Prepare;
            internal bool GardenOnly => Goal == DevelopmentGoal.FreeGarden || Goal == DevelopmentGoal.PaidGarden;
            internal bool Targeted => GardenOnly || Goal == DevelopmentGoal.Advance;

            bool Reached(Player player)
            {
                if (Goal == DevelopmentGoal.PaidGarden)
                    return CountGardens(player,false) > CountGardens(reference,false);
                return CountGardens(player,true) > CountGardens(reference,true) ||
                    Goal == DevelopmentGoal.Advance && (CountGardens(player,false) > CountGardens(reference,false) ||
                        CourtierAdvanced(reference,player));
            }

            internal bool Accepts(Player player) =>
                Targeted ? Reached(player) : !Preparing || FundingHint(player) > 0;

            internal double PathHint(Player player) => Targeted && Reached(player) ? 3 : 0;

            internal double FundingHint(Player player)
            {
                if (!Preparing) return 0;
                var baseline = reference;
                int Added(Resource resource, int limit) =>
                    Math.Max(0,Math.Min(limit,player.Get(resource))-Math.Min(limit,baseline.Get(resource)));
                return .7*Added(Resource.Food,5) + .85*Added(Resource.Pearl,5) +
                    .4*Added(Resource.Coin,6) + .5*Added(Resource.Seal,3);
            }
        }

        internal static bool CanReviewDevelopment(State state)
        {
            if (state.phase != Phase.Playing || state.placed || state.tasks.Count != 0) return false;
            var player = state.players[state.active];
            return Array.IndexOf(player.gardeners,-1) >= 0 || Array.Exists(player.courtiers,room => room < 6) ||
                HasPaidGarden(player);
        }

        internal static bool CanReviewPaidGarden(State state)
        {
            if (state.round != State.RoundCount || state.turn >= 2*state.players.Length ||
                state.phase != Phase.Playing || state.placed || state.tasks.Count != 0) return false;
            var player = state.players[state.active];
            if (Array.IndexOf(player.gardeners,-1) < 0) return false;
            int food = player.Get(Resource.Food) + player.Get(Resource.Seal)/2;
            for (int plot = 0; plot < state.gardens.Length; plot += 2)
                if (Array.IndexOf(player.gardeners,plot) < 0 && food >= Catalog.GardenCost[state.gardens[plot]-1])
                    return true;
            return false;
        }

        internal bool ReviewPaidGarden(CastleSimulation root, List<CastleMove> plan, int seed,
            long deadline, CancellationToken cancellation)
        {
            var start = root.State;
            int seat = start.active;
            var player = start.players[seat];
            if (Expired(deadline,cancellation)) return false;
            var original = ReadPlan(root,plan,0,deadline,cancellation,priceDevelopment:true);
            if (original == null || CountGardens(original.State.players[seat],false) > CountGardens(player,false)) return false;

            long now = Stopwatch.GetTimestamp();
            long searchDeadline = deadline == long.MaxValue ? deadline : now+(deadline-now)*2/3;
            var target = new DevelopmentSearch(DevelopmentGoal.PaidGarden,seat,player);
            var candidates = FindTurns(start,false,AlternativeCount,0,searchDeadline,cancellation,
                endgame:true,development:target,placementLimit:12);
            Line winner = null;
            double best = 0;
            foreach (var candidate in candidates)
            {
                if (candidate.Value <= original.Value || Expired(deadline,cancellation)) break;
                if (!TryCompareReplies(original.State,candidate.State,seat,seed,deadline,cancellation,
                    out double advantage,requireTerminal:true) || advantage <= best) continue;
                best = advantage;
                winner = candidate;
            }
            if (winner == null) return false;
            plan.Clear();
            plan.AddRange(winner.Moves);
            return true;
        }

        static bool HasPaidGarden(Player player) => CountGardens(player,false) > 0;

        static int CountGardens(Player player, bool free)
        {
            int count = 0;
            foreach (int garden in player.gardeners)
                if (garden >= 0 && (garden%2 == 1) == free) count++;
            return count;
        }

        static bool CourtierAdvanced(Player before, Player after)
        {
            for (int index = 0; index < before.courtiers.Length; index++)
                if (Rules.Floor(after.courtiers[index]) > Rules.Floor(before.courtiers[index])) return true;
            return false;
        }

        internal bool ReviewDevelopment(CastleSimulation root, List<CastleMove> plan, AiRoundWeights weights, int seed,
            long deadline, CancellationToken cancellation)
        {
            var start = root.State;
            int seat = start.active;
            var player = start.players[seat];
            if (Expired(deadline,cancellation)) return false;
            var original = ReadPlan(root,plan,weights.gardenIncome,deadline,cancellation,priceDevelopment:true);
            if (original == null) return false;

            var settled = original.State.players[seat];
            if (Deployed(player,settled) || settled.Get(Resource.Point) > player.Get(Resource.Point) ||
                settled.Get(Resource.Influence) > player.Get(Resource.Influence)) return false;
            if (start.round == 1 && CountGardens(player,true) == 0 &&
                Array.IndexOf(player.gardeners,-1) >= 0)
            {
                long now = Stopwatch.GetTimestamp();
                long gardenDeadline = deadline == long.MaxValue ? deadline : now+(deadline-now)*2/3;
                var garden = FindDevelopment(start,DevelopmentGoal.FreeGarden,gardenDeadline,cancellation);
                if (garden != null && garden.Value >= original.Value+OpeningGardenMargin &&
                    TryCompareReplies(original.State,garden.State,seat,seed,deadline,cancellation,out double reply,2) &&
                    reply >= -.08)
                {
                    plan.Clear();
                    plan.AddRange(garden.Moves);
                    return true;
                }
            }

            if (Expired(deadline,cancellation)) return false;

            var funding = new DevelopmentSearch(DevelopmentGoal.Prepare,seat,settled);
            var candidates = FindTurns(start,true,DevelopmentCandidates,weights.gardenIncome,deadline,cancellation,
                endgame:true,development:funding);
            if (candidates.Count == 0 || Expired(deadline,cancellation)) return false;
            var next = NextPlacement(original.State,seat,deadline,cancellation);
            var reference = next == null ? null : FindDevelopment(next,DevelopmentGoal.Compare,deadline,cancellation);
            if (reference == null) return false;

            Line winner = null;
            double best = DevelopmentPreparationMargin;
            foreach (var candidate in candidates)
            {
                double credit = DevelopmentPreparationGain(start,candidate.State,settled,deadline,cancellation,out double value);
                double gain = (1-PreparationDiscount)*(candidate.Value-original.Value) +
                    PreparationDiscount*Math.Min(credit,value-reference.Value);
                if (credit < 1 || gain <= best ||
                    !TryCompareReplies(original.State,candidate.State,seat,seed,deadline,cancellation,out double reply,2) ||
                    reply < 0) continue;
                winner = candidate;
                best = gain;
            }
            if (winner == null) return false;
            plan.Clear();
            plan.AddRange(winner.Moves);
            return true;
        }

        Line FindDevelopment(State state, DevelopmentGoal goal, long deadline, CancellationToken cancellation)
        {
            int seat = state.active;
            var target = new DevelopmentSearch(goal,seat,state.players[seat]);
            var lines = FindTurns(state,!target.Targeted,1,preset.ForRound(state.round).gardenIncome,
                deadline,cancellation,endgame:true,development:target);
            return lines.Count == 0 ? null : lines[0];
        }

        internal double DevelopmentPreparationGain(State start, State settled, Player reference, long deadline,
            CancellationToken cancellation, out double fundedValue)
        {
            fundedValue = double.NegativeInfinity;
            int seat = start.active;
            var prepared = settled.players[seat];
            var funding = new DevelopmentSearch(DevelopmentGoal.Prepare,seat,reference);
            if (!funding.Accepts(prepared)) return 0;
            bool crossesRound = start.round != settled.round || start.turn >= 2*start.players.Length;
            int paid = 0, oldPaid = 0;
            var next = crossesRound ? NextAfterGardenPayments(settled,seat,deadline,cancellation,out paid) :
                NextPlacement(settled,seat,deadline,cancellation);
            if (next == null) return 0;
            bool betweenRounds = next.round != start.round;
            var without = (betweenRounds ? settled : next).Copy();
            var stock = without.players[seat].resources;
            foreach (var resource in DevelopmentResources)
                stock[(int)resource] = Math.Max(0,stock[(int)resource]-Math.Max(0,prepared.Get(resource)-reference.Get(resource)));
            if (betweenRounds)
            {
                without = NextAfterGardenPayments(without,seat,deadline,cancellation,out oldPaid);
                if (without == null) return 0;
            }

            bool paidExtra = (paid & ~oldPaid) != 0;
            var funded = FindDevelopment(next,DevelopmentGoal.Advance,deadline,cancellation);
            if (paidExtra)
            {
                var best = FindDevelopment(next,DevelopmentGoal.Compare,deadline,cancellation);
                if (best != null && (funded == null || best.Value > funded.Value)) funded = best;
            }
            if (funded == null || Expired(deadline,cancellation) ||
                !paidExtra && CanReplay(without,funded.Moves,deadline,cancellation)) return 0;
            var unfunded = FindDevelopment(without,DevelopmentGoal.Compare,deadline,cancellation);
            if (unfunded == null || Expired(deadline,cancellation)) return 0;
            fundedValue = funded.Value;
            return Math.Max(0,funded.Value-unfunded.Value);
        }

        State NextAfterGardenPayments(State start, int seat, long deadline, CancellationToken cancellation, out int payments)
        {
            int paid = 0, pending = -1;
            void RecordPayment(State state, CastleMove move)
            {
                if (state.active != seat || state.phase != Phase.RoundEnd || state.tasks.Count == 0) return;
                var task = state.tasks[0];
                if (task.kind == "round-gardens" && move.Is("pay-effect"))
                    paid |= 1 << task.children[move.First].arg;
                else if (task.kind == "round-gardens" && move.Is("round-garden"))
                    pending = move.First%2 == 0 ? move.First : -1;
                else if (pending >= 0 && !move.Is("trade"))
                {
                    if (task.kind == "pay" && move.Is("tile")) paid |= 1 << pending;
                    pending = -1;
                }
            }
            var next = NextPlacement(start,seat,deadline,cancellation,beforeReply:RecordPayment);
            payments = paid;
            return next;
        }
    }
}

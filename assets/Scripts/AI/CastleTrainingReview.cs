using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleTurnReview
    {
        const int TrainingFollowUpSteps = 16;
        const int PreparationCandidates = 3;
        const double TrainingMargin = 1;
        const double ClearTrainingGain = 4;

        enum TrainingGoal { None, Deploy, Prepare, Compare }

        readonly struct TrainingSearch
        {
            internal readonly TrainingGoal Goal;
            internal readonly int Seat;
            internal readonly int HeavyRequired;
            readonly Player reference;

            internal TrainingSearch(TrainingGoal goal, int seat, Player reference = null, int heavyRequired = 0)
            {
                Goal = goal;
                Seat = seat;
                this.reference = reference;
                HeavyRequired = heavyRequired;
            }

            internal bool Active => Goal != TrainingGoal.None;

            internal bool Accepts(Player player) => Goal != TrainingGoal.Prepare ||
                Array.IndexOf(player.warriors,-1) >= 0 &&
                (player.Get(Resource.Iron) > reference.Get(Resource.Iron) ||
                    AvailableIron(player) >= 3 && GainedStock(reference,player) ||
                    FreeWarriorSlots(player) > FreeWarriorSlots(reference));

            internal bool Reached(Player player, int trainingRequired) => TrainingValue(player) >= trainingRequired &&
                (HeavyRequired == 0 || CountWarriors(player,2) >= HeavyRequired);

            internal double Rank(double value, Player player) => Goal == TrainingGoal.Prepare
                ? value + .7*Math.Min(5,player.Get(Resource.Iron)) + .5*FreeWarriorSlots(player)
                : value;
        }

        static int AvailableIron(Player player) => player.Get(Resource.Iron) + player.Get(Resource.Seal)/2;

        static int FreeWarriorSlots(Player player)
        {
            int slots = 0;
            foreach (int yard in player.warriors) if (yard < 0) slots++;
            return slots;
        }

        internal bool ReviewTraining(CastleSimulation root, List<CastleMove> plan, AiRoundWeights weights, int seed,
            long directDeadline, long deadline, CancellationToken cancellation)
        {
            int seat = root.PlayerToMove;
            var start = root.State.players[seat];
            if (FreeWarriorSlots(start) == 0 || Expired(directDeadline,cancellation)) return false;
            var original = ReadPlan(root,plan,weights.gardenIncome,directDeadline,cancellation);
            if (original == null) return false;

            var settled = original.State.players[seat];
            bool cheap = CountWarriors(settled,0) > CountWarriors(start,0);
            bool alreadyTrained = TrainingValue(settled) > TrainingValue(start);
            bool heavyTraining = CountWarriors(settled,2) > CountWarriors(start,2);
            bool last = root.IsLastPlacement;
            var chosen = original;
            if (!alreadyTrained || cheap || !heavyTraining && AvailableIron(start) >= 4)
            {
                var direct = FindTraining(root.State,weights.gardenIncome,directDeadline,cancellation);
                if (direct != null && direct.Value >= original.Value+TrainingMargin)
                    chosen = direct;
            }

            var immediate = chosen.State.players[seat];
            bool nearHeavy = CountWarriors(immediate,1) > CountWarriors(start,1) &&
                CountWarriors(immediate,2) == CountWarriors(start,2) && AvailableIron(start) >= 4;
            bool saveForTraining = cheap && chosen.Value-original.Value < ClearTrainingGain ||
                chosen == original && !alreadyTrained && AvailableIron(start) < 5;
            if (!last && (nearHeavy || saveForTraining) && !Expired(deadline,cancellation))
                chosen = ComparePreparation(root.State,chosen,weights,seed,nearHeavy,deadline,cancellation);
            if (chosen == original) return false;
            plan.Clear();
            plan.AddRange(chosen.Moves);
            return true;
        }

        static int CountWarriors(Player player, int yard)
        {
            int count = 0;
            foreach (int position in player.warriors) if (position == yard) count++;
            return count;
        }

        Line ReadPlan(CastleSimulation root, List<CastleMove> plan, double gardenWeight, long deadline,
            CancellationToken cancellation, bool priceDevelopment = false)
        {
            probe.CopyFrom(root);
            int seat = root.PlayerToMove;
            foreach (var move in plan)
            {
                if (Expired(deadline,cancellation) || probe.PlayerToMove != seat) return null;
                double value = move.Is("confirm") ? TurnValue(seat,gardenWeight,priceTraining:!priceDevelopment,
                    priceDevelopment:priceDevelopment) : 0;
                if (!probe.TryApply(move,out _)) return null;
                if (move.Is("confirm")) return new Line(probe.State.Copy(),plan,value);
            }
            return null;
        }

        Line FindTraining(State start, double gardenWeight, long deadline, CancellationToken cancellation,
            bool heavyOnly = false)
        {
            int seat = start.active;
            if (FreeWarriorSlots(start.players[seat]) == 0) return null;
            int heavy = heavyOnly ? CountWarriors(start.players[seat],2)+1 : 0;
            var training = new TrainingSearch(TrainingGoal.Deploy,seat,heavyRequired:heavy);
            var found = FindTurns(start,true,1,gardenWeight,deadline,cancellation,endgame:true,
                trainingRequired:TrainingValue(start.players[seat])+1,training:training);
            return found.Count == 0 ? null : found[0];
        }

        Line ComparePreparation(State start, Line chosen, AiRoundWeights weights, int seed, bool heavyOnly,
            long deadline, CancellationToken cancellation)
        {
            int seat = start.active;
            var baseline = chosen.State.players[seat];
            var goal = new TrainingSearch(TrainingGoal.Prepare,seat,baseline);
            var candidates = FindTurns(start,true,PreparationCandidates,weights.gardenIncome,deadline,cancellation,
                endgame:true,training:goal);
            if (candidates.Count == 0 || Expired(deadline,cancellation)) return chosen;

            var next = NextPlacement(chosen.State,seat,deadline,cancellation);
            double? reference = next == null ? null : BestNextValue(next,deadline,cancellation);
            if (!reference.HasValue) return chosen;
            var winner = chosen;
            double best = TrainingMargin;
            foreach (var candidate in candidates)
            {
                if (TrainingValue(candidate.State.players[seat]) > TrainingValue(start.players[seat])) continue;
                var future = NextPlacement(candidate.State,seat,deadline,cancellation);
                if (future == null) break;
                var funded = FindTraining(future,preset.ForRound(future.round).gardenIncome,deadline,cancellation,heavyOnly);
                if (funded == null || Expired(deadline,cancellation)) continue;
                double gain = PreparationDiscount*(funded.Value-reference.Value) +
                    (1-PreparationDiscount)*(candidate.Value-chosen.Value);
                if (gain <= best || !ImprovesTraining(future,funded,baseline,candidate.State,
                    deadline,cancellation,heavyOnly)) continue;

                // Recheck the route after a second opponent reply with the same random seed on both arms.
                int replySeed = unchecked(seed+104729);
                var second = NextPlacement(candidate.State,seat,deadline,cancellation,new Random(replySeed));
                if (second == null || !CanReplay(second,funded.Moves,deadline,cancellation)) continue;
                var other = NextPlacement(chosen.State,seat,deadline,cancellation,new Random(replySeed));
                if (other == null) break;
                double? otherValue = BestNextValue(other,deadline,cancellation);
                if (!otherValue.HasValue) break;
                probe.State.CopyFrom(second);
                foreach (var move in funded.Moves)
                {
                    if (move.Is("confirm")) break;
                    probe.Apply(move);
                }
                double secondGain = PreparationDiscount*(TurnValue(seat,preset.ForRound(second.round).gardenIncome,
                    priceTraining:true)-otherValue.Value) + (1-PreparationDiscount)*(candidate.Value-chosen.Value);
                if (secondGain <= 0 || (gain+secondGain)/2 <= best) continue;
                best = (gain+secondGain)/2;
                winner = candidate;
            }
            return winner;
        }

        double? BestNextValue(State next, long deadline, CancellationToken cancellation)
        {
            double gardenWeight = preset.ForRound(next.round).gardenIncome;
            var goal = new TrainingSearch(TrainingGoal.Compare,next.active);
            var general = FindTurns(next,true,1,gardenWeight,deadline,cancellation,endgame:true,training:goal);
            var training = FindTraining(next,gardenWeight,deadline,cancellation);
            if (Expired(deadline,cancellation) || general.Count == 0) return null;
            return Math.Max(general[0].Value,training?.Value ?? double.NegativeInfinity);
        }

        bool ImprovesTraining(State next, Line funded, Player baseline, State settled, long deadline,
            CancellationToken cancellation, bool heavyOnly)
        {
            int seat = next.active;
            bool betweenRounds = next.round != settled.round;
            var without = (betweenRounds ? settled : next).Copy();
            var prepared = settled.players[seat];
            var player = without.players[seat];
            for (int index = 0; index <= (int)Resource.Seal; index++)
                player.resources[index] = Math.Max(0,player.resources[index] -
                    Math.Max(0,prepared.resources[index]-baseline.resources[index]));
            int slotsSpent = Math.Max(0,FreeWarriorSlots(prepared)-FreeWarriorSlots(baseline));
            for (int index = 0; index < slotsSpent; index++)
            {
                int slot = Array.IndexOf(player.warriors,-1);
                if (slot >= 0) player.warriors[slot] = 0;
            }
            if (betweenRounds)
            {
                without = NextPlacement(without,seat,deadline,cancellation);
                if (without == null) return false;
            }
            if (CanReplay(without,funded.Moves,deadline,cancellation)) return false;
            var unfunded = FindTraining(without,preset.ForRound(without.round).gardenIncome,deadline,cancellation,heavyOnly);
            return !Expired(deadline,cancellation) && (unfunded == null || funded.Value > unfunded.Value+TrainingMargin);
        }

        bool CanReplay(State start, List<CastleMove> moves, long deadline, CancellationToken cancellation)
        {
            probe.State.CopyFrom(start);
            foreach (var move in moves)
                if (Expired(deadline,cancellation) || !probe.TryApply(move,out _,enforceDeployment:true)) return false;
            return true;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleTurnReview
    {
        const int PathsPerPlacement = 4, FollowUpSteps = 6, FinalFollowUpSteps = 10, AlternativeCount = 2, ReplySamples = 8;
        const int ResourceReviewPlacements = 8, ResourceReplySamples = 4;
        const double MinDeploymentGain = 2, PreparationDiscount = .8;
        readonly CastleSimulation probe;
        readonly CastlePositionKeys keys;
        readonly AiPreset preset;
        readonly CastleMove[] moves = new CastleMove[512], hints = new CastleMove[512];
        readonly Score score = new Score();
        readonly double[] utilities;

        sealed class Line
        {
            internal readonly State State;
            internal readonly List<CastleMove> Moves;
            internal readonly double Value;

            internal Line(State state, List<CastleMove> moves, double value)
            {
                State = state;
                Moves = moves;
                Value = value;
            }
        }

        internal CastleTurnReview(int players, AiPreset preset, CastlePositionKeys keys)
        {
            probe = new CastleSimulation(players,preset);
            this.keys = keys;
            this.preset = preset;
            utilities = new double[players];
        }

        internal void Review(CastleSimulation root, List<CastleMove> plan, AiRoundWeights weights, int seed,
            long deadline, CancellationToken cancellation, bool endgame = false, bool requireWarriorUpgrade = false)
        {
            int placement = plan.FindIndex(move=>move.Is("place"));
            if (placement < 0 || (!endgame && plan[placement].Second != 7) || Expired(deadline,cancellation)) return;
            int seat = root.PlayerToMove;
            probe.CopyFrom(root);
            Line original = null;
            foreach (var move in plan)
            {
                if (probe.PlayerToMove != seat || Expired(deadline,cancellation)) return;
                double value = move.Is("confirm") ? TurnValue(seat,weights.gardenIncome) : 0;
                if (!probe.TryApply(move,out _)) return;
                if (move.Is("confirm"))
                {
                    original = new Line(probe.State.Copy(),plan,value);
                    break;
                }
            }
            if (original == null) return;
            int trainingRequired = requireWarriorUpgrade ? TrainingValue(original.State.players[seat])+1 : 0;
            var candidates = FindTurns(root.State, endgame, AlternativeCount, weights.gardenIncome,
                deadline, cancellation, endgame, trainingRequired);
            if (candidates.Count == 0) return;

            var reference = weights.reviewNextTurn ? NextTurn(original,seat,deadline,cancellation) : original;
            if (reference == null) return;
            Line best = null;
            double bestAdvantage = 0;
            foreach (var candidate in candidates)
            {
                var continuation = weights.reviewNextTurn ? NextTurn(candidate,seat,deadline,cancellation) : candidate;
                if (continuation == null || continuation.Value - reference.Value < (endgame ? 1 : weights.turnReviewMinGain)) continue;
                if (TryCompareReplies(reference.State,continuation.State,seat,seed,deadline,cancellation,out double advantage)
                    && advantage > bestAdvantage)
                {
                    bestAdvantage = advantage;
                    best = candidate;
                }
            }
            if (best != null)
            {
                plan.Clear();
                plan.AddRange(best.Moves);
            }
        }

        internal void ReviewResourceUse(CastleSimulation root, List<CastleMove> plan, AiRoundWeights weights, int seed,
            long deadline, CancellationToken cancellation)
        {
            int seat = root.PlayerToMove;
            var startingPlayer = root.State.players[seat];
            probe.CopyFrom(root);
            foreach (var move in plan)
            {
                if (Expired(deadline,cancellation) || probe.PlayerToMove != seat) return;
                if (!move.Is("confirm"))
                {
                    if (!probe.TryApply(move,out _)) return;
                    continue;
                }

                var after = probe.State.players[seat];
                if (Deployed(startingPlayer,after) || after.Get(Resource.Point) != startingPlayer.Get(Resource.Point) ||
                    after.Get(Resource.Influence) != startingPlayer.Get(Resource.Influence) ||
                    !GainedStock(startingPlayer,after)) return;
                double originalValue = TurnValue(seat,weights.gardenIncome,pricePreparation:true);
                if (!probe.TryApply(move,out _)) return;
                var original = probe.State.Copy();
                var alternatives = FindTurns(root.State,false,1,weights.gardenIncome,deadline,cancellation,
                    endgame:true,pricePreparation:true,requireDeployment:true);
                if (alternatives.Count == 0) return;
                var deployment = alternatives[0];
                double advantage = deployment.Value-originalValue;
                if (advantage < MinDeploymentGain) return;
                double? preparation = PreparationGain(root.State,original,deadline,cancellation);
                if (!preparation.HasValue || advantage < MinDeploymentGain+PreparationDiscount*preparation.Value) return;
                if (!TryCompareReplies(original,deployment.State,seat,seed,deadline,cancellation,out double reply,
                    ResourceReplySamples) || reply <= 0) return;
                plan.Clear();
                plan.AddRange(deployment.Moves);
                return;
            }
        }

        static bool GainedStock(Player before, Player after)
        {
            for (int index = 0; index <= (int)Resource.Seal; index++)
                if (after.resources[index] > before.resources[index]) return true;
            return false;
        }

        static bool Deployed(Player before, Player after) =>
            !before.gardeners.AsSpan().SequenceEqual(after.gardeners) ||
            !before.warriors.AsSpan().SequenceEqual(after.warriors) ||
            !before.courtiers.AsSpan().SequenceEqual(after.courtiers);

        internal double? PreparationGain(State start, State settled, long deadline, CancellationToken cancellation)
        {
            int seat = start.active;
            var next = NextPlacement(settled,seat,deadline,cancellation);
            if (next == null) return null;
            var without = (next.round == start.round ? next : settled).Copy();
            var stock = without.players[seat].resources;
            for (int index = 0; index <= (int)Resource.Seal; index++)
                stock[index] = Math.Max(0,stock[index] - Math.Max(0,
                    settled.players[seat].resources[index] - start.players[seat].resources[index]));
            if (next.round != start.round)
            {
                // The extra stock can also fund a garden activation between turns.
                without = NextPlacement(without,seat,deadline,cancellation);
                if (without == null) return null;
            }

            double gardenWeight = preset.ForRound(next.round).gardenIncome;
            var funded = FindTurns(next,true,1,gardenWeight,deadline,cancellation,endgame:true,pricePreparation:true);
            if (Expired(deadline,cancellation) || funded.Count == 0) return null;
            if (!Deployed(start.players[seat],funded[0].State.players[seat])) return 0;
            if (next.round == start.round)
            {
                // Surplus stock earns no preparation credit when the same line can still be paid for.
                probe.State.CopyFrom(without);
                foreach (var move in funded[0].Moves)
                {
                    if (!probe.TryApply(move,out _)) break;
                    if (move.Is("confirm")) return 0;
                }
            }
            var unfunded = FindTurns(without,true,1,gardenWeight,deadline,cancellation,endgame:true,pricePreparation:true);
            if (Expired(deadline,cancellation) || unfunded.Count == 0) return null;
            return Math.Max(0,funded[0].Value-unfunded[0].Value);
        }

        List<Line> FindTurns(State start, bool includeWell, int limit, double gardenWeight,
            long deadline, CancellationToken cancellation, bool endgame = false, int trainingRequired = 0,
            bool pricePreparation = false, bool requireDeployment = false, TrainingSearch training = default,
            DevelopmentSearch development = default, int placementLimit = ResourceReviewPlacements)
        {
            probe.State.CopyFrom(start);
            int moveCount = probe.WriteMoves(hints);
            var placements = new List<(CastleMove Move, double Rank)>(moveCount);
            for (int index = 0; index < moveCount; index++)
            {
                var move = hints[index];
                if (!move.Is("place") || !includeWell && move.Second == 7) continue;
                if (Expired(deadline,cancellation)) break;
                double rank = pricePreparation || training.Active || development.Active ? probe.MoveValue(move) : 0;
                placements.Add((move,rank));
            }
            if (pricePreparation || training.Active || development.Active)
            {
                placements.Sort((a,b) => b.Rank.CompareTo(a.Rank));
                if (development.GardenOnly)
                {
                    // Reserve a slot for the best direct gardener placement even if the rough score is low.
                    int direct = placements.FindIndex(entry => entry.Move.Second == 5);
                    if (direct > 0)
                    {
                        var entry = placements[direct];
                        placements.RemoveAt(direct);
                        placements.Insert(0,entry);
                    }
                }
                if (training.Goal != TrainingGoal.Deploy && placements.Count > placementLimit)
                    placements.RemoveRange(placementLimit,placements.Count-placementLimit);
            }

            var best = new List<Line>(limit);
            foreach (var placement in placements)
            {
                if (Expired(deadline,cancellation)) break;
                var complete = FindTurn(start,placement.Move,gardenWeight,deadline,cancellation,endgame,trainingRequired,
                    pricePreparation,requireDeployment,training,development);
                if (complete != null) KeepBest(best,complete,limit,training,development);
            }
            return best;
        }

        Line FindTurn(State start, CastleMove placement, double gardenWeight, long deadline,
            CancellationToken cancellation, bool endgame, int trainingRequired,
            bool pricePreparation, bool requireDeployment, TrainingSearch training, DevelopmentSearch development)
        {
            probe.State.CopyFrom(start);
            probe.Apply(placement);
            if (training.Goal == TrainingGoal.Deploy && !probe.HasPendingTraining()) return null;
            var paths = new List<Line> { new Line(probe.State.Copy(),new List<CastleMove> { placement },0) };
            var next = new List<Line>(PathsPerPlacement);
            var seen = new HashSet<CastlePosition>();
            Line complete = null;
            int followUpSteps = training.Goal == TrainingGoal.Deploy ? TrainingFollowUpSteps :
                endgame ? FinalFollowUpSteps : FollowUpSteps;
            int seat = start.active;
            for (int depth = 0; depth <= followUpSteps && paths.Count > 0; depth++)
            {
                foreach (var path in paths)
                {
                    probe.State.CopyFrom(path.State);
                    int count = probe.WriteMoves(moves,pruneRewards:training.Goal != TrainingGoal.Prepare && !development.Preparing);
                    for (int index = 0; index < count; index++)
                    {
                        if (Expired(deadline,cancellation)) return training.Active || development.Active ? complete : null;
                        var move = moves[index];
                        if (move.Is("trade") && !endgame) continue;
                        probe.State.CopyFrom(path.State);
                        if (move.Is("confirm"))
                        {
                            var player = probe.State.players[seat];
                            if (requireDeployment && !Deployed(start.players[seat],player))
                                continue;
                            if (trainingRequired > 0 && !training.Reached(player,trainingRequired) || !training.Accepts(player) ||
                                !development.Accepts(player))
                                continue;
                            double value = TurnValue(seat,gardenWeight,pricePreparation,training.Active,development.Active);
                            if (complete != null &&
                                Rank(complete.Value,complete.State.players[seat],training,development) >=
                                Rank(value,player,training,development)) continue;
                            probe.Apply(move);
                            complete = Extend(path,move,value);
                        }
                        else if (depth < followUpSteps)
                        {
                            probe.Apply(move);
                            if (!seen.Add(keys.Read(probe.State,includeHidden:true))) continue;
                            var player = probe.State.players[seat];
                            double fundingHint = 0;
                            if (training.Goal == TrainingGoal.Deploy)
                            {
                                bool trained = training.Reached(player,trainingRequired);
                                if (!trained && !probe.HasPendingTraining()) continue;
                                int iron = player.Get(Resource.Iron);
                                // Keep the payment branch until the actual training and reward have settled.
                                fundingHint = trained ? 3+Math.Min(2,TrainingValue(player)-trainingRequired+1) :
                                    iron >= 5 ? 3 : iron >= 3 ? 2 : 0;
                            }
                            double value = Rank(TurnValue(seat,gardenWeight,pricePreparation,training.Active,development.Active),
                                player,training,development) + Hint(endgame) + fundingHint + development.PathHint(player);
                            if (next.Count < PathsPerPlacement || value > next[next.Count-1].Value)
                                KeepBest(next,Extend(path,move,value),PathsPerPlacement);
                        }
                    }
                }
                (paths,next) = (next,paths);
                next.Clear();
                seen.Clear();
            }
            return complete;
        }

        static int TrainingValue(Player player)
        {
            int value = 0;
            foreach (int yard in player.warriors) value += Math.Max(0,yard);
            return value;
        }

        double Hint(bool endgame)
        {
            if (probe.State.tasks.Count == 0) return 0;
            int count = probe.WriteMoves(hints);
            double best = 0;
            for (int index = 0; index < count; index++)
                if (!hints[index].Is("trade"))
                    best = Math.Max(best,probe.MoveValue(hints[index]));
            return endgame ? .7*Math.Min(6,best) : .35*Math.Min(4,best);
        }

        Line Extend(Line path, CastleMove move, double value)
        {
            var sequence = new List<CastleMove>(path.Moves) { move };
            return new Line(probe.State.Copy(),sequence,value);
        }

        static double Rank(double value, Player player, TrainingSearch training, DevelopmentSearch development) =>
            training.Rank(value,player) + development.FundingHint(player);

        static void KeepBest(List<Line> lines, Line candidate, int limit, TrainingSearch training = default,
            DevelopmentSearch development = default)
        {
            int seat = development.Active ? development.Seat : training.Seat;
            double rank = Rank(candidate.Value,candidate.State.players[seat],training,development);
            int index = lines.FindIndex(line=>Rank(line.Value,line.State.players[seat],training,development) < rank);
            if (index < 0) index = lines.Count;
            if (index == limit) return;
            lines.Insert(index,candidate);
            if (lines.Count > limit) lines.RemoveAt(limit);
        }

        double TurnValue(int seat, double gardenWeight, bool pricePreparation = false, bool priceTraining = false,
            bool priceDevelopment = false)
        {
            probe.Score(seat,score);
            double stockPoints = 0;
            if (!probe.IsLastPlacement)
            {
                if (pricePreparation || priceTraining || priceDevelopment) stockPoints = score.resources;
                if (priceTraining)
                {
                    var player = probe.State.players[seat];
                    int coins = player.Get(Resource.Coin);
                    stockPoints -= .35*Math.Min(8,coins) + .15*Math.Max(0,coins-8) + .55*player.Get(Resource.Seal);
                }
            }
            return score.total - stockPoints + (gardenWeight > 0 ? gardenWeight*probe.GardenIncome(seat) : 0) +
                (priceTraining ? probe.TrainingOutlook(seat) : 0) +
                (priceDevelopment ? probe.DevelopmentOutlook(seat) : 0);
        }

        Line NextTurn(Line first, int seat, long deadline, CancellationToken cancellation)
        {
            var next = NextPlacement(first.State,seat,deadline,cancellation);
            if (next == null) return null;
            var choices = FindTurns(next,true,1,preset.ForRound(next.round).gardenIncome,deadline,cancellation);
            return choices.Count == 1 ? choices[0] : null;
        }

        State NextPlacement(State start, int seat, long deadline, CancellationToken cancellation, Random noise = null,
            Action<State,CastleMove> beforeReply = null)
        {
            probe.State.CopyFrom(start);
            for (int step = 0; step <= preset.rolloutSteps; step++)
            {
                if (Expired(deadline,cancellation) || probe.IsTerminal) return null;
                var state = probe.State;
                if (state.active == seat && state.phase == Phase.Playing && !state.placed && state.tasks.Count == 0)
                    return state.Copy();
                if (step < preset.rolloutSteps)
                    PlayReply(noise != null && noise.NextDouble() < preset.noiseProbability ? noise : null,beforeReply);
            }
            return null;
        }

        bool TryCompareReplies(State original, State candidate, int seat, int seed, long deadline,
            CancellationToken cancellation, out double advantage, int samples = ReplySamples, bool requireTerminal = false)
        {
            advantage = 0;
            for (int sample = 0; sample < samples; sample++)
            {
                int replySeed = unchecked(seed + 104729*(sample+1));
                if (!TryRollout(original,seat,replySeed,deadline,cancellation,requireTerminal,out double first) ||
                    !TryRollout(candidate,seat,replySeed,deadline,cancellation,requireTerminal,out double second))
                    return false;
                advantage += (second-first)/samples;
            }
            return true;
        }

        bool TryRollout(State start, int seat, int seed, long deadline, CancellationToken cancellation,
            bool requireTerminal, out double value)
        {
            value = 0;
            probe.State.CopyFrom(start);
            var random = new Random(seed);
            int steps = requireTerminal ? 2*preset.rolloutSteps : preset.rolloutSteps;
            for (int step = 0; step < steps && !probe.IsTerminal; step++)
            {
                if (Expired(deadline,cancellation)) return false;
                PlayReply(random.NextDouble() < preset.noiseProbability ? random : null);
            }
            if (Expired(deadline,cancellation) || requireTerminal && !probe.IsTerminal) return false;
            probe.Evaluate(utilities);
            value = utilities[seat];
            return true;
        }

        void PlayReply(Random noise, Action<State,CastleMove> beforeReply = null)
        {
            // A reply takes just one greedy move and never adds a search branch.
            int count = probe.WriteMoves(moves,pruneRewards:false);
            int best = 0;
            double value = double.NegativeInfinity;
            for (int index = 0; index < count; index++)
            {
                double candidate = probe.MoveValue(moves[index]) + (noise == null ? 0 : preset.noiseAmplitude*noise.NextDouble());
                if (candidate <= value) continue;
                best = index;
                value = candidate;
            }
            beforeReply?.Invoke(probe.State,moves[best]);
            probe.Apply(moves[best]);
        }

        static bool Expired(long deadline, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            return Stopwatch.GetTimestamp() >= deadline;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleTurnReview
    {
        const int PathsPerPlacement = 4, FollowUpSteps = 6, FinalFollowUpSteps = 10, AlternativeCount = 2, ReplySamples = 8;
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

        List<Line> FindTurns(State start, bool includeWell, int limit, double gardenWeight,
            long deadline, CancellationToken cancellation, bool endgame = false, int trainingRequired = 0)
        {
            probe.State.CopyFrom(start);
            int moveCount = probe.WriteMoves(hints);
            var placements = new List<CastleMove>(moveCount);
            for (int index = 0; index < moveCount; index++)
                if (hints[index].Is("place") && (includeWell || hints[index].Second != 7))
                    placements.Add(hints[index]);

            var best = new List<Line>(limit);
            foreach (var placement in placements)
            {
                if (Expired(deadline,cancellation)) break;
                var complete = FindTurn(start,placement,gardenWeight,deadline,cancellation,endgame,trainingRequired);
                if (complete != null) KeepBest(best,complete,limit);
            }
            return best;
        }

        Line FindTurn(State start, CastleMove placement, double gardenWeight, long deadline,
            CancellationToken cancellation, bool endgame, int trainingRequired)
        {
            probe.State.CopyFrom(start);
            probe.Apply(placement);
            var paths = new List<Line> { new Line(probe.State.Copy(),new List<CastleMove> { placement },0) };
            var next = new List<Line>(PathsPerPlacement);
            var seen = new HashSet<CastlePosition>();
            Line complete = null;
            int followUpSteps = endgame ? FinalFollowUpSteps : FollowUpSteps;
            for (int depth = 0; depth <= followUpSteps && paths.Count > 0; depth++)
            {
                foreach (var path in paths)
                {
                    probe.State.CopyFrom(path.State);
                    int count = probe.WriteMoves(moves);
                    for (int index = 0; index < count; index++)
                    {
                        if (Expired(deadline,cancellation)) return null;
                        var move = moves[index];
                        if (move.Is("trade") && !endgame) continue;
                        probe.State.CopyFrom(path.State);
                        if (move.Is("confirm"))
                        {
                            if (trainingRequired > 0 && TrainingValue(probe.State.players[start.active]) < trainingRequired)
                                continue;
                            double value = TurnValue(start.active,gardenWeight);
                            if (complete != null && complete.Value >= value) continue;
                            probe.Apply(move);
                            complete = Extend(path,move,value);
                        }
                        else if (depth < followUpSteps)
                        {
                            probe.Apply(move);
                            if (!seen.Add(keys.Read(probe.State,includeHidden:true))) continue;
                            double value = TurnValue(start.active,gardenWeight) + Hint(endgame);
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

        static void KeepBest(List<Line> lines, Line candidate, int limit)
        {
            int index = lines.FindIndex(line=>line.Value < candidate.Value);
            if (index < 0) index = lines.Count;
            if (index == limit) return;
            lines.Insert(index,candidate);
            if (lines.Count > limit) lines.RemoveAt(limit);
        }

        double TurnValue(int seat, double gardenWeight)
        {
            probe.Score(seat,score);
            return score.total + (gardenWeight > 0 ? gardenWeight*probe.GardenIncome(seat) : 0);
        }

        Line NextTurn(Line first, int seat, long deadline, CancellationToken cancellation)
        {
            probe.State.CopyFrom(first.State);
            for (int step = 0; step <= preset.rolloutSteps; step++)
            {
                if (Expired(deadline,cancellation) || probe.IsTerminal) return null;
                var state = probe.State;
                if (state.active == seat && state.phase == Phase.Playing && !state.placed && state.tasks.Count == 0)
                {
                    var choices = FindTurns(state.Copy(),true,1,preset.ForRound(state.round).gardenIncome,deadline,cancellation);
                    return choices.Count == 1 ? choices[0] : null;
                }
                if (step < preset.rolloutSteps) PlayReply(null);
            }
            return null;
        }

        bool TryCompareReplies(State original, State candidate, int seat, int seed, long deadline,
            CancellationToken cancellation, out double advantage)
        {
            advantage = 0;
            for (int sample = 0; sample < ReplySamples; sample++)
            {
                int replySeed = unchecked(seed + 104729*(sample+1));
                if (!TryRollout(original,seat,replySeed,deadline,cancellation,out double first) ||
                    !TryRollout(candidate,seat,replySeed,deadline,cancellation,out double second))
                    return false;
                advantage += (second-first)/ReplySamples;
            }
            return true;
        }

        bool TryRollout(State start, int seat, int seed, long deadline, CancellationToken cancellation, out double value)
        {
            value = 0;
            probe.State.CopyFrom(start);
            var random = new Random(seed);
            for (int step = 0; step < preset.rolloutSteps && !probe.IsTerminal; step++)
            {
                if (Expired(deadline,cancellation)) return false;
                PlayReply(random.NextDouble() < preset.noiseProbability ? random : null);
            }
            if (Expired(deadline,cancellation)) return false;
            probe.Evaluate(utilities);
            value = utilities[seat];
            return true;
        }

        void PlayReply(Random noise)
        {
            int count = probe.WriteMoves(moves);
            int best = 0;
            double value = double.NegativeInfinity;
            for (int index = 0; index < count; index++)
            {
                double candidate = probe.MoveValue(moves[index]) + (noise == null ? 0 : preset.noiseAmplitude*noise.NextDouble());
                if (candidate <= value) continue;
                best = index;
                value = candidate;
            }
            probe.Apply(moves[best]);
        }

        static bool Expired(long deadline, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            return Stopwatch.GetTimestamp() >= deadline;
        }
    }
}

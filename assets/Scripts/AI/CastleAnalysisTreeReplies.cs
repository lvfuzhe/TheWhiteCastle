using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        const int ReplyRevisitInterval = 64;
        const int MinimumReliableReplySamples = 16;
        const int ReplyReviewDepth = 12;

        readonly struct ReplyEstimate
        {
            public readonly double? WinRate;
            public readonly double? Margin;
            public readonly long Coverage;
            public readonly double Samples;
            public readonly Edge Next;
            public readonly bool HasReply;
            public readonly double? UnexpandedRollWeight;
            public readonly bool UsesWorstFinalRoundRefill;
            public readonly (double Min, double Max)? RefillMarginRange;

            public ReplyEstimate(double? winRate, double? margin, long coverage, double samples,
                Edge next = null, bool hasReply = false, double? unexpandedRollWeight = null,
                bool usesWorstFinalRoundRefill = false, (double Min, double Max)? refillMarginRange = null)
            {
                WinRate = winRate;
                Margin = margin;
                Coverage = coverage;
                Samples = samples;
                Next = next;
                HasReply = hasReply;
                UnexpandedRollWeight = unexpandedRollWeight;
                UsesWorstFinalRoundRefill = usesWorstFinalRoundRefill;
                RefillMarginRange = refillMarginRange;
            }
        }

        ReplyEstimate EstimateReply(Node node) => node.Kind switch
        {
            "terminal" => FromSamples(node, long.MaxValue),
            "chance" when PrefersWorstFinalRoundRefill(node) => ChooseWorstRefill(node),
            "chance" => AverageOutcomes(node),
            _ => ChooseReply(node)
        };

        bool PrefersWorstFinalRoundRefill(Node node) =>
            preferWorstFinalRoundRefill && node.IsFinalRoundRefill && node.RefillCount > 0;

        static ReplyEstimate FromSamples(Node node, long coverage) =>
            node.Estimate.Weight > 0
                ? new(node.Estimate.Wins / node.Estimate.Weight, node.Estimate.Margin, coverage, node.Estimate.EffectiveSamples)
                : new(null, null, coverage, 0);

        static long Coverage(Edge edge) => edge.Visits == 0 ? 0 :
            edge.Target.Kind == "terminal" ? long.MaxValue : Math.Min(edge.Visits, edge.Target.Reply.Coverage);

        ReplyEstimate ChooseReply(Node node)
        {
            bool maximize = node.Seat == ownSeat;
            bool preferMargin = (maximize ? ownGoal : opponentGoal) == DuelGoal.WinRate;
            long coverage = long.MaxValue;
            ReplyEstimate best = default;
            Edge chosen = null;
            foreach (var edge in node.Edges)
            {
                if (edge.Closed) continue;
                coverage = Math.Min(coverage, Coverage(edge));
                if (edge.Visits == 0) continue;
                var candidate = DecisionReply(node, edge);
                if (candidate.WinRate is not double rate) continue;
                if (chosen != null)
                {
                    int comparison = maximize ? rate.CompareTo(best.WinRate.Value) : best.WinRate.Value.CompareTo(rate);
                    if (comparison == 0 && preferMargin) comparison = CompareReplyMargins(candidate, best, maximize);
                    if (comparison < 0 || comparison == 0 && edge.Visits <= chosen.Visits) continue;
                }
                chosen = edge;
                best = candidate;
            }

            if (chosen == null) return FromSamples(node, 0);

            return new(best.WinRate, best.Margin, coverage, Math.Min(chosen.Visits, best.Samples), chosen,
                !maximize || best.HasReply || chosen.ForcedOpponent, best.UnexpandedRollWeight,
                best.UsesWorstFinalRoundRefill, best.RefillMarginRange);
        }

        static ReplyEstimate DecisionReply(Node node, Edge edge)
        {
            var target = edge.Target;
            var reply = target.Reply;
            // Keep the worst refill when backing up the line. The rollout mean includes other draws.
            if (target.Kind == "terminal" || reply.UsesWorstFinalRoundRefill || reply.Coverage == long.MaxValue ||
                reply.WinRate is not double rate || reply.Margin is not double margin)
                return reply;

            // Sparse opponent lines use this action's own rollout evidence. At
            // averaged chance nodes the conditional decisions are already blended
            // before their natural-roll average.
            double support = Math.Min(edge.Visits, reply.Samples);
            if (target.Kind == "decision" && reply.Next != null && support < MinimumReliableReplySamples)
            {
                double weight = support / MinimumReliableReplySamples;
                double meanRate = target.Estimate.Wins / target.Estimate.Weight;
                double meanMargin = target.Estimate.Margin;
                rate = meanRate + weight * (rate - meanRate);
                margin = meanMargin + weight * (margin - meanMargin);
            }

            double samples = Math.Min(edge.Visits, target.Estimate.EffectiveSamples);
            if (samples < MinimumReliableReplySamples && node.Estimate.Weight > 0)
            {
                double weight = samples / MinimumReliableReplySamples;
                double meanRate = node.Estimate.Wins / node.Estimate.Weight;
                double meanMargin = node.Estimate.Margin;
                rate = meanRate + weight * (rate - meanRate);
                margin = meanMargin + weight * (margin - meanMargin);
            }
            return new(rate, margin,
                reply.Coverage, reply.Samples, reply.Next, reply.HasReply, reply.UnexpandedRollWeight,
                refillMarginRange: reply.RefillMarginRange);
        }

        static int CompareReplyMargins(ReplyEstimate candidate, ReplyEstimate incumbent, bool maximize)
        {
            if (candidate.Margin is not double margin || incumbent.Margin is not double otherMargin) return 0;
            return maximize ? margin.CompareTo(otherMargin) : otherMargin.CompareTo(margin);
        }

        ReplyEstimate ChooseWorstRefill(Node node)
        {
            long coverage = long.MaxValue;
            int sampled = 0;
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            ReplyEstimate best = default;
            Edge chosen = null;
            foreach (var edge in node.Edges)
            {
                if (edge.NaturalVisits == 0 || edge.Target.Reply.WinRate is not double rate) continue;
                sampled++;
                coverage = Math.Min(coverage, Coverage(edge));
                var candidate = edge.Target.Reply;
                if (trackRefillMarginRange && candidate.Margin is double margin)
                    ExtendRefillRange(candidate, margin, ref min, ref max);
                if (chosen != null)
                {
                    int comparison = CompareReplyMargins(candidate, best, maximize: false);
                    if (comparison == 0) comparison = best.WinRate.Value.CompareTo(rate);
                    if (comparison < 0 || comparison == 0 && edge.Visits <= chosen.Visits) continue;
                }
                best = candidate;
                chosen = edge;
            }

            if (chosen == null) return new(null, null, 0, 0, usesWorstFinalRoundRefill: true);
            if (sampled < node.RefillCount) coverage = 0;
            return new(best.WinRate, best.Margin, coverage, Math.Min(chosen.Visits, best.Samples), chosen,
                hasReply: true, usesWorstFinalRoundRefill: true, refillMarginRange: min <= max ? (min, max) : null);
        }

        static void ExtendRefillRange(ReplyEstimate outcome, double margin, ref double min, ref double max)
        {
            var range = outcome.RefillMarginRange ?? (margin, margin);
            min = Math.Min(min, range.Item1);
            max = Math.Max(max, range.Item2);
        }

        ReplyEstimate AverageOutcomes(Node node)
        {
            double wins = 0, margin = 0, squaredWeights = 0, unexpandedRolls = 0;
            bool refill = trackRefillMarginRange && node.RefillCount > 0;
            double min = refill ? double.PositiveInfinity : 0, max = refill ? double.NegativeInfinity : 0;
            bool hasRange = refill;
            long draws = 0, coverage = long.MaxValue;
            Edge representative = null;
            bool hasReply = false;
            bool includesRoundRoll = node.RoundRoll;
            bool usesWorstFinalRoundRefill = false;
            foreach (var edge in node.Edges)
            {
                if (edge.NaturalVisits == 0) continue;
                var outcome = edge.Target.Reply;
                if (outcome.WinRate is not double rate || outcome.Margin is not double scoreMargin)
                {
                    coverage = 0;
                    continue;
                }

                wins += rate * edge.NaturalVisits;
                margin += scoreMargin * edge.NaturalVisits;
                draws += edge.NaturalVisits;
                if (refill) ExtendRefillRange(outcome, scoreMargin, ref min, ref max);
                else if (outcome.RefillMarginRange is { } range)
                {
                    // Rolls keep their natural weights. Add only the difference from the central estimate.
                    hasRange = true;
                    min += (range.Min - scoreMargin) * edge.NaturalVisits;
                    max += (range.Max - scoreMargin) * edge.NaturalVisits;
                }
                if (node.RoundRoll)
                {
                    // This outcome has only rollout scores until an action is explored.
                    if (outcome.Next == null && edge.Target.Kind != "terminal")
                        unexpandedRolls += edge.NaturalVisits;
                }
                else if (outcome.UnexpandedRollWeight is double weight)
                {
                    includesRoundRoll = true;
                    unexpandedRolls += weight * edge.NaturalVisits;
                }
                squaredWeights += edge.NaturalVisits * (double)edge.NaturalVisits /
                    Math.Min(edge.NaturalVisits, outcome.Samples);
                coverage = Math.Min(coverage, outcome.Coverage);
                usesWorstFinalRoundRefill |= outcome.UsesWorstFinalRoundRefill;
                bool outcomeHasReply = outcome.HasReply || edge.ForcedOpponent;
                if (representative == null || (outcomeHasReply && !hasReply) ||
                    (outcomeHasReply == hasReply && edge.NaturalVisits > representative.NaturalVisits))
                {
                    representative = edge;
                    hasReply = outcomeHasReply;
                }
            }

            if (draws == 0) return FromSamples(node, 0);
            (double Min, double Max)? refillMarginRange = null;
            if (hasRange) refillMarginRange = refill ? (min, max) : ((margin + min) / draws, (margin + max) / draws);
            return new(wins / draws, margin / draws, Math.Min(coverage, draws),
                draws * (double)draws / squaredWeights, representative, hasReply,
                includesRoundRoll ? unexpandedRolls / draws : null, usesWorstFinalRoundRefill, refillMarginRange);
        }

        double ReplyUtility(Node node, Edge edge)
        {
            var reply = DecisionReply(node, edge);
            if (reply.WinRate is not double winRate) return edge.Target.Estimate.Mean(node.Seat);
            return node.Seat == ownSeat ? 2 * winRate - 1 : 1 - 2 * winRate;
        }

        bool PrunesReplies(Node node) =>
            node.Kind == "decision" && node.Seat != ownSeat && opponentGoal == DuelGoal.WinRate;

        static bool HasReviewCoverage(Node node, TreeOptions options)
        {
            int target = Math.Max(options.MinimumSamples, options.ReplyReviewSamples);
            foreach (var edge in node.Edges)
                if (!edge.Closed && edge.Visits < target) return false;
            return true;
        }

        static Edge ReviewReply(Node node, TreeOptions options, bool competitive)
        {
            double upper = competitive ? BestReplyUpperBound(node.Edges, options.MinimumSamples) : 1;
            Edge least = null;
            foreach (var edge in node.Edges)
                if (!edge.Closed && edge.Visits < options.ReplyReviewSamples &&
                    ReplyLowerBound(edge, options.MinimumSamples) <= upper && (least == null || LessVisited(edge, least)))
                    least = edge;
            return least;
        }

        static Edge ReviewRootAction(Node node, TreeOptions options, bool reviewChallenger)
        {
            var leader = node.Reply.Next;
            if (leader == null || !reviewChallenger) return leader;
            double lower = ReplyLowerBound(leader, options.MinimumSamples);
            Edge challenger = null;
            double highestUpper = double.NegativeInfinity;
            foreach (var edge in node.Edges)
            {
                if (edge.Closed || edge == leader || edge.Target?.Kind == "terminal" && edge.Visits > 0) continue;
                double upper = ReplyBound(edge, options.MinimumSamples, upper: true);
                if (upper < lower) continue;
                if (challenger == null || upper > highestUpper || upper == highestUpper &&
                    LessVisited(edge, challenger))
                {
                    challenger = edge;
                    highestUpper = upper;
                }
            }
            return challenger ?? leader;
        }

        static Edge KeepCompetitiveReplies(List<Edge> candidates, int minimumSamples)
        {
            double upper = BestReplyUpperBound(candidates, minimumSamples);
            if (upper >= 1) return null;
            Edge revisit = null;
            int remaining = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                var edge = candidates[i];
                if (ReplyLowerBound(edge, minimumSamples) <= upper)
                    candidates[remaining++] = edge;
                else if (revisit == null || edge.Visits < revisit.Visits)
                    revisit = edge;
            }
            candidates.RemoveRange(remaining, candidates.Count - remaining);
            return revisit;
        }

        static double BestReplyUpperBound(IEnumerable<Edge> candidates, int minimumSamples)
        {
            double upper = 1;
            foreach (var edge in candidates)
                upper = Math.Min(upper, ReplyBound(edge, minimumSamples, upper: true));
            return upper;
        }

        static double ReplyLowerBound(Edge edge, int minimumSamples) => ReplyBound(edge, minimumSamples, upper: false);

        static double ReplyBound(Edge edge, int minimumSamples, bool upper)
        {
            if (!edge.Closed && edge.Visits >= minimumSamples && edge.Target.Reply.WinRate is double rate)
            {
                if (edge.Target.Kind == "terminal") return rate;
                double samples = Math.Min(edge.Visits, edge.Target.Reply.Samples);
                if (samples >= Math.Max(minimumSamples, MinimumReliableReplySamples))
                {
                    // Wilson intervals are a guide for revisiting sampled continuations.
                    const double z = 1.96, zSquared = z * z;
                    double center = rate + zSquared / (2 * samples);
                    double half = z * Math.Sqrt((rate * (1 - rate) + zSquared / (4 * samples)) / samples);
                    return Math.Clamp((center + (upper ? half : -half)) / (1 + zSquared / samples), 0, 1);
                }
            }
            return upper ? 1 : 0;
        }
    }
}

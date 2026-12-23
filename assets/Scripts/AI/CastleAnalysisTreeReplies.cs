using System;
using System.Collections.Generic;
using System.Linq;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        const int ReplyRevisitInterval = 64;
        const int MinimumReliableReplySamples = 16;
        const int ReplyReviewDepth = 12;

        readonly Dictionary<Node, ReplyEstimate> provenReplies = new();

        readonly struct ReplyEstimate
        {
            public bool IsExact => Coverage == long.MaxValue && WinRate.HasValue;
            public readonly bool ProvenLine;
            public readonly double? WinRate;
            public readonly double? Margin;
            public readonly long Coverage;
            public readonly double Samples;
            public readonly Edge Next;
            public readonly bool HasReply;
            public readonly int TestedSeats;
            public readonly double? UnexpandedRollWeight;
            public readonly (double Min, double Max)? RefillMarginRange;

            public ReplyEstimate(double? winRate, double? margin, long coverage, double samples,
                Edge next = null, bool hasReply = false, double? unexpandedRollWeight = null,
                (double Min, double Max)? refillMarginRange = null, bool provenLine = false, int testedSeats = 0)
            {
                WinRate = winRate;
                Margin = margin;
                Coverage = coverage;
                Samples = samples;
                Next = next;
                HasReply = hasReply;
                TestedSeats = coverage == long.MaxValue && winRate.HasValue ? 3 : testedSeats;
                UnexpandedRollWeight = unexpandedRollWeight;
                RefillMarginRange = refillMarginRange;
                ProvenLine = provenLine || coverage == long.MaxValue && winRate.HasValue;
            }
        }

        ReplyEstimate EstimateReply(Node node) => provenReplies.TryGetValue(node, out var proof) ? proof : node.Kind switch
        {
            "terminal" => FromSamples(node, long.MaxValue),
            "chance" => AverageOutcomes(node),
            _ => ChooseReply(node)
        };

        static ReplyEstimate FromSamples(Node node, long coverage) =>
            node.Estimate.Weight > 0
                ? new(node.Estimate.Wins / node.Estimate.Weight, node.Estimate.Margin, coverage, node.Estimate.EffectiveSamples)
                : new(null, null, coverage, 0);

        static long Coverage(Edge edge) => edge.Target?.Reply.IsExact == true ? long.MaxValue :
            edge.Visits == 0 ? 0 : Math.Min(edge.Visits, edge.Target.Reply.Coverage);

        static double ReplySamples(Node parent, Edge edge)
        {
            double samples = edge.Target.Reply.Samples;
            return parent.Kind == "decision" && parent.OnlyAllowedEdge() == edge
                ? samples : Math.Min(edge.Visits, samples);
        }

        ReplyEstimate ChooseReply(Node node)
        {
            bool maximize = node.Seat == ownSeat;
            bool preferMargin = (maximize ? ownGoal : opponentGoal) == DuelGoal.WinRate;
            long coverage = long.MaxValue;
            ReplyEstimate best = default;
            int tested = 0, choices = node.DeferredChoiceCount;
            Edge chosen = null;
            foreach (var edge in node.Edges)
            {
                if (!node.Allows(edge)) continue;
                choices++;
                coverage = Math.Min(coverage, Coverage(edge));
                if (edge.Visits == 0 && edge.Target?.Reply.IsExact != true) continue;
                var candidate = DecisionReply(node, edge);
                if (!candidate.WinRate.HasValue) continue;
                if (candidate.IsExact || edge.Visits >= (node.Placement ? MinimumReliableReplySamples : InitialTurnSamples))
                    tested++;
                if (chosen != null && !BetterReply(edge, candidate, chosen, best, maximize, preferMargin)) continue;
                chosen = edge;
                best = candidate;
            }

            if (chosen == null) return FromSamples(node, 0);

            // A comparison farther down the line cannot certify a skipped reply.
            // Forced steps leave the first real decision for that seat intact.
            int testedSeats = best.TestedSeats;
            if (choices > 1)
                testedSeats = tested >= 2 ? testedSeats | (1 << node.Seat) : testedSeats & ~(1 << node.Seat);
            return new(best.WinRate, best.Margin, coverage, ReplySamples(node, chosen), chosen,
                !maximize || best.HasReply || chosen.ForcedOpponent, best.UnexpandedRollWeight,
                best.RefillMarginRange, best.ProvenLine, testedSeats);
        }

        static bool BetterReply(Edge edge, ReplyEstimate candidate, Edge chosen, ReplyEstimate best,
            bool maximize, bool preferMargin)
        {
            int comparison = candidate.WinRate.Value.CompareTo(best.WinRate.Value);
            if (!maximize) comparison = -comparison;
            if (comparison == 0 && preferMargin) comparison = CompareReplyMargins(candidate, best, maximize);
            return comparison > 0 || comparison == 0 && edge.Visits > chosen.Visits;
        }

        static ReplyEstimate DecisionReply(Node node, Edge edge)
        {
            var target = edge.Target;
            var reply = target.Reply;
            // A forced step adds no choice. Blending at each step would wash out
            // the same continuation repeatedly along a locked line.
            if (node.OnlyAllowedEdge() == edge) return reply;
            if (target.Kind == "terminal" || reply.ProvenLine || target.Estimate.Weight == 0 ||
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
            if (samples < MinimumReliableReplySamples && node.Estimate.Weight > 0 && node.Allows(edge))
            {
                double weight = samples / MinimumReliableReplySamples;
                double meanRate = node.Estimate.Wins / node.Estimate.Weight;
                double meanMargin = node.Estimate.Margin;
                rate = meanRate + weight * (rate - meanRate);
                margin = meanMargin + weight * (margin - meanMargin);
            }
            return new(rate, margin,
                reply.Coverage, reply.Samples, reply.Next, reply.HasReply, reply.UnexpandedRollWeight,
                refillMarginRange: reply.RefillMarginRange, testedSeats: reply.TestedSeats);
        }

        static int CompareReplyMargins(ReplyEstimate candidate, ReplyEstimate incumbent, bool maximize)
        {
            if (candidate.Margin is not double margin || incumbent.Margin is not double otherMargin) return 0;
            return maximize ? margin.CompareTo(otherMargin) : otherMargin.CompareTo(margin);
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
            bool refill = trackRefillMarginRange && node.RoomRefill;
            double min = refill ? double.PositiveInfinity : 0, max = refill ? double.NegativeInfinity : 0;
            bool hasRange = refill;
            long draws = 0, coverage = long.MaxValue;
            Edge representative = null;
            bool hasReply = false;
            int testedSeats = 3;
            bool includesRoundRoll = node.RoundRoll;
            foreach (var edge in node.Edges)
            {
                if (edge.NaturalVisits == 0) continue;
                var outcome = edge.Target.Reply;
                testedSeats &= outcome.TestedSeats;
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
                includesRoundRoll ? unexpandedRolls / draws : null, refillMarginRange, testedSeats: testedSeats);
        }

        double ReplyUtility(Node node, Edge edge)
        {
            var reply = DecisionReply(node, edge);
            if (reply.WinRate is not double winRate) return edge.Target.Estimate.Mean(node.Seat);
            return node.Seat == ownSeat ? 2 * winRate - 1 : 1 - 2 * winRate;
        }

        bool PrunesReplies(Node node) =>
            node.Kind == "decision" && node.Seat != ownSeat && opponentGoal == DuelGoal.WinRate;

        // A review can probe the next eligible placement. It must not open
        // arbitrary placements faster than regular search, or wait for all of them.
        List<Edge> ReviewCandidates(Node node, TreeOptions options) =>
            (node.Placement || node.Subaction) && UsesHierarchy(node, options)
                ? SelectionCandidates(node, options) : node.Edges;

        bool HasReviewCoverage(Node node, TreeOptions options)
        {
            int target = Math.Max(MinimumFor(node, options), options.ReplyReviewSamples);
            foreach (var edge in ReviewCandidates(node, options))
                if (node.Allows(edge) && edge.Visits < target) return false;
            return true;
        }

        Edge ReviewReply(Node node, TreeOptions options, bool competitive)
        {
            int minimum = MinimumFor(node, options);
            double upper = competitive ? NodeReplyUpperBound(node, minimum) : 1;
            Edge least = null;
            foreach (var edge in ReviewCandidates(node, options))
                if (node.Allows(edge) && edge.Visits < options.ReplyReviewSamples &&
                    ReplyLowerBound(edge, minimum) <= upper && (least == null || LessVisited(edge, least)))
                    least = edge;
            return least;
        }

        Edge ReviewRootAction(Node node, TreeOptions options, bool reviewChallenger)
        {
            var leader = node.Reply.Next;
            if (leader == null || !reviewChallenger) return leader;
            int minimum = MinimumFor(node, options);
            double lower = ReplyLowerBound(leader, minimum);
            Edge challenger = null;
            double highestUpper = double.NegativeInfinity;
            foreach (var edge in ReviewCandidates(node, options))
            {
                if (!node.Allows(edge) || edge == leader || edge.Target?.Kind == "terminal" && edge.Visits > 0) continue;
                double upper = ReplyBound(edge, minimum, upper: true);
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

        static double CompetitiveBound(IEnumerable<Edge> candidates, int minimumSamples, bool maximize)
        {
            double bound = maximize ? 0 : 1;
            foreach (var edge in candidates)
            {
                double value = ReplyBound(edge, minimumSamples, upper: !maximize);
                bound = maximize ? Math.Max(bound, value) : Math.Min(bound, value);
            }
            return bound;
        }

        static bool IsBehind(Edge edge, int minimumSamples, bool maximize, double bound) =>
            maximize ? ReplyBound(edge, minimumSamples, upper: true) < bound :
                ReplyLowerBound(edge, minimumSamples) > bound;

        static Edge KeepCompetitive(List<Edge> candidates, int minimumSamples, bool maximize)
        {
            double bound = CompetitiveBound(candidates, minimumSamples, maximize);
            if (maximize ? bound <= 0 : bound >= 1) return null;
            Edge revisit = null;
            int remaining = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                var edge = candidates[i];
                if (!IsBehind(edge, minimumSamples, maximize, bound))
                    candidates[remaining++] = edge;
                else if (revisit == null || edge.Visits < revisit.Visits)
                    revisit = edge;
            }
            candidates.RemoveRange(remaining, candidates.Count - remaining);
            return revisit;
        }

        static double NodeReplyUpperBound(Node node, int minimumSamples) =>
            CompetitiveBound(node.Edges.Where(node.Allows), minimumSamples, maximize: false);

        static double ReplyLowerBound(Edge edge, int minimumSamples) => ReplyBound(edge, minimumSamples, upper: false);

        static double ReplyBound(Edge edge, int minimumSamples, bool upper)
        {
            if (!edge.Closed && edge.Target?.Reply.IsExact == true) return edge.Target.Reply.WinRate.Value;
            if (!edge.Closed && edge.Visits >= minimumSamples && edge.Target.Estimate.Weight > 0 &&
                edge.Target.Reply.WinRate is double rate)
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

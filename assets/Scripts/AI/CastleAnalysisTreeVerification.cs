using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        // Reviews keep their requested share. Split up to 35 percentage
        // points between principal-line verification and new turn discovery.
        struct SearchBudget
        {
            public int ReviewCredit;
            public bool ReviewChallenger;
            int extraCredit, discoveryCredit, verification;

            public (int Discover, bool Validate) Next(int reviewPercent)
            {
                int available = 100 - reviewPercent;
                if (available <= 0) return (-1, false);
                int extra = Math.Min(35, available);
                extraCredit += extra;
                if (extraCredit < available) return (-1, false);
                extraCredit -= available;
                discoveryCredit += (extra * 2 + 3) / 7;
                if (discoveryCredit < extra) return (-1, true);
                discoveryCredit -= extra;
                int index = verification;
                verification = (verification + 1) % 4;
                return (index, false);
            }
        }

        Sample AutomaticSample(int[] path, Node focus, TreeOptions options, ref SearchBudget budget,
            CancellationToken cancellation)
        {
            int seed = NextTrial(options, ref budget.ReviewCredit, ref budget.ReviewChallenger, out bool review);
            var (discover, validate) = !review && UsesHierarchy(focus, options)
                ? budget.Next(options.ReplyReviewPercent) : (-1, false);
            return TakeSample(path, options, seed, null, cancellation, review, budget.ReviewChallenger,
                discovery: discover, validateTurn: validate);
        }

        // Challenge the current recommendation with one plausible refutation,
        // then follow the best known defense. Do not compound several unrelated
        // exploratory deviations in one sample.
        Edge CounterMove(Node node, TreeOptions options)
        {
            var leader = node.Reply.Next;
            if (leader == null || node.Reply.IsExact) return null;
            int minimum = MinimumFor(node, options);
            if (leader.Visits < minimum && !leader.Target.Reply.IsExact) return null;
            bool maximize = node.Seat == ownSeat;
            double bound = ReplyBound(leader, minimum, upper: !maximize);
            Edge threat = null;
            double priority = double.NegativeInfinity;
            foreach (var edge in ReviewCandidates(node, options))
            {
                if (edge == leader || !node.Allows(edge) || edge.Target?.Reply.IsExact == true ||
                    IsBehind(edge, minimum, maximize, bound)) continue;
                double support = edge.Visits == 0 ? 0 : ReplySamples(node, edge);
                if (support >= options.ReplyReviewSamples && edge.Visits >= minimum) continue;
                // Prefer a dangerous alternative with weak continuation evidence.
                // Give fresh moves a first look even when the incumbent wins often.
                double score = 2;
                if (edge.Visits > 0)
                {
                    double rate = DecisionReply(node, edge).WinRate ?? .5;
                    score = (maximize ? rate : 1 - rate) + .5 / Math.Sqrt(1 + support);
                }
                if (threat == null || score > priority || score == priority && LessVisited(edge, threat))
                {
                    threat = edge;
                    priority = score;
                }
            }
            return threat;
        }

        bool CanVerifyLine(Node node, TreeOptions options)
        {
            // A widening window should not suspend all verification each time
            // a new placement opens. Leave the remaining warmup to exploration.
            if (!node.Placement) return HasSettlementCoverage(node, options);
            int ready = 0, needed = 0;
            foreach (var edge in node.Edges)
            {
                if (!node.Allows(edge)) continue;
                needed++;
                if (edge.Visits >= options.MinimumSamples && ++ready == 3) return true;
            }
            return ready == needed;
        }

        Node VerifyPrincipalLine(Node node, TreeOptions options, int seed, List<Step> trail,
            CancellationToken cancellation, long deadline, bool attack = false, bool deeper = false)
        {
            int actor = node.Seat;
            bool answered = false;
            for (int i = 0; i < ReplyReviewDepth; i++)
            {
                CheckSampleBudget(cancellation, deadline);
                // The rollout handles forced moves and public events itself.
                // Leave fresh placements deferred once the reply has been tried.
                if (answered && node.Reply.Next == null) break;
                node = FollowForced(node, trail, cancellation);
                if (node.Kind == "terminal" || node.Reply.IsExact) break;
                if (node.Kind == "chance")
                {
                    var outcome = SampleChance(node, ChanceSeed(seed));
                    trail.Add(new Step(node, outcome, natural: true));
                    node = outcome.Target;
                    continue;
                }
                var edge = node.Reply.Next;
                if (edge == null)
                {
                    // Build support at the weak end of a line instead of moving
                    // the frontier every time a single new result arrives.
                    if (answered) break;
                    var probe = Select(node, options);
                    trail.Add(new Step(node, probe));
                    return Follow(node, probe);
                }
                if (node.Seat != actor)
                {
                    answered = true;
                    if (attack && !deeper && CounterMove(node, options) is { } counter)
                    {
                        edge = counter;
                        attack = false;
                    }
                    deeper = false;
                }
                trail.Add(new Step(node, edge));
                node = Follow(node, edge);
                if (edge.Visits == 0) break;
            }
            return node;
        }

        Edge VerificationCandidate(Node focus, TreeOptions options, int index)
        {
            if (focus.Kind != "decision" || focus.Reply.Next == null || focus.Edges.Count(focus.Allows) < 2) return null;
            var candidates = ReviewCandidates(focus, options);
            int minimum = MinimumFor(focus, options);
            // Let normal selection finish the initial comparison first.
            if (candidates.Any(edge => focus.Allows(edge) && edge.Visits < minimum)) return null;
            bool maximize = focus.Seat == ownSeat;
            double bound = CompetitiveBound(candidates.Where(focus.Allows), minimum, maximize);
            var lines = candidates.Where(edge => focus.Allows(edge) && edge.Visits > 0 &&
                    edge.Target.Estimate.Weight > 0 && !IsBehind(edge, minimum, maximize, bound))
                .Select(edge => (Edge: edge, Reply: DecisionReply(focus, edge)))
                .Where(item => item.Reply.WinRate.HasValue)
                .OrderByDescending(item => maximize ? item.Reply.WinRate : -item.Reply.WinRate)
                .ThenByDescending(item => maximize ? item.Reply.Margin : -item.Reply.Margin)
                .ThenByDescending(item => item.Edge.Visits).Take(3).ToArray();
            if (lines.Length == 0) return null;
            // Leader, runner-up, leader, third. The order is recomputed every visit.
            int rank = index == 3 ? 2 : index % 2;
            return lines[Math.Min(rank, lines.Length - 1)].Edge;
        }

        Node VerifyLine(Node node, Edge candidate, TreeOptions options, int seed, int index,
            List<Step> trail, CancellationToken cancellation, long deadline)
        {
            bool checkCounter = index == 2;
            int decisions = 0;
            while (true)
            {
                CheckSampleBudget(cancellation, deadline);
                node = FollowForced(node, trail, cancellation);
                if (node.Kind == "terminal") break;
                if (node.Kind == "chance")
                {
                    // Never follow the displayed representative draw as if it were certain.
                    var outcome = SampleChance(node, ChanceSeed(seed));
                    trail.Add(new Step(node, outcome, natural: true));
                    node = outcome.Target;
                    if (node.Samples == 0) break;
                    continue;
                }
                if (decisions >= ReplyReviewDepth || !UsesHierarchy(node, options)) break;
                if (decisions > 0 && node.Placement && NeedsDiscovery(node))
                {
                    RestorePriorities(node);
                    var proposal = ScheduleTurn(node, true, cancellation, deadline, out var line);
                    if (proposal != null)
                    {
                        trail.Add(new Step(node, proposal, hint: line));
                        var next = Follow(node, proposal);
                        return SampleSettlement(node, Phase.Playing, next, options, trail, cancellation, deadline,
                            compareTurn: true, remaining: PlacementProbeActions, line: line);
                    }
                }
                Edge edge = decisions == 0 ? candidate : node.Reply.Next;
                if (decisions > 0 && checkCounter && node.Seat != ownSeat)
                {
                    RestorePriorities(node);
                    edge = ReviewReply(node, options, competitive: true) ?? edge;
                    checkCounter = false;
                }
                // Stop at the current end of the sampled line. Repeating it adds
                // evidence to its weakest continuation without growing a new tail.
                if (edge == null || !node.Allows(edge)) break;
                decisions++;
                trail.Add(new Step(node, edge));
                node = Follow(node, edge);
            }
            return node;
        }
    }
}

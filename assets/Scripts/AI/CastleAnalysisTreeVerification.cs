using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        // Reply reviews retain their configured share. Divide up to 25% of
        // all trials between discovering turns and testing them locally.
        struct SearchBudget
        {
            public int ReviewCredit;
            public bool ReviewChallenger;
            int extraCredit, extraSlot, verification;

            public (int Discover, bool Validate) Next(int reviewPercent)
            {
                int available = 100 - reviewPercent;
                if (available <= 0) return (-1, false);
                extraCredit += Math.Min(25, available);
                if (extraCredit < available) return (-1, false);
                extraCredit -= available;
                extraSlot = (extraSlot + 1) % 5;
                if (extraSlot == 2 || extraSlot == 4) return (-1, true);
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

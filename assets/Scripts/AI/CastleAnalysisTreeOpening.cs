using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        const int OpeningPairedBatches = 8;

        Edge[] OpeningChoices(Node node)
        {
            if (ownGoal != DuelGoal.WinRate || opponentGoal != DuelGoal.WinRate || node.Hand != 0 ||
                node.Kind != "decision" || node.Edges.Count < 2) return Array.Empty<Edge>();
            var open = node.Edges.Where(node.Allows).ToArray();
            return open.Length > 1 && open.All(edge => edge.Move.Is("draft")) ? open : Array.Empty<Edge>();
        }

        bool TrySampleOpeningBatch(int[] path, Node focus, TreeOptions options, Edge[] candidates, int remainingSamples,
            long deadline, CancellationToken cancellation)
        {
            if (candidates.Length == 0 || candidates.Length > remainingSamples ||
                candidates.All(edge => edge.Visits >= Math.Min(OpeningPairedBatches, options.MinimumSamples)))
                return false;

            int seed = (int)(NextRandom() >> 33);
            var batch = new Sample[candidates.Length];
            for (int i = 0; i < candidates.Length; i++)
            {
                CheckSampleBudget(cancellation, deadline);
                batch[i] = TakeSample(path, options, seed, candidates[i], cancellation,
                    deadline: deadline, includeFirstPlacement: focus.FinalDraft);
            }
            // Share the chance stream and publish a complete comparison across all starting pairs.
            foreach (var sample in batch) Commit(sample);
            return true;
        }

        Node FollowOpeningPlacement(Node node, int seat, TreeOptions options, List<Step> trail,
            CancellationToken cancellation, long deadline, int remaining, bool suggestTurn)
        {
            while (remaining > 0 && node.Kind == "decision" && node.Seat == seat &&
                (simulation.State.phase == Phase.Draft || AtFirstPlacement()))
            {
                CheckSampleBudget(cancellation, deadline);
                Prepare(node);
                RefinePlacementOrder(node, cancellation, deadline);
                var edge = Select(node, options, false, suggestTurn, out var line);
                trail.Add(new Step(node, edge, hint: line));
                remaining--;
                var parent = node;
                node = Follow(node, edge);
                if (edge.Move.Is("place"))
                {
                    if (UsesHierarchy(parent, options))
                        return SampleSettlement(parent, Phase.Playing, node, options, trail, cancellation, deadline,
                            compareTurn: true, remaining: remaining, line: line);
                    break;
                }
            }
            return node;
        }

        bool AtFirstPlacement()
        {
            var state = simulation.State;
            return state.phase == Phase.Playing && state.round == 1 && state.turn == 0 && !state.placed;
        }
    }
}

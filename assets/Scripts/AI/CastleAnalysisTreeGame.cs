using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        static readonly TreeOptions GameOptions = new TreeOptions(hierarchicalSearch: false);

        internal int PlanGame(List<CastleMove> plan, int iterations, long deadline, int maxMoves,
            CancellationToken cancellation, out double? exactWinRate)
        {
            exactWinRate = null;
            if (iterations > 0 && HasGameDecision(cancellation))
            {
                simulation.CopyFrom(rootState);
                var solved = ProveEndgame(root, deadline, cancellation);
                if (solved != null && solved.Moves.Length <= maxMoves)
                {
                    plan.AddRange(solved.Moves);
                    exactWinRate = solved.WinRate;
                    return (int)root.Samples;
                }

                Prepare(root);
                var opening = OpeningChoices(root);
                if (opening.Length > 0)
                {
                    long start = Stopwatch.GetTimestamp();
                    long openingDeadline = deadline == long.MaxValue ? deadline : start + (deadline - start) / 3;
                    try
                    {
                        while (Stopwatch.GetTimestamp() < openingDeadline &&
                            TrySampleOpeningBatch(null, root, GameOptions, opening,
                                iterations - (int)root.Samples, openingDeadline, cancellation)) { }
                    }
                    catch (TimeoutException) { }
                }

                int reviewCredit = 0;
                bool reviewChallenger = false;
                while (root.Samples < iterations && Stopwatch.GetTimestamp() < deadline)
                {
                    int seed = NextTrial(GameOptions, ref reviewCredit, ref reviewChallenger, out bool reviewReplies);
                    try
                    {
                        var sample = TakeSample(null, GameOptions, seed, null, cancellation,
                            reviewReplies, reviewChallenger, deadline);
                        Commit(sample);
                    }
                    catch (TimeoutException)
                    {
                        break;
                    }
                }
            }

            simulation.CopyFrom(rootState);
            var node = root;
            int depth = 0;
            while (CanPlanGameMove())
            {
                cancellation.ThrowIfCancellationRequested();
                node ??= FindNode(depth);
                Prepare(node);
                if (node.Edges.Count == 0) break;
                if (node.Reply.Next == null && node.Edges.Count > 1 && Stopwatch.GetTimestamp() < deadline &&
                    CastleRoundGardenSettlement.Applies(simulation.State))
                {
                    gardenSettlement ??= new CastleRoundGardenSettlement(preset, simplifyCourtierActions,
                        collapseEquivalentCardChoices, collapseEquivalentCourtierChoices);
                    var legal = node.Edges.Where(edge => !edge.Closed).Select(edge => edge.Move).ToArray();
                    if (gardenSettlement.Plan(simulation, legal, gardenPlan, cancellation, deadline, prioritizeParallelIncome))
                    {
                        foreach (var move in gardenPlan)
                            if (!Append(move)) break;
                        return (int)root.Samples;
                    }
                }
                if (plan.Count > 0 && node.ResourceOrGarden && node.Edges.Count > 1 &&
                    node.Edges.Count(edge => edge.Visits > 0) < 2) break;
                var edge = node.Reply.Next ?? HighestPriority(node);
                if (!Append(edge.Move)) break;
                if (edge.ForcedMoves != null)
                    foreach (var move in edge.ForcedMoves)
                        if (!Append(move)) return (int)root.Samples;
                node = edge.Target;
            }
            return (int)root.Samples;

            bool Append(CastleMove move)
            {
                cancellation.ThrowIfCancellationRequested();
                plan.Add(move);
                depth++;
                if (EndsGamePlan(move) || plan.Count == maxMoves) return false;
                simulation.Apply(move);
                return CanPlanGameMove();
            }
        }

        bool CanPlanGameMove() => !simulation.IsTerminal && !simulation.IsChance && simulation.PlayerToMove == ownSeat;

        bool EndsGamePlan(CastleMove move) => move.Is("confirm") &&
            !(root.FinalDraft && simulation.State.phase == Phase.Draft);

        bool HasGameDecision(CancellationToken cancellation)
        {
            while (CanPlanGameMove())
            {
                cancellation.ThrowIfCancellationRequested();
                simulation.FillAnalysisChoices(choices, prioritizeParallelIncome);
                if (choices.Count != 1) return choices.Count > 1;
                var move = new CastleMove(choices[0]);
                if (EndsGamePlan(move)) break;
                simulation.Apply(move);
            }
            return false;
        }

        static Edge HighestPriority(Node node)
        {
            var best = node.Edges[0];
            foreach (var edge in node.Edges)
                if (edge.OrderPriority > best.OrderPriority) best = edge;
            return best;
        }
    }
}

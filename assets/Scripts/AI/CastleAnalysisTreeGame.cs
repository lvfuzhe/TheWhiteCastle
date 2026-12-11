using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        static readonly TreeOptions GameOptions = new TreeOptions();

        internal int PlanGame(List<CastleMove> plan, int iterations, long deadline, int maxMoves,
            CancellationToken cancellation)
        {
            if (iterations > 0 && HasGameDecision(cancellation))
            {
                int reviewCredit = 0;
                bool reviewChallenger = false;
                for (int i = 0; i < iterations && Stopwatch.GetTimestamp() < deadline; i++)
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
                if (move.Is("confirm") || plan.Count == maxMoves) return false;
                simulation.Apply(move);
                return CanPlanGameMove();
            }
        }

        bool CanPlanGameMove() => !simulation.IsTerminal && !simulation.IsChance && simulation.PlayerToMove == ownSeat;

        bool HasGameDecision(CancellationToken cancellation)
        {
            while (CanPlanGameMove())
            {
                cancellation.ThrowIfCancellationRequested();
                simulation.FillAnalysisChoices(choices);
                if (choices.Count != 1) return choices.Count > 1;
                var move = new CastleMove(choices[0]);
                if (move.Is("confirm")) break;
                simulation.Apply(move);
            }
            return false;
        }

        static Edge HighestPriority(Node node)
        {
            var best = node.Edges[0];
            foreach (var edge in node.Edges)
                if (edge.Priority > best.Priority) best = edge;
            return best;
        }
    }
}

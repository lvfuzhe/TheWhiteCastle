using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        const int StableReplySamples = 256;
        enum Confidence { New, Preliminary, Trusted, Stable, Exact }

        // A book belongs to one public position at one rules depth. Only its
        // commands and nomination order can be borrowed by another position.
        sealed class ReplyBook
        {
            public readonly TurnLine[] Lines = new TurnLine[3];
            public long LastReview;
            public int Reviews;
        }

        readonly Dictionary<Node, ReplyBook> replyBooks = new();
        readonly Dictionary<(int Hand, int Seat, int Endpoint, int Value, int Space), List<TurnLine>> replyHints = new();
        readonly string[] packageBuffer = new string[PlacementProbeActions];

        static Confidence Grade(Node parent, Edge edge, int minimum = FinalTurnSamples)
        {
            if (edge?.Target == null) return Confidence.New;
            var reply = edge.Target.Reply;
            if (reply.IsExact) return Confidence.Exact;
            double samples = ReplySamples(parent, edge);
            if (samples < MinimumReliableReplySamples) return Confidence.New;
            if (samples < Math.Max(FinalTurnSamples, minimum) ||
                (reply.TestedSeats & (1 << (1 - parent.Seat))) == 0)
                return Confidence.Preliminary;
            return Confidence.Trusted;
        }

        Confidence ConfidenceOf(Node node, Edge edge, int minimum)
        {
            var grade = Grade(node, edge, minimum);
            if (grade == Confidence.Trusted && ReplySamples(node, edge) >= StableReplySamples &&
                replyBooks.TryGetValue(node, out var book) && book.Reviews >= 2 &&
                book.Lines[0]?.Commands[0] == edge.Id)
                return Confidence.Stable;
            return grade;
        }

        // Use the same acting-seat ordering as ChooseReply. A sampled leader
        // keeps competing even when a better-supported line is recommended.
        Edge RankedAction(Node node, bool trusted, int minimum, Edge skip = null, Edge other = null,
            bool different = false)
        {
            Edge best = null;
            ReplyEstimate value = default;
            bool maximize = node.Seat == ownSeat;
            foreach (var edge in node.Edges)
            {
                if (edge == skip || edge == other || !node.Allows(edge) || edge.Target == null ||
                    edge.Visits == 0 && !edge.Target.Reply.IsExact ||
                    trusted && Grade(node, edge, minimum) < Confidence.Trusted) continue;
                if (different && edge.Placement is { } placement &&
                    (placement.Color == skip.Placement.Value.Color || placement.Space == skip.Placement.Value.Space))
                    continue;
                var candidate = DecisionReply(node, edge);
                if (!candidate.WinRate.HasValue) continue;
                if (best != null && !BetterReply(edge, candidate, best, value, maximize, true)) continue;
                best = edge;
                value = candidate;
            }
            return best;
        }

        // Folded edges may extend into round settlement. Stop exactly at the
        // first confirm or public event, even when the next choice is forced.
        int ReadPackage(Node start, Edge edge)
        {
            int count = 0;
            while (edge?.Target != null && (edge.Visits > 0 || edge.Target.Reply.IsExact))
            {
                if (count == packageBuffer.Length) return 0;
                packageBuffer[count++] = edge.Id;
                if (edge.Id == "confirm") return count;
                if (edge.ForcedMoves != null)
                    foreach (var move in edge.ForcedMoves)
                    {
                        if (count == packageBuffer.Length) return 0;
                        packageBuffer[count++] = move.Id;
                        if (move.Is("confirm")) return count;
                    }
                var next = edge.Target;
                if (next.Kind != "decision" || next.Hand != start.Hand || next.Seat != start.Seat || next.Placement)
                    return count;
                edge = next.Reply.Next;
            }
            return 0;
        }

        void UpdateBook(Node node)
        {
            if (!node.Placement || !UsesSettlementOrder(node)) return;
            var leader = node.Reply.Next;
            if (!replyBooks.TryGetValue(node, out var book))
            {
                if (leader == null || node.Samples < InitialTurnSamples && !node.Reply.IsExact) return;
                replyBooks.Add(node, book = new ReplyBook());
            }

            var primary = leader;
            if (leader != null && !node.Reply.IsExact && node.Samples >= FinalTurnSamples &&
                Grade(node, leader) < Confidence.Trusted)
                primary = RankedAction(node, true, FinalTurnSamples) ?? leader;
            var challenger = primary == null ? null : primary != leader ? leader :
                RankedAction(node, false, 0, primary);
            var alternate = challenger == null ? null :
                RankedAction(node, false, 0, primary, challenger, different: true) ??
                RankedAction(node, false, 0, primary, challenger);
            Update(0, primary);
            Update(1, challenger);
            Update(2, alternate);

            void Update(int slot, Edge edge)
            {
                int count = ReadPackage(node, edge);
                var previous = book.Lines[slot];
                if (previous == null && count == 0) return;
                bool same = previous != null && packageBuffer.AsSpan(0, count).SequenceEqual(previous.Commands);
                if (slot == 0 && (!same || primary != leader || Grade(node, primary) < Confidence.Trusted))
                {
                    book.Reviews = 0;
                    book.LastReview = 0;
                }
                if (previous != null && !same)
                {
                    var old = node.Edges.Find(e => e.Id == previous.Commands[0]);
                    if (replyHints.TryGetValue(TurnKey(node, old), out var pool)) pool.Remove(previous);
                    book.Lines[slot] = null;
                }
                if (count == 0) return;
                var grade = ConfidenceOf(node, edge, FinalTurnSamples);
                if (same && previous.Confidence == grade) return;
                var line = book.Lines[slot] ??= new TurnLine
                {
                    Origin = node.Id, Commands = packageBuffer.AsSpan(0, count).ToArray(), Slot = slot
                };
                line.Confidence = grade;
                var key = TurnKey(node, edge);
                if (!replyHints.TryGetValue(key, out var hints)) replyHints.Add(key, hints = new List<TurnLine>());
                hints.Remove(line);
                // Avoid retaining multiple copies of the same settlement.
                for (int i = 0; i < hints.Count; i++)
                    if (hints[i].Commands.AsSpan(1).SequenceEqual(line.Commands.AsSpan(1)))
                    {
                        if (hints[i].Priority > line.Priority) return;
                        hints.RemoveAt(i);
                        break;
                    }
                int index = hints.FindIndex(h => h.Priority < line.Priority);
                if (index < 0) index = hints.Count;
                if (index < TurnsPerPlacement) hints.Insert(index, line);
                if (hints.Count > TurnsPerPlacement) hints.RemoveAt(TurnsPerPlacement);
            }
        }

        void RecordReviews(List<Step> trail)
        {
            for (int i = 0; i < trail.Count; i++)
            {
                var step = trail[i];
                if (step.Edge != step.Node.Reply.Next || !replyBooks.TryGetValue(step.Node, out var book) ||
                    book.Lines[0] is not { } line || line.Commands[0] != step.Edge.Id || line.Confidence < Confidence.Trusted ||
                    step.Edge.Visits - book.LastReview < FinalTurnSamples || !MatchesTurn(trail, i, line))
                    continue;
                book.LastReview = step.Edge.Visits;
                book.Reviews = Math.Min(2, book.Reviews + 1);
            }
        }
    }
}

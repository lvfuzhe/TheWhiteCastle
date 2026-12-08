namespace WhiteCastle.Web;

sealed partial class AnalysisTree
{
    // This estimate reads the sampled tree without participating in search selection.
    sealed class ReplyAnalysis(int ownSeat, int minimumSamples)
    {
        readonly Dictionary<Node, Estimate> values = new();

        readonly record struct Estimate(double? WinRate, bool Pending, Edge Next = null, bool HasReply = false);

        public BestReply ForAction(Edge action)
        {
            if (action.Closed) return null;
            if (action.Visits == 0) return new(null, true, [], [], null, false);
            var estimate = Read(action.Target);
            var path = new List<int> { action.Link };
            var moves = new List<string> { action.Label };
            string opponentMove = null;
            bool sampledOutcome = false;
            var node = action.Target;
            while (Read(node).Next is { } next)
            {
                sampledOutcome |= node.Kind == "chance";
                if (node.Kind == "decision" && node.Seat != ownSeat)
                    opponentMove ??= next.Label;
                path.Add(next.Link);
                moves.Add(next.Label);
                node = next.Target;
            }

            double? winRate = estimate.HasReply || node.Kind == "terminal" ? estimate.WinRate : null;
            bool pending = winRate == null || estimate.Pending ||
                (action.Target.Kind != "terminal" && action.Visits < minimumSamples);
            return new(winRate, pending, path.ToArray(), moves.ToArray(), opponentMove, sampledOutcome);
        }

        Estimate Read(Node node)
        {
            if (values.TryGetValue(node, out var estimate)) return estimate;
            estimate = node.Kind switch
            {
                "terminal" => FromSamples(node, pending: false),
                "chance" => AverageOutcomes(node),
                _ => ChooseReply(node)
            };
            values.Add(node, estimate);
            return estimate;
        }

        static Estimate FromSamples(Node node, bool pending) =>
            new(node.Estimate.Weight > 0 ? node.Estimate.Wins / node.Estimate.Weight : null, pending);

        Estimate ChooseReply(Node node)
        {
            bool maximize = node.Seat == ownSeat;
            bool pending = false;
            Estimate best = default;
            Edge chosen = null;
            foreach (var edge in node.Edges)
            {
                if (edge.Closed) continue;
                if (edge.Visits == 0)
                {
                    pending = true;
                    continue;
                }

                var candidate = Read(edge.Target);
                pending |= candidate.Pending || (edge.Target.Kind != "terminal" && edge.Visits < minimumSamples);
                if (candidate.WinRate is not double rate) continue;
                if (chosen == null ||
                    (maximize ? rate > best.WinRate.Value : rate < best.WinRate.Value) ||
                    (rate == best.WinRate.Value && edge.Visits > chosen.Visits))
                {
                    chosen = edge;
                    best = candidate;
                }
            }

            return chosen == null ? FromSamples(node, pending: true) :
                new(best.WinRate, pending, chosen, !maximize || best.HasReply);
        }

        Estimate AverageOutcomes(Node node)
        {
            double wins = 0;
            long draws = 0;
            bool pending = false;
            Edge representative = null;
            bool hasReply = false;
            foreach (var edge in node.Edges)
            {
                if (edge.NaturalVisits == 0) continue;
                var outcome = Read(edge.Target);
                if (outcome.WinRate is not double rate)
                {
                    pending = true;
                    continue;
                }

                wins += rate * edge.NaturalVisits;
                draws += edge.NaturalVisits;
                pending |= outcome.Pending;
                if (representative == null || (outcome.HasReply && !hasReply) ||
                    (outcome.HasReply == hasReply && edge.NaturalVisits > representative.NaturalVisits))
                {
                    representative = edge;
                    hasReply = outcome.HasReply;
                }
            }

            return draws == 0 ? FromSamples(node, pending: true) :
                new(wins / draws, pending || draws < minimumSamples, representative, hasReply);
        }
    }
}

namespace WhiteCastle.Web;

sealed partial class AnalysisTree
{
    readonly record struct ReplyEstimate(double? WinRate, long Coverage, double Samples,
        Edge Next = null, bool HasReply = false);

    BestReply DescribeReply(Node node, int minimumSamples, Edge action = null)
    {
        if (action?.Closed == true) return null;
        if (node == null || action?.Visits == 0) return new(null, true, [], [], null, false);
        var estimate = node.Reply;
        long coverage = action == null ? estimate.Coverage : Coverage(action);
        // Send a suffix so the browser can join it to the visible path, including at shared nodes.
        var path = new List<int>();
        var moves = new List<string>();
        if (action != null)
        {
            path.Add(action.Link);
            moves.Add(action.Label);
        }
        string opponentMove = null;
        bool sampledOutcome = false;
        while (node.Reply.Next is { } next)
        {
            sampledOutcome |= node.Kind == "chance";
            if (node.Kind == "decision" && node.Seat != ownSeat)
                opponentMove ??= next.Label;
            path.Add(next.Link);
            moves.Add(next.Label);
            node = next.Target;
        }

        double? winRate = estimate.HasReply || node.Kind == "terminal" ? estimate.WinRate : null;
        bool pending = winRate == null || coverage < minimumSamples;
        return new(winRate, pending, path.ToArray(), moves.ToArray(), opponentMove, sampledOutcome);
    }

    ReplyEstimate EstimateReply(Node node) => node.Kind switch
    {
        "terminal" => FromSamples(node, long.MaxValue),
        "chance" => AverageOutcomes(node),
        _ => ChooseReply(node)
    };

    static ReplyEstimate FromSamples(Node node, long coverage) =>
        new(node.Estimate.Weight > 0 ? node.Estimate.Wins / node.Estimate.Weight : null,
            coverage, node.Estimate.EffectiveSamples);

    static long Coverage(Edge edge) => edge.Visits == 0 ? 0 :
        edge.Target.Kind == "terminal" ? long.MaxValue : Math.Min(edge.Visits, edge.Target.Reply.Coverage);

    ReplyEstimate ChooseReply(Node node)
    {
        bool maximize = node.Seat == ownSeat;
        long coverage = long.MaxValue;
        ReplyEstimate best = default;
        Edge chosen = null;
        foreach (var edge in node.Edges)
        {
            if (edge.Closed) continue;
            coverage = Math.Min(coverage, Coverage(edge));
            if (edge.Visits == 0) continue;
            var candidate = edge.Target.Reply;
            if (candidate.WinRate is not double rate) continue;
            if (chosen == null ||
                (maximize ? rate > best.WinRate.Value : rate < best.WinRate.Value) ||
                (rate == best.WinRate.Value && edge.Visits > chosen.Visits))
            {
                chosen = edge;
                best = candidate;
            }
        }

        return chosen == null ? FromSamples(node, 0) :
            new(best.WinRate, coverage, Math.Min(chosen.Visits, best.Samples), chosen, !maximize || best.HasReply);
    }

    static ReplyEstimate AverageOutcomes(Node node)
    {
        double wins = 0, squaredWeights = 0;
        long draws = 0, coverage = long.MaxValue;
        Edge representative = null;
        bool hasReply = false;
        foreach (var edge in node.Edges)
        {
            if (edge.NaturalVisits == 0) continue;
            var outcome = edge.Target.Reply;
            if (outcome.WinRate is not double rate)
            {
                coverage = 0;
                continue;
            }

            wins += rate * edge.NaturalVisits;
            draws += edge.NaturalVisits;
            squaredWeights += edge.NaturalVisits * (double)edge.NaturalVisits /
                Math.Min(edge.NaturalVisits, outcome.Samples);
            coverage = Math.Min(coverage, outcome.Coverage);
            if (representative == null || (outcome.HasReply && !hasReply) ||
                (outcome.HasReply == hasReply && edge.NaturalVisits > representative.NaturalVisits))
            {
                representative = edge;
                hasReply = outcome.HasReply;
            }
        }

        return draws == 0 ? FromSamples(node, 0) :
            new(wins / draws, Math.Min(coverage, draws), draws * (double)draws / squaredWeights, representative, hasReply);
    }

    double ReplyUtility(int seat, Edge edge, int minimumSamples)
    {
        double mean = edge.Target.Estimate.Mean(seat);
        var reply = edge.Target.Reply;
        if (reply.WinRate is not double winRate) return mean;
        double replyUtility = seat == ownSeat ? 2 * winRate - 1 : 1 - 2 * winRate;
        // A low-sample continuation can look extreme after taking max/min.
        double samples = Math.Min(edge.Visits, reply.Samples);
        return mean + samples / (samples + minimumSamples) * (replyUtility - mean);
    }
}

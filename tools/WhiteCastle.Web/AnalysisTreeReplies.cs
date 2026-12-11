namespace WhiteCastle.Web;

sealed partial class AnalysisTree
{
    const int ReplyRevisitInterval = 64;
    const int MinimumReliableReplySamples = 16;
    const int ReplyReviewDepth = 12;

    readonly record struct ReplyEstimate(double? WinRate, long Coverage, double Samples,
        Edge Next = null, bool HasReply = false);

    BestReply DescribeReply(Node node, TreeOptions options, Edge action = null, bool chanceAction = false)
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
            moves.Add(action.LineLabel);
        }
        string opponentMove = action?.ForcedOpponentMove;
        bool sampledOutcome = false;
        ReplyCoverage coverageAtReply = null;
        while (true)
        {
            if (coverageAtReply == null && node.Kind == "decision" && node.Seat != ownSeat && node.Prepared)
            {
                int total = 0, covered = 0;
                foreach (var edge in node.Edges)
                {
                    if (edge.Closed) continue;
                    total++;
                    if (edge.Visits >= options.ReplyReviewSamples) covered++;
                }
                if (total > 1)
                    coverageAtReply = new(covered, total, options.ReplyReviewSamples, chanceAction || sampledOutcome);
            }
            if (node.Reply.Next is not { } next) break;
            sampledOutcome |= node.Kind == "chance";
            if (node.Kind == "decision" && node.Seat != ownSeat)
                opponentMove ??= next.Label;
            opponentMove ??= next.ForcedOpponentMove;
            path.Add(next.Link);
            moves.Add(next.LineLabel);
            node = next.Target;
        }

        double? winRate = estimate.HasReply || action?.ForcedOpponentMove != null || node.Kind == "terminal"
            ? estimate.WinRate : null;
        bool pending = winRate == null || coverage < options.MinimumSamples;
        return new(winRate, pending, path.ToArray(), moves.ToArray(), opponentMove, sampledOutcome, coverageAtReply);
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
            new(best.WinRate, coverage, Math.Min(chosen.Visits, best.Samples), chosen,
                !maximize || best.HasReply || chosen.ForcedOpponentMove != null);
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
            bool outcomeHasReply = outcome.HasReply || edge.ForcedOpponentMove != null;
            if (representative == null || (outcomeHasReply && !hasReply) ||
                (outcomeHasReply == hasReply && edge.NaturalVisits > representative.NaturalVisits))
            {
                representative = edge;
                hasReply = outcomeHasReply;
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
        double weight = edge.Target.Kind == "terminal" ? 1 :
            Math.Min(1, Math.Min(edge.Visits, reply.Samples) / Math.Max(minimumSamples, MinimumReliableReplySamples));
        return mean + weight * (replyUtility - mean);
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
        return node.Edges.Where(edge => !edge.Closed && edge.Visits < options.ReplyReviewSamples &&
                ReplyLowerBound(edge, options.MinimumSamples) <= upper)
            .MinBy(edge => (edge.Visits, -edge.Priority));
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
                (edge.Visits, -edge.Priority).CompareTo((challenger.Visits, -challenger.Priority)) < 0)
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

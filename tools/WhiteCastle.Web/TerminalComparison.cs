using System.Diagnostics;

namespace WhiteCastle.Web;

sealed record ComparisonRequest(int Revision, Guid Id, string[] Actions, int Samples);
sealed record TerminalResult(string Id, int Samples, double? Own, double? Opponent, double? Margin,
    double? WinRate, double? MarginDeviation);

static class TerminalComparison
{
    sealed class Totals(CastleMove move)
    {
        int samples, wins;
        long ownPoints, opponentPoints;
        double marginMean, squaredDifferences;

        public CastleMove Move => move;

        public void Add((int Own, int Opponent, bool Won) result)
        {
            ownPoints += result.Own;
            opponentPoints += result.Opponent;
            if (result.Won) wins++;
            double margin = (double)result.Own - result.Opponent;
            double difference = margin - marginMean;
            marginMean += difference / ++samples;
            squaredDifferences += difference * (margin - marginMean);
        }

        public TerminalResult View() => samples == 0
            ? new(move.Id, 0, null, null, null, null, null)
            : new(move.Id, samples, (double)ownPoints / samples, (double)opponentPoints / samples,
                marginMean, (double)wins / samples, samples > 1 ? Math.Sqrt(squaredDifferences / (samples - 1)) : null);
    }

    public static void Run(CastleSearch search, string[] ids, int samples, Action<TerminalResult[]> report,
        CancellationToken cancellation)
    {
        var actions = ids.Select(id => new Totals(new CastleMove(id))).ToArray();
        var batch = new (int Own, int Opponent, bool Won)[actions.Length];
        var seeds = new Random(Random.Shared.Next());
        long nextReport = Stopwatch.GetTimestamp();
        try
        {
            for (int sample = 0; sample < samples; sample++)
            {
                int seed = seeds.Next();
                for (int i = 0; i < actions.Length; i++)
                    batch[i] = search.RolloutWeakDuel(actions[i].Move, seed, cancellation);

                // Publish complete rounds so a stopped comparison keeps equal sample sizes.
                for (int i = 0; i < actions.Length; i++) actions[i].Add(batch[i]);
                if (Stopwatch.GetTimestamp() < nextReport) continue;
                report(actions.Select(action => action.View()).ToArray());
                nextReport = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
            }
        }
        finally
        {
            report(actions.Select(action => action.View()).ToArray());
        }
    }
}

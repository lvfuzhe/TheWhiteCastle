using System.Diagnostics;

namespace WhiteCastle;

// The game's win-only solver can stop at the first forced win. Analysis also
// needs the best margin among ties, including all equally likely refills.
internal sealed partial class CastlePublicEndgame
{
    internal sealed record Line(double Win, double Margin, string Move = null, Line Next = null,
        (double Min, double Max)? Range = null);

    internal sealed class MarginSearch(CastlePublicEndgame engine, int ownSeat, CastlePositionKeys keys,
        Func<State, CastlePosition, int, List<Choice>, bool> restrict, bool legacyGains)
    {
        // Keep completed positions across requests. The active recursion and
        // its chosen lines remain valid even if the cache has to be cleared.
        readonly Dictionary<(CastlePosition, int), Line> cache = new();
        readonly List<Line> results = [];
        IEnumerator<bool> pending;
        int visited;

        public Line Result => results[0];

        public void Begin(State state, int depth)
        {
            pending?.Dispose();
            engine.At(0).Rules.State.CopyFrom(state);
            visited = 0;
            pending = Evaluate(0, depth).GetEnumerator();
        }

        public bool Advance(long deadline, CancellationToken cancellation)
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!pending.MoveNext()) return true;
                if (Stopwatch.GetTimestamp() >= deadline) return false;
            }
        }

        IEnumerable<bool> Evaluate(int index, int depth)
        {
            if (++visited % 128 == 0) yield return true;
            if (results.Count <= index) results.Add(null);
            var level = engine.At(index);
            var rules = level.Rules;
            rules.LegacyCappedCardGains = legacyGains;
            var state = rules.State;
            if (state.phase == Phase.Finished)
            {
                rules.ScorePlayer(ownSeat, engine.firstScore);
                rules.ScorePlayer(1 - ownSeat, engine.secondScore);
                int margin = engine.firstScore.total - engine.secondScore.total;
                bool won = margin > 0 || margin == 0 && state.order[0] == ownSeat;
                results[index] = new(won ? 1 : 0, margin);
                yield break;
            }

            var key = keys.ReadPublic(state);
            if (cache.TryGetValue((key, depth), out var saved))
            {
                results[index] = saved;
                yield break;
            }

            var child = engine.At(index + 1).Rules;
            child.LegacyCappedCardGains = legacyGains;
            Line best = null;
            if (rules.PendingChance)
            {
                int count = rules.PendingRefillPool.Count;
                double win = 0, margin = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
                for (int i = 0; i < count; i++)
                {
                    child.State.CopyFrom(state);
                    child.ResolvePublicRefill(i);
                    foreach (var pause in Evaluate(index + 1, depth + 1)) yield return pause;
                    var outcome = results[index + 1];
                    win += outcome.Win;
                    margin += outcome.Margin;
                    min = Math.Min(min, outcome.Range?.Min ?? outcome.Margin);
                    max = Math.Max(max, outcome.Range?.Max ?? outcome.Margin);
                }
                // A random draw ends the navigable prefix, never invent an observed outcome.
                best = new(win / count, margin / count, Range: (min, max));
            }
            else
            {
                var choices = level.Choices;
                bool keepOrders = restrict(state, key, depth, null);
                rules.FillChoices(choices, engine.collapseEquivalentCardChoices, keepOrders);
                level.Heuristics.ResetOpponentChoices();
                if (engine.prioritizeParallelIncome) level.Heuristics.PrioritizeParallelIncome(choices);
                restrict(state, key, depth, choices);
                int direction = state.active == ownSeat ? 1 : -1;
                foreach (var move in choices)
                {
                    child.State.CopyFrom(state);
                    child.ApplySimulation(move.id, stopAtChance: true);
                    foreach (var pause in Evaluate(index + 1, depth + 1)) yield return pause;
                    var value = results[index + 1];
                    if (best == null || direction * (value.Win - best.Win) > RoundingAllowance ||
                        Math.Abs(value.Win - best.Win) <= RoundingAllowance && direction * (value.Margin - best.Margin) > RoundingAllowance)
                        best = value with { Move = move.id, Next = value };
                }
            }
            if (cache.Count >= CacheCapacity) cache.Clear();
            results[index] = cache[(key, depth)] = best ?? throw new InvalidOperationException("残局没有可用行动。");
        }
    }
}

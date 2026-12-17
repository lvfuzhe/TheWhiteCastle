using System;
using System.Collections.Generic;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        // All entries belong to this tree and its fixed preset. Eviction only
        // affects future calculation cost. No samples or random draws are cached.
        readonly Dictionary<CastlePosition, (CastleMove[] Moves, double[] Values)> placementScores = new();
        readonly Dictionary<CastlePosition, double[]> supplyScores = new();
        readonly Dictionary<(CastlePosition, CastleMove, bool), double> continuationScores = new();

        double[] PlacementValues(int count)
        {
            var state = simulation.State;
            var key = positionKeys.ReadPublic(state);
            // Filters and closed branches can change which actions are returned
            // for the same position. Match the ordered list before indexing it.
            var legal = moves.AsSpan(0, count);
            if (placementScores.TryGetValue(key, out var entry) && legal.SequenceEqual(entry.Moves))
                return entry.Values;

            var supply = positionKeys.ReadSupply(state, 1 - state.active);
            if (!supplyScores.TryGetValue(supply, out var prices))
            {
                if (supplyScores.Count >= 4096) supplyScores.Clear();
                prices = new double[3 * 7];
                Array.Fill(prices, double.NaN);
                supplyScores.Add(supply, prices);
            }
            var values = new double[count];
            simulation.ScorePlacements(moves, values, prices);
            if (placementScores.Count >= 4096) placementScores.Clear();
            placementScores[key] = (legal.ToArray(), values);
            return values;
        }

        double ContinuationValue(CastlePosition position, CastleMove move, bool analysis)
        {
            var key = (position, move, analysis);
            if (position != null && continuationScores.TryGetValue(key, out double value)) return value;
            value = analysis ? simulation.AnalysisContinuationAdjustment(move) :
                simulation.ContinuationAdjustment(move, thorough: false);
            if (position != null)
            {
                if (continuationScores.Count >= 16384) continuationScores.Clear();
                continuationScores.Add(key, value);
            }
            return value;
        }
    }
}

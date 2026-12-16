using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleAnalysisTree
    {
        const int ExactEndgameMilliseconds = 250;
        const int ExactEndgameNodes = 40_000;
        CastlePublicEndgame exactEndgame;
        Dictionary<Node, SolvedEndgame> solvedEndgames;
        readonly List<CastleMove> endgameMoves = new();

        sealed class SolvedEndgame
        {
            public readonly double WinRate;
            public readonly CastleMove[] Moves;

            public SolvedEndgame(double winRate, CastleMove[] moves)
            {
                WinRate = winRate;
                Moves = moves;
            }
        }

        SolvedEndgame GetSolvedEndgame(Node node) =>
            node != null && closedBranchesByDepth.Count == 0 && activeOpponentFiltersByDepth.Count == 0 && solvedEndgames != null &&
                solvedEndgames.TryGetValue(node,out var result) ? result : null;

        // The shared simulation must already be at this node. Use the exact
        // result separately from the observed terminal scores and visits.
        SolvedEndgame ProveEndgame(Node node, long searchDeadline, CancellationToken cancellation)
        {
            if (ownGoal != DuelGoal.WinRate || opponentGoal != DuelGoal.WinRate ||
                closedBranchesByDepth.Count > 0 || activeOpponentFiltersByDepth.Count > 0 ||
                node.Hand < 17 || node.Kind == "terminal")
                return null;
            var previous = GetSolvedEndgame(node);
            if (previous != null) return previous;

            long start = Stopwatch.GetTimestamp();
            long available = Stopwatch.Frequency * ExactEndgameMilliseconds / 1000;
            if (searchDeadline != long.MaxValue) available = Math.Min(available,(searchDeadline-start)/4);
            if (available <= 0) return null;
            long stop = start + available;
            cancellation.ThrowIfCancellationRequested();
            exactEndgame ??= new CastlePublicEndgame(preset,combineCardRewards:true,
                prioritizeParallelIncome:prioritizeParallelIncome,simplifyCourtierActions:simplifyCourtierActions,
                collapseEquivalentCardChoices:collapseEquivalentCardChoices,
                collapseEquivalentCourtierChoices:collapseEquivalentCourtierChoices);
            endgameMoves.Clear();
            double winRate;
            if (node.Kind == "chance")
            {
                if (!exactEndgame.TryValue(simulation.State,stop,ExactEndgameNodes,cancellation,out double seatZero))
                    return null;
                winRate = ownSeat == 0 ? seatZero : 1-seatZero;
            }
            else
            {
                if (!exactEndgame.TryPlan(simulation.State,endgameMoves,stop,ExactEndgameNodes,
                    cancellation,out double actingSeat)) return null;
                winRate = ownSeat == node.Seat ? actingSeat : 1-actingSeat;
            }

            var solved = new SolvedEndgame(winRate,endgameMoves.ToArray());
            (solvedEndgames ??= new Dictionary<Node, SolvedEndgame>()).Add(node,solved);
            return solved;
        }
    }
}

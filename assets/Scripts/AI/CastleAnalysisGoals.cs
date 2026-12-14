using System;

namespace WhiteCastle
{
    internal enum DuelGoal { Normal, LowerRivalScore, RaiseOwnScore, WinRate }

    internal sealed class CastleAnalysisGoals
    {
        const double PointsPerUtility = 24;
        readonly DuelGoal ownGoal, opponentGoal;
        readonly DuelGoal[] goalsBySeat = new DuelGoal[2];
        readonly double[] startingScores = new double[2];
        readonly CastleSimulation probe;

        internal CastleAnalysisGoals(DuelGoal ownGoal, DuelGoal opponentGoal, AiPreset preset, bool simplifyActions,
            bool combineCardRewards = false, bool simplifyCourtierActions = false,
            bool collapseEquivalentCourtierChoices = true)
        {
            this.ownGoal = ownGoal;
            this.opponentGoal = opponentGoal;
            if (ownGoal == DuelGoal.LowerRivalScore || opponentGoal == DuelGoal.LowerRivalScore)
                probe = new CastleSimulation(2,preset,simplifyActions,combineCardRewards:combineCardRewards,
                    simplifyCourtierActions:simplifyCourtierActions,
                    collapseEquivalentCourtierChoices:collapseEquivalentCourtierChoices);
        }

        internal void Capture(CastleSimulation root)
        {
            int seat = root.PlayerToMove;
            goalsBySeat[seat] = ownGoal;
            goalsBySeat[1-seat] = opponentGoal;
            for (int i = 0; i < startingScores.Length; i++)
                startingScores[i] = root.EstimatedScore(i);
        }

        internal bool HasCustomMoveGoal(int seat) =>
            goalsBySeat[seat] is DuelGoal.LowerRivalScore or DuelGoal.RaiseOwnScore;

        internal double MoveValue(CastleSimulation simulation, CastleMove move)
        {
            double ownGain = simulation.SelfInterestedMoveValue(move);
            int seat = simulation.PlayerToMove;
            if (goalsBySeat[seat] == DuelGoal.RaiseOwnScore) return ownGain;

            probe.CopyFrom(simulation);
            probe.Apply(move);
            int rival = 1-seat;
            double rivalScore = probe.EstimatedScore(rival);
            // Taking an endpoint or workstation changes the rival's next scoring opportunity.
            if (move.Is("place")) rivalScore += probe.NextPlacementOutlook(rival);
            return -rivalScore + .001*Math.Tanh(ownGain);
        }

        internal void SetUtilities(ReadOnlySpan<double> scores, int winner, double[] utilities)
        {
            // Keep terminal points linear so the tree optimizes the mean score.
            for (int seat = 0; seat < goalsBySeat.Length; seat++)
            {
                if (goalsBySeat[seat] == DuelGoal.RaiseOwnScore)
                    utilities[seat] = (scores[seat]-startingScores[seat])/PointsPerUtility;
                else if (goalsBySeat[seat] == DuelGoal.LowerRivalScore)
                    utilities[seat] = (startingScores[1-seat]-scores[1-seat])/PointsPerUtility;
                else if (goalsBySeat[seat] == DuelGoal.WinRate && winner >= 0)
                    utilities[seat] = seat == winner ? 1 : -1;
            }
        }
    }
}

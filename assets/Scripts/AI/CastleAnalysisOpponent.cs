using System;

namespace WhiteCastle
{
    internal enum DuelOpponentGoal { Normal, LowerRivalScore, RaiseOwnScore }

    internal sealed class CastleAnalysisOpponent
    {
        const double PointsPerUtility = 24;
        readonly bool suppress;
        readonly CastleSimulation probe;
        int opponent;
        double startingScore;

        internal CastleAnalysisOpponent(DuelOpponentGoal goal, AiPreset preset, bool simplifyActions)
        {
            suppress = goal == DuelOpponentGoal.LowerRivalScore;
            if (suppress) probe = new CastleSimulation(2,preset,simplifyActions);
        }

        internal int ScoreSeat => suppress ? 1-opponent : opponent;

        internal void Capture(CastleSimulation root)
        {
            opponent = 1-root.PlayerToMove;
            startingScore = root.EstimatedScore(ScoreSeat);
        }

        internal bool Plays(int seat) => seat == opponent;

        internal double MoveValue(CastleSimulation simulation, CastleMove move)
        {
            double ownGain = simulation.SelfInterestedMoveValue(move);
            if (!suppress) return ownGain;

            probe.CopyFrom(simulation);
            probe.Apply(move);
            double rivalScore = probe.EstimatedScore(ScoreSeat);
            // Taking an endpoint or workstation changes the rival's next scoring opportunity.
            if (move.Is("place")) rivalScore += probe.NextPlacementOutlook(ScoreSeat);
            return -rivalScore + .001*Math.Tanh(ownGain);
        }

        internal void SetUtility(double score, double[] utilities)
        {
            // Keep terminal points linear so the tree optimizes the mean score.
            utilities[opponent] = (suppress ? startingScore-score : score-startingScore)/PointsPerUtility;
        }
    }
}

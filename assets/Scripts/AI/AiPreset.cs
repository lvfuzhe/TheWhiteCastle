using System;

namespace WhiteCastle
{
    [Serializable]
    public sealed class AiPreset
    {
        public const int CurrentVersion = 1;
        public int version;
        public string id;
        public int iterations, milliseconds, treeDepth, rolloutSteps;
        public double exploration, noiseProbability, noiseAmplitude;
        public double immediate, opportunity, nextMoveRisk, nextRoundRisk;
        public double opponentSupply, opponentCost, forecast;

        public bool Omniscient => id == "strong-2p" || id == "strong-multi";
        public bool Duel => id == "weak-2p" || id == "strong-2p";
        public static string Key(SeatControl control, int players)
        {
            if (control != SeatControl.Strong && control != SeatControl.Weak) throw new ArgumentOutOfRangeException(nameof(control));
            return (control == SeatControl.Strong ? "strong-" : "weak-") + (players == 2 ? "2p" : "multi");
        }
        public AiPreset Copy() => (AiPreset)MemberwiseClone();

        public void Validate(string expected)
        {
            bool Between(double value, double min, double max) => value >= min && value <= max;
            if (version != CurrentVersion || id != expected ||
                (id != "weak-2p" && id != "weak-multi" && id != "strong-2p" && id != "strong-multi") ||
                iterations < 0 || iterations > 20000 || milliseconds < 1 || milliseconds > 30000 ||
                treeDepth < 1 || treeDepth > 96 || rolloutSteps < 1 || rolloutSteps > 160 ||
                !Between(exploration, .05, 4) || !Between(noiseProbability, 0, 1) || !Between(noiseAmplitude, 0, 4) ||
                !Between(immediate, .1, 4) || !Between(opportunity, 0, 4) ||
                !Between(nextMoveRisk, 0, 4) || !Between(nextRoundRisk, 0, 4) ||
                !Between(opponentSupply, 0, Duel ? 4 : 0) || !Between(opponentCost, 0, Duel ? 4 : 0) ||
                !Between(forecast, 0, Omniscient ? 4 : 0))
                throw new ArgumentException("Invalid AI preset: " + expected);
        }
    }
}

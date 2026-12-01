using System;

namespace WhiteCastle
{

    [Serializable]
    public sealed class CastlePlacementPolicy
    {
        internal const int Version = 1;
        internal const int FeatureCount = 13;
        public int version;
        public double strength;
        public double[] coefficients;
        public int startRound;

        internal bool IsValid() => version == Version && AiPreset.Between(strength,0,2) &&
            startRound >= 0 && startRound <= State.RoundCount &&
            coefficients != null && coefficients.Length == FeatureCount &&
            Array.TrueForAll(coefficients,value => AiPreset.Between(value,-16,16));

        internal CastlePlacementPolicy Copy() => new CastlePlacementPolicy
        {
            version = version, strength = strength, coefficients = (double[])coefficients.Clone(), startRound = startRound
        };

        // The offline trainer and live search both use these public, pre-placement values.
        internal static void Encode(Span<double> features, int space, int coinChange, bool left, int coins, int lantern)
        {
            features.Clear();
            features[0] = coinChange/5.0;
            features[1] = left ? 1 : 0;
            features[2] = left ? Math.Min(8,lantern)/8.0 : 0;
            features[3] = Math.Max(0,-coinChange)/(double)Math.Max(1,coins);
            features[4] = Math.Max(0,coinChange)/5.0 * (1-Math.Min(10,coins)/10.0);
            int destination = space < 3 ? 0 : space < 5 ? 1 : space < 8 ? space-3 : 5+(space-8)%3;
            features[5+destination] = 1;
        }

        internal static double Logit(ReadOnlySpan<double> features, double[] weights)
        {
            double value = 0;
            for (int i = 0; i < features.Length; i++) value += features[i]*weights[i];
            return value;
        }

        internal double Bonus(int space, int coinChange, bool left, Player player)
        {
            Span<double> features = stackalloc double[FeatureCount];
            Encode(features,space,coinChange,left,player.Get(Resource.Coin),player.lantern.Count);
            return strength*Math.Tanh(Logit(features,coefficients));
        }
    }

    [Serializable]
    public sealed class AiRoundWeights
    {
        public double score, immediate, opportunity, warrior, nextMoveRisk, nextRoundRisk;
        public double opponentSupply, opponentCost, forecast, sealRetention;
        public double actionChain, gardenIncome, opponentPlacement, deployment;
        public double inventoryUse, lanternGrowth, chainPaymentPenalty;

        internal AiRoundWeights Copy() => (AiRoundWeights)MemberwiseClone();

        internal bool IsValid(bool duel, bool omniscient)
        {
            return AiPreset.Between(score, .1, 4) && AiPreset.Between(immediate, .1, 4) &&
                AiPreset.Between(opportunity, 0, 4) && AiPreset.Between(warrior, 0, 4) &&
                AiPreset.Between(nextMoveRisk, 0, 4) && AiPreset.Between(sealRetention, 0, 4) &&
                AiPreset.Between(actionChain, 0, 1) && AiPreset.Between(gardenIncome, 0, 1) &&
                AiPreset.Between(opponentPlacement, 0, duel ? 1 : 0) &&
                AiPreset.Between(deployment, 0, 1) &&
                AiPreset.Between(inventoryUse, 0, 1) && AiPreset.Between(lanternGrowth, 0, 1) &&
                AiPreset.Between(chainPaymentPenalty, 0, 8) &&
                AiPreset.Between(nextRoundRisk, 0, 4) && AiPreset.Between(opponentSupply, 0, duel ? 4 : 0) &&
                AiPreset.Between(opponentCost, 0, duel ? 4 : 0) && AiPreset.Between(forecast, 0, omniscient ? 4 : 0);
        }
    }

    [Serializable]
    public sealed class AiPreset
    {
        public const int CurrentVersion = 2;
        public int version;
        public string id;
        public int iterations, milliseconds, treeDepth, rolloutSteps;
        public int finalRoundIterations, finalRoundMilliseconds;
        public int fourthHandMctsMilliseconds;
        public string finalRoundSearch;
        public bool retainFourthHandImprovement;
        public bool compactLastHandKey;
        public bool orderFourthHandPlacements;
        public double exploration, noiseProbability, noiseAmplitude;
        public AiRoundWeights[] rounds;
        public CastlePlacementPolicy placementPolicy;

        public bool Omniscient => id == "strong-2p" || id == "strong-multi";
        public bool Duel => id == "weak-2p" || id == "strong-2p";
        public static string Key(SeatControl control, int players)
        {
            if (control != SeatControl.Strong && control != SeatControl.Weak) throw new ArgumentOutOfRangeException(nameof(control));
            return (control == SeatControl.Strong ? "strong-" : "weak-") + (players == 2 ? "2p" : "multi");
        }
        public AiPreset Copy()
        {
            var copy = (AiPreset)MemberwiseClone();
            copy.rounds = Array.ConvertAll(rounds, round => round.Copy());
            copy.placementPolicy = placementPolicy?.Copy();
            return copy;
        }

        internal AiRoundWeights ForRound(int round) => rounds[round-1];
        internal int IterationsFor(int round) => round == State.RoundCount && finalRoundIterations > 0 ? finalRoundIterations : iterations;
        internal int MillisecondsFor(int round) => round == State.RoundCount && finalRoundMilliseconds > 0 ? finalRoundMilliseconds : milliseconds;
        internal bool PlansResourceUse(AiRoundWeights weights) => Duel && Omniscient &&
            weights.inventoryUse > 0 && weights.deployment > 0 && weights.actionChain > 0 && weights.chainPaymentPenalty > 0;
        internal static double DefaultWarriorWeight(int round) => round switch
        {
            1 => .12,
            2 => .22,
            _ => .38
        };

        internal static bool Between(double value, double min, double max) => value >= min && value <= max;

        public void Validate(string expected)
        {
            if (version != CurrentVersion || id != expected ||
                (id != "weak-2p" && id != "weak-multi" && id != "strong-2p" && id != "strong-multi") ||
                iterations < 0 || iterations > 20000 || milliseconds < 1 || milliseconds > 30000 ||
                finalRoundIterations < 0 || finalRoundIterations > 20000 || finalRoundMilliseconds < 0 || finalRoundMilliseconds > 30000 ||
                (!string.IsNullOrEmpty(finalRoundSearch) && finalRoundSearch != "placement" && finalRoundSearch != "exact" &&
                    finalRoundSearch != "hybrid" && finalRoundSearch != "minimax") ||
                (id != "strong-2p" && (finalRoundIterations != 0 || finalRoundMilliseconds != 0 || !string.IsNullOrEmpty(finalRoundSearch))) ||
                fourthHandMctsMilliseconds < 0 || fourthHandMctsMilliseconds > 30000 ||
                ((retainFourthHandImprovement || compactLastHandKey || orderFourthHandPlacements ||
                    fourthHandMctsMilliseconds != 0) && finalRoundSearch != "placement") ||
                (placementPolicy != null && (id != "strong-2p" || !placementPolicy.IsValid())) ||
                treeDepth < 1 || treeDepth > 96 || rolloutSteps < 1 || rolloutSteps > 160 ||
                !Between(exploration, .05, 4) || !Between(noiseProbability, 0, 1) || !Between(noiseAmplitude, 0, 4) ||
                rounds == null || rounds.Length != State.RoundCount)
                throw new ArgumentException("Invalid AI preset: " + expected);
            for (int i = 0; i < rounds.Length; i++)
                if (rounds[i] == null || !rounds[i].IsValid(Duel, Omniscient))
                    throw new ArgumentException($"Invalid AI weights for game round {i+1}: {expected}");
        }
    }
}

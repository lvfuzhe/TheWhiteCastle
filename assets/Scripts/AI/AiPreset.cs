using System;

namespace WhiteCastle
{
    [Serializable]
    public sealed class AiRoundWeights
    {
        public double score, immediate, opportunity, warrior, nextMoveRisk, nextRoundRisk;
        public double opponentSupply, opponentCost, forecast, sealRetention;
        public double actionChain, gardenIncome, opponentPlacement, deployment;
        public double inventoryUse, lanternGrowth, chainPaymentPenalty;
        public double heron = 1;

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
                AiPreset.Between(chainPaymentPenalty, 0, 8) && AiPreset.Between(heron, 0, 4) &&
                AiPreset.Between(nextRoundRisk, 0, 4) && AiPreset.Between(opponentSupply, 0, duel ? 4 : 0) &&
                AiPreset.Between(opponentCost, 0, duel ? 4 : 0) && AiPreset.Between(forecast, 0, omniscient ? 4 : 0);
        }
    }

    [Serializable]
    public sealed class AiPreset
    {
        public const int CurrentVersion = 2;
        internal const int MaxDuelSearchMilliseconds = 300_000;
        public int version;
        public string id;
        public int iterations, milliseconds, treeDepth, rolloutSteps;
        public int finalRoundIterations, finalRoundMilliseconds;
        public int duelSearchMilliseconds;
        public int duelMidgameMilliseconds;
        public int duelMidgameStartHand;
        public int duelRoundEndMilliseconds;
        public int duelWidenMilliseconds;
        public string duelOrdering;
        public bool duelHeuristicLeaves;
        public bool duelOpeningPriorOnly;
        public int duelOpeningPriorLastHand;
        public int duelEarlyPlacementWidth;
        public bool duelDraftSearch;
        public bool duelSelfishPrior;
        public bool duelHand13Policy;
        public int duelSelfishPriorStartHand;
        public bool duelCandidateMcts;
        public bool duelNarrowFifthHand;
        public int duelHand16ProofMilliseconds;
        public bool publicDuelSearch;
        public bool publicDuelPolicy;
        public double[] publicDuelValue;
        public string finalRoundSearch;
        public double exploration, noiseProbability, noiseAmplitude;
        public AiRoundWeights[] rounds;
        internal CastleDuelModel DuelPolicy { get; private set; }
        internal CastleDuelModel DuelValue { get; private set; }
        internal CastleDuelModel Hand13Policy { get; private set; }

        internal void LoadDuelModels(CastleDuelModel policy,CastleDuelModel value)
        {
            if (value==null) throw new ArgumentException("Missing White Castle duel value model.");
            value.Validate(1);
            LoadDuelPolicy(policy);
            DuelValue=value.WithCurrentFeatures();
        }

        internal void LoadDuelPolicy(CastleDuelModel policy)
        {
            if (policy==null) throw new ArgumentException("Missing White Castle duel policy model.");
            policy.Validate(CastleMove.PlacementActionCount);
            DuelPolicy=policy.WithCurrentFeatures();
        }

        internal void LoadHand13Policy(CastleDuelModel policy)
        {
            if (policy==null) throw new ArgumentException("Missing White Castle hand 13 policy model.");
            policy.Validate(CastleMove.PlacementActionCount);
            Hand13Policy=policy.WithCurrentFeatures();
        }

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
            if (publicDuelValue != null) copy.publicDuelValue = (double[])publicDuelValue.Clone();
            return copy;
        }

        internal AiRoundWeights ForRound(int round) => rounds[round-1];
        internal int DuelPriorStartHand => duelSelfishPriorStartHand==0 ? 7 : duelSelfishPriorStartHand;
        internal int DuelOpeningPriorLastHand => duelOpeningPriorLastHand==0 ? 3 : duelOpeningPriorLastHand;
        internal int DuelMidgameStartHand => duelMidgameStartHand==0 ? 10 : duelMidgameStartHand;
        internal int DuelOpeningWidth(int hand) => hand<=2 && duelEarlyPlacementWidth>0 ?
            duelEarlyPlacementWidth : CastleDuelPrior.SearchWidth;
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
                duelSearchMilliseconds < 0 || duelSearchMilliseconds > MaxDuelSearchMilliseconds ||
                duelSearchMilliseconds != 0 && (id != "strong-2p" || finalRoundSearch != "placement") ||
                duelMidgameMilliseconds < 0 || duelMidgameMilliseconds > MaxDuelSearchMilliseconds ||
                duelMidgameMilliseconds > 0 && duelSearchMilliseconds == 0 ||
                duelMidgameStartHand != 0 && (duelMidgameStartHand < 7 || duelMidgameStartHand > 12) ||
                duelRoundEndMilliseconds < 0 || duelRoundEndMilliseconds > duelSearchMilliseconds ||
                duelSelfishPriorStartHand < 0 || duelSelfishPriorStartHand > 7 ||
                duelOpeningPriorLastHand < 0 || duelOpeningPriorLastHand > 6 ||
                duelEarlyPlacementWidth < 0 || duelEarlyPlacementWidth > CastleDuelPrior.SearchWidth ||
                duelHand16ProofMilliseconds < 0 || duelHand16ProofMilliseconds > duelSearchMilliseconds ||
                duelWidenMilliseconds < 0 || duelWidenMilliseconds > duelSearchMilliseconds ||
                (!string.IsNullOrEmpty(duelOrdering) && duelOrdering != "heuristic" && duelOrdering != "diverse") ||
                duelSearchMilliseconds==0 && (duelHeuristicLeaves || duelOpeningPriorOnly || duelDraftSearch || duelSelfishPrior ||
                    duelCandidateMcts || duelNarrowFifthHand || !string.IsNullOrEmpty(duelOrdering)) ||
                duelHand13Policy && id != "strong-2p" ||
                publicDuelSearch && id != "weak-2p" ||
                publicDuelPolicy && !publicDuelSearch ||
                publicDuelValue != null && publicDuelValue.Length != 0 && (!publicDuelSearch ||
                    publicDuelValue.Length != State.RoundCount*CastleSimulation.PublicValueInputs ||
                    Array.Exists(publicDuelValue,weight=>!Between(weight,-16,16))) ||
                (!string.IsNullOrEmpty(finalRoundSearch) && finalRoundSearch != "placement" && finalRoundSearch != "exact" &&
                    finalRoundSearch != "hybrid" && finalRoundSearch != "minimax") ||
                (id != "strong-2p" && (finalRoundIterations != 0 || finalRoundMilliseconds != 0 || !string.IsNullOrEmpty(finalRoundSearch))) ||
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

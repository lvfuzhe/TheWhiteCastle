namespace WhiteCastle.Web
{
    sealed record RoundRollRequest(int Revision, int[] Path, int[] Dice, string OpponentStrategy = null,
        string OwnStrategy = null, TreeOptions Options = null);
}

namespace WhiteCastle
{
    using Web;

    internal sealed partial class CastleAnalysisTree
    {
        internal TreeView SetRoundRoll(int[] path, int[] dice, int revision, int[] rootBridgeBeforePlacement, TreeOptions options)
        {
            if (dice?.Length != State.DicePerRound(2) || dice.Any(face => face is < 1 or > 6))
                throw new ArgumentException("每种颜色需要三颗骰子，点数须为 1–6。");
            var trail = new List<Step>();
            var node = Replay(path, trail);
            if (!node.RoundRoll) throw new InvalidOperationException("只能在轮末重掷骰子时指定骰点。");

            simulation.ResolveRoundRoll(dice);
            // A selected roll is a conditional branch, so it contributes no natural draws.
            var edge = ConnectChance(node, room: -1, seed: 0, roundDice: dice);
            trail.Add(new Step(node, edge));
            Prepare(edge.Target);
            return Describe(edge.Target, trail, options, revision, rootBridgeBeforePlacement);
        }
    }
}

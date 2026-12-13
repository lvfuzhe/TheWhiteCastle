namespace WhiteCastle;

internal sealed partial class CastleAnalysisTree
{
    internal static void CheckRoundGardenPlacement(State position, AiPreset preset, string deny, string allow)
    {
        const int trials = 128;
        var tree = new CastleAnalysisTree(position, preset, DuelGoal.WinRate, DuelGoal.WinRate, 75, 917);
        var denyGarden = tree.root.Edges.Single(edge => edge.Id == deny);
        var leaveGarden = tree.root.Edges.Single(edge => edge.Id == allow);
        var options = new TreeOptions();
        for (int trial = 0; trial < trials; trial++)
        {
            int seed = (int)(tree.NextRandom() >> 33);
            tree.Commit(tree.TakeSample(null, options, seed, denyGarden, default));
            tree.Commit(tree.TakeSample(null, options, seed, leaveGarden, default));
        }

        var denial = denyGarden.Target.Estimate;
        var exposure = leaveGarden.Target.Estimate;
        if (denyGarden.Visits != trials || leaveGarden.Visits != trials || denial.Margin <= exposure.Margin ||
            denial.Wins < exposure.Wins || tree.root.Reply.Next != denyGarden)
            throw new InvalidOperationException(
                "With paired chance samples, the duel search did not prefer denying the second courtier garden.");
    }
}

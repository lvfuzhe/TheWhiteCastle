namespace WhiteCastle;

internal sealed partial class CastleAnalysisTree
{
    internal static void CheckFinalRoundRefills(AiPreset preset)
    {
        CheckRefillBackup(preset, State.RoundCount, seat: 0, preferWorst: true);
        CheckRefillBackup(preset, State.RoundCount, seat: 1, preferWorst: true);
        CheckRefillBackup(preset, State.RoundCount, seat: 0, preferWorst: true, equalMargins: true);
        CheckRefillBackup(preset, State.RoundCount - 1, seat: 1, preferWorst: true);
        CheckRefillBackup(preset, State.RoundCount, seat: 1, preferWorst: false);
        Console.WriteLine("PASS final-round analysis refill: worst margin for either seat, natural averages and parent backup.");
    }

    static void CheckRefillBackup(AiPreset preset, int round, int seat, bool preferWorst, bool equalMargins = false)
    {
        var start = Rules.NewGame(2, 419).State;
        start.active = 0;
        start.round = round;
        start.phase = Phase.Playing;
        var tree = new CastleAnalysisTree(start, preset, DuelGoal.Normal, DuelGoal.Normal, 12, 45,
            prepareRoot: false, preferWorstFinalRoundRefill: preferWorst);
        var board = tree.simulation.State;
        board.active = seat;
        var promotion = new Node(2, 1, tree.simulation);
        board.diplomatDeck.Clear();
        board.diplomatDeck.AddRange(new[] { 202, 207 });
        board.tasks.Add(new Effect("refill-room", 1, 3));
        var refill = new Node(3, 2, tree.simulation);
        board.tasks.Clear();

        // The lower margin draw wins 2/3; the other wins only 1/3. There are
        // too few visits for the usual reply confidence adjustment upstream.
        var first = AddDraw(4, "chance:202", new[] { 3, 3, -15 });
        int[] otherMargins = equalMargins ? new[] { 6, -6, -9, 6, -6, -9 } : new[] { 12, -3, -3, 12, -3, -3 };
        var second = AddDraw(5, "chance:207", otherMargins);
        promotion.Edges.Add(new Edge(3, "climb:0:4", "climb") { Target = refill, Visits = 9 });
        tree.root.Edges.Add(new Edge(4, "place:0:1", "place") { Target = promotion, Visits = 10 });
        promotion.Direct = Samples(new[] { 20 });
        tree.root.Direct = Samples(new[] { 20 });
        tree.RefreshEstimate(refill);
        tree.RefreshEstimate(promotion);
        tree.RefreshEstimate(tree.root);

        double naturalMargin = equalMargins ? -3 : 1.0 / 3;
        if (Math.Abs(refill.Estimate.Margin - naturalMargin) > 1e-9 ||
            Math.Abs(tree.root.Estimate.Margin - (naturalMargin * 9 + 40) / 11) > 1e-9)
            throw new InvalidOperationException("Refill backup changed the natural score statistics.");

        if (round != State.RoundCount || !preferWorst)
        {
            if (refill.Reply.UsesWorstFinalRoundRefill || refill.Reply.Margin is not double actual ||
                Math.Abs(actual - naturalMargin) > 1e-9)
                throw new InvalidOperationException("A natural refill did not keep its frequency-weighted reply.");
            return;
        }

        var selected = equalMargins ? second : first;
        if (refill.Reply.Next != selected || refill.Reply.Margin != -3 ||
            promotion.Reply.Margin != -3 || tree.root.Reply.Margin != -3 || !tree.root.Reply.UsesWorstFinalRoundRefill)
            throw new InvalidOperationException($"Round {round}, seat {seat}: the least favorable refill did not reach the ancestors.");

        Edge AddDraw(int id, string name, int[] margins)
        {
            var target = new Node(id, 3, tree.simulation) { Direct = Samples(margins) };
            tree.RefreshEstimate(target);
            var edge = new Edge(id - 3, name, name) { Target = target, Visits = margins.Length, NaturalVisits = margins.Length };
            refill.Edges.Add(edge);
            return edge;
        }

        static Stats Samples(int[] margins)
        {
            var stats = new Stats();
            var utilities = new double[2];
            foreach (int margin in margins) stats.Add(40 + margin, 40, margin > 0, utilities);
            return stats;
        }
    }
}

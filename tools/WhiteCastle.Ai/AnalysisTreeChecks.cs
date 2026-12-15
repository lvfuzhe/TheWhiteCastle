namespace WhiteCastle;

internal sealed partial class CastleAnalysisTree
{
    internal static void CheckFinalRoundRefills(AiPreset preset)
    {
        CheckRefillBackup(preset, State.RoundCount, seat: 0, preferWorst: true);
        CheckRefillBackup(preset, State.RoundCount, seat: 1, preferWorst: true);
        CheckRefillBackup(preset, State.RoundCount, seat: 0, preferWorst: true, equalMargins: true);
        CheckRefillBackup(preset, 1, seat: 0, preferWorst: true);
        CheckRefillBackup(preset, State.RoundCount - 1, seat: 1, preferWorst: true);
        CheckRefillBackup(preset, State.RoundCount, seat: 1, preferWorst: false);
        CheckRefillBackup(preset, State.RoundCount, seat: 0, preferWorst: true, trackRange: false);
        CheckNestedRefillRange(preset);
        Console.WriteLine("PASS analysis refill: worst final-round margin, natural averages and sampled ranges through refills, decisions and dice.");
    }

    static void CheckRefillBackup(AiPreset preset, int round, int seat, bool preferWorst, bool equalMargins = false,
        bool trackRange = true)
    {
        var start = Rules.NewGame(2, 419).State;
        start.active = 0;
        start.round = round;
        start.phase = Phase.Playing;
        var tree = new CastleAnalysisTree(start, preset, DuelGoal.Normal, DuelGoal.Normal, 12, 45,
            prepareRoot: false, preferWorstFinalRoundRefill: preferWorst, trackRefillMarginRange: trackRange);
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
        tree.RefreshEstimate(refill);
        if (trackRange && refill.Reply.RefillMarginRange != (-3.0, -3.0))
            throw new InvalidOperationException("The refill range includes an outcome before it was sampled.");
        int[] otherMargins = equalMargins ? new[] { 6, -6, -9, 6, -6, -9 } : new[] { 12, -3, -3, 12, -3, -3 };
        var second = AddDraw(5, "chance:207", otherMargins);
        promotion.Edges.Add(new Edge(3, "climb:0:4", "climb") { Target = refill, Visits = 9 });
        tree.root.Edges.Add(new Edge(4, "place:0:1", "place") { Target = promotion, Visits = 10 });
        promotion.Direct = RefillSamples(new[] { 20 });
        tree.root.Direct = RefillSamples(new[] { 20 });
        tree.RefreshEstimate(refill);
        tree.RefreshEstimate(promotion);
        tree.RefreshEstimate(tree.root);

        double naturalMargin = equalMargins ? -3 : 1.0 / 3;
        if (Math.Abs(refill.Estimate.Margin - naturalMargin) > 1e-9 ||
            Math.Abs(tree.root.Estimate.Margin - (naturalMargin * 9 + 40) / 11) > 1e-9)
            throw new InvalidOperationException("Refill backup changed the natural score statistics.");

        (double Min, double Max)? range = trackRange ? (-3.0, equalMargins ? -3.0 : 2.0) : null;
        if (refill.Reply.RefillMarginRange != range || promotion.Reply.RefillMarginRange != range ||
            tree.root.Reply.RefillMarginRange != range)
            throw new InvalidOperationException($"Round {round}, seat {seat}: the sampled refill range did not reach the ancestors.");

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
            var target = new Node(id, 3, tree.simulation) { Direct = RefillSamples(margins) };
            tree.RefreshEstimate(target);
            var edge = new Edge(id - 3, name, name) { Target = target, Visits = margins.Length, NaturalVisits = margins.Length };
            refill.Edges.Add(edge);
            return edge;
        }
    }

    static void CheckNestedRefillRange(AiPreset preset)
    {
        var start = Rules.NewGame(2, 419).State;
        start.active = 0;
        start.round = State.RoundCount - 1;
        start.phase = Phase.RoundEnd;
        var tree = new CastleAnalysisTree(start, preset, DuelGoal.Normal, DuelGoal.Normal, 12, 45,
            prepareRoot: false, preferWorstFinalRoundRefill: true, trackRefillMarginRange: true);
        var board = tree.simulation.State;
        board.round = State.RoundCount;
        board.phase = Phase.Playing;
        board.stewardDeck.Clear();
        board.stewardDeck.AddRange(new[] { 101, 110 });
        board.diplomatDeck.Clear();
        board.diplomatDeck.AddRange(new[] { 202, 207 });
        board.tasks.Add(new Effect("refill-room", 1, 1));
        var outer = new Node(2, 1, tree.simulation);
        board.tasks[0] = new Effect("refill-room", 1, 3);
        var inner = new Node(3, 2, tree.simulation);
        board.tasks.Clear();

        AddOutcome(inner, ScoreAfter(4, 3, -4), 1);
        AddOutcome(inner, ScoreAfter(5, 3, 8), 1);
        tree.RefreshEstimate(inner);
        AddOutcome(outer, inner, 1);
        AddOutcome(outer, ScoreAfter(6, 2, 1), 2);
        tree.RefreshEstimate(outer);
        AddOutcome(tree.root, outer, 3);
        AddOutcome(tree.root, ScoreAfter(7, 1, 5), 1);
        tree.RefreshEstimate(tree.root);

        if (outer.Reply.RefillMarginRange != (-4.0, 8.0) || tree.root.Reply.RefillMarginRange != (-1.75, 7.25) ||
            tree.root.Reply.Margin != -1.75)
            throw new InvalidOperationException("Nested refill bounds did not reach the weighted dice reply.");

        Node ScoreAfter(int id, int depth, int margin)
        {
            var node = new Node(id, depth, tree.simulation) { Direct = RefillSamples(new[] { margin }) };
            tree.RefreshEstimate(node);
            return node;
        }

        static void AddOutcome(Node parent, Node target, long visits) =>
            parent.Edges.Add(new Edge(target.Id, $"chance:{target.Id}", null)
                { Target = target, Visits = visits, NaturalVisits = visits });
    }

    static Stats RefillSamples(int[] margins)
    {
        var stats = new Stats();
        var utilities = new double[2];
        foreach (int margin in margins) stats.Add(40 + margin, 40, margin > 0, utilities);
        return stats;
    }
}

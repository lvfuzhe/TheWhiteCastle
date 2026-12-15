namespace WhiteCastle;

internal sealed partial class CastleAnalysisTree
{
    internal static void CheckRefillAverages(AiPreset preset)
    {
        CheckRefillBackup(preset, 1, seat: 0);
        CheckRefillBackup(preset, State.RoundCount - 1, seat: 1);
        CheckRefillBackup(preset, State.RoundCount, seat: 0);
        CheckRefillBackup(preset, State.RoundCount, seat: 1);
        CheckRefillBackup(preset, State.RoundCount, seat: 0, trackRange: false);
        CheckNestedRefillRange(preset);
        Console.WriteLine("PASS analysis refill: natural weighted averages and sampled ranges through refills, decisions and dice in all rounds.");
    }

    static void CheckRefillBackup(AiPreset preset, int round, int seat, bool trackRange = true)
    {
        var start = Rules.NewGame(2, 419).State;
        start.active = 0;
        start.round = round;
        start.phase = Phase.Playing;
        var tree = new CastleAnalysisTree(start, preset, DuelGoal.Normal, DuelGoal.Normal, 12, 45,
            prepareRoot: false, trackRefillMarginRange: trackRange);
        var board = tree.simulation.State;
        board.active = seat;
        var promotion = new Node(2, 1, tree.simulation);
        board.diplomatDeck.Clear();
        board.diplomatDeck.AddRange(new[] { 202, 207 });
        board.tasks.Add(new Effect("refill-room", 1, 3));
        var refill = new Node(3, 2, tree.simulation);
        board.tasks.Clear();

        // Only six of the nine visits to the first draw came from natural draws.
        AddDraw(4, "chance:202", new[] { 3, 3, -15, 3, 3, -15, 3, 3, -15 }, naturalVisits: 6);
        tree.RefreshEstimate(refill);
        if (trackRange && refill.Reply.RefillMarginRange != (-3.0, -3.0))
            throw new InvalidOperationException("The refill range includes an outcome before it was sampled.");
        AddDraw(5, "chance:207", new[] { 12, -3, -3, 12, -3, -3, 12, -3, -3, 12, -3, -3 }, naturalVisits: 12);
        promotion.Edges.Add(new Edge(3, "climb:0:4", "climb") { Target = refill, Visits = 21 });
        tree.root.Edges.Add(new Edge(4, "place:0:1", "place") { Target = promotion, Visits = 22 });
        promotion.Direct = RefillSamples(new[] { 20 });
        tree.root.Direct = RefillSamples(new[] { 20 });
        tree.RefreshEstimate(refill);
        tree.RefreshEstimate(promotion);
        tree.RefreshEstimate(tree.root);

        const double naturalMargin = 1.0 / 3, naturalWinRate = 4.0 / 9;
        if (Math.Abs(refill.Estimate.Margin - naturalMargin) > 1e-9 ||
            Math.Abs(tree.root.Estimate.Margin - (naturalMargin * 21 + 40) / 23) > 1e-9)
            throw new InvalidOperationException("Refill backup changed the natural score statistics.");

        (double Min, double Max)? range = trackRange ? (-3.0, 2.0) : null;
        foreach (var node in new[] { refill, promotion, tree.root })
        {
            if (node.Reply.RefillMarginRange != range)
                throw new InvalidOperationException($"Round {round}, seat {seat}: the sampled refill range did not reach node {node.Id}.");
            if (node.Reply.Margin is not double margin || node.Reply.WinRate is not double winRate ||
                Math.Abs(margin - naturalMargin) > 1e-9 || Math.Abs(winRate - naturalWinRate) > 1e-9)
                throw new InvalidOperationException($"Round {round}, seat {seat}: the natural weighted refill did not reach node {node.Id}.");
        }

        void AddDraw(int id, string name, int[] margins, long naturalVisits)
        {
            var target = new Node(id, 3, tree.simulation) { Direct = RefillSamples(margins) };
            tree.RefreshEstimate(target);
            refill.Edges.Add(new Edge(id - 3, name, name)
                { Target = target, Visits = margins.Length, NaturalVisits = naturalVisits });
        }
    }

    static void CheckNestedRefillRange(AiPreset preset)
    {
        var start = Rules.NewGame(2, 419).State;
        start.active = 0;
        start.round = State.RoundCount - 1;
        start.phase = Phase.RoundEnd;
        var tree = new CastleAnalysisTree(start, preset, DuelGoal.Normal, DuelGoal.Normal, 12, 45,
            prepareRoot: false, trackRefillMarginRange: true);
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

        if (outer.Reply.RefillMarginRange != (-4.0, 8.0) || tree.root.Reply.RefillMarginRange != (-1.75, 7.25))
            throw new InvalidOperationException("Nested refill bounds did not reach the weighted dice reply.");
        if (inner.Reply.Margin != 2 || outer.Reply.Margin != 4.0 / 3 || tree.root.Reply.Margin != 2.25)
            throw new InvalidOperationException("Nested refill averages did not reach the weighted dice reply.");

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

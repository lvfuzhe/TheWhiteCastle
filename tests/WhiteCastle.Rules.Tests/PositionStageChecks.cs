using WhiteCastle;
using WhiteCastle.Web;

static class PositionStageChecks
{
    static PositionEdits Edits(Rules rules, PositionStage stage = null)
    {
        var view = PositionEditor.View(rules, 0, null);
        return new PositionEdits(0, view.Board, view.Players, view.HeronLeader, Stage: stage);
    }

    public static void Run(Action<bool, string> check)
    {
        var source = PositionEditor.Generate(42, 16);
        var original = Edits(source);
        var draft = new PositionStage(0);
        var preview = PositionEditor.Apply(source, original, draft);
        check(source.State.round == 3 && source.State.turn == 3, "preview leaves the original hand intact");
        var rules = PositionEditor.Apply(source, Edits(preview, draft));
        check(rules.State.phase == Phase.Draft && rules.State.active == rules.State.order[1] &&
            rules.Choices().Count(c => c.id.StartsWith("draft:")) == 3 &&
            rules.State.players.All(p => p.startingResource == 0 && p.resources.Sum() == 0),
            "restarting the draft restores all pairs and resets both players");

        for (int hand = 1; hand <= 18; hand++)
        {
            var stage = new PositionStage(hand);
            preview = PositionEditor.Apply(rules, Edits(rules), stage);
            rules = PositionEditor.Apply(rules, Edits(preview, stage));
            var state = rules.State;
            int turn = (hand - 1) % 6;
            check(state.phase == Phase.Playing && state.round == (hand - 1) / 6 + 1 && state.turn == turn &&
                state.active == state.order[turn % 2] && state.bridge.Count == 9 - turn &&
                state.players.All(p => p.startingResource > 0 && p.actionCard > 0) &&
                Edits(rules).Board.Dice.Select(d => d.Value).SequenceEqual(original.Board.Dice.Select(d => d.Value)),
                $"hand {hand} has the correct player, round, cards and dice");
        }

        var edits = Edits(rules);
        edits.Players[1].Resources[(int)Resource.Influence] = 10;
        edits.Players[0].Gardeners[0] = 0;
        edits.Players[0].Gardeners[1] = 2;
        edits.Players[1].Gardeners[0] = 3;
        var dice = edits.Board.Dice;
        for (int i = 0; i < dice.Length; i++) dice[i] = dice[i] with { Space = dice[i].Color == 1 ? -1 : 7 };
        foreach (int hand in new[] { 6, 12 })
        {
            var stage = new PositionStage(hand, RoundEnd: true);
            preview = PositionEditor.Apply(rules, edits, stage);
            var settlement = PositionEditor.Apply(rules, Edits(preview, stage));
            var view = PositionEditor.View(settlement, 0, null);
            check(view.Phase == "RoundEnd" && view.Round == hand / 6 && view.Active == 1 && view.Board.First == 1 &&
                view.PendingGardeners.Order().SequenceEqual(new[] { 1, 5 }), "influence and remaining colors determine settlement");
            var empty = Edits(preview, stage);
            empty.Players[0].Gardeners[1] = empty.Players[1].Gardeners[0] = -1;
            check(PositionEditor.Apply(rules, empty).PendingChance, "empty settlement stops before rolling");
            var next = PositionEditor.Apply(settlement, Edits(settlement), new PositionStage(hand + 1));
            check(next.State.tasks.Count == 0 && next.State.roundGardeners.Count == 0 &&
                next.State.bridge.Count == 9 && next.State.active == 1, "changing hands clears pending garden actions");
        }
        try
        {
            PositionEditor.Apply(rules, edits, new PositionStage(18, RoundEnd: true));
            check(false, "third round has no garden settlement");
        }
        catch (ArgumentException) { }
    }
}

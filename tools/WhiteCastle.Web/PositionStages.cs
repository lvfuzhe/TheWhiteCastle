namespace WhiteCastle.Web;

sealed record PositionStage(int Hand, bool RoundEnd = false);
sealed record StagePreviewRequest(PositionEdits Edits, PositionStage Stage);

static partial class PositionEditor
{
    // A stage is supplied only when restarting at a boundary. Ordinary edits must
    // preserve a partially completed draft or garden settlement.
    static void SetStage(State state, PositionStage stage)
    {
        Check(stage.Hand is >= 0 and <= 18 && (!stage.RoundEnd || stage.Hand is 6 or 12),
            "请选择起始选牌、第 1–18 手或第 1、2 轮的园丁结算。");
        Check(!state.rooms.Contains(0), "请先完成城堡补牌，再切换阶段。");
        int round = stage.Hand == 0 ? 1 : (stage.Hand - 1) / 6 + 1;
        int skipped = round - state.round;
        if (skipped > 0) state.upcomingDice.RemoveRange(0, skipped * State.DicePerRound(2));
        if (skipped < 0)
        {
            var later = state.upcomingDice.ToArray();
            Rules.PrepareDice(state, -skipped);
            state.upcomingDice.AddRange(later);
        }

        state.round = round;
        state.turn = stage.RoundEnd ? 6 : stage.Hand == 0 ? 0 : (stage.Hand - 1) % 6;
        state.phase = stage.RoundEnd ? Phase.RoundEnd : stage.Hand == 0 ? Phase.Draft : Phase.Playing;
        state.placed = false;
        state.domainBonusMask = 0;
        state.tasks.Clear();
        state.roundGardeners.Clear();
        state.draftIndex = stage.Hand == 0 ? 0 : 2;
        state.independentDraft = false;
        state.last = "";
        if (stage.Hand == 0) ResetDraft(state);
        state.active = state.order[stage.Hand == 0 ? 1 : state.turn % 2];
    }

    static void PreviewStage(Rules rules, PositionStage stage)
    {
        // Use the normal draft effects, including flexible starting resources.
        while (rules.State.phase == Phase.Draft && stage.Hand != 0)
            rules.Apply(rules.Choices().First(choice => !choice.id.StartsWith("trade:", StringComparison.Ordinal)).id);

        var state = rules.State;
        if (stage.RoundEnd) state.order = Rules.InfluenceOrder(state);
        SetStage(state, stage);
        int onBridge = State.DicePerRound(2) - state.turn;
        while (state.bridge.Count > onBridge)
        {
            // Use the most populated bridge first so each color can still qualify.
            var group = state.bridge.GroupBy(d => d.color).OrderByDescending(g => g.Count()).First();
            var die = group.OrderBy(d => d.value).ThenBy(d => d.id).Last();
            state.bridge.Remove(die);
            state.UpdateBridgeSide(group, die.color);
            state.spaces[7].dice.Add(die);
        }
        while (state.bridge.Count < onBridge)
        {
            var space = state.spaces[7].dice.Count > 0 ? state.spaces[7] : state.spaces.Last(s => s.dice.Count > 0);
            var die = space.dice[^1];
            space.dice.RemoveAt(space.dice.Count - 1);
            state.bridge.Add(die);
            state.rightBridgeMask &= ~(1 << die.color);
        }
        Rules.Validate(state);
    }

    static void ResetDraft(State state)
    {
        // Recover the two chosen pairs and the unclaimed pair. Imported boards
        // can lack the unused pair, so provide editable defaults in empty slots.
        var resources = state.draftResources;
        var actions = state.draftActions;
        var selected = state.players.Where(p => p.startingResource != 0).ToArray();
        var available = Enumerable.Range(0, 3).ToList();
        foreach (var player in selected)
        {
            int action = player.lanternCards.Append(player.actionCard).FirstOrDefault(id => id is >= 301 and <= 303);
            int slot = available.OrderByDescending(i => resources[i] == player.startingResource)
                .ThenByDescending(i => resources[i] == 0).ThenByDescending(i => actions[i] == action).First();
            available.Remove(slot);
            resources[slot] = player.startingResource;
            actions[slot] = action;
        }
        for (int i = 0; i < 3; i++)
        {
            if (resources[i] == 0) resources[i] = Enumerable.Range(1, 9).First(id => id != 4 && !resources.Contains(id));
            if (actions[i] is < 301 or > 303) actions[i] = 301 + i;
        }
        state.players = state.players.Select((p, seat) => new Player
        {
            name = p.name, control = p.control, influenceStamp = seat == state.order[0] ? state.stamp : state.stamp - 1
        }).ToArray();
        state.daimyoArrivals.Clear();
        Array.Fill(state.favorOwners, -1);
        Array.Fill(state.favorPieces, -1);
        RebuildDecks(state);
    }
}

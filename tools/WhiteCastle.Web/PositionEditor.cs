namespace WhiteCastle.Web;

sealed record DieEdit(int Id, int Color, int Value, int Space);
sealed record BoardEdit(int First, int[] Rooms, int[] RoomColors, int[] Gardens, int[] Yards,
    int[] Well, int Daimyo, DieEdit[] Dice, int RightBridgeMask, int[] DraftResources,
    int[] DraftActions, int[] Favors);
sealed record PlayerEdit(int[] Resources, int ActionCard, int StartingResource, int[] LanternCards,
    int[] Courtiers, int[] Gardeners, int[] Warriors);
sealed record PositionEdits(int Revision, BoardEdit Board, PlayerEdit[] Players, int HeronLeader, int[] Path = null,
    PositionStage Stage = null);
sealed record ActionView(string Id, string Label, string Asset);
sealed record TableView(int[] BridgeBeforePlacement, int[] WellDice, int[] DaimyoCourtiers, int Stewards, int Diplomats);
sealed record PositionView(int Revision, string Phase, int Round, int Hand, int Active, bool Editable, bool FirstEditable,
    string Last, BoardEdit Board, PlayerEdit[] Players, int HeronLeader, TableView Table, ActionView[] Actions,
    int[] PendingGardeners, string[] SeatNames, bool WaitingForRoll);

static partial class PositionEditor
{
    static readonly State Initial = Rules.NewGame(2, 1).State;
    static readonly int[] Stewards = Initial.stewardDeck.Concat(Initial.rooms.Take(3)).Order().ToArray();
    static readonly int[] Diplomats = Initial.diplomatDeck.Concat(Initial.rooms.Skip(3)).Order().ToArray();
    static readonly int[] Actions = [301, 302, 303, ..Stewards, ..Diplomats];

    public static Rules Generate(int seed, int hand)
    {
        Check(hand is >= 0 and <= 18, "请选择开局选牌或第 1–18 手。");
        var rules = Rules.NewGame(2, seed);
        var random = new Random(seed);
        while (hand > 0 && (rules.State.phase != Phase.Playing || Hand(rules.State) < hand))
        {
            var choices = rules.Choices().Where(choice => !choice.id.StartsWith("trade:", StringComparison.Ordinal)).ToArray();
            rules.Apply(choices[random.Next(choices.Length)].id);
        }
        return Open(rules.State);
    }

    internal static Rules Open(State state, bool simplifyCourtierActions = true,
        bool collapseEquivalentCourtierChoices = true, bool stopAtChance = false) =>
        new Rules(state, resume:false, simplifyActions:true, combineCardRewards:true,
            simplifyCourtierActions:simplifyCourtierActions,
            collapseEquivalentCourtierChoices:collapseEquivalentCourtierChoices, stopAtChance:stopAtChance);

    public static PositionView View(Rules rules, int revision, int[] bridgeBeforePlacement) =>
        View(rules.State, revision, bridgeBeforePlacement, rules.PendingChance ? null : rules.Choices());

    internal static PositionView View(State state, int revision, int[] bridgeBeforePlacement,
        IEnumerable<Choice> choices = null)
    {
        var s = state.Copy();
        var dice = s.bridge.Select(die => new DieEdit(die.id, die.color, die.value, -1))
            .Concat(s.spaces.SelectMany(space => space.dice.Select(die => new DieEdit(die.id, die.color, die.value, space.id))))
            .OrderBy(die => die.Id).ToArray();
        var board = new BoardEdit(s.order[0], s.rooms, s.roomColors, s.gardens, s.yards, s.well, s.daimyo,
            dice, s.rightBridgeMask, s.draftResources, s.draftActions, s.DaimyoFavorCourtiers());
        var players = s.players.Select(p => new PlayerEdit(p.resources, p.actionCard, p.startingResource,
            p.lanternCards.ToArray(), p.courtiers, p.gardeners, p.warriors)).ToArray();
        var table = new TableView(bridgeBeforePlacement, s.spaces[7].dice.Select(die => die.id).ToArray(),
            s.DaimyoCourtiers().ToArray(), s.stewardDeck.Count, s.diplomatDeck.Count);
        return new PositionView(revision, s.phase.ToString(), s.round, Hand(s), s.active, Editable(s), FirstEditable(s),
            s.last, board, players, s.players[0].influenceStamp > s.players[1].influenceStamp ? 0 : 1, table,
            choices?.Select(choice => new ActionView(choice.id, ActionLabel(s, choice), choice.asset)).ToArray() ?? [],
            PendingGardeners(s), s.players.Select((player, seat) =>
                string.IsNullOrWhiteSpace(player.name) ? $"玩家 {seat + 1}" : player.name).ToArray(),
            s.phase == Phase.RoundEnd && !s.placed && s.tasks.Count == 0 && s.roundGardeners.Count == 0);
    }

    internal static string ActionLabel(State state, Choice choice)
    {
        if (state.tasks.Count == 0 || state.tasks[0].kind != "round-gardens") return choice.label;
        var task = state.tasks[0];
        int garden = choice.target;
        if (garden < 0)
        {
            int separator = choice.id.IndexOf(':');
            if (separator < 0 || !int.TryParse(choice.id.AsSpan(separator + 1), out int index) ||
                (uint)index >= (uint)task.children.Count)
                return choice.label;
            garden = task.children[index].arg;
        }
        int piece = Array.IndexOf(state.players[state.active].gardeners, garden);
        return piece < 0 ? choice.label : $"园丁 {piece + 1} · 花园 {garden + 1} · {choice.label}";
    }

    public static object CatalogView() => new
    {
        resources = Enumerable.Range(0, 7).Select(id => Catalog.ResourceName((Resource)id)),
        colors = Catalog.ColorNames,
        playerColors = Catalog.PlayerColors.Take(2),
        spaces = Initial.spaces.Select(space => space.name),
        stewards = Stewards,
        diplomats = Diplomats,
        cards = Actions.Select(id => new
        {
            id, asset = Catalog.Cards[id].Asset, family = Catalog.Cards[id].family,
            label = string.Join(" / ", Catalog.Cards[id].rows.Select(Catalog.Describe))
        }),
        gardens = Enumerable.Range(1, 10).Select(id => new { id, asset = Catalog.GardenAsset(id), label = Catalog.Describe(Catalog.Garden(id)) }),
        yards = Enumerable.Range(0, 16).Select(id => new { id, asset = Catalog.YardAsset(id), label = Catalog.Describe(Catalog.Yard(id)) }),
        daimyo = Enumerable.Range(1, 9).Select(id => new { id, asset = Catalog.DaimyoAsset(id), label = string.Join(" / ", Catalog.Favors(id).Select(Catalog.Describe)) }),
        starting = Enumerable.Range(1, 9).Select(id => new { id, asset = $"Bga/cards/base/starting-resources/{id:00}-front", label = Catalog.Describe(Catalog.Starting(id)) })
    };

    public static Rules Apply(Rules rules, PositionEdits edits, PositionStage preview = null)
    {
        var state = rules.State.Copy();
        Check(Editable(state), "请先完成当前行动链，再编辑局面。");
        if (edits.Stage != null) SetStage(state, edits.Stage);
        var board = edits.Board;
        Check(board != null && edits.Players?.Length == 2 && edits.HeronLeader is 0 or 1, "局面数据不完整。");
        Check(board.First is 0 or 1 && (FirstEditable(state) || board.First == state.order[0]), "无效的先手席位。");
        Check(board.Rooms?.Length == 5 && board.Rooms.Select((card, room) =>
            state.rooms[room] == 0 ? card == 0 : (room < 3 ? Stewards : Diplomats).Contains(card)).All(valid => valid),
            "房间牌必须属于对应楼层的双人牌库。");
        Check(Range(board.RoomColors, 13, 0, 2) && Range(board.Well, 2, 0, 4) &&
            Range(board.Yards, 4, 0, 15) && board.Daimyo is >= 1 and <= 9, "无效的板块配置。");
        Check(Range(board.Gardens, 6, 1, 10) && board.Gardens.Distinct().Count() == 6 &&
            !board.Gardens.Where((card, slot) => (card > 5) != (slot % 2 == 1)).Any(),
            "每色桥须有一张岩石花园和一张植物花园，花园牌不可重复。");

        state.order = [board.First, 1 - board.First];
        // The next round's first player may change while the current gardener is settling.
        if (state.phase != Phase.RoundEnd || edits.Stage != null)
            state.active = state.phase == Phase.Draft ? state.order[1 - state.draftIndex] : state.order[state.turn % 2];
        state.rooms = board.Rooms;
        state.roomColors = board.RoomColors;
        state.gardens = board.Gardens;
        state.yards = board.Yards;
        state.well = board.Well;
        state.daimyo = board.Daimyo;
        ApplyDice(state, board, preview != null);
        if (state.phase == Phase.Draft || edits.Stage != null)
        {
            Check(Range(board.DraftResources, 3, 0, 9) &&
                board.DraftActions?.Length == 3 && board.DraftActions.Select((card, slot) =>
                    card is >= 301 and <= 303 || (card == 0 && board.DraftResources[slot] == 0)).All(valid => valid) &&
                (state.phase != Phase.Draft || state.draftResources.Select((card, slot) =>
                    (card == 0) == (board.DraftResources[slot] == 0)).All(same => same)),
                "无效的起始组合。");
            state.draftResources = board.DraftResources;
            state.draftActions = board.DraftActions;
        }

        var pendingGardeners = PendingGardeners(state);
        for (int seat = 0; seat < 2; seat++)
        {
            var edit = edits.Players[seat];
            var player = state.players[seat];
            Check(edit != null && Range(edit.Resources, 7, 0, 999999) &&
                Range(edit.Courtiers, 5, -1, 6) && Range(edit.Gardeners, 5, -1, 5) &&
                Range(edit.Warriors, 5, -1, 2), "无效的玩家资源或棋子位置。");
            for (int piece = 0; piece < player.gardeners.Length; piece++)
                if (pendingGardeners.Contains(seat * 5 + piece))
                    Check(edit.Gardeners[piece] == player.gardeners[piece], "请先结算这名园丁的轮末收益，再更改其位置。");
            player.resources = edit.Resources;
            player.courtiers = edit.Courtiers;
            player.gardeners = edit.Gardeners;
            player.warriors = edit.Warriors;
            player.influenceStamp = seat == edits.HeronLeader ? state.stamp : state.stamp - 1;
            if (state.phase == Phase.Draft) continue;
            Check(Actions.Contains(edit.ActionCard) && edit.StartingResource is >= 1 and <= 9 &&
                  edit.LanternCards != null && edit.LanternCards.Length <= Actions.Length + 2 &&
                  edit.LanternCards.All(Actions.Contains), "无效的个人行动牌、起始资源牌或灯笼牌。");
            player.actionCard = edit.ActionCard;
            player.startingResource = edit.StartingResource;
            player.lanternCards = edit.LanternCards.ToList();
            player.lantern = Catalog.StartingLantern(player.startingResource);
            player.lantern.AddRange(player.lanternCards.Select(id => Catalog.Cards[id].back.Copy()));
        }

        var visible = state.rooms.Concat(state.players.SelectMany(p => p.lanternCards.Append(p.actionCard)));
        Check(visible.Where(card => card is >= 101 and < 300).GroupBy(card => card).All(g => g.Count() == 1),
            "同一张城堡牌只能出现在一个房间、个人行动牌或灯笼中。");
        var setupCards = state.players.Select(p => p.startingResource)
            .Concat(state.phase == Phase.Draft ? state.draftResources : []).Where(id => id != 0).ToArray();
        Check(setupCards.Distinct().Count() == setupCards.Length, "起始资源牌不可重复。");
        ApplyFavors(state, board.Favors);

        RebuildDecks(state);
        state.last = "";
        var result = Open(state, rules.SimplifiesCourtierActions, rules.CollapsesEquivalentCourtierChoices, stopAtChance: true);
        if (preview != null) PreviewStage(result, preview);
        if ((preview ?? edits.Stage)?.RoundEnd == true) result.BeginGardenSettlement();
        return result;
    }

    static void ApplyDice(State state, BoardEdit board, bool adjustingStage)
    {
        var existing = state.bridge.Concat(state.spaces.SelectMany(space => space.dice)).ToDictionary(die => die.id);
        Check(board.Dice?.Length == 9 &&
            board.Dice.All(die => die != null && existing.TryGetValue(die.Id, out var original) && die.Color == original.color &&
                die.Value is >= 1 and <= 6 && die.Space is >= -1 and < 14) &&
            board.Dice.Select(die => die.Id).Distinct().Count() == 9, "无效的骰子配置。");
        Check(adjustingStage || board.Dice.Count(die => die.Space >= 0) == state.turn,
            $"当前阶段应有 {state.turn} 颗骰子已经放置。");
        Check((board.RightBridgeMask & ~7) == 0, "无效的桥骰端点。");

        state.bridge.Clear();
        foreach (var space in state.spaces) space.dice.Clear();
        foreach (var edit in board.Dice)
        {
            var die = existing[edit.Id];
            die.value = edit.Value;
            if (edit.Space == -1) state.bridge.Add(die);
            else
            {
                var space = state.spaces[edit.Space];
                Check(space.id == 7 || space.dice.Count == 0, "除水井外，双人局的每个放置区只能有一颗骰子。");
                Check(space.owner < 0 || (space.id - 8) % 3 == die.color, "领地骰子必须与领地同色。");
                space.dice.Add(die);
            }
        }
        state.rightBridgeMask = board.RightBridgeMask;
    }

    static void ApplyFavors(State state, int[] favors)
    {
        var courtiers = state.DaimyoCourtiers().ToArray();
        Check(Range(favors, 3, -1, 9) && favors.All(id => id == -1 || courtiers.Contains(id)) &&
            favors.Where(id => id >= 0).Distinct().Count() == favors.Count(id => id >= 0),
            "每项大名恩惠只能分配给一名不同的大名房间家臣。");
        state.daimyoArrivals = courtiers.ToList();
        state.favorOwners = favors.Select(id => id < 0 ? -1 : id / 5).ToArray();
        state.favorPieces = favors.Select(id => id < 0 ? -1 : id % 5).ToArray();
    }

    static void RebuildDecks(State state)
    {
        var stewardOrder = state.stewardDeck.ToArray();
        var diplomatOrder = state.diplomatDeck.ToArray();
        Rules.ReconstructPublicCardPools(state);
        KeepDeckOrder(state.stewardDeck, stewardOrder);
        KeepDeckOrder(state.diplomatDeck, diplomatOrder);
    }

    static void KeepDeckOrder(List<int> deck, int[] previous)
    {
        var ordered = previous.Intersect(deck).Concat(deck.Except(previous)).ToArray();
        deck.Clear();
        deck.AddRange(ordered);
    }

    static bool Range(int[] values, int length, int min, int max) =>
        values?.Length == length && values.All(value => value >= min && value <= max);

    static bool Editable(State s) => s.phase == Phase.RoundEnd ||
        (s.phase == Phase.Playing || s.phase == Phase.Draft) && !s.placed && s.tasks.Count == 0;

    static int[] PendingGardeners(State state)
    {
        if (state.phase != Phase.RoundEnd) return [];
        var pending = new List<int>(state.roundGardeners);
        foreach (var task in state.tasks.Where(task => task.kind == "round-gardens"))
            foreach (var reward in task.children)
            {
                int piece = Array.IndexOf(state.players[state.active].gardeners, reward.arg);
                if (piece >= 0) pending.Add(state.active * 5 + piece);
            }
        return pending.ToArray();
    }

    static bool FirstEditable(State s) => s.phase != Phase.Draft || s.draftIndex == 0;

    public static int Hand(State s) => s.phase == Phase.Draft ? 0 : (s.round - 1) * 6 + Math.Min(6, s.turn + 1);

    static void Check(bool valid, string message)
    {
        if (!valid) throw new ArgumentException(message);
    }
}

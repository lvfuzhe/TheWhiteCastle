using System.Text.Json;

namespace WhiteCastle.Web;

static partial class BgaPosition
{
    static readonly string[] Rooms = ["main-board-steward-1", "main-board-steward-2", "main-board-steward-3",
        "main-board-diplomat-1", "main-board-diplomat-2"];
    static readonly string[] Colors = ["red", "black", "white"];
    // The BGA board numbers tile slots by placement order. The rules group them by room and yard.
    static readonly int[] RoomTiles = [-3, 3, 8, -2, 4, 9, -1, 5, 10, 1, 6, 2, 7];
    static readonly int[] YardTiles = [4, 3, 1, 2];
    static readonly string[] Resources = ["food", "iron", "pearl", "coin", "seal"];
    const string UnsupportedAction = "当前 BGA 行动暂时无法还原。可在开局选牌、放骰前、回合确认或轮末园丁结算时导入。";

    public static void CheckStage(int stage)
    {
        Check(stage is 15 or 20 or 50 or 81 or 82 or 89, UnsupportedAction);
    }

    public static Rules Read(JsonElement data, JsonElement history, int seed)
    {
        Check(!data.TryGetProperty("matcha", out var matcha) ||
            matcha.ValueKind is JsonValueKind.Null or JsonValueKind.False, "仅支持姬路城基础版。");
        var seats = data.GetProperty("players").EnumerateObject().Select(entry => entry.Value)
            .OrderBy(player => player.Number("playerNo")).ToArray();
        Check(seats.Length == 2 && !data.TryGetProperty("rival", out _), "仅支持姬路城双人局。");
        var ids = seats.Select(player => player.String("id")).ToArray();
        int Seat(JsonElement row, string key = "playerId") => Find(ids, row.String(key));

        var state = Rules.NewGame(2, seed, seats.Select(player => player.String("name")).ToArray()).State;
        var boardState = data.GetProperty("gamestate");
        int stage = boardState.Number("id");
        CheckStage(stage);
        state.active = Seat(boardState, "active_player");
        state.order = Rows(data, "herons").OrderBy(heron => heron.Number("locationArg")).Select(heron => Seat(heron)).ToArray();
        Check(state.order.Length == 2 && state.order[0] != state.order[1], "BGA 的行动顺序无效。");
        state.round = data.Number("roundNumber");
        Check(state.round is >= 1 and <= 3, "BGA 的轮次无效。");
        Rules.PrepareDice(state, 3 - state.round);

        var tiles = Rows(data, "dieTiles").ToDictionary(tile => tile.Number("locationArg"));
        state.roomColors = RoomTiles.Select(slot => Color(tiles[slot])).ToArray();
        state.well = new[] { 11, 12 }.Select(slot =>
            Find(new[] { "coin", "resource", "food", "pearl", "iron" }, tiles[slot].String("back"))).ToArray();
        var yards = Rows(data, "trainingYards");
        var yardTiles = yards.SelectMany(yard => Rows(yard, "yardTiles")).ToDictionary(tile => tile.Number("locationArg"));
        state.yards = YardTiles.Select(slot => yardTiles[slot].Number("typeArg") - 1 +
            (yardTiles[slot].String("side") == "back" ? 8 : 0)).ToArray();
        var castle = Rows(data, "castleRooms");
        state.rooms = new int[5];
        var roomCards = Rows(data, "stewardCards").Concat(Rows(data, "diplomatCards")).ToArray();
        foreach (var card in roomCards)
        {
            int offset = card.String("type") == "steward" ? 0 : 3;
            int slot = offset + card.Number("locationArg") - 1;
            Check(slot >= offset && slot < (offset == 0 ? 3 : 5) && state.rooms[slot] == 0, "BGA 的房间卡牌位置无效。");
            state.rooms[slot] = ActionCard(card);
        }
        var gardens = Rows(data, "gardenCards").ToDictionary(card => 2 * Find(Colors, card.String("locationArg")) +
            Find(new[] { "plant", "rock" }, card.String("type")));
        state.gardens = Enumerable.Range(0, 6).Select(slot => gardens[slot].Number("typeArg")).ToArray();
        var daimyo = data.GetProperty("daimyoCard");
        state.daimyo = daimyo.Number("typeArg");
        var favors = Rows(daimyo, "courtiers");

        var influence = Rows(data, "influenceMarkers").OrderBy(marker => marker.Number("locationArg")).ToArray();
        Check(influence.Length == 2 && Seat(influence[0]) != Seat(influence[1]), "BGA 的影响力标记不完整。");
        for (int i = 0; i < influence.Length; i++)
        {
            var marker = influence[i];
            var player = state.players[Seat(marker)];
            player.resources[(int)Resource.Influence] = int.Parse(marker.String("location")["influence-".Length..]);
            player.influenceStamp = i + 1;
        }
        if (influence[0].Number("locationArg") == influence[1].Number("locationArg"))
        {
            int first = state.order[0];
            state.players[first].influenceStamp = 2;
            state.players[1 - first].influenceStamp = 1;
        }

        for (int seat = 0; seat < 2; seat++)
        {
            var source = seats[seat];
            var player = state.players[seat];
            var extra = source.GetProperty("extra");
            for (int i = 0; i < Resources.Length; i++)
                player.resources[i] = extra.Number(Resources[i]);
            player.resources[(int)Resource.Point] = source.Number("score");
            var action = source.GetProperty("actionCard");
            if (action.ValueKind == JsonValueKind.Object) player.actionCard = ActionCard(action);
            foreach (var card in Rows(source, "lanternCards").OrderBy(card => card.Number("locationArg")))
            {
                string type = card.String("type");
                // StartingLantern already includes the decree granted by the resource card.
                if (type == "decree") continue;
                if (type == "starting-resources")
                {
                    player.startingResource = card.Number("typeArg");
                    player.lantern.AddRange(Catalog.StartingLantern(player.startingResource));
                }
                else
                {
                    int id = ActionCard(card);
                    player.lanternCards.Add(id);
                    player.lantern.Add(Catalog.Cards[id].back.Copy());
                }
            }

            var courtiers = castle.SelectMany(room => Rows(room, "courtiers").Select(piece =>
                (Piece: piece, Slot: CastleSlot(room.String("id")))))
                .Concat(favors.Select(piece => (Piece: piece, Slot: 6)));
            var courtierSlots = Members(player.courtiers, "courtiers", courtiers);
            Members(player.gardeners, "gardeners", gardens.SelectMany(garden => Rows(garden.Value, "gardeners")
                .Select(piece => (Piece: piece, Slot: garden.Key))));
            Members(player.warriors, "warriors", yards.SelectMany(yard => Rows(yard, "warriors").Select(piece =>
                (Piece: piece, Slot: 3 - yard.Number("id")))));
            foreach (var favor in favors.Where(piece => Seat(piece) == seat))
            {
                int slot = favor.Number("locationArg") - 1;
                Check(slot is >= 0 and < 3 && state.favorOwners[slot] < 0, "BGA 的大名恩惠位置无效。");
                state.favorOwners[slot] = seat;
                state.favorPieces[slot] = courtierSlots[favor.Number("id")];
            }

            Dictionary<int, int> Members(int[] target, string family, IEnumerable<(JsonElement Piece, int Slot)> deployed)
            {
                var pieces = deployed.Where(item => Seat(item.Piece) == seat)
                    .Concat(Rows(source, family).Select(piece => (Piece: piece, Slot: -1)))
                    .OrderBy(item => item.Piece.Number("id")).ToArray();
                Check(pieces.Length == target.Length, "BGA 的棋子数量与基础版双人规则不符。");
                var slots = new Dictionary<int, int>();
                for (int i = 0; i < pieces.Length; i++)
                {
                    slots.Add(pieces[i].Piece.Number("id"), i);
                    target[i] = pieces[i].Slot;
                }
                return slots;
            }
        }
        state.daimyoArrivals = state.DaimyoCourtiers().ToList();

        state.bridge.Clear();
        foreach (var space in state.spaces) space.dice.Clear();
        var bridge = Rows(data, "bridgeDice");
        foreach (var color in bridge.GroupBy(Color))
        {
            if (color.Count() == 1 && color.First().String("locationArg") == "right")
                state.rightBridgeMask |= 1 << color.Key;
            // The rules break ties by ID. Assign bridge IDs in physical left-to-right order.
            foreach (var die in color.OrderBy(die => Find(new[] { "left", "center", "right" }, die.String("locationArg"))))
                state.bridge.Add(new Die { id = state.bridge.Count, color = color.Key, value = die.Number("side") });
        }
        var placed = Rows(data, "actionSpaceDice");
        int nextId = state.bridge.Count;
        foreach (var die in placed.OrderBy(die => die.Number("locationArg")))
        {
            int space = DiceSpace(die.String("location"), ids);
            int color = Color(die);
            Check(space == 7 || state.spaces[space].dice.Count == 0, "BGA 的骰子落点与双人规则不符。");
            Check(space < 8 || (space - 8) % 3 == color, "BGA 的领地骰子颜色无效。");
            state.spaces[space].dice.Add(new Die { id = nextId++, color = color, value = die.Number("side") });
        }
        state.nextDie = nextId;
        state.turn = placed.Length;
        var events = stage is 15 or 20 ? [] : ReadHistory(data, history);
        int turnStart = Array.FindLastIndex(events, entry => IsState(entry, 20));
        if (stage == 15 || stage != 20 && turnStart < 0 && events.Any(entry => IsState(entry, 15)))
            ReadDraft(state, data, boardState, events);
        else
        {
            Check(state.players.All(player => player.actionCard != 0 && player.startingResource is >= 1 and <= 9),
                "BGA 未提供完整的个人行动牌或起始资源牌。");
            state.phase = Phase.Playing;
            state.draftIndex = state.players.Length;
            if (stage == 20)
                Check(state.turn < 6 && state.active == state.order[state.turn % 2], "BGA 的放骰手数与行动顺序不符。");
            else
            {
                var activeCard = seats[state.active].GetProperty("actionCard");
                var actionCards = roomCards.Append(activeCard).Where(card => card.ValueKind == JsonValueKind.Object)
                    .GroupBy(card => card.Number("id")).ToDictionary(cards => cards.Key, cards => ActionCard(cards.First()));
                ReadPending(state, boardState, events, turnStart, ids[state.active], actionCards);
            }
        }
        Rules.ReconstructPublicCardPools(state);
        Check(state.stewardDeck.Count == data.Number("stewardCardsDeckCount") &&
              state.diplomatDeck.Count == data.Number("diplomatCardsDeckCount"), "BGA 的牌库组成与本地双人规则不符。");
        state.last = "";
        return PositionEditor.Open(state);
    }

    static JsonElement[] ReadHistory(JsonElement data, JsonElement history)
    {
        int through = data.GetProperty("notifications").Number("last_packet_id");
        var packets = history.EnumerateArray().Where(packet => packet.Number("packet_id") <= through)
            .OrderBy(packet => packet.Number("packet_id")).ToArray();
        Check(packets.Length > 0 && packets[^1].Number("packet_id") == through, "BGA 行动记录不完整，请重试。");
        var events = new List<JsonElement>();
        foreach (var packet in packets)
        {
            var entries = Rows(packet, "data");
            // One BGA move can serialize the previous active state again before
            // reporting its final decision. Only that final menu is actionable.
            int lastDecision = Array.FindLastIndex(entries, IsDecision);
            for (int i = 0; i < entries.Length; i++)
                if (i == lastDecision || !IsDecision(entries[i]))
                    events.Add(entries[i]);
        }
        return events.ToArray();
    }

    static void ReadDraft(State state, JsonElement data, JsonElement boardState, JsonElement[] events)
    {
        state.phase = Phase.Draft;
        state.placed = boardState.Number("id") != 15;
        state.draftIndex = state.active == state.order[1] ? 0 : 1;
        int picked = state.draftIndex + (state.placed ? 1 : 0);
        Check(state.round == 1 && state.turn == 0 && picked == state.players.Count(player =>
            player.startingResource is >= 1 and <= 9 && player.actionCard != 0), "BGA 的选牌顺序与已选卡牌不符。");
        // The BGA client pairs cards with the same draft slot, regardless of their array order.
        var resourceCards = Rows(data, "startingResourceCards").OrderBy(card => card.Number("locationArg")).ToArray();
        var actionCards = Rows(data, "startingActionCards").OrderBy(card => card.Number("locationArg")).ToArray();
        var slots = resourceCards.Select(card => card.Number("locationArg")).ToArray();
        var resources = resourceCards.Select(card => card.Number("typeArg")).ToArray();
        var actions = actionCards.Select(ActionCard).ToArray();
        Check(resources.Length == 3 - picked && actions.Length == resources.Length &&
            slots.Distinct().Count() == slots.Length && slots.SequenceEqual(actionCards.Select(card => card.Number("locationArg"))) &&
            resources.All(card => card is >= 1 and <= 9) && actions.All(card => card is >= 301 and <= 303),
            "BGA 的起始组合数据不完整。");
        Array.Resize(ref resources, 3);
        Array.Resize(ref actions, 3);
        state.draftResources = resources;
        state.draftActions = actions;
        if (!state.placed) return;
        var decision = UnderlyingDecision(boardState, events);
        if (decision.Number("id") == 89) return;
        var actionsLeft = Decisions(decision);
        Check(actionsLeft.Length == 1, UnsupportedAction);
        var action = actionsLeft[0];
        Check(action.ValueKind == JsonValueKind.Object && action.String("type") == "GainResourceAction" &&
            action.String("resourceType") == "resource", UnsupportedAction);
        state.tasks.Add(Catalog.Gain(Resource.Any, action.Number("qty")));
    }

    static void ReadPending(State state, JsonElement boardState, JsonElement[] events, int turnStart, string player,
        Dictionary<int, int> actionCards)
    {
        int gardensStart = Array.FindLastIndex(events, entry => IsState(entry, 91));
        if (gardensStart > turnStart && state.turn == 6 && state.round < 3)
        {
            Check(events[gardensStart].GetProperty("args").String("active_player") == player,
                "BGA 的轮末园丁行动记录不完整。");
            ReadRoundEnd(state, boardState, events[(gardensStart + 1)..], player, actionCards);
        }
        else
        {
            Check(boardState.Number("id") == 89 && state.turn > 0 && turnStart >= 0 &&
                state.order[(state.turn - 1) % 2] == state.active,
                UnsupportedAction);
            Check(events.Skip(turnStart).Any(entry => IsState(entry, 30)), UnsupportedAction);
            state.turn--;
            state.placed = true;
        }
    }

    static bool EligibleGarden(State state, int id) =>
        state.players[id / 5].gardeners[id % 5] is var garden && garden >= 0 &&
        state.bridge.Any(die => die.color == garden / 2);

    static string GardenKey(int card)
    {
        var effect = Catalog.Garden(card);
        return effect.kind switch
        {
            "pay" => effect.children[0].kind + ":" + effect.amount,
            "gain" => (effect.arg switch
            {
                (int)Resource.Any => "resource:",
                (int)Resource.Coin => "coin:",
                (int)Resource.Seal => "seal:",
                _ => "unknown:"
            }) + effect.amount,
            _ => effect.kind + ":0"
        };
    }

    static string ActionKey(JsonElement action)
    {
        int cost = action.TryGetProperty("coinCost", out var coin) ? int.Parse(coin.ToString()) : 0;
        return action.String("type") switch
        {
            "GainActionsAction" => (action.String("actionType") switch
            {
                "action-light-background" => "tile-light:",
                "action-any-die-tile" => "tile-any:",
                _ => "unknown:"
            }) + cost,
            "AssignGardenerAction" => "gardener:" + cost,
            "StartCourtierActions" => "courtier:" + cost,
            "AssignWarriorAction" => "warrior:" + cost,
            "GainPersonalDomainRewardAction" => "domain:" + cost,
            "GainResourceAction" when action.String("resourceType") == "resource" => "resource:" + action.Number("qty"),
            "GainCoinAction" => "coin:" + action.Number("qty"),
            "GainSealAction" => "seal:" + action.Number("qty"),
            "GainWellRewardsAction" => "well:0",
            _ => "unknown"
        };
    }

    static bool IsState(JsonElement entry, int id) => entry.String("type") == "gameStateChange" &&
        entry.GetProperty("args").TryGetProperty("id", out var value) && value.ToString() == id.ToString();

    static int ActionCard(JsonElement card)
    {
        int id = card.Number("typeArg") + (card.String("type") switch
        {
            "steward" => 100, "diplomat" => 200, "starting-action" => 300,
            _ => throw new InvalidOperationException("BGA 盘面包含本地规则未支持的卡牌。")
        });
        Check(Catalog.Cards.ContainsKey(id), "BGA 盘面包含本地规则未支持的卡牌。");
        return id;
    }

    static int CastleSlot(string room) => room switch
    {
        "main-board-gate" => 0, "main-board-daimyo" => 6, _ => 1 + Find(Rooms, room)
    };

    static int DiceSpace(string location, string[] players)
    {
        const string main = "action-space-main-board-";
        if (location.StartsWith(main, StringComparison.Ordinal))
            return location switch
            {
                "action-space-main-board-outside-the-walls-1" => 5,
                "action-space-main-board-outside-the-walls-2" => 6,
                "action-space-main-board-well" => 7,
                _ => Find(Rooms, location["action-space-".Length..])
            };
        for (int seat = 0; seat < players.Length; seat++)
        {
            string prefix = "action-space-player-" + players[seat] + "-";
            if (location.StartsWith(prefix, StringComparison.Ordinal))
            {
                int column = int.Parse(location[prefix.Length..]);
                if (column is >= 1 and <= 3) return 8 + 3 * seat + column - 1;
            }
        }
        throw new InvalidOperationException("BGA 盘面包含未知骰子落点。");
    }

    static int Color(JsonElement row) => Find(Colors, row.String("type"));
    static JsonElement[] Rows(JsonElement row, string name) => row.GetProperty(name).EnumerateArray().ToArray();
    static int Find(string[] values, string value)
    {
        int index = Array.IndexOf(values, value);
        Check(index >= 0, "BGA 盘面包含无法识别的位置或颜色。");
        return index;
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

using System.Text.Json;

namespace WhiteCastle.Web;

static partial class BgaPosition
{
    sealed class ActionFrame(string stack)
    {
        public string Stack { get; } = stack;
        public JsonElement[] Actions { get; set; } = [];
        public int Selected { get; set; } = -1;
        public ActionFrame Copy() => new(Stack) { Actions = Actions, Selected = Selected };
    }

    static void ReadRoundEnd(State state, JsonElement boardState, JsonElement[] events, string player,
        Dictionary<int, int> actionCards)
    {
        state.phase = Phase.RoundEnd;
        state.placed = true;
        if (state.order[0] == state.active)
            state.roundGardeners.AddRange(Enumerable.Range(state.order[1] * 5, 5).Where(id => EligibleGarden(state, id)));

        var decision = UnderlyingDecision(boardState, events);
        if (decision.Number("id") == 89) return;

        // BGA publishes the active menu or the chosen action. A nested menu hides
        // the other actions in its parent, which remain pending after it resolves.
        var frames = new List<ActionFrame>();
        var observations = new List<(int Stage, JsonElement[] Actions, bool Undo)>();
        bool undo = false;
        foreach (var entry in events)
        {
            var args = entry.GetProperty("args");
            if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("isUndo", out var isUndo) &&
                isUndo.ValueKind == JsonValueKind.True) undo = true;
            if ((!IsState(entry, 81) && !IsState(entry, 82)) || args.String("active_player") != player) continue;
            var actions = Decisions(args);
            if (actions.Length == 0) continue;
            observations.Add((args.Number("id"), actions, undo));
            undo = false;
        }
        var activeActions = Decisions(decision);
        Check(activeActions.Length > 0, UnsupportedAction);
        observations.Add((decision.Number("id"), activeActions, undo));
        string firstStack = observations[0].Actions[0].String("stackId");
        int start = decision.Number("id") == 81 && activeActions[0].String("stackId") == firstStack
            ? observations.Count - 1 : 0;
        var previousFrames = new Dictionary<string, ActionFrame[]>();
        foreach (var observation in observations.Skip(start))
        {
            var actions = observation.Actions;
            string stack = actions[0].String("stackId");
            Check(actions.All(action => action.String("stackId") == stack), UnsupportedAction);
            if (observation.Undo && previousFrames.TryGetValue(stack, out var restored))
            {
                frames.Clear();
                frames.AddRange(restored.Select(frame => frame.Copy()));
            }
            int existing = frames.FindIndex(frame => frame.Stack == stack);
            if (existing >= 0) frames.RemoveRange(existing + 1, frames.Count - existing - 1);
            else
            {
                if (frames.Count > 0)
                {
                    var previous = frames[^1];
                    int consumed = previous.Selected;
                    if (consumed < 0)
                    {
                        var parents = previous.Actions.Where(parent => actions.Any(child => Opens(parent, child))).ToArray();
                        if (parents.Length == 1) consumed = parents[0].Number("id");
                    }
                    // Some leaf groups finish by going straight to the next group.
                    // Those transitions have no parent action to preserve.
                    if (consumed < 0 && previous.Actions.Length == 1)
                        consumed = previous.Actions[0].Number("id");
                    Check(consumed >= 0, UnsupportedAction);
                    previous.Actions = previous.Actions.Where(action => action.Number("id") != consumed).ToArray();
                    previous.Selected = -1;
                }
                frames.Add(new ActionFrame(stack));
            }

            var current = frames[^1];
            if (observation.Stage == 82)
            {
                int selected = actions[0].Number("id");
                current.Actions = actions.Concat(current.Actions.Where(action =>
                    action.Number("id") != selected && action.Number("id") != current.Selected)).ToArray();
                current.Selected = selected;
            }
            else
            {
                current.Actions = actions;
                current.Selected = -1;
            }
            previousFrames[stack] = frames.Select(frame => frame.Copy()).ToArray();
        }
        var next = frames[^1];
        if (next.Selected >= 0)
            state.tasks.Add(ReadEffect(state, next.Actions.Single(action => action.Number("id") == next.Selected), actionCards));

        var gardens = Enumerable.Range(0, 5).Select(piece => state.players[state.active].gardeners[piece])
            .Where(garden => garden >= 0 && state.bridge.Any(die => die.color == garden / 2))
            .ToHashSet();
        for (int index = frames.Count - 1; index >= 0; index--)
        {
            var actions = frames[index].Actions.Where(action => action.Number("id") != frames[index].Selected).ToArray();
            if (actions.Length == 0) continue;
            if (index == 0 && actions.All(action => gardens.Any(garden =>
                    GardenKey(state.gardens[garden]) == ActionKey(action))))
            {
                var pending = new List<Effect>();
                foreach (var action in actions)
                {
                    int garden = gardens.First(garden => GardenKey(state.gardens[garden]) == ActionKey(action));
                    gardens.Remove(garden);
                    pending.Add(new Effect("garden-repeat", 1, garden));
                }
                state.tasks.Add(new Effect("round-gardens", 1, 0, pending.ToArray()));
            }
            else if (actions.All(action => ActionType(action) is "RequestAudienceCourtierAction" or "SocialClimbingCourtierAction"))
            {
                bool audience = actions.Any(action => ActionType(action) == "RequestAudienceCourtierAction");
                bool climb = actions.Any(action => ActionType(action) == "SocialClimbingCourtierAction");
                state.tasks.Add(Catalog.Do(audience && climb ? "courtier" : audience ? "audience" : "climb"));
            }
            else if (actions.Length == 1)
                state.tasks.Add(ReadEffect(state, actions[0], actionCards));
            else
                state.tasks.Add(new Effect("order", 1, 0, actions.Select(action => ReadEffect(state, action, actionCards)).ToArray()));
        }

        for (int room = 0; room < state.rooms.Length; room++)
        {
            if (state.rooms[room] != 0 || state.tasks.Any(task => task.kind == "reveal-room" && task.arg == room)) continue;
            int nextGroup = state.tasks.FindIndex(task => task.kind is "round-gardens" or "courtier" or "audience" or "climb");
            state.tasks.Insert(nextGroup < 0 ? state.tasks.Count : nextGroup, new Effect("reveal-room", 1, room));
        }
    }

    static JsonElement UnderlyingDecision(JsonElement state, JsonElement[] events)
    {
        if (state.Number("id") != 50) return state;
        string player = state.String("active_player");
        var previous = events.LastOrDefault(entry => IsDecision(entry) && !IsState(entry, 50) &&
            entry.GetProperty("args").String("active_player") == player);
        Check(previous.ValueKind == JsonValueKind.Object, UnsupportedAction);
        return previous.GetProperty("args");
    }

    static bool IsDecision(JsonElement entry) => IsState(entry, 50) || IsState(entry, 81) || IsState(entry, 82) || IsState(entry, 89);

    static JsonElement[] Decisions(JsonElement state) => state.Number("id") switch
    {
        81 => Rows(state.GetProperty("args"), "actions"),
        82 => [state.GetProperty("args").GetProperty("action")],
        _ => []
    };

    static string ActionType(JsonElement action) => action.String("type");

    static bool Opens(JsonElement parent, JsonElement child) => (ActionType(parent), ActionType(child)) switch
    {
        ("StartCourtierActions", "RequestAudienceCourtierAction" or "SocialClimbingCourtierAction") => true,
        ("AssignGardenerAction", "AssignGardenerPerformAction") => true,
        ("AssignWarriorAction", "AssignWarriorPerformAction") => true,
        ("GainPersonalDomainRewardAction", "GainPersonalDomainRewardPerformAction") => true,
        ("GainActionsAction", "GainActionsPerformAction") =>
            parent.String("actionType") == child.String("actionType"),
        ("GainWellRewardsAction", "GainResourceAction" or "GainSealAction") => true,
        ("SocialClimbingCourtierAction", "GainActionsAction" or "PlaceCourtierOnDaimyoCardAction" or "RefillMainBoardCardAction") => true,
        _ => false
    };

    static Effect ReadEffect(State state, JsonElement action, Dictionary<int, int> actionCards)
    {
        string type = ActionType(action);
        var args = action.GetProperty("actionArgs");
        var effect = type switch
        {
            "GainResourceAction" => Catalog.Gain(action.String("resourceType") switch
            {
                "food" => Resource.Food, "iron" => Resource.Iron, "pearl" => Resource.Pearl, "resource" => Resource.Any,
                _ => throw new InvalidOperationException(UnsupportedAction)
            }, action.Number("qty")),
            "GainSealAction" => Catalog.Gain(Resource.Seal, action.Number("qty")),
            "GainCoinAction" => Catalog.Gain(Resource.Coin, action.Number("qty")),
            "GainWellRewardsAction" => Catalog.Do("well"),
            "MovePassageOfTimeAction" => new Effect("influence", action.GetProperty("descriptionArgs").Number("numberOfSteps")),
            "StartCourtierActions" => Catalog.Do("courtier"),
            "RequestAudienceCourtierAction" => Catalog.Do("audience"),
            "SocialClimbingCourtierAction" => Catalog.Do("climb"),
            "AssignGardenerAction" or "AssignGardenerPerformAction" => Catalog.Do("gardener"),
            "AssignWarriorAction" or "AssignWarriorPerformAction" => Catalog.Do("warrior"),
            "GainPersonalDomainRewardAction" or "GainPersonalDomainRewardPerformAction" => Catalog.Do("domain"),
            "GainActionsAction" or "GainActionsPerformAction" => CardEffect(action, args, actionCards),
            "PlaceCourtierOnDaimyoCardAction" => Catalog.Do("favor"),
            "RefillMainBoardCardAction" => new Effect("reveal-room", 1,
                Find(Rooms, action.String("mainCardLocation") + "-" + action.Number("mainCardLocationArg"))),
            _ => throw new InvalidOperationException(UnsupportedAction)
        };
        if (type == "GainPersonalDomainRewardPerformAction")
        {
            var columns = args.GetProperty("actionSpaceIds").EnumerateArray()
                .Select(slot => int.Parse(slot.GetString().Split('-')[^1]) - 1);
            state.domainBonusMask = State.AllDomainBonusColumns & ~columns.Aggregate(0, (mask, column) => mask | (1 << column));
        }
        if (action.TryGetProperty("coinCost", out var coin) && coin.GetInt32() > 0)
            return Catalog.Pay(Resource.Coin, coin.GetInt32(), effect);
        if (action.TryGetProperty("sealCost", out var seal) && seal.GetInt32() > 0)
            return Catalog.Pay(Resource.Seal, seal.GetInt32(), effect);
        return effect;
    }

    static Effect CardEffect(JsonElement action, JsonElement args, Dictionary<int, int> actionCards)
    {
        string kind = action.String("actionType");
        return kind switch
        {
            "action-any-die-tile" => Catalog.Do("tile-any"),
            "action-light-background" => Catalog.Do("tile-light"),
            "action-red-die-tile" => Catalog.Do("tile-red"),
            "action-black-die-tile" => Catalog.Do("tile-black"),
            "action-white-die-tile" => Catalog.Do("tile-white"),
            "" => new Effect("light", 1, args.ValueKind == JsonValueKind.Object && args.TryGetProperty("mainCard", out var card)
                ? ActionCard(card) : actionCards[action.Number("mainCardId")]),
            _ => throw new InvalidOperationException(UnsupportedAction)
        };
    }
}

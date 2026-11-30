using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static partial class BgaPlacementTraining
{
    const int Features = CastlePlacementPolicy.FeatureCount;
    const double L2 = .04;
    const double Strength = .75;
    sealed record Candidate(int Die, string Space, double[] Features);
    sealed record Decision(string Table, string Packet, string Uid, string Player, int Round,
        Candidate[] Legal, int Chosen);
    sealed record Preference(string Table, string Uid, int DieA, string SpaceA, int DieB, string SpaceB, string Result);
    sealed record TrainingExample(Candidate[] Choices, int Chosen, int Tied = -1);
    sealed record Table(string Id, Decision[] Decisions, string Skipped, string[] Seats = null);
    sealed record Metrics(int Positions, double LogLoss, double Top1, double Top3);
    sealed record HoldoutMetrics(Metrics Model, Metrics CoinBaseline, Metrics UniformBaseline);
    sealed record ScoredCandidate(int Die, string Space, double Score);
    sealed record RankedDecision(string Table, string Packet, string Uid, string Player, int Round, string Split,
        string Chosen, int ChosenDie, ScoredCandidate[] Candidates);
    sealed record SkippedTable(string Id, string Reason);
    sealed record PlayerHoldout(string Player, string[] Tables);
    sealed record FrozenSplit(int Version, string[] TrainingPlayers, string[] TrainingTables,
        string[] HoldoutTables, PlayerHoldout PlayerHoldout);
    sealed record BaselineTraining(int Version, string[] Players, double Regularization, string[] TrainingTables);
    sealed record ModelComparison(Metrics SinglePlayer, Metrics Multiplayer);
    sealed record FrozenComparison(string BaselinePlayer, string[] BaselineTrainingTables, string HeldOutPlayer,
        string[] PlayerHoldoutTables, ModelComparison TableHoldout, ModelComparison PlayerHoldout);
    sealed record Report(int Version, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Seed,
        string[] Players, double Regularization, string[] TrainingTables,
        string[] HoldoutTables, int TrainingPositions, int TrainingPreferences, int ExcludedUncertain,
        SkippedTable[] Skipped, HoldoutMetrics Holdout, RankedDecision[] Decisions,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FrozenComparison Comparison);
    sealed record PlayerInventory(string Player, int IndexedTables, int UsableTables, int Placements);
    sealed record TableInventory(string Id, string ReplayUrl, string[] Players,
        Dictionary<string,int> Placements, string Skipped);
    sealed record ReplayInventory(int Version, bool IndexComplete, string[] Sources, int IndexedTables,
        int UsableTables, int Placements, PlayerInventory[] Players, TableInventory[] Tables);

    public static void Inventory(Arguments args)
    {
        string indexPath = args.Text("index",Path.Combine(Program.Root,"Logs","bga-replays","index.json"));
        string output = args.Text("output",Path.Combine(Program.Root,"Logs","bga-training","inventory.json"));
        var extraPlayers = args.Many("player");
        if (extraPlayers.Any(player=>!PositiveId(player))) throw new ArgumentException("Use numeric BGA player IDs.");
        args.Done();

        var index = ReadIndex(indexPath);
        var sources = index.GetProperty("sources").EnumerateArray().Select(Scalar).ToArray();
        var players = sources.Select(SourcePlayer).Concat(extraPlayers).ToHashSet();
        if (players.Count == 0) throw new InvalidDataException("Inventory needs a source or an explicit BGA player.");
        var folder = Path.GetDirectoryName(Path.GetFullPath(indexPath))!;
        var extracted = ReadTables(index,folder,players).ToDictionary(table=>table.Id);
        var tables = index.GetProperty("tables").EnumerateArray().Select(row=>
        {
            var table = extracted[Scalar(row.GetProperty("table_id"))];
            var seats = Scalar(row.GetProperty("match").GetProperty("players")).Split(',');
            var placements = table.Decisions.GroupBy(decision=>decision.Player)
                .ToDictionary(group=>group.Key,group=>group.Count());
            string reason = row.TryGetProperty("error",out var error) && placements.Count == 0 ? Scalar(error) : table.Skipped;
            return new TableInventory(table.Id,Scalar(row.GetProperty("replay_url")),seats,placements,reason);
        }).OrderBy(table=>table.Id,StringComparer.Ordinal).ToArray();
        var summaries = players.OrderBy(player=>player,StringComparer.Ordinal).Select(player=>new PlayerInventory(player,
            tables.Count(table=>table.Players.Contains(player)),tables.Count(table=>table.Placements.ContainsKey(player)),
            tables.Sum(table=>table.Placements.GetValueOrDefault(player)))).ToArray();
        var inventory = new ReplayInventory(1,index.TryGetProperty("complete",out var complete) && complete.GetBoolean(),
            sources,tables.Length,tables.Count(table=>table.Placements.Count > 0),
            summaries.Sum(player=>player.Placements),summaries,tables);
        Console.WriteLine($"{inventory.IndexedTables} indexed tables, {inventory.UsableTables} usable tables, {inventory.Placements} placements.");
        foreach (var player in summaries)
            Console.WriteLine($"{player.Player}: {player.UsableTables}/{player.IndexedTables} usable tables, {player.Placements} placements.");
        Program.Save(inventory,"bga-training","inventory",output);
    }

    public static void Run(Arguments args)
    {
        string indexPath = args.Text("index",Path.Combine(Program.Root,"Logs","bga-replays","index.json"));
        string splitPath = args.Text("split");
        string trainingFolder = Path.Combine(Program.Root,"Logs","bga-training");
        string output = Path.GetFullPath(args.Text("output",splitPath == null ? trainingFolder : Path.Combine(trainingFolder,"multiplayer")));
        string baselineFolder = splitPath == null ? null : Path.GetFullPath(args.Text("baseline",trainingFolder));
        int? seed = splitPath == null ? args.Int("seed",471029,int.MinValue,int.MaxValue) : null;
        string labelsPath = args.Text("labels");
        var players = args.Many("player").ToHashSet();
        if (players.Any(player=>!PositiveId(player))) throw new ArgumentException("Use numeric BGA player IDs.");
        args.Done();
        if (splitPath != null && players.Count > 0)
            throw new ArgumentException("Use the player IDs from --split without --player.");
        if (baselineFolder != null && Path.GetRelativePath(baselineFolder,output) == ".")
            throw new ArgumentException("Choose an output directory separate from the baseline files.");

        var index = ReadIndex(indexPath);
        string replayFolder = Path.GetDirectoryName(Path.GetFullPath(indexPath))!;
        var frozen = splitPath == null ? null : Program.Read<FrozenSplit>(splitPath);
        List<Table> tables;
        Table[] training, holdout, playerHoldout = Array.Empty<Table>();
        if (frozen == null)
        {
            tables = ReadTables(index,replayFolder,players);
            var usable = tables.Where(table=>table.Decisions.Length > 0).OrderBy(table=>table.Id,StringComparer.Ordinal).ToArray();
            if (usable.Length < 5) throw new InvalidDataException("Need at least five complete tables with usable decisions.");
            new Random(seed.Value).Shuffle(usable.AsSpan());
            int holdoutCount = Math.Max(1,usable.Length/4);
            holdout = usable.Take(holdoutCount).ToArray();
            training = usable.Skip(holdoutCount).ToArray();
        }
        else
            (tables,training,holdout,playerHoldout) = ReadFrozenTables(index,replayFolder,frozen);
        var trainDecisions = training.SelectMany(table=>table.Decisions).ToArray();
        var testDecisions = holdout.SelectMany(table=>table.Decisions).ToArray();
        var playerTestDecisions = playerHoldout.SelectMany(table=>table.Decisions).ToArray();
        var preferences = labelsPath == null ? Array.Empty<Preference>() : Program.Read<Preference[]>(labelsPath);
        var labels = preferences.ToDictionary(label=>(label.Table,label.Uid));
        var examples = new List<TrainingExample>();
        int usedPreferences = 0, excludedUncertain = 0;
        foreach (var decision in trainDecisions)
        {
            if (!labels.Remove((decision.Table,decision.Uid),out var label))
                examples.Add(new TrainingExample(decision.Legal,decision.Chosen));
            else if (label.Result == "uncertain") excludedUncertain++;
            else
            {
                var first = decision.Legal.SingleOrDefault(choice=>choice.Die == label.DieA && choice.Space == label.SpaceA);
                var second = decision.Legal.SingleOrDefault(choice=>choice.Die == label.DieB && choice.Space == label.SpaceB);
                if (first == null || second == null || first == second || label.Result is not ("a" or "b" or "tie"))
                    throw new InvalidDataException($"Invalid reviewed pair in table {label.Table}, event {label.Uid}.");
                examples.Add(new TrainingExample(new[] { first, second },label.Result == "b" ? 1 : 0,
                    label.Result == "tie" ? 1 : -1));
                usedPreferences++;
            }
        }
        if (labels.Count > 0)
            throw new InvalidDataException("Labels must match a decision in the training split. Use the original data and split options.");
        if (examples.Count == 0) throw new InvalidDataException("No training decisions remain.");
        double[] weights = Fit(examples);
        double[] coins = new double[Features];
        coins[0] = 5.0/3;
        var measured = Measure(testDecisions,weights);
        var simple = Measure(testDecisions,coins);
        var uniform = Measure(testDecisions,new double[Features]);
        var comparison = frozen == null ? null : CompareBaseline(baselineFolder,frozen,testDecisions,playerTestDecisions,measured,weights);

        var preset = Program.Current("strong-2p");
        preset.placementPolicy = new CastlePlacementPolicy {
            version = CastlePlacementPolicy.Version, strength = Strength, coefficients = weights
        };
        preset.Validate(preset.id);
        Directory.CreateDirectory(output);
        var presetPath = Path.Combine(output,"strong-2p-bga.json");
        Program.AtomicWrite(presetPath,preset);
        var holdoutIds = holdout.Select(table=>table.Id).ToHashSet();
        var playerHoldoutIds = playerHoldout.Select(table=>table.Id).ToHashSet();
        var report = new Report(1,seed,trainDecisions.Select(d=>d.Player).Distinct().OrderBy(player=>player).ToArray(),
            L2,training.Select(table=>table.Id).ToArray(),holdout.Select(table=>table.Id).ToArray(),examples.Count,
            usedPreferences,excludedUncertain,
            tables.Where(table=>table.Skipped != null).Select(table=>new SkippedTable(table.Id,table.Skipped)).ToArray(),
            new HoldoutMetrics(measured,simple,uniform),trainDecisions.Concat(testDecisions).Concat(playerTestDecisions).Select(decision=>new RankedDecision(
                decision.Table,decision.Packet,decision.Uid,decision.Player,decision.Round,
                playerHoldoutIds.Contains(decision.Table) ? "player-holdout" : holdoutIds.Contains(decision.Table) ? "holdout" : "training",
                decision.Legal[decision.Chosen].Space,
                decision.Legal[decision.Chosen].Die,decision.Legal.Select(candidate=>new ScoredCandidate(candidate.Die,
                    candidate.Space,CastlePlacementPolicy.Logit(candidate.Features,weights)))
                    .OrderByDescending(candidate=>candidate.Score).ToArray())).ToArray(),comparison);
        var reportPath = Path.Combine(output,"report.json");
        Program.AtomicWrite(reportPath,report);
        Console.WriteLine($"Training: {training.Length} tables, {examples.Count} placements, {usedPreferences} reviewed pairs. Held out: {holdout.Length} tables, {testDecisions.Length} placements.");
        if (comparison == null)
            Console.WriteLine($"Holdout policy: top-1 {measured.Top1:P1}, top-3 {measured.Top3:P1}, log loss {measured.LogLoss:F3}. Coin baseline: {simple.Top1:P1}, {simple.Top3:P1}, {simple.LogLoss:F3}.");
        else
        {
            PrintComparison("Table holdout",comparison.TableHoldout);
            PrintComparison($"Player {comparison.HeldOutPlayer} holdout",comparison.PlayerHoldout);
        }
        Console.WriteLine($"Candidate: {presetPath}");
        Console.WriteLine($"Report: {reportPath}");
    }

    static (List<Table> Tables, Table[] Training, Table[] Holdout, Table[] PlayerHoldout)
        ReadFrozenTables(JsonElement index, string folder, FrozenSplit split)
    {
        if (split.Version != 1 || split.TrainingPlayers is not { Length: > 0 } ||
            split.TrainingPlayers.Any(player=>!PositiveId(player)) ||
            split.TrainingPlayers.Distinct().Count() != split.TrainingPlayers.Length ||
            !PositiveId(split.PlayerHoldout?.Player) || split.TrainingPlayers.Contains(split.PlayerHoldout.Player) ||
            split.TrainingTables is not { Length: > 0 } || split.HoldoutTables is not { Length: > 0 } ||
            split.PlayerHoldout.Tables is not { Length: > 0 })
            throw new InvalidDataException("Expected a version 1 frozen split with training players and three nonempty table groups.");
        var ids = split.TrainingTables.Concat(split.HoldoutTables).Concat(split.PlayerHoldout.Tables).ToArray();
        var unique = ids.ToHashSet();
        if (unique.Count != ids.Length || ids.Any(id=>!PositiveId(id)))
            throw new InvalidDataException("Frozen split table IDs must be valid and unique across all groups.");

        var tables = ReadTables(index,folder,split.TrainingPlayers.Append(split.PlayerHoldout.Player).ToHashSet(),unique);
        var byId = tables.ToDictionary(table=>table.Id);
        Table[] Select(string[] selected, bool playerHoldout)
        {
            return selected.Select(id=>
            {
                if (!byId.TryGetValue(id,out var table))
                    throw new InvalidDataException($"Frozen table {id} is missing from the replay index.");
                if (table.Skipped != null)
                    throw new InvalidDataException($"Frozen table {id} could not be used: {table.Skipped}");
                string heldOutPlayer = split.PlayerHoldout.Player;
                if (table.Seats.Contains(heldOutPlayer) != playerHoldout)
                    throw new InvalidDataException($"Frozen table {id} violates the player holdout for {heldOutPlayer}.");
                var decisions = table.Decisions.Where(decision=>(decision.Player == heldOutPlayer) == playerHoldout).ToArray();
                if (decisions.Length == 0)
                    throw new InvalidDataException($"Frozen table {id} has no placements for its assigned players.");
                return table with { Decisions = decisions };
            }).ToArray();
        }
        return (tables,Select(split.TrainingTables,false),Select(split.HoldoutTables,false),Select(split.PlayerHoldout.Tables,true));
    }

    static FrozenComparison CompareBaseline(string folder, FrozenSplit split, Decision[] holdout, Decision[] playerHoldout,
        Metrics model, double[] weights)
    {
        var baseline = Program.Read<BaselineTraining>(Path.Combine(folder,"report.json"));
        var trainingIds = split.TrainingTables.ToHashSet();
        if (baseline.Version != 1 || baseline.Regularization != L2 || baseline.Players is not { Length: 1 } ||
            !split.TrainingPlayers.Contains(baseline.Players[0]) || baseline.TrainingTables is not { Length: > 0 } ||
            baseline.TrainingTables.Distinct().Count() != baseline.TrainingTables.Length ||
            baseline.TrainingTables.Any(id=>!trainingIds.Contains(id)))
            throw new InvalidDataException("Baseline must be a matching single-player model trained on a subset of the frozen training tables.");
        var preset = Program.ReadPreset(File.ReadAllText(Path.Combine(folder,"strong-2p-bga.json")),"strong-2p");
        if (preset.placementPolicy?.strength != Strength)
            throw new InvalidDataException("Baseline placement policy must use the same root prior strength.");
        var baselineWeights = preset.placementPolicy.coefficients;
        return new FrozenComparison(baseline.Players[0],baseline.TrainingTables,split.PlayerHoldout.Player,split.PlayerHoldout.Tables,
            new ModelComparison(Measure(holdout,baselineWeights),model),
            new ModelComparison(Measure(playerHoldout,baselineWeights),Measure(playerHoldout,weights)));
    }

    static void PrintComparison(string label, ModelComparison comparison)
    {
        var single = comparison.SinglePlayer;
        var multi = comparison.Multiplayer;
        Console.WriteLine($"{label} ({single.Positions} placements): log loss {single.LogLoss:F4} -> {multi.LogLoss:F4}, top-3 {single.Top3:P2} -> {multi.Top3:P2}.");
    }

    static JsonElement ReadIndex(string path)
    {
        var index = Program.Read<JsonElement>(path);
        if (Number(index.GetProperty("version")) != 1 || Number(index.GetProperty("game_id")) != 2242)
            throw new InvalidDataException("Expected a White Castle BGA replay index.");
        return index;
    }

    static List<Table> ReadTables(JsonElement index, string folder, HashSet<string> players, HashSet<string> selected = null,
        Action<Decision,PlacementContext> capture = null)
    {
        var tables = new List<Table>();
        var seen = new HashSet<string>();
        foreach (var row in index.GetProperty("tables").EnumerateArray())
        {
            Program.Stop.Token.ThrowIfCancellationRequested();
            string id = Scalar(row.GetProperty("table_id"));
            if (!PositiveId(id) || !seen.Add(id)) throw new InvalidDataException("Invalid or repeated BGA table ID: "+id);
            if (selected != null && !selected.Contains(id)) continue;
            if (!row.TryGetProperty("file",out var file) || Scalar(file) != id+".json")
            {
                tables.Add(new Table(id,Array.Empty<Decision>(),"Replay file is missing from the index."));
                continue;
            }
            try
            {
                var replay = Program.Read<JsonElement>(Path.Combine(folder,id+".json"));
                string subject = SourcePlayer(Scalar(row.GetProperty("source_url")));
                var labels = ReadReplay(replay,id,players.Count > 0 ? players.Contains : player=>player == subject,out var seats,capture);
                tables.Add(new Table(id,labels,labels.Length == 0 ? "No matching player placements." : null,seats));
            }
            catch (Exception error) when (error is InvalidDataException or IOException or JsonException or
                KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
            {
                tables.Add(new Table(id,Array.Empty<Decision>(),error.Message));
            }
        }
        return tables;
    }

    static string SourcePlayer(string url)
    {
        var parameters = new Uri(url).Query.TrimStart('?').Split('&');
        var entry = parameters.SingleOrDefault(pair=>pair.StartsWith("player=",StringComparison.Ordinal));
        string player = entry == null ? "" : Uri.UnescapeDataString(entry[7..]);
        return PositiveId(player) ? player : throw new InvalidDataException("No player in the replay source.");
    }

    static bool PositiveId(string value) =>
        long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out long id) && id > 0;

    static Decision[] ReadReplay(JsonElement replay, string table, Func<string,bool> include, out string[] players,
        Action<Decision,PlacementContext> capture)
    {
        var match = replay.GetProperty("match");
        players = Scalar(match.GetProperty("players")).Split(',');
        if (Number(replay.GetProperty("version")) != 1 || Scalar(replay.GetProperty("table_id")) != table ||
            Scalar(match.GetProperty("table_id")) != table || Number(match.GetProperty("game_id")) != 2242 ||
            match.GetProperty("arena_win").ValueKind == JsonValueKind.Null || Number(match.GetProperty("normalend")) != 1 ||
            Number(match.GetProperty("cancelled")) != 0 || Number(match.GetProperty("concede")) != 0 ||
            match.GetProperty("bot_player_ids").GetArrayLength() != 0 ||
            players.Length != 2 || players[0] == players[1] || players.Any(player=>!PositiveId(player)))
            throw new InvalidDataException("Expected a completed, non-conceded two-player White Castle Arena table.");

        var coins = players.ToDictionary(player=>player,_=>0);
        var lanterns = players.ToDictionary(player=>player,_=>new Dictionary<int,int>());
        var placed = new List<Decision>();
        JsonElement observation = default;
        string active = null;
        int round = 0;
        foreach (var packet in replay.GetProperty("packets").EnumerateArray())
            foreach (var entry in packet.GetProperty("data").EnumerateArray())
            {
                string type = Scalar(entry.GetProperty("type"));
                if (type is not ("roundNumberUpdated" or "gameStateChange" or "coinGained" or "coinPaid" or
                    "lanternCardGained" or "diePlaced")) continue;
                var data = entry.GetProperty("args");
                if (type == "roundNumberUpdated")
                {
                    round = Number(data.GetProperty("roundNumber"));
                    observation = default;
                }
                else if (type == "gameStateChange")
                {
                    string next = Scalar(data.GetProperty("active_player"));
                    if (active != next) observation = default;
                    active = next;
                    var args = data.GetProperty("args");
                    if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("dice",out _) &&
                        args.TryGetProperty("actionSpaces",out _))
                        observation = args;
                }
                else
                {
                    string player = Scalar(data.GetProperty("playerId"));
                    if (!coins.ContainsKey(player)) throw new InvalidDataException("Event has an unknown player.");
                    if (type is "coinGained" or "coinPaid")
                        coins[player] = Number(data.GetProperty("coinValue"));
                    else if (type == "lanternCardGained")
                    {
                        var card = data.GetProperty("card");
                        int cardId = Number(card.GetProperty("id"));
                        if (data.GetProperty("isUndo").GetBoolean()) lanterns[player].Remove(cardId);
                        else lanterns[player][cardId] = card.GetProperty("diamond").GetBoolean() ? 2 : 1;
                    }
                    else
                    {
                        int die = Number(data.GetProperty("die").GetProperty("id"));
                        string space = Scalar(data.GetProperty("actionSpace").GetProperty("id"));
                        if (data.GetProperty("isUndo").GetBoolean())
                        {
                            var previous = placed.Count == 0 ? null : placed[^1];
                            if (previous == null || previous.Player != player || previous.Round != round ||
                                previous.Legal[previous.Chosen].Die != die || previous.Legal[previous.Chosen].Space != space)
                                throw new InvalidDataException("An undo could not be matched to the preceding placement.");
                            placed.RemoveAt(placed.Count-1);
                        }
                        else
                        {
                            if (active != player || observation.ValueKind != JsonValueKind.Object || round < 1 || round > State.RoundCount)
                                throw new InvalidDataException("A placement has no matching pre-placement observation.");
                            int lantern = lanterns[player].Values.Sum();
                            var legal = Candidates(observation,player,coins[player],lantern);
                            int selected = Array.FindIndex(legal,candidate=>candidate.Die == die && candidate.Space == space);
                            if (selected < 0) throw new InvalidDataException("The recorded placement was not in the server's candidates.");
                            var decision = new Decision(table,Scalar(packet.GetProperty("packet_id")),Scalar(entry.GetProperty("uid")),
                                player,round,legal,selected);
                            if (capture != null && include(player) && legal.Length > 1)
                                capture(decision,new PlacementContext(observation,coins[player],lantern,
                                    placed.Count(move=>move.Round == round)+1,Scalar(packet.GetProperty("move_id"))));
                            placed.Add(decision);
                        }
                        observation = default;
                    }
                }
            }
        if (players.Any(player=>Enumerable.Range(1,State.RoundCount).Any(r=>placed.Count(d=>d.Player == player && d.Round == r) != 3)))
            throw new InvalidDataException("Expected three confirmed placements per seat in every round.");
        return placed.Where(decision=>include(decision.Player) && decision.Legal.Length > 1).ToArray();
    }

    static Candidate[] Candidates(JsonElement observation, string player, int coins, int lantern)
    {
        var dice = observation.GetProperty("dice").EnumerateArray().ToDictionary(
            die=>Number(die.GetProperty("id")),die=>die);
        var legal = new List<Candidate>();
        foreach (var pair in observation.GetProperty("actionSpaces").EnumerateObject())
        {
            int id = int.Parse(pair.Name,CultureInfo.InvariantCulture);
            if (!dice.TryGetValue(id,out var die)) throw new InvalidDataException("Candidate uses a die outside the observed endpoints.");
            int face = Number(die.GetProperty("side"));
            bool left = Scalar(die.GetProperty("locationArg")) switch {
                "left" => true, "right" => false, _ => throw new InvalidDataException("Invalid BGA endpoint.")
            };
            foreach (var space in pair.Value.EnumerateArray())
            {
                string name = Scalar(space.GetProperty("id"));
                int slot = Destination(name,player);
                var values = new double[Features];
                CastlePlacementPolicy.Encode(values,slot,face-Number(space.GetProperty("value")),left,coins,lantern);
                legal.Add(new Candidate(id,name,values));
            }
        }
        if (legal.Select(item=>(item.Die,item.Space)).Distinct().Count() != legal.Count)
            throw new InvalidDataException("BGA returned duplicate placement candidates.");
        return legal.ToArray();
    }

    static int Destination(string space, string player) => space switch
    {
        "action-space-main-board-steward-1" => 0,
        "action-space-main-board-steward-2" => 1,
        "action-space-main-board-steward-3" => 2,
        "action-space-main-board-diplomat-1" => 3,
        "action-space-main-board-diplomat-2" => 4,
        "action-space-main-board-outside-the-walls-1" => 5,
        "action-space-main-board-outside-the-walls-2" => 6,
        "action-space-main-board-well" => 7,
        _ when space == $"action-space-player-{player}-1" => 8,
        _ when space == $"action-space-player-{player}-2" => 9,
        _ when space == $"action-space-player-{player}-3" => 10,
        _ => throw new InvalidDataException("Unknown BGA placement destination: "+space)
    };

    static string Scalar(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
    static int Number(JsonElement value) => int.Parse(Scalar(value),CultureInfo.InvariantCulture);

    static double[] Fit(List<TrainingExample> examples)
    {
        var weights = new double[Features];
        var gradient = new double[Features];
        for (int iteration = 0; iteration < 360; iteration++)
        {
            Program.Stop.Token.ThrowIfCancellationRequested();
            Array.Clear(gradient);
            foreach (var example in examples)
            {
                var scores = example.Choices.Select(candidate=>CastlePlacementPolicy.Logit(candidate.Features,weights)).ToArray();
                double maximum = scores.Max();
                double total = 0;
                for (int i = 0; i < scores.Length; i++) total += scores[i] = Math.Exp(scores[i]-maximum);
                for (int i = 0; i < scores.Length; i++)
                {
                    double target = i == example.Chosen || i == example.Tied ? (example.Tied < 0 ? 1 : .5) : 0;
                    double residual = scores[i]/total-target;
                    for (int j = 0; j < gradient.Length; j++) gradient[j] += residual*example.Choices[i].Features[j];
                }
            }
            for (int j = 0; j < weights.Length; j++)
                weights[j] -= .4*(gradient[j]/examples.Count+L2*weights[j]);
        }
        return weights;
    }

    static Metrics Measure(Decision[] decisions, double[] weights)
    {
        double loss = 0, top1 = 0, top3 = 0;
        foreach (var decision in decisions)
        {
            var scores = decision.Legal.Select(candidate=>CastlePlacementPolicy.Logit(candidate.Features,weights)).ToArray();
            double best = scores.Max();
            double actual = scores[decision.Chosen];
            loss += best-actual+Math.Log(scores.Sum(score=>Math.Exp(score-best)));
            int higher = scores.Count(score=>score > actual+1e-9);
            int tied = scores.Count(score=>Math.Abs(score-actual) <= 1e-9);
            top1 += Math.Clamp(1-higher,0,tied)/(double)tied;
            top3 += Math.Clamp(3-higher,0,tied)/(double)tied;
        }
        return new Metrics(decisions.Length,loss/decisions.Length,top1/decisions.Length,top3/decisions.Length);
    }
}

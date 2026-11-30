using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static partial class BgaPlacementTraining
{
    sealed record PlacementContext(JsonElement Observation, int Coins, int Lantern, int Hand, string Move);
    sealed record ReviewPair(RankedDecision Decision, ScoredCandidate Actual, ScoredCandidate Alternative);
    sealed record ReviewChoice(int Die, string Space, string Description);
    sealed record ReviewPosition(string Table, string Uid, string Player, int Round, int Hand, string Move,
        int Coins, int Lantern, ReviewChoice A, ReviewChoice B);

    public static void Review(Arguments args)
    {
        string folder = Path.Combine(Program.Root,"Logs","bga-training","multiplayer");
        string reportPath = args.Text("report",Path.Combine(folder,"report.json"));
        string splitPath = args.Text("split",Path.Combine(Program.Root,"docs","bga-multiplayer-split.json"));
        string indexPath = args.Text("index",Path.Combine(Program.Root,"Logs","bga-replays","index.json"));
        bool observed = args.Flag("observed");
        string name = observed ? "observed-preferences.json" : "preference-review.html";
        string output = Path.GetFullPath(args.Text("output",Path.Combine(folder,name)));
        args.Done();
        string extension = Path.GetExtension(name);
        if (!output.EndsWith(extension,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Review output must use the {extension} extension.");
        if (new[] {reportPath,splitPath,indexPath}.Any(path=>Path.GetRelativePath(output,Path.GetFullPath(path)) == "."))
            throw new ArgumentException("Review output must be separate from its inputs.");

        var split = Program.Read<FrozenSplit>(splitPath);
        var report = Program.Read<Report>(reportPath);
        if (split.Version != 1 || report.Version != 1 || report.Comparison == null ||
            !report.TrainingTables.ToHashSet().SetEquals(split.TrainingTables) ||
            !report.HoldoutTables.ToHashSet().SetEquals(split.HoldoutTables) ||
            !report.Comparison.PlayerHoldoutTables.ToHashSet().SetEquals(split.PlayerHoldout.Tables) ||
            !report.Players.ToHashSet().SetEquals(split.TrainingPlayers))
            throw new InvalidDataException("The training report does not match the frozen BGA split.");
        var training = split.TrainingTables.ToHashSet();
        if (training.Overlaps(split.HoldoutTables) || training.Overlaps(split.PlayerHoldout.Tables))
            throw new InvalidDataException("A training table overlaps a holdout group.");

        var pairs = report.Decisions.Where(entry=>entry.Split == "training" && training.Contains(entry.Table))
            .Select(entry=>
            {
                var chosen = entry.Candidates.Single(move=>move.Die == entry.ChosenDie && move.Space == entry.Chosen);
                var alternate = entry.Candidates.OrderByDescending(move=>move.Score).First();
                return new ReviewPair(entry,chosen,alternate);
            }).Where(pair=>pair.Alternative.Score > pair.Actual.Score+1e-9)
            .GroupBy(pair=>(pair.Decision.Player,pair.Decision.Round)).ToDictionary(group=>group.Key,group=>group
                .OrderByDescending(pair=>pair.Alternative.Score-pair.Actual.Score)
                .ThenBy(pair=>pair.Decision.Table,StringComparer.Ordinal).ThenBy(pair=>pair.Decision.Uid,StringComparer.Ordinal)
                .ToArray());

        var selectedTables = new HashSet<string>();
        var selected = new List<ReviewPair>();
        var groups = split.TrainingPlayers.OrderBy(player=>player,StringComparer.Ordinal)
            .SelectMany(player=>Enumerable.Range(1,State.RoundCount).Select(round=>pairs.GetValueOrDefault((player,round))))
            .OrderBy(group=>group?.Select(pair=>pair.Decision.Table).Distinct().Count() ?? 0);
        foreach (var group in groups)
        {
            var next = (group ?? Array.Empty<ReviewPair>()).DistinctBy(pair=>pair.Decision.Table)
                .Where(pair=>!selectedTables.Contains(pair.Decision.Table)).Take(2).ToArray();
            if (next.Length != 2)
                throw new InvalidDataException("Need two distinct training tables with a model disagreement for every player and round.");
            selectedTables.UnionWith(next.Select(pair=>pair.Decision.Table));
            selected.AddRange(next);
        }

        var keys = selected.Select(pair=>(pair.Decision.Table,pair.Decision.Uid)).ToHashSet();
        var contexts = new Dictionary<(string,string),PlacementContext>();
        var index = ReadIndex(indexPath);
        var tables = ReadTables(index,Path.GetDirectoryName(Path.GetFullPath(indexPath))!,split.TrainingPlayers.ToHashSet(),
            selectedTables,(decision,context)=>
            {
                var key = (decision.Table,decision.Uid);
                if (keys.Contains(key)) contexts.Add(key,context);
            }).ToDictionary(table=>table.Id);

        // Balance the actual move across the two sides, then shuffle the review order.
        var random = new Random(416729);
        var actualFirst = Enumerable.Range(0,selected.Count).Select(i=>i%2 == 0).ToArray();
        random.Shuffle(actualFirst.AsSpan());
        var positions = selected.Select((pair,i)=>
        {
            var item = pair.Decision;
            var decision = tables.GetValueOrDefault(item.Table)?.Decisions.SingleOrDefault(move=>move.Uid == item.Uid);
            if (decision == null || decision.Player != item.Player || decision.Round != item.Round || decision.Packet != item.Packet ||
                decision.Legal[decision.Chosen].Die != pair.Actual.Die || decision.Legal[decision.Chosen].Space != pair.Actual.Space ||
                !decision.Legal.Any(move=>move.Die == pair.Alternative.Die && move.Space == pair.Alternative.Space))
                throw new InvalidDataException($"The replay does not confirm the review pair at table {item.Table}, event {item.Uid}.");
            var context = contexts[(item.Table,item.Uid)];
            var actual = DescribeReviewChoice(pair.Actual,context,item.Player);
            var alternative = DescribeReviewChoice(pair.Alternative,context,item.Player);
            return new ReviewPosition(item.Table,item.Uid,item.Player,item.Round,context.Hand,context.Move,context.Coins,context.Lantern,
                actualFirst[i] ? actual : alternative,actualFirst[i] ? alternative : actual);
        }).ToArray();
        random.Shuffle(positions.AsSpan());

        var payload = JsonSerializer.Serialize(positions);
        string batchId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..12].ToLowerInvariant();
        if (observed)
        {
            var actualMoves = selected.ToDictionary(pair=>(pair.Decision.Table,pair.Decision.Uid),pair=>pair.Actual);
            var labels = positions.Select(position=>
            {
                var actual = actualMoves[(position.Table,position.Uid)];
                string result = position.A.Die == actual.Die && position.A.Space == actual.Space ? "a" : "b";
                return new Preference(position.Table,position.Uid,position.A.Die,position.A.Space,position.B.Die,position.B.Space,result);
            }).ToArray();
            Console.WriteLine($"Review batch {batchId}: {labels.Length} pairs labeled from confirmed replay moves.");
            Program.Save(labels,"bga-training","observed-preferences",output);
            return;
        }
        using var reader = new StreamReader(typeof(BgaPlacementTraining).Assembly.GetManifestResourceStream("BgaPreferenceReview.html")!);
        string html = reader.ReadToEnd().Replace("<!-- REVIEW_BATCH -->",batchId).Replace("<!-- REVIEW_DATA -->",payload);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output,html);
        Console.WriteLine($"Review batch {batchId}: {positions.Length} blind pairs on {selectedTables.Count} training tables.");
        Console.WriteLine(output);
    }

    static ReviewChoice DescribeReviewChoice(ScoredCandidate choice, PlacementContext context, string player)
    {
        var die = context.Observation.GetProperty("dice").EnumerateArray().Single(d=>Number(d.GetProperty("id")) == choice.Die);
        var space = context.Observation.GetProperty("actionSpaces").GetProperty(choice.Die.ToString(CultureInfo.InvariantCulture))
            .EnumerateArray().Single(s=>Scalar(s.GetProperty("id")) == choice.Space);
        string color = Scalar(die.GetProperty("type")) switch { "red" => "红", "black" => "黑", "white" => "白", var value => value };
        string side = Scalar(die.GetProperty("locationArg")) == "left" ? "左端" : "右端";
        int face = Number(die.GetProperty("side"));
        int valueAtSpace = Number(space.GetProperty("value"));
        int slot = Destination(choice.Space,player);
        string destination = slot switch
        {
            < 3 => $"一层房间 {slot+1}", < 5 => $"二层房间 {slot-2}",
            5 => "城外 · 园丁 / 家臣", 6 => "城外 · 家臣 / 武士", 7 => "水井",
            _ => $"个人领地 {Catalog.ColorNames[slot-8]}色格"
        };
        return new ReviewChoice(choice.Die,choice.Space,$"{color}{face}（{side}）→ {destination}（格值 {valueAtSpace}）");
    }
}

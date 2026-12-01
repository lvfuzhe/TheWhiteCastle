using System.IO.Compression;
using System.Net;
using System.Text.Json;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class MatchTrace
{
    static readonly JsonSerializerOptions CompactJson = new(Program.Json) { WriteIndented = false };

    sealed record TraceFrame(State State, Score[] Scores, Choice[] Choices, Turn Turn, string Label,
        string[] Pending, string[][] Lanterns);
    sealed record GardenArtwork(int Cost, int Points, string Effect, string Art);
    sealed record TraceReport(TraceComparison[] Comparisons);
    sealed record TraceComparison(string NameA, string NameB, JsonElement? A, JsonElement? B, JsonElement? Other,
        Budget Budget, PairResult[] Pairs);
    sealed record ComparisonPresets(JsonElement? First, JsonElement? Second, JsonElement? Other, Budget Budget);

    internal static int Write(string[] args)
    {
        var options = new Arguments(args.Skip(1).ToArray());
        string source = Path.GetFullPath(options.Text("report") ?? throw new ArgumentException("Specify --report."));
        string suffix = options.Command == "diverge" ? ".divergence.html" : ".trace.html";
        string output = Path.GetFullPath(options.Text("output") ?? Path.ChangeExtension(source, suffix));
        options.Done();
        if (string.Equals(source, output, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The HTML output must have a different path from the input report.");

        var report = Program.Read<TraceReport>(source);
        if (report.Comparisons is not { Length: > 0 } ||
            report.Comparisons.Any(run => run.Pairs is not { Length: > 0 }))
            throw new InvalidDataException("Use a preset-match arena report with recorded pairs.");

        using var templateReader = new StreamReader(typeof(MatchTrace).Assembly.GetManifestResourceStream("MatchTrace.html")!);
        var template = templateReader.ReadToEnd().Split("<!-- REPLAYS -->");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var html = new StreamWriter(temp))
            {
                html.Write(template[0]);
                html.WriteLine($"<p>来源 <code>{Escape(Path.GetFileName(source))}</code> · {report.Comparisons.Sum(run => run.Pairs.Length)} 对对局</p>");
                WriteCatalog(html);
                WriteArtwork(html);
                foreach (var run in report.Comparisons) WriteComparison(html, run);
                using var boardReader = new StreamReader(typeof(MatchTrace).Assembly.GetManifestResourceStream("MatchTraceBoard.js")!);
                html.WriteLine($"<script>{boardReader.ReadToEnd()}</script>");
                html.Write(template[1]);
            }
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        Console.WriteLine(output);
        return 0;
    }

    static void WriteCatalog(TextWriter html)
    {
        var catalog = new
        {
            Colors = Catalog.ColorNames,
            DiceColors = Catalog.Colors,
            PlayerColors = Catalog.PlayerColors,
            Resources = Enum.GetValues<Resource>().Select(Catalog.ResourceName),
            Rooms = Enumerable.Range(0, 7).Select(Rules.RoomName),
            Cards = Catalog.Cards.ToDictionary(entry => entry.Key, entry => entry.Value.rows.Select(Catalog.Describe)),
            CardArt = Catalog.Cards.ToDictionary(entry => entry.Key, entry => entry.Value.Asset),
            Starting = Enumerable.Range(1, 9)
                .ToDictionary(id => id, id => Catalog.Describe(Catalog.Starting(id))),
            Gardens = Enumerable.Range(1, Catalog.GardenCost.Length).ToDictionary(id => id,
                id => new GardenArtwork(Catalog.GardenCost[id - 1], Catalog.GardenPoints[id - 1],
                    Catalog.Describe(Catalog.Garden(id)), Catalog.GardenAsset(id))),
            Yards = Enumerable.Range(0, 16).Select(id => Catalog.Describe(Catalog.Yard(id))),
            YardArt = Enumerable.Range(0, 16).Select(Catalog.YardAsset),
            Favors = Enumerable.Range(1, 9).ToDictionary(id => id, id => Catalog.Favors(id).Select(Catalog.Describe))
        };
        html.WriteLine($"<script type='application/json' id='catalog'>{JsonSerializer.Serialize(catalog, CompactJson)}</script>");
    }

    static void WriteArtwork(TextWriter html)
    {
        const string components = "Bga/components/base/";
        var png = Catalog.Cards.Values.Select(card => card.Asset)
            .Concat(Enumerable.Range(1, 9).Select(Catalog.DaimyoAsset))
            .Concat(Enumerable.Range(1, 10).Select(Catalog.GardenAsset))
            .Concat(Enumerable.Range(0, 16).Select(Catalog.YardAsset))
            .Concat(Enumerable.Range(1, 9).Select(id => $"Bga/cards/base/starting-resources/{id:00}-front"))
            .Concat(Catalog.Colors.SelectMany(color => Enumerable.Range(1, 6).Select(face => $"{components}dice/{color}-{face}")))
            .Concat(Catalog.PlayerColors.SelectMany(color => new[] { "courtier", "gardener", "warrior", "influence", "heron" }
                .Select(family => $"{components}pieces/{family}-{color}")))
            .Concat(new[] { "coin", "resource", "food", "pearl", "iron", "red", "black", "white" }
                .Select(tile => $"{components}die-tiles/{tile}"))
            .Concat(new[] { "food", "iron", "pearl", "coin", "seal", "vp", "action-passage-of-time", "resource" }
                .Select(icon => $"{components}icons/{icon}"))
            .Append("Bga/original/img/twc-round-marker");
        var assets = png.Select(asset => (Asset: asset, Extension: ".png", Mime: "image/png"))
            .Append(("Bga/original/img/twc-main-board", ".jpg", "image/jpeg"));
        html.WriteLine("<script type='application/json' id='artwork'>{");
        string separator = "";
        foreach (var (asset, extension, mime) in assets)
        {
            Program.Stop.Token.ThrowIfCancellationRequested();
            string path = Path.Combine(Program.Root, "assets", "Resources", asset + extension);
            html.Write($"{separator}{JsonSerializer.Serialize(asset)}:\"data:{mime};base64,");
            html.Write(Convert.ToBase64String(File.ReadAllBytes(path)));
            html.Write('"');
            separator = ",\n";
        }
        html.WriteLine("}</script>");
    }

    static void WriteComparison(TextWriter html, TraceComparison run)
    {
        string first = PresetName(run.NameA);
        string second = PresetName(run.NameB);
        html.WriteLine($"<section class='comparison'><h2 title='{Escape($"{run.NameA} 对 {run.NameB}")}'>{Escape(first)} 对 {Escape(second)}</h2>");
        var presets = new ComparisonPresets(run.A, run.B, run.Other, run.Budget);
        html.WriteLine($"<details><summary>预设和搜索预算</summary><pre>{Escape(JsonSerializer.Serialize(presets, Program.Json))}</pre></details>");
        foreach (var pair in run.Pairs)
        {
            Program.Stop.Token.ThrowIfCancellationRequested();
            int divergence = FirstDifference(pair.Original.Turns, pair.Swapped.Turns);
            string difference = divergence < 0 ? "两局行动相同" : $"首处分歧在第 {divergence + 1} 步";
            var plan = pair.Plan;
            html.WriteLine($"<details class='pair' data-seed='{plan.Seed}' data-divergence='{divergence}'><summary>种子 {plan.Seed} · {plan.Players} 人 · {difference}</summary>");
            html.WriteLine("<div class='pair-tools'><button type='button' data-open-both>展开两局</button><label><input type='checkbox' data-sync> 同步步号和前后视图</label></div>");
            html.WriteLine("<div class='games'>");
            WriteGame(html, plan, pair.Original, "原座对局", first, second);
            WriteGame(html, plan, pair.Swapped, "换座对局", second, first);
            html.WriteLine("</div></details>");
        }
        html.WriteLine("</section>");
    }

    static string PresetName(string reference)
    {
        int slash = Math.Max(reference.LastIndexOf('/'), reference.LastIndexOf('\\'));
        return reference[(slash + 1)..];
    }

    static int FirstDifference(Turn[] original, Turn[] swapped)
    {
        int common = Math.Min(original.Length, swapped.Length);
        for (int step = 0; step < common; step++)
            if (original[step].Seat != swapped[step].Seat || original[step].Move != swapped[step].Move) return step;
        return original.Length == swapped.Length ? -1 : common;
    }

    static void WriteGame(TextWriter html, MatchPlan plan, GameResult result, string title,
        string firstPreset, string secondPreset)
    {
        var frames = new List<TraceFrame>(result.Turns.Length + 1);
        try
        {
            var final = Matches.ReplayGame(plan, result, (rules, turn) => frames.Add(Capture(rules, turn)));
            frames.Add(Capture(final, null));
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
        {
            throw new InvalidDataException($"Could not replay seed {plan.Seed} ({title}) at step {frames.Count + 1}.", error);
        }

        var assignments = Enumerable.Repeat("其他预设", plan.Players).ToArray();
        assignments[plan.FirstSeat] = firstPreset;
        assignments[plan.SecondSeat] = secondPreset;
        string scoreLine = string.Join(" · ", result.Ranking.Select(seat => $"席位 {seat + 1}（{assignments[seat]}）{result.Scores[seat]} 分"));
        html.WriteLine($"<details class='replay' data-assignments='{Escape(JsonSerializer.Serialize(assignments, CompactJson))}'>");
        html.WriteLine($"<summary>{title} · {result.Turns.Length} 步</summary><p class='result'>{Escape(scoreLine)}</p>");
        html.WriteLine("<div class='replay-view'></div>");
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            JsonSerializer.Serialize(gzip, frames, CompactJson);
        html.WriteLine($"<script type='application/octet-stream'>{Convert.ToBase64String(compressed.GetBuffer(), 0, (int)compressed.Length)}</script></details>");
    }

    static TraceFrame Capture(Rules rules, Turn turn)
    {
        var choices = rules.Choices();
        string label = turn == null ? null : choices.FirstOrDefault(choice => choice.id == turn.Move)?.label;
        var state = rules.State.Copy();
        return new TraceFrame(state, rules.Scores(), choices.ToArray(), turn, label,
            state.tasks.Select(Catalog.Describe).ToArray(),
            state.players.Select(player => player.lantern.Select(Catalog.Describe).ToArray()).ToArray());
    }

    static string Escape(string text) => WebUtility.HtmlEncode(text);
}

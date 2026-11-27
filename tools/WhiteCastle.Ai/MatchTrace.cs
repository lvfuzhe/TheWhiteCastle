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

    internal static int Write(string[] args)
    {
        var options = new Arguments(args.Skip(1).ToArray());
        string source = Path.GetFullPath(options.Text("report") ?? throw new ArgumentException("Specify --report."));
        string suffix = options.Command == "diverge" ? ".divergence.html" : ".trace.html";
        string output = Path.GetFullPath(options.Text("output") ?? Path.ChangeExtension(source, suffix));
        options.Done();
        if (string.Equals(source, output, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The HTML output must have a different path from the input report.");

        var report = Program.Read<MatchReport>(source);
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
                foreach (var run in report.Comparisons) WriteComparison(html, run);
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
            Resources = Enum.GetValues<Resource>().Select(Catalog.ResourceName),
            Rooms = Enumerable.Range(0, 7).Select(Rules.RoomName),
            Cards = Catalog.Cards.ToDictionary(entry => entry.Key, entry => entry.Value.rows.Select(Catalog.Describe)),
            Starting = Enumerable.Range(1, 9)
                .ToDictionary(id => id, id => Catalog.Describe(Catalog.Starting(id))),
            Gardens = Enumerable.Range(1, Catalog.GardenCost.Length).ToDictionary(id => id,
                id => new { Cost = Catalog.GardenCost[id - 1], Points = Catalog.GardenPoints[id - 1], Effect = Catalog.Describe(Catalog.Garden(id)) }),
            Yards = Enumerable.Range(0, 16).Select(id => Catalog.Describe(Catalog.Yard(id))),
            Favors = Enumerable.Range(1, 9).ToDictionary(id => id, id => Catalog.Favors(id).Select(Catalog.Describe))
        };
        html.WriteLine($"<script type='application/json' id='catalog'>{JsonSerializer.Serialize(catalog, CompactJson)}</script>");
    }

    static void WriteComparison(TextWriter html, Comparison run)
    {
        html.WriteLine($"<section class='comparison'><h2>{Escape(run.NameA)} 对 {Escape(run.NameB)}</h2>");
        var presets = new { First = run.A, Second = run.B, Other = run.Other, run.Budget };
        html.WriteLine($"<details><summary>预设和搜索预算</summary><pre>{Escape(JsonSerializer.Serialize(presets, Program.Json))}</pre></details>");
        foreach (var pair in run.Pairs)
        {
            Program.Stop.Token.ThrowIfCancellationRequested();
            int divergence = FirstDifference(pair.Original.Turns, pair.Swapped.Turns);
            string difference = divergence < 0 ? "两局行动相同" : $"首处分歧在第 {divergence + 1} 步";
            var plan = pair.Plan;
            html.WriteLine($"<details class='pair' data-seed='{plan.Seed}' data-divergence='{divergence}'><summary>种子 {plan.Seed} · {plan.Players} 人 · {difference}</summary>");
            html.WriteLine("<div class='games'>");
            WriteGame(html, plan, pair.Original, "原座对局", run.NameA, run.NameB);
            WriteGame(html, plan, pair.Swapped, "换座对局", run.NameB, run.NameA);
            html.WriteLine("</div></details>");
        }
        html.WriteLine("</section>");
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

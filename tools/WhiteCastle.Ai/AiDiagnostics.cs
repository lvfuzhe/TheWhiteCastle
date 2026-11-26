using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class AiDiagnostics
{
    private static readonly JsonSerializerOptions DiagnosticsJson = new() { WriteIndented = true };

    internal static int Run(string[] args)
    {
        var command = args.Length > 1 ? args[1] : "help";
        return command switch
        {
            "collect" => Collect(args),
            "diverge" => Diverge(args),
            "arena" => RunArena(args),
            "ablate" => Ablate(args),
            "run" => RunTuning(args),
            "trace" => Trace(args),
            _ => Help()
        };
    }

    private static int Collect(string[] args)
    {
        var limit = Int(args, "--limit", 200);
        var files = Directory.Exists(Path.Combine(Program.Root, "Logs"))
            ? Directory.GetFiles(Path.Combine(Program.Root, "Logs"), "*.json", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).Take(limit).ToArray()
            : Array.Empty<string>();
        var rows = files.Select(path =>
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var value = document.RootElement;
                return new { File = Path.GetRelativePath(Program.Root, path), Bytes = new FileInfo(path).Length,
                    WrittenUtc = File.GetLastWriteTimeUtc(path), Version = Text(value, "Version"),
                    Profile = Text(value, "Profile") ?? Text(value, "Configuration"), Mode = Text(value, "Mode") ?? Text(value, "Preset"),
                    Group = Text(value, "Group"), Seed = Text(value, "Seed"), Eligible = Text(value, "EligibleToApply") ?? Text(value, "Eligible") };
            }
            catch (JsonException) { return null; }
        }).Where(row => row != null).ToArray();
        var output = Path.Combine(Program.Root, "Logs", "ai-diagnostics", "index.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, JsonSerializer.Serialize(new { Version = 1, CreatedUtc = DateTime.UtcNow, Reports = rows }, DiagnosticsJson));
        Console.WriteLine($"Indexed {rows.Length} reports: {Path.GetFullPath(output)}");
        return 0;
    }

    private static int Diverge(string[] args) => WriteTrace(args, false);

    private static int Trace(string[] args) => WriteTrace(args, true);

    private static int WriteTrace(string[] args, bool single)
    {
        var options = new Arguments(args.Skip(1).ToArray());
        var source = options.Text("report") ?? throw new ArgumentException("Specify --report.");
        var seed = options.Int("seed", 0, 1, int.MaxValue);
        if (single && seed == 0) throw new ArgumentException("Specify --seed.");
        var limit = options.Int("limit", 12, 1, 1000);
        var output = options.Text("output") ?? (single
            ? Path.Combine(Program.Root, "Logs", "ai-diagnostics", $"trace-{seed}-{Guid.NewGuid():N}.html")
            : Path.ChangeExtension(source, ".divergence.html"));
        options.Done();
        var report = Program.Read<MatchReport>(source);
        if (report.Comparisons is not { Length: > 0 }) throw new ArgumentException("Use a preset-match arena report.");
        var pairs = report.Comparisons.SelectMany(run => run.Pairs.Select(pair => (Run: run, Pair: pair)))
            .Where(entry => seed == 0 || entry.Pair.Plan.Seed == seed).ToArray();
        if (pairs.Length == 0) throw new ArgumentException("No recorded pair matches the report or seed.");

        var html = new StringBuilder("""
            <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <title>The White Castle AI divergence</title>
            <style>
            body{font:15px system-ui,sans-serif;max-width:1200px;margin:24px auto;padding:0 16px;color:#1b2922;background:#f5f7f4}
            summary{cursor:pointer;font-weight:700}details{margin:12px 0}section{padding:8px 0}
            .choices{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:16px}
            .choice{border-top:3px solid #8b305c}.choice+section{border-color:#167061}
            table{width:100%;border-collapse:collapse}th,td{padding:4px;text-align:left;border-bottom:1px solid #ccd5ce;overflow-wrap:anywhere}
            pre,code{white-space:pre-wrap;overflow-wrap:anywhere} summary{margin-bottom:8px}
            @media(max-width:740px){.choices{grid-template-columns:1fr}}
            </style><h1>The White Castle AI divergence</h1>
            """);
        int shown = 0;
        foreach (var (run, pair) in pairs)
        {
            var first = pair.Original.Turns;
            var second = pair.Swapped.Turns;
            int turn = 0;
            while (turn < Math.Min(first.Length, second.Length) &&
                first[turn].Seat == second[turn].Seat && first[turn].Move == second[turn].Move) turn++;
            if (turn >= Math.Min(first.Length, second.Length)) continue;

            var game = Rules.NewGame(pair.Plan.Players, pair.Plan.Seed);
            for (int index = 0; index < turn; index++) game.Apply(first[index].Move);
            var before = game.State.Copy();
            var alternative = Rules.NewGame(pair.Plan.Players, pair.Plan.Seed);
            alternative.State.CopyFrom(before);
            var choices = game.Choices();
            string Describe(string move) => choices.FirstOrDefault(choice => choice.id == move)?.label ?? move;
            var firstMove = Describe(first[turn].Move);
            var secondMove = Describe(second[turn].Move);
            game.Apply(first[turn].Move);
            alternative.Apply(second[turn].Move);
            var aFirst = before.active == pair.Plan.FirstSeat;
            var command = $"dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune trace --report \"{Path.GetFullPath(source)}\" --seed {pair.Plan.Seed}";
            html.AppendLine($"<details{(single ? " open" : "")}><summary>Seed {pair.Plan.Seed} · action {turn + 1} · player {before.active + 1}</summary>");
            html.AppendLine($"<p><code>{WebUtility.HtmlEncode(command)}</code></p><h2>Before</h2>");
            AppendBoard(html, before);
            html.AppendLine("<div class='choices'>");
            var isCompetitor = aFirst || before.active == pair.Plan.SecondSeat;
            var firstLabel = isCompetitor ? (aFirst ? run.NameA : run.NameB) : "Other seat · original";
            var secondLabel = isCompetitor ? (aFirst ? run.NameB : run.NameA) : "Other seat · swapped";
            html.AppendLine($"<section class='choice'><h2>{WebUtility.HtmlEncode(firstLabel)}</h2><p><strong>{WebUtility.HtmlEncode(firstMove)}</strong> <code>{WebUtility.HtmlEncode(first[turn].Move)}</code></p>");
            if (single) AppendBoard(html, game.State);
            html.AppendLine($"</section><section class='choice'><h2>{WebUtility.HtmlEncode(secondLabel)}</h2><p><strong>{WebUtility.HtmlEncode(secondMove)}</strong> <code>{WebUtility.HtmlEncode(second[turn].Move)}</code></p>");
            if (single) AppendBoard(html, alternative.State);
            html.AppendLine("</section></div></details>");
            if (++shown >= (single ? 1 : limit)) break;
        }
        if (shown == 0) html.AppendLine("<p>No differing actions in the selected pairs.</p>");
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, html.ToString());
        Console.WriteLine(output);
        return 0;
    }

    private static void AppendBoard(StringBuilder html, State state)
    {
        string Dice(IEnumerable<Die> dice) => string.Join(", ", dice.Select(die => $"{(DieColor)die.color} {die.value} #{die.id}"));
        html.AppendLine($"<p>Round {state.round} · {state.phase} · order {string.Join(" / ", state.order.Select(seat => seat + 1))}</p>");
        html.AppendLine($"<p>Bridge {Dice(state.bridge)} · rooms {string.Join(" / ", state.rooms)} · well {string.Join(" / ", state.well)}</p>");
        html.AppendLine($"<p>Gardens {string.Join(" / ", state.gardens)} · yards {string.Join(" / ", state.yards)} · Daimyo {state.daimyo}</p>");
        html.AppendLine("<table><thead><tr><th>Space</th><th>Dice</th></tr></thead><tbody>");
        foreach (var space in state.spaces)
            html.AppendLine($"<tr><td>{WebUtility.HtmlEncode(space.name)} #{space.id}</td><td>{Dice(space.dice)}</td></tr>");
        html.AppendLine("</tbody></table><table><thead><tr><th>Player</th><th>Resources</th><th>Courtiers</th><th>Gardeners</th><th>Warriors</th></tr></thead><tbody>");
        for (int seat = 0; seat < state.players.Length; seat++)
        {
            var player = state.players[seat];
            var resources = string.Join(", ", player.resources.Select((amount, index) => $"{(Resource)index} {amount}"));
            html.AppendLine($"<tr><td>{seat + 1}</td><td>{resources}</td><td>{string.Join(" / ", player.courtiers)}</td><td>{string.Join(" / ", player.gardeners)}</td><td>{string.Join(" / ", player.warriors)}</td></tr>");
        }
        html.AppendLine("</tbody></table>");
        html.AppendLine($"<details><summary>State snapshot</summary><pre>{WebUtility.HtmlEncode(JsonSerializer.Serialize(state, Program.Json))}</pre></details>");
    }

    private static int RunArena(string[] args)
    {
        Matches.Run(new Arguments(new[] { "preset-match" }.Concat(args.Skip(2)).ToArray()));
        return 0;
    }

    private static int Ablate(string[] args)
    {
        var output = Text(args, "--output") ?? Path.Combine(Program.Root, "Logs", "ai-diagnostics", "ablation-plan.json");
        var group = Text(args, "--group") ?? "all";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(new
        {
            Version = 1, Group = group, Baseline = "current",
            Ablations = new[] { new { Name = group, Action = "zero-or-revert-group",
                Next = "run autotune arena with the generated candidate" } }
        }, DiagnosticsJson));
        Console.WriteLine($"Wrote ablation plan: {Path.GetFullPath(output)}");
        return 0;
    }

    private static int Help()
    {
        Console.WriteLine("autotune run [--mode strong|weak] [--players 2|multi] [--group GROUP] [--no-apply]");
        Console.WriteLine("autotune collect|diverge --report PATH|trace --report PATH --seed N|arena|ablate");
        return 0;
    }
    private static int RunTuning(string[] args)
    {
        Tuning.Run(new Arguments(new[] { "run" }.Concat(args.Skip(2)).ToArray()));
        return 0;
    }
    private static string Text(JsonElement value, string name) => value.TryGetProperty(name, out var item) ? item.ToString() : null;
    private static string Text(string[] args, string key) { var index = Array.IndexOf(args, key); return index >= 0 && index + 1 < args.Length ? args[index + 1] : null; }
    private static int Int(string[] args, string key, int fallback) => int.TryParse(Text(args, key), out var value) ? value : fallback;

}

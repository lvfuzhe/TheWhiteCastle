using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace WhiteCastle.AiTools;

static class AiDiagnostics
{
    internal static int Run(string[] args)
    {
        var command = args.Length > 1 ? args[1] : "help";
        return command switch
        {
            "collect" => Collect(args),
            "diverge" => Diverge(args),
            "arena" => RunArena(args),
            "ablate" => Ablate(args),
            "run" => RunAuto(args),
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
        File.WriteAllText(output, JsonSerializer.Serialize(new { Version = 1, CreatedUtc = DateTime.UtcNow, Reports = rows }, Program.Json));
        Console.WriteLine($"Indexed {rows.Length} reports: {Path.GetFullPath(output)}");
        return 0;
    }

    private static int Diverge(string[] args)
    {
        var report = Text(args, "--report") ?? throw new ArgumentException("Specify --report.");
        var output = Text(args, "--output") ?? Path.ChangeExtension(report, ".divergence.html");
        using var document = JsonDocument.Parse(File.ReadAllText(report));
        var html = new StringBuilder("<!doctype html><meta charset='utf-8'><title>The White Castle AI divergence</title><style>body{font:15px system-ui;background:#182126;color:#e9f0f2;padding:24px}pre{white-space:pre-wrap;background:#243238;padding:14px;border-radius:8px}details{margin:12px 0}</style>");
        html.Append("<h1>The White Castle AI report</h1><p>").Append(System.Net.WebUtility.HtmlEncode(report)).AppendLine("</p>");
        AppendArrays(document.RootElement, html, 0);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, html.ToString());
        Console.WriteLine(Path.GetFullPath(output));
        return 0;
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
        var names = new[] { "score", "immediate", "opportunity", "nextMoveRisk", "opponentSupply", "opponentCost", "forecast", "search" };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(new { Version = 1, Group = group, Baseline = "current", Ablations = names.Select(name => new { Name = name, Action = "zero-or-revert-group", Next = "run autotune arena with the generated candidate" }) }, Program.Json));
        Console.WriteLine($"Wrote ablation plan: {Path.GetFullPath(output)}");
        return 0;
    }

    private static int Help() { Console.WriteLine("autotune run|collect|diverge --report PATH|arena|ablate"); return 0; }
    private static int RunAuto(string[] args)
    {
        Tuning.Auto(new Arguments(new[] { "auto" }.Concat(args.Skip(2)).ToArray()));
        return 0;
    }
    private static string Text(JsonElement value, string name) => value.TryGetProperty(name, out var item) ? item.ToString() : null;
    private static string Text(string[] args, string key) { var index = Array.IndexOf(args, key); return index + 1 < args.Length ? args[index + 1] : null; }
    private static int Int(string[] args, string key, int fallback) => int.TryParse(Text(args, key), out var value) ? value : fallback;

    private static void AppendArrays(JsonElement element, StringBuilder html, int depth)
    {
        if (depth > 4) return;
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Array && (property.Name.Contains("Pair", StringComparison.OrdinalIgnoreCase) || property.Name.Contains("Game", StringComparison.OrdinalIgnoreCase) || property.Name.Contains("Turn", StringComparison.OrdinalIgnoreCase)))
                {
                    html.Append("<details open><summary>").Append(property.Name).Append(" (").Append(property.Value.GetArrayLength()).AppendLine(")</summary>");
                    var index = 0;
                    foreach (var item in property.Value.EnumerateArray().Take(12)) html.Append("<h3>Item ").Append(++index).AppendLine("</h3><pre>").Append(System.Net.WebUtility.HtmlEncode(item.GetRawText())).AppendLine("</pre>");
                    html.AppendLine("</details>");
                }
                AppendArrays(property.Value, html, depth + 1);
            }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray().Take(8)) AppendArrays(item, html, depth + 1);
    }
}

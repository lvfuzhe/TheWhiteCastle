using System;
using System.IO;
using System.Linq;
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
            "diverge" or "trace" => MatchTrace.Write(args),
            "root-compare" => RootComparison.Run(new Arguments(args.Skip(1).ToArray())),
            "chain-compare" => ChainComparison.Run(new Arguments(args.Skip(1).ToArray())),
            "chain-review" => ChainReview.Run(new Arguments(args.Skip(1).ToArray())),
            "chain-recheck" => ChainRecheck.Run(new Arguments(args.Skip(1).ToArray())),
            "fourth-hand-compare" => FourthHandComparison.Run(new Arguments(args.Skip(1).ToArray())),
            "fourth-hand-hints" => FourthHandHints.Run(new Arguments(args.Skip(1).ToArray())),
            "fourth-hand-timing" => FourthHandTiming.Run(new Arguments(args.Skip(1).ToArray())),
            "arena" => RunArena(args),
            "ablate" => Ablate(args),
            "run" => RunTuning(args),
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

    private static int RunArena(string[] args)
    {
        Matches.Run(new Arguments(new[] { "preset-match" }.Concat(args.Skip(2)).ToArray()), progress:true);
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
        Console.WriteLine("autotune collect|arena|ablate");
        Console.WriteLine("autotune trace|diverge --report PATH [--output PATH]");
        Console.WriteLine("autotune root-compare --report PATH [--comparison 1] [--positions 32] [--first-divergence] [--iterations N] [--jobs 1] [--output PATH]");
        Console.WriteLine("autotune chain-compare --report PATH [--iterations N] [--placement-differences] [--jobs 1] [--output PATH]");
        Console.WriteLine("autotune chain-review --report PATH [--alternatives 1|2] [--include-agreements] [--jobs 1] [--output PATH]");
        Console.WriteLine("autotune chain-recheck --report PATH [--roots PATH] [--terminal | --terminal-iterations 0..64] [--jobs 1] [--output PATH]");
        Console.WriteLine("autotune fourth-hand-compare --report PATH [--report PATH ...] [--compact-last-hand-key] [--jobs 1] [--output PATH]");
        Console.WriteLine("autotune fourth-hand-hints --report PATH [--report PATH ...] [--baseline-iterations N --baseline-iterations M | --placement-iterations N [--proof-nodes N]] [--jobs 1] [--output PATH]");
        Console.WriteLine("autotune fourth-hand-timing --report PATH [--report PATH ...] [--seed N ...] [--mcts-milliseconds 5000] [--jobs 1] [--output PATH]");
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

using System.Text.Json;
using System.Text.Json.Serialization;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class Program
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields=true, WriteIndented=true, IgnoreReadOnlyProperties=true,
        Converters={ new PresetJsonConverter() }
    };
    internal static readonly string Root = FindRoot();
    internal static readonly CancellationTokenSource Stop = new();
    static readonly Lazy<CastleDuelModel> DuelPolicy = new(() => ReadDuelModel("policy"));
    static readonly Lazy<CastleDuelModel> DuelValue = new(() => ReadDuelModel("value"));
    static readonly Lazy<CastleDuelModel> Hand13Policy = new(() => ReadDuelModel("hand13-policy"));

    static int Main(string[] argv)
    {
        Console.CancelKeyPress += (_,signal) => { signal.Cancel=true; Stop.Cancel(); };
        try
        {
            var args = new Arguments(argv);
            switch (args.Command)
            {
                case "check":
                    args.Done();
                    Checks.Run();
                    break;
                case "match":
                case "preset-match":
                    Matches.Run(args,progress:true);
                    break;
                case "autotune":
                    return AiDiagnostics.Run(argv);
                case "duel-data":
                    DuelTraining.Run(args);
                    break;
                case "duel-eval":
                    DuelEvaluation.Run(args);
                    break;
                case "public-duel-train":
                    PublicDuelTraining.Run(args);
                    break;
                case "apply":
                    string path = args.RequiredPosition("report path");
                    args.Done();
                    Tuning.Apply(path);
                    break;
                default:
                    Console.WriteLine("WhiteCastle.Ai: check | match | preset-match | duel-data | duel-eval | public-duel-train | autotune run|collect|diverge|trace|arena|ablate | apply REPORT");
                    return argv.Length == 0 || args.Command is "help" or "--help" ? 0 : 2;
            }
            return 0;
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("Canceled. Completed reports remain on disk."); return 130; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static string FindRoot()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            for (var path = new DirectoryInfo(start); path != null; path = path.Parent)
                if (File.Exists(Path.Combine(path.FullName,"tools","WhiteCastle.Ai","WhiteCastle.Ai.csproj"))) return path.FullName;
        throw new DirectoryNotFoundException("White Castle project root.");
    }

    internal static string PresetPath(string key)
    {
        if (key is not ("weak-2p" or "weak-multi" or "strong-2p" or "strong-multi"))
            throw new ArgumentException("Unknown preset: " + key);
        return Path.Combine(Root,"assets","Resources","AI",key+".json");
    }
    internal static AiPreset Current(string key) => ReadPreset(File.ReadAllText(PresetPath(key)),key);
    internal static AiPreset ReadPreset(string json,string expected = null)
    {
        var preset=JsonSerializer.Deserialize<AiPreset>(json,Json);
        if (preset == null) throw new InvalidDataException("Empty AI preset.");
        preset.Validate(expected ?? preset.id);
        return preset;
    }
    internal static void ConfigureDuelModels(AiPreset preset)
    {
        if (preset.duelSearchMilliseconds>0)
        {
            preset.LoadDuelModels(DuelPolicy.Value,DuelValue.Value);
            if (preset.duelHand13Policy) preset.LoadHand13Policy(Hand13Policy.Value);
        }
        else if (preset.publicDuelPolicy) preset.LoadDuelPolicy(DuelPolicy.Value);
    }
    static CastleDuelModel ReadDuelModel(string name) =>
        Read<CastleDuelModel>(Path.Combine(Root,"assets","Resources","AI","duel-"+name+".json"));
    internal static bool Equal(AiPreset a,AiPreset b) => JsonSerializer.Serialize(a,Json)==JsonSerializer.Serialize(b,Json);
    internal static T Read<T>(string path)
    {
        using var file=File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(file,Json) ?? throw new InvalidDataException("Empty report: "+path);
    }
    internal static string Save<T>(T data,string folder,string stem,string destination = null)
    {
        string path=Path.GetFullPath(destination ?? Path.Combine(Root,"Logs",folder,stem+"-"+
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")[..8]+".json"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicWrite(path,data);
        Console.WriteLine("Report: "+path);
        return path;
    }
    internal static void AtomicWrite<T>(string path,T data)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var file=new FileStream(temp,FileMode.CreateNew))
            {
                JsonSerializer.Serialize(file,data,Json);
                file.Flush(true);
            }
            File.Move(temp,path,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

sealed class PresetJsonConverter : JsonConverter<AiPreset>
{
    static readonly JsonSerializerOptions Fields = new() { IncludeFields=true, IgnoreReadOnlyProperties=true };
    static readonly string[] ArchivedFields = {
        "fourthHandMctsMilliseconds", "retainFourthHandImprovement", "compactLastHandKey", "orderFourthHandPlacements",
        "duelProgressiveWiden", "duelPriorBudgetPercent"
    };

    public override AiPreset Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
    {
        using var document=JsonDocument.ParseValue(ref reader);
        var record=document.RootElement;
        foreach (string name in ArchivedFields)
            if (record.TryGetProperty(name,out var value) && !Disabled(value)) RejectArchivedField(name);
        if (record.TryGetProperty("placementPolicy",out var policy) && policy.ValueKind != JsonValueKind.Null &&
            !(policy.ValueKind == JsonValueKind.Object && policy.TryGetProperty("strength",out var strength) && IsZero(strength)))
            RejectArchivedField("placementPolicy");
        var preset=record.Deserialize<AiPreset>(Fields);
        RequireFields<AiPreset>(record,name=>name is nameof(AiPreset.rounds) or nameof(AiPreset.finalRoundIterations) or
            nameof(AiPreset.finalRoundMilliseconds) or nameof(AiPreset.finalRoundSearch) or nameof(AiPreset.duelSearchMilliseconds) or
            nameof(AiPreset.duelMidgameMilliseconds) or nameof(AiPreset.duelRoundEndMilliseconds) or nameof(AiPreset.duelWidenMilliseconds) or
            nameof(AiPreset.duelMidgameStartHand) or nameof(AiPreset.duelOpeningPriorLastHand) or nameof(AiPreset.duelEarlyPlacementWidth) or
            nameof(AiPreset.duelOrdering) or nameof(AiPreset.duelHeuristicLeaves) or nameof(AiPreset.duelOpeningPriorOnly) or
            nameof(AiPreset.duelDraftSearch) or
            nameof(AiPreset.duelSelfishPrior) or nameof(AiPreset.duelSelfishPriorStartHand) or nameof(AiPreset.duelHand13Policy) or
            nameof(AiPreset.duelCandidateMcts) or nameof(AiPreset.duelNarrowFifthHand) or nameof(AiPreset.duelHand16ProofMilliseconds) or
            nameof(AiPreset.publicDuelSearch) or
            nameof(AiPreset.publicDuelPolicy) or nameof(AiPreset.publicDuelValue));
        if (preset.version == 1)
        {
            // Keep the shared legacy fields and supply the new round weights.
            RequireFields<AiRoundWeights>(record,name=>name==nameof(AiRoundWeights.score) || OptionalRoundField(name));
            var round=record.Deserialize<AiRoundWeights>(Fields);
            round.score=1;
            preset.rounds=Enumerable.Range(0,State.RoundCount).Select(index =>
            {
                var copy=round.Copy();
                copy.warrior=AiPreset.DefaultWarriorWeight(index+1);
                return copy;
            }).ToArray();
            preset.version=AiPreset.CurrentVersion;
        }
        else
        {
            if (!record.TryGetProperty(nameof(AiPreset.rounds),out var rounds) || rounds.ValueKind!=JsonValueKind.Array)
                throw new InvalidDataException("AI preset must have round weights.");
            int roundIndex=0;
            foreach (var roundRecord in rounds.EnumerateArray())
            {
                RequireFields<AiRoundWeights>(roundRecord,OptionalRoundField);
                if (!roundRecord.TryGetProperty(nameof(AiRoundWeights.warrior),out _))
                    preset.rounds[roundIndex].warrior=AiPreset.DefaultWarriorWeight(roundIndex+1);
                roundIndex++;
            }
        }
        preset.Validate(preset.id);
        Program.ConfigureDuelModels(preset);
        return preset;
    }

    static bool Disabled(JsonElement value) => value.ValueKind is JsonValueKind.Null or JsonValueKind.False || IsZero(value);

    static bool IsZero(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && number == 0;

    static void RejectArchivedField(string name) =>
        throw new JsonException($"Preset enables archived AI experiment '{name}'. Use the experiment's source revision to rerun it.");

    static bool OptionalRoundField(string name) => name is nameof(AiRoundWeights.warrior) or nameof(AiRoundWeights.sealRetention) or
        nameof(AiRoundWeights.actionChain) or nameof(AiRoundWeights.gardenIncome) or
        nameof(AiRoundWeights.opponentPlacement) or nameof(AiRoundWeights.deployment) or
        nameof(AiRoundWeights.inventoryUse) or nameof(AiRoundWeights.lanternGrowth) or nameof(AiRoundWeights.chainPaymentPenalty) or
        nameof(AiRoundWeights.heron);

    static void RequireFields<T>(JsonElement record,Func<string,bool> omit = null)
    {
        foreach (var field in typeof(T).GetFields().Where(field=>!field.IsStatic))
            if (omit?.Invoke(field.Name)!=true && !record.TryGetProperty(field.Name,out _))
                throw new InvalidDataException("Missing preset field: "+field.Name);
    }

    public override void Write(Utf8JsonWriter writer,AiPreset value,JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer,value,Fields);
}

sealed class Arguments
{
    readonly Dictionary<string,List<string>> options = new();
    readonly Queue<string> positions = new();
    static readonly HashSet<string> Flags = new() { "no-apply","promotion-report","wide-policy","hard-value",
        "win-value","hand13-policy","unlimited-duel","cap-duel-boundary","cap-duel-exact","game-actions" };
    public string Command { get; }
    public Arguments(string[] args)
    {
        Command=args.FirstOrDefault();
        for (int i=1;i<args.Length;i++)
        {
            if (!args[i].StartsWith("--")) { positions.Enqueue(args[i]); continue; }
            var key=args[i][2..];
            string value="true";
            if (!Flags.Contains(key))
            {
                if (++i >= args.Length || args[i].StartsWith("--")) throw new ArgumentException("Missing value: --"+key);
                value=args[i];
            }
            if (!options.TryGetValue(key,out var values)) options.Add(key,values=new());
            values.Add(value);
        }
    }
    public string Position() => positions.TryDequeue(out var value) ? value : null;
    public string RequiredPosition(string description) => Position() ?? throw new ArgumentException("Expected "+description);
    public string[] Many(string key) => options.Remove(key,out var values) ? values.ToArray() : Array.Empty<string>();
    public string Text(string key,string fallback = null) => Many(key).SingleOrDefault() ?? fallback;
    public bool Flag(string key) => Text(key) != null;
    public int Int(string key,int value,int min,int max)
    {
        string text=Text(key);
        if (text == null) return value;
        if (!int.TryParse(text,out value) || value < min || value > max) throw new ArgumentException("Invalid --"+key+": "+text);
        return value;
    }
    public void Done()
    {
        if (options.Count > 0 || positions.Count > 0)
            throw new ArgumentException("Unknown arguments: "+string.Join(" ",options.Keys.Select(key=>"--"+key).Concat(positions)));
    }
}

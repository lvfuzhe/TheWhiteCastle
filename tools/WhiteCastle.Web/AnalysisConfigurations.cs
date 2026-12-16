using System.Text.Json;

namespace WhiteCastle.Web;

sealed record SaveConfigurationRequest(int Revision, string Name, SetupRequest Setup, PositionEdits Edits = null, int[] Path = null);
sealed record LoadConfigurationRequest(int Revision, Guid Id);
sealed record ConfigurationInfo(Guid Id, string Name, DateTimeOffset SavedAt, int Hand, bool RoundEnd = false);
sealed record LoadedConfiguration(PositionView Position, SetupRequest Setup);
sealed record SavedConfiguration(int Version, ConfigurationInfo Info, State State, int[] BridgeBeforePlacement, SetupRequest Setup,
    bool SimplifyCourtierActions = true, bool CollapseEquivalentCourtierChoices = true);

sealed class AnalysisConfigurations(string directory, ILogger<AnalysisConfigurations> logger)
{
    const int CurrentVersion = 1;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        IncludeFields = true,
        IgnoreReadOnlyProperties = true,
        WriteIndented = true
    };

    public ConfigurationInfo[] List()
    {
        try
        {
            if (!Directory.Exists(directory)) return [];
            var profiles = new List<ConfigurationInfo>();
            foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) continue;
                try
                {
                    var saved = ReadFile(id);
                    profiles.Add(saved.Info with { RoundEnd = saved.State.phase == Phase.RoundEnd });
                }
                catch (Exception error) when (error is JsonException or InvalidDataException or IOException)
                {
                    logger.LogWarning(error, "Could not read analysis configuration {Id}.", id);
                }
            }
            return profiles.OrderByDescending(profile => profile.SavedAt).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("无法读取本机的分析配置。", error);
        }
    }

    public ConfigurationInfo Save(string name, State state, int[] bridgeBeforePlacement, SetupRequest setup,
        bool simplifyCourtierActions, bool collapseEquivalentCourtierChoices)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 64)
            throw new ArgumentException("请输入 1–64 个字符的配置名称。");
        var info = new ConfigurationInfo(Guid.NewGuid(), name, DateTimeOffset.UtcNow, PositionEditor.Hand(state),
            state.phase == Phase.RoundEnd);
        var path = PathFor(info.Id);
        var temporary = path + ".part";
        try
        {
            Directory.CreateDirectory(directory);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, new SavedConfiguration(CurrentVersion, info, state, bridgeBeforePlacement, setup,
                    simplifyCourtierActions, collapseEquivalentCourtierChoices), Json);
            File.Move(temporary, path);
            return info;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(cleanupError, "Could not remove unfinished analysis configuration {Id}.", info.Id);
            }
            throw new InvalidOperationException("无法写入本机的分析配置。", error);
        }
    }

    public SavedConfiguration Load(Guid id)
    {
        try { return ReadFile(id); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidOperationException("找不到这份分析配置。", error);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("无法载入这份分析配置。文件可能已损坏或版本不兼容。", error);
        }
    }

    SavedConfiguration ReadFile(Guid id)
    {
        using var file = File.OpenRead(PathFor(id));
        var saved = JsonSerializer.Deserialize<SavedConfiguration>(file, Json);
        if (saved == null || saved.Version != CurrentVersion || saved.Info?.Id != id ||
            string.IsNullOrWhiteSpace(saved.Info.Name) || saved.State?.players?.Length != 2 || saved.Setup == null || saved.Setup.Hand is < 0 or > 18)
            throw new InvalidDataException("Invalid analysis configuration.");
        return saved;
    }

    string PathFor(Guid id) => Path.Combine(directory, id.ToString("N") + ".json");
}

using System.IO.Compression;
using System.Text.Json;

namespace WhiteCastle.Web;

sealed record SearchSettings(string OwnStrategy, string OpponentStrategy, TreeOptions Options, int Samples);
sealed record SaveSearchRequest(int Revision, string Name, SetupRequest Setup, SearchSettings Settings, int[] Path);
sealed record LoadSearchRequest(int Revision, Guid Id);
sealed record SearchInfo(Guid Id, string Name, DateTimeOffset SavedAt, int Hand, long Samples, bool RoundEnd = false);
sealed record LoadedSearch(PositionView Position, SetupRequest Setup, SearchSettings Settings, TreeView Tree);
sealed record SearchArchive(State State, int[] BridgeBeforePlacement, SetupRequest Setup, SearchSettings Settings,
    int[] Path, CastleAnalysisTree.Checkpoint Checkpoint);

sealed class SearchArchives(string directory, string presetSignature, ILogger<SearchArchives> logger)
{
    // Bump when rules or search change the checkpoint format.
    const int CurrentVersion = 13;
    const int FixedRewardVersion = 13;
    const int TwoFloorGateVersion = 11;
    const int CollapsedCourtierVersion = 7;
    const int CourtierOrderVersion = 4;
    const int UncompressedVersion = 2;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        IncludeFields = true,
        IgnoreReadOnlyProperties = true
    };
    sealed record Header(int Version, string Preset, SearchInfo Info);

    public SearchInfo[] List()
    {
        var archives = new List<SearchInfo>();
        try
        {
            if (!Directory.Exists(directory)) return [];
            foreach (var path in Directory.EnumerateDirectories(directory))
            {
                if (!Guid.TryParseExact(Path.GetFileName(path), "N", out var id)) continue;
                try { archives.Add(ReadHeader(path, id).Info); }
                catch (Exception error) when (error is JsonException or InvalidDataException or IOException)
                {
                    logger.LogWarning(error, "Could not read search archive {Id}.", id);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("无法读取本机的搜索存档。", error);
        }
        return archives.OrderByDescending(archive => archive.SavedAt).ToArray();
    }

    public SearchInfo Save(string name, long samples, SearchArchive archive)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 64)
            throw new ArgumentException("请输入 1–64 个字符的搜索名称。");
        var info = new SearchInfo(Guid.NewGuid(), name, DateTimeOffset.UtcNow, PositionEditor.Hand(archive.State), samples,
            archive.State.phase == Phase.RoundEnd);
        var path = PathFor(info.Id);
        var temporary = path + ".part";
        try
        {
            Directory.CreateDirectory(temporary);
            using (var file = File.Create(Path.Combine(temporary, "tree.json.gz")))
            using (var compressed = new GZipStream(file, CompressionLevel.Fastest))
                JsonSerializer.Serialize(compressed, archive, Json);
            using (var file = File.Create(Path.Combine(temporary, "info.json")))
                JsonSerializer.Serialize(file, new Header(CurrentVersion, presetSignature, info), Json);
            Directory.Move(temporary, path);
            return info;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true); }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(cleanupError, "Could not remove unfinished search archive {Id}.", info.Id);
            }
            throw new InvalidOperationException("无法写入本机的搜索存档。", error);
        }
    }

    public SearchArchive Load(Guid id)
    {
        var path = PathFor(id);
        try
        {
            var header = ReadHeader(path, id);
            if (header.Version is < UncompressedVersion or > CurrentVersion || header.Preset != presetSignature)
                throw new InvalidOperationException("搜索存档与当前规则或弱档参数版本不兼容。");
            using var file = File.OpenRead(Path.Combine(path, "tree.json.gz"));
            using var compressed = new GZipStream(file, CompressionMode.Decompress);
            var archive = JsonSerializer.Deserialize<SearchArchive>(compressed, Json);
            if (archive?.State?.players?.Length != 2 || archive.Setup == null || archive.Settings == null ||
                archive.Path == null || archive.Checkpoint == null)
                throw new InvalidDataException("Invalid search archive contents.");
            if (header.Version < CourtierOrderVersion && archive.Checkpoint.SimplifyCourtierActions)
                throw new InvalidOperationException("这份搜索存档使用旧的家臣结算顺序，请重新搜索。");
            if (header.Version < CollapsedCourtierVersion && archive.Checkpoint.CollapseEquivalentCourtierChoices)
                throw new InvalidOperationException("这份搜索存档使用旧的家臣晋升分支，请重新搜索。");
            archive.Checkpoint.UpgradeGateClimbs = header.Version < TwoFloorGateVersion && archive.Checkpoint.SimplifyCourtierActions;
            archive.Checkpoint.LegacyCappedCardGains |= header.Version < FixedRewardVersion;
            return archive;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidOperationException("找不到这份搜索存档。", error);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("无法读取这份搜索存档。", error);
        }
    }

    string PathFor(Guid id) => Path.Combine(directory, id.ToString("N"));

    static Header ReadHeader(string path, Guid id)
    {
        using var file = File.OpenRead(Path.Combine(path, "info.json"));
        var header = JsonSerializer.Deserialize<Header>(file, Json);
        if (header?.Info?.Id != id || string.IsNullOrWhiteSpace(header.Info.Name))
            throw new InvalidDataException("Invalid search archive header.");
        return header;
    }
}

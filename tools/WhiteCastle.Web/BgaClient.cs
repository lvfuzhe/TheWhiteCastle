using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace WhiteCastle.Web;

sealed record BgaImportRequest(int Revision, string Url, string Username, string Password, bool? RememberPassword = null);
sealed record BgaImportResult(string Table, int Seed, PositionView Position);
sealed class BgaAccessException(string message) : InvalidOperationException(message);

sealed class BgaClient : IDisposable
{
    static readonly Uri Origin = new("https://boardgamearena.com");
    static readonly Regex TokenPattern = new("""\brequestToken\s*:\s*['"]([^'"]+)['"]""");
    static readonly Regex SnapshotPattern = new("""\{\s*"players"\s*:\s*\{""");
    const string AccessError = "BGA 拒绝读取这场对局，请检查桌号及访问权限。";
    readonly HttpClient http;
    Uri accountOrigin;
    string accountToken;

    public static string TableId(string link)
    {
        if (link?.Length > 2048 || !Uri.TryCreate(link?.Trim(), UriKind.Absolute, out var url) ||
            !IsBga(url) || !Regex.IsMatch(url.AbsolutePath.TrimEnd('/'),
                @"^/(?:table|tableview|thewhitecastle|[0-9]+/thewhitecastle)$") ||
            !QueryHelpers.ParseQuery(url.Query).TryGetValue("table", out var ids) ||
            ids.Count != 1 || !Regex.IsMatch(ids[0], @"\A[1-9][0-9]{0,17}\z"))
            throw new ArgumentException("请输入包含有效桌号的 BGA 对局链接。");
        return ids[0];
    }

    public async Task Login(string username, string password, CancellationToken ct)
    {
        var (origin, token) = await LoadSession(Origin, ct);
        using var login = await Api(origin, token, "/account/auth/loginUserWithPassword.html", ct,
            ("username", username), ("password", password), ("remember_me", "false"), ("request_token", token));
        if (!login.RootElement.TryGetProperty("success", out var success) ||
            success.ValueKind != JsonValueKind.True && success.ToString() != "1")
            throw new InvalidOperationException("BGA 登录失败，请检查账号、密码或账号验证状态。");
        (accountOrigin, accountToken) = await LoadSession(origin, ct);
    }

    public async Task<Rules> Read(string table, int seed, CancellationToken ct)
    {
        using var info = await Api(accountOrigin, accountToken, "/table/table/tableinfos.html", ct, ("id", table));
        var data = info.RootElement;
        if (data.String("id") != table || data.String("game_name") != "thewhitecastle")
            throw new InvalidOperationException("请选择姬路城双人对局。");
        if (data.String("status") is not ("play" or "asyncplay"))
            throw new InvalidOperationException("请选择可访问且正在进行的姬路城对局。");
        int server = data.Number("gameserver");
        if (server <= 0) throw new InvalidOperationException("BGA 未返回有效的游戏服务器。");

        string gamePath = FormattableString.Invariant($"/{server}/thewhitecastle");
        var (gamePage, page) = await Get(new Uri(accountOrigin, gamePath + "?table=" + table), ct, game: true);
        using var snapshot = Snapshot(page);
        var phase = snapshot.RootElement.GetProperty("gamestate").Number("id");
        BgaPosition.CheckStage(phase);
        if (phase is 15 or 20)
            return BgaPosition.Read(snapshot.RootElement, default, seed);

        var origin = new Uri(gamePage.GetLeftPart(UriPartial.Authority));
        using var history = await Api(origin, FindToken(page), gamePath + "/thewhitecastle/notificationHistory.html", ct,
            ("table", table), ("from", "1"), ("privateinc", "0"), ("history", "1"));
        return BgaPosition.Read(snapshot.RootElement, history.RootElement.GetProperty("data"), seed);
    }

    async Task<(Uri Origin, string Token)> LoadSession(Uri origin, CancellationToken ct)
    {
        var (uri, page) = await Get(new Uri(origin, "/account"), ct);
        return (new Uri(uri.GetLeftPart(UriPartial.Authority)), FindToken(page));
    }

    static string FindToken(string page)
    {
        var match = TokenPattern.Match(page);
        if (!match.Success) throw new InvalidOperationException("BGA 未返回登录会话，请重试。");
        return match.Groups[1].Value;
    }

    async Task<JsonDocument> Api(Uri origin, string token, string path, CancellationToken ct,
        params (string Key, string Value)[] form)
    {
        using var body = new FormUrlEncodedContent(form.Select(pair => KeyValuePair.Create(pair.Key, pair.Value)));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, path)) { Content = body };
        request.Headers.TryAddWithoutValidation("X-Request-Token", token);
        using var response = await http.SendAsync(request, ct);
        bool login = path.StartsWith("/account/", StringComparison.Ordinal);
        if (!login && IsAccessResponse(response)) throw new BgaAccessException(AccessError);
        response.EnsureSuccessStatusCode();
        string content = await response.Content.ReadAsStringAsync(ct);
        if (!login && content.TrimStart().StartsWith('<')) throw new BgaAccessException(AccessError);
        using var result = JsonDocument.Parse(content);
        if (!result.RootElement.TryGetProperty("status", out var status) || status.ToString() != "1")
        {
            if (login) throw new InvalidOperationException("BGA 登录失败，请检查账号、密码或账号验证状态。");
            throw new BgaAccessException(AccessError);
        }
        return JsonDocument.Parse(result.RootElement.GetProperty("data").GetRawText());
    }

    static bool IsAccessResponse(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
        (int)response.StatusCode is >= 300 and < 400;

    async Task<(Uri Uri, string Page)> Get(Uri uri, CancellationToken ct, bool game = false)
    {
        for (int redirects = 0; redirects < 5; redirects++)
        {
            using var response = await http.GetAsync(uri, ct);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri next)
            {
                uri = new Uri(uri, next);
                if (!IsBga(uri)) break;
                continue;
            }
            if (game && IsAccessResponse(response)) throw new BgaAccessException(AccessError);
            response.EnsureSuccessStatusCode();
            return (uri, await response.Content.ReadAsStringAsync(ct));
        }
        throw new InvalidOperationException("BGA 返回了无法读取的对局地址。");
    }

    static JsonDocument Snapshot(string page)
    {
        foreach (Match match in SnapshotPattern.Matches(page))
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(page.AsSpan(match.Index).ToString()));
            JsonDocument candidate;
            try
            {
                if (!JsonDocument.TryParseValue(ref reader, out candidate)) continue;
            }
            catch (JsonException) { continue; }
            if (candidate.RootElement.TryGetProperty("castleRooms", out _) &&
                candidate.RootElement.TryGetProperty("gamestate", out _))
                return candidate;
            candidate.Dispose();
        }
        throw new BgaAccessException("BGA 未提供游戏盘面，请确认该账号可以查看这场对局。");
    }

    static bool IsBga(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.IdnHost == "boardgamearena.com" || uri.IdnHost.EndsWith(".boardgamearena.com", StringComparison.Ordinal));

    public BgaClient(HttpMessageHandler handler = null)
    {
        http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            CookieContainer = new CookieContainer()
        });
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
    }
    public void Dispose() => http.Dispose();
}

static class BgaJson
{
    public static string String(this JsonElement element, string name) => element.GetProperty(name).ToString();
    public static int Number(this JsonElement element, string name) =>
        int.Parse(element.String(name), CultureInfo.InvariantCulture);
}

using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.FileProviders;
using WhiteCastle.Web;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5077");

using var presetFile = typeof(Program).Assembly.GetManifestResourceStream("weak-2p.json");
var presetSignature = Convert.ToHexString(SHA256.HashData(presetFile));
presetFile.Position = 0;
var preset = JsonSerializer.Deserialize<WhiteCastle.AiPreset>(presetFile, new JsonSerializerOptions { IncludeFields = true });
var configurationDirectory = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "../../UserSettings/AnalysisConfigurations"));
var searchDirectory = Path.Combine(Path.GetDirectoryName(configurationDirectory), "AnalysisSearches");
var bgaDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "TheWhiteCastle", "Analysis", "Bga");
var loginKeys = new DirectoryInfo(Path.Combine(bgaDirectory, "keys"));
if (OperatingSystem.IsWindows()) loginKeys.Create();
else Directory.CreateDirectory(loginKeys.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
var protection = builder.Services.AddDataProtection().SetApplicationName("TheWhiteCastle.Analysis")
    .PersistKeysToFileSystem(loginKeys);
if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
builder.Services.AddSingleton(sp => new BgaLogin(Path.Combine(bgaDirectory, "login"),
    sp.GetRequiredService<IDataProtectionProvider>().CreateProtector("BgaLogin"), () => new BgaClient()));
builder.Services.AddSingleton(sp => new AnalysisConfigurations(configurationDirectory, sp.GetRequiredService<ILogger<AnalysisConfigurations>>()));
builder.Services.AddSingleton(sp => new SearchArchives(searchDirectory, presetSignature, sp.GetRequiredService<ILogger<SearchArchives>>()));
builder.Services.AddSingleton(sp => new AnalysisWorkspace(preset, sp.GetRequiredService<AnalysisConfigurations>(),
    sp.GetRequiredService<SearchArchives>()));

var app = builder.Build();
var wireJson = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var assets = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "../../assets/Resources/Bga"));
app.UseDefaultFiles();
app.UseStaticFiles();
foreach (string folder in new[] { "cards", "components" })
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(Path.Combine(assets, folder, "base")),
        RequestPath = "/art/" + folder + "/base"
    });
var boardArt = Path.Combine(assets, "original", "img");
app.MapGet("/art/board/main.jpg", () => Results.File(Path.Combine(boardArt, "twc-main-board.jpg"), "image/jpeg"));
app.MapGet("/art/board/round.png", () => Results.File(Path.Combine(boardArt, "twc-round-marker.png"), "image/png"));

app.MapGet("/api/memory", () => new { workingSetBytes = Environment.WorkingSet });
app.MapGet("/api/catalog", () => PositionEditor.CatalogView());
app.MapGet("/api/position", (AnalysisWorkspace workspace) => workspace.View());
app.MapPost("/api/setup", (SetupRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.Setup(request)));
app.MapPost("/api/position", (PositionEdits edits, AnalysisWorkspace workspace) =>
    Edit(() => workspace.ApplyEdits(edits)));
app.MapPost("/api/position/stage", (StagePreviewRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.PreviewStage(request)));
app.MapGet("/api/bga/login", (BgaLogin login, HttpContext context) =>
    BgaLocal(context, () => login.Update(null, false, context.RequestAborted)));
app.MapPost("/api/bga/login/remember", (BgaRememberPassword request, BgaLogin login, HttpContext context) =>
    BgaLocal(context, () => login.Update(request.RememberPassword, false, context.RequestAborted)));
app.MapPost("/api/bga/login/forget", (BgaLogin login, HttpContext context) =>
    BgaLocal(context, () => login.Update(null, true, context.RequestAborted)));
app.MapPost("/api/bga/import", (BgaImportRequest request, AnalysisWorkspace workspace, BgaLogin login, HttpContext context) =>
    BgaLocal(context, () => workspace.ImportBga(request, login, context.RequestAborted)));

static async Task<IResult> BgaLocal<T>(HttpContext context, Func<Task<T>> request)
{
    context.Response.Headers.CacheControl = "no-store";
    var host = context.Request.Host.Host;
    var origin = context.Request.Headers.Origin;
    if (context.Connection.RemoteIpAddress is not { } address || !System.Net.IPAddress.IsLoopback(address) ||
        (!string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) &&
            !(System.Net.IPAddress.TryParse(host, out var hostAddress) && System.Net.IPAddress.IsLoopback(hostAddress))) ||
        (origin.Count != 0 && !string.Equals(origin.ToString(), context.Request.Scheme + "://" + context.Request.Host,
            StringComparison.OrdinalIgnoreCase)))
        return Results.StatusCode(403);
    try { return Results.Ok(await request()); }
    catch (Exception error) when (error is ArgumentException or InvalidOperationException)
    {
        return Results.BadRequest(new { error = error.Message });
    }
}
app.MapGet("/api/configurations", (AnalysisConfigurations configurations) => Edit(configurations.List));
app.MapPost("/api/configurations", (SaveConfigurationRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.SaveConfiguration(request)));
app.MapPost("/api/configurations/load", (LoadConfigurationRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.LoadConfiguration(request)));
app.MapPost("/api/tree", (TreeRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.Inspect(request)));
app.MapPost("/api/tree/roll", (RoundRollRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.SetRoundRoll(request)));
app.MapPost("/api/tree/branch", (TreeBranchRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.SetBranchClosed(request)));
app.MapPost("/api/tree/placement-filter", (PlacementFilterRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.SetPlacementFilter(request)));
app.MapPost("/api/tree/branch/close-below", (TreeBranchRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.SetBranchClosed(request with { Closed = true, CloseBelow = true, Below = request.Below ?? [] })));
app.MapGet("/api/search/archives", (SearchArchives archives) => Edit(archives.List));
app.MapPost("/api/search/archives", (SaveSearchRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.SaveSearch(request)));
app.MapPost("/api/search/archives/load", (LoadSearchRequest request, AnalysisWorkspace workspace) =>
    Edit(() => workspace.LoadSearch(request)));
app.MapPost("/api/search/stop", (SearchRequest request, AnalysisWorkspace workspace) =>
{
    workspace.Stop(request.Id);
    return Results.NoContent();
});
app.MapPost("/api/search", (SearchRequest request, AnalysisWorkspace workspace, HttpContext context,
    IHostApplicationLifetime lifetime) => Stream(context, lifetime, token => workspace.Start(request, token)));
app.MapPost("/api/compare", (ComparisonRequest request, AnalysisWorkspace workspace, HttpContext context,
    IHostApplicationLifetime lifetime) => Stream(context, lifetime, token => workspace.StartComparison(request, token)));

app.Run();

async Task Stream(HttpContext context, IHostApplicationLifetime lifetime,
    Func<CancellationToken, ChannelReader<AnalysisFrame>> start)
{
    var response = context.Response;
    using var disconnected = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
    try
    {
        var frames = start(disconnected.Token);
        response.ContentType = "application/x-ndjson; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        await response.StartAsync(disconnected.Token);
        await foreach (var frame in frames.ReadAllAsync(disconnected.Token))
        {
            await response.WriteAsync(JsonSerializer.Serialize(frame, wireJson) + "\n",
                disconnected.Token);
            await response.Body.FlushAsync(disconnected.Token);
        }
    }
    catch (OperationCanceledException) when (disconnected.IsCancellationRequested) { }
    catch (InvalidOperationException error) when (!response.HasStarted)
    {
        await Results.BadRequest(new { error = error.Message }).ExecuteAsync(context);
    }
    finally { disconnected.Cancel(); }
}

static IResult Edit<T>(Func<T> edit)
{
    try { return Results.Ok(edit()); }
    catch (Exception error) when (error is ArgumentException or InvalidOperationException)
    {
        return Results.BadRequest(new { error = error.Message });
    }
}

using System.Threading.Channels;

namespace WhiteCastle.Web;

sealed record SetupRequest(int Seed, int Hand);
sealed record ChoiceRequest(int Revision, string Id);
sealed record SearchRequest(int Revision, Guid Id);
sealed record SearchVisit(string Id, long Visits);
sealed record SearchFrame(long Iterations, SearchVisit[] Actions, string Status, string Error = null);

sealed class AnalysisWorkspace(AiPreset preset)
{
    readonly object gate = new();
    Rules rules = PositionEditor.Generate(42, 1);
    int revision;
    Guid searchId;
    CancellationTokenSource searchCancellation;

    public PositionView View()
    {
        lock (gate) return PositionEditor.View(rules, revision);
    }

    public PositionView Setup(SetupRequest request)
    {
        lock (gate)
        {
            RequireIdle();
            rules = PositionEditor.Generate(request.Seed, request.Hand);
            return PositionEditor.View(rules, ++revision);
        }
    }

    public PositionView ApplyEdits(PositionEdits edits)
    {
        lock (gate)
        {
            RequireIdle(edits.Revision);
            rules = PositionEditor.Apply(rules, edits);
            return PositionEditor.View(rules, ++revision);
        }
    }

    public PositionView Choose(ChoiceRequest request)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            rules.Apply(request.Id);
            return PositionEditor.View(rules, ++revision);
        }
    }

    public ChannelReader<SearchFrame> Start(SearchRequest request, CancellationToken disconnected)
    {
        lock (gate)
        {
            RequireIdle(request.Revision);
            if (rules.Choices().Count == 0) throw new InvalidOperationException("当前局面没有合法行动。");

            var search = new CastleSearch(preset, 2);
            search.Capture(rules.State);
            var frames = Channel.CreateBounded<SearchFrame>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true
            });
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(disconnected);
            searchCancellation = cancellation;
            searchId = request.Id;
            _ = Task.Run(() => RunSearch(search, frames.Writer, cancellation));
            return frames.Reader;
        }
    }

    public void Stop(Guid id)
    {
        lock (gate)
            if (id == searchId) searchCancellation?.Cancel();
    }

    void RunSearch(CastleSearch search, ChannelWriter<SearchFrame> writer, CancellationTokenSource cancellation)
    {
        var latest = new SearchFrame(0, [], "running");
        try
        {
            search.AnalyzeWeakDuel(Random.Shared.Next(), (iterations, moves) =>
            {
                latest = new SearchFrame(iterations,
                    moves.Select(move => new SearchVisit(move.Move.Id, move.Visits)).ToArray(), "running");
                writer.TryWrite(latest);
            }, cancellation.Token);
            latest = latest with { Status = cancellation.IsCancellationRequested ? "stopped" : "complete" };
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            latest = latest with { Status = "error", Error = "搜索中断。详情见本机服务日志。" };
        }
        finally
        {
            lock (gate)
            {
                searchCancellation = null;
                cancellation.Dispose();
            }
            writer.TryWrite(latest);
            writer.TryComplete();
        }
    }

    void RequireIdle(int? expectedRevision = null)
    {
        if (searchCancellation != null) throw new InvalidOperationException("请先停止正在运行的搜索。");
        if (expectedRevision.HasValue && expectedRevision.Value != revision)
            throw new InvalidOperationException("局面已在另一个页面修改，请刷新后重试。");
    }
}

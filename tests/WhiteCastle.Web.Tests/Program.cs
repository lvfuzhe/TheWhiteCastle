using System.Text.Json;
using WhiteCastle;
using WhiteCastle.Web;

using var stream = typeof(CastleAnalysisTree).Assembly.GetManifestResourceStream("weak-2p.json");
var preset = JsonSerializer.Deserialize<AiPreset>(stream!, new JsonSerializerOptions { IncludeFields = true });
var options = new TreeOptions();

TreeView Solve(CastleAnalysisTree tree, params int[] path)
{
    for (int i = 0; i < 500; i++)
    {
        var view = tree.View(path, options: options, revision: 1);
        if (view.ProofPending) continue;
        JsonSerializer.Serialize(view);
        return view;
    }
    throw new Exception("Proof did not finish.");
}

// An unrelated closure at hand 16 must not prevent solving the last two hands.
var start = PositionEditor.Generate(42, 16).State;
var tree = new CastleAnalysisTree(start, preset, DuelGoal.WinRate, DuelGoal.WinRate);
var actions = tree.View([]).Actions;
var well = actions.First(a => a.Id.EndsWith(":7"));
tree.SetBranchClosed([], actions.First(a => a != well).Id, true, options);
var endgame = Solve(tree, well.Link);
var parent = tree.View([], options: options);
var result = parent.Actions.Single(a => a.Link == well.Link).Reply;
if (endgame.Hand != 17 || endgame.Reply is not { Exact: true, Pending: false } ||
    !result.Exact || result.Confidence != "Exact" || parent.Recommendations?.Trusted != well.Id ||
    result.Margin != endgame.Reply.Margin || result.WinRate != endgame.Reply.WinRate ||
    parent.Reply.Exact || parent.RootSamples != 0 || parent.Actions.Any(a => a.Visits != 0))
    throw new Exception("A proof must reach the parent action without proving its unexamined siblings or adding visits.");
if (endgame.Actions.Any(a => !a.Reply.Exact) || result.Path.Length < 2 ||
    tree.View(result.Path).Kind is not ("chance" or "terminal"))
    throw new Exception("Incomplete exact principal line or unproven alternative.");
var ranked = endgame.Actions.OrderBy(a => a.Reply.WinRate).ThenBy(a => a.Reply.Margin).ToArray();
if (ranked[0].Reply.Margin != result.Margin || ranked[0].Reply.WinRate != result.WinRate)
    throw new Exception("The opponent must minimize our win rate and break ties on margin.");
tree.SetPlacementFilter([well.Link], [ranked[^1].Id], options, 1, null);
var filtered = Solve(tree, well.Link);
if (filtered.Reply.Margin != ranked[^1].Reply.Margin || filtered.Reply.WinRate != ranked[^1].Reply.WinRate)
    throw new Exception("Placement restriction did not invalidate the result.");
var restored = CastleAnalysisTree.Restore(start, preset, DuelGoal.WinRate, DuelGoal.WinRate, tree.CaptureCheckpoint());
restored.SetPlacementFilter([well.Link], [], options, 1, null);
var reopened = Solve(restored, well.Link);
if (reopened.Reply.Margin != result.Margin || reopened.RootSamples != 0)
    throw new Exception("Reloading a solved line changed the position or fabricated samples.");
Console.WriteLine("PASS endgame backup, restrictions, path and checkpoint.");

// An interrupted search can resume analysis from a regular inspection.
var running = new CastleAnalysisTree(start, preset, DuelGoal.WinRate, DuelGoal.WinRate);
using var stop = new CancellationTokenSource();
var last = running.Run([well.Link], options, null, 0, _ => stop.Cancel(), stop.Token);
var resumed = Solve(running, well.Link);
if (last.Status != "stopped" || last.Completed == 0 || resumed.RootSamples != last.Completed ||
    resumed.Reply.Margin != result.Margin || resumed.Reply.WinRate != result.WinRate)
    throw new Exception("Stopping search dropped a sample or left a stale proof.");
Console.WriteLine("PASS search cancellation and resumed proof.");

// Only two possible refills. Card 112 wins a tie, card 107 loses by one.
var state = Rules.NewGame(2, 6157).State.Copy();
state.phase = Phase.Playing;
state.round = 3;
state.turn = 5;
state.active = 0;
state.placed = true;
state.upcomingDice.Clear();
state.rooms[0] = 0;
state.rooms[1] = 102;
state.rooms[2] = 110;
Array.Fill(state.roomColors, 1);
state.roomColors[1] = 0;
foreach (var player in state.players) Array.Clear(player.resources);
state.players[0].resources[(int)Resource.Food] = 7;
state.players[0].resources[(int)Resource.Influence] = 1;
state.players[1].resources[(int)Resource.Point] = 3;
Rules.ReconstructPublicCardPools(state);
state.players[0].lanternCards.AddRange(state.stewardDeck.Where(card => card != 107 && card != 112));
state.tasks.Add(Catalog.Gain(Resource.Any));
state.tasks.Add(new Effect("refill-room", 1, 0));
state.tasks.Add(new Effect("tile-red"));
var refill = Solve(new CastleAnalysisTree(state, preset, DuelGoal.WinRate, DuelGoal.WinRate));
if (refill.Reply is not { Exact: true, WinRate: .5, Margin: -.5, RefillMarginMin: -1, RefillMarginMax: 0, Path.Length: 1 })
    throw new Exception($"Unexpected weighted public refill {refill.Reply}");
Console.WriteLine("PASS weighted refills and reveal boundary.");

// Round-trip both the tree and the independent local trial counters.
var midgame = PositionEditor.Generate(42, 13).State;
var search = new CastleAnalysisTree(midgame, preset, DuelGoal.WinRate, DuelGoal.WinRate, 75, 675,
    actionLabel: PositionEditor.ActionLabel, simplifyCourtierActions: true, collapseEquivalentCardChoices: true,
    trackRefillMarginRange: true);
using var limit = new CancellationTokenSource();
var before = search.Run([], options, null, 0, frame =>
{
    if (frame.Completed >= 512) limit.Cancel();
}, limit.Token).Tree;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { IncludeFields = true, IgnoreReadOnlyProperties = true };
var saved = JsonSerializer.Deserialize<CastleAnalysisTree.Checkpoint>(
    JsonSerializer.Serialize(search.CaptureCheckpoint(), json), json);
var local = saved.Nodes.SelectMany(n => n.Packages?.Trials ?? []).ToArray();
if (local.Length == 0 || before.Recommendations?.Packages is not { Length: 3 } ||
    !before.Recommendations.Packages.Any(id => id != null) || before.Reply.Confidence == null)
    throw new Exception("Missing sampled proposals, confidence or local evidence.");

CastleAnalysisTree Reload(CastleAnalysisTree.Checkpoint snapshot) =>
    CastleAnalysisTree.Restore(midgame, preset, DuelGoal.WinRate, DuelGoal.WinRate, snapshot);
var reloaded = Reload(saved);
var after = reloaded.View([], options: options);
if (after.RestoredTrials != local.Length || after.RootSamples != before.RootSamples ||
    after.BorrowedTurns != 0 || after.VerifiedTurns != 0 ||
    after.Recommendations?.Leader != before.Recommendations.Leader ||
    after.Recommendations?.Trusted != before.Recommendations.Trusted ||
    !after.Recommendations.Packages.SequenceEqual(before.Recommendations.Packages) ||
    after.Reply.Confidence != before.Reply.Confidence || after.Reply.Margin != before.Reply.Margin ||
    !after.Actions.Select(a => a.Visits).SequenceEqual(before.Actions.Select(a => a.Visits)))
    throw new Exception("Reloading changed recommendations, local evidence or real visits.");
var closed = reloaded.SetBranchClosed([], after.Recommendations.Leader, true, options);
if (closed.Recommendations?.Leader == after.Recommendations.Leader ||
    closed.Recommendations?.Packages?.Contains(after.Recommendations.Leader) == true)
    throw new Exception("A closed recommendation remained eligible.");
var legacy = Reload(saved with { Nodes = saved.Nodes.Select(n => n with { Packages = null }).ToArray() })
    .View([], options: options);
if (legacy.RestoredTrials != 0 || legacy.RootSamples != before.RootSamples ||
    legacy.Recommendations?.Leader != before.Recommendations.Leader || legacy.Recommendations.Packages == null)
    throw new Exception("A legacy checkpoint did not rebuild the recommendations.");
var trials = saved.Nodes.First(n => n.Packages?.Trials.Length > 0).Packages.Trials;
trials[0] = trials[0] with { Played = int.MaxValue };
try
{
    Reload(saved);
    throw new Exception("Accepted more local trial samples than recorded visits.");
}
catch (InvalidDataException) { }
Console.WriteLine("PASS recommendations, package round-trip, legacy recovery and trial validation.");

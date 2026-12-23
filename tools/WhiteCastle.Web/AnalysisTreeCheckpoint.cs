using System.Text.Json.Serialization;

namespace WhiteCastle;

using Web;

internal sealed partial class CastleAnalysisTree
{
    internal sealed record Checkpoint(ulong RandomState, ulong TrialSalt, NodeCheckpoint[] Nodes,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PrioritizeParallelIncome = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool SimplifyCourtierActions = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CollapseEquivalentCardChoices = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CollapseEquivalentCourtierChoices = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PlacementFilterCheckpoint[] PlacementFilters = null)
    {
        internal bool UpgradeGateClimbs { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool LegacyCappedCardGains { get; set; }
    }
    internal sealed record PlacementFilterCheckpoint(int Hand, int Seat, PlacementCheckpoint[] Actions);
    internal sealed record PlacementCheckpoint(int Color, int Value, int Space);
    internal sealed record NodeCheckpoint(bool Prepared, long Samples, Stats Direct, EdgeCheckpoint[] Edges,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[] OpponentFilter = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PackageCheckpoint Packages = null);
    internal sealed record EdgeCheckpoint(int Link, string Id, int Target, long Visits, long NaturalVisits,
        double Priority, int ChanceSeed, bool Closed = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int FoldedMoves = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int[] RoundDice = null);

    internal Checkpoint CaptureCheckpoint()
    {
        var nodes = new NodeCheckpoint[nextNode];
        foreach (var node in positions.Values)
            nodes[node.Id - 1] = new NodeCheckpoint(node.Prepared, node.Samples, node.Direct,
                node.Edges.Select(edge => new EdgeCheckpoint(edge.Link, edge.Id, edge.Target?.Id ?? 0, edge.Visits,
                    edge.NaturalVisits, edge.Priority, edge.ChanceSeed, edge.Closed,
                    edge.ForcedMoves?.Length ?? 0, edge.RoundDice)).ToArray(), Packages: CapturePackages(node));
        var filters = placementFilters.Count == 0 ? null : placementFilters.Select(entry =>
            new PlacementFilterCheckpoint(entry.Key.Hand, entry.Key.Seat, entry.Value.Select(action =>
                new PlacementCheckpoint(action.Color, action.Value, action.Space)).ToArray())).ToArray();
        return new Checkpoint(randomState, trialSalt, nodes, prioritizeParallelIncome, simplifyCourtierActions,
            collapseEquivalentCardChoices, collapseEquivalentCourtierChoices, filters)
        {
            LegacyCappedCardGains = simulation.LegacyCappedCardGains
        };
    }

    internal static CastleAnalysisTree Restore(State state, AiPreset preset, DuelGoal ownGoal, DuelGoal opponentGoal,
        Checkpoint checkpoint)
    {
        if (checkpoint?.Nodes is not { Length: > 0 })
            throw new InvalidDataException("Missing search tree.");
        var tree = new CastleAnalysisTree(state, preset, ownGoal, opponentGoal,
            checkpoint.RandomState, checkpoint.TrialSalt, prepareRoot: false,
            actionLabel: PositionEditor.ActionLabel, chanceLabel: ChanceLabel,
            prioritizeParallelIncome: checkpoint.PrioritizeParallelIncome,
            simplifyCourtierActions: checkpoint.SimplifyCourtierActions,
            collapseEquivalentCardChoices: checkpoint.CollapseEquivalentCardChoices,
            collapseEquivalentCourtierChoices: checkpoint.CollapseEquivalentCourtierChoices, trackRefillMarginRange: true);
        var nodes = new Node[checkpoint.Nodes.Length];
        var links = new HashSet<int>();
        var buffers = new List<State>();
        foreach (var filter in checkpoint.PlacementFilters ?? Array.Empty<PlacementFilterCheckpoint>())
        {
            if (filter == null || filter.Hand is < 1 or > 18 || filter.Seat is < 0 or > 1 ||
                filter.Actions is not { Length: > 0 } ||
                filter.Actions.Any(action => action == null || action.Color is < 0 or > 2 ||
                    action.Value is < 1 or > 6 || action.Space is < 0 or > 13) ||
                !tree.placementFilters.TryAdd((filter.Hand, filter.Seat),
                    filter.Actions.Select(action => (action.Color, action.Value, action.Space)).ToHashSet()))
                throw new InvalidDataException("Invalid placement filter.");
        }
        tree.simulation.LegacyCappedCardGains = checkpoint.LegacyCappedCardGains;
        // Old links are contiguous. Reserve them so new choices cannot change a saved path.
        if (checkpoint.UpgradeGateClimbs)
            tree.nextLink = checkpoint.Nodes.Sum(node => node?.Edges?.Length ?? 0);
        tree.RestoreNode(1, 0, checkpoint, nodes, links, buffers);
        if (tree.positions.Count != nodes.Length || links.Count != tree.nextLink)
            throw new InvalidDataException("Disconnected checkpoint entries.");
        tree.nextNode = nodes.Length;
        foreach (var node in nodes.OrderByDescending(node => node.Depth))
        {
            if (node.Placement && tree.placementFilters.TryGetValue((node.Hand, node.Seat), out var filter))
            {
                node.PlacementFilter = filter;
                node.UpdatePlacementFilter();
            }
            tree.RefreshEstimate(node);
            tree.RestoreBook(node, checkpoint.Nodes[node.Id - 1].Packages);
        }
        return tree;
    }

    // Rebuild merged positions and parent links from the saved root and incoming moves.
    // Reuse a state buffer at each depth instead of storing a board at every node.
    Node RestoreNode(int id, int depth, Checkpoint source, Node[] nodes, HashSet<int> links, List<State> buffers)
    {
        if (id < 1 || id > nodes.Length) throw new InvalidDataException("Invalid checkpoint node ID.");
        var key = (depth, positionKeys.ReadPublic(simulation.State));
        if (positions.TryGetValue(key, out var existing) && nodes[id - 1] == existing) return existing;
        if (nodes[id - 1] != null || (existing != null && id != 1))
            throw new InvalidDataException("Incompatible checkpoint position.");

        var saved = source.Nodes[id - 1] ?? throw new InvalidDataException("Missing checkpoint node.");
        var node = existing ?? new Node(id, depth, simulation);
        positions[key] = nodes[id - 1] = node;
        node.Prepared = saved.Prepared;
        node.Samples = saved.Samples;
        node.Direct = saved.Direct;

        var edges = saved.Edges ?? throw new InvalidDataException("Missing checkpoint links.");
        bool chance = node.Kind == "chance";
        // Reconstruct the legal placement summary from the replayed board. No
        // action links were allocated at this leaf when the archive was saved.
        if (node.Placement && !node.Prepared && node.Samples > 0)
        {
            if (edges.Length != 0) throw new InvalidDataException("Unexpected placement links.");
            simulation.FillAnalysisChoices(choices, prioritizeParallelIncome);
            DeferPlacements(node);
        }
        if (node.Kind == "decision" && node.Prepared)
        {
            // Preserve both orders at previously expanded decisions, including on subsequent saves.
            var task = simulation.State.tasks.FirstOrDefault();
            bool keepRewardOrders = task?.kind == "warrior" &&
                    edges.Any(edge => edge?.Id == "yard:2") && edges.Any(edge => edge?.Id == "yard:3") ||
                task?.kind == "card-actions" && task.children.Count == 2 && edges.Length == 2;
            simulation.FillAnalysisChoices(choices, prioritizeParallelIncome, keepRewardOrders);
            if (source.UpgradeGateClimbs && edges.Length > 0 && choices.Count > edges.Length &&
                simulation.State.tasks.Count > 0 && Rules.IsGateOnlyPromotion(simulation.State.tasks[0]))
            {
                // Before version 11 the menu ended with skip after the first-floor rooms.
                var climbs = choices.Where(choice => Rules.Floor(choice.target) == 2)
                    .Select(choice => new EdgeCheckpoint(++nextLink, choice.id, 0, 0, 0, 0, 0));
                edges = [.. edges[..^1], .. climbs, edges[^1]];
            }
            if (choices.Count != edges.Length) throw new InvalidDataException("Incompatible legal moves.");
            node.RestorePriorities = true;
            node.Edges.Capacity = edges.Length;
            // Build all moves before recursion, which reuses the choices buffer.
            for (int i = 0; i < edges.Length; i++)
            {
                var choice = choices[i];
                var edge = edges[i];
                if (edge?.Id != choice.id) throw new InvalidDataException("Incompatible legal move.");
                node.Edges.Add(DecisionEdge(node, edge.Link, choice));
            }
        }
        else if (!chance && edges.Length > 0) throw new InvalidDataException("Unexpected checkpoint links.");

        if (edges.Length > 0)
        {
            while (buffers.Count <= depth) buffers.Add(State.CreateBuffer(2));
            buffers[depth].CopyFrom(simulation.State);
            if (chance) node.Outcomes = new Dictionary<CastlePosition, Edge>();
        }
        long remaining = saved.Samples;
        for (int i = 0; i < edges.Length; i++)
        {
            var entry = edges[i];
            if (entry == null || entry.Link < 1 || !links.Add(entry.Link) ||
                entry.Visits < 0 || entry.Visits > remaining ||
                entry.NaturalVisits < 0 || entry.NaturalVisits > entry.Visits || !double.IsFinite(entry.Priority) ||
                (chance ? entry.Target == 0 || entry.Closed ||
                    entry.Id?.StartsWith("chance:", StringComparison.Ordinal) != true : entry.NaturalVisits != 0) ||
                (entry.RoundDice != null && (!node.RoundRoll || entry.RoundDice.Length != State.DicePerRound(2) ||
                    entry.RoundDice.Any(face => face is < 1 or > 6))) ||
                entry.FoldedMoves < 0 || (entry.Target == 0 && (entry.Visits != 0 || entry.FoldedMoves != 0)))
                throw new InvalidDataException("Invalid checkpoint link.");
            remaining -= entry.Visits;
            nextLink = Math.Max(nextLink, entry.Link);

            simulation.State.CopyFrom(buffers[depth]);
            Edge edge;
            CastlePosition outcome = null;
            if (chance)
            {
                int room = simulation.State.tasks.Count == 0 ? -1 : simulation.State.tasks[0].arg;
                if (entry.RoundDice == null) simulation.ResolveChance(new Random(entry.ChanceSeed));
                else simulation.ResolveRoundRoll(entry.RoundDice);
                outcome = positionKeys.ReadPublic(simulation.State);
                edge = DescribeChance(entry.Link, entry.Id, room, entry.ChanceSeed, entry.RoundDice);
                node.Edges.Add(edge);
            }
            else
            {
                edge = node.Edges[i];
                if (entry.Target != 0) simulation.Apply(edge.Move);
            }
            edge.Visits = entry.Visits;
            edge.NaturalVisits = entry.NaturalVisits;
            edge.Priority = entry.Priority;
            if (entry.Closed) SetClosed(node, edge, true);
            edge.Open = entry.Visits != 0;
            if (entry.Target != 0)
            {
                int folded = FoldInto(edge, entry.FoldedMoves);
                edge.Target = RestoreNode(entry.Target, depth + 1 + folded, source, nodes, links, buffers);
                if (chance && !node.Outcomes.TryAdd(outcome, edge))
                    throw new InvalidDataException("Duplicate chance outcome.");
                edge.Target.AddParent(node);
            }
        }
        if (remaining < 0 || node.Direct.Weight != remaining || node.Direct.SampleWeightSquared != remaining)
            throw new InvalidDataException("Inconsistent checkpoint samples.");
        if (node.Kind == "decision" && node.Prepared && node.Edges.All(edge => edge.Closed))
            throw new InvalidDataException("Missing enabled decision branch.");
        if (node.Placement && saved.OpponentFilter is { Length: > 0 } selected)
        {
            // Version 9 stored filters per node. Merge their placement choices for the same hand.
            var scope = (node.Hand, node.Seat);
            foreach (var edge in node.Edges)
                if (edge.Placement is { } placement && selected.Contains(edge.Id))
                {
                    if (!placementFilters.TryGetValue(scope, out var filter))
                        placementFilters.Add(scope, filter = new());
                    filter.Add(placement);
                }
        }
        // The current board is only available here. Apply placement filters
        // after all legacy filters have been merged, before publishing hints.
        if (node.Placement && node.Samples >= InitialTurnSamples && edges.Length > 0 && UsesSettlementOrder(node))
        {
            simulation.State.CopyFrom(buffers[depth]);
            if (saved.Packages != null) RestoreTrials(node, saved.Packages, nodes.Length);
            RestoreTurnHints(node);
        }
        return node;
    }

    void RestoreTurnHints(Node node)
    {
        foreach (var placement in node.Edges)
        {
            if (!placement.Placement.HasValue || placement.Closed || placement.Visits < InitialTurnSamples) continue;
            var commands = new List<string>();
            var edge = placement;
            while (edge != null && commands.Count < PlacementProbeActions)
            {
                commands.Add(edge.Id);
                if (edge.ForcedMoves != null)
                    foreach (var move in edge.ForcedMoves)
                    {
                        commands.Add(move.Id);
                        if (move.Is("confirm")) break;
                    }
                var next = edge.Target;
                if (commands[^1] == "confirm" || next.Kind != "decision" || next.Hand != node.Hand ||
                    next.Seat != node.Seat || next.Placement)
                {
                    if (commands.Count > PlacementProbeActions) break;
                    var line = new TurnLine { Origin = node.Id, Commands = commands.ToArray() };
                    if (EvaluateTurn(node, placement, line, ActingMargin(simulation, node.Seat), out line.Gain))
                        RememberLine(node, placement, line);
                    break;
                }
                edge = null;
                foreach (var choice in next.Edges)
                    if (choice.Visits > 0 && next.Allows(choice) && (edge == null || choice.Visits > edge.Visits))
                        edge = choice;
            }
        }
    }
}

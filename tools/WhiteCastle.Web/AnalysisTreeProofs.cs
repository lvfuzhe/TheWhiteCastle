using System.Diagnostics;

namespace WhiteCastle;

internal sealed partial class CastleAnalysisTree
{
    CastlePublicEndgame.MarginSearch marginSearch;
    Node solvingFocus;
    int[] solvingPath;

    // Use the same (depth, public board) identity as the search tree. Other
    // branches, including closed ancestors, cannot restrict this position.
    bool RestrictProof(State board, CastlePosition key, int depth, List<Choice> moves)
    {
        positions.TryGetValue((depth, key), out var existing);
        if (moves == null)
        {
            var task = board.tasks.FirstOrDefault();
            return existing?.Prepared == true &&
                (task?.kind == "card-actions" && task.children.Count == 2 && existing.Edges.Count == 2 ||
                 task?.kind == "warrior" && existing.Edges.Exists(e => e.Id == "yard:2") &&
                 existing.Edges.Exists(e => e.Id == "yard:3"));
        }
        if (existing?.Prepared == true)
        {
            moves.RemoveAll(choice => !existing.Edges.Exists(e => e.Id == choice.id && existing.Allows(e)));
        }
        else if (CastleDuelTurn.AtPlacement(board) &&
            placementFilters.TryGetValue((Web.PositionEditor.Hand(board), board.active), out var filter))
        {
            bool Matches(Choice choice)
            {
                var move = new CastleMove(choice);
                return board.bridge.Any(die => die.id == move.First && filter.Contains((die.color, die.value, move.Second)));
            }
            if (moves.Any(Matches)) moves.RemoveAll(choice => !Matches(choice));
        }
        return false;
    }

    void InvalidateProofs()
    {
        marginSearch = null;
        solvingFocus = null;
        solvingPath = null;
        if (provenReplies.Count == 0) return;
        var affected = provenReplies.Keys.ToHashSet();
        provenReplies.Clear();
        RefreshAncestors(affected);
    }

    // Materialize only the principal line. These are legal links for navigation,
    // never additional simulations or natural draws.
    void PublishProof(CastlePublicEndgame.Line line)
    {
        var node = Replay(solvingPath, new());
        var changed = new HashSet<Node>();
        while (true)
        {
            Prepare(node);
            var next = line.Move == null ? null : node.Edges.Single(e => e.Id == line.Move && node.Allows(e));
            provenReplies[node] = new(line.Win, line.Margin, long.MaxValue, double.PositiveInfinity,
                next, hasReply: true, refillMarginRange: line.Range);
            changed.Add(node);
            if (next == null) break;
            node = Follow(node, next);
            line = line.Next;
            for (int i = 0; i < (next.ForcedMoves?.Length ?? 0); i++) line = line.Next;
        }
        solvingFocus = null;
        solvingPath = null;
        RefreshAncestors(changed);
    }

    // Resume the same proof across small slices, prioritizing the viewed
    // position, its principal line, then other visible continuations.
    bool AdvanceProofs(Node focus, int[] path, int milliseconds, CancellationToken cancellation)
    {
        if (!PublicWinRateSearch || focus.Kind == "terminal") return false;
        long stop = Stopwatch.GetTimestamp() + Stopwatch.Frequency * milliseconds / 1000;
        do
        {
            if (solvingFocus != focus)
            {
                var candidate = NextProof(focus, path);
                if (candidate == null) return false;
                var node = Replay(candidate, new());
                marginSearch ??= new CastlePublicEndgame.MarginSearch(
                    new CastlePublicEndgame(preset, true, prioritizeParallelIncome, simplifyCourtierActions,
                        collapseEquivalentCardChoices, collapseEquivalentCourtierChoices),
                    ownSeat, positionKeys, RestrictProof, simulation.LegacyCappedCardGains);
                marginSearch.Begin(simulation.State, node.Depth);
                solvingFocus = focus;
                solvingPath = candidate;
            }
            if (!marginSearch.Advance(stop, cancellation)) return true;
            PublishProof(marginSearch.Result);
        } while (Stopwatch.GetTimestamp() < stop);
        return true;
    }

    static int[] NextProof(Node focus, int[] path)
    {
        if (focus.Hand >= 17 && !focus.Reply.IsExact) return path ?? [];
        if (focus.Kind == "terminal") return null;
        var leader = focus.Reply.Next;
        foreach (var edge in focus.Edges.Where(focus.Allows)
                     .OrderByDescending(e => e == leader).ThenByDescending(e => e.Visits))
        {
            if (edge.Target?.Reply.IsExact == true) continue;
            if (focus.Hand >= 17) return [.. path ?? [], edge.Link];
            if (edge.Visits == 0) continue;
            var suffix = new List<int> { edge.Link };
            var node = edge.Target;
            while (node.Hand < 17 && node.Reply.Next is { } next)
            {
                suffix.Add(next.Link);
                node = next.Target;
            }
            if (node.Hand >= 17 && !node.Reply.IsExact) return [.. path ?? [], .. suffix];
        }
        return null;
    }
}

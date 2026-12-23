namespace WhiteCastle;

internal sealed partial class CastleAnalysisTree
{
    internal static void CheckHierarchicalSearch(AiPreset preset)
    {
        var options = new TreeOptions();
        var game = Rules.NewGame(2, 42);
        CastleAnalysisTree NewTree(DuelGoal opponent = DuelGoal.WinRate) =>
            new(game.State, preset, DuelGoal.WinRate, opponent, 75, 917,
                simplifyCourtierActions: true, collapseEquivalentCardChoices: true);

        CheckAutomaticDraft(NewTree(), options);
        for (int chooser = 0; chooser < 2; chooser++)
        {
            var draft = NewTree();
            var candidates = draft.OpeningChoices(draft.root);
            if (candidates.Length != 3 - chooser ||
                !draft.TrySampleOpeningBatch(null, draft.root, options, candidates, candidates.Length, long.MaxValue, default) ||
                draft.root.Samples != candidates.Length || candidates.Any(edge => edge.Visits != 1))
                throw new InvalidOperationException("Opening comparisons must add one sample to every draft choice.");

            foreach (var candidate in candidates)
            {
                var node = candidate.Target;
                int placements = 0;
                while (node.Seat == draft.ownSeat && node.Kind == "decision")
                {
                    if (node.Placement) placements++;
                    node = node.Edges.Single(edge => edge.Visits == 1).Target;
                }
                if (placements != chooser)
                    throw new InvalidOperationException("Only the last drafter should settle a first placement.");
            }
            int seat = game.State.active;
            do game.Apply(game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);
            while (game.State.phase == Phase.Draft && game.State.active == seat);
        }

        var tree = NewTree();
        var root = tree.root;
        var budget = new SearchBudget();
        for (int i = 0; i < 128; i++)
        {
            var sample = tree.AutomaticSample(null, root, options, ref budget, default);
            if (sample.Leaf.Hand == 1 && sample.Leaf.Seat == tree.ownSeat &&
                !sample.Trail.Any(step => step.Natural))
                throw new InvalidOperationException("First placement stopped before its settlement.");
            tree.Commit(sample);
        }
        var opened = root.Edges.Where(edge => edge.Open).ToArray();
        if (root.Samples != 128 || opened.Sum(edge => edge.Visits) != 128 || opened.Length != 7 ||
            opened.Any(edge => edge.Visits < options.MinimumSamples) ||
            !opened.Any(edge => edge.Target.Hand == 1 && edge.Target.Edges.Count(child => child.Open) > 1))
            throw new InvalidOperationException("Placements must share visits with their sequential subactions.");
        if (tree.SelectionCandidates(root, GameOptions).Count != 21 ||
            tree.SelectionCandidates(root, new TreeOptions(minimumSamples: 8)).Count != 9 ||
            NewTree(DuelGoal.Normal).UsesHierarchy(root, options))
            throw new InvalidOperationException("Unexpected placement width or strategy scope.");

        // Manual requests can expand a placement outside the automatic window.
        var extra = root.Edges.First(edge => !edge.Open);
        tree.Commit(tree.TakeSample(null, options, 42, extra, default));
        tree.SetClosed(root, opened[0], true);
        var allowed = tree.SelectionCandidates(root, options);
        if (allowed.Contains(opened[0]) || !allowed.Contains(extra) || extra.Visits != 1)
            throw new InvalidOperationException("Closed or explicitly sampled placements were mishandled.");
        tree.SetClosed(root, opened[0], false);
        if (tree.SelectionCandidates(root, options).Count != 8)
            throw new InvalidOperationException("Reopening a placement must preserve existing samples.");
        CheckForcedReply(NewTree());
        CheckDeferredPlacements(NewTree(), NewTree(), options);
        CheckScoreReuse(NewTree());
        CheckTurnTrials(NewTree(), NewTree(), options);
        CheckAlternateTurn(tree, NewTree(), options);
        CheckTurnLines(tree, NewTree());
        CheckSearchAllocation(NewTree(), options);
        CheckReplyPackages(NewTree(), options);
        Console.WriteLine("PASS hierarchical search: paired openings, first placement, sequential settlement, width and manual exploration.");
    }

    static void CheckDeferredPlacements(CastleAnalysisTree tree, CastleAnalysisTree eager, TreeOptions options)
    {
        var budget = new SearchBudget();
        var eagerBudget = new SearchBudget();
        Sample deferred = default;
        for (int i = 0; i < 64; i++)
        {
            var sample = tree.AutomaticSample(null, tree.root, options, ref budget, default);
            var baseline = eager.AutomaticSample(null, eager.root, options, ref eagerBudget, default);
            tree.Commit(sample);
            eager.Commit(baseline);
            eager.Replay(baseline.Trail.Select(step => step.Edge.Link).ToArray(), new());
            if (!sample.Trail.Select(step => step.Edge.Id).SequenceEqual(baseline.Trail.Select(step => step.Edge.Id)) ||
                !sample.Result.Equals(baseline.Result))
                throw new InvalidOperationException("Opening a leaf changed subsequent seeded simulations.");
            if (sample.Leaf.DeferredPlacements != null) deferred = sample;
        }

        var leaf = deferred.Leaf;
        if (leaf?.DeferredPlacements == null || leaf.Prepared || leaf.Edges.Count != 0)
            throw new InvalidOperationException("A rollout leaf retained its unvisited placement branches.");
        var placements = leaf.DeferredPlacements;
        var selected = placements.First(p => p.HasValue);
        var scope = (leaf.Hand, leaf.Seat);
        leaf.PlacementFilter = tree.placementFilters[scope] = new() { selected.Value };
        leaf.UpdatePlacementFilter();
        tree.RefreshAncestors(new HashSet<Node> { leaf });
        int allowed = leaf.DeferredChoiceCount;
        if (!leaf.HasActiveFilter || allowed != placements.Count(p => p == selected) || leaf.Estimate.Weight != 0)
            throw new InvalidOperationException("A placement filter did not exclude earlier unfiltered rollouts.");

        var path = deferred.Trail.Select(step => step.Edge.Link).ToArray();
        if (tree.Replay(path, new()) != leaf || leaf.DeferredPlacements != null ||
            !leaf.Edges.Select(e => e.Placement).SequenceEqual(placements) || leaf.Edges.Count(leaf.Allows) != allowed)
            throw new InvalidOperationException("Expansion changed legal choices or bypassed a placement filter.");
        tree.placementFilters.Remove(scope);
        leaf.PlacementFilter = null;
        leaf.UpdatePlacementFilter();
        tree.RefreshAncestors(new HashSet<Node> { leaf });
        if (leaf.Estimate.Weight != leaf.Samples || tree.root.Samples != 64)
            throw new InvalidOperationException("Expanding and unfiltering a leaf lost its samples.");
        Console.WriteLine("PASS deferred placements: seeded trails, filter coverage and expansion.");
    }

    static void CheckScoreReuse(CastleAnalysisTree tree)
    {
        var state = tree.simulation.State;
        double[] Prices()
        {
            int count = tree.ReadRolloutMoves(0, false);
            var values = tree.PlacementValues(count);
            for (int i = 0; i < count; i++)
                if (values[i] != tree.simulation.MoveValue(tree.moves[i]))
                    throw new InvalidOperationException("A cached placement changed its score.");
            return values;
        }

        var first = Prices();
        if (first != Prices()) throw new InvalidOperationException("An identical position missed its placement scores.");
        (tree.moves[0], tree.moves[1]) = (tree.moves[1], tree.moves[0]);
        var reordered = tree.PlacementValues(first.Length);
        if (reordered == first || reordered[0] != first[1] || reordered[1] != first[0])
            throw new InvalidOperationException("Scores were reused after the move order changed.");
        state.players[state.active].resources[(int)Resource.Coin]++;
        Prices();
        if (tree.supplyScores.Count != 1) throw new InvalidOperationException("Unchanged opponent rewards were lost.");
        state.players[1 - state.active].resources[(int)Resource.Iron]++;
        Prices();
        if (tree.supplyScores.Count != 2) throw new InvalidOperationException("Opponent stock must invalidate reward prices.");

        // Replay identical rollouts including the random perturbations and compare
        // the entire terminal board, even after the cache is warm.
        for (int seed = 1; seed <= 12; seed++)
        {
            CastlePosition Run(bool reuse)
            {
                tree.simulation.CopyFrom(tree.rootState);
                tree.Rollout(0, seed, default, long.MaxValue, reuse);
                return tree.positionKeys.ReadPublic(tree.simulation.State);
            }
            var baseline = Run(false);
            if (!baseline.Equals(Run(true)) || !baseline.Equals(Run(true)))
                throw new InvalidOperationException("Cached rollouts changed a seeded terminal board.");
        }
        if (tree.continuationScores.Count == 0)
            throw new InvalidOperationException("Rollouts did not exercise the follow-up scores.");
    }

    static void CheckAutomaticDraft(CastleAnalysisTree tree, TreeOptions options)
    {
        var budget = new SearchBudget();
        var opening = tree.OpeningChoices(tree.root);
        while (tree.root.Samples < 256)
        {
            if (tree.TrySampleOpeningBatch(null, tree.root, options, opening, int.MaxValue, long.MaxValue, default))
                continue;
            tree.Commit(tree.AutomaticSample(null, tree.root, options, ref budget, default));
        }
        if (tree.root.Samples != 256 || tree.root.Edges.Sum(e => e.Visits) != 256 ||
            tree.surveyed.Count < 2 || tree.borrowedTurns == 0 || tree.verifiedTurns == 0 ||
            !tree.turnTrials.Any(pair => pair.Value.Any(t => t.Played > 0 && t.Line.Origin != pair.Key.Id)))
            throw new InvalidOperationException("Automatic opening coverage must settle and validate borrowed turns.");
        if (tree.turnSets.Values.Any(set => set.Lines.Count > 2 ||
                set.Lines.Select(line => line.Commands[0]).Distinct().Count() != set.Lines.Count) ||
            tree.turnLines.Values.Any(lines => lines.Count > TurnsPerPlacement))
            throw new InvalidOperationException("Turn proposals must be diverse and bounded.");
    }

    static void CheckTurnTrials(CastleAnalysisTree source, CastleAnalysisTree tree, TreeOptions options)
    {
        var root = tree.root;
        var before = source.positionKeys.ReadPublic(source.simulation.State);
        var random = source.randomState;
        source.DiscoverTurns(source.root, default, long.MaxValue);
        if (source.root.Samples != 0 || source.positions.Count != 1 || source.randomState != random ||
            !before.Equals(source.positionKeys.ReadPublic(source.simulation.State)))
            throw new InvalidOperationException("Scratch discovery changed the live board, tree or trial stream.");

        var window = tree.SelectionCandidates(root, options);
        var outside = root.Edges.First(e => e.Placement.HasValue && !window.Contains(e) &&
            source.turnLines.TryGetValue(TurnKey(root, e), out var lines) && lines.Any(l => l.Gain > 0));
        var found = source.turnLines[TurnKey(root, outside)].First(l => l.Gain > 0);
        var hint = new TurnLine { Commands = found.Commands, Origin = root.Id + 1, Gain = found.Gain };
        tree.RememberLine(root, outside, hint);
        // Two higher scored but illegal foreign suggestions must not starve
        // the next legal one or modify the board while being checked.
        foreach (var id in new[] { "yard:99", "garden:99" })
            tree.RememberLine(root, outside, new TurnLine
                { Commands = [outside.Id, id], Origin = root.Id + 1, Gain = hint.Gain + 100 });
        for (int i = 0; i < 4; i++)
        {
            var sample = tree.TakeSample(null, options, 123 + i, null, default, validateTurn: true);
            if (sample.Trail[0].Edge != outside || !MatchesTurn(sample.Trail, 0, hint) ||
                root.Samples != i || outside.Visits != i || hint.Played != i)
                throw new InvalidOperationException("A turn trial must cross the window without importing any visits.");
            tree.Commit(sample);
        }
        if (!AlreadyPlayed(outside, hint) || tree.borrowedTurns != 4 || tree.verifiedTurns != 1 ||
            tree.turnTrials[root].Single().Played != 4 || hint.Played != 4 || root.Samples != 4)
            throw new InvalidOperationException("Only a committed full turn should count towards local verification.");

        var trial = new TurnTrial { Played = 4 };
        if (trial.Pending(.5)) throw new InvalidOperationException("A losing line should pause at four trials.");
        trial.Won = 3;
        if (!trial.Pending(.5)) throw new InvalidOperationException("Competitive lines must advance to 16.");
        trial.Played = 16;
        if (trial.Pending(.5)) throw new InvalidOperationException("A losing line should pause at 16 trials.");
        trial.Won = 12;
        if (!trial.Pending(.5)) throw new InvalidOperationException("Competitive lines must advance to 64.");
        trial.Played = trial.Won = 64;
        if (trial.Pending(.5)) throw new InvalidOperationException("Dedicated trials must stop at 64.");

        Console.WriteLine("PASS automatic turns: draft coverage, isolated discovery, outside-window replay and staged validation.");
    }

    static void CheckAlternateTurn(CastleAnalysisTree source, CastleAnalysisTree tree, TreeOptions options)
    {
        var root = tree.root;
        var edge = root.Edges.First(e => e.Placement.HasValue &&
            source.turnLines.TryGetValue(TurnKey(root, e), out var pool) && pool.Count(l => l.Gain > 0) >= 2);
        var lines = source.turnLines[TurnKey(root, edge)].Where(l => l.Gain > 0).Take(2)
            .Select(l => new TurnLine { Commands = l.Commands, Origin = root.Id + 1, Gain = l.Gain }).ToArray();
        // Both trials share the placement, but only the first settlement has
        // visits. The second suggestion must traverse the visited prefix.
        tree.AddTrial(root, edge, lines[0]);
        tree.Commit(tree.TakeSample(null, options, 23, null, default, validateTurn: true));
        tree.RememberLine(root, edge, lines[1]);
        tree.Replay(null, []);
        if (edge.Visits != 1 || !AlreadyPlayed(edge, lines[0]) || AlreadyPlayed(edge, lines[1]) ||
            tree.TryTurnLine(root, [edge], out var hint, validate: true) != edge || hint != lines[1])
            throw new InvalidOperationException("A new settlement must remain eligible on a visited placement.");
        tree.AddTrial(root, edge, hint);
        var next = tree.TakeSample(null, options, 24, null, default, validateTurn: true);
        if (!MatchesTurn(next.Trail, 0, hint)) throw new InvalidOperationException("Lost the new settlement after a visited prefix.");
        tree.Commit(next);
        if (tree.turnTrials[root].Any(t => t.Played != 1) || edge.Visits != 2 || tree.borrowedTurns != 2)
            throw new InvalidOperationException("Distinct settlements must not share local trial counts.");
        var disabled = new SearchBudget();
        for (int i = 0; i < 8; i++) tree.Commit(tree.AutomaticSample(null, root, GameOptions, ref disabled, default));
        if (tree.turnTrials[root].Any(t => t.Played != 1) || tree.borrowedTurns != 2 || tree.surveyed.Count != 0)
            throw new InvalidOperationException("Disabled hierarchy must leave turn validation untouched.");
    }

    static void CheckTurnLines(CastleAnalysisTree tree, CastleAnalysisTree other)
    {
        var root = tree.root;
        tree.simulation.CopyFrom(tree.rootState);
        var before = tree.ActingMargin(tree.simulation, root.Seat);
        if (before != -tree.ActingMargin(tree.simulation, 1 - root.Seat))
            throw new InvalidOperationException("Reusing a turn margin changed its perspective.");
        var key = tree.positionKeys.ReadPublic(tree.simulation.State);
        int checkedLines = 0, checkedClosures = 0;
        foreach (var edge in root.Edges.Where(e => e.Placement.HasValue))
        {
            if (!tree.turnLines.TryGetValue(TurnKey(root, edge), out var lines)) continue;
            var line = lines.FirstOrDefault(l => l.Origin == root.Id && AlreadyPlayed(edge, l));
            if (line == null) continue;
            if (!tree.EvaluateTurn(root, edge, line, before, out double gain) || gain != line.Gain)
                throw new InvalidOperationException("The recorded turn failed legal replay or changed the acting margin.");
            var extra = new TurnLine { Commands = [.. line.Commands, "confirm"] };
            if (tree.EvaluateTurn(root, edge, extra, before, out _))
                throw new InvalidOperationException("A turn line crossed a reveal or hand boundary.");
            tree.SetClosed(root, edge, true);
            if (tree.EvaluateTurn(root, edge, line, before, out _))
                throw new InvalidOperationException("A closed placement was accepted as a turn suggestion.");
            tree.SetClosed(root, edge, false);
            if (edge.Target is { Kind: "decision", Prepared: true } child && child.Hand == root.Hand &&
                child.Depth < line.Commands.Length && child.Edges.Count > 1)
            {
                var next = child.Edges.Single(e => e.Id == line.Commands[child.Depth]);
                tree.SetClosed(child, next, true);
                if (tree.EvaluateTurn(root, edge, line, before, out _))
                    throw new InvalidOperationException("A borrowed turn bypassed a closed subaction.");
                tree.SetClosed(child, next, false);
                checkedClosures++;
            }
            other.RememberLine(root, edge, new TurnLine
                { Origin = root.Id + 1, Commands = line.Commands, Gain = line.Gain });
            checkedLines++;
        }
        if (checkedLines == 0 || checkedClosures == 0 || !key.Equals(tree.positionKeys.ReadPublic(tree.simulation.State)))
            throw new InvalidOperationException("Turn scoring must use a separate board.");
        var borrowed = other.TryTurnLine(other.root, other.root.Edges, out var hint);
        if (borrowed == null || hint == null || borrowed.Visits != 0 || other.root.Samples != 0)
            throw new InvalidOperationException("A legal turn should transfer without its visits.");
        var allowed = other.root.Edges.First(e => e.Placement.HasValue && e.Placement != borrowed.Placement);
        other.root.PlacementFilter = new() { allowed.Placement.Value };
        other.root.UpdatePlacementFilter();
        if (other.TryTurnLine(other.root, [borrowed], out _) != null)
            throw new InvalidOperationException("A borrowed turn bypassed the placement filter.");
        Console.WriteLine("PASS search reuse: placement prices, local rewards, seeded rollouts and legal turn suggestions.");
    }

    static void CheckForcedReply(CastleAnalysisTree tree)
    {
        var root = tree.root;
        var placement = root.Edges.First(edge => edge.Placement.HasValue &&
            root.Edges.Count(other => other.Placement == edge.Placement) == 1);
        root.PlacementFilter = new() { placement.Placement.Value };
        root.UpdatePlacementFilter();

        // Another path also reaches this settlement. Its direct rollouts win,
        // but the locked continuation only wins once in four samples.
        var settlement = new Node(2, 1, tree.simulation) { Direct = RefillSamples([5, 5, 5, 5]) };
        placement.Target = settlement;
        placement.Visits = 2;
        settlement.AddParent(root);
        var child = new Node(3, 2, tree.simulation) { Direct = RefillSamples([-3, -3, -3, 1]) };
        tree.RefreshEstimate(child);
        var selected = new Edge(101, "selected", null) { Target = child, Visits = 4 };
        var alternative = new Edge(102, "alternative", null);
        settlement.Edges.AddRange([selected, alternative]);
        tree.SetClosed(settlement, alternative, true);
        tree.RefreshAncestors(new HashSet<Node> { settlement });
        foreach (var node in new[] { settlement, root })
            if (node.Reply.WinRate != .25 || node.Reply.Margin != -2 || node.Reply.Samples != 4)
                throw new InvalidOperationException("A forced line must preserve the child estimate and effective samples.");
        if (root.Reply.Next != placement || settlement.Reply.Next != selected || root.Reply.Coverage != 0)
            throw new InvalidOperationException("Forced replies must preserve the path and incomplete coverage.");

        tree.SetClosed(settlement, alternative, false);
        tree.RefreshAncestors(new HashSet<Node> { settlement });
        if (settlement.Reply.WinRate <= .25 || settlement.Reply.WinRate >= settlement.Estimate.Wins / settlement.Estimate.Weight ||
            root.Reply.WinRate != settlement.Reply.WinRate)
            throw new InvalidOperationException("An unvisited alternative must restore smoothing only at that decision.");
        root.PlacementFilter = null;
        root.UpdatePlacementFilter();
        tree.RefreshEstimate(root);
        if (root.Reply.Samples != placement.Visits || root.Reply.WinRate <= settlement.Reply.WinRate)
            throw new InvalidOperationException("Clearing the placement filter must restore comparison across placements.");
    }

    static void CheckReplyPackages(CastleAnalysisTree tree, TreeOptions options)
    {
        var root = tree.root;
        var moves = root.Edges.Take(3).ToArray();
        foreach (var edge in root.Edges) edge.Closed = !moves.Contains(edge);
        root.Samples = 900;
        var board = tree.simulation.State;
        board.active = 1 - root.Seat;
        board.turn++;
        int other = 1 << board.active;
        for (int i = 0; i < moves.Length; i++)
        {
            var edge = moves[i];
            edge.Target = new Node(2 + i, 1, tree.simulation);
            edge.Open = true;
            edge.Visits = 300;
            edge.Target.Reply = new ReplyEstimate(.7 - .1 * i, 2 - i, 0, i == 0 ? 12 : 128, testedSeats: other);
        }
        void Refresh()
        {
            root.Reply = tree.ChooseReply(root);
            tree.UpdateBook(root);
        }
        Refresh();
        var book = tree.replyBooks[root];
        var leader = moves[0];
        if (root.Reply.Next != leader || Grade(root, leader) != Confidence.New ||
            !book.Lines.Select(l => l.Commands[0]).SequenceEqual(new[] { moves[1].Id, leader.Id, moves[2].Id }) ||
            tree.CounterMove(root, options) != null)
            throw new InvalidOperationException("A weak leader displaced a trusted package or a sampled alternative was rechecked.");
        leader.Target.Reply = new ReplyEstimate(.7, 2, 0, 256, testedSeats: 1 << root.Seat);
        if (Grade(root, leader) != Confidence.Preliminary)
            throw new InvalidOperationException("The acting player's own comparisons cannot certify the opponent's response.");
        leader.Target.Reply = new ReplyEstimate(.7, 2, 0, 256, testedSeats: other);
        moves[2].Target.Reply = new ReplyEstimate(.5, 0, 0, 3);
        Refresh();
        if (tree.CounterMove(root, options) != moves[2] || book.Lines[0].Confidence != Confidence.Trusted)
            throw new InvalidOperationException("A heavily visited counter with thin continuation evidence was missed.");
        var trail = new List<Step> { new(root, leader) };
        tree.RecordReviews(trail);
        tree.RecordReviews(trail);
        if (tree.ConfidenceOf(root, leader, 16) != Confidence.Trusted)
            throw new InvalidOperationException("Stability needs independent batches of visits.");
        leader.Visits += 64;
        tree.RecordReviews(trail);
        Refresh();
        if (book.Lines[0].Confidence != Confidence.Stable)
            throw new InvalidOperationException("Repeated verification of the same leading line was lost.");

        var opponent = leader.Target;
        opponent.Samples = 300;
        board.active = root.Seat;
        board.turn++;
        foreach (var move in moves)
            opponent.Edges.Add(new Edge(100 + opponent.Edges.Count, move.Id, null, move: move.Move)
            {
                Placement = move.Placement, Visits = 100, Open = true,
                Target = new Node(5 + opponent.Edges.Count, 2, tree.simulation)
                {
                    Reply = new ReplyEstimate(.8 - .1 * opponent.Edges.Count, 1, 0, 100, testedSeats: 3)
                }
            });
        opponent.Reply = tree.ChooseReply(opponent);
        tree.UpdateBook(opponent);
        if (tree.replyBooks[opponent].Lines[0].Commands[0] != moves[2].Id ||
            Grade(opponent, opponent.Reply.Next) != Confidence.Trusted)
            throw new InvalidOperationException("Opponent packages must minimize our win rate.");
        opponent.Edges[0].Visits = opponent.Edges[1].Visits = 1;
        opponent.Reply = tree.ChooseReply(opponent);
        Refresh();
        if (Grade(root, leader) != Confidence.Preliminary || book.Reviews != 0)
            throw new InvalidOperationException("A deeper comparison masked an untested immediate reply.");
        Console.WriteLine("PASS reply packages for both seats, challenges, evidence and stability.");
    }

    static void CheckSearchAllocation(CastleAnalysisTree tree, TreeOptions options)
    {
        var budget = new SearchBudget();
        int reviews = 0, checks = 0, probes = 0;
        for (int i = 0; i < 100; i++)
        {
            tree.NextTrial(options, ref budget.ReviewCredit, ref budget.ReviewChallenger, out bool review);
            if (review) { reviews++; continue; }
            var slot = budget.Next(options.ReplyReviewPercent);
            if (slot.Discover >= 0) checks++;
            if (slot.Validate) probes++;
        }
        if ((reviews, checks, probes) != (15, 10, 25))
            throw new InvalidOperationException("Automatic search failed to separate its review and exploration budgets.");

        var root = tree.root;
        var wells = root.Edges.Where(edge => edge.Move.Second == 7).Take(3).ToArray();
        if (wells.Length != 3 || wells.Any(edge => !edge.Effects.HasFlag(PlacementEffect.Well)))
            throw new InvalidOperationException("Well placements must be recognized from the public board.");
        for (int i = 0; i < wells.Length; i++) wells[i].SettlementPriority = 1000 - i;
        var first = tree.SelectionCandidates(root, options);
        if (first[0] != wells[0] || first[1] != wells[1] ||
            (first[2].Effects & ~(first[0].Effects | first[1].Effects)) == 0)
            throw new InvalidOperationException("The third placement must cover a new effect when possible.");

        var board = tree.simulation.State;
        board.placed = true;
        board.tasks.Add(Catalog.Gain(Resource.Any, 2));
        var sub = new Node(2, 1, tree.simulation);
        tree.Prepare(sub);
        if (!sub.Subaction || tree.MinimumFor(sub, options) != 4 || tree.SelectionCandidates(sub, options).Count != 2)
            throw new InvalidOperationException("Resource allocations should start with two alternatives.");
        sub.Samples = 4;
        if (tree.SelectionCandidates(sub, options).Count != 3 ||
            tree.SelectionCandidates(sub, new TreeOptions(subactionMinimumSamples: 8)).Count != 2 ||
            tree.MinimumFor(sub, GameOptions) != 16)
            throw new InvalidOperationException("Subaction expansion must use its local samples and separate minimum.");

        // Restrict the fixture to three actions to test both directions and recovery.
        foreach (var edge in root.Edges) edge.Closed = !first.Contains(edge);
        root.Samples = 192;
        for (int i = 0; i < first.Count; i++)
        {
            var edge = first[i];
            edge.Visits = 64;
            edge.Open = true;
            edge.Target = new Node(3 + i, 1, tree.simulation);
            edge.Target.Estimate = RefillSamples(Enumerable.Repeat(1, 64).ToArray());
            edge.Target.Reply = new ReplyEstimate(.60 - .02 * i, 1, 64, 64);
        }
        foreach (int slot in new[] { 0, 1, 2, 3 })
        {
            root.Reply = tree.ChooseReply(root);
            if (tree.VerificationCandidate(root, options, slot) != first[new[] { 0, 1, 0, 2 }[slot]])
                throw new InvalidOperationException("Verification must rotate between the leader and its two challengers.");
        }
        if (tree.Select(root, options, exploreLowerRank: true) != first[2])
            throw new InvalidOperationException("The lower-ranked placement probe ignored the last third.");
        first[2].Target.Reply = new ReplyEstimate(.01, -5, 64, 64);
        if (KeepCompetitive(first.ToList(), 16, maximize: true) != first[2] ||
            tree.Select(root, options) != first[2])
            throw new InvalidOperationException("A losing placement must be reduced and periodically revisited.");
        root.Samples++;
        if (tree.Select(root, options, exploreLowerRank: true) == first[2])
            throw new InvalidOperationException("Lower-ranked exploration must respect reduced sampling.");
        first[2].Target.Reply = new ReplyEstimate(.01, -5, 1, 1);
        if (KeepCompetitive(first.ToList(), 16, maximize: true) != null)
            throw new InvalidOperationException("Under-supported placements must stay eligible.");
        first[2].Target.Reply = new ReplyEstimate(.58, 1, 64, 64);
        if (KeepCompetitive(first.ToList(), 16, maximize: true) != null)
            throw new InvalidOperationException("A recovered placement must rejoin the normal candidates.");
        Console.WriteLine("PASS search allocation: action diversity, subaction budget, verification and reversible throttling.");
    }

    internal static void CheckRefillAverages(AiPreset preset)
    {
        CheckRefillBackup(preset, 1, seat: 0);
        CheckRefillBackup(preset, State.RoundCount - 1, seat: 1);
        CheckRefillBackup(preset, State.RoundCount, seat: 0);
        CheckRefillBackup(preset, State.RoundCount, seat: 1);
        CheckRefillBackup(preset, State.RoundCount, seat: 0, trackRange: false);
        CheckNestedRefillRange(preset);
        Console.WriteLine("PASS analysis refill: natural weighted averages and sampled ranges through refills, decisions and dice in all rounds.");
    }

    static void CheckRefillBackup(AiPreset preset, int round, int seat, bool trackRange = true)
    {
        var start = Rules.NewGame(2, 419).State;
        start.active = 0;
        start.round = round;
        start.phase = Phase.Playing;
        var tree = new CastleAnalysisTree(start, preset, DuelGoal.Normal, DuelGoal.Normal, 12, 45,
            prepareRoot: false, trackRefillMarginRange: trackRange);
        var board = tree.simulation.State;
        board.active = seat;
        var promotion = new Node(2, 1, tree.simulation);
        board.diplomatDeck.Clear();
        board.diplomatDeck.AddRange(new[] { 202, 207 });
        board.tasks.Add(new Effect("refill-room", 1, 3));
        var refill = new Node(3, 2, tree.simulation);
        board.tasks.Clear();

        // Only six of the nine visits to the first draw came from natural draws.
        AddDraw(4, "chance:202", new[] { 3, 3, -15, 3, 3, -15, 3, 3, -15 }, naturalVisits: 6);
        tree.RefreshEstimate(refill);
        if (trackRange && refill.Reply.RefillMarginRange != (-3.0, -3.0))
            throw new InvalidOperationException("The refill range includes an outcome before it was sampled.");
        AddDraw(5, "chance:207", new[] { 12, -3, -3, 12, -3, -3, 12, -3, -3, 12, -3, -3 }, naturalVisits: 12);
        promotion.Edges.Add(new Edge(3, "climb:0:4", "climb") { Target = refill, Visits = 21 });
        tree.root.Edges.Add(new Edge(4, "place:0:1", "place") { Target = promotion, Visits = 22 });
        promotion.Direct = RefillSamples(new[] { 20 });
        tree.root.Direct = RefillSamples(new[] { 20 });
        tree.RefreshEstimate(refill);
        tree.RefreshEstimate(promotion);
        tree.RefreshEstimate(tree.root);

        const double naturalMargin = 1.0 / 3, naturalWinRate = 4.0 / 9;
        if (Math.Abs(refill.Estimate.Margin - naturalMargin) > 1e-9 ||
            Math.Abs(tree.root.Estimate.Margin - (naturalMargin * 21 + 40) / 23) > 1e-9)
            throw new InvalidOperationException("Refill backup changed the natural score statistics.");

        (double Min, double Max)? range = trackRange ? (-3.0, 2.0) : null;
        foreach (var node in new[] { refill, promotion, tree.root })
        {
            if (node.Reply.RefillMarginRange != range)
                throw new InvalidOperationException($"Round {round}, seat {seat}: the sampled refill range did not reach node {node.Id}.");
            if (node.Reply.Margin is not double margin || node.Reply.WinRate is not double winRate ||
                Math.Abs(margin - naturalMargin) > 1e-9 || Math.Abs(winRate - naturalWinRate) > 1e-9)
                throw new InvalidOperationException($"Round {round}, seat {seat}: the natural weighted refill did not reach node {node.Id}.");
        }

        void AddDraw(int id, string name, int[] margins, long naturalVisits)
        {
            var target = new Node(id, 3, tree.simulation) { Direct = RefillSamples(margins) };
            tree.RefreshEstimate(target);
            refill.Edges.Add(new Edge(id - 3, name, name)
                { Target = target, Visits = margins.Length, NaturalVisits = naturalVisits });
        }
    }

    static void CheckNestedRefillRange(AiPreset preset)
    {
        var start = Rules.NewGame(2, 419).State;
        start.active = 0;
        start.round = State.RoundCount - 1;
        start.phase = Phase.RoundEnd;
        var tree = new CastleAnalysisTree(start, preset, DuelGoal.Normal, DuelGoal.Normal, 12, 45,
            prepareRoot: false, trackRefillMarginRange: true);
        var board = tree.simulation.State;
        board.round = State.RoundCount;
        board.phase = Phase.Playing;
        board.stewardDeck.Clear();
        board.stewardDeck.AddRange(new[] { 101, 110 });
        board.diplomatDeck.Clear();
        board.diplomatDeck.AddRange(new[] { 202, 207 });
        board.tasks.Add(new Effect("refill-room", 1, 1));
        var outer = new Node(2, 1, tree.simulation);
        board.tasks[0] = new Effect("refill-room", 1, 3);
        var inner = new Node(3, 2, tree.simulation);
        board.tasks.Clear();

        AddOutcome(inner, ScoreAfter(4, 3, -4), 1);
        AddOutcome(inner, ScoreAfter(5, 3, 8), 1);
        tree.RefreshEstimate(inner);
        AddOutcome(outer, inner, 1);
        AddOutcome(outer, ScoreAfter(6, 2, 1), 2);
        tree.RefreshEstimate(outer);
        AddOutcome(tree.root, outer, 3);
        AddOutcome(tree.root, ScoreAfter(7, 1, 5), 1);
        tree.RefreshEstimate(tree.root);

        if (outer.Reply.RefillMarginRange != (-4.0, 8.0) || tree.root.Reply.RefillMarginRange != (-1.75, 7.25))
            throw new InvalidOperationException("Nested refill bounds did not reach the weighted dice reply.");
        if (inner.Reply.Margin != 2 || outer.Reply.Margin != 4.0 / 3 || tree.root.Reply.Margin != 2.25)
            throw new InvalidOperationException("Nested refill averages did not reach the weighted dice reply.");

        Node ScoreAfter(int id, int depth, int margin)
        {
            var node = new Node(id, depth, tree.simulation) { Direct = RefillSamples(new[] { margin }) };
            tree.RefreshEstimate(node);
            return node;
        }

        static void AddOutcome(Node parent, Node target, long visits) =>
            parent.Edges.Add(new Edge(target.Id, $"chance:{target.Id}", null)
                { Target = target, Visits = visits, NaturalVisits = visits });
    }

    static Stats RefillSamples(int[] margins)
    {
        var stats = new Stats();
        var utilities = new double[2];
        foreach (int margin in margins) stats.Add(40 + margin, 40, margin > 0, utilities);
        return stats;
    }
}

namespace WhiteCastle;

internal sealed partial class CastleAnalysisTree
{
    internal sealed record PackageCheckpoint(string[][] Lines, long LastReview, int Reviews, TrialCheckpoint[] Trials);
    internal sealed record TrialCheckpoint(int Origin, string[] Commands, int Played, int Won, int Target);

    PackageCheckpoint CapturePackages(Node node)
    {
        if (!node.Placement || !UsesSettlementOrder(node)) return null;
        replyBooks.TryGetValue(node, out var book);
        var lines = book?.Lines.Select(line => line?.Commands).ToArray();
        var trials = new List<TrialCheckpoint>();
        if (turnTrials.TryGetValue(node, out var local))
        {
            foreach (var trial in local)
            {
                if (trial.Played < InitialTurnSamples || !node.Allows(trial.Edge)) continue;
                // A borrowed proposal can refer to a different, equivalent die.
                var commands = (string[])trial.Line.Commands.Clone();
                commands[0] = trial.Edge.Id;
                trials.Add(new(trial.Line.Origin, commands, trial.Played, trial.Won, trial.Target));
            }
        }
        if (trials.Count == 0 && (lines == null || lines.All(line => line == null))) return null;
        return new(lines, book?.LastReview ?? 0, book?.Reviews ?? 0, trials.ToArray());
    }

    // Replay local evidence against the restored board. Never import a
    // recommendation's rate, margin, or exact status from the file.
    void RestoreTrials(Node node, PackageCheckpoint saved, int nodeCount)
    {
        if (saved.Trials == null || saved.Trials.Length > TrialsPerNode ||
            saved.Lines != null && saved.Lines.Length != 3 || saved.Reviews is < 0 or > 2 ||
            saved.LastReview < saved.Reviews * FinalTurnSamples || saved.LastReview > node.Samples)
            throw new InvalidDataException("Invalid action package.");
        if (saved.Trials.Length == 0) return;
        var trials = new List<TurnTrial>(saved.Trials.Length);
        foreach (var item in saved.Trials)
        {
            if (item?.Commands is not { Length: > 0 and <= PlacementProbeActions } ||
                item.Origin < 1 || item.Origin > nodeCount || item.Played < InitialTurnSamples ||
                item.Won < 0 || item.Won > item.Played ||
                item.Target is not (InitialTurnSamples or IntermediateTurnSamples or FinalTurnSamples))
                throw new InvalidDataException("Invalid package statistics.");
            var edge = node.Edges.Find(e => e.Id == item.Commands[0]);
            var line = new TurnLine { Origin = item.Origin, Commands = (string[])item.Commands.Clone() };
            if (edge == null || !AlreadyPlayed(edge, line, item.Played) ||
                !EvaluateTurn(node, edge, line, ActingMargin(simulation, node.Seat), out line.Gain) ||
                trials.Any(t => t.Line.Commands.SequenceEqual(item.Commands)))
                throw new InvalidDataException("Inconsistent package path.");
            trials.Add(new TurnTrial { Edge = edge, Line = line, Played = item.Played, Won = item.Won,
                Target = item.Target });
        }
        turnTrials.Add(node, trials);
    }

    void RestoreBook(Node node, PackageCheckpoint saved)
    {
        if (!node.Placement || !UsesSettlementOrder(node)) return;
        if (turnTrials.TryGetValue(node, out var trials))
        {
            trials.RemoveAll(t => !node.Allows(t.Edge));
            restoredTrials += trials.Count;
        }
        // Also recovers current replies from pre-v14 archives. A fresh solve
        // can change the principal line, so restore stability only on a match.
        UpdateBook(node);
        if (saved?.Lines == null || saved.Reviews == 0 ||
            !replyBooks.TryGetValue(node, out var book) ||
            book.Lines[0] is not { Confidence: Confidence.Trusted } primary ||
            saved.Lines[0] is not { Length: > 0 } commands || !commands.SequenceEqual(primary.Commands) ||
            node.Reply.Next?.Id != commands[0] || saved.LastReview > node.Reply.Next.Visits) return;
        book.LastReview = saved.LastReview;
        book.Reviews = saved.Reviews;
        UpdateBook(node);
    }
}

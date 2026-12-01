using WhiteCastle;

namespace WhiteCastle.AiTools;

static class FourthHandComparison
{
    internal sealed record Value(int Margin,bool Won);
    internal sealed record Sample(string Report,int Seed,string Game,int ActionIndex,State State,string[] Original,
        int Nodes,bool OriginallyExact,Value Recorded);
    sealed record Result(string Report,int Seed,string Game,int ActionIndex,int NodeLimit,int Nodes,
        bool OriginallyExact,string Proof,string[] Original,string[] Alternative,Value Baseline,Value Candidate);

    internal static int Run(Arguments args)
    {
        string[] sources = args.Many("report").ToArray();
        int jobs = args.Int("jobs",1,1,64);
        string output = args.Text("output");
        bool compactLastHandKey = args.Flag("compact-last-hand-key");
        args.Done();
        var preset = Program.Current("strong-2p");
        var samples = ReadSamples(sources,preset);
        if (samples.Count == 0) throw new InvalidDataException("No recorded fourth-hand proofs for the formal preset.");
        var candidate = preset.Copy();
        candidate.retainFourthHandImprovement = true;
        candidate.compactLastHandKey = compactLastHandKey;
        var results = new Result[samples.Count];
        int completed = 0;
        Parallel.For(0,samples.Count,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },i =>
        {
            var sample = samples[i];
            // Leave a node for the final budget check on completed proofs.
            int limit = sample.Nodes+(sample.OriginallyExact ? 1 : 0);
            var solver = new CastleEndgameSearch(candidate);
            var plan = sample.Original.Select(move=>new CastleMove(move)).ToList();
            var proof = solver.ProveFourthHand(sample.State,plan,long.MaxValue,Program.Stop.Token,limit);
            string[] alternative = plan.Select(move=>move.Id).ToArray();
            var baseline = Score(sample.State,sample.Original,preset);
            if (baseline != sample.Recorded) throw new InvalidDataException("Exact replies did not match the recorded result.");
            var value = alternative.SequenceEqual(sample.Original) ? baseline : Score(sample.State,alternative,preset);
            if (value.Margin < baseline.Margin || value.Margin == baseline.Margin && baseline.Won && !value.Won)
                throw new InvalidDataException("The fourth-hand plan lost exact value.");
            results[i] = new Result(sample.Report,sample.Seed,sample.Game,sample.ActionIndex,limit,solver.Nodes,
                sample.OriginallyExact,proof.ToString(),sample.Original,alternative,baseline,value);
            Console.WriteLine($"{Interlocked.Increment(ref completed)}/{samples.Count}: {sample.Seed}/{sample.Game}, " +
                $"{proof} at {solver.Nodes}/{limit} nodes, margin {baseline.Margin} -> {value.Margin}.");
        });
        Program.Save(new { Sources=sources, Positions=results },"ai-diagnostics","fourth-hand-compare",output);
        return 0;
    }

    internal static List<Sample> ReadSamples(string[] sources,AiPreset preset)
    {
        var samples = new List<Sample>();
        foreach (string path in sources)
            foreach (var comparison in Program.Read<MatchReport>(path).Comparisons)
            {
                bool formalA = comparison.NameA == "current";
                if (formalA == (comparison.NameB == "current") || !Program.Equal(formalA ? comparison.A : comparison.B,preset))
                    throw new InvalidDataException("Expected the current formal preset on one side.");
                foreach (var pair in comparison.Pairs)
                {
                    Capture(pair,pair.Original,"original",formalA ? pair.Plan.FirstSeat : pair.Plan.SecondSeat);
                    Capture(pair,pair.Swapped,"swapped",formalA ? pair.Plan.SecondSeat : pair.Plan.FirstSeat);
                }

                void Capture(PairResult pair,GameResult game,string side,int seat)
                {
                    int step = 0;
                    Matches.ReplayGame(pair.Plan,game,(rules,turn) =>
                    {
                        int index = step++;
                        if (turn.Seat != seat || turn.EndgameAlgorithm is not ("fourth-hand-exact" or "fourth-hand-mcts")) return;
                        var state = rules.State;
                        if (state.players.Length != 2 || state.round != State.RoundCount || state.turn != 3 ||
                            turn.PlannedContinuation || turn.EndgameNodes <= 0)
                            throw new InvalidDataException("Expected a recorded two-player fourth-hand proof.");
                        string[] moves = game.Turns.Skip(index+1).TakeWhile(move=>move.PlannedContinuation)
                            .Prepend(turn).Select(move=>move.Move).ToArray();
                        samples.Add(new Sample(path,pair.Plan.Seed,side,index,state.Copy(),moves,turn.EndgameNodes,
                            turn.EndgameAlgorithm == "fourth-hand-exact",
                            new Value(game.Scores[seat]-game.Scores[1-seat],game.Ranking[0] == seat)));
                    });
                }
            }
        return samples;
    }

    internal static Value Score(State state,string[] actions,AiPreset preset)
    {
        var rules = new Rules(ChainComparison.Settle(state,actions));
        var solver = new CastleEndgameSearch(preset);
        var plan = new List<CastleMove>();
        while (rules.State.phase != Phase.Finished)
        {
            solver.PlanByPlacement(rules.State,plan,Program.Stop.Token);
            foreach (var move in plan) rules.Apply(move.Id);
        }
        var scores = rules.Scores();
        int seat = state.active;
        return new Value(scores.Single(score=>score.player == seat).total-scores.Single(score=>score.player != seat).total,
            scores[0].player == seat);
    }
}

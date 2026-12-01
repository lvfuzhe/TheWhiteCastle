using WhiteCastle;
using Value = WhiteCastle.AiTools.FourthHandComparison.Value;

namespace WhiteCastle.AiTools;

static class FourthHandHints
{
    sealed record Case(string Source,int Seed,int ActionIndex,State State,Turn Original,Turn Swapped,bool CompareCache);
    sealed record Hint(int Iterations,string[] Moves,Value Outcome);
    sealed record Proof(bool CompactKey,string Status,int Nodes,string[] Plan,Value Outcome);
    sealed record Row(Hint Hint,Proof[] Proofs);
    sealed record Result(string Source,int Seed,int ActionIndex,int Seat,Turn Original,Turn Swapped,int NodeLimit,Row[] Hints);
    sealed record BaselineResult(string Source,int Seed,string Game,int ActionIndex,int Seat,Hint[] Hints);

    internal static int Run(Arguments args)
    {
        string[] sources = args.Many("report");
        int[] baselineIterations = args.Many("baseline-iterations").Select(value=>
            int.TryParse(value,out int count) && count >= 1 && count <= 20000 ? count :
                throw new ArgumentException("--baseline-iterations must be between 1 and 20000.")).Distinct().Order().ToArray();
        int jobs = args.Int("jobs",1,1,64);
        string output = args.Text("output");
        args.Done();
        var preset = Program.Current("strong-2p");
        if (baselineIterations.Length > 0)
            return CompareBaselineHints(sources,preset,baselineIterations,jobs,output);
        var samples = ReadCases(sources,preset);
        if (samples.Length == 0) throw new InvalidDataException("No matching fourth-hand positions in the supplied reports.");
        var results = new Result[samples.Length];
        int completed = 0;
        Parallel.For(0,samples.Length,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },i =>
        {
            var sample = samples[i];
            // Leave room for the final budget check when the smaller proof completed.
            int limit = Math.Min(NodeLimit(sample.Original),NodeLimit(sample.Swapped));
            int[] budgets = new[] { sample.Original.Iterations,sample.Swapped.Iterations }.Distinct().Order().ToArray();
            var search = new CastleSearch(preset,2);
            int seed = Matches.DecisionSeed(sample.Seed,sample.ActionIndex,sample.State.active);
            var rows = budgets.Select(iterations =>
            {
                var hint = PlanHint(search,sample.State,preset,seed,iterations);
                var proofs = sample.CompareCache
                    ? new[] { Prove(sample.State,hint,preset,limit,false),Prove(sample.State,hint,preset,limit,true) }
                    : Array.Empty<Proof>();
                if (proofs.Length == 2 && proofs.All(proof=>proof.Status == "Exact") && proofs[0].Outcome != proofs[1].Outcome)
                    throw new InvalidDataException("Exact proofs disagreed on the outcome.");
                return new Row(hint,proofs);
            }).ToArray();
            results[i] = new Result(sample.Source,sample.Seed,sample.ActionIndex,sample.State.active,sample.Original,sample.Swapped,limit,rows);
            Console.WriteLine($"{Interlocked.Increment(ref completed)}/{samples.Length}: {sample.Seed}, " +
                string.Join(" / ",rows.Select(row=>$"{row.Hint.Iterations} iterations, margin {row.Hint.Outcome.Margin}")));
        });
        Program.Save(new { Sources=sources, Positions=results },"ai-diagnostics","fourth-hand-hints",output);
        return 0;
    }

    static int CompareBaselineHints(string[] sources,AiPreset preset,int[] budgets,int jobs,string output)
    {
        if (budgets.Length < 2) throw new ArgumentException("Supply at least two distinct --baseline-iterations values.");
        var samples = FourthHandComparison.ReadSamples(sources,preset).DistinctBy(sample=>sample.Seed).ToArray();
        if (samples.Length == 0) throw new InvalidDataException("No recorded formal fourth-hand positions.");
        var results = new BaselineResult[samples.Length];
        Parallel.For(0,samples.Length,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },i =>
        {
            var sample = samples[i];
            var search = new CastleSearch(preset,2);
            int seed = Matches.DecisionSeed(sample.Seed,sample.ActionIndex,sample.State.active);
            var hints = budgets.Select(iterations=>PlanHint(search,sample.State,preset,seed,iterations)).ToArray();
            results[i] = new BaselineResult(sample.Report,sample.Seed,sample.Game,sample.ActionIndex,sample.State.active,hints);
            Console.WriteLine($"{sample.Seed}/{sample.Game}: " +
                string.Join(" / ",hints.Select(hint=>$"{hint.Iterations} iterations, margin {hint.Outcome.Margin}")));
        });
        Program.Save(new { Sources=sources, Positions=results },"ai-diagnostics","fourth-hand-hints",output);
        return 0;
    }

    static Hint PlanHint(CastleSearch search,State state,AiPreset preset,int seed,int iterations)
    {
        var plan = new List<CastleMove>();
        search.Capture(state);
        search.PlanTurn(seed,plan,Program.Stop.Token,iterations:iterations,milliseconds:0);
        if (search.CompletedIterations != iterations) throw new InvalidDataException("Did not reproduce the requested iteration budget.");
        string[] moves = plan.Select(move=>move.Id).ToArray();
        return new Hint(iterations,moves,FourthHandComparison.Score(state,moves,preset));
    }

    static Case[] ReadCases(string[] sources,AiPreset preset)
    {
        var cases = new List<Case>();
        foreach (string source in sources)
            foreach (var comparison in Program.Read<MatchReport>(source).Comparisons)
            {
                if (!Program.Equal(comparison.A,preset) && !Program.Equal(comparison.B,preset))
                    throw new InvalidDataException("Expected the current formal preset on one side.");
                bool compareCache = comparison.A.compactLastHandKey != comparison.B.compactLastHandKey;
                foreach (var pair in comparison.Pairs)
                {
                    if (pair.Plan.Players != 2) throw new InvalidDataException("Expected a two-player match.");
                    var original = pair.Original.Turns;
                    var swapped = pair.Swapped.Turns;
                    int index = Array.FindIndex(original,IsFourthHandProof);
                    int otherIndex = Array.FindIndex(swapped,IsFourthHandProof);
                    Matches.VerifyGame(pair.Plan,pair.Swapped);
                    int step = 0;
                    Matches.ReplayGame(pair.Plan,pair.Original,(rules,turn) =>
                    {
                        if (step++ != index || index != otherIndex) return;
                        if (!original.Take(index).Select(move=>move.Move).SequenceEqual(swapped.Take(index).Select(move=>move.Move))) return;
                        var state = rules.State;
                        if (state.round != State.RoundCount || state.turn != 3 || state.placed || state.tasks.Count != 0 ||
                            turn.Iterations <= 0 || swapped[index].Iterations <= 0 || turn.EndgameNodes <= 0 || swapped[index].EndgameNodes <= 0)
                            throw new InvalidDataException("Expected a fourth-hand placement root with recorded search budgets.");
                        cases.Add(new Case(source,pair.Plan.Seed,index,state.Copy(),turn,swapped[index],compareCache));
                    });
                }
            }
        return cases.ToArray();
    }

    static bool IsFourthHandProof(Turn turn) => turn.EndgameAlgorithm is "fourth-hand-mcts" or "fourth-hand-improved" or "fourth-hand-exact";

    static int NodeLimit(Turn turn) => turn.EndgameNodes+(turn.EndgameAlgorithm == "fourth-hand-exact" ? 1 : 0);

    static Proof Prove(State state,Hint hint,AiPreset baseline,int limit,bool compact)
    {
        var preset = baseline.Copy();
        preset.compactLastHandKey = compact;
        preset.retainFourthHandImprovement = true;
        var solver = new CastleEndgameSearch(preset);
        var plan = hint.Moves.Select(move=>new CastleMove(move)).ToList();
        var status = solver.ProveFourthHand(state,plan,long.MaxValue,Program.Stop.Token,limit);
        string[] moves = plan.Select(move=>move.Id).ToArray();
        var value = moves.SequenceEqual(hint.Moves) ? hint.Outcome : FourthHandComparison.Score(state,moves,baseline);
        if (value.Margin < hint.Outcome.Margin || value.Margin == hint.Outcome.Margin && hint.Outcome.Won && !value.Won)
            throw new InvalidDataException("Proof returned an inferior fourth-hand plan.");
        return new Proof(compact,status.ToString(),solver.Nodes,moves,value);
    }
}

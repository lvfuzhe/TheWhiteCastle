using System.Diagnostics;
using WhiteCastle;
using Value = WhiteCastle.AiTools.FourthHandComparison.Value;

namespace WhiteCastle.AiTools;

static class FourthHandTiming
{
    sealed record SearchResult(int Iterations,double HintMilliseconds,double TotalMilliseconds,string Algorithm,int ProofNodes,
        string[] Hint,Value HintOutcome,string[] Plan,Value Outcome);
    sealed record Result(string Source,int Seed,string Game,int ActionIndex,int Seat,bool CandidateFirst,
        SearchResult Baseline,SearchResult Candidate);
    sealed record Report(string[] Sources,int CandidateMctsMilliseconds,int Iterations,int Milliseconds,int Jobs,Result[] Positions);

    internal static int Run(Arguments args)
    {
        string[] sources = args.Many("report");
        var seeds = args.Many("seed").Select(int.Parse).ToHashSet();
        int milliseconds = args.Int("mcts-milliseconds",5000,1,30000);
        int jobs = args.Int("jobs",1,1,64);
        string output = args.Text("output");
        args.Done();
        var baseline = Program.Current("strong-2p");
        var candidate = baseline.Copy();
        candidate.fourthHandMctsMilliseconds = milliseconds;
        var samples = FourthHandComparison.ReadSamples(sources,baseline)
            .Where(sample=>seeds.Count == 0 || seeds.Contains(sample.Seed)).DistinctBy(sample=>sample.Seed).ToArray();
        if (samples.Length == 0 || seeds.Count > 0 && samples.Length != seeds.Count)
            throw new InvalidDataException("Supplied reports do not cover the requested fourth-hand seeds.");
        var results = new Result[samples.Length];
        int finished = 0;
        Parallel.For(0,samples.Length,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },i =>
        {
            var sample = samples[i];
            bool candidateFirst = i%2 == 1;
            var first = Search(sample,candidateFirst ? candidate : baseline,baseline);
            var second = Search(sample,candidateFirst ? baseline : candidate,baseline);
            var a = candidateFirst ? second : first;
            var b = candidateFirst ? first : second;
            if (a.Algorithm == "fourth-hand-exact" && b.Algorithm == "fourth-hand-exact" && a.Outcome != b.Outcome)
                throw new InvalidDataException("Complete fourth-hand proofs disagreed on the outcome.");
            results[i] = new Result(sample.Report,sample.Seed,sample.Game,sample.ActionIndex,sample.State.active,candidateFirst,a,b);
            Console.WriteLine($"{Interlocked.Increment(ref finished)}/{samples.Length}: {sample.Seed}/{sample.Game}, " +
                $"{a.Iterations} -> {b.Iterations} iterations, {a.Algorithm} -> {b.Algorithm}, margin {a.Outcome.Margin} -> {b.Outcome.Margin}.");
        });
        Program.Save(new Report(sources,milliseconds,baseline.IterationsFor(State.RoundCount),
            baseline.MillisecondsFor(State.RoundCount),jobs,results),"ai-diagnostics","fourth-hand-timing",output);
        return 0;
    }

    static SearchResult Search(FourthHandComparison.Sample sample,AiPreset preset,AiPreset scoring)
    {
        var search = new CastleSearch(preset,2);
        var plan = new List<CastleMove>();
        string[] hint = null;
        double hintMilliseconds = 0;
        search.Capture(sample.State);
        int seed = Matches.DecisionSeed(sample.Seed,sample.ActionIndex,sample.State.active);
        long started = Stopwatch.GetTimestamp();
        search.PlanObserver = (stage,moves) =>
        {
            if (stage != CastleSearch.PlanStage.BeforeFourthHandProof) return;
            hintMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            hint = moves.Select(move=>move.Id).ToArray();
        };
        search.PlanTurn(seed,plan,Program.Stop.Token);
        double totalMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (hint == null || search.EndgameAlgorithm is not ("fourth-hand-exact" or "fourth-hand-mcts"))
            throw new InvalidDataException("Expected a timed fourth-hand proof.");
        string[] moves = plan.Select(move=>move.Id).ToArray();
        var hintOutcome = FourthHandComparison.Score(sample.State,hint,scoring);
        var outcome = moves.SequenceEqual(hint) ? hintOutcome : FourthHandComparison.Score(sample.State,moves,scoring);
        return new SearchResult(search.CompletedIterations,hintMilliseconds,totalMilliseconds,search.EndgameAlgorithm,
            search.EndgameNodes,hint,hintOutcome,moves,outcome);
    }
}

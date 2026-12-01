using System.Diagnostics;
using System.Text.Json.Serialization;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class ChainComparison
{
    const int ContinuationIterations = 512;
    const int ExactNodeLimit = 1_000_000;
    const int ExactSeconds = 20;
    static readonly int[] Seeds = { 173087, 318271, 480881, 652723, 811447, 912049, 1408121, 1630159 };

    sealed record Stage(string Name, string[] Plan);
    sealed record Outcome(int? Seed, int BaselineMargin, int PriorMargin);
    sealed record Result(int GameSeed, int ActionIndex, string Game, int Round, int Turn, int SearchSeed, string Placement,
        string[] CommonPrefix, string BaselineNext, string PriorNext, string FirstDifferentStage,
        Stage[] BaselineStages, Stage[] PriorStages, bool SameSettledPosition, string Method, Outcome[] Outcomes,
        double MeanMarginChange,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string PriorPlacement);
    sealed record Report(int Version, string Source, int RootIterations, int ContinuationIterations, int ExactNodeLimit,
        int ExactSeconds, int[] Seeds, Result[] Positions);

    internal static int Run(Arguments args)
    {
        string source = Path.GetFullPath(args.Text("report") ?? throw new ArgumentException("Supply --report PATH."));
        string output = args.Text("output");
        int jobs = args.Int("jobs",1,1,64);
        int rootIterations = args.Int("iterations",3200,1,20000);
        bool placementDifferences = args.Flag("placement-differences");
        args.Done();
        var original = Program.Read<RootComparison.Report>(source);
        if (original.Version != 1 || original.Baseline.id != "strong-2p" || original.Baseline.finalRoundSearch != "placement")
            throw new InvalidDataException("Expected a strong two-player root comparison with placement endgame search.");
        if (!original.Summary.Any(summary=>summary.Budget == rootIterations))
            throw new InvalidDataException($"The root report has no results at {rootIterations} iterations.");
        var cases = original.Positions.Select(entry=>(Entry:entry,Run:entry.Runs.Single(run=>run.Budget == rootIterations))).Where(item=>
        {
            var run = item.Run;
            string baselinePlacement = RootComparison.Placement(run.Baseline.Plan);
            string priorPlacement = RootComparison.Placement(run.Prior.Plan);
            return baselinePlacement != null && priorPlacement != null &&
                (baselinePlacement != priorPlacement) == placementDifferences &&
                !run.Baseline.Plan.SequenceEqual(run.Prior.Plan);
        }).ToArray();
        string group = placementDifferences ? "placement" : "same-placement plan";
        if (cases.Length == 0) throw new InvalidDataException($"No {group} differences at {rootIterations} iterations.");

        var continuation = original.Baseline.Copy();
        continuation.placementPolicy = null;

        int completed = 0;
        var results = new Result[cases.Length];
        Console.WriteLine($"Reviewing {cases.Length} {group} differences.");
        Parallel.For(0,cases.Length,new ParallelOptions {
            MaxDegreeOfParallelism=jobs, CancellationToken=Program.Stop.Token
        },i =>
        {
            var (entry,run) = cases[i];
            var result = Compare(entry,run,original.Baseline,original.Prior,continuation);
            results[i] = result;
            Console.WriteLine($"{Interlocked.Increment(ref completed)}/{cases.Length}: {result.GameSeed}/{result.ActionIndex} " +
                $"{result.FirstDifferentStage}, {result.BaselineNext} / {result.PriorNext}, {result.Method}, " +
                $"prior minus baseline {result.MeanMarginChange:+0.00;-0.00;0.00}.");
        });
        Program.Save(new Report(1,source,rootIterations,ContinuationIterations,ExactNodeLimit,ExactSeconds,Seeds,results),
            "ai-diagnostics","chain-compare",output);
        return 0;
    }

    static Result Compare(RootComparison.PositionResult entry,RootComparison.ComparisonAtBudget run,
        AiPreset baseline,AiPreset prior,AiPreset continuation)
    {
        var position = entry.Position;
        var state = position.State;
        var baselineSearch = new CastleSearch(baseline,2);
        var baseTrace = Trace(baselineSearch,state,entry.SearchSeed,run.Baseline);
        var priorTrace = Trace(new CastleSearch(prior,2),state,entry.SearchSeed,run.Prior);
        string stage = !baseTrace[0].Plan.SequenceEqual(priorTrace[0].Plan) ? "mcts" :
            !baseTrace[1].Plan.SequenceEqual(priorTrace[1].Plan) ? "exchange-deferral" : "turn-review";
        var a = run.Baseline.Plan;
        var b = run.Prior.Plan;
        string placement = RootComparison.Placement(a);
        string priorPlacement = RootComparison.Placement(b);
        int prefix = 0;
        while (prefix < Math.Min(a.Length,b.Length) && a[prefix] == b[prefix]) prefix++;

        var settledA = Settle(state,a);
        var settledB = Settle(state,b);
        var keys = new CastlePositionKeys();
        bool same = keys.Read(settledA,includeHidden:true).Equals(keys.Read(settledB,includeHidden:true));
        var continuationSearch = baseline.placementPolicy == null ? baselineSearch : new CastleSearch(continuation,2);
        int? exactA = TryExact(settledA,state.active,continuation,continuationSearch);
        int? exactB = exactA.HasValue ? TryExact(settledB,state.active,continuation,continuationSearch) : null;
        bool exact = exactA.HasValue && exactB.HasValue;
        var outcomes = exact ? new[] { new Outcome(null,exactA.Value,exactB.Value) } : Seeds.Select(seed=>
        {
            var rulesA = new Rules(settledA);
            var rulesB = new Rules(settledB);
            int marginA = RootComparison.PlayToFinish(rulesA,state.active,continuationSearch,seed,ContinuationIterations);
            int marginB = RootComparison.PlayToFinish(rulesB,state.active,continuationSearch,seed,ContinuationIterations);
            return new Outcome(seed,marginA,marginB);
        }).ToArray();
        return new Result(position.GameSeed,position.ActionIndex,position.Game,state.round,state.turn,entry.SearchSeed,
            placement,a[..prefix],a.ElementAtOrDefault(prefix),b.ElementAtOrDefault(prefix),stage,
            baseTrace,priorTrace,same,exact ? "exact" : "matched-continuation",outcomes,
            outcomes.Average(outcome=>outcome.PriorMargin-outcome.BaselineMargin),placement == priorPlacement ? null : priorPlacement);
    }

    static Stage[] Trace(CastleSearch search,State state,int seed,RootComparison.SearchResult original)
    {
        var stages = new List<Stage>();
        var plan = new List<CastleMove>();
        search.PlanObserver = (stage,moves)=>stages.Add(new Stage(stage.ToString(),moves.Select(move=>move.Id).ToArray()));
        try
        {
            search.Capture(state);
            search.PlanTurn(seed,plan,Program.Stop.Token,iterations:original.Iterations,milliseconds:0);
        }
        finally { search.PlanObserver = null; }
        if (stages.Count < 2 || search.LastMctsMove.Id != original.MctsMove ||
            search.CompletedIterations != original.Iterations || !plan.Select(move=>move.Id).SequenceEqual(original.Plan))
            throw new InvalidDataException("The reconstructed search did not reproduce the original plan.");
        return stages.ToArray();
    }

    internal static State Settle(State start,string[] plan)
    {
        if (plan.Length == 0 || plan[^1] != "confirm" || plan.Count(move=>move.StartsWith("place:",StringComparison.Ordinal)) != 1)
            throw new InvalidDataException("Expected a complete plan through placement and confirmation.");
        var rules = new Rules(start);
        for (int i=0; i<plan.Length; i++)
        {
            if (rules.State.active != start.active || rules.State.turn != start.turn ||
                rules.State.round != start.round || rules.State.phase != Phase.Playing || (plan[i] == "confirm" && i < plan.Length-1))
                throw new InvalidDataException("A plan crossed into another hand.");
            rules.Apply(plan[i]);
        }
        return rules.State;
    }

    static int? TryExact(State state,int seat,AiPreset baseline,CastleSearch search)
    {
        if (state.round != State.RoundCount || state.phase != Phase.Playing || state.turn < 3) return null;
        var rules = new Rules(state);
        if (state.turn == 3)
        {
            var exact = new CastleEndgameSearch(baseline);
            var plan = new List<CastleMove>();
            long deadline = Stopwatch.GetTimestamp()+ExactSeconds*Stopwatch.Frequency;
            if (!exact.TryPlan(state,plan,true,ExactNodeLimit,deadline,Program.Stop.Token)) return null;
            foreach (var move in plan) rules.Apply(move.Id);
            if (rules.State.turn != 4) throw new InvalidDataException("The exact reply did not finish the fourth hand.");
        }
        return RootComparison.PlayToFinish(rules,seat,search,0,ContinuationIterations);
    }
}

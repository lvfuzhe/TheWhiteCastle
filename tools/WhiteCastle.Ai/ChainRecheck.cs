using System.Diagnostics;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class ChainRecheck
{
    const int Iterations = 64;
    const int Hands = 2;
    static readonly int[] Seeds = { 1390757, 2136769, 2831981, 3667619 };

    sealed record Sample(int Seed,double OriginalUtility,double AlternativeUtility);
    sealed record Alternative(int Rank,string[] Plan,double GreedyAdvantage,double SearchAdvantage,
        double TerminalMarginChange,Sample[] Samples);
    sealed record Result(int GameSeed,int ActionIndex,string Game,Alternative[] Alternatives,int? GreedyRank,
        int? SearchRank,double GreedyMarginChange,double SearchMarginChange,double SearchMilliseconds);
    sealed record Summary(string Method,int Replacements,int Improved,int Equal,int Worsened,double MeanMarginChange);
    sealed record Report(int Version,string Source,string Roots,int Iterations,int Hands,int[] Seeds,
        int ContinuationIterations,int[] ContinuationSeeds,Summary[] Summary,Result[] Positions);

    internal static int Run(Arguments args)
    {
        string source = Path.GetFullPath(args.Text("report") ?? throw new ArgumentException("Supply --report PATH."));
        string output = args.Text("output");
        string roots = args.Text("roots");
        int jobs = args.Int("jobs",1,1,64);
        args.Done();
        var review = Program.Read<ChainReview.Report>(source);
        if (review.Version != 2 || review.Positions.Length == 0 || review.Seeds.Length == 0 ||
            Seeds.Intersect(review.Seeds).Any())
            throw new InvalidDataException("Expected an offline chain review with independent terminal continuation seeds.");
        roots = Path.GetFullPath(roots ?? review.Source);
        var original = Program.Read<RootComparison.Report>(roots);
        if (original.Version != 1 || original.Baseline.id != "strong-2p" ||
            (original.Baseline.placementPolicy?.strength ?? 0) != 0)
            throw new InvalidDataException("Expected a strong two-player comparison with a disabled baseline prior.");
        var positions = original.Positions.ToDictionary(item=>(item.Position.GameSeed,item.Position.ActionIndex,item.Position.Game));
        var results = new Result[review.Positions.Length];
        int completed = 0;
        Parallel.For(0,results.Length,new ParallelOptions
        {
            MaxDegreeOfParallelism=jobs, CancellationToken=Program.Stop.Token
        },i =>
        {
            var item = review.Positions[i];
            var position = positions[(item.GameSeed,item.ActionIndex,item.Game)];
            var result = Compare(item,position,review.SearchIterations,original.Baseline,review.Seeds);
            results[i] = result;
            Console.WriteLine($"{Interlocked.Increment(ref completed)}/{results.Length}: {result.GameSeed}/{result.ActionIndex}, " +
                $"{result.Alternatives.Length} alternatives, greedy {result.GreedyRank?.ToString() ?? "original"}, " +
                $"search {result.SearchRank?.ToString() ?? "original"}.");
        });
        var summaries = new[]
        {
            Summarize("greedy",results.Select(item=>(item.GreedyRank,item.GreedyMarginChange))),
            Summarize("search",results.Select(item=>(item.SearchRank,item.SearchMarginChange)))
        };
        foreach (var summary in summaries)
            Console.WriteLine($"{summary.Method}: {summary.Replacements} replacements, " +
                $"{summary.Improved}/{summary.Equal}/{summary.Worsened} improved/equal/worsened, " +
                $"{summary.MeanMarginChange:+0.00;-0.00;0.00} mean terminal margin.");
        Program.Save(new Report(1,source,roots,Iterations,Hands,Seeds,review.ContinuationIterations,review.Seeds,summaries,results),
            "ai-diagnostics","chain-recheck",output);
        return 0;
    }

    static Result Compare(ChainReview.Result item,RootComparison.PositionResult entry,int iterations,AiPreset baseline,
        int[] continuationSeeds)
    {
        var run = entry.Runs.Single(run=>run.Budget == iterations);
        if (!item.Original.SequenceEqual(run.Prior.Plan) || !item.Reference.SequenceEqual(run.Baseline.Plan))
            throw new InvalidDataException("The reviewed plans do not match the source position.");
        if (item.Alternatives.Length == 0)
            return new Result(item.GameSeed,item.ActionIndex,item.Game,Array.Empty<Alternative>(),null,null,0,0,0);

        var state = entry.Position.State;
        var original = ChainComparison.Settle(state,item.Original);
        var search = new CastleSearch(baseline,2);
        var evaluation = new CastleSimulation(2,baseline);
        var started = Stopwatch.GetTimestamp();
        var originalScores = Seeds.Select(seed=>ReplyUtility(original,state.active,seed,search,evaluation)).ToArray();
        var alternatives = new Alternative[item.Alternatives.Length];
        var placement = RootComparison.Placement(item.Original);
        for (int i=0; i<alternatives.Length; i++)
        {
            var alt = item.Alternatives[i];
            if (placement == null || RootComparison.Placement(alt.Plan) != placement ||
                !alt.Continuations.Select(result=>result.Seed).SequenceEqual(continuationSeeds))
                throw new InvalidDataException("The reviewed alternative does not have the same placement and continuation seeds.");
            var settled = ChainComparison.Settle(state,alt.Plan);
            var samples = Seeds.Select((seed,index)=>new Sample(seed,originalScores[index],
                ReplyUtility(settled,state.active,seed,search,evaluation))).ToArray();
            alternatives[i] = new Alternative(i+1,alt.Plan,alt.ReplyAdvantage,
                samples.Average(sample=>sample.AlternativeUtility-sample.OriginalUtility),
                alt.Continuations.Average(result=>result.AlternativeMargin-result.OriginalMargin),samples);
        }
        var greedy = Best(alternatives,alt=>alt.GreedyAdvantage);
        var searched = Best(alternatives,alt=>alt.SearchAdvantage);
        if (item.Selections[^1].SelectedRank != greedy?.Rank)
            throw new InvalidDataException("The greedy comparison did not reproduce the saved selection.");
        return new Result(item.GameSeed,item.ActionIndex,item.Game,alternatives,greedy?.Rank,searched?.Rank,
            greedy?.TerminalMarginChange ?? 0,searched?.TerminalMarginChange ?? 0,Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    static Alternative Best(Alternative[] alternatives,Func<Alternative,double> advantage)
    {
        Alternative best = null;
        double bestValue = 0;
        foreach (var alt in alternatives)
        {
            double value = advantage(alt);
            if (value <= bestValue) continue;
            best = alt;
            bestValue = value;
        }
        return best;
    }

    static double ReplyUtility(State start,int seat,int seed,CastleSearch search,CastleSimulation evaluation)
    {
        var rules = new Rules(start);
        var plan = new List<CastleMove>();
        int hands = 0, actions = 0;
        while (rules.State.phase != Phase.Finished)
        {
            var state = rules.State;
            if (hands >= Hands && state.phase == Phase.Playing && !state.placed && state.tasks.Count == 0) break;
            search.Capture(state);
            search.PlanTurn(Matches.DecisionSeed(seed,state.round*32+state.turn,state.active),plan,Program.Stop.Token,
                iterations:Iterations,milliseconds:0);
            if (plan.Count == 0 || (actions += plan.Count) > 3500)
                throw new InvalidDataException("The reply search did not complete its horizon.");
            foreach (var move in plan)
            {
                rules.Apply(move.Id);
                if (move.Is("place")) hands++;
            }
        }
        evaluation.State.CopyFrom(rules.State);
        var utilities = new double[2];
        evaluation.Evaluate(utilities);
        return utilities[seat];
    }

    static Summary Summarize(string method,IEnumerable<(int? Rank,double Margin)> positions)
    {
        var results = positions.ToArray();
        return new Summary(method,results.Count(item=>item.Rank.HasValue),results.Count(item=>item.Margin > 0),
            results.Count(item=>item.Margin == 0),results.Count(item=>item.Margin < 0),results.Average(item=>item.Margin));
    }
}

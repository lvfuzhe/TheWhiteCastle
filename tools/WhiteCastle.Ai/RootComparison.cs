using System.Diagnostics;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class RootComparison
{
    const int ContinuationIterations = 64;
    static readonly int[] Budgets = { 64, 512, 3200 };
    static readonly int[] ContinuationSeeds = { 143431, 295937, 806873 };

    internal sealed record Case(int GameSeed, int ActionIndex, string Game, string Group, State State,
        string[] RecordedPlan, string[] OtherRecordedPlan);
    internal sealed record Candidate(string Move, double Heuristic, double Prior, int? ExpansionOrder, int Visits, double? MeanReturn);
    internal sealed record SearchResult(int Iterations, double Milliseconds, string MctsMove, string[] Plan, string Endgame,
        Candidate[] Candidates);
    internal sealed record ComparisonAtBudget(int Budget, SearchResult Baseline, SearchResult Prior);
    internal sealed record Continuation(int Seed, int BaselineMargin, int PriorMargin);
    internal sealed record PositionResult(Case Position, int SearchSeed, ComparisonAtBudget[] Runs, Continuation[] Continuations);
    internal sealed record Summary(int Budget, int MctsMoveChanges, int PlacementChanges, int PlanChanges,
        int ExpansionChanges, double BaselineMeanMs, double PriorMeanMs);
    internal sealed record Report(int Version, string Source, int Comparison, int Jobs, AiPreset Baseline, AiPreset Prior,
        int ContinuationIterations, Summary[] Summary, PositionResult[] Positions);

    internal static int Run(Arguments args)
    {
        string source = Path.GetFullPath(args.Text("report") ?? throw new ArgumentException("Supply --report PATH."));
        string output = args.Text("output");
        int index = args.Int("comparison",1,1,int.MaxValue)-1;
        int limit = args.Int("positions",32,1,512);
        int jobs = args.Int("jobs",1,1,64);
        int iterations = args.Int("iterations",0,1,20000);
        bool firstDivergence = args.Flag("first-divergence");
        args.Done();
        var budgets = iterations == 0 ? Budgets : new[] { iterations };

        var report = Program.Read<MatchReport>(source);
        if (index >= report.Comparisons.Length) throw new ArgumentException("The requested comparison does not exist.");
        var comparison = report.Comparisons[index];
        var baseline = comparison.A.Copy();
        var prior = comparison.B.Copy();
        bool enabledA = baseline.placementPolicy?.strength > 0;
        bool enabledB = prior.placementPolicy?.strength > 0;
        // Match A is the challenger when both policies are enabled.
        if (enabledA)
            (baseline,prior) = (prior,baseline);
        if ((!enabledA && !enabledB) || comparison.Pairs.Any(pair=>pair.Plan.Players != 2))
            throw new InvalidDataException("Expected a two-player comparison with a placement policy enabled.");
        if (!(enabledA && enabledB)) baseline.placementPolicy = null;
        var continuationPreset = baseline.Copy();
        continuationPreset.placementPolicy = null;
        var priorWithoutPolicy = prior.Copy();
        priorWithoutPolicy.placementPolicy = null;
        if (!Program.Equal(continuationPreset,priorWithoutPolicy))
            throw new InvalidDataException("The source presets must match apart from their placement policy.");

        var positions = SelectCases(comparison,limit,firstDivergence);
        if (positions.Length == 0) throw new InvalidDataException("The replay contains no applicable placement roots.");
        int done = 0;
        var results = new PositionResult[positions.Length];
        Console.WriteLine($"Comparing {positions.Length} placement roots with {jobs} workers.");
        Parallel.For(0,positions.Length,new ParallelOptions {
            MaxDegreeOfParallelism=jobs, CancellationToken=Program.Stop.Token
        },i =>
        {
            results[i] = Compare(positions[i],baseline,prior,continuationPreset,budgets,i);
            int completed = Interlocked.Increment(ref done);
            Console.WriteLine($"Compared {completed}/{positions.Length} placement roots.");
        });

        var summaries = budgets.Select((budget,budgetIndex)=>
        {
            var runs = results.Select(result=>result.Runs[budgetIndex]).ToArray();
            return new Summary(budget,runs.Count(run=>run.Baseline.MctsMove != run.Prior.MctsMove),
                runs.Count(run=>Placement(run.Baseline.Plan) != Placement(run.Prior.Plan)),
                runs.Count(run=>!run.Baseline.Plan.SequenceEqual(run.Prior.Plan)),
                runs.Count(run=>!Expansion(run.Baseline).SequenceEqual(Expansion(run.Prior))),
                runs.Average(run=>run.Baseline.Milliseconds),runs.Average(run=>run.Prior.Milliseconds));
        }).ToArray();
        foreach (var summary in summaries)
            Console.WriteLine($"{summary.Budget}: {summary.MctsMoveChanges} root moves, {summary.PlacementChanges} placements, " +
                $"{summary.PlanChanges} full plans and {summary.ExpansionChanges} expansion orders differ. " +
                $"{summary.BaselineMeanMs:F1}/{summary.PriorMeanMs:F1} ms per plan.");
        Program.Save(new Report(1,source,index+1,jobs,baseline,prior,ContinuationIterations,summaries,results),
            "ai-diagnostics","root-compare",output);
        return 0;
    }

    static Case[] SelectCases(Comparison comparison,int limit,bool firstDivergence)
    {
        var cases = new List<Case>();
        foreach (var pair in comparison.Pairs)
        {
            int start = cases.Count;
            var a = pair.Original.Turns;
            var b = pair.Swapped.Turns;
            int divergence = 0;
            while (divergence < Math.Min(a.Length,b.Length) && a[divergence].Move == b[divergence].Move) divergence++;

            Capture(pair.Original,b,"original");
            Capture(pair.Swapped,a,"swapped");
            if (firstDivergence)
            {
                bool identical = divergence == a.Length && divergence == b.Length;
                var selectedCase = cases.Skip(start).FirstOrDefault(position=>identical ? position.Group == "agreement" :
                    (position.Group is "placement-divergence" or "follow-up-divergence") &&
                    divergence < position.ActionIndex+Math.Min(position.RecordedPlan.Length,position.OtherRecordedPlan.Length));
                if (selectedCase == null)
                    throw new InvalidDataException($"The first difference for seed {pair.Plan.Seed} cannot be compared at a placement root.");
                cases.RemoveRange(start,cases.Count-start);
                cases.Add(selectedCase);
                if (cases.Count == limit) break;
            }

            void Capture(GameResult game,Turn[] other,string side)
            {
                int step = 0;
                Matches.ReplayGame(pair.Plan,game,(rules,move) =>
                {
                    int actionIndex = step++;
                    var state = rules.State;
                    if (move.PlannedContinuation || state.phase != Phase.Playing || state.placed || state.tasks.Count != 0 ||
                        state.round == State.RoundCount && state.turn >= 2*state.players.Length) return;
                    if (side == "swapped" && actionIndex <= divergence && actionIndex < other.Length &&
                        !other[actionIndex].PlannedContinuation) return;
                    string[] plan = RecordedPlan(game.Turns,actionIndex);
                    if (Placement(plan) == null) return;
                    string[] otherPlan = actionIndex <= divergence && actionIndex < other.Length &&
                        !other[actionIndex].PlannedContinuation ? RecordedPlan(other,actionIndex) : null;
                    string group = otherPlan == null ? "after-divergence" :
                        plan.SequenceEqual(otherPlan) ? "agreement" :
                        Placement(plan) == Placement(otherPlan) ? "follow-up-divergence" : "placement-divergence";
                    cases.Add(new Case(pair.Plan.Seed,actionIndex,side,group,state.Copy(),plan,otherPlan));
                });
            }
        }
        if (firstDivergence) return cases.ToArray();

        var selected = new List<Case>();
        Take("placement-divergence",Math.Max(1,limit/4));
        Take("follow-up-divergence",Math.Max(1,limit/4));
        Take("agreement",Math.Max(1,limit/3));
        Take("after-divergence",limit);
        Take(null,limit);
        return selected.ToArray();

        void Take(string group,int count)
        {
            var candidates = cases.Where(position=>group == null || position.Group == group).ToList();
            for (int i=0; i<count && selected.Count<limit && candidates.Count>0; i++)
            {
                var next = candidates.OrderBy(position=>selected.Count(item=>item.State.round == position.State.round))
                    .ThenBy(position=>selected.Count(item=>item.GameSeed == position.GameSeed))
                    .ThenBy(position=>selected.Count(item=>item.Game == position.Game))
                    .ThenBy(position=>position.GameSeed).ThenBy(position=>position.ActionIndex).First();
                selected.Add(next);
                candidates.Remove(next);
                cases.Remove(next);
            }
        }
    }

    static string[] RecordedPlan(Turn[] moves,int start)
    {
        int end = start+1;
        while (end < moves.Length && moves[end].PlannedContinuation) end++;
        return moves[start..end].Select(move=>move.Move).ToArray();
    }

    internal static string Placement(string[] plan) => plan.FirstOrDefault(move=>move.StartsWith("place:",StringComparison.Ordinal));
    static IEnumerable<string> Expansion(SearchResult search) => search.Candidates.Where(move=>move.ExpansionOrder.HasValue)
        .OrderBy(move=>move.ExpansionOrder).Select(move=>move.Move);

    static PositionResult Compare(Case position,AiPreset baseline,AiPreset prior,AiPreset continuationPreset,int[] budgets,int index)
    {
        var first = new CastleSearch(baseline,2);
        var second = new CastleSearch(prior,2);
        int seed = Matches.DecisionSeed(position.GameSeed,position.ActionIndex,position.State.active);
        var runs = new ComparisonAtBudget[budgets.Length];
        for (int i=0; i<budgets.Length; i++)
        {
            int budget = budgets[i];
            bool priorFirst = (index+i)%2 != 0;
            var a = Search(priorFirst ? second : first,position.State,seed,budget);
            var b = Search(priorFirst ? first : second,position.State,seed,budget);
            runs[i] = priorFirst ? new ComparisonAtBudget(budget,b,a) : new ComparisonAtBudget(budget,a,b);
            if (!runs[i].Baseline.Candidates.Select(move=>move.Move).SequenceEqual(runs[i].Prior.Candidates.Select(move=>move.Move)))
                throw new InvalidDataException("The two searches did not observe the same root candidates.");
        }
        var last = runs[^1];
        var continuations = Array.Empty<Continuation>();
        if (!last.Baseline.Plan.SequenceEqual(last.Prior.Plan))
        {
            var continuation = baseline.placementPolicy == null ? first : new CastleSearch(continuationPreset,2);
            continuations = ContinuationSeeds.Select(value=>new Continuation(value,
                Finish(position.State,last.Baseline.Plan,continuation,value),Finish(position.State,last.Prior.Plan,continuation,value))).ToArray();
        }
        return new PositionResult(position,seed,runs,continuations);
    }

    static SearchResult Search(CastleSearch search,State state,int seed,int budget)
    {
        var plan = new List<CastleMove>();
        search.Capture(state);
        long started = Stopwatch.GetTimestamp();
        search.PlanTurn(seed,plan,Program.Stop.Token,iterations:budget,milliseconds:0);
        double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var candidates = search.ReadPlannedTurnRoot().Select(move=>new Candidate(move.Move.Id,move.Heuristic,
            move.OrderBonus,move.ExpansionOrder,move.Visits,move.MeanReturn)).ToArray();
        var ids = plan.Select(move=>move.Id).ToArray();
        if (Placement(ids) == null || candidates.Length == 0 || search.CompletedIterations != budget ||
            candidates.Sum(move=>move.Visits) != search.CompletedIterations)
            throw new InvalidDataException("The recorded position did not complete an equal-iteration placement search.");
        return new SearchResult(search.CompletedIterations,elapsed,search.LastMctsMove.Id,ids,search.EndgameAlgorithm,candidates);
    }

    static int Finish(State start,string[] plan,CastleSearch baseline,int seed)
    {
        var rules = new Rules(start);
        foreach (var id in plan) rules.Apply(id);
        return PlayToFinish(rules,start.active,baseline,seed,ContinuationIterations);
    }

    internal static int PlayToFinish(Rules rules,int seat,CastleSearch baseline,int seed,int iterations)
    {
        var moves = new List<CastleMove>();
        int actions = 0;
        while (rules.State.phase != Phase.Finished)
        {
            var state = rules.State;
            baseline.Capture(state);
            int turnSeed = Matches.DecisionSeed(seed,state.round*32+state.turn,state.active);
            baseline.PlanTurn(turnSeed,moves,Program.Stop.Token,iterations:iterations,milliseconds:0);
            if (moves.Count == 0 || (actions += moves.Count) > 3500)
                throw new InvalidDataException("The continuation did not reach a terminal position.");
            foreach (var move in moves) rules.Apply(move.Id);
        }
        var scores = rules.Scores();
        return scores.Single(score=>score.player == seat).total - scores.Single(score=>score.player != seat).total;
    }
}

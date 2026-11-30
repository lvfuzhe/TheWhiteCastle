using System.Diagnostics;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class ChainReview
{
    const int SearchIterations = 3200;
    const int ReplySamples = 4;
    const int ContinuationIterations = 512;
    const int MinimumVisits = 8;
    static readonly int[] Seeds = { 173087, 318271, 480881, 652723, 811447, 912049, 1408121, 1630159 };

    internal sealed record Edge(string Move,int Visits,double? MeanReturn);
    internal sealed record Decision(string[] Prefix,string Chosen,Edge[] Choices);
    internal sealed record Branch(Decision Decision,Edge Alternative,double VisitShare);
    internal sealed record Continuation(int Seed,int OriginalMargin,int AlternativeMargin);
    internal sealed record Alternative(Branch Branch,string[] Plan,double ReplyAdvantage,Continuation[] Continuations);
    internal sealed record Selection(int AlternativeLimit,int? SelectedRank,double MeanMarginChange,double ReviewMilliseconds);
    internal sealed record Result(int GameSeed,int ActionIndex,string Game,string[] Original,string[] Reference,
        Decision[] Decisions,Alternative[] Alternatives,Selection[] Selections);
    internal sealed record Summary(int AlternativeLimit,int Replacements,int Improved,int Equal,int Worsened,double MeanMarginChange);
    internal sealed record Report(int Version,string Source,bool IncludeAgreements,int SearchIterations,int ReplySamples,int MinimumVisits,
        int ContinuationIterations,int[] Seeds,Summary[] Summary,Result[] Positions);

    internal static int Run(Arguments args)
    {
        string source = Path.GetFullPath(args.Text("report") ?? throw new ArgumentException("Supply --report PATH."));
        string output = args.Text("output");
        int jobs = args.Int("jobs",1,1,64);
        int limit = args.Int("alternatives",1,1,2);
        bool includeAgreements = args.Flag("include-agreements");
        args.Done();
        var report = Program.Read<RootComparison.Report>(source);
        if (report.Version != 1 || report.Prior.id != "strong-2p")
            throw new InvalidDataException("Expected a strong two-player root comparison.");
        var cases = report.Positions.Where(entry=>
        {
            var run = entry.Runs.Single(run=>run.Budget == SearchIterations);
            string placement = RootComparison.Placement(run.Baseline.Plan);
            return placement != null && placement == RootComparison.Placement(run.Prior.Plan) &&
                (includeAgreements || !run.Baseline.Plan.SequenceEqual(run.Prior.Plan));
        }).ToArray();
        if (cases.Length == 0) throw new InvalidDataException("No applicable same-placement positions to review.");

        var results = new Result[cases.Length];
        int completed = 0;
        Console.WriteLine($"Reviewing alternatives in {cases.Length} saved MCTS trees.");
        Parallel.For(0,cases.Length,new ParallelOptions {
            MaxDegreeOfParallelism=jobs, CancellationToken=Program.Stop.Token
        },i =>
        {
            var result = Inspect(cases[i],report.Baseline,report.Prior,limit);
            results[i] = result;
            Console.WriteLine($"{Interlocked.Increment(ref completed)}/{cases.Length}: {result.GameSeed}/{result.ActionIndex}, " +
                $"{result.Alternatives.Length} alternatives, selections " +
                string.Join(", ",result.Selections.Select(item=>item.SelectedRank?.ToString() ?? "original"))+".");
        });
        var summaries = Enumerable.Range(1,limit).Select(width=>
        {
            var selections = results.Select(result=>result.Selections[width-1]).ToArray();
            return new Summary(width,selections.Count(item=>item.SelectedRank.HasValue),
                selections.Count(item=>item.MeanMarginChange > 0),selections.Count(item=>item.MeanMarginChange == 0),
                selections.Count(item=>item.MeanMarginChange < 0),selections.Average(item=>item.MeanMarginChange));
        }).ToArray();
        foreach (var summary in summaries)
            Console.WriteLine($"Limit {summary.AlternativeLimit}: {summary.Replacements} replacements, " +
                $"{summary.Improved}/{summary.Equal}/{summary.Worsened} improved/equal/worsened, " +
                $"{summary.MeanMarginChange:+0.00;-0.00;0.00} mean terminal margin.");
        Program.Save(new Report(2,source,includeAgreements,SearchIterations,ReplySamples,MinimumVisits,
            ContinuationIterations,Seeds,summaries,results),
            "ai-diagnostics","chain-review",output);
        return 0;
    }

    static Result Inspect(RootComparison.PositionResult entry,AiPreset baseline,AiPreset prior,int limit)
    {
        var position = entry.Position;
        var run = entry.Runs.Single(run=>run.Budget == SearchIterations);
        var token = Program.Stop.Token;
        var search = new CastleSearch(prior,2);
        var plan = new List<CastleMove>();
        CastleMove[] raw = null;
        search.PlanObserver = (stage,moves)=>
        {
            if (stage == CastleSearch.PlanStage.Mcts) raw = moves.ToArray();
        };
        search.Capture(position.State);
        search.PlanTurn(entry.SearchSeed,plan,token,iterations:SearchIterations,milliseconds:0);
        if (raw == null || search.CompletedIterations != SearchIterations ||
            !plan.Select(move=>move.Id).SequenceEqual(run.Prior.Plan))
            throw new InvalidDataException("The reconstructed search did not reproduce the prior plan.");

        string[] original = run.Prior.Plan;
        var settled = ChainComparison.Settle(position.State,original);
        var keys = new CastlePositionKeys();
        var settlements = new HashSet<CastlePosition> { keys.Read(settled,includeHidden:true) };
        long started = Stopwatch.GetTimestamp();
        var decisions = new List<Decision>();
        var branches = new List<Branch>();
        int placementIndex = Array.FindIndex(raw,move=>move.Is("place"));
        if (placementIndex < 0) throw new InvalidDataException("The raw plan does not include a placement.");
        for (int i=placementIndex+1; i<raw.Length; i++)
        {
            var moves = raw[..i];
            var choices = search.ReadPlannedTurnChoices(moves).Select(edge=>new Edge(edge.Move.Id,edge.Visits,edge.MeanReturn)).ToArray();
            var decision = new Decision(moves.Select(move=>move.Id).ToArray(),raw[i].Id,choices);
            decisions.Add(decision);
            if (raw[i].Is("trade")) continue;
            int visits = choices.Single(edge=>edge.Move == decision.Chosen).Visits;
            if (visits < MinimumVisits) continue;
            foreach (var edge in choices)
                if (edge.Move != decision.Chosen && edge.Visits >= MinimumVisits && !new CastleMove(edge.Move).Is("trade"))
                    branches.Add(new Branch(decision,edge,edge.Visits/(double)(visits+edge.Visits)));
        }

        var alternatives = new List<Alternative>(limit);
        var alternateStates = new List<State>(limit);
        var selections = new Selection[limit];
        int? selected = null;
        double bestReply = 0;
        var candidate = new List<CastleMove>();
        var review = new CastleTurnReview(2,baseline,keys);
        foreach (var branch in branches.OrderByDescending(item=>item.VisitShare)
            .ThenByDescending(item=>item.Alternative.Visits).ThenByDescending(item=>item.Alternative.MeanReturn))
        {
            var prefix = raw[..branch.Decision.Prefix.Length];
            if (!search.TryPlanAlternative(prefix,new CastleMove(branch.Alternative.Move),candidate,token)) continue;
            var commands = candidate.Select(move=>move.Id).ToArray();
            if (RootComparison.Placement(commands) != RootComparison.Placement(original)) continue;
            var state = ChainComparison.Settle(position.State,commands);
            if (!settlements.Add(keys.Read(state,includeHidden:true))) continue;
            if (!review.TryCompareReplies(settled,state,position.State.active,entry.SearchSeed,long.MaxValue,
                token,out double reply,ReplySamples))
                throw new InvalidDataException("The reply comparison stopped before finishing all samples.");
            alternatives.Add(new Alternative(branch,commands,reply,null));
            alternateStates.Add(state);
            int rank = alternatives.Count;
            if (reply > bestReply)
            {
                bestReply = reply;
                selected = rank;
            }
            selections[rank-1] = new Selection(rank,selected,0,Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (rank == limit) break;
        }
        for (int i=alternatives.Count; i<limit; i++)
            selections[i] = new Selection(i+1,selected,0,Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (alternatives.Count > 0)
        {
            var replySearch = new CastleSearch(baseline,2);
            int seat = position.State.active;
            var margins = Seeds.Select(seed=>RootComparison.PlayToFinish(new Rules(settled),seat,replySearch,
                seed,ContinuationIterations)).ToArray();
            for (int i=0; i<alternatives.Count; i++)
            {
                var state = alternateStates[i];
                var continuations = Seeds.Select((seed,index)=>new Continuation(seed,margins[index],
                    RootComparison.PlayToFinish(new Rules(state),seat,replySearch,seed,ContinuationIterations))).ToArray();
                alternatives[i] = alternatives[i] with { Continuations=continuations };
            }
            for (int i=0; i<selections.Length; i++)
                if (selections[i].SelectedRank is int rank)
                    selections[i] = selections[i] with { MeanMarginChange=alternatives[rank-1].Continuations
                        .Average(result=>result.AlternativeMargin-result.OriginalMargin) };
        }
        return new Result(position.GameSeed,position.ActionIndex,position.Game,original,run.Baseline.Plan,
            decisions.ToArray(),alternatives.ToArray(),selections);
    }
}

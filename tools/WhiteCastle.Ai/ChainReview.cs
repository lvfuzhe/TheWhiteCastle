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

    sealed record Edge(string Move,int Visits,double? MeanReturn);
    sealed record Decision(string[] Prefix,string Chosen,Edge[] Choices);
    sealed record Branch(Decision Decision,Edge Alternative,double VisitShare);
    sealed record Continuation(int Seed,int OriginalMargin,int AlternativeMargin);
    sealed record Result(int GameSeed,int ActionIndex,string Game,string[] Original,string[] Reference,
        Decision[] Decisions,Branch Branch,string[] Alternative,double? ReplyAdvantage,bool Replaced,
        double ReviewMilliseconds,Continuation[] Continuations);
    sealed record Report(int Version,string Source,int SearchIterations,int ReplySamples,int MinimumVisits,
        int ContinuationIterations,int[] Seeds,Result[] Positions);

    internal static int Run(Arguments args)
    {
        string source = Path.GetFullPath(args.Text("report") ?? throw new ArgumentException("Supply --report PATH."));
        string output = args.Text("output");
        int jobs = args.Int("jobs",1,1,64);
        args.Done();
        var report = Program.Read<RootComparison.Report>(source);
        if (report.Version != 1 || report.Prior.id != "strong-2p")
            throw new InvalidDataException("Expected a strong two-player root comparison.");
        var cases = report.Positions.Where(entry=>
        {
            var run = entry.Runs.Single(run=>run.Budget == SearchIterations);
            string placement = RootComparison.Placement(run.Baseline.Plan);
            return placement != null && placement == RootComparison.Placement(run.Prior.Plan) &&
                !run.Baseline.Plan.SequenceEqual(run.Prior.Plan);
        }).ToArray();
        if (cases.Length == 0) throw new InvalidDataException("No same-placement differences to review.");

        var results = new Result[cases.Length];
        int completed = 0;
        Console.WriteLine($"Reviewing alternatives in {cases.Length} saved MCTS trees.");
        Parallel.For(0,cases.Length,new ParallelOptions {
            MaxDegreeOfParallelism=jobs, CancellationToken=Program.Stop.Token
        },i =>
        {
            var result = Inspect(cases[i],report.Baseline,report.Prior);
            results[i] = result;
            Console.WriteLine($"{Interlocked.Increment(ref completed)}/{cases.Length}: {result.GameSeed}/{result.ActionIndex}, " +
                $"{result.Branch?.Alternative.Move ?? "no alternative"}, replaced={result.Replaced}.");
        });
        Program.Save(new Report(1,source,SearchIterations,ReplySamples,MinimumVisits,ContinuationIterations,Seeds,results),
            "ai-diagnostics","chain-review",output);
        return 0;
    }

    static Result Inspect(RootComparison.PositionResult entry,AiPreset baseline,AiPreset prior)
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
        var originalKey = keys.Read(settled,includeHidden:true);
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

        Branch selected = null;
        State alternateState = null;
        string[] alternative = null;
        var candidate = new List<CastleMove>();
        foreach (var branch in branches.OrderByDescending(item=>item.VisitShare)
            .ThenByDescending(item=>item.Alternative.Visits).ThenByDescending(item=>item.Alternative.MeanReturn))
        {
            var prefix = raw[..branch.Decision.Prefix.Length];
            if (!search.TryPlanAlternative(prefix,new CastleMove(branch.Alternative.Move),candidate,token)) continue;
            var commands = candidate.Select(move=>move.Id).ToArray();
            if (RootComparison.Placement(commands) != RootComparison.Placement(original)) continue;
            var state = ChainComparison.Settle(position.State,commands);
            if (originalKey.Equals(keys.Read(state,includeHidden:true))) continue;
            selected = branch;
            alternative = commands;
            alternateState = state;
            break;
        }

        double? advantage = null;
        if (selected != null)
        {
            var review = new CastleTurnReview(2,baseline,keys);
            if (!review.TryCompareReplies(settled,alternateState,position.State.active,entry.SearchSeed,long.MaxValue,
                token,out double reply,ReplySamples))
                throw new InvalidDataException("The reply comparison stopped before finishing all samples.");
            advantage = reply;
        }
        double milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var continuations = Array.Empty<Continuation>();
        if (alternateState != null)
        {
            var replySearch = new CastleSearch(baseline,2);
            continuations = Seeds.Select(seed=>new Continuation(seed,
                RootComparison.PlayToFinish(new Rules(settled),position.State.active,replySearch,seed,ContinuationIterations),
                RootComparison.PlayToFinish(new Rules(alternateState),position.State.active,replySearch,seed,ContinuationIterations))).ToArray();
        }
        return new Result(position.GameSeed,position.ActionIndex,position.Game,original,run.Baseline.Plan,
            decisions.ToArray(),selected,alternative,advantage,advantage > 0,milliseconds,continuations);
    }
}

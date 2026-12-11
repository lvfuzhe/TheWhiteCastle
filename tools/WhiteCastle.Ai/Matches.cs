using System.Diagnostics;
using System.Text.Json;
using WhiteCastle;

namespace WhiteCastle.AiTools;

sealed record Budget(int? Iterations,int? Milliseconds,bool UnlimitedDuel=false,bool CapDuelBoundary=false,
    bool GameActions=false,bool CapDuelExact=false);
sealed record MatchPlan(int Players,int Seed,int FirstSeat,int SecondSeat);
sealed record Turn(int Seat,string Move,double Milliseconds,int Iterations,bool PlannedContinuation=false,
    string EndgameAlgorithm=null,int EndgameNodes=0,int EndgameDepth=0,DuelSearchStats Duel=null,string Stage=null,
    double? PublicWinProbability=null);
sealed record GameResult(int[] Scores,int[] Order,int[] Ranking,Turn[] Turns);
sealed record GameCheckpoint(string NameA,string NameB,AiPreset A,AiPreset B,AiPreset Other,Budget Budget,
    MatchPlan Plan,bool Swapped,GameResult Game);
sealed record SearchTiming(string Stage,int Plans,int Fallbacks,double P50Milliseconds,double P95Milliseconds,
    Dictionary<string,int> Algorithms);
sealed record DuelTimings(SearchTiming[] A,SearchTiming[] B);
sealed record PairResult(MatchPlan Plan,GameResult Original,GameResult Swapped)
{
    public double Margin { get; init; } =
        (Original.Scores[Plan.FirstSeat]-Original.Scores[Plan.SecondSeat]+
         Swapped.Scores[Plan.SecondSeat]-Swapped.Scores[Plan.FirstSeat])/2.0;
}
sealed record MatchSummary(int Pairs,int WinsA,int WinsB,int Draws,double WinRateA,double WinRateB,double DrawRate,double PairedWinRate,
    double? PairWinRateLow,double? PairWinRateHigh,double PairedReward,double? PairRewardLow,double? PairRewardHigh,double MeanDifference,double? CiLow,double? CiHigh,double MsPerMoveA,double MsPerMoveB,
    double MeanIterationsA,double MeanIterationsB,double[] FirstPlaceShare);
sealed record Comparison(string NameA,string NameB,AiPreset A,AiPreset B,AiPreset Other,
    Budget Budget,PairResult[] Pairs,MatchSummary Summary,DuelTimings Timings=null);
sealed record MatchReport(int Version,int Seed,Comparison[] Comparisons);

static class Matches
{
    const int ReportVersion=6;

    public static MatchPlan[] Plans(int[] counts,int pairs,Random seeds)
    {
        var result=new List<MatchPlan>();
        var used=new HashSet<int>();
        foreach (int count in counts)
            for (int i=0;i<pairs;i++)
            {
                int seed;
                do seed=seeds.Next(1,int.MaxValue); while (!used.Add(seed));
                result.Add(new MatchPlan(count,seed,i%count,(i+1)%count));
            }
        return result.ToArray();
    }

    public static Comparison Compare(string nameA,string nameB,AiPreset a,AiPreset b,AiPreset other,
        Budget budget,MatchPlan[] plans,int jobs,bool progress=false,string checkpoints=null)
    {
        var results=new GameResult[2*plans.Length];
        var gamesPerPair=new int[plans.Length];
        int completed=0;
        int games=0;
        long nextUpdate=30_000;
        var elapsed=Stopwatch.StartNew();
        if (progress)
            Console.WriteLine($"Starting {nameA} vs {nameB}: {plans.Length} pairs ({2*plans.Length} games) with {jobs} workers.");

        void ReportProgress()
        {
            long now=elapsed.ElapsedMilliseconds;
            long due=Volatile.Read(ref nextUpdate);
            if (now<due || Interlocked.CompareExchange(ref nextUpdate,now+30_000,due)!=due) return;
            Console.WriteLine($"In progress: {Volatile.Read(ref games)}/{2*plans.Length} games complete, elapsed {elapsed.Elapsed:hh\\:mm\\:ss}.");
        }

        Action reportProgress=progress ? ReportProgress : null;
        Parallel.For(0,results.Length,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },i=>
        {
            int pairIndex=i/2;
            bool swapped=i%2!=0;
            var plan=plans[pairIndex];
            var presets=new AiPreset[plan.Players];
            Array.Fill(presets,other);
            presets[plan.FirstSeat]=swapped ? b : a;
            presets[plan.SecondSeat]=swapped ? a : b;
            var game=Play(plan,presets,budget,reportProgress);
            if (checkpoints!=null)
            {
                VerifyGame(plan,game);
                string path=Path.Combine(checkpoints,$"{plan.Seed}-{(swapped ? 2 : 1)}.json");
                Program.AtomicWrite(path,new GameCheckpoint(nameA,nameB,a,b,other,budget,plan,swapped,game));
            }
            results[i]=game;
            if (progress)
            {
                Interlocked.Increment(ref games);
                if (Interlocked.Increment(ref gamesPerPair[pairIndex])==2)
                {
                    int done=Interlocked.Increment(ref completed);
                    Console.WriteLine($"Completed pair {done}/{plans.Length} (seed {plan.Seed}), elapsed {elapsed.Elapsed:hh\\:mm\\:ss}.");
                }
            }
        });
        var pairs=plans.Select((plan,i)=>new PairResult(plan,results[2*i],results[2*i+1])).ToArray();
        var timings=plans[0].Players==2 ? new DuelTimings(SummarizeTimings(pairs,true),SummarizeTimings(pairs,false)) : null;
        return new Comparison(nameA,nameB,a,b,other,budget,pairs,Summarize(pairs),timings);
    }

    internal static GameResult Play(MatchPlan plan,AiPreset[] presets,Budget budget,Action reportProgress)
    {
        var game=Rules.NewGame(plan.Players,plan.Seed);
        var engines=presets.Select(preset=>budget.GameActions ? CastleSearch.ForGame(preset,plan.Players) :
            new CastleSearch(preset,plan.Players)).ToArray();
        var turns=new List<Turn>(300);
        var moves=new List<CastleMove>(32);
        while (game.State.phase != Phase.Finished)
        {
            Program.Stop.Token.ThrowIfCancellationRequested();
            if (turns.Count >= 3500) throw new InvalidOperationException("Match did not terminate, seed "+plan.Seed);
            int seat=game.State.active;
            var search=engines[seat];
            long start=Stopwatch.GetTimestamp();
            search.Capture(game.State);
            int frame=turns.Count+(budget.GameActions ? 1 : 0); // The game records an opening frame before the first move.
            int decisionSeed=unchecked(budget.GameActions || presets[seat].publicDuelSearch ?
                frame*1640531527 + seat*7919 : plan.Seed*397 + turns.Count*7919 + seat);
            search.PlanTurn(decisionSeed,moves,Program.Stop.Token,budget.Iterations,budget.Milliseconds,budget.UnlimitedDuel,
                capDuelBoundary:budget.CapDuelBoundary || budget.CapDuelExact,capDuelEndgame:budget.CapDuelExact);
            if (moves.Count==0)
                throw new InvalidOperationException("No action at a match decision.");
            double elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            int iterations=search.CompletedIterations;
            string stage=plan.Players==2 ? game.State.phase switch
            {
                Phase.Draft => moves.Any(move=>move.Is("place")) ? "hand-01" : "draft",
                Phase.RoundEnd => $"round-{game.State.round}-settlement",
                _ => $"hand-{CastleDuelTurn.Hand(game.State):D2}"
            } : null;
            for (int i=0;i<moves.Count;i++)
            {
                Program.Stop.Token.ThrowIfCancellationRequested();
                if (seat!=game.State.active) throw new InvalidOperationException("Plan crossed into another seat's turn.");
                turns.Add(new Turn(seat,moves[i].Id,elapsed,iterations,i>0,
                    i==0 ? search.EndgameAlgorithm : null,i==0 ? search.EndgameNodes : 0,i==0 ? search.EndgameDepth : 0,
                    i==0 ? search.DuelStats : null,i==0 ? stage : null,i==0 ? search.PublicWinProbability : null));
                game.Apply(moves[i].Id);
                elapsed=0;
                iterations=0;
            }
            reportProgress?.Invoke();
        }
        var scores=game.Scores();
        return new GameResult(scores.OrderBy(score=>score.player).Select(score=>score.total).ToArray(),
            game.State.order.ToArray(),scores.Select(score=>score.player).ToArray(),turns.ToArray());
    }

    static SearchTiming[] SummarizeTimings(PairResult[] pairs,bool first)
    {
        var turns=pairs.SelectMany(pair=>
        {
            int original=first ? pair.Plan.FirstSeat : pair.Plan.SecondSeat;
            int swapped=first ? pair.Plan.SecondSeat : pair.Plan.FirstSeat;
            return pair.Original.Turns.Where(turn=>turn.Seat==original)
                .Concat(pair.Swapped.Turns.Where(turn=>turn.Seat==swapped));
        });
        return turns.Where(turn=>turn.Stage!=null).GroupBy(turn=>turn.Stage).OrderBy(stage=>stage.Key)
            .Select(group=>
            {
                var durations=group.Select(turn=>turn.Milliseconds).Order().ToArray();
                double Percentile(double fraction) => durations[(int)Math.Ceiling(fraction*durations.Length)-1];
                int fallbacks=group.Count(turn=>turn.EndgameAlgorithm is "duel-prior" or "duel-mcts" or "duel-boundary-mcts");
                var algorithms=group.GroupBy(turn=>turn.EndgameAlgorithm ?? "mcts")
                    .ToDictionary(algorithm=>algorithm.Key,algorithm=>algorithm.Count());
                return new SearchTiming(group.Key,durations.Length,fallbacks,Percentile(.50),Percentile(.95),algorithms);
            }).ToArray();
    }

    internal static MatchSummary Summarize(PairResult[] pairs)
    {
        if (pairs.Length == 0) throw new ArgumentException("A comparison needs at least one pair.");
        var differences=new double[pairs.Length];
        var pairRewards=new double[pairs.Length];
        var pairWins=pairs[0].Plan.Players==2 ? new double[pairs.Length] : null;
        int winsA=0,winsB=0,draws=0,movesA=0,movesB=0;
        long iterationsA=0,iterationsB=0;
        var firstPlace=new double[pairs.Max(pair=>pair.Plan.Players)];
        double msA=0,msB=0;
        double Add(GameResult game,int a,int b,out double utility)
        {
            int compare=Array.IndexOf(game.Ranking,a).CompareTo(Array.IndexOf(game.Ranking,b));
            if (compare < 0) winsA++;
            else if (compare > 0) winsB++;
            else draws++;
            int winner=game.Ranking[0];
            int outcome=winner==a ? 1 : winner==b ? -1 : 0;
            int margin=game.Scores[a]-game.Scores[b];
            int rewardMargin=margin;
            if (game.Ranking.Length>2)
            {
                int runnerUp=game.Ranking[1];
                rewardMargin=outcome*(game.Scores[winner]-game.Scores[runnerUp]);
            }
            utility=CastleHeuristics.HybridUtility(outcome,rewardMargin);
            int bucket=winner==a ? 0 : winner==b ? 1 : 2+Enumerable.Range(0,winner).Count(seat=>seat!=a && seat!=b);
            firstPlace[bucket]++;
            foreach (var turn in game.Turns)
            {
                if (turn.PlannedContinuation) continue;
                if (turn.Seat == a) { movesA++; msA+=turn.Milliseconds; iterationsA+=turn.Iterations; }
                if (turn.Seat == b) { movesB++; msB+=turn.Milliseconds; iterationsB+=turn.Iterations; }
            }
            return margin;
        }
        for (int i=0;i<pairs.Length;i++)
        {
            var pair=pairs[i];
            if (pairWins!=null)
                pairWins[i]=((pair.Original.Ranking[0]==pair.Plan.FirstSeat ? 1 : 0)+
                    (pair.Swapped.Ranking[0]==pair.Plan.SecondSeat ? 1 : 0))/2.0;
            double originalMargin=Add(pair.Original,pair.Plan.FirstSeat,pair.Plan.SecondSeat,out double originalUtility);
            double swappedMargin=Add(pair.Swapped,pair.Plan.SecondSeat,pair.Plan.FirstSeat,out double swappedUtility);
            differences[i]=(originalMargin+swappedMargin)/2;
            pairRewards[i]=.5+(originalUtility+swappedUtility)/4;
        }
        double mean=differences.Average();
        double? radius=SampleRadius(differences,mean);
        double games=2.0*pairs.Length;
        // Treat a title by another seat as neutral.
        double pairWin=.5+(firstPlace[0]-firstPlace[1])/(2*games);
        var (winLow,winHigh)=WinInterval(pairWin,pairs.Length);
        if (pairWins!=null && SampleRadius(pairWins,pairWin) is double winRadius)
            (winLow,winHigh)=(Math.Max(0,pairWin-winRadius),Math.Min(1,pairWin+winRadius));
        double reward=pairRewards.Average();
        double? rewardRadius=SampleRadius(pairRewards,reward);
        double? rewardLow=rewardRadius.HasValue ? Math.Max(0,reward-rewardRadius.Value) : null;
        double? rewardHigh=rewardRadius.HasValue ? Math.Min(1,reward+rewardRadius.Value) : null;
        return new MatchSummary(pairs.Length,winsA,winsB,draws,winsA/games,winsB/games,draws/games,pairWin,
            winLow,winHigh,reward,rewardLow,rewardHigh,mean,mean-radius,mean+radius,
            msA/Math.Max(1,movesA),msB/Math.Max(1,movesB),
            iterationsA/(double)Math.Max(1,movesA),iterationsB/(double)Math.Max(1,movesB),
            firstPlace.Select(n=>n/(2*pairs.Length)).ToArray());
    }

    static double? SampleRadius(double[] samples,double mean) => samples.Length < 2 ? null :
        1.96*Math.Sqrt(samples.Sum(value=>(value-mean)*(value-mean))/(samples.Length-1)/samples.Length);

    static (double? Low,double? High) WinInterval(double rate,int pairs)
    {
        if (pairs<2) return (null,null);
        const double z=1.96;
        double adjustment=z*z/pairs;
        double center=(rate+adjustment*.5)/(1+adjustment);
        double halfWidth=z*Math.Sqrt((rate*(1-rate)+adjustment*.25)/pairs)/(1+adjustment);
        return (Math.Max(0,center-halfWidth),Math.Min(1,center+halfWidth));
    }

    public static void Run(Arguments args,bool progress=false)
    {
        string requested=args.Text("players","2");
        int[] counts=requested switch { "all"=>new[]{2,3,4}, "multi"=>new[]{3,4}, "2"=>new[]{2}, "3"=>new[]{3}, "4"=>new[]{4},
            _=>throw new ArgumentException("--players 2|3|4|multi|all") };
        int pairs=args.Int("pairs",4,1,10000), seed=args.Int("seed",46271,1,int.MaxValue);
        int jobs=args.Int("jobs",1,1,64);
        int iterations=args.Int("iterations",-1,0,20000);
        int ms=args.Int("milliseconds",-1,0,AiPreset.MaxDuelSearchMilliseconds);
        string profile=args.Text("budget","fixed");
        bool unlimited=profile=="unlimited-duel";
        bool live=profile is "live" or "unlimited-duel";
        if ((!live && profile!="fixed") || unlimited && (!counts.SequenceEqual(new[]{2}) || ms>=0))
            throw new ArgumentException("--budget fixed|live|unlimited-duel (unlimited-duel requires --players 2 and no --milliseconds).");
        bool capDuelBoundary=args.Flag("cap-duel-boundary");
        bool capDuelExact=args.Flag("cap-duel-exact");
        if ((capDuelBoundary || capDuelExact) && (ms<=0 || !counts.SequenceEqual(new[]{2})))
            throw new ArgumentException("Capping exact searches requires --players 2 and a positive --milliseconds budget.");
        bool gameActions=args.Flag("game-actions");
        var budget=new Budget(iterations<0 ? (live ? null : 64) : iterations,ms<0 ? (live ? null : 0) : ms,
            unlimited,capDuelBoundary,gameActions,capDuelExact);
        var refs=args.Many("preset");
        string mode=args.Text("mode","strong"), otherRef=args.Text("others","weak");
        string output=args.Text("output"), replay=args.Text("replay"), checkpoints=args.Text("checkpoints");
        bool promotion=args.Flag("promotion-report");
        args.Done();
        if (promotion && checkpoints!=null) throw new ArgumentException("--checkpoints is for ordinary matches.");
        if (checkpoints!=null)
        {
            checkpoints=Path.Combine(Path.GetFullPath(checkpoints),"match-"+Guid.NewGuid().ToString("N")[..8]);
            Console.WriteLine("Checkpoints: "+checkpoints);
        }
        int comparisonIndex=0;
        if (replay != null)
        {
            var prior=Program.Read<MatchReport>(replay);
            if (prior.Version < 1 || prior.Version > ReportVersion)
                throw new ArgumentException("Unsupported match report version.");
            var rerun=prior.Comparisons.Select(run=>Evaluate(run.NameA,run.NameB,run.A,run.B,run.Other,
                run.Budget,run.Pairs.Select(pair=>pair.Plan).ToArray())).ToArray();
            Finish(new MatchReport(ReportVersion,prior.Seed,rerun),output);
            return;
        }
        if (mode is not ("strong" or "weak")) throw new ArgumentException("--mode strong|weak");
        if (args.Command=="match" && (refs.Length != 0 || promotion)) throw new ArgumentException("Use preset-match for explicit presets.");
        if (args.Command=="preset-match" && (refs.Length < 2 || refs.Length > 4))
            throw new ArgumentException("Supply two to four --preset values.");
        if (promotion)
        {
            if (refs.Length != 2 || refs[0] != "current" || (!counts.SequenceEqual(new[]{3,4}) && !counts.SequenceEqual(new[]{2})))
                throw new ArgumentException("Promotion requires current vs one candidate, and --players 2 or multi.");
            Tuning.Promotion(refs[1],otherRef,mode,counts,pairs,seed,jobs,output,budget);
            return;
        }
        var comparisons=new List<Comparison>();
        var random=new Random(seed);
        foreach (int count in counts)
        {
            var plans=Plans(new[]{count},pairs,random);
            AiPreset other=count>2 ? Resolve(otherRef,count,"weak") : null;
            if (args.Command=="match")
                comparisons.Add(Evaluate("strong","weak",Resolve("strong",count,mode),Resolve("weak",count,mode),other,budget,plans));
            else
                for (int a=0;a<refs.Length;a++)
                for (int b=a+1;b<refs.Length;b++)
                    comparisons.Add(Evaluate(refs[a],refs[b],Resolve(refs[a],count,mode),Resolve(refs[b],count,mode),other,budget,plans));
        }
        Finish(new MatchReport(ReportVersion,seed,comparisons.ToArray()),output);

        Comparison Evaluate(string nameA,string nameB,AiPreset a,AiPreset b,AiPreset other,Budget time,MatchPlan[] plans)
        {
            string destination=null;
            if (checkpoints!=null)
            {
                destination=Path.Combine(checkpoints,(++comparisonIndex).ToString("D2"));
                Directory.CreateDirectory(destination);
            }
            return Compare(nameA,nameB,a,b,other,time,plans,jobs,progress,destination);
        }
    }
    internal static AiPreset Resolve(string reference,int count,string mode)
    {
        string suffix=count==2?"-2p":"-multi";
        if (reference=="duel-candidate-mcts")
        {
            var preset=CheckCount(Program.Current("strong-2p"),count);
            preset.duelCandidateMcts=true;
            preset.Validate("strong-2p");
            return preset;
        }
        if (reference=="duel-search-tuning")
        {
            var preset=CheckCount(Program.Current("strong-2p"),count);
            preset.duelNarrowFifthHand=true;
            preset.duelHand16ProofMilliseconds=5000;
            preset.Validate("strong-2p");
            return preset;
        }
        if (reference == "current") return Program.Current(mode+suffix);
        if (reference is "strong" or "weak") return Program.Current(reference+suffix);
        if (reference is "weak-2p" or "weak-multi" or "strong-2p" or "strong-multi")
            return CheckCount(Program.Current(reference),count);
        int hash=reference.LastIndexOf('#');
        string json=File.ReadAllText(hash<0?reference:reference[..hash]);
        if (hash < 0) return CheckCount(Program.ReadPreset(json),count);
        using var report=JsonDocument.Parse(json);
        string field=reference[(hash+1)..].ToLowerInvariant() switch
        {
            "challenger" => "Challenger", "incumbent" => "Incumbent",
            _=>throw new ArgumentException("Expected #challenger or #incumbent.")
        };
        return CheckCount(Program.ReadPreset(report.RootElement.GetProperty(field).GetRawText()),count);
    }
    static AiPreset CheckCount(AiPreset preset,int count)
    {
        if (preset.Duel != (count==2)) throw new ArgumentException("Preset does not support "+count+" seats: "+preset.id);
        return preset;
    }
    internal static void VerifyGame(MatchPlan plan,GameResult result) => ReplayGame(plan,result);

    internal static Rules ReplayGame(MatchPlan plan,GameResult result,Action<Rules,Turn> beforeMove = null)
    {
        var rules=Rules.NewGame(plan.Players,plan.Seed);
        foreach (var turn in result.Turns)
        {
            Program.Stop.Token.ThrowIfCancellationRequested();
            if (turn.Seat!=rules.State.active || turn.Milliseconds<0 || !double.IsFinite(turn.Milliseconds) || turn.Iterations<0)
                throw new InvalidDataException("Invalid match trace.");
            beforeMove?.Invoke(rules,turn);
            rules.Apply(turn.Move);
        }
        var ranking=rules.Scores();
        if (rules.State.phase!=Phase.Finished || !rules.State.order.SequenceEqual(result.Order) ||
            !ranking.Select(score=>score.player).SequenceEqual(result.Ranking) ||
            !ranking.OrderBy(score=>score.player).Select(score=>score.total).SequenceEqual(result.Scores))
            throw new InvalidDataException("Scores or ranking do not match the recorded moves.");
        return rules;
    }
    static void Finish(MatchReport report,string output)
    {
        foreach (var run in report.Comparisons)
        {
            var s=run.Summary;
            Console.WriteLine($"{run.Pairs[0].Plan.Players}p {run.NameA} vs {run.NameB}: {s.WinsA}/{s.WinsB}/{s.Draws} W/L/D, "+
                $"paired win {s.PairedWinRate:P1} {WinPairInterval(s)}, mixed reward {s.PairedReward:P1} {PairInterval(s)}, "+
                $"A-B pair margin {s.MeanDifference:+0.00;-0.00;0} {Interval(s)}, "+
                $"{s.MsPerMoveA:F2}/{s.MsPerMoveB:F2} ms/plan, first share [{string.Join(",",s.FirstPlaceShare.Select(value=>value.ToString("P0")))}]");
        }
        Program.Save(report,"ai-matches","match",output);
    }
    internal static string Interval(MatchSummary stats) =>
        stats.CiLow.HasValue ? $"[{stats.CiLow:F2},{stats.CiHigh:F2}]" : "(CI needs two pairs)";
    internal static string PairInterval(MatchSummary stats) =>
        stats.PairRewardLow.HasValue ? $"[{stats.PairRewardLow:P1},{stats.PairRewardHigh:P1}]" : "(CI needs two pairs)";
    internal static string WinPairInterval(MatchSummary stats) =>
        stats.PairWinRateLow.HasValue ? $"[{stats.PairWinRateLow:P1},{stats.PairWinRateHigh:P1}]" : "(CI needs two pairs)";
}

using WhiteCastle;

namespace WhiteCastle.AiTools;

sealed record Stage(string Name,int Seed,Budget Budget,Comparison[] Results);
sealed record TuningReport(int Version,string Preset,string Configuration,int Seed,int Round,int[] Players,
    AiPreset Incumbent,AiPreset Challenger,Stage[] Stages,bool EligibleToApply);

static class Tuning
{
    const int MinimumFinalPairs = 48;
    const int PreviousReportVersion = 4;
    internal const int ReportVersion = 5;
    sealed record Schedule(int Candidates,int Rerank,int CoarsePairs,int RerankPairs,int ScreenPairs,int FinalPairs);
    sealed record Parameter(string Field,double Minimum,double Maximum,int GameRound = 0)
    {
        public void Set(AiPreset preset,double fraction)
        {
            object target=GameRound==0 ? preset : preset.ForRound(GameRound);
            var field=target.GetType().GetField(Field)!;
            double value=Minimum+(Maximum-Minimum)*fraction;
            if (field.FieldType==typeof(int)) field.SetValue(target,(int)Math.Round(value));
            else field.SetValue(target,Math.Round(value,6));
        }
    }

    public static void Iterate(Arguments args)
    {
        string quality=args.Position()??"standard";
        var schedule=quality switch
        {
            "quick"=>new Schedule(3,2,1,1,1,1),
            "standard"=>new Schedule(7,3,4,6,12,48),
            "deep"=>new Schedule(12,4,12,18,24,96),
            _=>throw new ArgumentException("iterate quick|standard|deep")
        };
        string mode=args.Text("mode","strong");
        string players=args.Text("players","2");
        int[] counts=players switch { "2"=>new[]{2}, "multi"=>new[]{3,4}, _=>throw new ArgumentException("--players 2|multi") };
        string key=mode+(players=="2"?"-2p":"-multi");
        int max=args.Int("rounds",int.MaxValue,1,int.MaxValue);
        int gameRound=args.Int("game-round",0,1,State.RoundCount);
        if (args.Flag("once")) max=1;
        bool noApply=args.Flag("no-apply");
        int seed=args.Int("seed",67331,1,int.MaxValue), jobs=args.Int("jobs",1,1,64);
        string output=args.Text("output");
        args.Done();
        if (output != null && max != 1) throw new ArgumentException("--output requires --once or --rounds 1.");
        var seeds=new Random(seed);
        var seenRounds=new HashSet<int>();
        var seenGames=new HashSet<int>();
        for (int round=1;round<=max;round++)
        {
            Program.Stop.Token.ThrowIfCancellationRequested();
            int roundSeed;
            do roundSeed=seeds.Next(1,int.MaxValue); while(!seenRounds.Add(roundSeed));
            var baseline=Program.Current(key);
            // Keep the remaining seats fixed from stage to stage.
            var other=counts[0]==2?null:Program.Current("weak-multi");
            var groups=Groups(baseline,gameRound);
            string group=groups.Keys.ElementAt((round-1)%groups.Count);
            Console.WriteLine($"Training round {round}: {quality}/{group}, seed {roundSeed}, jobs {jobs}");
            var report=RunRound(baseline,other,counts,quality,schedule,group,groups[group],roundSeed,round,jobs,seenGames);
            string path=Program.Save(report,Path.Combine("ai-tuning",key),"round",output);
            bool eligible=Program.Read<TuningReport>(path).EligibleToApply;
            Console.WriteLine($"eligible to apply={eligible}");
            if (eligible)
            {
                if (!noApply) Apply(path);
                break;
            }
            if (round==max) break;
        }
    }

    public static void Auto(Arguments args)
    {
        string mode=args.Text("mode","strong");
        string players=args.Text("players","2");
        string quality=args.Text("quality","standard");
        if (quality != "standard" && quality != "deep")
            throw new ArgumentException("--quality standard|deep");
        int[] counts=players switch { "2"=>new[]{2}, "multi"=>new[]{3,4}, _=>throw new ArgumentException("--players 2|multi") };
        int gameRound=args.Int("game-round",0,1,State.RoundCount);
        int seed=args.Int("seed",67331,1,int.MaxValue);
        int jobs=args.Int("jobs",1,1,64);
        bool noApply=args.Flag("no-apply");
        string output=args.Text("output");
        args.Done();
        if (output != null) throw new ArgumentException("auto writes a report for each completed candidate.");

        // The automatic command uses quick screening to select finalists, then
        // spends the full standard or deep budget on those finalists. The
        // resulting report contains the same four stages required by apply.
        var schedule=quality=="standard"
            ? new Schedule(7,3,4,6,12,48)
            : new Schedule(12,4,12,18,24,96);
        var key=mode+(players=="2"?"-2p":"-multi");
        var baseline=Program.Current(key);
        var other=counts[0]==2?null:Program.Current("weak-multi");
        var groups=Groups(baseline,gameRound);
        var random=new Random(seed);
        var used=new HashSet<int>();
        int round=1;
        foreach (var group in groups)
        {
            Program.Stop.Token.ThrowIfCancellationRequested();
            int groupSeed=random.Next(1,int.MaxValue);
            Console.WriteLine($"Auto group {group.Key}, seed {groupSeed}, screen budget 1 iteration.");
            var screened=RunRound(baseline,other,counts,"quick",
                new Schedule(schedule.Candidates,schedule.Rerank,schedule.CoarsePairs,schedule.RerankPairs,1,1),
                group.Key,group.Value,groupSeed,round++,jobs,used);
            var candidates=Rank(screened.Stages[2].Results).Take(Math.Min(2,screened.Stages[2].Results.Length)).ToArray();
            if (candidates.Length==0) continue;

            Console.WriteLine($"Auto formal retest for {group.Key}, candidates {candidates.Length}.");
            var formal=FormalRetest(baseline,other,counts,quality,schedule,candidates,random,jobs,used,round++);
            string path=Program.Save(formal,Path.Combine("ai-tuning",key),"auto");
            if (!formal.EligibleToApply) continue;
            if (!noApply) Apply(path);
            return;
        }
        Console.WriteLine("Auto completed all parameter groups without an eligible candidate.");
    }

    static TuningReport FormalRetest(AiPreset baseline,AiPreset other,int[] counts,string quality,Schedule schedule,
        Comparison[] candidates,Random random,int jobs,HashSet<int> used,int round)
    {
        var initial=Rank(candidates);
        var coarse=RunStage("coarse",counts,schedule.CoarsePairs,random,
            new Budget(Math.Max(4,baseline.iterations/8),0),initial,baseline,other,jobs,used);
        var rerank=RunStage("rerank",counts,schedule.RerankPairs,random,
            new Budget(Math.Max(8,baseline.iterations/3),0),Rank(coarse.Results),baseline,other,jobs,used);
        var screen=RunStage("screen",counts,schedule.ScreenPairs,random,
            new Budget(Math.Max(16,baseline.iterations*2/3),baseline.milliseconds),
            Rank(rerank.Results).Take(2),baseline,other,jobs,used);
        var final=RunStage("final",counts,schedule.FinalPairs,random,
            new Budget(null,null),Rank(screen.Results).Take(1),baseline,other,jobs,used);
        var best=final.Results.Single();
        var report=new TuningReport(ReportVersion,baseline.id,quality+"/auto",random.Next(1,int.MaxValue),round,counts,
            baseline,best.A,new[]{coarse,rerank,screen,final},false);
        return report with { EligibleToApply=Eligible(report) };
    }

    static Dictionary<string,Parameter[]> Groups(AiPreset preset,int gameRound)
    {
        Parameter Around(string field,double value,double range,double min=.02,double max=4,int round=0) =>
            new(field,Math.Max(min,value-range),Math.Min(max,value+range),round);
        var groups=new Dictionary<string,Parameter[]>();
        var rounds=gameRound==0 ? Enumerable.Range(1,State.RoundCount) : new[]{gameRound};
        foreach (int round in rounds)
        {
            var w=preset.ForRound(round);
            groups.Add($"round-{round}/evaluation",new[] {
                Around(nameof(w.score),w.score,.35,.10,round:round),
                Around(nameof(w.immediate),w.immediate,.45,.10,round:round),
                Around(nameof(w.opportunity),w.opportunity,.55,round:round) });
        }
        foreach (int round in rounds)
        {
            var w=preset.ForRound(round);
            var nextMove=Around(nameof(w.nextMoveRisk),w.nextMoveRisk,.35,0,round:round);
            groups.Add($"round-{round}/risk",round == State.RoundCount ? new[]{nextMove} : new[] {
                nextMove, Around(nameof(w.nextRoundRisk),w.nextRoundRisk,.30,0,round:round) });
            if (preset.Omniscient)
                groups.Add($"round-{round}/forecast",new[] { Around(nameof(w.forecast),w.forecast,.50,0,round:round) });
            if (preset.Duel)
                groups.Add($"round-{round}/opponent",new[] {
                    Around(nameof(w.opponentSupply),w.opponentSupply,.35,0,round:round),
                    Around(nameof(w.opponentCost),w.opponentCost,.35,0,round:round) });
        }
        if (gameRound==0)
            groups.Add("search",new[] { Around(nameof(preset.exploration),preset.exploration,.45,.05),
                Around(nameof(preset.noiseProbability),preset.noiseProbability,.14,0,1),
                Around(nameof(preset.noiseAmplitude),preset.noiseAmplitude,.35,0),
                Around(nameof(preset.treeDepth),preset.treeDepth,5,1,96),
                Around(nameof(preset.rolloutSteps),preset.rolloutSteps,7,1,160) });
        return groups;
    }

    static TuningReport RunRound(AiPreset baseline,AiPreset other,int[] counts,string quality,Schedule schedule,
        string group,Parameter[] bounds,int seed,int round,int jobs,HashSet<int> used)
    {
        var random=new Random(seed);
        var observations=new List<(double[] X,double Y)>();
        var tested=new List<Comparison>();
        var (coarseSeed,coarsePlans)=NewStagePlans(counts,schedule.CoarsePairs,random,used);
        var coarseBudget=new Budget(quality=="quick"?1:Math.Max(4,baseline.iterations/8),0);
        for (int i=0;i<schedule.Candidates;i++)
        {
            var point=GaussianProposal.Next(observations,bounds.Length,random);
            var next=baseline.Copy();
            for (int p=0;p<point.Length;p++) bounds[p].Set(next,point[p]);
            var candidate=Matches.Compare("candidate-"+(i+1),"current",next,baseline,other,coarseBudget,coarsePlans,jobs);
            tested.Add(candidate);
            observations.Add((point,candidate.Summary.PairedReward));
            Print("coarse",candidate);
        }
        var coarse=new Stage("coarse",coarseSeed,coarseBudget,tested.ToArray());
        var rerank=RunStage("rerank",counts,schedule.RerankPairs,random,
            new Budget(quality=="quick"?2:Math.Max(8,baseline.iterations/3),0),
            Rank(tested).Take(schedule.Rerank),baseline,other,jobs,used);
        var screen=RunStage("screen",counts,schedule.ScreenPairs,random,
            quality=="quick"?new Budget(3,0):new Budget(Math.Max(16,baseline.iterations*2/3),baseline.milliseconds),
            Rank(rerank.Results).Take(2),baseline,other,jobs,used);
        var final=RunStage("final",counts,schedule.FinalPairs,random,
            quality=="quick"?new Budget(4,0):new Budget(null,null),
            Rank(screen.Results).Take(1),baseline,other,jobs,used);
        var challenger=final.Results[0].A;
        var report=new TuningReport(ReportVersion,baseline.id,quality+"/"+group,seed,round,counts,baseline,challenger,
            new[]{coarse,rerank,screen,final},false);
        return report with { EligibleToApply=Eligible(report) };
    }

    internal static IEnumerable<Comparison> Rank(IEnumerable<Comparison> runs) =>
        runs.OrderByDescending(run=>run.Summary.PairedReward)
            .ThenByDescending(run=>run.A.Duel ? run.Summary.MeanDifference : 0);

    static Stage RunStage(string name,int[] counts,int pairs,Random random,Budget budget,
        IEnumerable<Comparison> incoming,AiPreset baseline,AiPreset other,int jobs,HashSet<int> used)
    {
        Program.Stop.Token.ThrowIfCancellationRequested();
        var (seed,plans)=NewStagePlans(counts,pairs,random,used);
        var results=incoming.Select(entry=>
        {
            var run=Matches.Compare(entry.NameA,"current",entry.A,baseline,other,budget,plans,jobs);
            Print(name,run);
            return run;
        }).ToArray();
        return new Stage(name,seed,budget,results);
    }

    static MatchPlan[] FreshPlans(int[] counts,int pairs,int seed,HashSet<int> used)
    {
        var plans=Matches.Plans(counts,pairs,new Random(seed));
        // A rare duplicate cannot silently blend training and validation sets.
        if (plans.Any(plan=>used.Contains(plan.Seed)))
            throw new InvalidOperationException("Duplicate game seed. Supply a different --seed.");
        foreach (var plan in plans) used.Add(plan.Seed);
        return plans;
    }

    static (int Seed,MatchPlan[] Plans) NewStagePlans(int[] counts,int pairs,Random random,HashSet<int> used)
    {
        int seed;
        MatchPlan[] plans;
        do
        {
            seed=random.Next(1,int.MaxValue);
            plans=Matches.Plans(counts,pairs,new Random(seed));
        } while (plans.Any(plan=>used.Contains(plan.Seed)));
        foreach (var plan in plans) used.Add(plan.Seed);
        return (seed,plans);
    }

    static void Print(string stage,Comparison run) =>
        Console.WriteLine($"{stage,-6} {run.A.id} {run.NameA} {run.Summary.Pairs} pairs: "+
            $"titles {run.Summary.FirstPlaceShare[0]:P1}/{run.Summary.FirstPlaceShare[1]:P1}, paired win {run.Summary.PairedWinRate:P1} {Matches.WinPairInterval(run.Summary)}, "+
            $"mixed reward {run.Summary.PairedReward:P1} {Matches.PairInterval(run.Summary)}, "+
            $"A-B score margin {run.Summary.MeanDifference:+0.00;-0.00;0} {Matches.Interval(run.Summary)}");

    public static void Promotion(string reference,string otherRef,string mode,int[] counts,int pairs,int seed,int jobs,string output,Budget budget)
    {
        var baseline=Matches.Resolve("current",counts[0],mode);
        var candidate=Matches.Resolve(reference,counts[0],mode);
        candidate.Validate(baseline.id);
        if (!LiveBudget(budget,baseline,candidate)) throw new ArgumentException("Use --budget live for promotion.");
        var used=new HashSet<int>();
        int hash=reference.LastIndexOf('#');
        if (hash>=0)
        {
            var history=Program.Read<TuningReport>(reference[..hash]);
            foreach (var match in history.Stages.SelectMany(stage=>stage.Results).SelectMany(run=>run.Pairs)) used.Add(match.Plan.Seed);
        }
        var other=counts[0]==2?null:Matches.Resolve(otherRef,counts[0],"weak");
        var plans=FreshPlans(counts,pairs,seed,used);
        var final=Matches.Compare("challenger","current",candidate,baseline,other,budget,plans,jobs);
        var report=new TuningReport(ReportVersion,baseline.id,"promotion",seed,1,counts,baseline,candidate,
            new[]{new Stage("final",seed,budget,new[]{final})},false);
        report=report with { EligibleToApply=Eligible(report) };
        Print("final",final);
        Program.Save(report,Path.Combine("ai-tuning",baseline.id),"promotion",output);
        Console.WriteLine($"eligible to apply={report.EligibleToApply}");
    }

    static bool LiveBudget(Budget budget,AiPreset incumbent,AiPreset challenger) =>
        budget.IterationLimit(incumbent)==incumbent.iterations && budget.TimeLimit(incumbent)==incumbent.milliseconds &&
        budget.IterationLimit(challenger)==challenger.iterations && budget.TimeLimit(challenger)==challenger.milliseconds;

    internal static bool Eligible(TuningReport report)
    {
        var final=report.Stages.Last();
        if (final.Name!="final" || final.Results.Length!=1 || report.Configuration.StartsWith("quick/") ||
            Program.Equal(report.Challenger,report.Incumbent)) return false;
        var run=final.Results[0];
        if (!LiveBudget(final.Budget,report.Incumbent,report.Challenger) || run.Pairs.Length<MinimumFinalPairs) return false;
        var summary=Matches.Summarize(run.Pairs);
        return summary.PairRewardLow>.50 &&
            report.Players.All(count=>run.Pairs.Count(pair=>pair.Plan.Players==count)>=MinimumFinalPairs/report.Players.Length);
    }

    public static void Apply(string reportPath)
    {
        var report=Program.Read<TuningReport>(reportPath);
        bool previousDuelReport=report.Version==PreviousReportVersion && (report.Preset is "weak-2p" or "strong-2p");
        if (report.Version != ReportVersion && !previousDuelReport)
            throw new InvalidDataException("Retest the candidate with the current evaluator before applying it.");
        if (report.Stages == null || report.Stages.Length == 0 || !report.EligibleToApply)
            throw new InvalidDataException("Report is ineligible to apply.");
        string target=Program.PresetPath(report.Preset);
        report.Incumbent.Validate(report.Preset);
        report.Challenger.Validate(report.Preset);
        int[] expected=report.Challenger.Duel?new[]{2}:new[]{3,4};
        if (!report.Players.SequenceEqual(expected) || !Eligible(report) ||
            !(report.Configuration=="promotion" ? new[]{"final"} : new[]{"coarse","rerank","screen","final"})
                .SequenceEqual(report.Stages.Select(stage=>stage.Name)))
            throw new InvalidDataException("Report failed preset, budget, coverage or acceptance checks.");
        var seen=new HashSet<int>();
        var expectedOthers=report.Stages[0].Results[0].Other;
        foreach (var stage in report.Stages)
        {
            var plans=stage.Results[0].Pairs.Select(pair=>pair.Plan).ToArray();
            var regenerated=Matches.Plans(expected,plans.Length/expected.Length,new Random(stage.Seed));
            if (!plans.SequenceEqual(regenerated) || !plans.All(plan=>seen.Add(plan.Seed)))
                throw new InvalidDataException("Training and validation must use independent reproducible seeds.");
            foreach (var run in stage.Results)
            {
                run.A.Validate(report.Preset);
                if (!Program.Equal(run.B,report.Incumbent) || run.Budget!=stage.Budget ||
                    !run.Pairs.Select(pair=>pair.Plan).SequenceEqual(plans))
                    throw new InvalidDataException("Comparison changed incumbent, seed pairing or budget.");
                if (expected[0]>2)
                {
                    run.Other.Validate(run.Other.Omniscient?"strong-multi":"weak-multi");
                    if (!Program.Equal(run.Other,expectedOthers)) throw new InvalidDataException("Other seats changed during evaluation.");
                }
            }
        }
        var finalist=report.Stages.Last().Results.Single();
        if (!Program.Equal(finalist.A,report.Challenger))
            throw new InvalidDataException("Challenger does not match the finalist.");
        foreach (var pair in finalist.Pairs)
        {
            Matches.VerifyGame(pair.Plan,pair.Original);
            Matches.VerifyGame(pair.Plan,pair.Swapped);
        }
        // A stable lock file outside Assets lets the preset be atomically
        // replaced without blocking Unity's read of the previous version.
        string lockFolder=Path.Combine(Program.Root,"Logs","ai-locks");
        Directory.CreateDirectory(lockFolder);
        using var gate=new FileStream(Path.Combine(lockFolder,report.Preset+".lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if (!Program.Equal(Program.Current(report.Preset),report.Incumbent))
            throw new InvalidDataException("Current baseline changed after evaluation.");
        Program.AtomicWrite(target,report.Challenger);
        Console.WriteLine("Applied: "+target);
    }
}

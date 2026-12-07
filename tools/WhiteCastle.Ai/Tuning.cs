using System.Text.Json;
using WhiteCastle;

namespace WhiteCastle.AiTools;

sealed record Stage(string Name,int Seed,Budget Budget,Comparison[] Results);
sealed record TuningReport(int Version,string Preset,string Configuration,int Seed,int Round,int[] Players,
    AiPreset Incumbent,AiPreset Challenger,Stage[] Stages,bool EligibleToApply,string Group=null);

static class Tuning
{
    const int MinimumFinalPairs = 48;
    internal const int ReportVersion = 9;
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

    public static void Run(Arguments args)
    {
        string mode=args.Text("mode","strong");
        if (mode is not ("strong" or "weak")) throw new ArgumentException("--mode strong|weak");
        string players=args.Text("players","2");
        int[] counts=players switch { "2"=>new[]{2}, "multi"=>new[]{3,4}, _=>throw new ArgumentException("--players 2|multi") };
        int gameRound=args.Int("game-round",0,1,State.RoundCount);
        string requestedGroup=args.Text("group");
        int seed=args.Int("seed",Random.Shared.Next(1,int.MaxValue),1,int.MaxValue);
        int jobs=args.Int("jobs",1,1,64);
        bool reportOnly=args.Flag("no-apply");
        int trials=args.Int("trials",8,3,100);
        int coarsePairs=args.Int("coarse-pairs",4,1,4096);
        int rerankPairs=args.Int("rerank-pairs",8,1,4096);
        int screenPairs=args.Int("screen-pairs",24,1,4096);
        int finalPairs=args.Int("pairs",96,reportOnly ? 1 : MinimumFinalPairs/counts.Length,4096);
        string output=args.Text("output");
        args.Done();

        var key=mode+(players=="2"?"-2p":"-multi");
        var baseline=Program.Current(key);
        var other=counts[0]==2?null:Program.Current("weak-multi");
        var groups=Groups(baseline,gameRound);
        if (requestedGroup!=null && !groups.ContainsKey(requestedGroup))
            throw new ArgumentException("Choose --group from: "+string.Join(", ",groups.Keys));

        string folder=Path.Combine("ai-tuning",key);
        bool stagedDuel=baseline.duelSearchMilliseconds>0;
        var coarseBudget=stagedDuel ? new Budget(null,1000) : new Budget(8,0);
        var rerankBudget=stagedDuel ? new Budget(null,2000) : new Budget(24,0);
        var screenBudget=stagedDuel ? new Budget(null,4000) : new Budget(64,0);
        string group=requestedGroup ?? LeastTestedGroup(groups.Keys,baseline,other,counts,trials,coarsePairs,coarseBudget,
            Path.Combine(Program.Root,"Logs",folder));
        var random=new Random(seed);
        var used=new HashSet<int>();
        var (coarseSeed,plans)=NewStagePlans(counts,coarsePairs,random,used);
        Console.WriteLine($"Autotune {key}, group {group}, seed {seed}, jobs {jobs}");
        var tested=TestCandidates(baseline,other,group+"-",groups[group],trials,random,coarseBudget,plans,jobs);

        var coarse=new Stage("coarse",coarseSeed,coarseBudget,tested);
        var rerank=RunStage("rerank",counts,rerankPairs,random,rerankBudget,
            Rank(coarse.Results).Take(8),baseline,other,jobs,used);
        var screen=RunStage("screen",counts,screenPairs,random,screenBudget,
            Rank(rerank.Results).Take(2),baseline,other,jobs,used);
        var finalist=Rank(screen.Results).FirstOrDefault(run=>AcceptanceLow(run.A,run.Summary)>.5);
        var stages=new List<Stage> { coarse,rerank,screen };
        if (finalist!=null)
            stages.Add(RunStage("final",counts,finalPairs,random,new Budget(null,null),new[]{finalist},baseline,other,jobs,used));
        else
            Console.WriteLine("No candidate passed the screen. Select a trial from the report to continue.");

        var report=new TuningReport(ReportVersion,key,"autotune",seed,1,counts,
            baseline,finalist?.A ?? baseline,stages.ToArray(),false,group);
        report=report with { EligibleToApply=Eligible(report) };
        string path=Program.Save(report,folder,"autotune",output);
        bool eligible=Program.Read<TuningReport>(path).EligibleToApply;
        Console.WriteLine($"EligibleToApply={eligible}");
        if (eligible && !reportOnly) Apply(path);
    }

    static string LeastTestedGroup(IEnumerable<string> groups,AiPreset baseline,AiPreset other,int[] counts,
        int trials,int pairs,Budget budget,string directory)
    {
        var coverage=groups.ToDictionary(group=>group,_=>new HashSet<int>());
        if (Directory.Exists(directory))
            foreach (var path in Directory.EnumerateFiles(directory,"autotune-*.json"))
            {
                Program.Stop.Token.ThrowIfCancellationRequested();
                try
                {
                    var report=Program.Read<TuningReport>(path);
                    if (report.Version!=ReportVersion || report.Configuration!="autotune" || report.Preset!=baseline.id ||
                        report.Group==null || !coverage.TryGetValue(report.Group,out var seeds) ||
                        report.Players?.SequenceEqual(counts)!=true || !Program.Equal(report.Incumbent,baseline))
                        continue;
                    var coarse=report.Stages?.FirstOrDefault(stage=>stage.Name=="coarse");
                    if (coarse?.Budget==budget && coarse.Results?.Length==trials &&
                        coarse.Results[0].Pairs?.Length==pairs*counts.Length && Program.Equal(coarse.Results[0].Other,other))
                        seeds.Add(report.Seed);
                }
                catch (Exception error) when (error is IOException or JsonException or ArgumentException)
                {
                    Console.Error.WriteLine($"Skipping tuning history {Path.GetFileName(path)}: {error.Message}");
                }
            }
        return coverage.OrderBy(entry=>entry.Value.Count).First().Key;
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
                Around(nameof(w.opportunity),w.opportunity,.55,round:round),
                Around(nameof(w.warrior),w.warrior,.35,0,4,round),
                Around(nameof(w.sealRetention),w.sealRetention,.35,0,round:round) });
            var features = new List<Parameter>
            {
                Around(nameof(w.actionChain),w.actionChain,.35,0,1,round),
                Around(nameof(w.gardenIncome),w.gardenIncome,.35,0,1,round),
                new(nameof(w.deployment),0,1,round),
                new(nameof(w.chainPaymentPenalty),0,8,round),
                new(nameof(w.heron),0,4,round),
                Around(nameof(w.inventoryUse),w.inventoryUse,.35,0,1,round),
                Around(nameof(w.lanternGrowth),w.lanternGrowth,.35,0,1,round)
            };
            if (preset.Duel) features.Add(Around(nameof(w.opponentPlacement),w.opponentPlacement,.35,0,1,round));
            groups.Add($"round-{round}/features",features.ToArray());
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

    static Comparison[] TestCandidates(AiPreset baseline,AiPreset other,string prefix,Parameter[] bounds,
        int count,Random random,Budget budget,MatchPlan[] plans,int jobs)
    {
        var observations=new List<(double[] X,double Y)>();
        var tested=new Comparison[count];
        for (int i=0;i<count;i++)
        {
            var point=GaussianProposal.Next(observations,bounds.Length,random);
            var next=baseline.Copy();
            for (int p=0;p<point.Length;p++) bounds[p].Set(next,point[p]);
            var candidate=Matches.Compare(prefix+(i+1),"current",next,baseline,other,budget,plans,jobs);
            tested[i]=candidate;
            observations.Add((point,RankingScore(candidate)));
            Print("coarse",candidate);
        }
        return tested;
    }

    internal static IEnumerable<Comparison> Rank(IEnumerable<Comparison> runs) =>
        runs.OrderByDescending(RankingScore)
            .ThenByDescending(run=>run.A.Duel ? run.Summary.MeanDifference : 0);

    static double RankingScore(Comparison run) =>
        UsesWinRate(run.A) ? run.Summary.PairedWinRate : run.Summary.PairedReward;

    static double? AcceptanceLow(AiPreset preset,MatchSummary summary) =>
        UsesWinRate(preset) ? summary.PairWinRateLow : summary.PairRewardLow;

    static bool UsesWinRate(AiPreset preset) => preset.id=="strong-2p" || preset.publicDuelSearch;

    static Stage RunStage(string name,int[] counts,int pairs,Random random,Budget budget,
        IEnumerable<Comparison> incoming,AiPreset baseline,AiPreset other,int jobs,HashSet<int> used)
    {
        Program.Stop.Token.ThrowIfCancellationRequested();
        var (seed,plans)=NewStagePlans(counts,pairs,random,used);
        var results=incoming.Select(entry=>
        {
            var run=Matches.Compare(entry.NameA,"current",entry.A,baseline,other,budget,plans,jobs,progress:name=="final");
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
        if (!PromotionBudget(budget,baseline,candidate))
            throw new ArgumentException("Use --budget live or, for strong two-player presets, --budget unlimited-duel for promotion.");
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

    static bool PromotionBudget(Budget budget,AiPreset incumbent,AiPreset challenger) => budget.UnlimitedDuel ?
        budget.Iterations==null && budget.Milliseconds==null && incumbent.id=="strong-2p" &&
            challenger.id=="strong-2p" && incumbent.duelSearchMilliseconds>0 && challenger.duelSearchMilliseconds>0 :
        new[]{incumbent,challenger}.All(preset => (!preset.publicDuelSearch || budget.Milliseconds==null) &&
            Enumerable.Range(1,State.RoundCount).All(round =>
            (budget.Iterations ?? preset.IterationsFor(round)) == preset.IterationsFor(round) &&
            (budget.Milliseconds ?? preset.MillisecondsFor(round)) == preset.MillisecondsFor(round) &&
            (preset.duelSearchMilliseconds==0 || budget.Milliseconds==null ||
                budget.Milliseconds>=Math.Max(preset.duelSearchMilliseconds,preset.duelMidgameMilliseconds))));

    internal static bool Eligible(TuningReport report)
    {
        var final=report.Stages.Last();
        if (final.Name!="final" || final.Results.Length!=1 || report.Configuration is not ("autotune" or "promotion") ||
            Program.Equal(report.Challenger,report.Incumbent)) return false;
        var run=final.Results[0];
        if (!PromotionBudget(final.Budget,report.Incumbent,report.Challenger) || run.Pairs.Length<MinimumFinalPairs) return false;
        var summary=Matches.Summarize(run.Pairs);
        return AcceptanceLow(report.Challenger,summary)>.50 &&
            report.Players.All(count=>run.Pairs.Count(pair=>pair.Plan.Players==count)>=MinimumFinalPairs/report.Players.Length);
    }

    public static void Apply(string reportPath)
    {
        var report=Program.Read<TuningReport>(reportPath);
        if (report.Version != ReportVersion)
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

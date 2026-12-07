using System.Diagnostics;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class DuelEvaluation
{
    sealed record Sample(int Seed,string Source,int Hand,State Position);
    sealed record Prediction(string Ordering,int[] TopEight,double LossAtTwo,double LossAtThree);
    sealed record ReportRow(Sample Sample,int Distance,int Actions,int BestAction,double BestValue,double SettlementGain,
        double?[] Values,Prediction[] Orders,DuelRun[] Runs);
    sealed record DuelRun(string Preset,int Budget,double Milliseconds,string Algorithm,int Nodes,int Depth,
        DuelSearchStats Stats,int Action,double? ReferenceLoss,double? FirstReferenceLoss,bool UnlimitedDuel);

    static readonly int[] Hands={1,4,6,7,10,12,13,15};
    static readonly double[] Missing=Enumerable.Repeat(double.NaN,CastleMove.PlacementActionCount).ToArray();

    internal static void Run(Arguments args)
    {
        int seeds=args.Int("seeds",6,1,1000), seed=args.Int("seed",58473291,1,int.MaxValue);
        int jobs=args.Int("jobs",2,1,64);
        int referenceMs=args.Int("reference-ms",10000,10,60000);
        int handsPerRun=args.Int("timed-count",int.MaxValue,1,int.MaxValue);
        int[] budgets=args.Many("milliseconds").Select(value=>int.Parse(value)).ToArray();
        if (budgets.Any(value=>value<1 || value>AiPreset.MaxDuelSearchMilliseconds))
            throw new ArgumentException($"--milliseconds 1–{AiPreset.MaxDuelSearchMilliseconds}");
        var variants=args.Many("preset");
        string input=args.Text("positions"), output=args.Text("output");
        string valueModel=args.Text("value-model");
        int hand=args.Int("hand",0,1,18);
        bool unlimited=args.Flag("unlimited-duel");
        if (unlimited && budgets.Length>0) throw new ArgumentException("Choose --unlimited-duel or --milliseconds.");
        if (unlimited) budgets=new[]{0};
        if (valueModel!=null && budgets.Length==0) throw new ArgumentException("--value-model requires a search budget.");
        args.Done();
        var preset=Program.Current("strong-2p");
        if (preset.DuelPolicy==null) throw new ArgumentException("The current strong duel preset must include a policy model.");
        if (variants.Length==0 && budgets.Length>0) variants=new[]{"current"};
        var presets=variants.Select(name=>Matches.Resolve(name,2,"strong")).ToArray();
        if (valueModel!=null)
        {
            var model=Program.Read<CastleDuelModel>(valueModel);
            foreach (var variant in presets) variant.LoadDuelModels(variant.DuelPolicy,model);
        }
        var positions=input==null ? Collect(preset,seeds,seed,jobs) : Program.Read<Sample[]>(input);
        if (hand>0) positions=positions.Where(sample=>sample.Hand==hand).ToArray();
        if (positions.Length==0) throw new ArgumentException("No matching duel evaluation positions.");
        if (positions.Any(sample=>sample.Position==null || sample.Position.players.Length!=2 ||
            !CastleDuelTurn.AtPlacement(sample.Position) || CastleDuelTurn.Hand(sample.Position)!=sample.Hand))
            throw new ArgumentException("Duel evaluation positions must be two-player boards before the stated placement.");
        if (input==null) Program.Save(positions,"duel-evaluation","positions");
        var results=new ReportRow[positions.Length];
        var timed=Enumerable.Range(0,positions.Length).GroupBy(i=>positions[i].Hand).SelectMany(group=>group.Take(handsPerRun))
            .ToHashSet();
        int done=0;
        Parallel.For(0,positions.Length,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },i=>
        {
            var sample=positions[i];
            State state=sample.Position;
            var orderer=new CastleDuelTurn(preset);
            var teacher=new CastleDuelSearch(preset,preset.DuelPolicy,null,DuelOrdering.Diverse);
            var plan=new List<CastleMove>();
            var values=(double[])Missing.Clone();
            var greedy=(double[])Missing.Clone();
            int distance=Math.Min(3,19-sample.Hand);
            bool solved=teacher.TryPlan(state,plan,Deadline(referenceMs),Program.Stop.Token,anchor:false,width:7,
                rootWidth:CastleMove.PlacementActionCount,referenceDepth:distance,actionValues:values,greedyValues:greedy);
            int best=-1;
            double bestValue=0, settlementGain=0;
            Prediction[] orders=Array.Empty<Prediction>();
            double?[] measuredValues=new double?[values.Length];
            if (solved)
            {
                for (int action=0; action<values.Length; action++)
                    if (double.IsFinite(values[action])) measuredValues[action]=values[action];
                best=Enumerable.Range(0,values.Length).Where(action=>!double.IsNaN(values[action]))
                    .OrderByDescending(action=>values[action]).First();
                bestValue=values[best];
                settlementGain=bestValue-greedy.Where(double.IsFinite).Max();
                orders=Enum.GetValues<DuelOrdering>().Select(ordering=>
                {
                    var list=new List<CastleDuelTurn.Placement>();
                    orderer.Rank(state,preset.DuelPolicy,list,ordering);
                    var ranked=list.Select(move=>move.Move.ActionIndex).Take(8).ToArray();
                    return new Prediction(ordering.ToString(),ranked,Loss(2),Loss(3));

                    double Loss(int k) => bestValue-ranked.Take(k).Max(action=>values[action]);
                }).ToArray();
            }
            var runs=new List<DuelRun>();
            for (int v=0; timed.Contains(i) && v<variants.Length; v++)
            foreach (int budget in budgets)
            {
                var engine=new CastleSearch(presets[v],2);
                long start=Stopwatch.GetTimestamp();
                engine.Capture(state);
                engine.PlanTurn(unchecked(sample.Seed*397+sample.Hand*7919),plan,Program.Stop.Token,
                    milliseconds:unlimited ? null : budget,unlimitedDuel:unlimited);
                double elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var replay=new Rules(state.Copy());
                int action=-1;
                foreach (var move in plan)
                {
                    if (move.Is("place"))
                        action=new CastleMove(replay.Choices().Single(choice=>choice.id==move.Id)).ActionIndex;
                    replay.Apply(move.Id);
                }
                string name=valueModel==null ? variants[v] : variants[v]+" ("+Path.GetFileName(valueModel)+")";
                runs.Add(new DuelRun(name,budget,elapsed,engine.EndgameAlgorithm,engine.EndgameNodes,
                    engine.EndgameDepth,engine.DuelStats,action,Loss(action),Loss(engine.DuelStats?.FirstAction ?? -1),unlimited));

                double? Loss(int index) => solved && index>=0 && double.IsFinite(values[index]) ? bestValue-values[index] : null;
            }
            results[i]=new ReportRow(sample,distance,measuredValues.Count(value=>value.HasValue),best,bestValue,settlementGain,
                measuredValues,orders,runs.ToArray());
            int completed=Interlocked.Increment(ref done);
            if (completed%8==0 || completed==positions.Length) Console.WriteLine($"{completed}/{positions.Length} positions");
        });
        Program.Save(results,"duel-evaluation","comparison",output);
        foreach (var stage in results.Where(row=>row.Orders.Length>0).GroupBy(row=>row.Sample.Hand<=6 ? 1 : row.Sample.Hand<=12 ? 2 : 3))
        foreach (var order in stage.SelectMany(row=>row.Orders).GroupBy(order=>order.Ordering))
            Console.WriteLine($"stage {stage.Key} {order.Key}: {order.Count()} positions, best@2 {order.Count(row=>row.LossAtTwo<1e-8)}, " +
                $"loss@2 {order.Average(row=>row.LossAtTwo):F3}, loss@3 {order.Average(row=>row.LossAtThree):F3}");
    }

    static Sample[] Collect(AiPreset preset,int count,int seed,int jobs)
    {
        var random=new Random(seed);
        var seeds=Enumerable.Range(0,count).Select(_=>random.Next(1,int.MaxValue)).ToArray();
        var baseline=preset.Copy();
        baseline.duelSearchMilliseconds=baseline.duelWidenMilliseconds=0;
        baseline.duelMidgameMilliseconds=0;
        baseline.duelRoundEndMilliseconds=0;
        baseline.duelOrdering=null;
        baseline.duelHeuristicLeaves=false;
        baseline.duelOpeningPriorOnly=false;
        baseline.duelDraftSearch=false;
        baseline.duelSelfishPrior=false;
        baseline.duelHand13Policy=false;
        var samples=new Sample[count][];
        Parallel.For(0,count,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },index=>
        {
            int gameSeed=seeds[index];
            var game=Rules.NewGame(2,gameSeed);
            var config=index%2==0 ? baseline : preset;
            var search=new CastleSearch(config,2);
            var plan=new List<CastleMove>();
            var result=new List<Sample>();
            int serial=0;
            while (CastleDuelTurn.Hand(game.State)<=Hands[^1])
            {
                Program.Stop.Token.ThrowIfCancellationRequested();
                int hand=CastleDuelTurn.Hand(game.State);
                if (CastleDuelTurn.AtPlacement(game.State) && Hands.Contains(hand))
                    result.Add(new Sample(gameSeed,index%2==0 ? "mcts" : "duel",hand,game.State.Copy()));
                if (hand==Hands[^1] && CastleDuelTurn.AtPlacement(game.State)) break;
                search.Capture(game.State);
                search.PlanTurn(unchecked(gameSeed*397+7963*serial++),plan,Program.Stop.Token,iterations:256,
                    milliseconds:index%2==0 ? 0 : 350);
                foreach (var move in plan)
                {
                    bool lastDraftChoice=game.State.phase==Phase.Draft && move.Is("confirm");
                    game.Apply(move.Id);
                    if (lastDraftChoice && CastleDuelTurn.AtPlacement(game.State) && plan.Any(action=>action.Is("place")))
                        result.Add(new Sample(gameSeed,"duel",1,game.State.Copy()));
                }
            }
            samples[index]=result.ToArray();
        });
        return samples.SelectMany(positions=>positions).ToArray();
    }

    static long Deadline(int ms) => Stopwatch.GetTimestamp()+(long)(Stopwatch.Frequency*(ms/1000.0));
}

using System.Diagnostics;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class DuelTraining
{
    const int Actions=CastleMove.PlacementActionCount;
    sealed record Row(int Group,float[] Features,float[] Target);

    internal static void Run(Arguments args)
    {
        int pairs=args.Int("seeds",1024,1,1_000_000);
        int jobs=args.Int("jobs",4,1,64);
        int seed=args.Int("seed",27651,1,int.MaxValue);
        bool widePolicy=args.Flag("wide-policy"), hardValue=args.Flag("hard-value");
        bool winValue=args.Flag("win-value");
        bool hand13Policy=args.Flag("hand13-policy");
        int policyDepth=hand13Policy ? args.Int("policy-depth",3,1,6) : 0;
        int policyMilliseconds=hand13Policy ? args.Int("policy-ms",1800,1,300_000) : 0;
        int proofMilliseconds=args.Int("proof-ms",1000,0,600_000);
        var directory=Path.GetFullPath(args.Text("out",Path.Combine(Program.Root,"Logs","duel-training")));
        args.Done();
        var preset=Program.Current("strong-2p");
        var rng=new Random(seed);
        var seeds=Enumerable.Range(0,pairs).Select(_=>rng.Next(1,int.MaxValue)).ToArray();
        if (hand13Policy)
        {
            CollectHand13Policy(preset,seeds,jobs,policyDepth,policyMilliseconds,directory);
            return;
        }
        var policy=new List<Row>[pairs];
        var value=new List<Row>[pairs];
        var clock=Stopwatch.StartNew();
        int done=0;
        Parallel.For(0,pairs,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },
            () => new Collector(preset,widePolicy,hardValue,winValue,proofMilliseconds), (index,_,collector) =>
            {
                collector.Collect(index,seeds[index],policy[index]=new(),value[index]=new());
                int complete=Interlocked.Increment(ref done);
                if (complete%64==0 || complete==pairs) Console.WriteLine($"{complete}/{pairs} seeds in {clock.Elapsed:g}");
                return collector;
            }, _ => {});
        Directory.CreateDirectory(directory);
        Write("policy",policy.SelectMany(group=>group),Actions);
        Write("value",value.SelectMany(group=>group),winValue ? 2 : 1);
        if (winValue)
            foreach (var hand in value.SelectMany(group=>group).GroupBy(row=>13+(int)Math.Round(row.Features[1]*6))
                .OrderBy(group=>group.Key))
                Console.WriteLine($"hand {hand.Key}: {hand.Count()/2} proven positions");

        void Write(string name,IEnumerable<Row> rows,int outputs)
        {
            var path=Path.Combine(directory,name+".bin");
            using var writer=new BinaryWriter(File.Create(path));
            writer.Write(CastleDuelFeatures.Count);
            writer.Write(outputs);
            int count=0;
            foreach (var row in rows)
            {
                writer.Write(row.Group);
                foreach (float value in row.Features) writer.Write(value);
                foreach (float value in row.Target) writer.Write(value);
                count++;
            }
            Console.WriteLine($"{name}: {count} rows in {path}");
        }
    }

    static void CollectHand13Policy(AiPreset preset,int[] seeds,int jobs,int depth,int milliseconds,string directory)
    {
        var samples=new Hand13Sample[seeds.Length];
        var clock=Stopwatch.StartNew();
        int done=0;
        Parallel.For(0,seeds.Length,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },
            () => new Collector(preset,true,false,false,0), (index,_,collector) =>
            {
                samples[index]=collector.Hand13Policy(seeds[index],depth,milliseconds);
                int complete=Interlocked.Increment(ref done);
                if (complete%32==0 || complete==seeds.Length)
                    Console.WriteLine($"Hand 13 policy: {complete}/{seeds.Length} seeds in {clock.Elapsed:g}");
                return collector;
            }, _ => {});
        var completeSamples=samples.Where(sample=>sample!=null).ToArray();
        if (completeSamples.Length==0) throw new InvalidOperationException("No complete hand 13 policy labels.");
        Console.WriteLine($"Hand 13 policy: {completeSamples.Length}/{seeds.Length} complete all-placement labels.");
        Program.Save(completeSamples,"duel-training","hand13-policy",Path.Combine(directory,"hand13-policy.json"));
    }

    sealed record Hand13Sample(int Seed,State Position,float[] Features,float[] Heuristic,double?[] Values);

    sealed class Collector
    {
        readonly CastleDuelTurn turns;
        readonly CastleDuelSearch teacher;
        readonly CastleDuelSearch policyTeacher;
        readonly CastleEndgameSearch proof, exactTail;
        readonly CastleDuelModel policyModel;
        readonly int proofMilliseconds;
        readonly bool hardValue;
        readonly CastleSimulation first, second, probe;
        readonly List<CastleDuelTurn.Placement> placements=new(Actions);
        readonly List<CastleMove> plan=new();
        readonly Score score=new();
        readonly double[] utilities=new double[2];
        readonly double[] teacherValues=new double[Actions], greedyValues=new double[Actions];
        static CancellationToken Stop => Program.Stop.Token;

        internal Collector(AiPreset preset,bool widePolicy,bool hardValue,bool winValue,int proofMilliseconds)
        {
            turns=new(preset);
            teacher=new(preset);
            if (widePolicy) policyTeacher=new(preset,preset.DuelPolicy,null,DuelOrdering.Diverse);
            this.hardValue=hardValue;
            if (winValue)
            {
                proof = new(preset);
                exactTail = new(preset);
                policyModel = preset.DuelPolicy;
                this.proofMilliseconds = proofMilliseconds;
            }
            first=new(2,preset);
            second=new(2,preset);
            probe=new(2,preset);
        }

        internal Hand13Sample Hand13Policy(int seed,int depth,int milliseconds)
        {
            var random=new Random(seed);
            StartGame(seed,random);
            var current=first;
            var next=second;
            while (!CastleDuelTurn.AtValueBoundary(current.State))
            {
                var move=default(CastleDuelTurn.Placement);
                if (CastleDuelTurn.AtPlacement(current.State))
                {
                    turns.Rank(current.State,null,placements,DuelOrdering.Heuristic);
                    move=placements[random.Next(Math.Min(placements.Count,random.Next(4)==0 ? 6 : 3))];
                }
                turns.Settle(current.State,move,next,random.Next(5)==0,null,Stop);
                (current,next)=(next,current);
            }

            var state=current.State;
            Array.Fill(teacherValues,double.NaN);
            if (!policyTeacher.TryPlan(state,plan,Deadline(milliseconds),Stop,anchor:false,width:5,rootWidth:Actions,
                referenceDepth:depth,actionValues:teacherValues,greedyValues:greedyValues)) return null;
            var heuristic=new float[Actions];
            turns.Rank(state,null,placements,DuelOrdering.Heuristic);
            foreach (var placement in placements) heuristic[placement.Move.ActionIndex]=(float)placement.Rank;
            return new Hand13Sample(seed,state.Copy(),Features(current,state.active),heuristic,
                teacherValues.Select(value=>double.IsFinite(value) ? (double?)value : null).ToArray());
        }

        internal void Collect(int group,int seed,List<Row> policy,List<Row> value)
        {
            var random=new Random(seed);
            StartGame(seed,random);
            State fork=null;
            CastleMove forkPlacement=default;
            Play(first,second,keepPolicy:true);
            if ((proof!=null || hardValue || group%3==0) && fork!=null)
            {
                first.State.CopyFrom(fork);
                Play(first,second,keepPolicy:false);
            }

            void Play(CastleSimulation current,CastleSimulation next,bool keepPolicy)
            {
                while (current.State.phase!=Phase.Finished &&
                    CastleDuelTurn.Hand(current.State)<=(proof==null ? 15 : 18))
                {
                    Stop.ThrowIfCancellationRequested();
                    var state=current.State;
                    if (proof!=null && CastleDuelTurn.AtPlacement(state) &&
                        CastleDuelTurn.Hand(state) is 13 or 14 or 16 or 17 or 18)
                    {
                        LabelWin(group,current,value);
                        if (!keepPolicy && CastleDuelTurn.Hand(state)==14) return;
                    }
                    else if (proof==null && CastleDuelTurn.AtValueBoundary(state))
                    {
                        Label(group,current,value);
                        if (!keepPolicy) return;
                    }
                    CastleDuelTurn.Placement move=default;
                    if (CastleDuelTurn.AtPlacement(state))
                    {
                        turns.Rank(state,policyModel,placements,proof==null ? DuelOrdering.Mixed : DuelOrdering.Diverse);
                        if (keepPolicy && CastleDuelTurn.Hand(state)==(proof!=null || hardValue ? 12 : 11)) fork=state.Copy();
                        if (keepPolicy) policy.Add(new Row(group,Features(current,state.active),PolicyTarget(state)));
                        move=placements[random.Next(Math.Min(placements.Count,random.Next(4)==0 ? 6 : 3))];
                        if (proof!=null && CastleDuelTurn.Hand(state)==12)
                        {
                            if (keepPolicy) forkPlacement=move.Move;
                            else if (move.Move.Equals(forkPlacement))
                            {
                                int index=placements.FindIndex(candidate=>!candidate.Move.Equals(forkPlacement));
                                if (index>=0) move=placements[index];
                            }
                        }
                    }
                    turns.Settle(state,move,next,random.Next(5)==0,null,Stop);
                    (current,next)=(next,current);
                }
            }

        }

        void StartGame(int seed,Random random)
        {
            var game=Rules.NewGame(2,seed);
            while (game.State.phase==Phase.Draft)
            {
                var choices=game.Choices().Where(choice=>!choice.id.StartsWith("trade",StringComparison.Ordinal)).ToArray();
                game.ApplySimulation(choices[random.Next(choices.Length)].id,stopAtChance:false);
            }
            first.State.CopyFrom(game.State);
        }

        float[] PolicyTarget(State state)
        {
            if (policyTeacher!=null)
            {
                Array.Fill(teacherValues,double.NaN);
                if (policyTeacher.TryPlan(state,plan,Deadline(1200),Stop,anchor:false,width:6,rootWidth:Actions,
                    referenceDepth:2,actionValues:teacherValues,greedyValues:greedyValues))
                {
                    double best=teacherValues.Where(double.IsFinite).Max();
                    var labelsFromSearch=teacherValues.Select(value=>double.IsFinite(value) ?
                        (float)Math.Exp((value-best)/.12) : -1).ToArray();
                    float sum=labelsFromSearch.Where(value=>value>=0).Sum();
                    for (int i=0; i<labelsFromSearch.Length; i++)
                        if (labelsFromSearch[i]>=0) labelsFromSearch[i]/=sum;
                    return labelsFromSearch;
                }
            }
            var labels=new float[Actions];
            Array.Fill(labels,-1);
            double largest=double.NegativeInfinity;
            for (int i=0; i<placements.Count; i++)
            {
                var move=placements[i];
                double quality=move.Rank;
                if (i<10)
                {
                    turns.Settle(state,move,probe,false,null,Stop);
                    probe.Evaluate(utilities);
                    quality+=6*utilities[state.active];
                }
                labels[move.Move.ActionIndex]=(float)quality;
                largest=Math.Max(largest,quality);
            }
            double total=0;
            foreach (var move in placements)
            {
                int action=move.Move.ActionIndex;
                labels[action]=(float)Math.Exp((labels[action]-largest)/1.75);
                total+=labels[action];
            }
            foreach (var move in placements) labels[move.Move.ActionIndex]/=(float)total;
            return labels;
        }

        void Label(int group,CastleSimulation anchor,List<Row> value)
        {
            var state=anchor.State;
            if (!teacher.TryPlan(state,plan,Deadline(1800),Stop,anchor:false,width:4,rootWidth:4)) return;
            double result=teacher.Value;
            if ((hardValue || Math.Abs(result)<.35 || group%5==0) &&
                teacher.TryPlan(state,plan,Deadline(4000),Stop,anchor:false,width:6,rootWidth:6))
            {
                double broad=teacher.Value;
                bool disputed=Math.Sign(broad)!=Math.Sign(result) || Math.Abs(broad-result)>.15;
                result=broad;
                if (hardValue && disputed &&
                    teacher.TryPlan(state,plan,Deadline(5500),Stop,anchor:false,width:8,rootWidth:8)) result=teacher.Value;
            }
            for (int seat=0; seat<2; seat++)
                value.Add(new Row(group,Features(anchor,seat),new[] { (float)(seat==state.active ? result : -result) }));
        }

        void LabelWin(int group,CastleSimulation position,List<Row> rows)
        {
            var state=position.State;
            int actor=state.active;
            int hand=CastleDuelTurn.Hand(state);
            var game=new Rules(state.Copy());
            long deadline=proofMilliseconds==0 ? long.MaxValue : Deadline(proofMilliseconds);
            int winner;
            plan.Clear();
            if (hand==16)
            {
                turns.Rank(state,policyModel,placements,DuelOrdering.Diverse);
                turns.Settle(state,placements[0],probe,false,plan,Stop,detectAlternative:false);
                if (!proof.TryProveFourthHand(state,plan,deadline,Stop,winOnly:true)) return;
                winner=proof.FourthHandResult>0 ? actor : 1-actor;
            }
            else if (hand<16)
            {
                if (!proof.TryPlanFullDuel(state,plan,19,null,deadline,Stop)) return;
                winner=proof.Value>0 ? actor : 1-actor;
            }
            else winner=-1;

            while (game.State.phase!=Phase.Finished)
            {
                if (plan.Count==0)
                {
                    if (CastleDuelTurn.Hand(game.State)>=17)
                        exactTail.PlanByPlacement(game.State,plan,Stop);
                    else
                    {
                        turns.Rank(game.State,policyModel,placements,DuelOrdering.Diverse);
                        turns.Settle(game.State,placements[0],probe,false,plan,Stop,detectAlternative:false);
                    }
                }
                foreach (var move in plan) game.ApplySimulation(move.Id,stopAtChance:false);
                plan.Clear();
            }
            var scores=game.Scores();
            if (winner<0) winner=scores[0].player;
            int margin=scores.Single(result=>result.player==actor).total-scores.Single(result=>result.player!=actor).total;
            float scaled=(float)CastleHeuristics.WinUtility(margin);
            for (int seat=0; seat<2; seat++)
                rows.Add(new Row(group,Features(position,seat),new[]{seat==winner ? 1f : 0f,seat==actor ? scaled : -scaled}));
        }

        static long Deadline(int milliseconds) => Stopwatch.GetTimestamp()+(long)(Stopwatch.Frequency*(milliseconds/1000.0));

        float[] Features(CastleSimulation simulation,int seat)
        {
            var features=new float[CastleDuelFeatures.Count];
            simulation.WriteDuelFeatures(seat,features,score);
            return features;
        }
    }
}

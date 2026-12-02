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
        var directory=Path.GetFullPath(args.Text("out",Path.Combine(Program.Root,"Logs","duel-training")));
        args.Done();
        var preset=Program.Current("strong-2p");
        var rng=new Random(seed);
        var seeds=Enumerable.Range(0,pairs).Select(_=>rng.Next(1,int.MaxValue)).ToArray();
        var policy=new List<Row>[pairs];
        var value=new List<Row>[pairs];
        var clock=Stopwatch.StartNew();
        int done=0;
        Parallel.For(0,pairs,new ParallelOptions { MaxDegreeOfParallelism=jobs,CancellationToken=Program.Stop.Token },
            () => new Collector(preset,widePolicy,hardValue), (index,_,collector) =>
            {
                collector.Collect(index,seeds[index],policy[index]=new(),value[index]=new());
                int complete=Interlocked.Increment(ref done);
                if (complete%64==0 || complete==pairs) Console.WriteLine($"{complete}/{pairs} seeds in {clock.Elapsed:g}");
                return collector;
            }, _ => {});
        Directory.CreateDirectory(directory);
        Write("policy",policy.SelectMany(group=>group),Actions);
        Write("value",value.SelectMany(group=>group),1);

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

    sealed class Collector
    {
        readonly CastleDuelTurn turns;
        readonly CastleDuelSearch teacher;
        readonly CastleDuelSearch policyTeacher;
        readonly bool hardValue;
        readonly CastleSimulation first, second, probe;
        readonly List<CastleDuelTurn.Placement> placements=new(Actions);
        readonly List<CastleMove> plan=new();
        readonly Score score=new();
        readonly double[] utilities=new double[2];
        readonly double[] teacherValues=new double[Actions], greedyValues=new double[Actions];
        static CancellationToken Stop => Program.Stop.Token;

        internal Collector(AiPreset preset,bool widePolicy,bool hardValue)
        {
            turns=new(preset);
            teacher=new(preset);
            if (widePolicy) policyTeacher=new(preset,preset.DuelPolicy,null,DuelOrdering.Diverse);
            this.hardValue=hardValue;
            first=new(2,preset);
            second=new(2,preset);
            probe=new(2,preset);
        }

        internal void Collect(int group,int seed,List<Row> policy,List<Row> value)
        {
            var random=new Random(seed);
            var game=Rules.NewGame(2,seed);
            while (game.State.phase==Phase.Draft)
            {
                var choices=game.Choices().Where(choice=>!choice.id.StartsWith("trade",StringComparison.Ordinal)).ToArray();
                game.ApplySimulation(choices[random.Next(choices.Length)].id,stopAtChance:false);
            }
            first.State.CopyFrom(game.State);
            State fork=null;
            Play(first,second,keepPolicy:true);
            if ((hardValue || group%3==0) && fork!=null)
            {
                first.State.CopyFrom(fork);
                Play(first,second,keepPolicy:false);
            }

            void Play(CastleSimulation current,CastleSimulation next,bool keepPolicy)
            {
                while (CastleDuelTurn.Hand(current.State)<=15)
                {
                    Stop.ThrowIfCancellationRequested();
                    var state=current.State;
                    if (CastleDuelTurn.AtValueBoundary(state))
                    {
                        Label(group,current,value);
                        if (!keepPolicy) return;
                    }
                    CastleDuelTurn.Placement move=default;
                    if (CastleDuelTurn.AtPlacement(state))
                    {
                        turns.Rank(state,null,placements);
                        if (keepPolicy && CastleDuelTurn.Hand(state)==(hardValue ? 12 : 11)) fork=state.Copy();
                        if (keepPolicy) policy.Add(new Row(group,Features(current,state.active),PolicyTarget(state)));
                        move=placements[random.Next(Math.Min(placements.Count,random.Next(4)==0 ? 6 : 3))];
                    }
                    turns.Settle(state,move,next,random.Next(5)==0,null,Stop);
                    (current,next)=(next,current);
                }
            }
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

        static long Deadline(int milliseconds) => Stopwatch.GetTimestamp()+(long)(Stopwatch.Frequency*(milliseconds/1000.0));

        float[] Features(CastleSimulation simulation,int seat)
        {
            var features=new float[CastleDuelFeatures.Count];
            CastleDuelFeatures.Write(simulation,seat,features,score);
            return features;
        }
    }
}

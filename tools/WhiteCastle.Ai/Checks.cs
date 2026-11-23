using System.Diagnostics;
using System.Text.Json;
using PortableBoardAi;
using WhiteCastle;

namespace WhiteCastle.AiTools;

static class Checks
{
    static void Require(bool condition,string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }
    static string Encode(State state) => JsonSerializer.Serialize(state,Program.Json);
    static void EqualPosition(State first,State second)
    {
        second.last=first.last; // simulation does not format an action label
        Require(Encode(first)==Encode(second),"Simulation diverged from live rules.");
    }

    public static void Run()
    {
        CheckCore();
        CheckStatistics();
        int movesChecked=0, rolls=0, draws=0;
        State benchmark=null;
        foreach(int count in new[]{2,3,4})
        {
            var weak=Program.Current(AiPreset.Key(SeatControl.Weak,count));
            var strong=Program.Current(AiPreset.Key(SeatControl.Strong,count));
            var live=Rules.NewGame(count,7003+count);
            var sample=new CastleSimulation(count,weak);
            var full=new CastleSimulation(count,strong);
            var moves=new CastleMove[512];
            var chooser=new Random(173+count);
            var reshuffle=new Random(120+count);
            bool exercisedChance=false;
            while(live.State.phase!=Phase.Finished)
            {
                var root=live.State.Copy();
                string before=Encode(root);
                sample.State.CopyFrom(root); full.State.CopyFrom(root);
                int written=full.WriteMoves(moves);
                Require(written>0 && moves.Take(written).Select(move=>move.Id).SequenceEqual(live.Choices().Select(choice=>choice.id)),
                    "Rules and search legal moves differ.");
                Require(moves.Take(written).Distinct().Count()==written,"Duplicate moves.");
                var chosen=moves[chooser.Next(written)];
                live.Apply(chosen.Id);
                full.Apply(chosen);
                EqualPosition(live.State,full.State);
                sample.Apply(chosen);
                if(sample.IsChance)
                {
                    exercisedChance=true;
                    if(sample.State.tasks.Count==0) rolls++;
                    else draws++;
                    while(sample.IsChance) sample.ResolveChance(reshuffle);
                    sample.State.CopyFrom(root);
                    Require(sample.State.random==root.random,"RNG cursor was not reset.");
                    sample.Apply(chosen);
                    while(sample.IsChance) sample.ResolveChance(reshuffle);
                }
                EqualPosition(live.State,sample.State);
                Require(before==Encode(root),"A simulation modified the root snapshot.");
                if(root.tasks.Count>0 && root.round>=2) benchmark=root;
                if(++movesChecked>4000) throw new InvalidOperationException("Rules parity match did not finish.");
            }
            Require(exercisedChance,"The match did not cover the chance boundary.");
            var utility=new double[count];
            full.Evaluate(utility);
            Require(utility[live.Scores()[0].player]==1 && utility.Count(value=>value==1)==1,"Incorrect terminal ranking.");

            var position=Rules.NewGame(count,20021+count).State;
            var changed=position.Copy();
            changed.stewardDeck.Reverse(); changed.diplomatDeck.Reverse(); changed.random^=0x19fead;
            var search=new CastleSearch(weak,count);
            search.Capture(position);
            Require(search.TryFindMove(72,out var first,iterations:40,milliseconds:0),"Missing weak move.");
            search.Capture(changed);
            Require(search.TryFindMove(72,out var second,iterations:40,milliseconds:0) && first.Equals(second),
                "Weak search used the hidden order.");
            var oracle=new CastleSearch(strong,count);
            oracle.Capture(position);
            Require(oracle.TryFindMove(72,out var move,iterations:32,milliseconds:0) &&
                new Rules(position).Choices().Any(choice=>choice.id==move.Id),"Strong search did not return a legal move.");
            using var canceled=new CancellationTokenSource();
            canceled.Cancel();
            try { oracle.TryFindMove(72,out _,canceled.Token); throw new InvalidOperationException("Search ignored cancellation."); }
            catch(OperationCanceledException) { }
        }
        Require(rolls>=6 && draws>0,"Missing coverage of die rolls or card refills.");
        VerifyForecastAndTies();
        MeasureCopy(benchmark);
        Console.WriteLine($"PASS check: {movesChecked} legal/transition checks, {rolls} repeatable rolls, {draws} repeatable refills, "+
            "2/3/4 seats, hidden-order invariance, score tiebreak, cancellation and MCTS.");
    }

    static void VerifyForecastAndTies()
    {
        var state=Rules.NewGame(2,37).State;
        state.phase=Phase.Playing;
        state.players[0].courtiers[0]=0;
        state.players[0].resources[(int)Resource.Pearl]=4;
        state.players[0].resources[(int)Resource.Coin]=5;
        state.players[1].resources[(int)Resource.Coin]=3;
        var strong=Program.Current("strong-2p");
        var with=new CastleSimulation(2,strong); with.State.CopyFrom(state);
        strong=strong.Copy(); strong.forecast=0;
        var without=new CastleSimulation(2,strong); without.State.CopyFrom(state);
        var a=new double[2]; var b=new double[2];
        with.Evaluate(a); without.Evaluate(b);
        Require(a[0]!=b[0],"The oracle forecast had no effect.");

        without.Evaluate(a);
        var neutral=strong.Copy();
        neutral.opponentSupply=neutral.opponentCost=0;
        var balance=new CastleSimulation(2,neutral); balance.State.CopyFrom(state);
        balance.Evaluate(b);
        Require(a[0]!=b[0],"Duel evaluation did not contribute.");
        balance.State.players[1].resources[(int)Resource.Coin]=0;
        balance.Evaluate(b);
        neutral.nextMoveRisk=neutral.nextRoundRisk=0;
        balance.Evaluate(a);
        Require(a[0]!=b[0],"Public risk evaluation did not contribute.");

        var tied=Rules.NewGame(2,38).State; tied.phase=Phase.Finished;
        tied.order=new[]{1,0}; with.State.CopyFrom(tied); with.Evaluate(a);
        Require(a[1]==1 && a[0]==-1 && new Rules(tied).Scores()[0].player==1,"Final order must break a score tie.");
    }

    static void MeasureCopy(State source)
    {
        Require(source!=null,"Copy benchmark requires a pending action.");
        var buffer=State.CreateBuffer(source.players.Length);
        for(int i=0;i<3000;i++) buffer.CopyFrom(source);
        Require(Encode(source)==Encode(buffer),"CopyFrom differs from snapshot.");
        Require(!ReferenceEquals(source.players[0].resources,buffer.players[0].resources) &&
            !ReferenceEquals(source.tasks[0],buffer.tasks[0]) && !ReferenceEquals(source.bridge[0],buffer.bridge[0]),
            "CopyFrom shared mutable storage.");
        const int count=20000;
        long start=Stopwatch.GetTimestamp(), startBytes=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<count;i++) buffer.CopyFrom(source);
        long bytes=GC.GetAllocatedBytesForCurrentThread()-startBytes;
        double microseconds=Stopwatch.GetElapsedTime(start).TotalMilliseconds*1000/count;
        start=Stopwatch.GetTimestamp();startBytes=GC.GetAllocatedBytesForCurrentThread();
        State clone=null;
        for(int i=0;i<count;i++) clone=source.Copy();
        long cloneBytes=GC.GetAllocatedBytesForCurrentThread()-startBytes;
        double cloneMicroseconds=Stopwatch.GetElapsedTime(start).TotalMilliseconds*1000/count;
        GC.KeepAlive(clone);
        Require(bytes==0,"Warmed CopyFrom allocated "+bytes+" bytes.");
        Console.WriteLine($"CopyFrom {count}x: {microseconds:F3} us/copy, {bytes} B total; "+
            $"State.Copy {cloneMicroseconds:F3} us/copy, {cloneBytes/count} B/copy.");
    }

    static void CheckStatistics()
    {
        var plan=new MatchPlan(3,12,0,1);
        var a=new GameResult(new[]{9,5,10},new[]{0,1,2},new[]{2,0,1},Array.Empty<Turn>());
        var b=new GameResult(new[]{7,8,8},new[]{0,1,2},new[]{1,2,0},Array.Empty<Turn>());
        var stats=Matches.Summarize(new[]{new PairResult(plan,a,b)});
        Require(stats.MeanDifference==2.5 && stats.WinsA==2 && stats.Draws==0 && stats.CiLow==null &&
            stats.FirstPlaceShare.SequenceEqual(new[]{.5,0,.5}),"Invalid match summary.");
        var observations=new[]{(new[]{.2},1.0),(new[]{.8},-1.0)};
        var proposal=GaussianProposal.Next(observations,1,new Random(2));
        Require(proposal[0]>=0 && proposal[0]<=1,"Invalid Gaussian-process proposal.");
    }

    static void CheckCore()
    {
        var root=new Stones();
        var engine=new MctsSearch<Stones,int>(()=>new Stones(),2,2);
        Require(engine.TryFindMove(root,0,17,out int greedy) && greedy==2,"Missing greedy fallback.");
        Require(engine.TryFindMove(root,128,17,out int best) && best==1 && root.Remaining==4,"MCTS failed forced win.");
        root.Remaining=0;
        Require(!engine.TryFindMove(root,128,17,out _),"Terminal states must not return a move.");
    }

    sealed class Stones : IMctsState<Stones,int>
    {
        public int Remaining=4;
        public int PlayerToMove { get; private set; }
        public bool IsTerminal=>Remaining==0;
        public bool IsChance=>false;
        public void CopyFrom(Stones source) { Remaining=source.Remaining; PlayerToMove=source.PlayerToMove; }
        public void SampleHidden(Random random) { }
        public void ResolveChance(Random random) => throw new InvalidOperationException();
        public int WriteMoves(int[] destination)
        {
            for(int i=0;i<Math.Min(2,Remaining);i++) destination[i]=i+1;
            return Math.Min(2,Remaining);
        }
        public void Apply(int move) { Remaining-=move; PlayerToMove=1-PlayerToMove; }
        public double MoveValue(int move)=>move;
        public void Evaluate(double[] utility)
        {
            utility[PlayerToMove]=IsTerminal?-1:0;
            utility[1-PlayerToMove]=IsTerminal?1:0;
        }
    }
}

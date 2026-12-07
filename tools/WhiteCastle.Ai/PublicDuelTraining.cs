using WhiteCastle;

namespace WhiteCastle.AiTools;

static class PublicDuelTraining
{
    sealed record Sample(int Seed, int Round, double[] Features, int Winner);

    internal static void Run(Arguments args)
    {
        var paths = args.Many("match");
        string output = args.Text("output");
        args.Done();
        if (paths.Length == 0) throw new ArgumentException("Supply at least one two-player --match report.");

        var preset = Program.Current("weak-2p");
        preset.publicDuelSearch = true;
        preset.publicDuelPolicy = true;
        var samples = new List<Sample>();
        var simulation = new CastleSimulation(2,preset);
        foreach (var path in paths)
            foreach (var comparison in Program.Read<MatchReport>(path).Comparisons)
                foreach (var pair in comparison.Pairs)
                {
                    Add(pair.Plan,pair.Original);
                    Add(pair.Plan,pair.Swapped);
                }

        // Keep both seats and all positions of a seed on the same side of the split.
        var seeds = samples.Select(sample=>sample.Seed).Distinct().Order().ToArray();
        if (seeds.Length < 10) throw new InvalidDataException("Training requires at least ten distinct seeds.");
        var split = new Random(56197);
        var holdout = seeds.OrderBy(_=>split.Next()).Take(seeds.Length/4).ToHashSet();
        int inputs = CastleSimulation.PublicValueInputs;
        preset.publicDuelValue = new double[State.RoundCount*inputs];
        for (int round = 1; round <= State.RoundCount; round++)
        {
            var train = samples.Where(row=>row.Round==round && !holdout.Contains(row.Seed)).ToArray();
            var test = samples.Where(row=>row.Round==round && holdout.Contains(row.Seed)).ToArray();
            var weights = new double[inputs];
            var gradient = new double[inputs];
            for (int step = 0; step < 600; step++)
            {
                Array.Clear(gradient);
                foreach (var row in train)
                {
                    double error = Predict(row,weights)-row.Winner;
                    for (int i = 0; i < inputs; i++) gradient[i] += error*row.Features[i];
                }
                for (int i = 0; i < inputs; i++)
                    weights[i] -= .12*(gradient[i]/train.Length+.015*weights[i]);
            }
            for (int i = 0; i < inputs; i++) weights[i] = Math.Round(weights[i],6);
            weights.CopyTo(preset.publicDuelValue,(round-1)*inputs);
            Console.WriteLine($"Round {round}: {train.Length} training, {test.Length} holdout. Brier " +
                $"{test.Average(row=>Math.Pow(Predict(row,weights)-row.Winner,2)):F4} vs " +
                $"{test.Average(row=>Math.Pow(.5+.5*Math.Tanh(row.Features[0])-row.Winner,2)):F4} heuristic.");
        }
        preset.Validate("weak-2p");
        Program.Save(preset,"public-duel","trained-value",output);

        void Add(MatchPlan plan,GameResult result)
        {
            if (plan.Players != 2) throw new InvalidDataException("Expected a two-player report.");
            var rules = Rules.NewGame(2,plan.Seed);
            int lastHand = 0;
            foreach (var turn in result.Turns)
            {
                var state = rules.State;
                if (CastleDuelTurn.AtPlacement(state) && CastleDuelTurn.Hand(state) != lastHand)
                {
                    lastHand = CastleDuelTurn.Hand(state);
                    simulation.State.CopyFrom(state,includeHidden:false);
                    Rules.ReconstructPublicCardPools(simulation.State);
                    var features = new double[CastleSimulation.PublicValueInputs];
                    simulation.WritePublicValueFeatures(features);
                    samples.Add(new Sample(plan.Seed,state.round,features,result.Ranking[0]==0 ? 1 : 0));
                }
                rules.Apply(turn.Move);
            }
            if (rules.State.phase != Phase.Finished || rules.Scores()[0].player != result.Ranking[0])
                throw new InvalidDataException($"Match replay does not match the reported winner for {plan.Seed}.");
        }
    }

    static double Predict(Sample row,double[] weights)
    {
        double logit = 0;
        for (int i = 0; i < weights.Length; i++) logit += row.Features[i]*weights[i];
        return 1/(1+Math.Exp(-logit));
    }
}

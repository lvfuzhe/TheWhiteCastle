using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        CheckPositionKeys();
        CheckPublicDuelSearch();
        CheckHeuristicModes();
        CheckHybridReward();
        CheckStatistics();
        CheckMixedRewardTuning();
        CheckTurnPlans();
        CheckActionMaskAndTrades();
        CheckAnalysisActions();
        CheckAnalysisCourtierActions();
        CheckAnalysisStrategies();
        CastleAnalysisTree.CheckRefillAverages(Program.Current("weak-2p"));
        CastleAnalysisTree.CheckHierarchicalSearch(Program.Current("weak-2p"));
        CheckGameActions();
        CheckGameDuelAnalysis();
        CheckGameDuelOpening();
        CheckGameDuelOpeningSettlementOrder();
        CheckGameDuelSubactionPlans();
        CheckGameDuelCardRewards();
        CheckGameDuelEndgameReveal();
        CheckFinalDuelExchanges();
        CheckExchangeDeferral();
        CheckSealRetention();
        CheckWellRewards();
        CheckDeploymentRewards();
        CheckEconomyOutlook();
        CheckChainPayment();
        CheckPaidGardenRepeatEvaluation();
        CheckRoundGardenCourtiers();
        CheckHeronFeature();
        CheckRequiredDeployments();
        CheckRewardPruning();
        CheckActionRanking();
        CheckCompleteChains();
        CheckLanternPlacementAndFinalWarriors();
        CheckEndgameSearch();
        CheckDuelDraftSearch();
        CheckDuelSearch();
        CheckHand13Policy();
        CheckFullDuelWinProof();
        CheckPromotionEndgame();
        CheckResourcePreparation();
        CheckDevelopmentPreparation();
        CheckEvaluationFeatures();
        VerifyRoundWeights();
        VerifyWarriorWeights();
        int movesChecked=0, rolls=0, draws=0;
        State benchmark=null;
        foreach(int count in new[]{2,3,4})
        {
            var weak=Program.Current(AiPreset.Key(SeatControl.Weak,count));
            var strong=Program.Current(AiPreset.Key(SeatControl.Strong,count));
            var live=Rules.NewGame(count,7003+count);
            int dicePerRound=State.DicePerRound(count);
            int[] openingSchedule=live.State.upcomingDice.ToArray();
            uint openingRandom=live.State.random;
            Require(openingSchedule.Length==dicePerRound*2,"Both future rounds must be fixed at setup.");
            var replay=Rules.ForSimulation(count,collapseEquivalentCourtierChoices:false);
            var sample=new CastleSimulation(count,weak);
            var full=new CastleSimulation(count,strong);
            var moves=new CastleMove[512];
            var chooser=new Random(173+count);
            bool exercisedChance=false;
            while(live.State.phase!=Phase.Finished)
            {
                var root=live.State.Copy();
                string before=Encode(root);
                replay.State.CopyFrom(root); full.State.CopyFrom(root);
                int written=full.WriteMoves(moves);
                var legal = live.Choices().Select(choice=>choice.id).ToHashSet();
                Require(written>0 && moves.Take(written).All(move=>legal.Contains(move.Id)),
                    "The search included an illegal move or excluded every legal move.");
                Require(moves.Take(written).Distinct().Count()==written,"Duplicate moves.");
                var chosen=moves[chooser.Next(written)];
                live.Apply(chosen.Id);
                Require(live.State.random==openingRandom,"A decision advanced the RNG after setup.");
                if (live.State.round != root.round)
                {
                    int offset=(live.State.round-2)*dicePerRound;
                    Require(live.State.bridge.Select(die=>die.value).SequenceEqual(openingSchedule.Skip(offset).Take(dicePerRound)) &&
                        live.State.upcomingDice.SequenceEqual(openingSchedule.Skip(offset+dicePerRound)),
                        "Round transition did not use the opening dice schedule.");
                }
                full.Apply(chosen);
                EqualPosition(live.State,full.State);
                var publicState=live.State.Copy();
                Rules.ReconstructPublicCardPools(publicState);
                Require(publicState.stewardDeck.SequenceEqual(live.State.stewardDeck.Order()) &&
                    publicState.diplomatDeck.SequenceEqual(live.State.diplomatDeck.Order()),
                    "The public record could not reconstruct the unrevealed card pool.");
                replay.ApplySimulation(chosen.Id,stopAtChance:true);
                if(replay.PendingChance)
                {
                    exercisedChance=true;
                    if(replay.State.tasks.Count==0) rolls++;
                    else draws++;
                    while(replay.PendingChance) replay.ResolveSimulationChance();
                    replay.State.CopyFrom(root);
                    Require(replay.State.random==root.random && replay.State.upcomingDice.SequenceEqual(root.upcomingDice),
                        "Hidden dice or RNG cursor was not restored.");
                    replay.ApplySimulation(chosen.Id,stopAtChance:true);
                    while(replay.PendingChance) replay.ResolveSimulationChance();
                }
                EqualPosition(live.State,replay.State);
                Require(before==Encode(root),"A simulation modified the root snapshot.");
                if(root.tasks.Count>0 && root.round>=2) benchmark=root;
                if(++movesChecked>4000) throw new InvalidOperationException("Rules parity match did not finish.");
            }
            Require(exercisedChance,"The match did not cover the chance boundary.");
            var utility=new double[count];
            full.Evaluate(utility);
            var ranking=live.Scores();
            int winnerSeat=ranking[0].player;
            Require(utility[winnerSeat]>0 && utility[winnerSeat]==utility.Max() &&
                utility.Count(value=>value==utility.Max())==1,"Incorrect terminal ranking.");
            int lead=ranking[0].total-ranking[1].total;
            double winnerReward=.25+.75*Math.Tanh(lead/12.0);
            Require(utility[winnerSeat]==winnerReward &&
                ranking.Skip(1).All(score=>utility[score.player]==(count==2 ? -winnerReward : -.25)),
                "Terminal rewards did not use the champion's lead and the configured loss reward.");

            var position=Rules.NewGame(count,20021+count).State;
            var changed=position.Copy();
            changed.stewardDeck.Reverse(); changed.diplomatDeck.Reverse(); changed.random^=0x19fead;
            for (int i=0; i<changed.upcomingDice.Count; i++) changed.upcomingDice[i]=7-changed.upcomingDice[i];
            sample.State.CopyFrom(position);
            sample.ForgetHiddenOrder();
            Require(sample.State.upcomingDice.Count==0 && sample.State.bridge.Select(die=>die.value)
                .SequenceEqual(position.bridge.Select(die=>die.value)), "Weak observation leaked or discarded dice.");
            sample.SampleHidden(new Random(73));
            var sampledDice=sample.State.upcomingDice.ToArray();
            sample.State.CopyFrom(changed);
            sample.ForgetHiddenOrder();
            sample.SampleHidden(new Random(73));
            Require(sampledDice.Length==dicePerRound*2 && sample.State.upcomingDice.SequenceEqual(sampledDice),
                "Weak samples depended on the actual future dice.");
            var search=new CastleSearch(weak,count);
            search.Capture(position);
            Require(search.TryFindMove(72,out var first,iterations:40,milliseconds:0),"Missing weak move.");
            search.Capture(changed);
            Require(search.TryFindMove(72,out var second,iterations:40,milliseconds:0) && first.Equals(second),
                "Weak search used the hidden card order or future dice.");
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
        VerifyLegacyDice();
        VerifyForecastAndTies();
        MeasureCopy(benchmark);
        Console.WriteLine($"PASS check: {movesChecked} legal/transition checks, {rolls} repeatable rolls, {draws} repeatable refills, "+
            "2/3/4 seats, fixed opening rolls, old-save migration, hidden-order invariance, score tiebreak, cancellation and MCTS.");
    }

    static void CheckAnalysisActions()
    {
        var game = Rules.NewGame(2, 42);
        while (game.State.phase == Phase.Draft)
            game.Apply(game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);
        var state = game.State;
        var resources = state.players[state.active].resources;
        var preset = Program.Current("weak-2p");
        var simulation = new CastleSimulation(2, preset, simplifyActions:true);
        var moves = new CastleMove[512];
        resources[(int)Resource.Seal] = 5;
        var opening = new Rules(state, resume:false, simplifyActions:true);
        Require(!opening.Choices().Any(choice => choice.id.StartsWith("trade")) &&
            new Rules(state).Choices().Any(choice => choice.id == "trade:3"),
            "Only the analysis tool should block standalone trades.");
        resources[(int)Resource.Coin] = 0;
        var coinPayment = new Rules(state, resume:false, simplifyActions:true);
        var placement = coinPayment.Choices().First(choice => choice.exchange.Coins > 0);
        var originalPlacement = new Rules(state, resume:false);
        for (int i = 0; i < placement.exchange.Coins; i++) originalPlacement.Apply("trade:3");
        originalPlacement.Apply(placement.id);
        coinPayment.Apply(placement.id);
        EqualPosition(coinPayment.State,originalPlacement.State);

        game.Apply(game.Choices().First(choice => choice.id.StartsWith("place:") && choice.target == 7).id);
        Array.Clear(resources, 0, resources.Length);
        resources[(int)Resource.Seal] = 5;
        state.tasks.Clear();
        state.tasks.Add(Catalog.Gain(Resource.Seal));
        var overflow = new Rules(state, resume:false, simplifyActions:true);
        var overflowChoices = overflow.Choices().Select(choice => choice.id).ToArray();
        Require(overflowChoices.Length == 4 && overflowChoices.ToHashSet().SetEquals(new[] {
                "trade-claim:0:0:0:1", "trade-claim:1:0:0:0", "trade-claim:0:1:0:0", "trade-claim:0:0:1:0" }),
            "An overflowing reward must offer exact overflow coins and only one resource per exchange.");
        simulation.State.CopyFrom(state);
        int count = simulation.WriteMoves(moves);
        Require(moves.Take(count).Select(move => move.Id).SequenceEqual(overflowChoices),
            "The search must retain all overflow choices as separate moves.");

        var directClaim = new Rules(state,resume:false);
        directClaim.Apply("claim-seals");
        var coinClaim = new Rules(state,resume:false,simplifyActions:true);
        coinClaim.Apply("trade-claim:0:0:0:1");
        Require(coinClaim.Current.Get(Resource.Coin) == directClaim.Current.Get(Resource.Coin) + 1 &&
            coinClaim.Current.Get(Resource.Seal) == directClaim.Current.Get(Resource.Seal),
            "Converting the overflow to coins must keep as many seals as a direct claim.");
        overflow.Apply("trade-claim:1:0:0:0");
        var foodExchange = new Rules(state,resume:false);
        foodExchange.Apply("trade:0");
        EqualPosition(overflow.State,foodExchange.State);
        Require(overflow.Current.Get(Resource.Seal) == 4 && overflow.Choices().Single().id == "confirm",
            "A resource exchange costs two seals even when only one seal overflows.");

        state.tasks[0] = Catalog.Garden(8);
        var doubleOverflow = new Rules(state,resume:false,simplifyActions:true);
        Require(doubleOverflow.Choices().Select(choice => choice.id).ToHashSet().SetEquals(
                overflowChoices.Select(id => id == "trade-claim:0:0:0:1" ? "trade-claim:0:0:0:2" : id)),
            "A two-seal overflow must only offer a two-coin exchange.");
        doubleOverflow.Apply("trade-claim:0:0:0:2");
        Require(doubleOverflow.Current.Get(Resource.Seal) == 5 && doubleOverflow.Current.Get(Resource.Coin) == 2,
            "The two-coin exchange must make room for the entire seal reward.");
        resources[(int)Resource.Seal] = 4;
        Require(new Rules(state,resume:false,simplifyActions:true).Choices().Single(choice => choice.exchange.Coins > 0).exchange.Coins == 1,
            "The coin exchange depends on the overflow rather than the size of the reward.");
        state.tasks[0] = Catalog.Gain(Resource.Seal);
        resources[(int)Resource.Seal] = 5;

        resources[(int)Resource.Coin] = Rules.ResourceLimit(Resource.Coin);
        var cappedCoins = new Rules(state,resume:false,simplifyActions:true);
        Require(cappedCoins.Choices().Any(choice => choice.id == "claim-seals") &&
            cappedCoins.Choices().All(choice => choice.exchange.Coins == 0),
            "Direct claim must remain available when no additional coins can be received.");
        resources[(int)Resource.Coin] = 0;
        resources[(int)Resource.Food] = 7;
        Require(new Rules(state,resume:false,simplifyActions:true).Choices().All(choice => choice.exchange.Food == 0),
            "Overflow exchanges cannot add a resource at capacity.");
        resources[(int)Resource.Food] = 0;
        resources[(int)Resource.Seal] = 4;
        var fits = new Rules(state,resume:true,simplifyActions:true);
        Require(fits.Current.Get(Resource.Seal) == 5 && fits.Choices().Single().id == "confirm",
            "A reward which exactly fits is credited without an exchange choice.");

        state.tasks[0] = Catalog.Do("warrior");
        resources[(int)Resource.Seal] = 4;
        resources[(int)Resource.Iron] = 2;
        state.yards[1] = 7;
        var shortIron = new Rules(state, resume:false, simplifyActions:true);
        var funded = shortIron.Choices().Single(choice => choice.id == "yard:1");
        Require(funded.exchange.Iron == 1 && funded.exchange.Seals == 2 && funded.label.Contains("大名印") &&
            shortIron.Choices().Count(choice => choice.exchange.Seals > 0) == 1,
            "Only the missing iron may be exchanged when buying a three-iron deployment with two iron.");
        var originalYard = new Rules(state, resume:false);
        originalYard.Apply("trade:1");
        originalYard.Apply(funded.id);
        shortIron.Apply(funded.id);
        EqualPosition(shortIron.State,originalYard.State);
        Require(shortIron.Current.Get(Resource.Seal) == 2 && shortIron.Current.Get(Resource.Iron) == 0,
            "The funded action pays in one step and preserves the two unused seals.");

        resources[(int)Resource.Iron] = 3;
        var sufficient = new Rules(state,resume:false,simplifyActions:true);
        Require(sufficient.Choices().Single(choice => choice.id == "yard:1").exchange.Seals == 0,
            "An affordable action must not offer an exchange.");
        sufficient.Apply("yard:1");
        Require(sufficient.Current.Get(Resource.Seal) == 4,"An affordable action must not spend any seals.");
        resources[(int)Resource.Seal] = 1;
        resources[(int)Resource.Iron] = 2;
        Require(new Rules(state,resume:false,simplifyActions:true).Choices().All(choice => choice.id != "yard:1"),
            "An action stays unavailable when the shortfall cannot be funded.");

        // Each room row selected here pays one coin fee plus the seal shown on the selected card.
        var tilePayment = state.Copy();
        tilePayment.tasks[0] = Catalog.Pay(Resource.Coin,2,Catalog.Do("tile-any"));
        int room = Array.FindIndex(tilePayment.rooms,card => Catalog.Cards[card].rows.Any(effect => effect.kind == "pay"));
        int row = Array.FindIndex(Catalog.Cards[tilePayment.rooms[room]].rows,effect => effect.kind == "pay");
        string tileId = $"tile:{room}:{row}";
        var tileStock = tilePayment.players[tilePayment.active].resources;
        tileStock[(int)Resource.Coin] = 1;
        Require(new Rules(tilePayment,resume:false,simplifyActions:true).Choices().All(choice => choice.id != tileId),
            "A seal reserved for the tile row must not also fund the outer coin fee.");
        tileStock[(int)Resource.Seal] = 2;
        var fundedTile = new Rules(tilePayment,resume:false,simplifyActions:true);
        Require(fundedTile.Choices().Single(choice => choice.id == tileId).exchange.Coins == 1,
            "Tile selection must account for both fees before choosing an exchange.");
        fundedTile.Apply(tileId);
        Require(fundedTile.Current.Get(Resource.Seal) == 0 && fundedTile.Current.Get(Resource.Coin) == 0,
            "Selecting a paid tile row must settle both fees.");

        state.tasks.Clear();
        state.tasks.Add(Catalog.All(Catalog.Gain(Resource.Food), Catalog.Gain(Resource.Any, 2)));
        var grouped = new Rules(state, resume:true, simplifyActions:true);
        var first = new Rules(state, resume:true);
        var second = new Rules(state, resume:true);
        Require(grouped.Current.Get(Resource.Food) == 1 && grouped.Choices().Count == 6,
            "Settle fixed food first and list the six distinct allocations of two resources.");
        grouped.Apply("resources:0:1:1");
        first.Apply("resource:1");
        first.Apply("resource:2");
        second.Apply("resource:2");
        second.Apply("resource:1");
        EqualPosition(grouped.State, first.State);
        EqualPosition(grouped.State, second.State);

        resources[(int)Resource.Food] = resources[(int)Resource.Iron] = 7;
        resources[(int)Resource.Pearl] = 6;
        var capped = new Rules(state, resume:true, simplifyActions:true);
        Require(capped.Choices().Single().id == "resources:0:0:1", "An allocation cannot exceed the available capacity.");
        capped.Apply("resources:0:0:1");
        Require(capped.State.tasks.Count == 0 && capped.Current.Get(Resource.Pearl) == 7,
            "Any remaining reward must be lost when all inventories reach their caps.");

        var pendingReward = state.Copy();
        var pendingStock = pendingReward.players[pendingReward.active].resources;
        pendingStock[(int)Resource.Food] = pendingStock[(int)Resource.Iron] = 6;
        pendingStock[(int)Resource.Pearl] = 4;
        pendingReward.tasks.Clear();
        pendingReward.tasks.Add(Catalog.Gain(Resource.Any));
        pendingReward.tasks.Add(new Effect("card-actions",110,0,
            new Effect("card-row",2,110,Catalog.Cards[110].rows[2])));
        var avoidsOverflow = new Rules(pendingReward,resume:false,simplifyActions:true);
        Require(avoidsOverflow.Choices().Single().id == "resource:2",
            "A flexible reward must leave room for food and iron from a mandatory card row.");
        simulation.State.CopyFrom(pendingReward);
        Require(simulation.WriteMoves(moves) == 1 && moves[0].Id == "resource:2",
            "Search must omit allocations that would waste a mandatory reward.");
        avoidsOverflow.Apply("resource:2");
        avoidsOverflow.Apply("card-row:2");
        Require(avoidsOverflow.Current.resources.Take(3).SequenceEqual(new[] { 7,7,5 }),
            "The retained allocation must collect the full flexible and fixed rewards.");
        pendingReward.tasks[0] = Catalog.Gain(Resource.Any,2);
        Require(new Rules(pendingReward,resume:false,simplifyActions:true).Choices().Single().id == "resources:0:0:2",
            "A bundled allocation must also reserve room for the mandatory rewards.");
        pendingReward.tasks[0] = Catalog.Gain(Resource.Any);
        pendingStock[(int)Resource.Pearl] = 7;
        Require(new Rules(pendingReward,resume:false,simplifyActions:true).Choices().Count == 2,
            "Allocations must remain selectable when some later overflow is unavoidable.");
        pendingStock[(int)Resource.Pearl] = 4;
        pendingReward.tasks.Insert(1,Catalog.Do("warrior"));
        Require(new Rules(pendingReward,resume:false,simplifyActions:true).Choices().Count == 3,
            "Do not reserve capacity across a deployment that can spend resources.");
        pendingStock[(int)Resource.Food] = 3;
        pendingReward.yards[3] = 10;
        pendingReward.tasks[1] = new Effect("yard-reward",1,3);
        Require(new Rules(pendingReward,resume:false,simplifyActions:true).Choices().Single().id == "resource:2",
            "A mandatory yard reward must also reserve capacity before an earlier flexible gain.");

        var search = new CastleSearch(preset, 2, mergePositions:true, simplifyActions:true);
        state.tasks.Clear();
        state.tasks.Add(Catalog.Do("warrior"));
        resources[(int)Resource.Iron] = 2;
        resources[(int)Resource.Seal] = 4;
        simulation.State.CopyFrom(state);
        var legal = new Rules(state,resume:false,simplifyActions:true);
        count = simulation.WriteMoves(moves);
        Require(moves.Take(count).Select(move => move.Id).SequenceEqual(legal.Choices().Select(choice => choice.id)) &&
            moves.Take(count).Single(move => move.Id == "yard:1").Exchange.Iron == 1,
            "Search must retain the exact funded move and its payment.");
        search.Capture(legal.State);
        var fundedFinal = search.RolloutWeakDuel(new CastleMove("yard:1"),42,CancellationToken.None);
        Require(fundedFinal.Own >= 0 && fundedFinal.Opponent >= 0,"Funded actions must work in terminal simulations.");
        resources[0] = resources[1] = 7;
        resources[2] = 6;
        state.tasks.Clear();
        state.tasks.Add(Catalog.Gain(Resource.Any, 2));
        search.Capture(new Rules(state, resume:true, simplifyActions:true).State);
        var final = search.RolloutWeakDuel(new CastleMove("resources:0:0:1"), 42, CancellationToken.None);
        Require(final.Own >= 0 && final.Opponent >= 0, "Grouped rewards must work in terminal simulations.");
        Console.WriteLine("PASS analysis actions: single-resource or exact-coin overflow exchanges, exact payment exchanges and equivalent resource allocations.");
    }

    static void CheckAnalysisCourtierActions()
    {
        var game = Rules.NewGame(2, 42);
        while (game.State.phase == Phase.Draft)
            game.Apply(game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);
        game.Apply(game.Choices().First(choice => choice.id.StartsWith("place:") && choice.target == 7).id);
        var state = game.State;
        state.tasks.Clear();
        state.tasks.Add(Catalog.Do("courtier"));
        int existingRoom = Array.IndexOf(state.rooms, 107);
        if (existingRoom >= 0) state.rooms[existingRoom] = state.rooms[0];
        state.rooms[0] = 107;
        Rules.ReconstructPublicCardPools(state);

        var player = game.Current;
        Array.Clear(player.resources);
        player.resources[(int)Resource.Coin] = 2;
        player.resources[(int)Resource.Pearl] = 7;
        player.courtiers[0] = 1;
        state.players[1 - state.active].courtiers[0] = 0;
        var emptyGate = AnalysisRules();
        Require(emptyGate.Choices().Any(choice => choice.id == "audience") &&
            emptyGate.Choices().Any(choice => choice.id == "skip") &&
            emptyGate.Choices().Any(choice => choice.id == "climb:0:4"),
            "With an empty gate, the audience, skip and existing courtier promotions must coexist.");
        emptyGate.Apply("audience");
        Require(emptyGate.Choices().Select(choice => choice.id).ToHashSet().SetEquals(new[] {
                "climb:1:1", "climb:1:2", "climb:1:3", "climb:1:4", "climb:1:5", "skip" }),
            "After an audience at an empty gate, only the new courtier may climb, to either floor, in the simplified menu.");
        var ordinary = new Rules(state);
        ordinary.Apply("audience");
        Require(ordinary.Choices().Any(choice => choice.id == "climb:1:4") &&
            ordinary.Choices().Any(choice => choice.id == "climb:0:4"),
            "The default rules must still allow two-floor and existing-piece promotions after an audience.");

        player.courtiers[0] = 0;
        player.resources[(int)Resource.Coin] = 1;
        player.resources[(int)Resource.Pearl] = 1;
        player.resources[(int)Resource.Seal] = 3;
        var occupiedGate = AnalysisRules();
        var rootChoices = occupiedGate.Choices();
        Require(rootChoices.All(choice => choice.id != "audience") &&
            rootChoices.Single(choice => choice.id == "climb:0:1").exchange.Pearl == 1,
            "A gate courtier must be available for promotion with exact funding before the audience.");
        var deck = ReachRefill(occupiedGate);
        occupiedGate.ResolvePublicRefill(0);
        var choices = occupiedGate.Choices();
        Require(choices.Select(choice => choice.id).ToHashSet().SetEquals(new[] { "audience", "skip" }) &&
            choices.Single(choice => choice.id == "audience").exchange.Coins == 1,
            "After the refill the optional audience must still offer its exact coin exchange.");
        occupiedGate.ApplySimulation("audience", stopAtChance: true);
        Require(!occupiedGate.PendingChance && occupiedGate.Current.courtiers[1] == 0 &&
            occupiedGate.Current.Get(Resource.Seal) == 0 && occupiedGate.State.rooms[0] == deck[0] &&
            occupiedGate.State.stewardDeck.SequenceEqual(deck.Skip(1)) &&
            occupiedGate.Choices().Single().id == "confirm",
            "The refill and audience must each finish once.");

        var skipAudience = AnalysisRules();
        ReachRefill(skipAudience);
        skipAudience.ResolvePublicRefill(0);
        skipAudience.ApplySimulation("skip", stopAtChance: true);
        Require(!skipAudience.PendingChance && skipAudience.Current.courtiers[1] == -1 &&
            skipAudience.Current.Get(Resource.Seal) == 1 && skipAudience.State.rooms[0] == deck[0] &&
            skipAudience.Choices().Single().id == "confirm",
            "Skipping the audience must keep the unspent seal and the revealed card.");

        var savedBeforeAudience = AnalysisRules();
        ReachRefill(savedBeforeAudience);
        var savedTasks = savedBeforeAudience.State.tasks;
        (savedTasks[0], savedTasks[1]) = (savedTasks[1], savedTasks[0]);
        var reopened = new Rules(savedBeforeAudience.State, resume: false, simplifyActions: true,
            combineCardRewards: true, simplifyCourtierActions: true);
        Require(reopened.State.rooms[0] != 0 && reopened.State.stewardDeck.Count == deck.Length - 1 &&
            reopened.Choices().Any(choice => choice.id == "audience"),
            "A saved position with the old task order must reveal the pending card before offering the audience.");

        var skipPromotion = AnalysisRules();
        skipPromotion.Apply("skip:climb");
        Require(skipPromotion.Choices().Select(choice => choice.id).ToHashSet().SetEquals(new[] { "audience", "skip" }),
            "Skipping a promotion must allow recruiting alone or giving up the entire action.");
        skipPromotion.Apply("audience");
        Require(skipPromotion.Current.courtiers.Take(2).SequenceEqual(new[] { 0, 0 }) &&
            skipPromotion.State.rooms[0] == 107 && skipPromotion.Choices().Single().id == "confirm",
            "Recruiting without promotion must leave the existing courtier and room card in place.");

        var promotionState = state.Copy();
        promotionState.tasks.Clear();
        promotionState.tasks.Add(Catalog.Do("climb"));
        var promotionPlayer = promotionState.players[promotionState.active];
        promotionPlayer.courtiers = new[] { 1, 3, 4, 5, -1 };
        Array.Clear(promotionPlayer.resources);
        promotionPlayer.resources[(int)Resource.Pearl] = 7;
        var ordinaryPromotions = new Rules(promotionState).Choices().Where(choice => choice.id.StartsWith("climb:"))
            .Select(choice => choice.id).ToHashSet();
        var compactWeb = new Rules(promotionState, resume:false, simplifyActions:true, combineCardRewards:true,
            simplifyCourtierActions:true, collapseEquivalentCourtierChoices:true);
        var compactPromotions = compactWeb.Choices().Where(choice => choice.id.StartsWith("climb:"))
            .Select(choice => choice.id).ToHashSet();
        Require(ordinaryPromotions.Contains("climb:1:4") && ordinaryPromotions.Contains("climb:2:6:0") &&
            ordinaryPromotions.Contains("climb:3:6:0"),
            "Ordinary game rules must keep each courtier promotion individually selectable.");
        Require(compactPromotions.Contains("climb:0:4") && compactPromotions.Contains("climb:0:5") &&
            !compactPromotions.Contains("climb:1:4") && !compactPromotions.Contains("climb:1:5") &&
            compactPromotions.Contains("climb:2:6:0") && !compactPromotions.Contains("climb:3:6:0") &&
            compactPromotions.Count == 8 &&
            compactPromotions.Count(id => id.StartsWith("climb:0:6:")) == 3 &&
            compactPromotions.Count(id => id.StartsWith("climb:2:6:")) == 3,
            "Analysis must keep one route per target from each first- or second-floor group and preserve all floor-three favor choices.");
        Require(compactWeb.Choices().Single(choice => choice.id == "climb:0:4").label.StartsWith("一层家臣 →") &&
            compactWeb.Choices().Single(choice => choice.id == "climb:2:6:0").label.StartsWith("二层家臣 →"),
            "Compact promotion labels must name the floor without numbering courtiers.");

        var aiPromotions = new List<Choice>();
        var aiSimulation = new CastleSimulation(2, Program.Current("weak-2p"), useSeatPolicy:false);
        aiSimulation.State.CopyFrom(promotionState);
        aiSimulation.FillAnalysisChoices(aiPromotions);
        Require(aiPromotions.Where(choice => choice.id.StartsWith("climb:")).Select(choice => choice.id)
                .ToHashSet().SetEquals(compactPromotions),
            "The AI action list must use the same compact courtier promotion paths as web analysis.");
        var top = new CastleMove("climb:2:6:0");
        Require(CastleDuelTurn.RetainAlternative(promotionState, top, new CastleMove("climb:2:6:1")) &&
            CastleDuelTurn.RetainAlternative(promotionState, top, new CastleMove("climb:0:6:0")) &&
            !CastleDuelTurn.RetainAlternative(promotionState, top, new CastleMove("climb:3:6:0")),
            "Settlement must consider another favor or starting floor while ignoring equivalent pieces.");

        var gateState = promotionState.Copy();
        gateState.players[gateState.active].courtiers = new[] { 0, 0, 1, 3, 4 };
        var ordinaryGate = new Rules(gateState);
        Require(ordinaryGate.Choices().Any(choice => choice.id == "climb:1:1"),
            "Ordinary rules must still offer the second gate courtier for promotion.");
        var compactGate = new Rules(gateState, resume:false, simplifyActions:true, combineCardRewards:true,
            simplifyCourtierActions:true, collapseEquivalentCourtierChoices:true).Choices();
        var gatePromotions = compactGate.Where(choice => choice.id.StartsWith("climb:0:")).ToArray();
        Require(gatePromotions.Select(choice => choice.id).SequenceEqual(new[] {
                "climb:0:1", "climb:0:2", "climb:0:3", "climb:0:4", "climb:0:5" }) &&
            gatePromotions.All(choice => choice.label.StartsWith("城门家臣 →")) &&
            compactGate.All(choice => !choice.id.StartsWith("climb:1:")) &&
            compactGate.Any(choice => choice.id == "climb:2:4"),
            "Analysis must keep one gate courtier per destination and keep first-floor promotions separate.");
        aiSimulation.State.CopyFrom(gateState);
        aiSimulation.FillAnalysisChoices(aiPromotions);
        Require(aiPromotions.Select(choice => choice.id).SequenceEqual(compactGate.Select(choice => choice.id)),
            "The AI action list must also collapse equivalent gate courtier promotions.");

        var compactReplay = new Rules(promotionState, resume:false, simplifyActions:true, combineCardRewards:true,
            simplifyCourtierActions:true, collapseEquivalentCourtierChoices:true);
        var ordinaryReplay = new Rules(promotionState);
        compactReplay.ApplySimulation("climb:0:4", stopAtChance:true);
        ordinaryReplay.ApplySimulation("climb:0:4", stopAtChance:true);
        EqualPosition(compactReplay.State, ordinaryReplay.State);

        var ordinaryOrder = new Rules(state, resume: false, simplifyActions: true, combineCardRewards: true);
        Require(ordinaryOrder.Choices().Any(choice => choice.id == "audience"),
            "Existing rule modes must keep the audience in the original combined menu.");
        ordinaryOrder.ApplySimulation("climb:0:1", stopAtChance: true);
        ordinaryOrder.ApplySimulation("light:2", stopAtChance: true);
        Require(ordinaryOrder.PendingChance, "The default action order must still reveal a promoted room first.");
        ordinaryOrder.ResolvePublicRefill(0);
        Require(ordinaryOrder.Choices().Any(choice => choice.id == "audience"),
            "The original rules must still let the audience follow a refill.");

        player.resources[(int)Resource.Seal] = 1;
        Require(AnalysisRules().Choices().Any(choice => choice.id == "audience"),
            "An occupied gate must still allow an audience when no promotion can be paid for.");
        Console.WriteLine("PASS analysis courtier actions: compact promotions, one- and two-floor climbs after recruitment, refill before audience, exact exchanges and original rules.");

        Rules AnalysisRules() => new Rules(state, resume: false, simplifyActions: true, combineCardRewards: true,
            simplifyCourtierActions: true);

        static int[] ReachRefill(Rules rules)
        {
            var deck = rules.State.stewardDeck.ToArray();
            rules.ApplySimulation("climb:0:1", stopAtChance: true);
            Require(rules.Choices().Any(choice => choice.id == "light:2"),
                "The acquired room card must keep its light action.");
            rules.ApplySimulation("light:2", stopAtChance: true);
            Require(rules.PendingChance && rules.State.rooms[0] == 0 && rules.State.stewardDeck.SequenceEqual(deck) &&
                rules.State.tasks[1].kind == "courtier" && rules.Current.courtiers[1] == -1 &&
                rules.Current.Get(Resource.Seal) == 1,
                "The unknown refill must be the next task, with the audience still pending and unpaid.");
            return deck;
        }
    }

    static void CheckAnalysisStrategies()
    {
        var preset = Program.Current("weak-2p");
        var game = Rules.NewGame(2,1);
        var opening = new Random(1);
        while (game.State.phase != Phase.Playing || game.State.round != 3 || game.State.turn != 3)
        {
            var choices = game.Choices().Where(choice => !choice.id.StartsWith("trade:",StringComparison.Ordinal)).ToArray();
            game.Apply(choices[opening.Next(choices.Length)].id);
        }
        var first = new CastleMove("place:25:0");
        var standard = CastleSearch.ForAnalysis(preset,DuelGoal.Normal,DuelGoal.Normal);
        var lower = CastleSearch.ForAnalysis(preset,DuelGoal.Normal,DuelGoal.LowerRivalScore);
        var raise = CastleSearch.ForAnalysis(preset,DuelGoal.Normal,DuelGoal.RaiseOwnScore);
        var ownLower = CastleSearch.ForAnalysis(preset,DuelGoal.LowerRivalScore,DuelGoal.Normal);
        var ownRaise = CastleSearch.ForAnalysis(preset,DuelGoal.RaiseOwnScore,DuelGoal.Normal);
        var baseline = new CastleSearch(preset,2,mergePositions:true,simplifyActions:true);
        foreach (var search in new[] { standard, lower, raise, ownLower, ownRaise, baseline }) search.Capture(game.State);
        Require(standard.RolloutWeakDuel(first,42,default) == baseline.RolloutWeakDuel(first,42,default),
            "Normal analysis must preserve the existing weak rollout for both sides.");
        var denial = lower.RolloutWeakDuel(first,42,default);
        var gain = raise.RolloutWeakDuel(first,42,default);
        Require(denial.Own < gain.Own && gain.Opponent > denial.Opponent,
            "On the same late-game board and seed the two opponents must favor different continuations.");
        var ownFirst = new CastleMove("place:18:2");
        var ownDenial = ownLower.RolloutWeakDuel(ownFirst,42,default);
        var ownGain = ownRaise.RolloutWeakDuel(ownFirst,42,default);
        Require(ownDenial.Opponent < ownGain.Opponent && ownGain.Own > ownDenial.Own,
            "Own strategy must guide the current player's continuation after the selected move.");

        var snapshot = new CastleSimulation(2,preset,true);
        snapshot.State.CopyFrom(game.State);
        foreach (int root in new[] { 0, 1 })
        {
            snapshot.State.active = root;
            foreach (var (own, opponent, target, direction) in new[] {
                (DuelGoal.RaiseOwnScore,DuelGoal.LowerRivalScore,root,1),
                (DuelGoal.LowerRivalScore,DuelGoal.RaiseOwnScore,1-root,-1)
            })
            {
                var goals = new CastleAnalysisGoals(own,opponent,preset,true);
                goals.Capture(snapshot);
                var simulation = new CastleSimulation(2,preset,true,analysisGoals:goals);
                simulation.CopyFrom(snapshot);
                simulation.State.phase = Phase.Finished;
                var before = new double[2];
                var after = new double[2];
                simulation.Evaluate(before);
                simulation.State.players[1-target].resources[(int)Resource.Point] += 5;
                simulation.Evaluate(after);
                Require(after.SequenceEqual(before),"Both custom goals must ignore points outside their shared target.");
                simulation.State.players[target].resources[(int)Resource.Point] += 5;
                simulation.Evaluate(after);
                Require(Math.Sign(after[root]-before[root]) == direction && Math.Sign(after[1-root]-before[1-root]) == -direction,
                    "Both tree utilities must follow the chosen objectives for either starting seat.");
            }

            foreach (bool useForOwnSeat in new[] { true, false })
            {
                int target = useForOwnSeat ? root : 1-root;
                var goals = new CastleAnalysisGoals(useForOwnSeat ? DuelGoal.WinRate : DuelGoal.Normal,
                    useForOwnSeat ? DuelGoal.Normal : DuelGoal.WinRate,preset,true);
                goals.Capture(snapshot);
                var simulation = new CastleSimulation(2,preset,true,analysisGoals:goals);
                simulation.CopyFrom(snapshot);
                var baselineUtilities = new double[2];
                var winUtilities = new double[2];
                snapshot.Evaluate(baselineUtilities);
                simulation.Evaluate(winUtilities);
                Require(winUtilities.SequenceEqual(baselineUtilities),
                    "Win-rate analysis must keep the heuristic on an unfinished board.");

                simulation.State.phase = Phase.Finished;
                var score = new Score();
                simulation.Score(0,score);
                int firstScore = score.total;
                simulation.Score(1,score);
                int margin = firstScore-score.total;
                if (margin != 0)
                    simulation.State.players[margin > 0 ? 1 : 0].resources[(int)Resource.Point] += Math.Abs(margin);
                simulation.State.order[0] = 1-target;
                simulation.State.order[1] = target;

                simulation.Evaluate(winUtilities);
                Require(winUtilities[target] == -1 && winUtilities[1-target] == .25,
                    "Win-rate analysis must respect the terminal tiebreak and the other seat's goal.");
                simulation.State.players[target].resources[(int)Resource.Point]++;
                simulation.Evaluate(winUtilities);
                Require(winUtilities[target] == 1,"A one-point win must have full win utility.");
                simulation.State.players[target].resources[(int)Resource.Point] += 10;
                simulation.Evaluate(winUtilities);
                Require(winUtilities[target] == 1,"Extra points must leave the win utility at its winning value.");
            }
        }
        Console.WriteLine("PASS analysis strategies: normal play, both sides' rollouts and independent tree utilities.");
    }

    static void CheckGameActions()
    {
        var game = Rules.NewGame(2,42);
        while (game.State.phase == Phase.Draft)
            game.Apply(game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);
        game.Apply(game.Choices().First(choice => choice.id.StartsWith("place:") && choice.target == 7).id);
        var state = game.State;
        int actor = state.active;
        var stock = game.Current.resources;
        Array.Clear(stock,0,stock.Length);
        stock[(int)Resource.Seal] = 5;
        var preset = Program.Current("weak-2p");
        preset.SimplifyForSeat = seat => seat == actor;
        var planner = new CastleTurnPlan(2,preset,new CastlePositionKeys());
        var simulation = new CastleSimulation(2,preset);
        var buffer = new CastleMove[512];
        state.tasks.Clear();
        state.tasks.Add(Catalog.Gain(Resource.Seal,2));
        simulation.State.CopyFrom(state);
        Require(simulation.WriteMoves(buffer,pruneRewards:false) == 4 && simulation.WriteMoves(buffer) == 1,
            "The game AI must choose an isolated early seal reward greedily among the four allowed exchanges.");
        simulation.State.active = 1-actor;
        simulation.State.players[1-actor].resources[(int)Resource.Seal] = 5;
        int replies = simulation.WriteMoves(buffer,pruneRewards:false);
        Require(buffer.Take(replies).Any(move => move.Id == "trade:3") &&
            buffer.Take(replies).Any(move => move.Id == "claim-seals"),
            "The simulated opponent must still have the ordinary options.");
        Check("trade-claim:0:0:0:2","trade:3","trade:3");
        Check("trade-claim:0:1:0:0","trade:1");

        stock[0] = stock[1] = 7;
        stock[2] = 6;
        state.tasks[0] = Catalog.Gain(Resource.Any,2);
        Check("resources:0:0:1","resource:2","skip");

        stock[(int)Resource.Pearl] = 6;
        stock[(int)Resource.Iron] = 2;
        state.tasks[0] = Catalog.Do("warrior");
        Check("yard:1","trade:1","yard:1");
        Console.WriteLine("PASS game AI actions: greedy early rewards, unrestricted opponent replies and legal replay of compound actions.");

        void Check(string searchAction, params string[] expected)
        {
            var plan = new List<CastleMove> { new CastleMove(searchAction) };
            planner.ExpandGameActions(state,plan,stopAtChance:true,CancellationToken.None);
            Require(plan.Select(move => move.Id).SequenceEqual(expected),"Unexpected game AI commands for " + searchAction);
            var live = new Rules(state);
            foreach (var move in plan) live.Apply(move.Id);
        }
    }

    static void CheckGameDuelAnalysis()
    {
        const int seed = 907, samples = 16;
        var game = Rules.NewGame(2, 6157);
        while (game.State.phase == Phase.Draft) game.Apply(game.Choices()[0].id);
        var engine = CastleSearch.ForGame(Program.Current("weak-2p"), 2);
        var plan = new List<CastleMove>();
        var repeated = new List<CastleMove>();
        string original = Encode(game.State);
        engine.Capture(game.State);
        engine.PlanTurn(seed, plan, iterations:samples, milliseconds:0);
        Require(engine.CompletedIterations == samples && engine.EndgameAlgorithm == "analysis-ismcts" &&
            plan.Count > 0 && game.Choices().Any(choice => choice.id == plan[0].Id),
            "The game weak duel did not use its full analysis sample budget for a legal placement.");
        Require(Encode(game.State) == original, "The weak duel analysis modified live rules.");

        var altered = game.State.Copy();
        altered.stewardDeck.Reverse();
        altered.diplomatDeck.Reverse();
        for (int i = 0; i < altered.upcomingDice.Count; i++) altered.upcomingDice[i] = 7 - altered.upcomingDice[i];
        altered.random ^= 0x19fead;
        engine.Capture(altered);
        engine.PlanTurn(seed, repeated, iterations:samples, milliseconds:0);
        Require(engine.CompletedIterations == samples && plan.SequenceEqual(repeated),
            "Hidden future dice, card order or RNG changed the game weak duel plan.");

        engine.Capture(game.State);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            engine.PlanTurn(seed, repeated, timeout.Token, iterations:4096, milliseconds:1);
        Require(engine.CompletedIterations < 4096 && repeated.Count > 0 &&
            game.Choices().Any(choice => choice.id == repeated[0].Id),
            "The game weak duel did not return a legal move within the match search budget.");

        // A room reveal can interrupt a plan without ending the acting seat's turn.
        game.Apply(game.Choices().First(choice => choice.id.StartsWith("place:")).id);
        int actor = game.State.active;
        var player = game.Current;
        player.lanternCards.Add(player.actionCard);
        player.lantern.Add(Catalog.Cards[player.actionCard].back.Copy());
        player.actionCard = game.State.rooms[0];
        game.State.rooms[0] = 0;
        Array.Clear(player.resources, 0, 3);
        game.State.tasks.Clear();
        game.State.tasks.Add(new Effect("reveal-room", 1, 0));
        game.State.tasks.Add(Catalog.Gain(Resource.Any, 2));

        engine.Capture(game.State);
        engine.PlanTurn(seed, plan, iterations:samples, milliseconds:0);
        Require(plan.Count == 1 && plan[0].Is("reveal-room"), "The weak duel plan crossed a card reveal.");
        game.Apply(plan[0].Id);
        Require(game.State.rooms[0] != 0 && game.State.active == actor, "The fixture did not reveal a card in the same turn.");

        engine.Capture(game.State);
        engine.PlanTurn(seed, plan, iterations:samples, milliseconds:0);
        Require(plan.Count >= 2 && plan[0].Is("resource") && plan[1].Is("resource"),
            "The game weak duel did not expand the combined reward after the reveal.");
        foreach (var move in plan) game.Apply(move.Id);
        Require(game.State.players[actor].resources.Take(3).Sum() == 2,
            "The expanded weak duel plan did not settle both resources.");
        Console.WriteLine("PASS game weak duel analysis: fixed samples, public observation, time cap, and legal replanning after a reveal.");
    }

    static void CheckGameDuelCardRewards()
    {
        var game = Rules.NewGame(2, 6157);
        while (game.State.phase == Phase.Draft) game.Apply(game.Choices()[0].id);
        var opening = game.State.Copy();
        int seat = opening.active;
        int cardRoom = Array.IndexOf(opening.rooms, 110);
        if (cardRoom >= 0) opening.rooms[cardRoom] = opening.rooms[0];
        int cardInDeck = opening.stewardDeck.IndexOf(110);
        if (cardInDeck >= 0) opening.stewardDeck[cardInDeck] = opening.rooms[0];
        opening.rooms[0] = 110;
        var right = game.Ends().Where(die => !game.IsLow(die)).OrderByDescending(die => die.value).First();
        opening.roomColors[0] = opening.roomColors[2] = right.color;
        opening.roomColors[1] = (right.color + 1) % 3;
        var stock = opening.players[seat].resources;
        stock[(int)Resource.Food] = stock[(int)Resource.Iron] = 6;
        stock[(int)Resource.Pearl] = 4;
        stock[(int)Resource.Coin] = 7;
        stock[(int)Resource.Seal] = 0;
        string placement = $"place:{right.id}:0";

        var web = new Rules(opening, resume:false, simplifyActions:true, combineCardRewards:true);
        web.Apply(placement);
        Require(web.Choices().Single().id == "resource:2",
            "The combined card reward must reserve food and iron capacity for the fixed row.");
        web.Apply("resource:2");
        web.Apply("confirm");

        var preset = Program.Current("weak-2p");
        var planner = new CastleTurnPlan(2,preset,new CastlePositionKeys(),combineCardRewards:true);
        var plan = new List<CastleMove> { new(placement), new("resource:2"), new("confirm") };
        planner.ExpandGameActions(opening,plan,stopAtChance:true,CancellationToken.None);
        var live = new Rules(opening);
        foreach (var move in plan) live.Apply(move.Id);
        Require(plan.Count(move => move.Is("card-row")) == 2, "The planned placement must replay both card rows.");
        EqualPosition(live.State,web.State);

        var search = CastleSearch.ForGame(preset,2);
        game = new Rules(opening);
        game.Apply(placement);
        Require(game.State.tasks[0].kind == "card-actions", "The live rules must offer the individual card rows.");
        search.Capture(game.State);
        search.PlanTurn(907,plan,iterations:16,milliseconds:0);
        Require(search.CompletedIterations == 0 && plan.Count(move => move.Is("card-row")) == 2,
            "The weak AI should see only the forced allocation of the already pending pair.");
        foreach (var move in plan) game.Apply(move.Id);
        EqualPosition(game.State,web.State);

        var final = opening.Copy();
        final.round = State.RoundCount;
        final.turn = 5;
        final.placed = true;
        final.upcomingDice.Clear();
        Array.Clear(final.players[seat].resources);
        Array.Clear(final.players[1-seat].resources);
        final.players[1-seat].resources[(int)Resource.Point] = 3;
        final.players[1-seat].resources[(int)Resource.Influence] = 1;
        for (int resource = 0; resource < 3; resource++) final.players[seat].resources[resource] = 3;
        final.tasks.Add(new Effect("card-actions",110,0,
            new Effect("card-row",0,110,Catalog.Gain(Resource.Any,2)),
            new Effect("card-row",2,110,Catalog.All(Catalog.Gain(Resource.Iron),Catalog.Gain(Resource.Any)))));
        web = new Rules(final,resume:false,simplifyActions:true,combineCardRewards:true);
        Require(web.Choices().Count > 1 && web.Choices().Any(choice => choice.id == "resources:0:3:0"),
            "The last-hand fixture must present both winning and losing resource allocations.");
        web.Apply("resources:0:3:0");
        web.Apply("confirm");
        Require(web.Scores()[0].player == seat, "The selected exact allocation must win the last hand.");
        search.Capture(final);
        search.PlanTurn(907,plan,iterations:32,milliseconds:0);
        Require(search.PublicWinProbability == 1 && search.CompletedIterations == 0 &&
            plan.Count(move => move.Is("card-row")) == 2 &&
            plan.Count(move => move.Id == "resource:1") == 3,
            "The game weak AI must replay the exact winning allocation across both rows.");
        live = new Rules(final);
        foreach (var move in plan) live.Apply(move.Id);
        EqualPosition(live.State,web.State);
        Console.WriteLine("PASS game weak duel card rewards: placement, pending reward, and a winning last-hand allocation.");
    }

    static void CheckGameDuelOpening()
    {
        var game = Rules.NewGame(2,71039);
        var search = CastleSearch.ForGame(Program.Current("weak-2p"),2);
        var plan = new List<CastleMove>();
        int firstChooser = game.State.active;
        int firstChoices = game.Choices().Count(choice => choice.id.StartsWith("draft:"));
        Require(firstChoices == 3, "The opening fixture must offer three different draft choices.");
        search.Capture(game.State);
        search.PlanTurn(75,plan,iterations:firstChoices * 2,milliseconds:0);
        Require(search.CompletedIterations == firstChoices * 2 && plan[0].Is("draft") &&
            plan[^1].Is("confirm") && plan.Count(move => move.Is("confirm")) == 1,
            "The first draft must settle its own choice and leave the next player to draft.");
        foreach (var move in plan)
        {
            Require(game.State.active == firstChooser, "The first draft crossed seats.");
            game.Apply(move.Id);
        }

        int placingSeat = game.State.active;
        Require(game.State.phase == Phase.Draft && placingSeat != firstChooser &&
            game.State.order[0] == placingSeat, "The second drafter must place first.");
        search.Capture(game.State);
        search.PlanTurn(75,plan,iterations:8,milliseconds:0);
        int confirmation = plan.FindIndex(move => move.Is("confirm"));
        Require(search.CompletedIterations == 8 && plan[0].Is("draft") && confirmation > 0 &&
            plan.Skip(confirmation+1).Count(move => move.Is("place")) == 1 && plan[^1].Is("confirm"),
            "The last draft must choose its pair together with its first placement.");
        foreach (var move in plan)
        {
            Require(game.State.active == placingSeat, "The second draft crossed seats.");
            game.Apply(move.Id);
        }
        Require(game.State.phase == Phase.Playing && game.State.turn == 1,
            "The last draft and placement plan must finish the first hand.");
        Console.WriteLine("PASS game weak duel opening: paired samples and joint last draft with first placement.");
    }

    static void CheckGameDuelOpeningSettlementOrder()
    {
        var game = Rules.NewGame(2,42);
        var preset = Program.Current("weak-2p");
        for (int hand = 1; hand <= 5; hand++)
        {
            while (!CastleDuelTurn.AtPlacement(game.State) || CastleDuelTurn.Hand(game.State) < hand)
                game.Apply(game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);

            var heuristic = FirstPlacement(game.State, 0);
            var settlement = FirstPlacement(game.State, 1);
            Require(settlement.Is("place") && !settlement.Equals(heuristic) &&
                game.Choices().Any(choice => choice.id == settlement.Id),
                $"Hand {hand} must sample the legal placement promoted by settling the whole turn.");

            var reordered = game.State.Copy();
            reordered.stewardDeck.Reverse();
            reordered.diplomatDeck.Reverse();
            reordered.upcomingDice.Reverse();
            reordered.random ^= 0x19fead;
            Require(settlement.Equals(FirstPlacement(reordered, 1)),
                $"Unrevealed cards or dice changed the placement order on hand {hand}.");
        }
        Console.WriteLine("PASS game weak duel opening settlement order: legal placements and public information on hands 1–5.");

        CastleMove FirstPlacement(State state, int samples)
        {
            var tree = new CastleAnalysisTree(state, preset, DuelGoal.WinRate, DuelGoal.WinRate, 75, 71);
            var moves = new List<CastleMove>();
            Require(tree.PlanGame(moves, samples, long.MaxValue, 1, default, out _) == samples,
                "The placement-order fixture did not complete the requested samples.");
            return moves.Single();
        }
    }

    static void CheckGameDuelSubactionPlans()
    {
        var game = Rules.NewGame(2,71039);
        while (game.State.phase == Phase.Draft)
            game.Apply(game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);
        var state = game.State.Copy();
        state.placed = true;
        state.gardens = new[] {1,6,2,7,3,8};
        var player = state.players[state.active];
        Array.Clear(player.resources);
        player.resources[(int)Resource.Food] = 1;

        var search = CastleSearch.ForGame(Program.Current("weak-2p"),2);
        var plan = new List<CastleMove>();
        var gardeners = state.Copy();
        gardeners.tasks.Add(new Effect("order",1,0,Catalog.Do("gardener")));
        CheckBoundary(gardeners,new[]{"effect:0"},new[]{"effect:0"},new[]{"garden:1","garden:3","skip"},"garden");

        var reward = state.Copy();
        reward.phase = Phase.RoundEnd;
        reward.turn = 6;
        reward.players[reward.active].gardeners[0] = 1;
        reward.players[reward.active].gardeners[1] = 3;
        reward.tasks.Add(new Effect("round-gardens",1,0,new Effect("garden-repeat",1,1),new Effect("garden-repeat",1,3)));
        CheckBoundary(reward,new[]{"round-garden:1","round-garden:3"},new[]{"round-garden:3","round-garden:1"},
            new[]{"resources:2:0:0","resources:1:1:0","resources:1:0:1","resources:0:2:0","resources:0:1:1",
                "resources:0:0:2"},"resource");
        Console.WriteLine("PASS game weak duel subactions: collect garden coins first and replan unsampled gardener and resource decisions.");

        void CheckBoundary(State root, string[] liveChoices, string[] forced, string[] choices, string firstMove)
        {
            var live = new Rules(root);
            Require(live.Choices().Select(choice => choice.id).SequenceEqual(liveChoices),
                "Live rules did not offer the expected choices before the AI plan.");
            search.Capture(live.State);
            search.PlanTurn(75,plan,iterations:0,milliseconds:0);
            Require(search.CompletedIterations == 0 && plan.Select(move => move.Id).SequenceEqual(forced),
                "The zero-sample AI plan did not settle its forced actions before the unsampled choice.");
            foreach (var move in plan) live.Apply(move.Id);
            var analysis = new Rules(live.State,resume:false,simplifyActions:true,combineCardRewards:true);
            Require(analysis.Choices().Select(choice => choice.id).SequenceEqual(choices),
                "The subaction must expose all legal alternatives for analysis.");

            search.Capture(live.State);
            search.PlanTurn(75,plan,iterations:8,milliseconds:0);
            Require(search.CompletedIterations == 8 && plan.Count > 0 &&
                (plan[0].Is(firstMove) || firstMove == "garden" && plan[0].Is("skip")),
                "The next plan must search and select a legal subaction.");
            Require(live.Choices().Any(choice => choice.id == plan[0].Id),"The selected subaction must be legal in the game.");
        }
    }

    static void CheckGameDuelEndgameReveal()
    {
        var state = Rules.NewGame(2,6157).State.Copy();
        state.phase = Phase.Playing;
        state.round = State.RoundCount;
        state.turn = 5;
        state.active = 0;
        state.placed = true;
        state.upcomingDice.Clear();
        state.rooms[0] = 0;
        state.rooms[1] = 102;
        state.rooms[2] = 110;
        Array.Fill(state.roomColors,1);
        state.roomColors[1] = 0;
        // Card 112 awards the point that ties the score. Card 107 cannot be paid for.
        foreach (var player in state.players) Array.Clear(player.resources);
        state.players[0].resources[(int)Resource.Food] = 7;
        state.players[0].resources[(int)Resource.Influence] = 1;
        state.players[1].resources[(int)Resource.Point] = 3;
        Rules.ReconstructPublicCardPools(state);
        state.players[0].lanternCards.AddRange(state.stewardDeck.Where(card => card != 107 && card != 112));
        Rules.ReconstructPublicCardPools(state);
        Require(state.stewardDeck.SequenceEqual(new[] {107,112}),
            "The last-hand fixture must have exactly two possible public refills.");
        state.tasks.Add(Catalog.Gain(Resource.Any));
        state.tasks.Add(new Effect("refill-room",1,0));
        state.tasks.Add(new Effect("tile-red"));

        var search = CastleSearch.ForGame(Program.Current("weak-2p"),2);
        var plan = new List<CastleMove>();
        var reordered = state.Copy();
        reordered.stewardDeck.Reverse();
        reordered.random ^= 0x19fead;
        CastleMove first = default;
        foreach (var liveState in new[] {state,reordered})
        {
            bool getsWinningRefill = liveState.stewardDeck[0] == 112;
            search.Capture(liveState);
            search.PlanTurn(71,plan,iterations:32,milliseconds:0);
            Require(search.PublicWinProbability == .5 && search.CompletedIterations == 0,
                "The exact game search must average both public refills and honor the final tiebreak.");
            Require(plan.Count == 1 && plan[0].Is("resource"),
                "The exact public plan must stop at the reveal.");
            if (first.Id == null) first = plan[0];
            else Require(first.Equals(plan[0]), "An unrevealed refill changed the exact plan.");

            var replay = new Rules(liveState);
            replay.Apply(plan[0].Id);
            Require(replay.State.rooms[0] == (getsWinningRefill ? 112 : 107),
                "The live action must reveal the actual next card.");
            search.Capture(replay.State);
            search.PlanTurn(71,plan,iterations:32,milliseconds:0);
            foreach (var move in plan) replay.Apply(move.Id);
            Require(replay.State.phase == Phase.Finished &&
                (replay.Scores()[0].player == 0) == getsWinningRefill,
                "After the reveal, the exact plan must achieve the appropriate final winner.");
        }
        Console.WriteLine("PASS game weak duel exact endgame: public chances, tiebreak, and legal reveal boundary.");
    }

    static void CheckFinalDuelExchanges()
    {
        var game = Rules.NewGame(2,42);
        var weak = Program.Current("weak-2p");
        var strong = Program.Current("strong-2p");
        var plan = new List<CastleMove>();
        for (int turn = 4; turn <= 5; turn++)
        {
            while (game.State.round != State.RoundCount || game.State.turn != turn ||
                !game.State.placed || game.State.tasks.Count != 0)
                game.Apply(game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);

            foreach (var preset in new[] { weak, strong })
            {
                var search = new CastleSearch(preset,2);
                Check(search,2,0,0,4,1,1,0);
                Check(search,1,2,0,4,1,0,1);
                Check(search,1,0,0,4,1,2,0);
                Check(search,5,0,0,4,1,2,0);
                Check(search,1,0,1,4,0,0,0);
                Check(search,1,0,0,3,0,0,0);
                Check(search,2,2,0,4,2,1,1);
                Check(search,2,2,3,4,1,1,1);
                Check(search,2,2,1,4,1,1,1);
                Check(search,2,2,0,5,1,1,1);
                Check(search,2,0,1,4,0,0,0);
            }
            game.Apply("confirm");
        }
        Console.WriteLine("PASS final duel exchanges: hands 17 and 18 settle automatically in one confirmation for human, strong and weak AI, and web analysis.");

        void Check(CastleSearch search, int food, int iron, int coins, int seals, int gain, int gainedFood, int gainedIron)
        {
            var live = new Rules(game.State);
            int seat = live.State.active;
            var p = live.Current;
            p.resources[(int)Resource.Food] = food;
            p.resources[(int)Resource.Iron] = iron;
            p.resources[(int)Resource.Pearl] = 7;
            p.resources[(int)Resource.Coin] = coins;
            p.resources[(int)Resource.Seal] = seals;
            int before = live.Scores().Single(score => score.player == seat).total;
            var preview = new Score();
            live.ScorePlayer(seat,preview,previewConfirmation:true);
            Require(preview.total == before+gain && p.Get(Resource.Seal) == seals,
                "The score preview must include the automatic exchange without spending any seals.");

            var analysis = new Rules(live.State,resume:false,simplifyActions:true);
            Require(live.Choices().Single().id == "confirm" && analysis.Choices().Single().id == "confirm",
                "Confirmation must be the only action at the final settlement.");
            search.Capture(live.State);
            search.PlanTurn(42,plan,iterations:32,milliseconds:0);
            Require(plan.Count == 1 && plan[0].Is("confirm"),"The AI must settle the exchange in one confirmation.");
            var changes = live.Apply("confirm");
            analysis.Apply("confirm");
            EqualPosition(live.State,analysis.State);
            int spent = 2*(gainedFood+gainedIron);
            Require(p.Get(Resource.Food) == food+gainedFood && p.Get(Resource.Iron) == iron+gainedIron &&
                p.Get(Resource.Coin) == coins && p.Get(Resource.Seal) == seals-spent &&
                changes.Count == (spent > 0 ? 1 : 0) + (gainedFood > 0 ? 1 : 0) + (gainedIron > 0 ? 1 : 0),
                "Confirmation must report every resource change from the selected exchange.");
            Require(live.Scores().Single(score => score.player == seat).total == before+gain,
                "The chosen final exchange must improve the actual rule score by the expected amount.");
        }
    }

    static void CheckDuelDraftSearch()
    {
        var preset=Program.Current("strong-2p");
        var engine=CastleSearch.ForGame(preset,2);
        var game=Rules.NewGame(2,71039);
        var plan=new List<CastleMove>();
        int firstChooser=game.State.active;
        engine.Capture(game.State);
        Require(engine.DuelTime(null,false)==300000 && engine.DuelTime(3000,false)==3000,
            "The first draft must use the full duel budget and honor explicit limits.");
        engine.PlanTurn(75,plan,milliseconds:3000);
        Require(engine.EndgameAlgorithm=="duel-draft" && engine.CompletedIterations==0 && engine.EndgameDepth==12 &&
            engine.DuelStats.PriorCandidates==3 && engine.DuelStats.PriorScoredRoots==3 &&
            plan[0].Is("draft") && plan[^1].Is("confirm") && plan.Count(move=>move.Is("confirm"))==1,
            "The first draft did not compare all three starting pairs and stop at its own confirmation.");
        foreach (var move in plan)
        {
            Require(game.State.active==firstChooser && game.State.phase==Phase.Draft,"The first draft crossed seats.");
            game.Apply(move.Id);
        }

        int firstPlayer=game.State.active;
        Require(firstPlayer!=firstChooser && firstPlayer==game.State.order[0],"Unexpected duel draft order.");
        engine.Capture(game.State);
        Require(engine.DuelTime(null,false)==300000,"The final draft did not use the first hand's budget.");
        engine.PlanTurn(75,plan,milliseconds:2000);
        var combined=plan.ToArray();
        int confirm=Array.FindIndex(combined,move=>move.Is("confirm"));
        Require(engine.EndgameAlgorithm=="duel-draft-first-hand" && engine.CompletedIterations==0 &&
            engine.DuelStats.PriorCandidates==CastleDuelPrior.SearchWidth &&
            engine.DuelStats.PriorScoredRoots==CastleDuelPrior.SearchWidth && combined[0].Is("draft") &&
            confirm>0 && combined.Take(confirm).All(move=>!move.Is("place")) &&
            combined.Skip(confirm+1).Count(move=>move.Is("place"))==1 && combined[^1].Is("confirm"),
            "The final draft and first placement were not scored as a combined decision.");
        var resumed=new Rules(game.State.Copy());
        resumed.Apply(combined[0].Id);
        engine.Capture(resumed.State);
        engine.PlanTurn(75,plan,milliseconds:1);
        Require(plan.All(move=>!move.Is("draft")) && plan.Any(move=>move.Is("place")) &&
            engine.DuelStats.PriorCandidates==5,
            "Resuming after the final draft did not use the five-placement first hand.");
        foreach (var move in plan) resumed.Apply(move.Id);
        foreach (var move in combined)
        {
            Require(game.State.active==firstPlayer,"The combined draft and placement crossed seats.");
            game.Apply(move.Id);
        }
        Require(CastleDuelTurn.Hand(game.State)==2 && CastleDuelTurn.Hand(resumed.State)==2,
            "The combined plan did not finish the first hand.");
        Console.WriteLine("PASS duel draft: all three opening pairs, shared first-hand plan, and save continuation.");
    }

    static void CheckDuelSearch()
    {
        var preset=Program.Current("strong-2p");
        if (preset.duelSearchMilliseconds==0) return;
        var round=new CastleDuelTurn(preset);
        var state=Rules.NewGame(2,71039);
        while (state.State.phase==Phase.Draft)
            state.Apply(state.Choices().First(choice=>!choice.id.StartsWith("trade:")).id);
        var placements=new List<CastleDuelTurn.Placement>();
        var simulation=new CastleSimulation(2,preset);
        var moves=new List<CastleMove>();
        var engine=new CastleSearch(preset,2);
        for (int target=1; target<=15; target++)
        {
            while (!CastleDuelTurn.AtPlacement(state.State) || CastleDuelTurn.Hand(state.State)<target)
            {
                var place=default(CastleDuelTurn.Placement);
                if (CastleDuelTurn.AtPlacement(state.State))
                {
                    round.Rank(state.State,preset.DuelPolicy,placements);
                    place=placements[0];
                }
                round.Settle(state.State,place,simulation,false,moves,default);
                foreach (var move in moves) state.Apply(move.Id);
                EqualPosition(state.State,simulation.State);
            }
            engine.Capture(state.State);
            Require(engine.DuelTime(null,false)==300_000 && engine.DuelTime(6000,false)==6000 &&
                engine.DuelTime(null,true)==0,
                $"Hand {target} did not use the shared duel budget.");
            if (target<=4)
            {
                int expectedWidth=target<=2 ? 5 : CastleDuelPrior.SearchWidth;
                Require(preset.DuelOpeningWidth(target)==expectedWidth,"Unexpected opening placement width.");
                round.Rank(state.State,null,placements,DuelOrdering.Heuristic);
                engine.PlanTurn(75,moves,milliseconds:1);
                var openingStats=engine.DuelStats;
                var placement=moves.Find(move=>move.Is("place"));
                Require(engine.EndgameAlgorithm=="duel-opening-prior" && engine.CompletedIterations==0 &&
                    openingStats.Passes==0 && openingStats.PriorCandidates==Math.Min(expectedWidth,placements.Count) &&
                    openingStats.PriorScoredRoots<=openingStats.PriorCandidates &&
                    placements.Take(expectedWidth).Any(move=>move.Move.Equals(placement)),
                    $"Hand {target} did not choose directly from the opening prior.");
                var saved=new Rules(state.State.Copy());
                foreach (var move in moves.TakeWhile(move=>!move.Is("confirm"))) saved.Apply(move.Id);
                Require(moves[^1].Is("confirm"),"The opening prior returned an incomplete plan.");
                engine.Capture(saved.State);
                engine.PlanTurn(75,moves,milliseconds:1);
                foreach (var move in moves) saved.Apply(move.Id);
                Require(engine.EndgameAlgorithm=="duel-opening-prior" && engine.DuelStats.PriorScoredRoots==0 &&
                    CastleDuelTurn.Hand(saved.State)==target+1,"The opening prior did not settle a saved hand.");
            }
            else
            {
                engine.PlanTurn(75,moves,milliseconds:1);
                var quickStats=engine.DuelStats;
                Require(quickStats?.PriorCandidates is >0 and <=CastleDuelPrior.CandidateCount && moves[^1].Is("confirm") &&
                    (engine.EndgameAlgorithm=="duel-prior" || quickStats.ReplyWidth==5 &&
                        engine.EndgameAlgorithm==(target<=10 ? "duel-anchor" : "duel-terminal")),
                    $"Hand {target} did not use the five-placement prior and candidate search.");
            }
            bool anchor=target<=12;
            var search=new CastleDuelSearch(preset,preset.DuelPolicy,anchor ? preset.DuelValue : null);
            Require(search.TryPlan(state.State,moves,long.MaxValue,default,anchor,1,1) &&
                search.CompletedDepth==(anchor ? 13 : 19)-target && Math.Abs(search.Value)<=1,
                "Duel search missed the requested value boundary.");
            var completed=moves.ToArray();
            Require(!search.TryPlan(state.State,moves,0,default,anchor,1,1) && moves.SequenceEqual(completed),
                "An expired duel search replaced the fallback plan.");
            var replay=new Rules(state.State.Copy());
            foreach (var move in moves) replay.Apply(move.Id);
            Require(moves[^1].Is("confirm") && replay.State.turn!=state.State.turn,
                "Duel search returned an incomplete turn.");
            if (target==6)
            {
                var runs=new CastleDuelSearch(preset,preset.DuelPolicy,preset.DuelValue,DuelOrdering.Diverse);
                Require(runs.TryPlan(state.State,moves,long.MaxValue,default,true,1,3,softStop:0) &&
                    runs.Stats().Passes==1 && runs.Stats().RootWidth==1 && runs.Stats().FirstAction>=0,
                    "Soft stop did not retain the first completed duel pass.");
                var mcts=new CastleDuelMcts(preset,runs.BoundaryValue,DuelOrdering.Diverse);
                round.Rank(state.State,preset.DuelPolicy,placements,DuelOrdering.Diverse);
                var shortlist=new[]{placements[1]};
                Require(mcts.TryPlan(state.State,moves,long.MaxValue,long.MaxValue,default,true,2,1,16,shortlist) &&
                    mcts.CompletedIterations==16 && moves.Find(move=>move.Is("place")).Equals(shortlist[0].Move),
                    "Candidate MCTS did not search the supplied root shortlist to the value boundary.");
                var mctsReplay=new Rules(state.State.Copy());
                foreach (var move in moves) mctsReplay.Apply(move.Id);
                var mctsPlan=moves.ToArray();
                Require(CastleDuelTurn.Hand(mctsReplay.State)==7 && moves[^1].Is("confirm") &&
                    !mcts.TryPlan(state.State,moves,0,0,default,true,2,1,16,shortlist) && moves.SequenceEqual(mctsPlan),
                    "Candidate MCTS must settle the turn and preserve the fallback if no rollout completes.");
            }
            if (target is 7 or 9 or 10 or 11 || target==12 && preset.duelSelfishPrior)
            {
                bool terminal=preset.duelMidgameMilliseconds>0 && target>=11;
                engine.Capture(state.State);
                engine.PlanTurn(75,moves,milliseconds:terminal && target<12 ? 2000 : 12000);
                var stats=engine.DuelStats;
                if ((target==7 || terminal) && preset.duelSelfishPrior && engine.EndgameAlgorithm=="duel-prior")
                {
                    Require(stats.Passes==0 && stats.PriorCandidates>0 &&
                        stats.PriorScoredRoots<=CastleDuelPrior.SearchWidth && moves[^1].Is("confirm"),
                        "A timed-out midgame search did not retain a legal shortlist plan.");
                }
                else
                {
                    Require(engine.EndgameAlgorithm==(terminal ? "duel-terminal" : "duel-anchor") &&
                        engine.EndgameDepth==(terminal ? 19 : 13)-target && stats.ReplyWidth==5,
                        "The midgame hand did not use the requested boundary and reply width.");
                    if (preset.duelSelfishPrior)
                    {
                        Require(stats.PriorCandidates>0 && stats.PriorCandidates<=CastleDuelPrior.CandidateCount &&
                            stats.RootWidth==stats.PriorCandidates && stats.PriorScoredRoots<=CastleDuelPrior.SearchWidth,
                            "The boundary alpha-beta pass did not search the complete root shortlist.");
                    }
                }
                if (target==12 && preset.duelSelfishPrior && stats.PriorScoredRoots==CastleDuelPrior.SearchWidth)
                    CheckDuelTerminalPrior(preset,state.State,moves,stats);
            }
            if (target==12)
            {
                var fullPreset=Program.Current("strong-2p");
                if (fullPreset.duelSelfishPrior)
                {
                    var fullEngine=new CastleSearch(fullPreset,2);
                    fullEngine.Capture(state.State);
                    fullEngine.PlanTurn(75,moves,milliseconds:1);
                    Require(fullEngine.DuelStats?.PriorCandidates>0 && moves[^1].Is("confirm"),
                        "The twelfth hand did not prepare a legal shortlist for candidate search.");
                }
                round.Rank(state.State,preset.DuelPolicy,placements);
                round.Settle(state.State,placements[0],simulation,false,moves,default);
                var placed=new Rules(state.State.Copy());
                foreach (var move in moves.TakeWhile(move=>!move.Is("confirm"))) placed.Apply(move.Id);
                if (fullPreset.duelMidgameMilliseconds>0)
                {
                    var savedHand=new CastleSearch(fullPreset,2);
                    savedHand.Capture(placed.State);
                    savedHand.PlanTurn(75,moves,milliseconds:1);
                    Require(savedHand.DuelStats!=null && moves[^1].Is("confirm"),
                        "A saved twelfth hand did not use staged terminal search.");
                }
                CheckDuelBoundaryProof(preset,placed.State);
            }
        }
        var withoutPrior=preset.Copy();
        withoutPrior.duelSelfishPrior=false;
        var fallbackEngine=new CastleSearch(withoutPrior,2);
        fallbackEngine.Capture(state.State);
        fallbackEngine.PlanTurn(75,moves,iterations:32,milliseconds:1);
        Require(fallbackEngine.EndgameAlgorithm=="duel-mcts" && fallbackEngine.DuelStats.Passes==0 && moves[^1].Is("confirm"),
            "Duel search did not preserve a legal fallback after exhausting its first-pass budget.");
        engine.Capture(state.State);
        engine.PlanTurn(75,moves,iterations:32,milliseconds:2500);
        Require(engine.EndgameAlgorithm=="duel-terminal" && engine.EndgameDepth==4 &&
            engine.DuelStats.FallbackMilliseconds==0,
            "The duel preset did not route to terminal search.");
        foreach (var move in moves) state.Apply(move.Id);
        Require(CastleDuelTurn.Hand(state.State)==16,"Duel plan did not reach the next hand.");
        if (preset.duelSelfishPrior)
        {
            var prior=new CastleDuelPrior(preset);
            var priorPlan=new List<CastleMove>();
            Require(prior.TryRank(state.State,placements,priorPlan,long.MaxValue,default) &&
                placements.Count==5 && placements.Select(move=>move.Move.ActionIndex).Distinct().Count()==5,
                "Selfish search did not rank five distinct endgame candidates.");
            var shortlist=placements.Select(move=>move.Move.Id).ToArray();
            var bestPlan=priorPlan.ToArray();
            Require(bestPlan.First(move=>move.Is("place")).Id==shortlist[0] && bestPlan[^1].Is("confirm"),
                "The provisional plan did not come from the highest-ranked prior candidate.");
            var alphaBeta=new CastleDuelSearch(preset,preset.DuelPolicy,preset.DuelValue);
            Require(!alphaBeta.TryPlan(state.State,priorPlan,0,default,false,5,5,prior:placements) &&
                priorPlan.SequenceEqual(bestPlan),"An expired alpha-beta search replaced the prior plan.");
            var replay=new Rules(state.State.Copy());
            foreach (var move in priorPlan) replay.Apply(move.Id);
            Require(CastleDuelTurn.Hand(replay.State)==17,"The provisional plan did not settle the current hand.");
            Require(!prior.TryRank(state.State,placements,priorPlan,0,default) && placements.Count==0 && priorPlan.Count==0,
                "An expired selfish search reused candidates from another call.");
            engine.Capture(state.State);
            Require(engine.DuelTime(null,false)==300_000,"The 16th hand did not use the shared duel budget.");
            engine.PlanTurn(75,moves,iterations:32,milliseconds:12000);
            Require(engine.EndgameAlgorithm=="duel-terminal" && engine.EndgameDepth==3 &&
                engine.DuelStats.PriorCandidates==5 && engine.DuelStats.RootWidth==5 && engine.DuelStats.ReplyWidth==5 &&
                shortlist.Contains(moves.Find(move=>move.Is("place")).Id),
                "The 16th hand did not use terminal alpha-beta over the selfish shortlist.");
            foreach (var move in moves) state.Apply(move.Id);
            engine.Capture(state.State);
            engine.PlanTurn(75,moves,iterations:32,milliseconds:3000);
            Require(engine.EndgameAlgorithm=="placement-minimax" && engine.DuelStats==null,
                "The selfish shortlist leaked into exact endgame search.");
        }
        Console.WriteLine("PASS duel models: legal settlement, value boundary, terminal search and live routing.");
    }

    static void CheckHand13Policy()
    {
        var preset=Program.Current("strong-2p");
        var game=Rules.NewGame(2,88417);
        while (!CastleDuelTurn.AtValueBoundary(game.State))
            game.Apply(game.Choices().First(choice=>!choice.id.StartsWith("trade:")).id);
        var state=game.State.Copy();
        var turns=new CastleDuelTurn(preset);
        var plain=new List<CastleDuelTurn.Placement>();
        turns.Rank(state,null,plain,DuelOrdering.Heuristic);
        Require(plain.Count>CastleDuelPrior.SearchWidth,"The hand 13 fixture must permit an excluded placement.");
        var promoted=plain[^1].Move;
        var highestHeuristic=plain[0].Move;
        int inputs=CastleDuelFeatures.Count, outputs=CastleMove.PlacementActionCount;
        var policy=new CastleDuelModel
        {
            version=1, inputs=inputs, hidden=1, outputs=outputs,
            firstWeights=new float[inputs], firstBias=new float[1],
            lastWeights=new float[outputs], lastBias=new float[outputs]
        };
        policy.lastBias[promoted.ActionIndex]=1000;
        preset.duelHand13Policy=true;
        preset.LoadHand13Policy(policy);
        var prior=new CastleDuelPrior(preset);
        var candidates=new List<CastleDuelTurn.Placement>();
        var plan=new List<CastleMove>();
        var ranked=new List<CastleDuelTurn.Placement>();
        prior.RankRoots(state,ranked,CastleDuelPrior.SearchWidth);
        Require(ranked.Take(CastleDuelPrior.CandidateCount).Select(choice=>choice.Move)
            .SequenceEqual(plain.Take(CastleDuelPrior.CandidateCount).Select(choice=>choice.Move)) &&
            ranked[CastleDuelPrior.CandidateCount].Move.Equals(promoted) &&
            ranked[CastleDuelPrior.CandidateCount].Rank==plain[^1].Rank,
            "The hand 13 policy did not fill the extra root slots independently of the heuristic fallback.");
        Require(!prior.TryRank(state,candidates,plan,0,default) && prior.RootCandidates==CastleDuelPrior.SearchWidth &&
            candidates[0].Move.Equals(highestHeuristic) && plan.Find(move=>move.Is("place")).Equals(highestHeuristic),
            "An expired hand 13 search did not retain the heuristic fallback.");
        foreach (var move in plan) game.Apply(move.Id);
        Require(CastleDuelTurn.Hand(game.State)==14,"The hand 13 policy did not produce a legal, complete plan.");
        turns.Rank(game.State,null,plain,DuelOrdering.Heuristic);
        Require(!prior.TryRank(game.State,candidates,plan,0,default) &&
            candidates.Select(candidate=>candidate.Move).SequenceEqual(plain.Take(CastleDuelPrior.CandidateCount).Select(candidate=>candidate.Move)),
            "The specialized hand 13 policy changed the next hand's root ordering.");
        Console.WriteLine("PASS hand 13 policy: live root ranking, retained heuristic candidate and hand-specific routing.");
    }

    static void CheckFullDuelWinProof()
    {
        const int seed=220618279;
        var preset=Program.Current("strong-2p");
        var game=Rules.NewGame(2,seed);
        // Replay the same proof position when placement or settlement rankings change.
        var prefix=new[]
        {
            "draft:1 confirm draft:0 resource:1 resource:0 resource:2 confirm",
            "place:2:2 card-row:1 card-row:2 confirm",
            "place:3:1 card-row:2 garden:3 resource:2 resource:0 confirm",
            "place:1:5 principal:courtier audience climb:0:3 light:1 confirm",
            "place:6:7 confirm",
            "place:5:7 confirm",
            "place:7:6 principal:courtier audience climb:0:3 light:0 resource:0 confirm",
            "round-garden:3 resource:0 resource:2 confirm",
            "place:12:5 principal:gardener garden:5 confirm",
            "place:9:2 card-row:1 climb:0:4 light:0 audience card-row:2 confirm",
            "place:14:6 principal:warrior yard:2 trade:1 yard:0 tile:2:0 yard:3 confirm",
            "place:16:13 yard:2 skip yard:3 confirm",
            "place:17:3 card-row:0 climb:0:4 light:1 audience confirm",
            "place:11:1 card-row:0 confirm",
            "round-garden:3 resource:2 resource:2 confirm",
            "round-garden:5 confirm",
            "place:26:5 principal:gardener garden:0 pay climb:1:3 light:0 audience confirm",
            "place:22:2 card-row:0 climb:1:2 light:1 audience confirm",
            "place:23:0 card-row:2 yard:0 tile:3:1 card-row:1 confirm"
        };
        foreach (string line in prefix)
            foreach (string id in line.Split(' ')) game.Apply(id);
        var engine=new CastleSearch(preset,2);
        var state=game.State;
        var plan=new List<CastleMove>();
        engine.Capture(state);
        engine.PlanTurn(seed,plan,milliseconds:15000);
        Require(engine.EndgameAlgorithm=="duel-terminal" && engine.EndgameDepth==3,
            "The 16th hand did not return the candidate plan directly.");
        bool candidateWon=ExactWinner(plan)==state.active;

        var proof=new CastleEndgameSearch(preset);
        var losingPlan="place:21:4 card-row:0 yard:0 tile:3:1 cross trade:2 confirm".Split(' ')
            .Select(id=>new CastleMove(id)).ToArray();
        plan.Clear();
        plan.AddRange(losingPlan);
        Require(ExactWinner(plan)!=state.active,"The fixed incumbent must lose to the exact reply.");
        Require(!proof.TryPlanFullDuel(state,plan,19,null,0,default) && plan.SequenceEqual(losingPlan),
            "An incomplete full proof changed the incumbent.");
        Require(proof.TryPlanFullDuel(state,plan,19,null,long.MaxValue,default) &&
            proof.Value==1 && ExactWinner(plan)==state.active,
            "The full legal-action search disagreed with the specialized final reply proof.");
        var tuned=Matches.Resolve("duel-search-tuning",2,"strong");
        var tunedEngine=new CastleSearch(tuned,2);
        tunedEngine.Capture(state);
        tunedEngine.PlanTurn(seed,plan,milliseconds:15000);
        Require(tunedEngine.DuelStats.ProofNodes>0 &&
            (candidateWon || tunedEngine.EndgameAlgorithm=="duel-proven-win" && tunedEngine.DuelStats.ProofChanged) &&
            ExactWinner(plan)==state.active,"The bounded 16th-hand proof missed a forced win.");
        var winModel=new CastleDuelModel
        {
            version=2,inputs=CastleDuelFeatures.Count,hidden=1,outputs=2,
            firstWeights=new float[CastleDuelFeatures.Count],firstBias=new float[1],
            lastWeights=new float[2],lastBias=new[]{2f,-100f}
        };
        winModel.Validate(1);
        var value=new CastleDuelValue(winModel);
        var current=new CastleSimulation(2,preset);
        current.State.CopyFrom(state);
        double prediction=current.EvaluateDuelValue(value,state.active);
        Require(value.SupportsLaterHands && prediction==Math.Tanh(1) &&
            current.EvaluateDuelValue(value,1-state.active)==-prediction,
            "The win model must use the rule-win head from the acting seat's perspective.");
        Console.WriteLine("PASS full duel proof: legal forced win after a losing shortlist and atomic timeout fallback.");

        int ExactWinner(List<CastleMove> first)
        {
            var reply=new Rules(state.Copy());
            foreach (var move in first) reply.Apply(move.Id);
            var solver=new CastleEndgameSearch(preset);
            var tail=new List<CastleMove>();
            while (reply.State.phase!=Phase.Finished)
            {
                solver.PlanByPlacement(reply.State,tail,default);
                foreach (var move in tail) reply.Apply(move.Id);
            }
            return reply.Scores()[0].player;
        }
    }

    static void CheckPublicDuelSearch()
    {
        var preset=Program.Current("weak-2p");
        preset.publicDuelSearch=true;
        preset.publicDuelPolicy=true;
        Program.ConfigureDuelModels(preset);
        var game=Rules.NewGame(2,6157);
        while (game.State.phase==Phase.Draft) game.Apply(game.Choices()[0].id);
        var changed=game.State.Copy();
        changed.stewardDeck.Clear();
        changed.diplomatDeck.Clear();
        changed.upcomingDice.Clear();
        changed.random=8675309;
        var engine=new CastleSearch(preset,2);
        var plan=new List<CastleMove>();
        var unchangedPlan=new List<CastleMove>();
        engine.Capture(game.State);
        engine.PlanTurn(907,unchangedPlan,iterations:64,milliseconds:0);
        engine.Capture(changed);
        engine.PlanTurn(907,plan,iterations:64,milliseconds:0);
        Require(plan.Count>0 && plan.SequenceEqual(unchangedPlan),"Hidden dice, cards or RNG changed the public plan.");

        Require(preset.publicDuelPolicy && preset.DuelPolicy != null,"The public preset did not load its policy head.");
        var observation = new CastleSimulation(2,preset);
        var features = new float[CastleDuelFeatures.Count];
        var changedFeatures = new float[CastleDuelFeatures.Count];
        var score = new Score();
        observation.State.CopyFrom(game.State);
        observation.WriteDuelFeatures(game.State.active,features,score,includeHidden:false);
        observation.State.CopyFrom(changed);
        observation.WriteDuelFeatures(changed.active,changedFeatures,score,includeHidden:false);
        Require(features.SequenceEqual(changedFeatures),"The policy inputs include unseen dice or cards.");

        int outputs = CastleMove.PlacementActionCount;
        var policy = new CastleDuelModel
        {
            version=1, inputs=CastleDuelFeatures.Count, hidden=1, outputs=outputs,
            firstWeights=new float[CastleDuelFeatures.Count], firstBias=new float[1],
            lastWeights=new float[outputs], lastBias=new float[outputs]
        };
        var legalPlacements = game.Choices().Where(choice=>choice.bridgeEndpoint>=0)
            .Select(choice=>new CastleMove(choice)).ToArray();
        int illegal = Enumerable.Range(0,outputs).First(index=>legalPlacements.All(move=>move.ActionIndex!=index));
        policy.lastBias[illegal] = 1000;
        var candidate = preset.Copy();
        candidate.LoadDuelPolicy(policy);
        var guided = new CastleSearch(candidate,2);
        foreach (var preferred in legalPlacements.Take(2))
        {
            policy.lastBias[preferred.ActionIndex] = 100;
            guided.Capture(game.State);
            guided.PlanTurn(907,plan,iterations:1,milliseconds:0);
            Require(plan.Count>0 && plan[0].Equals(preferred),"The policy did not order legal placement expansion.");
            policy.lastBias[preferred.ActionIndex] = 0;
        }

        var last=Rules.ForSimulation(2);
        last.State.CopyFrom(game.State,includeHidden:false);
        var state=last.State;
        state.round=3; state.turn=5; state.active=0; state.placed=true;
        state.tasks.Clear();
        state.tasks.Add(new Effect("refill-room",1,0));
        state.tasks.Add(new Effect("tile-light"));
        Array.Clear(state.rooms);
        foreach (var player in state.players) Array.Clear(player.resources);
        state.players[0].resources[(int)Resource.Influence]=1;
        state.players[1].resources[(int)Resource.Point]=1;
        // 107 offers no scoring light reward here. 112 offers a point,
        // which lets seat zero win the tie on influence.
        state.stewardDeck.AddRange(new[]{107,112});
        var exact=new CastlePublicEndgame(preset);
        Require(exact.TryValue(state,long.MaxValue,200,default,out double chance) && chance==.5,
            "The final-hand solver did not weight both refill outcomes equally.");
        state.tasks.Insert(0,new Effect("tile-light"));
        Require(exact.TryPlan(state,plan,long.MaxValue,200,default,out chance) && chance==.5 &&
            plan.Count==1 && plan[0].Is("skip"),"A solved plan crossed a card reveal.");
        Require(!exact.TryPlan(state,plan,0,200,default,out _) && plan.Count==1 && plan[0].Is("skip"),
            "An incomplete public solve changed its incumbent.");
        state.stewardDeck.RemoveAt(0);
        Require(exact.TryPlan(state,plan,long.MaxValue,200,default,out chance) && chance==1 &&
            plan.Count==1 && plan[0].Is("skip"),"The known draw did not use the same win and reveal rules.");

        state.tasks.Clear();
        state.phase=Phase.RoundEnd; state.round=2; state.placed=false;
        last.RollPublicRound(new Random(321));
        Require(state.round==3 && state.turn==0 && !last.PendingChance && state.upcomingDice.Count==0 &&
            state.bridge.GroupBy(die=>die.color).All(bridge=>bridge.Select(die=>die.value)
                .SequenceEqual(bridge.Select(die=>die.value).Order())),
            "A sampled round did not reveal a canonical public bridge layout.");

        var coin=new MctsSearch<CoinTree,int>(()=>new CoinTree(),2,2,treeDepth:8,rolloutSteps:3,
            chanceKey:position=>position.Coin);
        Require(coin.TryFindMove(new CoinTree(),256,517,out int action) && action==1 && coin.ChanceOutcomes==2,
            "The MCTS tree did not learn separate continuations after the chance outcome.");
        Console.WriteLine("PASS public duel search (public policy, hidden-state invariance, weighted refill, reveal-safe plan, and chance tree).");
    }

    static void CheckHeuristicModes()
    {
        var reference=Program.Current("strong-2p");
        foreach (var id in new[]{"weak-2p","weak-multi","strong-multi"})
            Require(JsonSerializer.Serialize(Program.Current(id).rounds,Program.Json)==
                JsonSerializer.Serialize(reference.rounds,Program.Json),id+" did not share every evaluation weight.");

        var plan=new List<CastleMove>();
        foreach (int count in new[]{2,3,4})
        {
            var game=Rules.NewGame(count,6157);
            while (game.State.phase==Phase.Draft) game.Apply(game.Choices()[0].id);
            var state=game.State.Copy();
            state.placed=true;
            var player=state.players[state.active];
            player.courtiers[0]=0;
            player.resources[(int)Resource.Pearl]=2;
            state.tasks.Add(Catalog.Do("climb"));

            var weak=Program.Current(AiPreset.Key(SeatControl.Weak,count));
            var engine=new CastleSearch(weak,count);
            var publicOnly=state.Copy();
            publicOnly.stewardDeck.Clear();
            publicOnly.diplomatDeck.Clear();
            publicOnly.upcomingDice.Clear();
            publicOnly.random=8675309;
            engine.Capture(state);
            engine.PlanTurn(907,plan,iterations:96,milliseconds:0);
            Require(engine.EndgameAlgorithm=="heuristic-ismcts" && engine.ChanceOutcomes>0 &&
                engine.CompletedIterations==96 && weak.DuelPolicy==null && weak.publicDuelValue==null,
                "Weak AI did not search through card reveals with only heuristic guidance.");
            var expected=plan.ToArray();
            engine.Capture(publicOnly);
            engine.PlanTurn(907,plan,iterations:96,milliseconds:0);
            Require(plan.SequenceEqual(expected),"Weak ISMCTS read an unrevealed schedule or deck.");
            if (count==2) continue;

            var strong=new CastleSearch(Program.Current("strong-multi"),count);
            strong.Capture(state);
            strong.PlanTurn(907,plan,iterations:96,milliseconds:0);
            Require(strong.EndgameAlgorithm=="heuristic-mcts" && strong.ChanceOutcomes==0 &&
                strong.CompletedIterations==96,
                "Strong multiplayer AI did not use deterministic heuristic MCTS.");
        }
        Console.WriteLine("PASS shared weights and heuristic searches: two-, three- and four-player observation and chance routing.");
    }

    static void CheckDuelTerminalPrior(AiPreset preset,State state,List<CastleMove> plan,DuelSearchStats stats)
    {
        var prior=new CastleDuelPrior(preset);
        var shortlist=new List<CastleDuelTurn.Placement>();
        var fallback=new List<CastleMove>();
        Require(prior.TryRank(state,shortlist,fallback,long.MaxValue,default) &&
            prior.ScoredRoots==stats.PriorScoredRoots && prior.Nodes==stats.PriorNodes && shortlist.Count==5 &&
            shortlist.Select(move=>move.Move.ActionIndex).Distinct().Count()==5 &&
            shortlist.Any(move=>move.Move.Equals(plan.Find(action=>action.Is("place")))),
            "The twelfth hand did not choose from the five highest-ranked terminal prior placements.");

        var zeroModel=new CastleDuelModel
        {
            inputs=CastleDuelFeatures.Count,hidden=1,outputs=1,
            firstWeights=new float[CastleDuelFeatures.Count],firstBias=new float[1],
            lastWeights=new float[1],lastBias=new float[1]
        };
        var value=new CastleDuelValue(zeroModel);
        var ordered=new List<CastleDuelTurn.Placement>();
        new CastleDuelTurn(preset).Rank(state,null,ordered,DuelOrdering.Heuristic);
        var standalone=new List<CastleMove>();
        prior.PlanOpening(state,standalone,long.MaxValue,default,new CastleDuelValue(preset.DuelValue));
        int standaloneRoots=prior.ScoredRoots;
        Require(prior.TryRank(state,shortlist,fallback,long.MaxValue,default,new CastleDuelValue(preset.DuelValue)) &&
            standaloneRoots==Math.Min(CastleDuelPrior.SearchWidth,ordered.Count) && standalone.SequenceEqual(fallback),
            "The standalone prior did not execute the highest-scoring complete boundary plan.");
        Require(prior.TryRank(state,shortlist,fallback,long.MaxValue,default,value) &&
            prior.ScoredRoots==Math.Min(CastleDuelPrior.SearchWidth,ordered.Count) &&
            shortlist.Select(move=>move.Move).SequenceEqual(ordered.Take(5).Select(move=>move.Move)) &&
            fallback.Find(move=>move.Is("place")).Equals(shortlist[0].Move) && fallback[^1].Is("confirm"),
            "Tied boundary leaves did not use the root heuristic order or retain the complete leading plan.");
        Require(!prior.TryRank(state,shortlist,fallback,0,default,value) && prior.ScoredRoots==0 &&
            shortlist.Select(move=>move.Move).SequenceEqual(ordered.Take(5).Select(move=>move.Move)) &&
            fallback.Find(move=>move.Is("place")).Equals(shortlist[0].Move) && fallback[^1].Is("confirm"),
            "An expired boundary prior did not retain its initial heuristic shortlist and plan.");
    }

    static void CheckDuelBoundaryProof(AiPreset preset,State placed)
    {
        int seat=placed.active, nextSeat=1-seat;
        foreach (var player in placed.players)
        {
            Array.Clear(player.resources);
            Array.Fill(player.gardeners,-1);
        }
        placed.players[nextSeat].resources[(int)Resource.Influence]=1;
        int garden=2*placed.bridge[0].color;
        placed.gardens[garden]=6;
        placed.players[seat].gardeners[0]=garden;
        var gardener=new Rules(placed.Copy());
        gardener.Apply("confirm");
        Require(gardener.State.phase==Phase.RoundEnd && gardener.State.active==seat,
            "The boundary proof fixture must include a second-round gardener decision.");

        // Reward the root player's food from the next active player's perspective.
        var before=new float[CastleDuelFeatures.Count];
        var after=new float[CastleDuelFeatures.Count];
        var probe=new Rules(gardener.State.Copy());
        CastleDuelFeatures.Write(probe,nextSeat,before,new Score());
        probe.State.players[seat].resources[(int)Resource.Food]=1;
        CastleDuelFeatures.Write(probe,nextSeat,after,new Score());
        int food=Enumerable.Range(0,before.Length).Single(i=>before[i]!=after[i]);
        var model=new CastleDuelModel
        {
            version=1,inputs=before.Length,hidden=1,outputs=1,
            firstWeights=new float[before.Length],firstBias=new float[1],
            lastWeights=new[]{-2f},lastBias=new float[1]
        };
        model.firstWeights[food]=1;
        var config=preset.Copy();
        config.duelMidgameMilliseconds=0;
        config.duelHeuristicLeaves=false;
        config.LoadDuelModels(preset.DuelPolicy,model);
        var engine=new CastleSearch(config,2);
        var plan=new List<CastleMove>();
        engine.Capture(placed);
        engine.PlanTurn(75,plan,milliseconds:1);
        Require(engine.EndgameAlgorithm=="duel-anchor-exact" && engine.EndgameDepth==1 &&
            engine.EndgameNodes>0 && engine.DuelStats==null && plan.Count==1 && plan[0].Is("confirm"),
            "The twelfth hand did not directly solve through the third-round boundary.");
        Require(engine.TryFindMove(75,out var first,milliseconds:0) && first.Equals(plan[0]) &&
            engine.EndgameAlgorithm=="duel-anchor-exact","Single-move requests bypassed the exact boundary solve.");
        engine.Capture(gardener.State);
        engine.PlanTurn(75,plan,iterations:16,milliseconds:1,capDuelBoundary:true);
        Require(engine.EndgameAlgorithm=="duel-boundary-mcts" && plan[^1].Is("confirm"),
            "A capped boundary proof did not return a complete fallback plan.");
        var fallback=new Rules(gardener.State.Copy());
        foreach (var move in plan) fallback.Apply(move.Id);
        Require(CastleDuelTurn.AtValueBoundary(fallback.State),"The capped fallback did not settle the gardener.");
        engine.PlanTurn(75,plan,milliseconds:1);
        Require(engine.EndgameAlgorithm=="duel-anchor-exact" && engine.EndgameDepth==0 && plan[^1].Is("confirm"),
            "The second-round gardener decision did not use the boundary proof.");
        foreach (var move in plan) gardener.Apply(move.Id);
        Require(CastleDuelTurn.AtValueBoundary(gardener.State) && gardener.State.active==nextSeat &&
            gardener.State.players[seat].Get(Resource.Food)==2,
            "The proof did not maximize the root player's model value after gardener rewards and the new initiative.");
    }

    static void CheckActionMaskAndTrades()
    {
        var rules = Rules.NewGame(2,75);
        var state = rules.State;
        state.phase = Phase.Playing;
        state.active = 1;
        var player = rules.Current;
        player.resources[(int)Resource.Coin] = 7;
        player.resources[(int)Resource.Seal] = 2;
        player.resources[(int)Resource.Food] = 7;
        player.actionCard = 301;
        var red = state.bridge.Where(die => die.color == (int)DieColor.Red).OrderBy(die => die.id).ToArray();
        foreach (var die in red) die.value = 1;
        var weak = Program.Current("weak-2p");
        var search = new CastleSearch(weak,2);
        var mask = new bool[CastleMove.IndexedActionCount];
        search.Capture(state);
        search.WriteActionMask(mask);
        Require(mask[7] && mask[18] && mask[8] && mask[19] &&
            mask[66] && !mask[67] && mask[68] && mask[69],
            "Equal dice, actor-relative slots or capped resource trades were encoded incorrectly.");

        var survivor = red[^1];
        state.spaces[7].dice.AddRange(state.bridge.Where(die => die != survivor));
        state.bridge.RemoveAll(die => die != survivor);
        state.rightBridgeMask = 1;
        player.resources[(int)Resource.Food] = 0;
        player.resources[(int)Resource.Coin] = 0;
        state.rooms[0] = 105;
        state.roomColors[0] = 0; state.roomColors[1] = 0; state.roomColors[2] = 1;
        player.lantern.Add(Catalog.Gain(Resource.Point,8));
        var simulation = new CastleSimulation(2,weak);
        var coin = new CastleMove("trade:3");
        simulation.State.CopyFrom(state);
        double twoSeals = simulation.MoveValue(coin);
        simulation.State.players[state.active].resources[(int)Resource.Seal] = 1;
        Require(twoSeals > simulation.MoveValue(coin),"The exchange heuristic missed a two-coin placement gap.");
        search.Capture(state);
        search.WriteActionMask(mask);
        Require(!mask[7] && mask[18] && !mask[11] && mask[66],
            "The lone right die or the unaffordable placement was mapped incorrectly.");
        Require(search.TryFindMove(72,out var firstExchange,iterations:0,milliseconds:0) &&
            firstExchange.ActionIndex == 66, "The search did not prioritize the first of two exchanges.");
        rules.Apply(coin.Id);
        search.Capture(state);
        search.WriteActionMask(mask);
        Require(!mask[11] && mask[66], "One exchange incorrectly paid a two-coin cost.");
        rules.Apply(coin.Id);
        search.Capture(state);
        search.WriteActionMask(mask);
        Require(mask[11] && !mask[66] && !state.placed && state.active == 1,
            "Consecutive exchanges did not unlock placement in the same turn.");

        state.placed = true;
        player.resources[(int)Resource.Seal] = 2;
        player.courtiers[0] = 1;
        player.courtiers[1] = 2;
        state.tasks.Add(Catalog.Do("warrior"));
        simulation.State.CopyFrom(state);
        var iron = new CastleMove("trade:1");
        string beforeTrade = Encode(simulation.State);
        double withTask = simulation.MoveValue(iron);
        Require(beforeTrade == Encode(simulation.State),"Exchange estimation mutated the simulated position.");
        simulation.State.tasks.Clear();
        Require(withTask > simulation.MoveValue(iron) && rules.Choices().All(choice => !choice.id.StartsWith("yard:")),
            "The exchange heuristic missed an unaffordable warrior deployment.");
        rules.Apply(iron.Id);
        Require(state.tasks[0].kind == "warrior" && rules.Choices().Any(choice => choice.id == "yard:0"),
            "An exchange consumed the active task or failed to unlock deployment.");

        state.tasks.Clear();
        state.tasks.Add(Catalog.Gain(Resource.Seal));
        player.resources[(int)Resource.Seal] = Rules.SealLimit;
        search.Capture(state);
        search.WriteActionMask(mask);
        Require(!mask.Take(CastleMove.PlacementActionCount).Any(legal => legal) && mask[66],
            "Follow-up phases exposed placement actions or hid a legal exchange.");
        Require(search.TryFindMove(72,out var trade,iterations:0,milliseconds:0) && trade.Id == coin.Id,
            "The exchange heuristic failed to make room for a seal reward.");
        rules.Apply(trade.Id);
        Require(state.tasks.Count == 0 && player.Get(Resource.Seal) == Rules.SealLimit &&
            rules.Choices().Any(choice => choice.id == "confirm") && rules.Choices().Any(choice => choice.id == coin.Id),
            "Making room did not settle the seals automatically or preserve exchanges before confirmation.");
        Console.WriteLine("PASS action mask and trades: equal dice, lone endpoint, consecutive exchanges, deployment and seal overflow.");
    }

    static void CheckPositionKeys()
    {
        var buffer = new byte[64];
        var first = new CastlePosition([-1, int.MinValue, 126, 127, 16383], buffer);
        var second = new CastlePosition([int.MaxValue, 0, 126, 127, 16383], buffer);
        Require(first.GetHashCode() == second.GetHashCode() && !first.Equals(second),
            "Distinct compressed positions with the same hash must remain separate.");
        Require(first.Equals(new CastlePosition([-1, int.MinValue, 126, 127, 16383], buffer)),
            "Reusing the position buffer changed an existing key.");
    }

    static void CheckExchangeDeferral()
    {
        var strong = Program.Current("strong-2p");
        var keys = new CastlePositionKeys();
        var simulation = new CastleSimulation(2,strong);
        var planner = new CastleTurnPlan(2,strong,keys);
        var plan = new List<CastleMove>();
        var exchange = new CastleMove("trade:3");
        var confirm = new CastleMove("confirm");

        void Check(State state, string[] original, params string[] expected)
        {
            simulation.State.CopyFrom(state);
            plan.Clear();
            plan.AddRange(original.Select(id=>new CastleMove(id)));
            planner.DeferExchanges(simulation,plan,default);
            Require(plan.Select(move=>move.Id).SequenceEqual(expected),
                "Unexpected deferred plan: "+string.Join(", ",plan.Select(move=>move.Id)));
            var rules = new Rules(state);
            foreach (var move in plan) rules.Apply(move.Id);
        }

        var draft = Rules.NewGame(2,1637934341);
        draft.Apply("draft:0");
        // Use an explicit pair of choices from the same freely interchangeable resource task.
        var state = draft.State.Copy();
        var player = state.players[state.active];
        player.resources[(int)Resource.Seal] = 2;
        state.tasks.Clear();
        state.tasks.Add(Catalog.Gain(Resource.Any,2));
        Check(state,new[]{"trade:3","resource:2","resource:1"},"resource:2","resource:1","trade:3");

        var before = new Rules(state);
        before.Apply("trade:3");
        before.Apply("resource:2");
        var after = new Rules(state);
        after.Apply("resource:2");
        after.Apply("trade:3");
        Require(keys.Read(before.State,true).Equals(keys.Read(after.State,true)),
            "Equal rule positions have different keys.");
        after.State.tasks[0].amount++;
        Require(!keys.Read(before.State,true).Equals(keys.Read(after.State,true)),
            "Position key omitted the pending task.");

        state.tasks.Clear();
        state.tasks.Add(Catalog.Do("warrior"));
        player.resources[(int)Resource.Iron] = 2;
        Check(state,new[]{"trade:1","yard:1"},"trade:1","yard:1");
        state.tasks[0] = Catalog.Gain(Resource.Seal,2);
        player.resources[(int)Resource.Seal] = Rules.SealLimit;
        Check(state,new[]{"trade:3","claim-seals"},"trade:3","claim-seals");

        state.tasks.Clear();
        state.phase = Phase.Playing;
        state.round = 2;
        state.turn = 5;
        state.placed = true;
        state.players[state.active].resources[(int)Resource.Influence] = 3;
        Rules.PrepareDice(state,1);
        Check(state,new[]{"trade:3","confirm"},"confirm");
        var paid = new Rules(state);
        paid.Apply(exchange.Id);
        paid.Apply(confirm.Id);
        var saved = new Rules(state);
        int actor = state.active;
        saved.Apply(confirm.Id);
        Require(saved.State.round == 3 && saved.State.active == actor &&
            saved.Current.Get(Resource.Seal) == Rules.SealLimit,
            "Round confirmation did not leave the seal available to the next decision.");
        saved.Apply(exchange.Id);
        EqualPosition(paid.State,saved.State);
        var weak = Program.Current("weak-2p");
        var weakRoot = new CastleSimulation(2,weak);
        weakRoot.State.CopyFrom(state);
        weakRoot.ForgetHiddenOrder();
        var weakPlanner = new CastleTurnPlan(2,weak,keys);
        plan.Clear();
        plan.AddRange(new[]{exchange,confirm});
        weakPlanner.DeferExchanges(weakRoot,plan,default);
        Require(plan.SequenceEqual(new[]{confirm}),"Weak AI stopped deferral at the dice reveal.");

        state.roundGardeners.Clear();
        state.phase = Phase.Playing;
        state.round = 3;
        Rules.PrepareDice(state,0);
        player.resources[(int)Resource.Seal] = 2;
        player.resources[(int)Resource.Food] = 2;
        player.resources[(int)Resource.Coin] = 0;
        weakRoot.State.CopyFrom(state);
        weakRoot.ForgetHiddenOrder();
        var finalChoices = new CastleMove[512];
        Require(weakRoot.WriteMoves(finalChoices) == 1 && finalChoices[0].Is("confirm"),
            "Terminal exchange must be covered by confirmation in the weak search.");
        weakRoot.Apply(finalChoices[0]);
        Require(weakRoot.State.players[state.active].Get(Resource.Food) == 3,
            "Search confirmation missed the automatic exchange.");

        state.phase = Phase.Draft;
        state.round = 1;
        state.turn = 0;
        Rules.PrepareDice(state,2);
        state.tasks.Add(Catalog.Gain(Resource.Any,3));
        var merged = new CastleSearch(strong,2);
        var tree = new CastleSearch(strong,2,mergePositions:false);
        foreach (var search in new[]{merged,tree})
        {
            search.Capture(state);
            search.PlanTurn(72317,plan,iterations:256,milliseconds:0);
            Require(search.CompletedIterations == 256,"The comparison used different search budgets.");
            var rules = new Rules(state);
            foreach (var move in plan) rules.Apply(move.Id);
        }
        Require(merged.TranspositionHits > 0 && tree.TranspositionHits == 0,
            "Same-turn resource orders did not share any search positions.");
        Console.WriteLine($"PASS exchange deferral and transpositions: {merged.TranspositionHits} shared positions at 256 iterations, " +
            $"maximum depth {merged.MaximumDepth} vs {tree.MaximumDepth}.");
    }

    static void CheckSealRetention()
    {
        var coin = new CastleMove("trade:3");
        var pearl = new CastleMove("trade:2");
        var confirm = new CastleMove("confirm");
        foreach (string id in new[]{ "weak-2p", "weak-multi", "strong-2p", "strong-multi" })
        {
            var preset = Program.Current(id);
            var baseline = preset.Copy();
            foreach (var weights in baseline.rounds) weights.sealRetention = 0;
            int count = preset.Duel ? 2 : 3;
            var state = Rules.NewGame(count,75).State;
            state.phase = Phase.Playing;
            state.placed = true;
            var player = state.players[state.active];
            player.resources[(int)Resource.Seal] = 4;
            player.resources[(int)Resource.Pearl] = 1;
            player.courtiers[0] = 0;
            var tuned = new CastleSimulation(count,preset);
            var original = new CastleSimulation(count,baseline);
            var tunedValue = new double[count];
            var originalValue = new double[count];
            for (int round = 1; round <= State.RoundCount; round++)
            {
                state.round = round;
                Rules.PrepareDice(state, State.RoundCount-round);
                var weights = preset.ForRound(round);
                tuned.State.CopyFrom(state);
                original.State.CopyFrom(state);
                Require(tuned.MoveValue(confirm) > tuned.MoveValue(coin) &&
                    tuned.MoveValue(confirm) > tuned.MoveValue(pearl),
                    id+" exchanged reserves before confirmation without a pending reward.");
                tuned.Evaluate(tunedValue);
                original.Evaluate(originalValue);
                Require(tunedValue[state.active] > originalValue[state.active],
                    id+" did not value the retained seals at a rollout cutoff.");

                // Two incoming seals overflow by one. Exchanging for coin costs no net seals.
                state.tasks.Add(Catalog.Gain(Resource.Seal,2));
                tuned.State.CopyFrom(state);
                original.State.CopyFrom(state);
                Require(tuned.MoveValue(coin) == original.MoveValue(coin) &&
                    Math.Abs(original.MoveValue(pearl)-tuned.MoveValue(pearl)-
                        weights.sealRetention*weights.immediate) < 1e-9,
                    id+" charged the retention premium for a seal that would have overflowed.");
                state.tasks.Clear();
            }
            state.phase = Phase.Finished;
            tuned.State.CopyFrom(state);
            original.State.CopyFrom(state);
            tuned.Evaluate(tunedValue);
            original.Evaluate(originalValue);
            Require(tunedValue.SequenceEqual(originalValue), id+" changed terminal scoring.");
        }
        Console.WriteLine("PASS seal retention: dry trades, partial overflow, rollout values and terminal scoring in all presets.");
    }

    static void VerifyLegacyDice()
    {
        var legacy=Rules.NewGame(2,37).State.Copy();
        legacy.version=State.LegacyDiceVersion;
        legacy.upcomingDice=null;
        legacy.random=12345;
        legacy.phase=Phase.RoundEnd;
        legacy.placed=true;
        var oldBridge=legacy.bridge.Select(die=>die.value).ToArray();
        // Recorded from the version 5 xorshift sequence at cursor 12345.
        int[] expected={3,4,5,3,6,1,1,3,5,5,1,2,1,4,2,5,4,3};
        var upgraded=new Rules(legacy);
        Require(upgraded.State.version==State.CurrentVersion && upgraded.State.upcomingDice.SequenceEqual(expected) &&
            upgraded.State.bridge.Select(die=>die.value).SequenceEqual(oldBridge) && legacy.upcomingDice==null,
            "Migration changed the public dice or produced a different continuation.");
        var roundTrip=JsonSerializer.Deserialize<State>(Encode(upgraded.State),Program.Json);
        var resumed=new Rules(roundTrip);
        var before=resumed.State.Copy();
        resumed.Apply("confirm");
        Require(resumed.State.bridge.Select(die=>die.value).SequenceEqual(expected.Take(9)) &&
            UndoPolicy.RevealsInformation(before,resumed.State), "Loading lost the next roll or its undo barrier.");
        var rewound=new Rules(before);
        rewound.Apply("confirm");
        EqualPosition(resumed.State,rewound.State);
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
        strong=strong.Copy(); strong.ForRound(state.round).forecast=0;
        var without=new CastleSimulation(2,strong); without.State.CopyFrom(state);
        var a=new double[2]; var b=new double[2];
        with.Evaluate(a); without.Evaluate(b);
        Require(a[0]!=b[0],"The oracle forecast had no effect.");
        // Keep the cursor and cards fixed. Only the unrevealed dice may
        // explain the change in strong evaluation.
        int perRound=State.DicePerRound(2);
        with.State.players[1].resources[(int)Resource.Coin]=0;
        for (int i=0; i<perRound; i++) with.State.upcomingDice[i]=1;
        with.Evaluate(a);
        for (int i=0; i<perRound; i++) with.State.upcomingDice[i]=6;
        with.Evaluate(b);
        Require(a[0]!=b[0],"Strong forecast ignored the pre-rolled faces.");

        without.Evaluate(a);
        var neutral=strong.Copy();
        var round = neutral.ForRound(state.round);
        round.opponentSupply=round.opponentCost=0;
        var balance=new CastleSimulation(2,neutral); balance.State.CopyFrom(state);
        balance.Evaluate(b);
        Require(a[0]!=b[0],"Duel evaluation did not contribute.");
        balance.State.players[1].resources[(int)Resource.Coin]=0;
        balance.Evaluate(b);
        round.nextMoveRisk=round.nextRoundRisk=0;
        balance.Evaluate(a);
        Require(a[0]!=b[0],"Public risk evaluation did not contribute.");

        var tied=Rules.NewGame(2,38).State; tied.phase=Phase.Finished;
        tied.order=new[]{1,0}; with.State.CopyFrom(tied); with.Evaluate(a);
        Require(a[1]==.25 && a[0]==-.25 && new Rules(tied).Scores()[0].player==1,
            "Final order must affect the outcome without changing the score margin.");
        var multiplayerTie=Rules.NewGame(4,38).State;
        multiplayerTie.phase=Phase.Finished;
        multiplayerTie.order=new[]{2,1,3,0};
        var table=new CastleSimulation(4,Program.Current("weak-multi"));
        var tableUtilities=new double[4];
        table.State.CopyFrom(multiplayerTie);
        table.Evaluate(tableUtilities);
        Require(tableUtilities.SequenceEqual(new[]{-.25,-.25,.25,-.25}),
            "Only the champion should earn a win reward when the whole table ties on points.");
    }

    static void CheckWellRewards()
    {
        var initial = Rules.NewGame(2,75).State;
        initial.phase = Phase.Playing;
        foreach (var seatPlayer in initial.players) seatPlayer.actionCard = 301;
        var rules = Rules.ForSimulation(2);
        rules.State.CopyFrom(initial);
        var state = rules.State;
        var player = rules.Current;
        var preset = Program.Current("strong-2p");
        preset.ForRound(1).inventoryUse = 0;
        var scoring = new CastleHeuristics(rules, preset, 2);
        var right = rules.Ends().Where(die => !rules.IsLow(die)).OrderByDescending(die => die.value).First();
        var left = rules.Ends().First(rules.IsLow);
        var rightWell = new CastleMove($"place:{right.id}:7");
        var leftWell = new CastleMove($"place:{left.id}:7");

        player.resources[(int)Resource.Food] = 7;
        player.resources[(int)Resource.Iron] = 7;
        player.resources[(int)Resource.Pearl] = 7;
        player.resources[(int)Resource.Coin] = 8;
        player.resources[(int)Resource.Seal] = Rules.SealLimit;
        state.well = new[]{4,4};
        scoring.MoveValue(rightWell, out double full);
        Require(full > 0 && Math.Abs(full - (right.value - 1)*.18) < 1e-9,
            "Overflow must not earn well value, and placement coins must retain their value.");

        player.resources[(int)Resource.Iron] = 6;
        scoring.MoveValue(rightWell, out double oneIron);
        Require(Math.Abs(oneIron - full - .36) < 1e-9,
            "Two iron tiles cannot both use the last space in stock.");
        state.well = new[]{1,4};
        scoring.MoveValue(rightWell, out double optional);
        Require(optional == oneIron, "A flexible tile cannot use space filled by a fixed reward.");

        int seat = state.active;
        player.lantern.Add(Catalog.Gain(Resource.Iron));
        scoring.MoveValue(leftWell, out double withLantern);
        Require(Math.Abs(withLantern - (left.value - 1)*.18 - .36) < 1e-9,
            "The well cannot earn iron already granted by the lantern.");
        int coins = player.Get(Resource.Coin);
        rules.ApplySimulation(leftWell.Id, stopAtChance:true);
        Require(state.players[seat].Get(Resource.Iron) == 7 && state.tasks[0].arg == (int)Resource.Seal,
            "The rules must still settle the lantern and offer the seal reward.");
        rules.ApplySimulation("trade:3", stopAtChance:true);
        Require(state.players[seat].Get(Resource.Seal) == Rules.SealLimit &&
            state.players[seat].Get(Resource.Coin) == coins + left.value,
            "The search must still be able to recover a seal through an exchange.");
        Console.WriteLine("PASS well rewards: caps, shared inventory space, lantern order and legal seal exchange.");
    }

    static void CheckDeploymentRewards()
    {
        var initial = Rules.NewGame(2,75).State;
        initial.phase = Phase.Playing;
        initial.placed = true;
        initial.tasks.Add(Catalog.Do("warrior"));
        initial.yards[1] = 3;  // Color action on the 3-iron field.
        initial.yards[2] = 4;
        initial.yards[3] = 15; // Two points on the other tile of the 5-iron field.
        var rules = Rules.ForSimulation(2);
        rules.State.CopyFrom(initial);
        rules.Current.resources[(int)Resource.Iron] = 5;
        var baseline = Program.Current("strong-2p");
        baseline.ForRound(1).deployment = 0;
        var candidate = baseline.Copy();
        candidate.ForRound(1).deployment = 1;
        var original = new CastleHeuristics(rules,baseline,2);
        var scoring = new CastleHeuristics(rules,candidate,2);
        var yard = new CastleMove("yard:1");
        original.MoveValue(yard,out double oldThree);
        scoring.MoveValue(yard,out double newThree);
        Require(Math.Abs(newThree-oldThree-1.8)<1e-9,
            "The deployment estimate lost the 3-iron field's action reward.");
        yard = new CastleMove("yard:2");
        original.MoveValue(yard,out double oldFive);
        scoring.MoveValue(yard,out double newFive);
        Require(Math.Abs(newFive-oldFive-2)<1e-9,
            "The deployment estimate lost the other 5-iron tile's reward.");

        var warrior = new CastleMove("principal:warrior");
        rules.Current.resources[(int)Resource.Iron] = 0;
        Require(scoring.MoveValue(warrior) == 0,"An unaffordable warrior had positive deployment value.");

        rules.State.placed = false;
        rules.State.tasks.Clear();
        rules.Current.resources[(int)Resource.Coin] = 1;
        rules.Current.resources[(int)Resource.Pearl] = 5;
        var die = rules.Ends().First(die => !rules.IsLow(die));
        die.value = 6;
        var placement = new CastleMove($"place:{die.id}:6");
        scoring.MoveValue(placement,out double afterPlacement);
        Require(afterPlacement>2 && rules.Current.Get(Resource.Coin)==1,
            "Placement income did not unlock the courtier action or changed the input position.");
        Console.WriteLine("PASS deployment rewards: both training prices, affordability and placement income.");
    }

    static void CheckChainPayment()
    {
        const double penalty = 4;
        var candidate = Program.Current("strong-2p");
        foreach (var weights in candidate.rounds)
        {
            weights.actionChain = 0;
            weights.chainPaymentPenalty = penalty;
        }
        var simulation = new CastleSimulation(2,candidate);
        var state = simulation.State;
        state.CopyFrom(Rules.NewGame(2,75).State);
        state.phase = Phase.Playing;
        state.placed = true;
        var player = state.players[state.active];
        Array.Clear(player.resources,0,player.resources.Length);
        state.gardens[0] = 7; // Free coin reward.
        state.gardens[1] = 3; // Pay 3 coins, then take a courtier action.
        state.tasks.Add(Catalog.Do("gardener"));
        player.resources[(int)Resource.Food] = 4;
        player.resources[(int)Resource.Coin] = 2;
        var paidGarden = new CastleMove("garden:1");
        var untouched = Encode(state);
        Require(simulation.ContinuationAdjustment(paidGarden) == -penalty && Encode(state) == untouched &&
            simulation.ContinuationAdjustment(new CastleMove("garden:0")) == 0,
            "The penalty missed a right garden payment or affected a free resource reward or the live state.");
        player.resources[(int)Resource.Coin] = 4;
        Require(simulation.ContinuationAdjustment(paidGarden) == -penalty,
            "Paying for the garden activation counted as funding the courtier deployment itself.");
        player.resources[(int)Resource.Seal] = 1;
        Require(simulation.ContinuationAdjustment(paidGarden) == 0,
            "A legal seal exchange failed to fund the chained courtier deployment.");
        player.resources[(int)Resource.Seal] = 0;
        player.resources[(int)Resource.Coin] = 5;
        Require(simulation.ContinuationAdjustment(paidGarden) == 0,
            "A funded activation was penalized for skipping the optional courtier promotion.");

        state.tasks[0] = Catalog.Do("warrior");
        player.resources[(int)Resource.Coin] = 0;
        player.resources[(int)Resource.Iron] = 5;
        state.yards[0] = 15; // Pure points.
        state.yards[1] = 0; // Courtier action.
        state.yards[2] = 0;
        state.yards[3] = 15;
        Require(simulation.ContinuationAdjustment(new CastleMove("yard:0")) == 0 &&
            simulation.ContinuationAdjustment(new CastleMove("yard:1")) == -penalty &&
            simulation.ContinuationAdjustment(new CastleMove("yard:2")) == -penalty,
            "The training fields did not distinguish a blocked deployment from a non-chain reward.");
        Array.Fill(player.courtiers,6);
        Require(simulation.ContinuationAdjustment(new CastleMove("yard:1")) == 0,
            "The penalty treated an exhausted deployment as an inventory shortage.");

        state.tasks.Clear();
        state.tasks.Add(new Effect("order",1,0,
            new Effect("sequence",1,0,Catalog.Gain(Resource.Any),Catalog.Do("warrior"))));
        player.resources[(int)Resource.Iron] = 0;
        Require(simulation.ContinuationAdjustment(new CastleMove("effect:0")) == 0,
            "A flexible reward able to finance the following deployment was penalized.");
        state.tasks.Clear();
        state.tasks.Add(Catalog.Gain(Resource.Any));
        state.tasks.Add(Catalog.Do("warrior"));
        player.resources[(int)Resource.Food] = player.resources[(int)Resource.Pearl] = 0;
        Require(simulation.ContinuationAdjustment(new CastleMove("resource:0")) == -penalty &&
            simulation.ContinuationAdjustment(new CastleMove("resource:1")) == 0,
            "The penalty did not prefer taking the resource that funds the pending action.");
        var plan = new List<CastleMove>();
        var search = new CastleSearch(candidate,2);
        search.Capture(state);
        search.PlanTurn(75,plan,iterations:0,milliseconds:0);
        Require(plan[0].Id == "resource:1" && plan[1].Id == "yard:0",
            "The turn planner did not use the payment score to complete the chain.");

        state.phase = Phase.RoundEnd;
        Array.Fill(player.courtiers,-1);
        player.resources[(int)Resource.Coin] = 4;
        state.tasks.Clear();
        state.tasks.Add(new Effect("round-gardens",1,0,new Effect("garden-repeat",1,1)));
        var repeat = new CastleMove("pay-effect:0");
        Require(simulation.ContinuationAdjustment(repeat) == -penalty/4,
            "A round-end garden activation carried the same penalty as an immediate chain.");
        player.resources[(int)Resource.Coin] = 5;
        Require(simulation.ContinuationAdjustment(repeat) == 0,
            "A funded round-end garden activation was penalized.");

        state.phase = Phase.Playing;
        state.round = 2;
        state.tasks.Clear();
        state.gardens[1] = 2; // Pay 3 coins for a new garden deployment.
        state.gardens[3] = 1;
        player.gardeners[0] = 1;
        player.resources[(int)Resource.Food] = 5;
        player.resources[(int)Resource.Coin] = 2;
        Require(simulation.GardenIncome(state.active) == 0,
            "An unfunded paid garden was credited with a repeat activation.");
        player.resources[(int)Resource.Coin] = 3;
        Require(simulation.GardenIncome(state.active) > 0,
            "The outlook missed a repeat garden activation with funds and matching dice.");
        state.bridge.RemoveAll(die => die.color == 0);
        Require(simulation.GardenIncome(state.active) == 0,
            "A paid garden was credited after the last matching die was taken.");
        Console.WriteLine("PASS chain payments: activation costs, training fields, legal funding and turn planning.");
    }

    static void CheckPaidGardenRepeatEvaluation()
    {
        const string plant = "garden:0";
        var evaluator = new CastleSimulation(2,Program.Current("weak-2p"));

        State Position(int round, int coins, int iron, bool keepMatchingDice)
        {
            var state = Rules.NewGame(2,75).State;
            state.phase = Phase.Playing;
            state.round = round;
            state.turn = 5;
            state.active = state.order[1];
            state.placed = true;
            state.gardens = new[] {4,6,1,7,3,8}; // The right red garden charges 3 coins for a warrior action.
            state.yards = new[] {15,1,2,8}; // The cheapest training field costs 1 iron and grants 2 points.
            state.tasks.Add(Catalog.Do("gardener"));
            var player = state.players[state.active];
            player.courtiers = new[] {1,1,1,1,-1};
            player.resources[(int)Resource.Food] = 4;
            player.resources[(int)Resource.Iron] = iron;
            player.resources[(int)Resource.Coin] = coins;
            player.resources[(int)Resource.Influence] = 1;
            int retainedColor = keepMatchingDice ? 0 : 1;
            state.spaces[7].dice.AddRange(state.bridge.Where(die => die.color != retainedColor));
            state.bridge.RemoveAll(die => die.color != retainedColor);
            state.upcomingDice.RemoveRange(0,State.DicePerRound(2)*(round-1));
            return state;
        }

        double MoveValue(State state, string move)
        {
            evaluator.State.CopyFrom(state);
            var before = Encode(evaluator.State);
            double value = evaluator.MoveValue(new CastleMove(move));
            Require(Encode(evaluator.State) == before,"Evaluating the paid garden changed the position.");
            return value;
        }

        double IronPriority(State state)
        {
            state.tasks.Insert(0,Catalog.Gain(Resource.Any));
            return MoveValue(state,"resource:1")-MoveValue(state,"resource:2");
        }

        int Replay(State state, bool expectQueue, bool expectCoins, bool expectWarrior)
        {
            var rules = new Rules(state);
            foreach (string move in new[] {plant,"pay","yard:0","confirm"}) rules.Apply(move);
            Require((rules.State.phase == Phase.RoundEnd) == expectQueue,
                "Only a matching die in rounds one or two should queue the garden again.");
            if (expectQueue)
            {
                bool canPay = rules.Choices().Any(choice => choice.id == "pay-effect:0");
                Require(canPay == expectCoins,"The second garden payment did not respect the remaining coins.");
                if (canPay)
                {
                    rules.Apply("pay-effect:0");
                    bool canTrain = rules.Choices().Any(choice => choice.id == "yard:0");
                    Require(canTrain == expectWarrior,"The second garden reward did not respect the remaining iron.");
                    rules.Apply(canTrain ? "yard:0" : "skip");
                }
                else rules.Apply("skip-effect:0");
                rules.Apply("confirm");
            }
            Require(state.round == State.RoundCount ? rules.State.phase == Phase.Finished :
                rules.State.phase == Phase.Playing && rules.State.round == state.round+1,
                "The garden payments did not settle the round.");
            return rules.State.players[state.active].Get(Resource.Point);
        }

        for (int round = 1; round < State.RoundCount; round++)
        {
            var funded = Position(round,6,2,true);
            var shortCoins = Position(round,5,2,true);
            var shortIron = Position(round,6,1,true);
            var noMatchingDice = Position(round,6,2,false);
            double repeat = MoveValue(funded,plant)-MoveValue(noMatchingDice,plant);
            double repeatWithoutCoins = MoveValue(shortCoins,plant)-MoveValue(Position(round,5,2,false),plant);
            double repeatWithoutIron = MoveValue(shortIron,plant)-MoveValue(Position(round,6,1,false),plant);
            Require(repeat > Math.Max(0,Math.Max(repeatWithoutCoins,repeatWithoutIron))+.05,
                $"Round {round} did not value a second funded right garden reward over the blocked paths.");
            Require(IronPriority(shortIron.Copy()) > IronPriority(Position(round,6,1,false))+.05,
                $"Round {round} did not prioritize the iron that funds the second right garden reward.");
            Require(Replay(funded,true,true,true) == 4 && Replay(shortCoins,true,false,false) == 2 &&
                Replay(shortIron,true,true,false) == 2 && Replay(noMatchingDice,false,false,false) == 2,
                "Only the funded, triggered repeat should score the second training reward.");
        }

        var final = Position(State.RoundCount,6,2,true);
        Require(Math.Abs(MoveValue(final,plant)-MoveValue(Position(State.RoundCount,6,2,false),plant)) < 1e-9 &&
            Math.Abs(IronPriority(Position(State.RoundCount,6,1,true))-
                IronPriority(Position(State.RoundCount,6,1,false))) < 1e-9 &&
            Replay(final,false,false,false) == 2,"The final round credited a repeat that cannot occur.");
        Console.WriteLine("PASS paid garden evaluation: resource allocation, same-round costs, usable repeat, matching dice and final-round cutoff.");
    }

    static void CheckRoundGardenCourtiers()
    {
        const int defender = 0, opponent = 1;
        var preset = Program.Current("weak-2p");
        var state = Rules.NewGame(2, 75).State;
        state.phase = Phase.Playing;
        state.round = 2;
        state.turn = 5;
        state.order = new[] {opponent, defender};
        state.active = defender;
        state.gardens = new[] {3, 7, 1, 6, 4, 8};
        state.rooms = new[] {102, 107, 115, 202, 205};
        state.well = new[] {2, 4};
        state.upcomingDice.RemoveRange(0, State.DicePerRound(2));
        state.players[defender].actionCard = 301;
        state.players[defender].resources[(int)Resource.Point] = 25;
        var threat = state.players[opponent];
        threat.actionCard = 303;
        threat.gardeners = new[] {0, 2, -1, -1, -1};
        threat.warriors = new[] {2, 2, 2, -1, -1};
        threat.resources[(int)Resource.Coin] = 11;
        threat.resources[(int)Resource.Pearl] = 4;
        Rules.ReconstructPublicCardPools(state);

        // Playing either singleton die at the well has the same immediate
        // result. Only black removes the trigger of the castle-tile garden.
        var remaining = state.bridge.GroupBy(die => die.color).Select(color => color.First()).ToArray();
        var occupied = state.bridge.Except(remaining).ToArray();
        state.bridge.RemoveAll(die => occupied.Contains(die));
        for (int i = 0; i < occupied.Length; i++) state.spaces[i].dice.Add(occupied[i]);
        foreach (var die in remaining) die.value = 3;
        Rules.Validate(state);

        var before = Encode(state);
        var both = AtGardenQueue(2);
        int beforeGardens = Margin(both);
        Require(beforeGardens < 0 && both.State.tasks[0].children.Select(effect => effect.arg).SequenceEqual(new[] {0, 2}),
            "Leaving both trigger colors did not let the losing opponent resolve two paid gardens.");
        Apply(both, "pay-effect:0", "audience", "climb:0:1", "light:2");
        Refill(both);
        Apply(both, "round-garden:2", "tile:3:0", "audience", "climb:1:3", "light:0");
        Refill(both);
        Apply(both, "confirm");
        int afterGardens = Margin(both);
        Require(IsRoundRoll(both) && CourtierCount(both) == 2 && afterGardens > 0 &&
            both.State.players[opponent].Get(Resource.Coin) == 0 &&
            both.State.players[opponent].Get(Resource.Pearl) == 0,
            "Two funded garden chains must place and promote two courtiers, reversing the margin before dice.");
        both.ResolveChance(new Random(914));
        Require(both.State.round == 3 && Margin(both) == afterGardens,
            "Round dice changed the points already scored by the courtiers.");

        var denied = AtGardenQueue(1);
        Require(Margin(denied) == beforeGardens &&
            denied.State.tasks[0].children.Single().arg == 0,
            "Taking the last matching die did not deny exactly one garden.");
        Apply(denied, "pay-effect:0", "audience", "climb:0:1", "light:2");
        Refill(denied);
        Apply(denied, "confirm");
        Require(IsRoundRoll(denied) && CourtierCount(denied) == 1 && Margin(denied) < afterGardens,
            "Removing the black trigger must prevent the second new courtier from scoring before dice.");

        var shortCoins = AtGardenQueue(2);
        shortCoins.State.players[opponent].resources[(int)Resource.Coin] = 10;
        Apply(shortCoins, "pay-effect:0", "audience", "climb:0:1", "light:2");
        Refill(shortCoins);
        Apply(shortCoins, "round-garden:2", "tile:3:0");
        var legal = new List<Choice>();
        shortCoins.FillAnalysisChoices(legal);
        Require(legal.All(choice => choice.id != "audience"),
            "The second courtier reused coin that was spent by the first garden.");

        var planner = new CastleRoundGardenSettlement(preset);
        var plannedBoth = SettleWithAi(2, 11);
        var plannedDenied = SettleWithAi(1, 11);
        var plannedShort = SettleWithAi(2, 10);
        Require(CourtierCount(plannedBoth) == 2 && Margin(plannedBoth) >= afterGardens &&
            CourtierCount(plannedDenied) == 1 && Margin(plannedDenied) < Margin(plannedBoth) &&
            CourtierCount(plannedShort) == 1,
            "The settlement planner failed to find the funded pair or exceeded its remaining coins or garden triggers.");
        var searchPosition = state.Copy();
        searchPosition.players[defender].resources[(int)Resource.Point] += 5;
        CastleAnalysisTree.CheckRoundGardenPlacement(searchPosition, preset,
            $"place:{remaining[1].id}:7", $"place:{remaining[2].id}:7");
        Require(Encode(state) == before, "A garden replay altered the original placement position.");
        Console.WriteLine($"PASS round garden courtiers: paid chain moves opponent margin {beforeGardens:+#;-#;0} to {afterGardens:+#;-#;0} before dice, single trigger denied gives {Margin(denied):+#;-#;0}.");

        CastleSimulation AtGardenQueue(int placedColor)
        {
            var simulation = new CastleSimulation(2, preset, simplifyActions: true, useSeatPolicy: false,
                combineCardRewards: true);
            simulation.State.CopyFrom(state, includeHidden: false);
            simulation.ForgetHiddenOrder();
            Apply(simulation, $"place:{remaining[placedColor].id}:7", "confirm");
            Require(simulation.State.phase == Phase.RoundEnd && simulation.State.active == opponent,
                "The defender's last placement did not enter the opponent's garden queue.");
            return simulation;
        }

        CastleSimulation SettleWithAi(int placedColor, int coins)
        {
            var simulation = AtGardenQueue(placedColor);
            simulation.State.players[opponent].resources[(int)Resource.Coin] = coins;
            var choices = new List<Choice>();
            var plan = new List<CastleMove>();
            for (int step = 0; step < 24 && !IsRoundRoll(simulation); step++)
            {
                if (simulation.IsChance)
                {
                    Refill(simulation);
                    continue;
                }
                simulation.FillAnalysisChoices(choices, prioritizeParallelIncome: true);
                if (choices.Count == 1)
                {
                    simulation.Apply(new CastleMove(choices[0]));
                    continue;
                }
                string previous = Encode(simulation.State);
                var legalMoves = choices.Select(choice => new CastleMove(choice)).ToArray();
                if (planner.Plan(simulation, legalMoves, plan, default, long.MaxValue))
                {
                    Require(Encode(simulation.State) == previous, "The settlement planner changed its source position.");
                    Apply(simulation, plan.Select(move => move.Id).ToArray());
                    continue;
                }
                Require(simulation.State.tasks.Count == 0 && choices.Any(choice => choice.id == "confirm"),
                    "The settlement planner missed an available garden decision.");
                Apply(simulation, "confirm");
            }
            Require(IsRoundRoll(simulation), "The planned gardener chain did not stop before the public dice.");
            return simulation;
        }

        static void Apply(CastleSimulation simulation, params string[] moves)
        {
            var choices = new List<Choice>();
            foreach (string move in moves)
            {
                simulation.FillAnalysisChoices(choices);
                Require(choices.Any(choice => choice.id == move),
                    $"The round-garden fixture could not play {move} from {string.Join(", ", choices.Select(choice => choice.id))}.");
                simulation.Apply(new CastleMove(move));
            }
        }

        static void Refill(CastleSimulation simulation)
        {
            Require(simulation.IsChance && !IsRoundRoll(simulation), "The promoted courtier did not schedule a refill.");
            simulation.ResolveChance(new Random(177));
        }

        static int CourtierCount(CastleSimulation simulation) =>
            simulation.State.players[opponent].courtiers.Count(room => room >= 0);

        static bool IsRoundRoll(CastleSimulation simulation) => simulation.IsChance && simulation.State.tasks.Count == 0;

        static int Margin(CastleSimulation simulation)
        {
            var score = new Score();
            simulation.Score(opponent, score);
            int opponentScore = score.total;
            simulation.Score(defender, score);
            return opponentScore - score.total;
        }
    }

    static void CheckHeronFeature()
    {
        var preset = Program.Current("strong-2p");
        var simulation = new CastleSimulation(2,preset);
        var state = simulation.State;
        state.CopyFrom(Rules.NewGame(2,75).State);
        state.phase = Phase.Playing;
        state.round = 3;
        state.placed = true;
        state.turn = 5;
        state.active = state.order[1];
        int seat = state.active;
        var player = state.players[seat];
        var rival = state.players[1-seat];
        player.actionCard = rival.actionCard = 301;
        Array.Clear(player.resources,0,player.resources.Length);
        player.resources[(int)Resource.Influence] = 5;
        player.resources[(int)Resource.Seal] = 1;
        player.resources[(int)Resource.Coin] = 1;
        var heron = Catalog.Gain(Resource.Influence);
        state.tasks.Add(new Effect("order",1,0,heron));
        state.tasks.Add(Catalog.Do("courtier"));
        var collect = new CastleMove("effect:0");
        var cross = new CastleMove("cross");
        var stop = new CastleMove("stop");
        var weights = preset.rounds[2];
        weights.actionChain = 0;
        weights.heron = 0;
        Require(simulation.MoveValue(collect) == 0 && simulation.ContinuationAdjustment(collect) == 0,
            "A white heron gain entered generic rewards or spoiled a later payment.");
        var utilities = new double[2];
        simulation.Evaluate(utilities);
        double baseline = utilities[seat];
        player.resources[(int)Resource.Influence] = 15;
        simulation.Evaluate(utilities);
        Require(baseline == utilities[seat],"A white heron position entered the generic board score.");
        var features = new float[CastleDuelFeatures.Count];
        simulation.WriteDuelFeatures(seat,features,new Score());
        int ordinaryScore = CastleDuelFeatures.ScoreIndex(0);
        Require(features[ordinaryScore] == 0 && features[CastleDuelFeatures.LegacyCount] == .2f,
            "The duel model still encoded white heron points inside its ordinary score.");
        var legacy = new CastleDuelModel
        {
            version = 1, inputs = CastleDuelFeatures.LegacyCount, hidden = 1, outputs = 1,
            firstWeights = new float[CastleDuelFeatures.LegacyCount], firstBias = new float[1],
            lastWeights = new[]{1f}, lastBias = new float[1]
        };
        legacy.firstWeights[ordinaryScore] = 2;
        var prediction = new float[1];
        legacy.WithCurrentFeatures().Predict(features,new float[1],prediction);
        Require(Math.Abs(prediction[0]-.4f) < 1e-6,"Expanding legacy model weights lost the effect of white heron points.");
        player.resources[(int)Resource.Influence] = 5;
        simulation.Apply(collect);
        Require(simulation.MoveValue(cross) == 0 && simulation.MoveValue(stop) == 0 &&
            simulation.ContinuationAdjustment(cross) == 0 && simulation.ContinuationAdjustment(stop) == 0,
            "A checkpoint choice entered a generic move or payment feature.");
        weights.heron = 1;
        Require(simulation.MoveValue(cross) > simulation.MoveValue(stop),
            "The isolated feature missed an affordable checkpoint on the last hand.");
        Require(simulation.HeronValue(seat) > 0,"The isolated feature missed a pending, affordable step.");
        player.resources[(int)Resource.Seal] = 0;
        Require(simulation.HeronValue(seat) == 0,"The outlook credited a crossing without funds or remaining turns.");
        player.resources[(int)Resource.Seal] = 1;
        state.tasks.Clear();
        Require(simulation.HeronValue(seat) == 0,"The outlook credited a crossing without a remaining gain.");
        player.lantern.Add(heron);
        state.turn = 3;
        Require(simulation.HeronValue(seat) > 0,"The outlook ignored a reachable checkpoint with a placement remaining.");

        state.round = 2;
        state.turn = 5;
        state.stamp = 2;
        player.resources[(int)Resource.Influence] = rival.resources[(int)Resource.Influence] = 5;
        player.influenceStamp = 2;
        rival.influenceStamp = 1;
        double first = simulation.HeronValue(seat);
        player.influenceStamp = 1;
        rival.influenceStamp = 2;
        Require(first > simulation.HeronValue(seat),"The next-round forecast missed the more recent marker on a tie.");
        state.phase = Phase.RoundEnd;
        state.order[0] = seat;
        state.order[1] = 1-seat;
        Require(simulation.HeronValue(seat) == first,"The forecast recomputed initiative after the order was locked.");
        Console.WriteLine("PASS white heron: isolated scoring and payments, reachable checkpoints and next-round initiative.");
    }

    static void CheckRequiredDeployments()
    {
        const int seed = 2037543151;
        var rules = Rules.NewGame(2,seed);
        string[] prefix = {"draft:0","confirm","draft:1","resource:0","resource:0","confirm","place:7:4",
            "card-row:1","garden:1","tile:1:1","confirm","place:3:1","card-row:2","card-row:1","confirm",
            "place:6:5","principal:courtier","audience","trade:2","climb:0:2","light:1","confirm",
            "place:2:6","principal:warrior","yard:1","garden:4","trade:3","tile:4:1","garden:1","tile:0:1",
            "confirm","place:0:7","confirm","place:5:2","card-row:1"};
        foreach (var id in prefix) rules.Apply(id);
        var root = rules.State;
        Require(root.tasks[0].amount == 102 && rules.Current.Get(Resource.Influence) == 1 &&
            rules.Current.Get(Resource.Seal) == 3 && rules.Current.Get(Resource.Coin) == 2 &&
            rules.Choices().Any(choice => choice.id == "skip"),"The replay no longer shows the paid courtier with a legal human skip.");
        string before = Encode(root);
        foreach (string name in new[]{"weak-2p","strong-2p"})
        {
            var search = new CastleSearch(Program.Current(name),2);
            search.Capture(root);
            var plan = new List<CastleMove>();
            search.PlanTurn(unchecked(seed*397+prefix.Length*7919+root.active),plan,iterations:64,milliseconds:0);
            var replay = new Rules(root);
            foreach (var move in plan) replay.Apply(move.Id);
            Require(plan.Any(move => move.Id == "card-row:0") && plan.Any(move => move.Is("audience")) &&
                replay.State.players[root.active].courtiers.Any(room => room >= 0) && Encode(root) == before,
                "The planner skipped a payable seal row or did not deploy its courtier.");
        }

        var simulation = new CastleSimulation(2,Program.Current("strong-2p"));
        simulation.State.CopyFrom(root);
        var moves = new CastleMove[512];
        string[] Choices() => moves.Take(simulation.WriteMoves(moves)).Select(move => move.Id).ToArray();
        var player = simulation.State.players[root.active];
        player.resources[(int)Resource.Seal] = 2;
        player.resources[(int)Resource.Coin] = 0;
        Require(Choices().Contains("skip") && !Choices().Contains("card-row:0"),
            "The planner could spend a seal with no funded courtier step.");
        player.resources[(int)Resource.Seal] = 3;
        Require(Choices().Contains("card-row:0") && !Choices().Contains("skip") && !Choices().Contains("trade:0"),
            "The planner did not reserve the seals needed to pay the row and fund the courtier.");
        simulation.Apply(new CastleMove("card-row:0"));
        Require(Choices().SequenceEqual(new[]{"trade:3"}),"The pending courtier did not keep its required exchange.");
        simulation.Apply(new CastleMove("trade:3"));
        Require(Choices().SequenceEqual(new[]{"trade:3"}),"Two consecutive exchanges were required to fund the courtier.");
        simulation.Apply(new CastleMove("trade:3"));
        Require(Choices().SequenceEqual(new[]{"audience"}),"A funded courtier still offered an AI skip.");

        simulation.State.CopyFrom(root);
        player = simulation.State.players[root.active];
        player.resources[(int)Resource.Seal] = 1;
        player.resources[(int)Resource.Influence] = 5;
        simulation.State.tasks.Insert(0,new Effect("influence",1));
        var checkpoint = Choices();
        Require(checkpoint.Contains("stop") && checkpoint.Contains("cross"),
            "A later deployment suppressed a legal checkpoint choice.");
        simulation.Apply(new CastleMove("cross"));
        Require(player.Get(Resource.Influence) == 6 && player.Get(Resource.Seal) == 0 && Choices().Contains("skip"),
            "Crossing did not resolve independently of the later deployment payment.");

        foreach (string kind in new[]{"gardener","warrior"})
        {
            simulation.State.CopyFrom(root);
            simulation.State.tasks.Clear();
            simulation.State.tasks.Add(Catalog.Do(kind));
            player = simulation.State.players[root.active];
            player.resources[(int)Resource.Food] = 7;
            player.resources[(int)Resource.Iron] = 5;
            Require(!Choices().Contains("skip"),"A payable deployment still offered an AI skip.");
            Array.Fill(kind == "gardener" ? player.gardeners : player.warriors,0);
            Require(Choices().Contains("skip"),"No deployment remained, but the AI could not continue past the task.");
        }
        var round = simulation.State;
        round.CopyFrom(root);
        round.phase = Phase.RoundEnd;
        round.placed = true;
        round.gardens[4] = 3;
        round.tasks.Clear();
        round.tasks.Add(Catalog.Pay(Resource.Coin,4,Catalog.Do("gardener")));
        round.tasks.Add(new Effect("round-gardens",1,0,new Effect("garden-repeat",1,4)));
        player = round.players[round.active];
        Array.Fill(player.gardeners,4);
        player.resources[(int)Resource.Coin] = 4;
        player.resources[(int)Resource.Seal] = 2;
        var roundPlan = new[]{"trade:0","skip","skip-effect:0","confirm"}.Select(id => new CastleMove(id)).ToList();
        new CastleTurnPlan(2,Program.Current("strong-2p"),new CastlePositionKeys())
            .DeferExchanges(simulation,roundPlan,default);
        Require(roundPlan[0].Id == "trade:0",
            "Exchange deferral moved a skip ahead of a trade when the new order could fund a courtier.");
        Console.WriteLine("PASS required deployments: live courtier replay, seal reservation, consecutive funding, and exhausted pieces.");
    }

    static void CheckRewardPruning()
    {
        var preset = Program.Current("strong-2p");
        var simulation = new CastleSimulation(2,preset);
        var state = simulation.State;
        state.CopyFrom(Rules.NewGame(2,75).State);
        state.phase = Phase.Playing;
        state.placed = true;
        var player = state.players[state.active];
        player.actionCard = 201;
        player.resources = new[]{3,4,1,4,0,0,0};
        player.courtiers[0] = 0;
        state.yards = new[]{15,15,15,15};
        var buffer = new CastleMove[512];
        string[] Choices(bool prune = true) => buffer.Take(simulation.WriteMoves(buffer,prune)).Select(move => move.Id).ToArray();

        state.tasks.Add(Catalog.Gain(Resource.Any));
        string unchanged = Encode(state);
        Require(Choices(false).Length == 3 && Choices().Length == 1 && Encode(state) == unchanged,
            "An irrelevant resource reward expanded more than once or mutated the position.");
        state.tasks.Add(Catalog.Do("warrior"));
        Require(Choices().SequenceEqual(new[]{"resource:1"}),
            "Choosing the resource failed to prioritize the only newly payable training field.");
        state.tasks.Add(Catalog.Do("climb"));
        Require(Choices().SequenceEqual(new[]{"resource:1","resource:2"}),
            "Pruning removed a resource that funds a different deployment.");
        player.resources[(int)Resource.Iron] = 5;
        state.tasks.Add(Catalog.Do("warrior"));
        Require(Choices().SequenceEqual(new[]{"resource:1","resource:2"}),
            "Pruning ignored the combined payment for two 3-iron deployments.");
        state.tasks.RemoveAt(3);
        player.resources[(int)Resource.Iron] = 3;
        player.resources[(int)Resource.Seal] = 2;
        Require(Choices().SequenceEqual(new[]{"resource:1","resource:2"}),
            "Pruning removed a resource that enables a deployment when combined with an exchange.");

        state.tasks.Clear();
        state.tasks.Add(Catalog.Do("domain"));
        var domain = Choices();
        Require(domain.Contains("domain:0") && domain.Count(id => id == "domain:1" || id == "domain:2") == 1,
            "The personal domain did not preserve its deployment row and one pure reward.");

        state.rooms = new[]{101,101,101,201,201};
        Array.Fill(state.roomColors,0);
        player.resources[(int)Resource.Seal] = 1;
        foreach (string kind in new[]{"tile-any","tile-red"})
        {
            state.tasks[0] = Catalog.Do(kind);
            var tiles = Choices();
            Require(tiles.Contains("tile:0:0") && tiles.Contains("tile:3:0") &&
                tiles.Count(id => id.StartsWith("tile:") && !id.EndsWith(":0")) == 1,
                "A castle-color selection removed a deployment or retained duplicate pure rewards.");
        }

        var reward = new Effect("card-row",1,105,Catalog.Gain(Resource.Iron,2));
        var deployment = new Effect("card-row",0,105,Catalog.Do("warrior"));
        player.resources[(int)Resource.Iron] = 4;
        state.tasks[0] = new Effect("card-actions",105,0,reward,deployment);
        Require(Choices().SequenceEqual(new[]{"card-row:1"}),"A safe resource row was not collected first.");
        player.resources[(int)Resource.Iron] = 7;
        Require(Choices().Contains("card-row:0"),"The AI could not defer a reward that would hit the inventory cap.");

        player.resources[(int)Resource.Iron] = 3;
        player.resources[(int)Resource.Seal] = 0;
        state.tasks[0] = new Effect("card-actions",105,0,deployment,reward,
            new Effect("card-row",2,105,Catalog.Gain(Resource.Coin)));
        Require(Choices(false).SequenceEqual(new[]{"card-row:0","card-row:1","card-row:2"}) &&
            Choices().SequenceEqual(new[]{"card-row:2"}),
            "The AI did not collect coins before a competing resource reward and deployment.");

        state.tasks[0] = new Effect("card-actions",105,0,deployment,reward);
        state.tasks.Add(Catalog.Gain(Resource.Iron,2));
        Require(Choices().SequenceEqual(new[]{"card-row:1"}),
            "The AI did not collect a resource that fits through the remaining action line.");
        player.resources[(int)Resource.Iron] = 4;
        Require(Choices().Contains("card-row:0"),
            "The AI forced a resource reward despite overflow from a later gain.");
        state.tasks.RemoveAt(1);

        state.round = 3;
        state.turn = 5;
        state.upcomingDice.Clear();
        player.resources = new[]{0,6,2,0,0,0,0};
        state.tasks[0] = Catalog.Gain(Resource.Any,2);
        var engine = new CastleSearch(preset,2);
        engine.Capture(state);
        var plan = new List<CastleMove>();
        engine.PlanTurn(75,plan);
        foreach (var move in plan) Require(simulation.TryApply(move,out _),"Illegal terminal inventory choice.");
        Require(simulation.IsTerminal && player.Get(Resource.Iron) == 7 && player.Get(Resource.Pearl) == 3,
            "Exact settlement missed the highest terminal inventory score.");
        Console.WriteLine("PASS reward pruning: independent choices, competing deployments, castle colors, capacity and final scoring.");
    }

    static void CheckCompleteChains()
    {
        var preset = Program.Current("strong-2p");
        var weights = preset.ForRound(3);
        var rules = Rules.NewGame(2,75);
        var state = rules.State;
        state.phase = Phase.Playing;
        state.round = 3;
        state.turn = 4;
        state.active = state.order[0];
        state.upcomingDice.Clear();
        foreach (var player in state.players) player.actionCard = 301;
        var current = rules.Current;
        current.resources = new[]{5,5,2,4,0,0,0};
        current.courtiers[0] = 1;
        current.courtiers[1] = 2;
        state.yards = new[]{15,12,2,15};
        state.gardens = new[]{1,7,2,6,3,8};
        state.rooms = new[]{103,102,105,203,201};
        state.well = new[]{1,1};
        var die = rules.Ends().First(die => !rules.IsLow(die));
        die.value = state.spaces[6].value = 5;
        var placement = new CastleMove($"place:{die.id}:6");
        var scoring = new CastleHeuristics(rules,preset,2);
        var replay = new CastleSimulation(2,preset);
        var score = new Score();

        int Play(IEnumerable<string> commands, bool complete)
        {
            replay.State.CopyFrom(state);
            foreach (string id in commands)
                Require(replay.TryApply(new CastleMove(id),out _),"Illegal chain step: "+id);
            Require((replay.State.tasks.Count == 0) == complete,"Unexpected pending tasks in chain replay.");
            replay.Score(state.active,score);
            return score.total;
        }

        int ProjectedScore(bool thorough)
        {
            rules.ScorePlayer(state.active,score);
            scoring.MoveValue(placement,out double estimate);
            double adjustment = scoring.ContinuationAdjustment(placement,thorough);
            return (int)Math.Round(score.total + estimate + adjustment/(weights.actionChain*weights.immediate));
        }

        string[] shortLine = {placement.Id,"principal:warrior","yard:2","garden:2","pay","garden:1","yard:3"};
        string[] paidLine = {placement.Id,"principal:warrior","yard:2","garden:0","tile:4:0","climb:0:4",
            "light:1","resource:0","resource:0","skip","yard:3"};
        Require(Play(shortLine,complete:true) == 20 && Play(paidLine,complete:true) == 26 &&
            ProjectedScore(thorough:true) > ProjectedScore(thorough:false),
            "The refinement missed the better 5-iron, 4-coin garden and courtier chain.");
        current.gardeners = new[]{1,2,3,4,-1};
        current.courtiers[1] = 6;
        current.resources[(int)Resource.Iron] = 6;
        state.rooms = new[]{101,102,107,203,201};
        state.yards[0] = 8;
        string[] longLine = {placement.Id,"principal:warrior","yard:3","yard:2","garden:0","tile:3:0",
            "climb:0:4","light:1","resource:1","resource:1","skip"};
        Require(Play(longLine.Take(9),complete:false) == 49 && Play(longLine,complete:true) == 50 &&
            ProjectedScore(thorough:true) > ProjectedScore(thorough:false),
            "The refinement dropped a resource that scores after the old eight-step horizon.");
        Console.WriteLine("PASS complete chains: +12 to +18 on the same placement, and final settlement past eight steps.");
    }

    static void CheckActionRanking()
    {
        var preset = Program.Current("strong-2p");
        Require(preset.rounds.All(weights => weights.actionChain > 0 && weights.deployment == 1 &&
                weights.inventoryUse > 0 && weights.chainPaymentPenalty == 4) &&
            preset.rounds.Take(2).All(weights => weights.gardenIncome > 0),
            "The in-game strong duel preset did not enable action ranking in all three rounds.");
        var simulation = new CastleSimulation(2,preset);
        var state = simulation.State;
        state.CopyFrom(Rules.NewGame(2,75).State);
        state.phase = Phase.Playing;
        state.round = 3;
        state.placed = true;
        foreach (var seat in state.players) seat.actionCard = 301;
        var player = state.players[state.active];
        Array.Clear(player.resources,0,player.resources.Length);
        state.tasks.Add(Catalog.Do("warrior"));
        state.yards[0] = 12; // Printed seals.
        state.yards[3] = 15; // Printed points.
        state.yards[1] = state.yards[2] = 0;  // Courtier actions.
        player.resources[(int)Resource.Iron] = 5;
        var oneIron = new CastleMove("yard:0");
        var threeIron = new CastleMove("yard:1");
        var fiveIron = new CastleMove("yard:2");
        double Rank(CastleMove move) => simulation.MoveValue(move)+simulation.ContinuationAdjustment(move);
        Require(Rank(threeIron) < Rank(oneIron) && Rank(fiveIron) < Rank(oneIron),
            "A blocked training chain outranked a useful standalone reward.");
        player.courtiers[0] = 4;
        player.resources[(int)Resource.Pearl] = 2;
        double cheapRank = Rank(oneIron), middleRank = Rank(threeIron), highRank = Rank(fiveIron);
        Require(middleRank > cheapRank && highRank > middleRank,
            $"The ranking missed the payable promotion or second reward on the 5-iron field: {cheapRank}, {middleRank}, {highRank}.");

        state.tasks.Clear();
        state.tasks.Add(Catalog.Do("gardener"));
        state.gardens[0] = 7; // Free 3 coins.
        state.gardens[1] = 3; // 3 coins for a courtier action.
        player.resources[(int)Resource.Food] = 4;
        var left = new CastleMove("garden:0");
        var right = new CastleMove("garden:1");
        double unfunded = Rank(right);
        player.resources[(int)Resource.Coin] = 3;
        Require(simulation.ContinuationAdjustment(left) == 0 && Rank(right) > unfunded+4,
            "The paid garden did not get credit for its affordable chain or the free garden gained a chain adjustment.");

        state.tasks[0] = Catalog.Do("domain");
        player.actionCard = 101;
        var resourceDomain = new CastleMove("domain:1");
        string before = Encode(state);
        Require(Rank(resourceDomain) > 0 && Encode(state) == before,
            "A resource-only domain action lost its printed value or mutated the observed position.");
        state.tasks[0] = new Effect("light",1,101);
        var whiteScroll = new CastleMove("light:1");
        Require(Rank(whiteScroll) == simulation.MoveValue(whiteScroll),
            "A white scroll gained an independent deployment bonus.");

        state.tasks[0] = Catalog.Do("warrior");
        state.yards[0] = 14; // Any light castle row.
        Array.Clear(state.rooms,0,state.rooms.Length);
        state.rooms[3] = 203; // Light row awards points and a well action.
        Array.Fill(player.courtiers,-1);
        player.resources[(int)Resource.Coin] = player.resources[(int)Resource.Pearl] = 0;
        for (int round = 1; round <= State.RoundCount; round++)
        {
            state.round = round;
            Require(Rank(oneIron) > Rank(threeIron) && Rank(oneIron) > Rank(fiveIron),
                $"Round {round} discounted a payable 1-iron light-row reward below the other yards.");
        }
        Require(simulation.TryApply(oneIron,out _) && simulation.TryApply(new CastleMove("tile:3:1"),out _),
            "The 1-iron field did not settle its legal light-row reward.");
        Console.WriteLine("PASS action ranking: all training prices, gardens and resource actions.");
    }

    static void CheckLanternPlacementAndFinalWarriors()
    {
        var rules = Rules.NewGame(2,75);
        var state = rules.State;
        state.phase = Phase.Playing;
        state.round = State.RoundCount;
        foreach (var seat in state.players) seat.actionCard = 301;
        var player = rules.Current;
        Array.Clear(player.resources,0,player.resources.Length);
        player.courtiers[0] = 1;
        player.courtiers[1] = 2;
        player.resources[(int)Resource.Iron] = 4;
        state.yards[0] = 9;
        state.yards[1] = state.yards[2] = state.yards[3] = 15;
        foreach (var die in state.bridge.Where(die => die.color == 0)) die.value = 5;
        var left = rules.Ends().First(die => die.color == 0 && rules.IsLow(die));
        var right = rules.Ends().First(die => die.color == 0 && !rules.IsLow(die));
        player.lantern.Add(Catalog.Gain(Resource.Iron));
        var preset = Program.Current("strong-2p");
        var scoring = new CastleHeuristics(rules,preset,2);
        string unchanged = Encode(state);
        scoring.MoveValue(new CastleMove($"place:{left.id}:6"), out double leftGain);
        scoring.MoveValue(new CastleMove($"place:{right.id}:6"), out double rightGain);
        Require(leftGain-rightGain > 2 && Encode(state) == unchanged,
            "The left die was credited for iron without using it to unlock the 5-iron field.");

        state.active = state.order[1];
        state.turn = 5;
        state.placed = false;
        state.tasks.Clear();
        state.well = new[]{2,2};
        player = rules.Current;
        Array.Clear(player.resources,0,player.resources.Length);
        player.resources[(int)Resource.Iron] = 4;
        player.courtiers[0] = 1;
        player.courtiers[1] = 2;
        player.lantern.Add(Catalog.Gain(Resource.Iron));
        var simulation = new CastleSimulation(2,preset);
        simulation.State.CopyFrom(state);
        var plan = new List<CastleMove>();
        var engine = new CastleSearch(preset,2);
        engine.Capture(state);
        engine.PlanTurn(75,plan);
        Require(plan.Any(move => move.Is("yard") && move.First >= 2) &&
            rules.IsLow(state.bridge.Find(die => die.id == plan[0].First)),
            "Exact last-hand search missed the lantern-funded 5-iron deployment.");
        foreach (var move in plan)
            Require(simulation.TryApply(move,out _),"Exact last-hand search returned an illegal move.");
        Require(simulation.IsTerminal,"Exact last-hand search returned an incomplete turn.");
        Console.WriteLine("PASS lantern placement and final warriors: funded 5-iron route and exact leftover score.");
    }

    static void CheckEconomyOutlook()
    {
        var baseline = Program.Current("strong-2p");
        foreach (var weights in baseline.rounds) weights.inventoryUse = weights.lanternGrowth = 0;
        var candidate = baseline.Copy();
        foreach (var weights in candidate.rounds) weights.inventoryUse = weights.lanternGrowth = 1;
        var rules = Rules.ForSimulation(2);
        rules.State.CopyFrom(Rules.NewGame(2,75).State);
        var state = rules.State;
        state.phase = Phase.Playing;
        state.placed = true;
        var player = rules.Current;
        player.actionCard = 301;
        var original = new CastleHeuristics(rules,baseline,2);
        var tuned = new CastleHeuristics(rules,candidate,2);
        var food = new CastleMove("resource:0");
        player.resources[(int)Resource.Food] = 1;
        Require(tuned.MoveValue(food) == original.MoveValue(food),
            "The inventory estimate discounted food for an available deployment.");
        player.resources[(int)Resource.Food] = 6;
        Require(tuned.MoveValue(food) < original.MoveValue(food),
            "The inventory estimate did not taper surplus food.");
        player.resources[(int)Resource.Food] = 0;
        for (int garden = 0; garden < player.gardeners.Length; garden++) player.gardeners[garden] = garden;
        Require(tuned.MoveValue(food) < original.MoveValue(food),
            "The inventory estimate credited a future deployment with no gardeners left.");

        foreach (var weights in candidate.rounds) weights.inventoryUse = 0;
        player.actionCard = 102; // A coin on the back, valued by lanternGrowth.
        player.courtiers[0] = 0;
        player.resources[(int)Resource.Pearl] = 2;
        state.tasks.Add(Catalog.Do("courtier"));
        var climb = new CastleMove("climb:0:1");
        Require(tuned.MoveValue(climb) > original.MoveValue(climb),
            "Early promotion did not account for its new lantern card.");
        state.round = State.RoundCount;
        state.turn = 5;
        Require(tuned.MoveValue(climb) == original.MoveValue(climb),
            "Promotion gained future lantern value after its last placement.");
        state.round = 1;
        state.turn = 0;
        state.stewardDeck.Clear();
        Require(tuned.MoveValue(climb) == original.MoveValue(climb),
            "Promotion expected a new lantern card from an exhausted deck.");
        Console.WriteLine("PASS economy outlook: deployable inventory, surplus stock and reachable lantern growth.");
    }

    static void CheckEndgameSearch()
    {
        var rules = Rules.NewGame(2,129);
        while (rules.State.round < State.RoundCount)
            rules.Apply(rules.Choices().First(choice=>!choice.id.StartsWith("trade:")).id);
        var root = rules.State.Copy();
        var preset = Program.Current("strong-2p");
        preset.duelSelfishPrior = false;
        var minimax = preset.Copy();
        minimax.duelSearchMilliseconds = 0;
        minimax.duelOpeningPriorOnly = false;
        minimax.duelDraftSearch = false;
        minimax.duelMidgameMilliseconds = 0;
        minimax.duelRoundEndMilliseconds = 0;
        minimax.duelWidenMilliseconds = 0;
        minimax.duelOrdering = null;
        minimax.duelHeuristicLeaves = false;
        minimax.finalRoundSearch = "minimax";
        minimax.finalRoundMilliseconds = 15000;
        minimax.finalRoundIterations = 12000;
        Require(minimax.MillisecondsFor(2)==preset.milliseconds && minimax.MillisecondsFor(3)==15000 &&
            minimax.IterationsFor(3)==12000,"The final round budget leaked into the opening.");
        var adversary = new CastleSearch(minimax,2);
        var plan = new List<CastleMove>();
        adversary.Capture(root);
        adversary.PlanTurn(42,plan,iterations:64,milliseconds:0);
        Require(adversary.EndgameAlgorithm=="minimax" && adversary.EndgameDepth>1 && plan[^1].Is("confirm"),
            "Minimax did not complete a depth-limited turn plan.");
        var live = new Rules(root.Copy());
        foreach (var move in plan) live.Apply(move.Id);
        Require(live.State.turn==root.turn+1,"The Minimax plan did not settle its turn.");

        var normal = new CastleSearch(preset,2);
        while (rules.State.turn < 3)
            rules.Apply(rules.Choices().First(choice=>!choice.id.StartsWith("trade:")).id);
        normal.Capture(rules.State);
        normal.PlanTurn(42,plan,iterations:16,milliseconds:0);
        Require(normal.EndgameAlgorithm == null && normal.CompletedIterations > 0,"The iteration-only fourth hand did not use MCTS.");
        var fourth = rules.State.Copy();
        fourth.placed = true;
        fourth.tasks.Add(new Effect("light",1,108));
        foreach (var player in fourth.players)
        {
            Array.Clear(player.resources,0,player.resources.Length);
            player.lantern.Clear();
        }
        normal.Capture(fourth);
        normal.PlanTurn(42,plan,iterations:16,milliseconds:5000);
        Require(normal.EndgameAlgorithm == null && plan[^1].Is("confirm"),
            "The timed MCTS fourth hand did not return its plan directly.");
        var proof = new CastleEndgameSearch(preset);
        Require(proof.TryProveFourthHand(fourth,plan,long.MaxValue,default) && proof.CompletedDepth==3,
            "The fourth-hand solver did not complete the proof.");
        var fourthResult = new Rules(fourth.Copy());
        foreach (var move in plan) fourthResult.Apply(move.Id);
        Require(fourthResult.State.turn==4,"The fourth-hand proof did not settle the current turn.");
        var beforeTimeout = plan.ToArray();
        Require(ExactScores(new Rules(fourth),proof) == ExactScores(fourthResult,proof),
            "The fourth-hand plan disagreed with the full action-level Minimax search.");
        Require(!proof.TryProveFourthHand(fourth,plan,0,default) && plan.SequenceEqual(beforeTimeout),
            "An expired fourth-hand proof changed the fallback plan.");
        while (rules.State.turn < 4)
            rules.Apply(rules.Choices().First(choice=>!choice.id.StartsWith("trade:")).id);
        var fifth = rules.State.Copy();
        foreach (var player in fifth.players)
        {
            Array.Clear(player.resources,0,player.resources.Length);
            player.lantern.Clear();
        }
        var boardKeys = new CastlePositionKeys();
        var wellBoard = fifth.Copy();
        var taken = wellBoard.bridge[0];
        wellBoard.bridge.RemoveAt(0);
        wellBoard.spaces[7].dice.Add(taken);
        var personalBoard = wellBoard.Copy();
        personalBoard.spaces[8+3*fifth.active+taken.color].dice.Add(personalBoard.spaces[7].dice[^1]);
        personalBoard.spaces[7].dice.RemoveAt(personalBoard.spaces[7].dice.Count-1);
        var sharedBoard = wellBoard.Copy();
        sharedBoard.spaces.First(space=>space.id<7 && space.dice.Count==0).dice.Add(sharedBoard.spaces[7].dice[^1]);
        sharedBoard.spaces[7].dice.RemoveAt(sharedBoard.spaces[7].dice.Count-1);
        int responder = 1-fifth.active;
        var wellKey = boardKeys.ReadFinalReplyBoard(wellBoard,responder);
        Require(wellKey.Equals(boardKeys.ReadFinalReplyBoard(personalBoard,responder)) &&
            !wellKey.Equals(boardKeys.ReadFinalReplyBoard(sharedBoard,responder)),
            "Reply boards must merge well and private occupancy but preserve blocked public spaces.");
        normal.Capture(fifth);
        normal.PlanTurn(42,plan,iterations:0,milliseconds:1);
        var fifthResult = new Rules(fifth.Copy());
        foreach (var move in plan) fifthResult.Apply(move.Id);
        Require(normal.EndgameAlgorithm == "placement-minimax" && normal.EndgameNodes > 0 && fifthResult.State.turn == 5 &&
            fifthResult.State.active != fifth.active && !fifthResult.State.placed,
            "The fifth hand did not search through the opponent's last hand.");
        Require(BestOutcome(fifth,fifth.active) == BestOutcome(fifthResult.State,fifth.active),
            "The fifth-hand plan disagreed with exhaustive search against the best reply.");
        while (rules.State.turn < 5)
            rules.Apply(rules.Choices().First(choice=>!choice.id.StartsWith("trade:")).id);
        int seat = rules.State.active;
        var hybrid = minimax.Copy();
        hybrid.finalRoundSearch = "hybrid";
        var exact = new CastleSearch(hybrid,2);
        var finalPlan = new List<CastleMove>();
        adversary.Capture(rules.State);
        adversary.PlanTurn(42,finalPlan,iterations:12000,milliseconds:0);
        exact.Capture(rules.State);
        exact.PlanTurn(42,plan,iterations:12000,milliseconds:0);
        Require(exact.EndgameAlgorithm=="alpha-beta" && exact.EndgameNodes>0 && plan[^1].Is("confirm"),
            "The hybrid did not finish an exact last-hand search.");
        Require(adversary.EndgameAlgorithm=="alpha-beta" && plan.SequenceEqual(finalPlan),
            "Minimax and hybrid disagreed on the solved last-hand plan.");
        normal.Capture(rules.State);
        normal.PlanTurn(42,plan);
        Require(normal.EndgameAlgorithm=="placement-minimax" && plan[^1].Is("confirm"),
            "The standard strong preset did not play a complete last-hand plan.");
        Require(normal.TryFindMove(42,out var first) && first.Equals(plan[0]),
            "The single-move entry point skipped exact settlement.");
        int best = BestOutcome(rules.State,seat);
        var tied = rules.State.Copy();
        tied.placed = true;
        tied.tasks.Add(new Effect("light",1,108));
        tied.well = new[]{0,0};
        Array.Clear(tied.players[seat].resources,0,tied.players[seat].resources.Length);
        normal.Capture(tied);
        normal.PlanTurn(42,finalPlan);
        Require(finalPlan[0].Id == "light:2","Equal-scoring settlements did not favor the farther heron.");
        tied.players[seat].resources[(int)Resource.Coin] = 1;
        normal.Capture(tied);
        normal.PlanTurn(42,finalPlan);
        Require(finalPlan[0].Id == "light:0","Heron distance took priority over a higher rule score.");
        foreach (var move in plan) rules.Apply(move.Id);
        Require(rules.State.phase==Phase.Finished && BestOutcome(rules.State,seat)==best,
            "The exact continuation disagreed with exhaustive scoring.");
        Console.WriteLine("PASS final round searches: per-round budgets, legal Minimax continuation and exact settlement.");

        (int, int) ExactScores(Rules game, CastleEndgameSearch solver)
        {
            var moves = new List<CastleMove>();
            while (game.State.phase != Phase.Finished)
            {
                Require(solver.TryPlan(game.State,moves,true,int.MaxValue,long.MaxValue,default),"Missing exact continuation.");
                foreach (var move in moves) game.Apply(move.Id);
            }
            var scores = game.Scores();
            return (scores[0].player,scores[0].total-scores[1].total);
        }

        int BestOutcome(State state, int originalSeat)
        {
            var position = Rules.ForSimulation(2,collapseEquivalentCourtierChoices:false);
            position.State.CopyFrom(state);
            if (state.phase==Phase.Finished)
            {
                var scores = position.Scores();
                int winningScore = 2*(scores[0].total-scores[1].total)+1;
                return scores[0].player==originalSeat ? winningScore : -winningScore;
            }
            bool maximize = state.active==originalSeat;
            int bestValue = maximize ? int.MinValue : int.MaxValue;
            foreach (var move in position.Choices())
            {
                var child = Rules.ForSimulation(2,collapseEquivalentCourtierChoices:false);
                child.State.CopyFrom(state);
                child.ApplySimulation(move.id,stopAtChance:false);
                int value = BestOutcome(child.State,originalSeat);
                bestValue = maximize ? Math.Max(bestValue,value) : Math.Min(bestValue,value);
            }
            return bestValue;
        }
    }

    static void CheckPromotionEndgame()
    {
        var game = Rules.NewGame(2,1821385628);
        string[] hands = {
            "draft:1 confirm",
            "draft:2 resource:0 resource:0 resource:1 confirm",
            "place:4:12 garden:1 trade:3 confirm",
            "place:8:10 yard:0 confirm",
            "place:6:4 card-row:0 yard:1 domain:0 garden:5 confirm",
            "place:0:0 card-row:1 audience climb:0:2 light:1 confirm",
            "place:5:7 trade:1 confirm",
            "place:3:5 principal:gardener garden:0 pay domain:1 confirm",
            "round-garden:1 round-garden:5 confirm",
            "pay-effect:0 domain:0 pay yard:1 domain:1 confirm",
            "place:10:3 card-row:0 yard:1 trade:0 domain:0 garden:3 confirm",
            "place:16:4 trade:1 card-row:0 yard:1 domain:1 confirm",
            "place:11:2 card-row:1 confirm",
            "place:17:10 confirm",
            "place:13:6 trade:1 principal:warrior yard:1 domain:0 garden:0 skip confirm",
            "place:9:5 principal:gardener garden:4 trade:3 pay garden:3 confirm",
            "round-garden:3 trade:3 pay-effect:0 garden:5 confirm",
            "round-garden:3 round-garden:5 confirm",
            "place:24:10 confirm",
            "place:26:13 skip confirm",
            "place:21:5 principal:gardener garden:1 confirm",
            "place:22:1 card-row:1 audience climb:0:1 light:0 confirm"
        };
        foreach (string hand in hands)
            foreach (string move in hand.Split(' ')) game.Apply(move);

        Require(game.State.round == 3 && game.State.turn == 4,"The promotion replay did not reach the fifth hand.");
        var preset = Program.Current("strong-2p");
        var search = new CastleSearch(preset,2);
        var plan = new List<CastleMove>();
        int seat = game.State.active;
        search.Capture(game.State);
        search.PlanTurn(42,plan);
        foreach (var move in plan) game.Apply(move.Id);
        var exact = new CastleEndgameSearch(preset);
        Require(exact.TryPlan(game.State,plan,true,int.MaxValue,long.MaxValue,default),"Could not solve the promotion reply.");
        foreach (var move in plan) game.Apply(move.Id);
        var scores = game.Scores();
        // Grouping this fifth hand by dice placement alone gives only a ten-point lead.
        Require(game.State.phase == Phase.Finished && scores[0].player == seat && scores[0].total-scores[1].total == 12,
            "Fifth-hand grouping discarded a promotion that limited the opponent's reply.");
    }

    static void CheckResourcePreparation()
    {
        const int seed = 1560813519;
        var preset = Program.Current("strong-2p");
        var review = new CastleTurnReview(2,preset,new CastlePositionKeys());
        var root = new CastleSimulation(2,preset);
        var rules = Rules.NewGame(2,seed);
        string[] prefix = {"draft:1","confirm","draft:2","confirm","place:7:2","card-row:0","confirm",
            "place:2:0","card-row:1","audience","skip","card-row:2","confirm","place:1:6",
            "principal:warrior","yard:0","confirm","place:8:3","card-row:1","confirm","place:0:1","card-row:0","confirm"};
        foreach (string id in prefix) rules.Apply(id);
        root.State.CopyFrom(rules.State);
        int seat = rules.State.active;
        int decisionSeed = unchecked(seed*397+prefix.Length*7919+seat);
        var well = new CastleMove("place:6:7");
        var confirm = new CastleMove("confirm");
        var plan = new List<CastleMove> {well,confirm};
        review.ReviewResourceUse(root,plan,preset.ForRound(1),decisionSeed,0,default);
        Require(plan.SequenceEqual(new[]{well,confirm}),"Expired preparation review changed the plan.");
        review.ReviewResourceUse(root,plan,preset.ForRound(1),decisionSeed,long.MaxValue,default);
        Require(plan[0].Is("place") && plan[0].Second != 7 && plan[^1].Is("confirm") &&
            Encode(rules.State) == Encode(root.State),"The review missed the loaded first-round garden opportunity.");
        foreach (var move in plan) rules.Apply(move.Id);
        Require(rules.State.players[seat].gardeners.Any(garden => garden >= 0),
            "The replacement did not legally deploy a gardener.");
        var search = new CastleSearch(preset,2);
        search.Capture(root.State);
        search.PlanTurn(decisionSeed,plan,iterations:256,milliseconds:0);
        Require(plan.Any(move => move.Is("garden")) && plan[^1].Is("confirm"),
            "The normal turn planner missed the garden deployment in the replay.");

        rules = Rules.NewGame(2,75);
        var ready = rules.State;
        ready.phase = Phase.Playing;
        ready.round = 3;
        ready.turn = 3;
        ready.upcomingDice.Clear();
        ready.active = ready.order[1];
        Array.Clear(ready.rooms,0,ready.rooms.Length);
        ready.yards = new[]{8,13,15,15};
        ready.well = new[]{4,2};
        foreach (var player in ready.players) player.actionCard = 301;
        rules.Current.courtiers[0] = 1;
        rules.Current.courtiers[1] = 2;
        rules.Current.resources[(int)Resource.Coin] = 5;
        var die = rules.Ends().First(die => !rules.IsLow(die));
        var preparation = new CastleMove($"place:{die.id}:7");
        double? Gain(int iron)
        {
            root.State.CopyFrom(ready);
            root.State.players[ready.active].resources[(int)Resource.Iron] = iron;
            var start = root.State.Copy();
            Require(root.TryApply(preparation,out _) && root.TryApply(confirm,out _),"Illegal iron preparation.");
            return review.PreparationGain(start,root.State,long.MaxValue,default);
        }
        Require(Gain(4) >= 2 && Gain(5) == 0,
            "Preparation value did not distinguish the iron that unlocks training from surplus iron.");
        Console.WriteLine("PASS resource preparation: surplus well replaced, a binding iron payment rewarded, and surplus iron ignored.");
    }

    static void CheckDevelopmentPreparation()
    {
        var preset = Program.Current("strong-2p");
        var review = new CastleTurnReview(2,preset,new CastlePositionKeys());
        var next = Rules.NewGame(2,75).State;
        next.phase = Phase.Playing;
        foreach (var player in next.players) player.actionCard = 303;
        next.gardens = new[]{3,7,2,6,4,8};
        next.well = new[]{4,4};
        Array.Clear(next.rooms,0,next.rooms.Length);
        var seat = next.active;
        var playerAtStart = next.players[seat];
        playerAtStart.resources[(int)Resource.Coin] = 5;
        playerAtStart.resources[(int)Resource.Food] = 1;

        double Gain(State start, State settled, Resource resource, int referenceAmount)
        {
            var reference = settled.players[seat].Copy();
            reference.resources[(int)resource] = referenceAmount;
            string before = Encode(settled);
            double result = review.DevelopmentPreparationGain(start,settled,reference,long.MaxValue,default,out _);
            Require(Encode(settled) == before,"Development review mutated the match state.");
            return result;
        }

        Require(Gain(next,next,Resource.Food,0) >= 1 && Gain(next,next,Resource.Food,1) == 0,
            "Development review did not distinguish the food that unlocks a gardener from stocked food.");

        playerAtStart.actionCard = 301;
        playerAtStart.gardeners = new[]{0,1,2,3,5};
        playerAtStart.courtiers[0] = 0;
        playerAtStart.warriors = new[]{2,2,1,-1,-1};
        playerAtStart.resources[(int)Resource.Pearl] = 2;
        next.rooms[0] = 102;
        next.bridge.RemoveAll(die => die.color == 2); // A black domain placement would supply its own pearls.
        double pearlGain = Gain(next,next,Resource.Pearl,1);
        Require(pearlGain >= 2 && Gain(next,next,Resource.Pearl,2) == 0,
            $"Development review did not recognize the pearl that unlocks a promotion: {pearlGain}.");

        var beforeRoundEnd = next.Copy();
        beforeRoundEnd.turn = 5;
        next.turn = 6;
        next.phase = Phase.RoundEnd;
        next.placed = true;
        next.gardens[0] = 2; // Spend three coins to plant another gardener before round two.
        next.gardens[4] = 1;
        next.tasks.Add(new Effect("round-gardens",1,0,new[]{new Effect("garden-repeat",1,0)}));
        playerAtStart.gardeners[3] = -1;
        playerAtStart.resources[(int)Resource.Food] = 5;
        playerAtStart.resources[(int)Resource.Coin] = 3;
        double coinGain = Gain(beforeRoundEnd,next,Resource.Coin,2);
        Require(coinGain >= 1 && Gain(beforeRoundEnd,next,Resource.Coin,3) == 0,
            $"Development review missed a binding right-side garden payment before the next placement: {coinGain}.");
        Console.WriteLine("PASS development preparation: binding food, promotion pearl and round-end coins without surplus credit.");
    }

    static void CheckEvaluationFeatures()
    {
        var baseline = Program.Current("strong-2p");
        foreach (var weights in baseline.rounds)
        {
            weights.actionChain = weights.gardenIncome = weights.opponentPlacement = 0;
        }
        var state = Rules.NewGame(2,75).State;
        state.phase = Phase.Playing;
        state.placed = true;
        foreach (var player in state.players) player.actionCard = 301;
        var p = state.players[state.active];
        p.courtiers[0] = 0;
        p.resources[(int)Resource.Pearl] = 1;
        p.resources[(int)Resource.Seal] = 2;
        state.tasks.Add(Catalog.Gain(Resource.Any));
        state.tasks.Add(Catalog.Do("climb"));

        var features = baseline.Copy();
        foreach (var weights in features.rounds) weights.actionChain = 1;
        var simulation = new CastleSimulation(2,features);
        simulation.State.CopyFrom(state);
        var pearl = new CastleMove("resource:2");
        var food = new CastleMove("resource:0");
        var untouched = Encode(simulation.State);
        Require(simulation.ContinuationAdjustment(pearl) > simulation.ContinuationAdjustment(food) &&
            untouched == Encode(simulation.State),"Only the useful pearl should unlock the pending climb.");
        state.tasks.RemoveAt(1);
        simulation.State.CopyFrom(state);
        Require(simulation.ContinuationAdjustment(pearl) == 0,
            "A pearl with no pending payment was credited for a hypothetical climb.");
        state.tasks.Clear();
        simulation.State.CopyFrom(state);
        Require(simulation.ContinuationAdjustment(new CastleMove("trade:3")) == 0,
            "A free exchange with no pending effect gained a continuation bonus.");

        var gardenPreset = baseline.Copy();
        foreach (var weights in gardenPreset.rounds) weights.gardenIncome = 1;
        var garden = new CastleSimulation(2,gardenPreset);
        var old = new CastleSimulation(2,baseline);
        p.gardeners[0] = 0;
        state.gardens[0] = 7;
        state.phase = Phase.RoundEnd;
        state.roundGardeners.Add(state.active*5);
        double Margin(CastleSimulation evaluation)
        {
            evaluation.State.CopyFrom(state);
            var result = new double[2];
            evaluation.Evaluate(result);
            return Math.Atanh(result[state.active]);
        }
        double queued = Margin(garden)-Margin(old);
        state.roundGardeners.Clear();
        Require(queued > Margin(garden)-Margin(old)+.05,
            "The garden evaluation missed a queued round-end reward.");

        state.phase = Phase.Playing;
        state.placed = false;
        state.turn = 0;
        state.active = state.order[0];
        var replyPreset = baseline.Copy();
        var round = replyPreset.ForRound(1);
        round.opponentPlacement = 1;
        round.opponentSupply = 1;
        round.opponentCost = 0;
        var challenger = state.players[1-state.active];
        challenger.lantern.Add(Catalog.Gain(Resource.Point,10));
        int left = state.bridge.First(die=>die.color == 0).id;
        int right = state.bridge.Last(die=>die.color == 0).id;
        state.spaces[7].dice.AddRange(state.bridge.Where(die=>die.id != left && die.id != right));
        state.bridge.RemoveAll(die=>die.id != left && die.id != right);
        foreach (var die in state.bridge) die.value = 3;
        var reply = new CastleSimulation(2,replyPreset);
        reply.State.CopyFrom(state);
        Require(reply.MoveValue(new CastleMove($"place:{left}:7")) > reply.MoveValue(new CastleMove($"place:{right}:7")),
            "The public reply failed to distinguish which remaining equal die grants lantern.");

        state.phase = Phase.Finished;
        Require(Margin(garden) == Margin(old),
            "Future engine weights changed final outcomes.");

        var weak = Program.Current("weak-2p");
        foreach (var weights in weak.rounds)
            weights.actionChain = weights.gardenIncome = weights.opponentPlacement = weights.deployment = 1;
        var publicRoot = Rules.NewGame(2,1987).State;
        var differentHidden = publicRoot.Copy();
        differentHidden.stewardDeck.Reverse();
        differentHidden.diplomatDeck.Reverse();
        for (int index = 0; index < differentHidden.upcomingDice.Count; index++)
            differentHidden.upcomingDice[index] = 7-differentHidden.upcomingDice[index];
        var weakSearch = new CastleSearch(weak,2);
        var firstPlan = new List<CastleMove>();
        var secondPlan = new List<CastleMove>();
        weakSearch.Capture(publicRoot);
        weakSearch.PlanTurn(251,firstPlan,iterations:64,milliseconds:0);
        weakSearch.Capture(differentHidden);
        weakSearch.PlanTurn(251,secondPlan,iterations:64,milliseconds:0);
        Require(firstPlan.Count > 0 && firstPlan.SequenceEqual(secondPlan),
            "The new evaluation features depended on the weak AI's actual hidden order.");
        Console.WriteLine("PASS evaluation features: thresholds, seal retention, garden queue, legal replies and weak observation.");
    }

    static void VerifyRoundWeights()
    {
        var root = Rules.NewGame(2,37).State;
        var baseline = Program.Current("weak-2p");
        var preset = baseline.Copy();
        for (int i=0; i<State.RoundCount; i++)
            preset.rounds[i] = new AiRoundWeights { score=1+i, immediate=1+i, warrior=.1+i*.2, heron=0 };
        var simulation = new CastleSimulation(2,preset);
        simulation.State.CopyFrom(root);
        simulation.State.players[root.active].resources[(int)Resource.Point]=4;
        simulation.State.players[root.active].resources[(int)Resource.Seal]=1;
        var move = new CastleMove("trade:3");
        double firstMove = simulation.MoveValue(move);
        var utilities = new double[2];
        for (int round=1; round<=State.RoundCount; round++)
        {
            simulation.State.round=round;
            foreach (var phase in round==1 ? new[]{Phase.Draft, Phase.RoundEnd, Phase.Playing} : new[]{Phase.Playing})
            {
                simulation.State.phase=phase;
                simulation.Evaluate(utilities);
                double margin=4.0*round;
                Require(Math.Abs(utilities[root.active]-CastleHeuristics.WinUtility(margin))<1e-9 &&
                    Math.Abs(simulation.MoveValue(move)-firstMove*round)<1e-9,
                    "Move ordering or evaluation did not use the current game round.");
            }
        }

        var flat = JsonNode.Parse(File.ReadAllText(Program.PresetPath(baseline.id))).AsObject();
        foreach (var entry in flat["rounds"].AsArray())
        {
            entry.AsObject().Remove(nameof(AiRoundWeights.sealRetention));
            entry.AsObject().Remove(nameof(AiRoundWeights.deployment));
            entry.AsObject().Remove(nameof(AiRoundWeights.inventoryUse));
            entry.AsObject().Remove(nameof(AiRoundWeights.lanternGrowth));
            entry.AsObject().Remove(nameof(AiRoundWeights.chainPaymentPenalty));
            entry.AsObject().Remove(nameof(AiRoundWeights.heron));
        }
        Require(Program.ReadPreset(flat.ToJsonString()).rounds.All(weights=>weights.sealRetention==0 &&
                weights.deployment==0 && weights.inventoryUse==0 && weights.lanternGrowth==0 && weights.chainPaymentPenalty==0 &&
                weights.heron==1),
            "Older round presets should receive the default evaluation weights.");
        var oldWeights = flat["rounds"][1].AsObject();
        foreach (var entry in oldWeights)
            if (entry.Key != nameof(AiRoundWeights.score) && entry.Key != nameof(AiRoundWeights.warrior))
                flat[entry.Key]=entry.Value.DeepClone();
        flat.Remove("rounds");
        flat["version"]=1;
        var restored = Program.ReadPreset(flat.ToJsonString());
        Require(restored.rounds.All(weights=>weights.score==1 && weights.opportunity==baseline.rounds[1].opportunity &&
                    weights.sealRetention==0 && weights.heron==1) &&
                restored.rounds.Select((weights,index)=>weights.warrior==AiPreset.DefaultWarriorWeight(index+1)).All(value=>value)
            && !ReferenceEquals(restored.rounds[0],restored.rounds[1]),
            "Legacy weights should preserve the legacy fields and receive independent round defaults.");
        Console.WriteLine("PASS phase weights: three rounds, draft, round end, candidate isolation and legacy presets.");
    }

    static void VerifyWarriorWeights()
    {
        foreach (var id in new[]{"weak-2p","strong-2p","weak-multi","strong-multi"})
        {
            var preset=Program.Current(id);
            int count=preset.Duel?2:3;
            var neutral=preset.Copy();
            foreach (var roundWeights in neutral.rounds) roundWeights.warrior=0;
            var weighted=new CastleSimulation(count,preset);
            var original=new CastleSimulation(count,neutral);
            var state=Rules.NewGame(count,37).State;
            state.phase=Phase.Playing;
            state.tasks.Add(Catalog.Do("warrior"));
            int seat=state.active;
            var player=state.players[seat];
            player.courtiers[0]=1;
            player.courtiers[1]=player.courtiers[2]=player.courtiers[3]=1;
            player.warriors[0]=2;
            player.resources[(int)Resource.Iron]=5;
            var yard=new CastleMove("yard:0");
            var principal=new CastleMove("principal:warrior");
            var weightedUtilities=new double[count];
            var originalUtilities=new double[count];
            for (int round=1;round<=State.RoundCount;round++)
            {
                state.round=round;
                weighted.State.CopyFrom(state);
                original.State.CopyFrom(state);
                double placement=weighted.MoveValue(yard)-original.MoveValue(yard);
                double action=weighted.MoveValue(principal)-original.MoveValue(principal);
                weighted.Evaluate(weightedUtilities);
                original.Evaluate(originalUtilities);
                double position=Math.Atanh(weightedUtilities[seat])-Math.Atanh(originalUtilities[seat]);
                Require(placement>0 && action>0 && position>0,
                    id+" must weight realized warrior points in move ordering and position evaluation.");
            }
            weighted.State.phase=original.State.phase=Phase.Finished;
            weighted.Evaluate(weightedUtilities);
            original.Evaluate(originalUtilities);
            Require(weightedUtilities.SequenceEqual(originalUtilities),"Warrior weighting must preserve terminal rewards.");
        }
        Console.WriteLine("PASS warrior weights: placement, action and position scores in all four presets.");
    }

    static void MeasureCopy(State source)
    {
        Require(source!=null,"Copy benchmark requires a pending action.");
        var buffer=State.CreateBuffer(source.players.Length);
        for(int i=0;i<3000;i++) buffer.CopyFrom(source);
        Require(Encode(source)==Encode(buffer),"CopyFrom differs from snapshot.");
        Require(!ReferenceEquals(source.players[0].resources,buffer.players[0].resources) &&
            !ReferenceEquals(source.tasks[0],buffer.tasks[0]) && !ReferenceEquals(source.bridge[0],buffer.bridge[0]) &&
            !ReferenceEquals(source.upcomingDice,buffer.upcomingDice),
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
        var b=new GameResult(new[]{7,9,8},new[]{0,1,2},new[]{1,2,0},Array.Empty<Turn>());
        var stats=Matches.Summarize(new[]{new PairResult(plan,a,b)});
        double expectedReward=.5+(.25+.75*Math.Tanh(1.0/12))/4;
        Require(stats.MeanDifference==3 && stats.WinsA==2 && stats.Draws==0 && stats.CiLow==null &&
            stats.FirstPlaceShare.SequenceEqual(new[]{.5,0,.5}) && stats.PairedWinRate==.75 && stats.PairWinRateLow==null &&
            Math.Abs(stats.PairedReward-expectedReward)<1e-9 &&
            stats.PairRewardLow==null,"The mixed reward or summary is invalid.");
        var reversed=Matches.Summarize(new[]{new PairResult(plan,b,a)});
        Require(Math.Abs(reversed.PairedReward-(1-expectedReward))<1e-9,"A B title must use the same runner-up margin with the opposite sign.");
        var otherChampion=Matches.Summarize(new[]{new PairResult(plan,a,a)});
        Require(otherChampion.PairedReward==.5,"A title for another seat must give a neutral comparison.");
        var preset=Program.Current("weak-multi");
        var tied=new Comparison("first","current",preset,preset,preset,new Budget(4,0),Array.Empty<PairResult>(),otherChampion);
        var biggerHeadToHeadMargin=tied with { NameA="second", Summary=otherChampion with { MeanDifference=12 } };
        Require(Tuning.Rank(new[]{tied,biggerHeadToHeadMargin}).First()==tied,"Multiplayer ranking must use championship rewards.");
        var observations=new[]{(new[]{.2},1.0),(new[]{.8},-1.0)};
        var proposal=GaussianProposal.Next(observations,1,new Random(2));
        Require(proposal[0]>=0 && proposal[0]<=1,"Invalid Gaussian-process proposal.");
    }

    static void CheckMixedRewardTuning()
    {
        var baseline=Program.Current("weak-2p");
        baseline.publicDuelSearch=false;
        baseline.publicDuelPolicy=false;
        baseline.publicDuelValue=null;
        var candidate=baseline.Copy();
        candidate.ForRound(1).immediate+=.1;
        var budget=new Budget(null,null);
        var plans=Matches.Plans(new[]{2},48,new Random(571));
        GameResult Game(int seat,int pointsA,int pointsB)
        {
            var scores=new int[2];
            scores[seat]=pointsA; scores[1-seat]=pointsB;
            var order=new[]{seat,1-seat};
            return new GameResult(scores,order,pointsA>=pointsB?order:order.Reverse().ToArray(),Array.Empty<Turn>());
        }
        var frequentWins=plans.Select((plan,index)=>index<36
            ? new PairResult(plan,Game(plan.FirstSeat,20,20),Game(plan.SecondSeat,21,20))
            : new PairResult(plan,Game(plan.FirstSeat,10,40),Game(plan.SecondSeat,10,40))).ToArray();
        var largeMargins=plans.Select(plan=>
            new PairResult(plan,Game(plan.FirstSeat,40,10),Game(plan.SecondSeat,20,21))).ToArray();
        var winner=new Comparison("frequent wins","current",candidate,baseline,null,budget,frequentWins,Matches.Summarize(frequentWins));
        var margin=new Comparison("large margins","current",candidate,baseline,null,budget,largeMargins,Matches.Summarize(largeMargins));
        Require(winner.Summary.FirstPlaceShare[0]==.75 && winner.Summary.MeanDifference<0 &&
            margin.Summary.MeanDifference>0 && Tuning.Rank(new[]{winner,margin}).First()==margin &&
            margin.Summary.PairedReward>winner.Summary.PairedReward,
            "Candidate ranking did not use the 25/75 mixed reward.");

        TuningReport Report(Comparison result) => new(Tuning.ReportVersion,baseline.id,"promotion",571,1,new[]{2},
            baseline,candidate,new[]{new Stage("final",571,budget,new[]{result})},false);
        Require(!Tuning.Eligible(Report(winner)) && Tuning.Eligible(Report(margin)),
            "Promotion must use the mixed reward acceptance gate.");
        Require(!Tuning.Eligible(Report(margin with { Pairs=margin.Pairs[..47] })),
            "Mixed-reward promotion still requires 48 pairs.");
        var strong=Program.Current("strong-2p");
        var strongCandidate=strong.Copy();
        strongCandidate.duelSelfishPrior=false;
        var winResult=winner with { A=strongCandidate,B=strong };
        var marginResult=margin with { A=strongCandidate,B=strong };
        TuningReport StrongReport(Comparison result) => Report(result) with
            { Preset=strong.id,Incumbent=strong,Challenger=strongCandidate };
        Require(Tuning.Rank(new[]{marginResult,winResult}).First()==winResult &&
            Tuning.Eligible(StrongReport(winResult)) && !Tuning.Eligible(StrongReport(marginResult)),
            "Strong duel promotion must prioritize paired wins over mixed reward.");
        var publicCandidate=candidate.Copy();
        publicCandidate.publicDuelSearch=true;
        var publicWins=winner with { A=publicCandidate };
        var publicMargins=margin with { A=publicCandidate };
        Require(Tuning.Rank(new[]{publicMargins,publicWins}).First()==publicWins &&
            Tuning.Eligible(Report(publicWins) with { Challenger=publicCandidate }) &&
            !Tuning.Eligible(Report(publicMargins) with { Challenger=publicCandidate }),
            "Public duel promotion must prioritize paired wins over mixed reward.");
        Console.WriteLine("PASS tuning rewards: public and strong duel use paired wins.");
    }

    static void CheckHybridReward()
    {
        double narrow=CastleHeuristics.HybridUtility(1,2);
        double wide=CastleHeuristics.HybridUtility(1,20);
        Require(narrow==.25+.75*Math.Tanh(2.0/12) && wide>narrow,"Hybrid reward must include both win and margin.");
        Require(CastleHeuristics.HybridUtility(-1,-2)==-narrow,"Wins and losses must be symmetric.");
    }

    static void CheckTurnPlans()
    {
        bool reachedReveal=false;
        int plannedMoves=0, plans=0;
        var moves=new List<CastleMove>();
        foreach (int count in new[]{2,3,4})
        {
            foreach (var control in new[]{SeatControl.Weak,SeatControl.Strong})
            {
                var preset=Program.Current(AiPreset.Key(control,count));
                var search=CastleSearch.ForGame(preset,count);
                var simulation=new CastleSimulation(count,preset);
                var game=Rules.NewGame(count,27651+count);
                int weakFinalSearches=0;
                while (game.State.phase!=Phase.Finished)
                {
                    int player=game.State.active;
                    search.Capture(game.State);
                    // The third-round boundary can invoke an unlimited proof, regardless
                    // of the MCTS iteration limit. Use a bounded plan for this smoke match.
                    bool boundary = count == 2 && control == SeatControl.Strong && game.State.round == 2 &&
                        (game.State.turn == 5 || game.State.phase == Phase.RoundEnd);
                    search.PlanTurn(7919+plannedMoves,moves,iterations:16,milliseconds:boundary ? 500 : 0,
                        capDuelBoundary:boundary);
                    Require(moves.Count>0 && search.CompletedIterations<=16,"A turn plan exceeded its search budget.");
                    if (control==SeatControl.Weak && game.State.round==State.RoundCount && game.State.phase==Phase.Playing &&
                        game.State.turn>=3*count-2 && !game.State.placed && game.State.tasks.Count==0)
                    {
                        bool sampled = search.CompletedIterations > 0 &&
                            search.EndgameAlgorithm == (count == 2 ? "analysis-ismcts" : "heuristic-ismcts");
                        bool exact = count == 2 && search.PublicWinProbability is >= 0 and <= 1;
                        Require(sampled || exact,
                            "Weak AI did not use its public search for the final placement.");
                        weakFinalSearches++;
                    }
                    simulation.State.CopyFrom(game.State);
                    for (int i=0;i<moves.Count;i++)
                    {
                        Require(game.State.active==player && game.State.phase!=Phase.Finished,"A plan crossed between turns.");
                        var move=moves[i];
                        bool completingDraft = game.State.phase == Phase.Draft && move.Is("confirm");
                        game.Apply(move.Id);
                        simulation.Apply(move);
                        if (simulation.IsChance)
                        {
                            reachedReveal=true;
                            Require(i==moves.Count-1,"A weak plan continued through unrevealed information.");
                        }
                        if (move.Is("confirm") && i < moves.Count-1)
                            Require(count == 2 && control == SeatControl.Weak && completingDraft &&
                                game.State.phase == Phase.Playing && game.State.active == player,
                                "A plan continued past a confirmation outside the joint draft and first placement.");
                    }
                    plans++;
                    plannedMoves+=moves.Count;
                    Require(plannedMoves<4000,"Turn plans did not complete a match.");
                }
                if (control==SeatControl.Weak)
                    Require(weakFinalSearches==2,"Weak AI did not search both final placements.");
            }
        }
        Require(reachedReveal && plannedMoves>plans,"Turn plans did not cover action chains and reveals.");
        Console.WriteLine($"PASS turn plans: {plannedMoves} legal actions in {plans} plans across six matches.");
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

    sealed class CoinTree : IMctsState<CoinTree,int>
    {
        int stage;
        bool won;
        public int Coin { get; private set; }
        public int PlayerToMove=>0;
        public bool IsChance=>stage==1;
        public bool IsTerminal=>stage==3;
        public void CopyFrom(CoinTree source) { stage=source.stage; Coin=source.Coin; won=source.won; }
        public void SampleHidden(Random random) { }
        public void ResolveChance(Random random) { Coin=random.Next(2); stage=2; }
        public int WriteMoves(int[] moves) { moves[0]=0; moves[1]=1; return 2; }
        public void Apply(int move)
        {
            if (stage==0 && move==1) { stage=1; return; }
            won=stage==2 && move==Coin;
            stage=3;
        }
        public double MoveValue(int move)=>0;
        public void Evaluate(double[] utilities) { utilities[0]=won ? 1 : -1; utilities[1]=-utilities[0]; }
    }
}

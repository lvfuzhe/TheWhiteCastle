using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastlePublicEndgame
    {
        const int CacheCapacity = 131072;
        const double RoundingAllowance = 1e-12;
        readonly AiPreset preset;
        readonly bool combineCardRewards;
        readonly bool prioritizeParallelIncome, simplifyCourtierActions, collapseEquivalentCardChoices;
        readonly bool collapseEquivalentCourtierChoices;
        readonly CastlePositionKeys keys = new CastlePositionKeys();
        readonly (CastlePosition Key, Entry Entry)[] cache = new (CastlePosition, Entry)[CacheCapacity];
        readonly List<Level> levels = new();
        readonly List<CastleMove> solvedPlan = new();
        readonly Score firstScore = new(), secondScore = new();
        CastleEndgameSearch deterministic;
        CancellationToken cancellation;
        long deadline;
        int nodeLimit;

        enum Bound { Exact, Lower, Upper }
        readonly struct Entry
        {
            internal readonly double Value;
            internal readonly Bound Type;
            internal readonly string Move;

            internal Entry(double value, Bound type, string move = null)
            {
                Value = value;
                Type = type;
                Move = move;
            }
        }

        sealed class SearchLimit : Exception { }

        sealed class Level
        {
            internal readonly Rules Rules;
            internal readonly List<Choice> Choices = new();
            internal readonly List<(Choice Choice, double Rank)> Ranked = new();
            internal readonly CastleHeuristics Heuristics;

            internal Level(AiPreset preset, bool combineCardRewards, bool simplifyCourtierActions,
                bool collapseEquivalentCourtierChoices)
            {
                Rules = combineCardRewards ? Rules.ForSimulation(2,simplifyActions:true,combineCardRewards:true,
                    simplifyCourtierActions:simplifyCourtierActions,
                    collapseEquivalentCourtierChoices:collapseEquivalentCourtierChoices) :
                    Rules.ForSimulation(2,simplifyForSeat:preset.SimplifyForSeat,
                        collapseEquivalentCourtierChoices:collapseEquivalentCourtierChoices);
                Heuristics = new CastleHeuristics(Rules,preset,2);
            }
        }

        internal CastlePublicEndgame(AiPreset preset, bool combineCardRewards = false,
            bool prioritizeParallelIncome = false, bool simplifyCourtierActions = false,
            bool collapseEquivalentCardChoices = false, bool collapseEquivalentCourtierChoices = true)
        {
            this.preset = preset;
            this.combineCardRewards = combineCardRewards;
            this.prioritizeParallelIncome = prioritizeParallelIncome;
            this.simplifyCourtierActions = simplifyCourtierActions;
            this.collapseEquivalentCardChoices = collapseEquivalentCardChoices;
            this.collapseEquivalentCourtierChoices = collapseEquivalentCourtierChoices;
        }
        internal int Nodes { get; private set; }

        internal void Clear() => Array.Clear(cache,0,cache.Length);

        internal bool TryPlan(State state, List<CastleMove> plan, long stop, int limit, CancellationToken token,
            out double winProbability)
        {
            Start(state,stop,limit,token);
            winProbability = 0;
            var root = levels[0].Rules;
            if (!combineCardRewards && !root.PendingChance && state.stewardDeck.Count <= 1 && state.diplomatDeck.Count <= 1)
            {
                // With at most one card in each pool, any draw has a known result.
                deterministic ??= new CastleEndgameSearch(preset);
                bool solved = deterministic.TryPlanDeterministicWin(state,solvedPlan,limit,stop,token);
                Nodes = deterministic.Nodes;
                if (!solved || solvedPlan.Count == 0) return false;
                winProbability = deterministic.Value > 0 ? 1 : 0;
                plan.Clear();
                foreach (var move in solvedPlan)
                {
                    plan.Add(move);
                    if (move.Is("confirm")) break;
                    root.ApplySimulation(move.Id,stopAtChance:true);
                    if (root.PendingChance) break;
                }
                return true;
            }
            try
            {
                int seat = root.State.active;
                double value = Search(0,double.NegativeInfinity,double.PositiveInfinity);
                winProbability = seat == 0 ? value : 1-value;
                solvedPlan.Clear();
                while (!root.PendingChance && root.State.phase != Phase.Finished && root.State.active == seat)
                {
                    var key = keys.ReadPublic(root.State);
                    if (!TryRead(key,out var entry) || entry.Type != Bound.Exact)
                    {
                        Search(0,double.NegativeInfinity,double.PositiveInfinity);
                        entry = cache[CacheSlot(key)].Entry;
                    }
                    var move = new CastleMove(entry.Move);
                    solvedPlan.Add(move);
                    if (move.Is("confirm")) break;
                    root.ApplySimulation(move.Id,stopAtChance:true);
                }
                if (solvedPlan.Count == 0) return false;
                plan.Clear();
                plan.AddRange(solvedPlan);
                return true;
            }
            catch (SearchLimit) { return false; }
        }

        internal bool TryValue(State state, long stop, int limit, CancellationToken token, out double value)
        {
            Start(state,stop,limit,token);
            try
            {
                value = Search(0,double.NegativeInfinity,double.PositiveInfinity);
                return true;
            }
            catch (SearchLimit)
            {
                value = 0;
                return false;
            }
        }

        void Start(State state, long stop, int limit, CancellationToken token)
        {
            cancellation = token;
            deadline = stop;
            nodeLimit = limit;
            Nodes = 0;
            At(0).Rules.State.CopyFrom(state);
            levels[0].Rules.NormalizePendingCardRewards();
        }

        Level At(int index)
        {
            if (index == levels.Count)
                levels.Add(new Level(preset,combineCardRewards,simplifyCourtierActions,collapseEquivalentCourtierChoices));
            return levels[index];
        }

        double Search(int index, double alpha, double beta)
        {
            cancellation.ThrowIfCancellationRequested();
            if (nodeLimit != int.MaxValue && Nodes >= nodeLimit || Stopwatch.GetTimestamp() >= deadline)
                throw new SearchLimit();
            if (Nodes < int.MaxValue) Nodes++;
            var level = levels[index];
            var rules = level.Rules;
            var state = rules.State;
            if (state.phase == Phase.Finished)
            {
                rules.ScorePlayer(0,firstScore);
                rules.ScorePlayer(1,secondScore);
                return firstScore.total == secondScore.total ? (state.order[0] == 0 ? 1 : 0) :
                    (firstScore.total > secondScore.total ? 1 : 0);
            }

            var key = keys.ReadPublic(state);
            if (TryRead(key,out var cached) && (cached.Type == Bound.Exact ||
                (cached.Type == Bound.Lower && cached.Value >= beta) ||
                (cached.Type == Bound.Upper && cached.Value <= alpha))) return cached.Value;
            var child = At(index+1).Rules;
            if (rules.PendingChance)
            {
                var pool = rules.PendingRefillPool;
                if (pool == null) throw new InvalidOperationException("The public endgame starts in the final round.");
                double sum = 0;
                int count = pool.Count;
                for (int i = 0; i < count; i++)
                {
                    child.State.CopyFrom(state);
                    child.ResolvePublicRefill(i);
                    sum += Search(index+1,double.NegativeInfinity,double.PositiveInfinity);
                    if (i+1 == count) break;
                    double lower = Math.Max(0,sum/count-RoundingAllowance);
                    double upper = Math.Min(1,(sum+count-i-1)/count+RoundingAllowance);
                    if (upper <= alpha) return Store(key,new Entry(upper,Bound.Upper));
                    if (lower >= beta) return Store(key,new Entry(lower,Bound.Lower));
                }
                return Store(key,new Entry(sum/count,Bound.Exact));
            }

            rules.FillChoices(level.Choices, collapseEquivalentCardChoices);
            level.Heuristics.ResetOpponentChoices();
            if (prioritizeParallelIncome) level.Heuristics.PrioritizeParallelIncome(level.Choices);
            level.Ranked.Clear();
            foreach (var choice in level.Choices)
                level.Ranked.Add((choice,choice.id == cached.Move ? double.PositiveInfinity :
                    level.Heuristics.MoveValue(new CastleMove(choice))));
            level.Ranked.Sort((left,right) =>
            {
                int rank = right.Rank.CompareTo(left.Rank);
                return rank == 0 ? string.CompareOrdinal(left.Choice.id,right.Choice.id) : rank;
            });

            bool maximize = state.active == 0;
            double lowerWindow = alpha, upperWindow = beta;
            double best = maximize ? double.NegativeInfinity : double.PositiveInfinity;
            string bestMove = null;
            foreach (var action in level.Ranked)
            {
                child.State.CopyFrom(state);
                child.ApplySimulation(action.Choice.id,stopAtChance:true);
                double value = Search(index+1,alpha,beta);
                if (maximize ? value > best : value < best)
                {
                    best = value;
                    bestMove = action.Choice.id;
                }
                if (maximize) alpha = Math.Max(alpha,best);
                else beta = Math.Min(beta,best);
                if (alpha >= beta || best == (maximize ? 1 : 0)) break;
            }
            return Store(key,new Entry(best,best <= lowerWindow ? Bound.Upper :
                best >= upperWindow ? Bound.Lower : Bound.Exact,bestMove));
        }

        double Store(CastlePosition key, Entry entry)
        {
            cache[CacheSlot(key)] = (key,entry);
            return entry.Value;
        }

        bool TryRead(CastlePosition key, out Entry entry)
        {
            var slot = cache[CacheSlot(key)];
            if (key.Equals(slot.Key))
            {
                entry = slot.Entry;
                return true;
            }
            entry = default;
            return false;
        }

        static int CacheSlot(CastlePosition key) => key.GetHashCode() & (CacheCapacity-1);
    }
}

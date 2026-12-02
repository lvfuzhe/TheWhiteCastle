using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleEndgameSearch
    {
        const int Exact = -1, MaxActions = 128, MaxDepth = 24;
        const int RootChoices = 12, ReplyChoices = 5;
        const int MaxCachedPositions = 262144;
        readonly List<Level> levels = new List<Level>();
        readonly Dictionary<(CastlePosition, int), Entry> table = new Dictionary<(CastlePosition, int), Entry>();
        (CastlePosition Key, Entry Value)[] exactTable;
        readonly CastlePositionKeys keys = new CastlePositionKeys();
        readonly AiPreset preset;
        readonly Level planLevel;
        readonly List<CastleMove> proofPlan = new List<CastleMove>();
        readonly Score own = new Score(), other = new Score();
        int seat, nodeLimit;
        long deadline;
        bool reachedHorizon;
        CancellationToken cancellation;
        CastleDuelValue boundaryValue;

        enum Bound { Exact, Lower, Upper }
        sealed class SearchLimit : Exception { }

        readonly struct Entry
        {
            internal readonly double Value;
            internal readonly Bound Bound;
            internal readonly string Move;

            internal Entry(double value, Bound bound, string move)
            {
                Value = value;
                Bound = bound;
                Move = move;
            }
        }

        sealed class Level
        {
            internal readonly Rules Rules = Rules.ForSimulation(2);
            internal readonly CastleHeuristics Heuristics;
            internal readonly List<Choice> Choices = new List<Choice>(64);
            internal readonly List<(Choice Choice, double Rank)> Ranked = new List<(Choice, double)>(64);
            internal readonly double[] Utilities = new double[2];

            internal Level(AiPreset preset) => Heuristics = new CastleHeuristics(Rules,preset,2);

            internal void Load(State source)
            {
                Rules.State.CopyFrom(source);
                Heuristics.ResetOpponentChoices();
            }
        }

        internal int Nodes { get; private set; }
        internal int CompletedDepth { get; private set; }

        internal CastleEndgameSearch(AiPreset preset)
        {
            this.preset = preset;
            planLevel = new Level(preset);
        }

        Level At(int index)
        {
            if (index == levels.Count) levels.Add(new Level(preset));
            return levels[index];
        }

        internal bool TryPlanToValueBoundary(State state, List<CastleMove> plan, CastleDuelValue value,
            long stop, CancellationToken token)
        {
            boundaryValue = value;
            try
            {
                if (!TryPlan(state,proofPlan,true,int.MaxValue,stop,token)) return false;
                plan.Clear();
                plan.AddRange(proofPlan);
                return true;
            }
            finally
            {
                boundaryValue = null;
                proofPlan.Clear();
            }
        }

        internal bool TryPlan(State state, List<CastleMove> plan, bool exact, int limit, long stop, CancellationToken token)
        {
            seat = state.active;
            nodeLimit = limit;
            deadline = stop;
            cancellation = token;
            Nodes = 0;
            CompletedDepth = 0;
            table.Clear();
            At(0).Load(state);

            if (exact)
            {
                exactTable ??= new (CastlePosition, Entry)[MaxCachedPositions];
                try
                {
                    Search(0,Exact,double.NegativeInfinity,double.PositiveInfinity);
                    return ReadPlan(Exact,plan);
                }
                catch (SearchLimit)
                {
                    plan.Clear();
                    return false;
                }
                finally { Array.Clear(exactTable,0,exactTable.Length); }
            }

            for (int depth = 1; depth <= MaxDepth; depth++)
            {
                reachedHorizon = false;
                try { Search(0,depth,double.NegativeInfinity,double.PositiveInfinity); }
                catch (SearchLimit) { break; }
                ReadPlan(depth,plan);
                CompletedDepth = depth;
                if (!reachedHorizon) break;
            }
            if (plan.Count == 0) ReadPlan(0,plan);
            return true;
        }

        double Search(int index, int depth, double alpha, double beta)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Nodes >= nodeLimit || Stopwatch.GetTimestamp() >= deadline || depth != Exact && index >= MaxActions) throw new SearchLimit();
            Nodes++;
            var level = At(index);
            var rules = level.Rules;
            var state = rules.State;
            if (state.phase == Phase.Finished)
            {
                rules.ScorePlayer(seat,own);
                rules.ScorePlayer(1-seat,other);
                int margin = own.total-other.total;
                int outcome = margin == 0 ? (state.order[0] == seat ? 1 : -1) : Math.Sign(margin);
                return depth == Exact ? 2.0*margin+outcome : CastleHeuristics.HybridUtility(outcome,margin);
            }
            var key = keys.Read(state,includeHidden:true);
            if (TryRead(key,depth,out var previous) && (previous.Bound == Bound.Exact ||
                previous.Bound == Bound.Lower && previous.Value >= beta || previous.Bound == Bound.Upper && previous.Value <= alpha))
                return previous.Value;

            if (boundaryValue != null && CastleDuelTurn.AtValueBoundary(state))
            {
                double estimate = boundaryValue.Evaluate(rules,level.Heuristics,seat);
                exactTable[CacheSlot(key)] = (key,new Entry(estimate,Bound.Exact,null));
                return estimate;
            }

            if (depth == 0)
            {
                reachedHorizon = true;
                level.Heuristics.Evaluate(level.Utilities);
                double estimate = level.Utilities[seat];
                table[(key,depth)] = new Entry(estimate,Bound.Exact,null);
                return estimate;
            }

            rules.FillChoices(level.Choices);
            int count = level.Choices.Count;
            if (depth != Exact)
            {
                RankChoices(level);
                count = Math.Min(count,index == 0 ? RootChoices : ReplyChoices);
            }
            var next = At(index+1);
            bool maximize = state.active == seat;
            double lower = alpha, upper = beta;
            double best = maximize ? double.NegativeInfinity : double.PositiveInfinity;
            string bestMove = null;
            for (int i = 0; i < count; i++)
            {
                var choice = depth == Exact ? level.Choices[i] : level.Ranked[i].Choice;
                next.Load(state);
                next.Rules.ApplySimulation(choice.id,stopAtChance:false);
                double value = Search(index+1,depth == Exact ? Exact : depth-1,alpha,beta);
                if (bestMove == null || (maximize ? value > best : value < best))
                {
                    bestMove = choice.id;
                    best = value;
                }
                if (maximize) alpha = Math.Max(alpha,best);
                else beta = Math.Min(beta,best);
                if (alpha >= beta) break;
            }
            var entry = new Entry(best,best <= lower ? Bound.Upper : best >= upper ? Bound.Lower : Bound.Exact,bestMove);
            if (depth == Exact) exactTable[CacheSlot(key)] = (key,entry);
            else table[(key,depth)] = entry;
            return best;
        }

        static int CacheSlot(CastlePosition key)
        {
            int hash = key.GetHashCode();
            return (hash ^ (hash >> 16)) & (MaxCachedPositions-1);
        }

        bool TryRead(CastlePosition key, int depth, out Entry result)
        {
            if (depth != Exact) return table.TryGetValue((key,depth),out result);
            var cached = exactTable[CacheSlot(key)];
            result = cached.Value;
            return key.Equals(cached.Key);
        }

        static void RankChoices(Level level)
        {
            level.Ranked.Clear();
            foreach (var choice in level.Choices)
                level.Ranked.Add((choice,level.Heuristics.MoveValue(new CastleMove(choice))));
            level.Ranked.Sort((left,right) =>
            {
                int rank = right.Rank.CompareTo(left.Rank);
                return rank == 0 ? string.CompareOrdinal(left.Choice.id,right.Choice.id) : rank;
            });
        }

        bool ReadPlan(int depth, List<CastleMove> plan)
        {
            plan.Clear();
            var root = At(0);
            var line = planLevel;
            line.Load(root.Rules.State);
            var rules = line.Rules;
            while ((depth == Exact || plan.Count < MaxActions) && rules.State.phase != Phase.Finished &&
                rules.State.active == seat && (boundaryValue == null || !CastleDuelTurn.AtValueBoundary(rules.State)))
            {
                cancellation.ThrowIfCancellationRequested();
                string id = null;
                if (depth != 0)
                {
                    var key = keys.Read(rules.State,includeHidden:true);
                    bool cached = TryRead(key,depth,out var found);
                    if (depth == Exact && (!cached || found.Bound != Bound.Exact))
                    {
                        // The bounded cache may have skipped the next state on the winning line.
                        At(0).Load(rules.State);
                        Search(0,Exact,double.NegativeInfinity,double.PositiveInfinity);
                        found = exactTable[CacheSlot(key)].Value;
                        cached = true;
                    }
                    if (cached) id = found.Move;
                }
                if (id == null)
                {
                    rules.FillChoices(line.Choices);
                    RankChoices(line);
                    id = line.Ranked[0].Choice.id;
                }
                var move = new CastleMove(id);
                plan.Add(move);
                if (move.Is("confirm")) return true;
                rules.ApplySimulation(id,stopAtChance:false);
                line.Heuristics.ResetOpponentChoices();
                if (depth > 0) depth--;
            }
            return plan.Count > 0;
        }
    }
}

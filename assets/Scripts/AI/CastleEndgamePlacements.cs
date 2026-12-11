using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleEndgameSearch
    {
        const int RulePointWeight = 2*(Rules.LastInfluenceSpace+1);

        sealed class PlacementLine
        {
            internal readonly int Score;
            internal readonly State After;
            internal readonly List<CastleMove> Moves;

            internal PlacementLine(int score, State after, List<CastleMove> moves)
            {
                Score = score;
                After = after;
                Moves = moves;
            }
        }

        internal bool PlanByPlacement(State state, List<CastleMove> plan, CancellationToken token,
            long stop = long.MaxValue)
        {
            cancellation = token;
            deadline = stop;
            Nodes = CompletedDepth = 0;
            exactTable ??= new (CastlePosition, Entry)[MaxCachedPositions];
            plan.Clear();
            bool finalHand = state.turn == 3*state.players.Length-1;
            try
            {
                At(0).Load(state);
                int actor = state.active;
                int turn = state.turn;
                // On the last hand the opponent has no reply. Maximizing over all
                // placements gives the same result as keeping each placement's best line.
                if (finalHand)
                {
                    SettleTurn(0,actor);
                    ReadSettlement(state,actor,turn,0,plan);
                    return true;
                }

                var candidates = CollectReplyBoards(0,actor);
                int best = int.MinValue;
                int bestMargin = 0;
                int bestInfluence = -1;
                foreach (var line in candidates)
                {
                    int points = line.Score/RulePointWeight;
                    // Once a reply makes this placement lose by a larger margin, further replies cannot restore it.
                    int cutoff = best == int.MinValue ? int.MaxValue : (points-bestMargin+1)*RulePointWeight;
                    At(0).Rules.State.CopyFrom(line.After);
                    int value = AgainstFinalReply(0,line.Score,cutoff,out int margin);
                    int influence = line.Score%RulePointWeight/2;
                    if (value < best || value == best && influence <= bestInfluence) continue;
                    best = value;
                    bestMargin = margin;
                    bestInfluence = influence;
                    plan.Clear();
                    plan.AddRange(line.Moves);
                }
                if (plan.Count == 0) throw new InvalidOperationException("No legal endgame placement.");
                return true;
            }
            catch (SearchLimit)
            {
                // The penultimate hand publishes only complete lines with evaluated replies.
                // A timeout while reconstructing the last hand can leave an incomplete line.
                if (finalHand) plan.Clear();
                return false;
            }
            finally { Array.Clear(exactTable,0,exactTable.Length); }
        }

        // With a cutoff, the result can overestimate the penultimate player's value.
        int AgainstFinalReply(int index, int score, int cutoff, out int margin)
        {
            int reply = SettleTurn(index,At(index).Rules.State.active,cutoff);
            margin = score/RulePointWeight-reply/RulePointWeight;
            int influence = score%RulePointWeight/2;
            int opponentInfluence = reply%RulePointWeight/2;
            bool wonTiebreak = influence == opponentInfluence ? reply%2 == 0 : influence > opponentInfluence;
            return 2*margin + (margin == 0 ? (wonTiebreak ? 1 : -1) : Math.Sign(margin));
        }

        void CheckSettlementBudget()
        {
            cancellation.ThrowIfCancellationRequested();
            if (deadline != long.MaxValue && Stopwatch.GetTimestamp() >= deadline) throw new SearchLimit();
        }

        List<PlacementLine> CollectReplyBoards(int index, int actor)
        {
            var replies = new Dictionary<CastlePosition, PlacementLine>();
            var prefix = new List<CastleMove>();
            VisitSettlements(index,new HashSet<CastlePosition>(),prefix,settledIndex =>
            {
                var rules = At(settledIndex).Rules;
                var key = keys.ReadFinalReplyBoard(rules.State,1-actor);
                int score = SettledScore(rules,actor);
                if (!replies.TryGetValue(key,out var previous) || score > previous.Score)
                    replies[key] = new PlacementLine(score,ConfirmSettlement(settledIndex).Copy(),new List<CastleMove>(prefix));
                return true;
            });
            var candidates = new List<PlacementLine>(replies.Values);
            candidates.Sort((left,right)=>right.Score.CompareTo(left.Score));
            return candidates;
        }

        State ConfirmSettlement(int index)
        {
            var next = At(index+1).Rules;
            next.State.CopyFrom(At(index).Rules.State);
            next.ApplySimulation("confirm",stopAtChance:false);
            return next.State;
        }

        bool VisitSettlements(int index, HashSet<CastlePosition> seen, List<CastleMove> prefix, Func<int,bool> visit)
        {
            CheckSettlementBudget();
            Nodes++;
            var level = At(index);
            var state = level.Rules.State;
            if (!seen.Add(keys.Read(state,includeHidden:true))) return true;
            level.Rules.FillChoices(level.Choices);
            var next = At(index+1);
            foreach (var choice in level.Choices)
            {
                prefix?.Add(new CastleMove(choice));
                if (choice.id == "confirm")
                {
                    if (!visit(index)) return false;
                }
                else
                {
                    next.Rules.State.CopyFrom(state);
                    next.Rules.ApplySimulation(choice.id,stopAtChance:false);
                    if (!VisitSettlements(index+1,seen,prefix,visit)) return false;
                }
                prefix?.RemoveAt(prefix.Count-1);
            }
            return true;
        }

        int SettleTurn(int index, int actor, int cutoff = int.MaxValue)
        {
            CheckSettlementBudget();
            Nodes++;
            var level = At(index);
            var rules = level.Rules;
            var state = rules.State;
            var key = keys.ReadLastHand(state);
            if (TryRead(key,Exact,out var cached) && (cached.Bound == Bound.Exact || cached.Value >= cutoff))
                return (int)cached.Value;
            rules.FillChoices(level.Choices);
            var next = At(index+1);
            int best = int.MinValue;
            string bestMove = null;
            foreach (var choice in level.Choices)
            {
                int value;
                if (choice.id == "confirm") value = SettledScore(rules,actor);
                else
                {
                    next.Rules.State.CopyFrom(state);
                    next.Rules.ApplySimulation(choice.id,stopAtChance:false);
                    value = SettleTurn(index+1,actor,cutoff);
                }
                if (value <= best) continue;
                best = value;
                bestMove = choice.id;
                if (best >= cutoff) break;
            }
            exactTable[CacheSlot(key)] = (key,new Entry(best,best >= cutoff ? Bound.Lower : Bound.Exact,bestMove));
            return best;
        }

        int SettledScore(Rules rules, int actor)
        {
            // Include the automatic exchange when scoring a hand before its confirmation.
            rules.ScorePlayer(actor,own,previewConfirmation:true);
            var state = rules.State;
            var player = state.players[actor];
            int opponentStamp = state.players[1-actor].influenceStamp;
            bool ahead = player.influenceStamp > opponentStamp || player.influenceStamp == opponentStamp && state.order[0] == actor;
            // Pack rule points, heron distance, and initiative in that order.
            return own.total*RulePointWeight + 2*player.Get(Resource.Influence) + (ahead ? 1 : 0);
        }

        void ReadSettlement(State source, int actor, int turn, int scratchIndex, List<CastleMove> moves)
        {
            var rules = planLevel.Rules;
            rules.State.CopyFrom(source);
            while (rules.State.turn == turn)
            {
                cancellation.ThrowIfCancellationRequested();
                var key = keys.ReadLastHand(rules.State);
                if (!TryRead(key,Exact,out var cached) || cached.Bound != Bound.Exact)
                {
                    At(scratchIndex).Load(rules.State);
                    SettleTurn(scratchIndex,actor);
                    cached = exactTable[CacheSlot(key)].Value;
                }
                if (cached.Move == null) throw new InvalidOperationException("Incomplete endgame settlement.");
                moves.Add(new CastleMove(cached.Move));
                rules.ApplySimulation(cached.Move,stopAtChance:false);
            }
        }
    }
}

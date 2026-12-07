using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleEndgameSearch
    {
        internal int FourthHandResult { get; private set; }

        internal bool TryProveFourthHand(State state, List<CastleMove> plan, long stop, CancellationToken token,
            bool winOnly = false)
        {
            cancellation = token;
            deadline = stop;
            Nodes = CompletedDepth = 0;
            try
            {
                CheckSettlementBudget();
                exactTable ??= new (CastlePosition, Entry)[MaxCachedPositions];
                var firstReply = At(0).Rules;
                firstReply.State.CopyFrom(state);
                foreach (var move in plan)
                {
                    CheckSettlementBudget();
                    firstReply.ApplySimulation(move.Id,stopAtChance:false);
                }
                if (firstReply.State.turn != state.turn+1 || firstReply.State.active == state.active)
                    return false;

                var refutations = new Dictionary<CastlePosition, CastleMove[]>();
                int best = FourthHandValue(0,winOnly ? 0 : int.MinValue,refutations);
                if (!winOnly || best < 0)
                {
                    At(0).Load(state);
                    var bestPlan = new List<CastleMove>();
                    ProveFourthActions(0,plan,new List<CastleMove>(),bestPlan,refutations,ref best,winOnly);
                    cancellation.ThrowIfCancellationRequested();
                    if (bestPlan.Count > 0)
                    {
                        plan.Clear();
                        plan.AddRange(bestPlan);
                    }
                }
                cancellation.ThrowIfCancellationRequested();
                FourthHandResult = best;
                CompletedDepth = 3;
                return true;
            }
            catch (SearchLimit) { return false; }
            finally
            {
                if (exactTable != null) Array.Clear(exactTable,0,exactTable.Length);
            }
        }

        void ProveFourthActions(int index, List<CastleMove> hint, List<CastleMove> prefix, List<CastleMove> bestPlan,
            Dictionary<CastlePosition, CastleMove[]> refutations, ref int best, bool winOnly)
        {
            CheckSettlementBudget();
            Nodes++;
            var level = At(index);
            var state = level.Rules.State;
            var key = keys.Read(state,includeHidden:true);
            if (TryRead(key,Exact,out _)) return;

            level.Rules.FillChoices(level.Choices);
            // Finish the hinted line first, then consider every other legal action.
            if (hint != null && index < hint.Count)
            {
                int preferred = level.Choices.FindIndex(choice=>choice.id == hint[index].Id);
                if (preferred > 0)
                    (level.Choices[0],level.Choices[preferred]) = (level.Choices[preferred],level.Choices[0]);
            }
            var next = At(index+1);
            foreach (var choice in level.Choices)
            {
                var move = new CastleMove(choice);
                next.Rules.State.CopyFrom(state);
                next.Rules.ApplySimulation(move.Id,stopAtChance:false);
                prefix.Add(move);
                if (move.Is("confirm"))
                {
                    int value = FourthHandValue(index+1,best,refutations);
                    if (value > best)
                    {
                        best = value;
                        bestPlan.Clear();
                        bestPlan.AddRange(prefix);
                    }
                }
                else ProveFourthActions(index+1,hint != null && index < hint.Count && move.Equals(hint[index]) ? hint : null,
                    prefix,bestPlan,refutations,ref best,winOnly);
                prefix.RemoveAt(prefix.Count-1);
                if (winOnly && best > 0) return;
            }
            // Every visit uses the same root perspective and the incumbent only improves.
            exactTable[CacheSlot(key)] = (key,default);
        }

        int FourthHandValue(int index, int incumbent, Dictionary<CastlePosition, CastleMove[]> refutations)
        {
            CheckSettlementBudget();
            var state = At(index).Rules.State;
            var key = keys.Read(state,includeHidden:true);
            if (TryRead(key,Exact,out var cached) && (cached.Bound == Bound.Exact ||
                cached.Bound == Bound.Upper && cached.Value <= incumbent))
                return (int)cached.Value;

            int actor = state.active;
            int defense = int.MinValue, defenseMargin = 0;
            bool exact = true;
            if (incumbent == int.MinValue)
            {
                foreach (var line in CollectReplyBoards(index,actor))
                {
                    At(index).Rules.State.CopyFrom(line.After);
                    ScoreDefense(index,line.Score);
                }
            }
            else
            {
                var board = keys.ReadFifthHandReplyBoard(state);
                if (refutations.TryGetValue(board,out var reply) && TryReplayFifthHand(index+1,state,reply))
                {
                    // The fourth-hand player's resources can differ even on the same board.
                    ScoreDefense(index+1,SettledScore(At(index+1).Rules,actor));
                }
                exact = defense < -incumbent;
                if (exact)
                {
                    var replies = new Dictionary<CastlePosition, int>();
                    var replyMoves = new List<CastleMove>();
                    exact = VisitSettlements(index,new HashSet<CastlePosition>(),replyMoves,settledIndex =>
                    {
                        var rules = At(settledIndex).Rules;
                        var replyBoard = keys.ReadFinalReplyBoard(rules.State,1-actor);
                        int score = SettledScore(rules,actor);
                        if (!replies.TryGetValue(replyBoard,out int previous) || score > previous)
                        {
                            replies[replyBoard] = score;
                            ConfirmSettlement(settledIndex);
                            ScoreDefense(settledIndex+1,score);
                        }
                        if (defense < -incumbent) return true;
                        if (refutations.Count < MaxCachedPositions) refutations[board] = replyMoves.ToArray();
                        return false;
                    });
                }
            }

            if (defense == int.MinValue) throw new InvalidOperationException("No legal fifth-hand reply.");
            int result = -defense;
            exactTable[CacheSlot(key)] = (key,new Entry(result,exact ? Bound.Exact : Bound.Upper,null));
            return result;

            void ScoreDefense(int replyIndex, int score)
            {
                int cutoff = defense == int.MinValue ? int.MaxValue : (score/RulePointWeight-defenseMargin+1)*RulePointWeight;
                int value = AgainstFinalReply(replyIndex,score,cutoff,out int margin);
                if (value <= defense) return;
                defense = value;
                defenseMargin = margin;
            }
        }

        bool TryReplayFifthHand(int index, State state, CastleMove[] reply)
        {
            var level = At(index);
            level.Rules.State.CopyFrom(state);
            foreach (var move in reply)
            {
                CheckSettlementBudget();
                CastleTurnPlan.FillSearchChoices(level.Rules, level.Choices);
                if (!level.Choices.Exists(choice=>choice.id == move.Id)) return false;
                level.Rules.ApplySimulation(move.Id,stopAtChance:false);
            }
            return level.Rules.State.turn == state.turn+1;
        }
    }
}

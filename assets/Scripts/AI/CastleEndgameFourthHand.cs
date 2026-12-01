using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed partial class CastleEndgameSearch
    {
        internal enum FourthHandProof { Incomplete, Improved, Exact }

        internal FourthHandProof ProveFourthHand(State state, List<CastleMove> plan, long stop,
            CancellationToken token, int limit = int.MaxValue, IReadOnlyList<string> placementOrder = null)
        {
            cancellation = token;
            deadline = stop;
            nodeLimit = limit;
            Nodes = CompletedDepth = 0;
            var bestPlan = new List<CastleMove>();
            FourthHandProof result;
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
                    return FourthHandProof.Incomplete;

                var refutations = new Dictionary<CastlePosition, CastleMove[]>();
                int best = FourthHandValue(0,int.MinValue,refutations);
                At(0).Load(state);
                ProveFourthActions(0,plan,new List<CastleMove>(),bestPlan,refutations,ref best,placementOrder);
                CheckSettlementBudget();
                CompletedDepth = 3;
                result = FourthHandProof.Exact;
            }
            catch (SearchLimit)
            {
                // Only a completed reply search can raise the incumbent.
                if (!preset.retainFourthHandImprovement || bestPlan.Count == 0) return FourthHandProof.Incomplete;
                result = FourthHandProof.Improved;
            }
            finally
            {
                if (exactTable != null) Array.Clear(exactTable,0,exactTable.Length);
            }
            if (bestPlan.Count > 0)
            {
                plan.Clear();
                plan.AddRange(bestPlan);
            }
            return result;
        }

        void ProveFourthActions(int index, List<CastleMove> hint, List<CastleMove> prefix, List<CastleMove> bestPlan,
            Dictionary<CastlePosition, CastleMove[]> refutations, ref int best, IReadOnlyList<string> placementOrder = null)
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
            if (placementOrder != null) OrderFourthHandPlacements(level.Choices,placementOrder);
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
                    prefix,bestPlan,refutations,ref best);
                prefix.RemoveAt(prefix.Count-1);
            }
            // Every visit uses the same root perspective and the incumbent only improves.
            exactTable[CacheSlot(key)] = (key,default);
        }

        static void OrderFourthHandPlacements(List<Choice> choices, IReadOnlyList<string> order)
        {
            // Keep the original hint and every non-placement choice in their slots.
            int slot = 1;
            foreach (string id in order)
            {
                int index = choices.FindIndex(slot,choice=>choice.id == id);
                if (index < 0) continue;
                while (!choices[slot].id.StartsWith("place:",StringComparison.Ordinal)) slot++;
                var preferred = choices[index];
                // Preserve the order of the other placements, including those MCTS never visited.
                for (int next = slot; next <= index; next++)
                {
                    if (!choices[next].id.StartsWith("place:",StringComparison.Ordinal)) continue;
                    (choices[next],preferred) = (preferred,choices[next]);
                }
                slot++;
            }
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
                        refutations[board] = replyMoves.ToArray();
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
                level.Rules.FillChoices(level.Choices);
                if (!level.Choices.Exists(choice=>choice.id == move.Id)) return false;
                level.Rules.ApplySimulation(move.Id,stopAtChance:false);
            }
            return level.Rules.State.turn == state.turn+1;
        }
    }
}

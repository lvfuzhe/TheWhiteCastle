using System;
using System.Collections.Generic;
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

        internal void PlanByPlacement(State state, List<CastleMove> plan, CancellationToken token)
        {
            cancellation = token;
            Nodes = CompletedDepth = 0;
            exactTable ??= new (CastlePosition, Entry)[MaxCachedPositions];
            plan.Clear();
            try
            {
                At(0).Load(state);
                int actor = state.active;
                int turn = state.turn;
                // On the last hand the opponent has no reply. Maximizing over all
                // placements gives the same result as keeping each placement's best line.
                if (turn == 3*state.players.Length-1)
                {
                    SettleTurn(0,actor);
                    ReadSettlement(state,actor,turn,0,plan);
                    return;
                }

                var placements = new Dictionary<(string Placement, CastlePosition PromotionBoard), PlacementLine>();
                CollectPlacements(0,actor,string.Empty,new HashSet<CastlePosition>(),new List<CastleMove>(),placements);
                var candidates = new List<PlacementLine>(placements.Values);
                candidates.Sort((left,right) => right.Score.CompareTo(left.Score));
                int best = int.MinValue;
                int bestMargin = 0;
                int bestInfluence = -1;
                foreach (var line in candidates)
                {
                    int opponent = line.After.active;
                    int points = line.Score/RulePointWeight;
                    // Once a reply makes this placement lose by a larger margin, further replies cannot restore it.
                    int cutoff = best == int.MinValue ? int.MaxValue : (points-bestMargin+1)*RulePointWeight;
                    At(0).Load(line.After);
                    int reply = SettleTurn(0,opponent,cutoff);
                    if (reply >= cutoff) continue;
                    int margin = points-reply/RulePointWeight;
                    int influence = line.After.players[actor].Get(Resource.Influence);
                    int opponentInfluence = reply%RulePointWeight/2;
                    bool wonTiebreak = influence == opponentInfluence ? reply%2 == 0 : influence > opponentInfluence;
                    int outcome = margin == 0 ? (wonTiebreak ? 1 : -1) : Math.Sign(margin);
                    int value = 2*margin + outcome;
                    if (value < best || value == best && influence <= bestInfluence) continue;
                    best = value;
                    bestMargin = margin;
                    bestInfluence = influence;
                    plan.Clear();
                    plan.AddRange(line.Moves);
                }
                if (plan.Count == 0) throw new InvalidOperationException("No legal endgame placement.");
            }
            finally { Array.Clear(exactTable,0,exactTable.Length); }
        }

        void CollectPlacements(int index, int actor, string placement, HashSet<CastlePosition> seen, List<CastleMove> prefix,
            Dictionary<(string Placement, CastlePosition PromotionBoard), PlacementLine> placements)
        {
            cancellation.ThrowIfCancellationRequested();
            Nodes++;
            var level = At(index);
            var state = level.Rules.State;
            if (!seen.Add(keys.Read(state,includeHidden:true))) return;
            level.Rules.FillChoices(level.Choices);
            var next = At(index+1);
            foreach (var choice in level.Choices)
            {
                var move = new CastleMove(choice);
                prefix.Add(move);
                if (move.Is("confirm"))
                {
                    // The die placement and the board left by promotions determine the reply's options.
                    // Within that group, only the actor's points and heron can improve the result.
                    var key = (placement,keys.ReadPromotionBoard(state));
                    int score = SettledScore(level.Rules,actor);
                    if (!placements.TryGetValue(key,out var previous) || score > previous.Score)
                    {
                        next.Rules.State.CopyFrom(state);
                        next.Rules.ApplySimulation(move.Id,stopAtChance:false);
                        placements[key] = new PlacementLine(score,next.Rules.State.Copy(),new List<CastleMove>(prefix));
                    }
                }
                else
                {
                    next.Rules.State.CopyFrom(state);
                    next.Rules.ApplySimulation(move.Id,stopAtChance:false);
                    CollectPlacements(index+1,actor,move.Is("place") ? move.Id : placement,seen,prefix,placements);
                }
                prefix.RemoveAt(prefix.Count-1);
            }
        }

        int SettleTurn(int index, int actor, int cutoff = int.MaxValue)
        {
            cancellation.ThrowIfCancellationRequested();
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
            // Confirmation in the final round leaves rule points and both heron positions intact.
            rules.ScorePlayer(actor,own);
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

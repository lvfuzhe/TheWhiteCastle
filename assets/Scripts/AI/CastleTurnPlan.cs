using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleTurnPlan
    {
        readonly CastlePositionKeys keys;
        readonly CastleSimulation prefix, exchangeFirst, actionFirst;
        readonly Score originalScore = new Score(), deferredScore = new Score();

        internal CastleTurnPlan(int players, AiPreset preset, CastlePositionKeys keys)
        {
            this.keys = keys;
            prefix = new CastleSimulation(players, preset);
            exchangeFirst = new CastleSimulation(players, preset);
            actionFirst = new CastleSimulation(players, preset);
        }

        internal void DeferExchanges(CastleSimulation root, List<CastleMove> plan, CancellationToken cancellation)
        {
            if (plan.Count < 2 || !plan.Exists(move => move.Is("trade"))) return;
            bool changed;
            do
            {
                changed = false;
                prefix.CopyFrom(root);
                for (int index = 0; index < plan.Count - 1; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var move = plan[index];
                    var next = plan[index + 1];
                    if (move.Is("trade") && !next.Is("trade") && !SealRewardWouldOverflow())
                    {
                        if (next.Is("confirm"))
                        {
                            if (CanDeferAtConfirmation(prefix, move, next))
                            {
                                plan.RemoveAt(index);
                                changed = true;
                            }
                            break;
                        }
                        if (CanSwap(move, next, out var movedAction, out var movedExchange))
                        {
                            plan[index] = movedAction;
                            plan[index + 1] = movedExchange;
                            changed = true;
                        }
                    }
                    prefix.Apply(plan[index]);
                }
            } while (changed);
        }

        bool SealRewardWouldOverflow()
        {
            var state = prefix.State;
            if (state.tasks.Count == 0) return false;
            var task = state.tasks[0];
            return task.kind == "gain" && task.arg == (int)Resource.Seal &&
                state.players[state.active].Get(Resource.Seal) + task.amount > Rules.SealLimit;
        }

        bool CanSwap(CastleMove exchange, CastleMove action, out CastleMove movedAction, out CastleMove movedExchange)
        {
            movedAction = movedExchange = default;
            exchangeFirst.CopyFrom(prefix);
            actionFirst.CopyFrom(prefix);
            return exchangeFirst.TryApply(exchange, out _) && !exchangeFirst.IsChance &&
                exchangeFirst.TryApply(action, out _) && !exchangeFirst.IsChance &&
                actionFirst.TryApply(action, out movedAction, enforceDeployment:true) && !actionFirst.IsChance &&
                actionFirst.PlayerToMove == prefix.PlayerToMove &&
                actionFirst.TryApply(exchange, out movedExchange, enforceDeployment:true) && !actionFirst.IsChance &&
                SamePosition();
        }

        internal bool CanDeferAtConfirmation(CastleSimulation before, CastleMove exchange, CastleMove confirm)
        {
            int actor = before.PlayerToMove;
            int seal = (int)Resource.Seal;
            int resource = exchange.First;
            exchangeFirst.CopyFrom(before);
            actionFirst.CopyFrom(before);
            if (!exchangeFirst.TryApply(exchange, out _) || exchangeFirst.IsChance) return false;
            var exchanged = exchangeFirst.State.players[actor].resources;
            int exchangedSeal = exchanged[seal];
            int exchangedResource = exchanged[resource];
            if (!exchangeFirst.TryApply(confirm, out _) || !actionFirst.TryApply(confirm, out _)) return false;
            if (exchangeFirst.IsTerminal || actionFirst.IsTerminal)
                return SameFinalScores(before.State.players.Length);

            var held = before.State.players[actor].resources;
            var deferred = actionFirst.State.players[actor].resources;
            if (deferred[seal] != held[seal] || deferred[resource] != held[resource]) return false;

            // Prove that confirmation has exactly the same rule effects apart
            // from this optional exchange. The next decision can keep the seals
            // or make the exchange if it becomes useful.
            exchanged[seal] = held[seal];
            exchanged[resource] = held[resource];
            bool matches = SamePosition();
            exchanged[seal] = exchangedSeal;
            exchanged[resource] = exchangedResource;
            return matches;
        }

        bool SamePosition() =>
            keys.Read(exchangeFirst.State, includeHidden:true).Equals(keys.Read(actionFirst.State, includeHidden:true));

        bool SameFinalScores(int players)
        {
            if (!exchangeFirst.IsTerminal || !actionFirst.IsTerminal ||
                !exchangeFirst.State.order.AsSpan().SequenceEqual(actionFirst.State.order)) return false;
            for (int seat = 0; seat < players; seat++)
            {
                exchangeFirst.Score(seat, originalScore);
                actionFirst.Score(seat, deferredScore);
                if (originalScore.total != deferredScore.total) return false;
            }
            return true;
        }
    }
}

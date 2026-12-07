using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleTurnPlan
    {
        readonly CastlePositionKeys keys;
        readonly CastleSimulation prefix, exchangeFirst, actionFirst;

        internal CastleTurnPlan(int players, AiPreset preset, CastlePositionKeys keys)
        {
            this.keys = keys;
            prefix = new CastleSimulation(players, preset);
            exchangeFirst = new CastleSimulation(players, preset);
            actionFirst = new CastleSimulation(players, preset);
        }

        internal static void FillSearchChoices(Rules rules, List<Choice> choices)
        {
            rules.FillChoices(choices);
            if (choices.Count > 1 && !rules.SimplifyActions && IsDuelFinalSettlement(rules.State))
            {
                string id = BestFinalExchange(rules.Current);
                if (id.StartsWith("trade-final:",StringComparison.Ordinal))
                {
                    choices.Clear();
                    choices.Add(new Choice(id,"终局兑换两份资源"));
                }
                else choices.RemoveAll(choice => choice.id != id);
            }
        }

        internal static void ExpandFinalExchanges(List<CastleMove> plan)
        {
            for (int index = 0; index < plan.Count; index++)
            {
                var move = plan[index];
                if (!move.Is("trade-final")) continue;
                plan[index] = new CastleMove("trade:"+move.First);
                plan.Insert(++index,new CastleMove("trade:"+move.Second));
            }
        }

        static bool IsDuelFinalSettlement(State state) =>
            state.players.Length == 2 && state.round == State.RoundCount && state.turn is 4 or 5 &&
            state.phase == Phase.Playing && state.placed && state.tasks.Count == 0;

        static string BestFinalExchange(Player player)
        {
            int coins = player.Get(Resource.Coin), seals = player.Get(Resource.Seal);
            if (seals < 2) return "confirm";
            int first = -1, second = -1, same = -1;
            for (int resource = (int)Resource.Food; resource <= (int)Resource.Pearl; resource++)
            {
                int amount = player.resources[resource];
                int points = Rules.BasicResourcePoints(amount);
                if (Rules.BasicResourcePoints(amount+1) > points)
                {
                    if (first < 0) first = resource;
                    else { second = resource; break; }
                }
                else if (same < 0 && amount+2 <= Rules.ResourceLimit((Resource)resource) &&
                    Rules.BasicResourcePoints(amount+2) > points) same = resource;
            }

            // Two different resources take priority even when their cost
            // drops the shared coin/seal score by one point.
            int coinAndSealPoints = Rules.CoinAndSealPoints(coins,seals);
            if (second >= 0 && seals >= 4 && 2 + Rules.CoinAndSealPoints(coins,seals-4) > coinAndSealPoints)
                return $"trade-final:{first}:{second}";
            if (first >= 0 && 1 + Rules.CoinAndSealPoints(coins,seals-2) > coinAndSealPoints)
                return "trade:"+first;
            if (same >= 0 && seals >= 4 && 1 + Rules.CoinAndSealPoints(coins,seals-4) > coinAndSealPoints)
                return $"trade-final:{same}:{same}";
            return "confirm";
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
            if (IsDuelFinalSettlement(before.State)) return false;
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
            if (exchangeFirst.IsTerminal || actionFirst.IsTerminal) return false;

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
    }
}

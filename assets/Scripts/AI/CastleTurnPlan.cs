using System;
using System.Collections.Generic;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleTurnPlan
    {
        readonly CastlePositionKeys keys;
        readonly CastleSimulation prefix, exchangeFirst, actionFirst;
        readonly bool combineCardRewards;
        readonly List<Choice> choices = new List<Choice>();
        readonly List<CastleMove> expanded = new List<CastleMove>();
        Rules simple, live;

        internal CastleTurnPlan(int players, AiPreset preset, CastlePositionKeys keys, bool combineCardRewards = false)
        {
            this.keys = keys;
            this.combineCardRewards = combineCardRewards;
            prefix = new CastleSimulation(players, preset);
            exchangeFirst = new CastleSimulation(players, preset);
            actionFirst = new CastleSimulation(players, preset);
        }

        internal void ExpandGameActions(State root, List<CastleMove> plan, bool stopAtChance, CancellationToken cancellation)
        {
            if (plan.Count == 0 && !combineCardRewards) return;
            simple ??= Rules.ForSimulation(root.players.Length,simplifyActions:true,combineCardRewards:combineCardRewards);
            live ??= Rules.ForSimulation(root.players.Length,collapseEquivalentCourtierChoices:false);
            simple.State.CopyFrom(root);
            simple.NormalizePendingCardRewards();
            live.State.CopyFrom(root);
            expanded.Clear();

            int index = 0;
            bool aligned = ExpandCardRewards();
            while (aligned && index < plan.Count && CanContinue())
            {
                cancellation.ThrowIfCancellationRequested();
                var move = plan[index++];
                var choice = SearchChoice(move);
                var reward = live.State.tasks.Count == 0 ? null : live.State.tasks[0];
                simple.ApplySimulation(move.Id,stopAtChance);

                if (move.Is("resources"))
                {
                    for (int i = 0; i < move.First; i++) Apply("resource:0");
                    for (int i = 0; i < move.Second; i++) Apply("resource:1");
                    for (int i = 0; i < move.Third; i++) Apply("resource:2");
                    if (move.First + move.Second + move.Third < reward.amount) Apply("skip");
                }
                else
                {
                    var exchange = choice.exchange;
                    for (int i = 0; i < exchange.Food; i++) Apply("trade:0");
                    for (int i = 0; i < exchange.Iron; i++) Apply("trade:1");
                    for (int i = 0; i < exchange.Pearl; i++) Apply("trade:2");
                    for (int i = 0; i < exchange.Coins; i++) Apply("trade:3");
                    if (!move.Is("trade-claim")) Apply(move.Id);
                    // An exchange can make the current reward fit and claim it automatically.
                    else if (live.State.tasks.Count > 0 && ReferenceEquals(live.State.tasks[0],reward)) Apply("claim-seals");
                }

                aligned = ExpandCardRewards();
                if (aligned && (move.Is("resources") || choice.exchange.Seals > 0))
                    VerifyReplay(move.Id);
            }

            plan.Clear();
            plan.AddRange(expanded);

            bool CanContinue() => live.State.phase != Phase.Finished && live.State.active == root.active && !live.PendingChance;

            Choice SearchChoice(CastleMove move)
            {
                simple.FillChoices(choices);
                return choices.Find(option => option.id == move.Id) ??
                    throw new InvalidOperationException("Invalid AI search action: " + move.Id);
            }

            bool ExpandCardRewards()
            {
                if (!combineCardRewards || !CanContinue() || !live.TryGetCombinedCardRewardAllocations(out var flexible))
                    return true;
                int total = flexible.First + flexible.Second;
                Span<int> allocation = stackalloc int[3];
                allocation.Clear();
                if (total > 0)
                {
                    // A truncated plan can resume normalizing this reward on the next search.
                    if (index == plan.Count) return false;
                    var move = plan[index++];
                    SearchChoice(move);
                    if (move.Is("resource")) allocation[move.First] = 1;
                    else if (move.Is("resources"))
                    {
                        allocation[0] = move.First;
                        allocation[1] = move.Second;
                        allocation[2] = move.Third;
                    }
                    if (allocation[0] + allocation[1] + allocation[2] != total)
                        throw new InvalidOperationException("Invalid combined card reward: " + move.Id);
                    simple.ApplySimulation(move.Id,stopAtChance);
                }
                var rows = live.State.tasks[0].children;
                int firstRow = rows[0].amount, secondRow = rows[1].amount;
                // Combinable rows contain only gains, with room reserved for all
                // fixed rewards and the entire flexible allocation.
                ApplyCardRow(firstRow,flexible.First,allocation);
                ApplyCardRow(secondRow,flexible.Second,allocation);
                VerifyReplay("card-row:" + secondRow);
                return true;
            }

            void ApplyCardRow(int row, int units, Span<int> allocation)
            {
                Apply("card-row:" + row);
                for (int resource = 0; units > 0; resource++)
                {
                    int count = Math.Min(units,allocation[resource]);
                    for (int i = 0; i < count; i++) Apply("resource:" + resource);
                    allocation[resource] -= count;
                    units -= count;
                }
            }

            void VerifyReplay(string id)
            {
                if (!keys.Read(simple.State,includeHidden:true).Equals(keys.Read(live.State,includeHidden:true)))
                    throw new InvalidOperationException("AI action replay differs from search: " + id);
            }

            void Apply(string id)
            {
                cancellation.ThrowIfCancellationRequested();
                live.FillChoices(choices);
                var legal = choices.Find(option => option.id == id);
                if (legal == null) throw new InvalidOperationException("Invalid AI game action: " + id);
                live.ApplySimulation(id,stopAtChance);
                expanded.Add(new CastleMove(legal));
            }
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

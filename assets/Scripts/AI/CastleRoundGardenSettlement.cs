using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WhiteCastle
{
    internal sealed class CastleRoundGardenSettlement
    {
        const int Width = 4;
        const int MaxActions = 24;
        const int MaxMovesPerPosition = 8;
        const int MaxSuccessors = 160;
        const int RefillSeed = 0x6ab97d;

        // An inexpensive activation check on the rollout path.
        static readonly Effect[] rewards = new Effect[10];

        readonly CastleSimulation probe;
        readonly List<Choice> choices = new();
        readonly List<Choice> continuation = new();
        readonly Score score = new();
        readonly Line[][] lanes = { CreateLanes(), CreateLanes() };
        readonly CastlePositionKeys keys = new();
        readonly HashSet<CastlePosition> reached = new();

        static CastleRoundGardenSettlement()
        {
            for (int i = 0; i < rewards.Length; i++) rewards[i] = Catalog.Garden(i + 1);
        }

        sealed class Line
        {
            internal readonly State State = State.CreateBuffer(2);
            internal readonly CastleMove[] Prefix = new CastleMove[MaxActions];
            internal int Length;
            internal bool SawRefill;
            internal double Value;
        }

        static Line[] CreateLanes()
        {
            var result = new Line[Width];
            for (int i = 0; i < result.Length; i++) result[i] = new Line();
            return result;
        }

        internal CastleRoundGardenSettlement(AiPreset preset, bool simplifyCourtierActions = false,
            bool collapseEquivalentCardChoices = false, bool collapseEquivalentCourtierChoices = true)
        {
            probe = new CastleSimulation(2, preset, simplifyActions: true, useSeatPolicy: false,
                combineCardRewards: true, simplifyCourtierActions: simplifyCourtierActions,
                collapseEquivalentCardChoices: collapseEquivalentCardChoices,
                collapseEquivalentCourtierChoices: collapseEquivalentCourtierChoices);
        }

        static bool PaidGarden(State state, int garden) =>
            garden >= 0 && rewards[state.gardens[garden] - 1].kind == "pay";

        internal static bool Applies(State state)
        {
            if (state.phase != Phase.RoundEnd || state.tasks.Count == 0) return false;
            foreach (var task in state.tasks)
                if (task.kind == "round-gardens")
                    foreach (var child in task.children)
                        if (PaidGarden(state, child.arg)) return true;
            // A public refill can interrupt a paid garden after its menu is gone.
            foreach (int garden in state.players[state.active].gardeners)
            {
                if (!PaidGarden(state, garden)) continue;
                foreach (var die in state.bridge)
                    if (die.color == garden / 2) return true;
            }
            return false;
        }

        internal static int DenialColor(State state, CastleMove move)
        {
            if (!move.Is("place") || state.round >= State.RoundCount || state.turn < 4) return -1;
            int color = -1;
            foreach (var die in state.bridge)
                if (die.id == move.First) { color = die.color; break; }
            if (color < 0) return -1;
            int matching = 0;
            foreach (var die in state.bridge)
                if (die.color == color) matching++;
            if (matching != 1) return -1;
            foreach (int garden in state.players[1 - state.active].gardeners)
                if (garden >= 0 && garden / 2 == color && PaidGarden(state, garden)) return color;
            return -1;
        }

        internal bool Plan(CastleSimulation source, ReadOnlySpan<CastleMove> legalMoves, List<CastleMove> plan,
            CancellationToken cancellation, long deadline, bool prioritizeParallelIncome = true)
        {
            plan.Clear();
            if (legalMoves.Length < 2 || !Applies(source.State)) return false;
            int seat = source.PlayerToMove;
            int round = source.State.round;
            var current = lanes[0];
            current[0].State.CopyFrom(source.State);
            current[0].Length = 0;
            current[0].SawRefill = false;
            int count = 1;
            double best = double.NegativeInfinity;
            var next = lanes[1];
            Span<int> order = stackalloc int[MaxMovesPerPosition];
            Span<double> grades = stackalloc double[MaxMovesPerPosition];
            int successors = 0;

            for (int depth = 0; depth < MaxActions && count > 0; depth++)
            {
                int filled = 0;
                reached.Clear();
                for (int i = 0; i < count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (Stopwatch.GetTimestamp() >= deadline) return plan.Count > 0;
                    var line = current[i];
                    probe.State.CopyFrom(line.State);
                    bool refill = probe.IsChance && probe.State.tasks.Count > 0;
                    if (refill) ResolveProbeRefill();
                    if (depth > 0) probe.FillAnalysisChoices(choices, prioritizeParallelIncome);
                    int length = depth == 0 ? legalMoves.Length : choices.Count;
                    int candidates = 0;
                    for (int index = 0; index < length; index++)
                    {
                        var move = depth == 0 ? legalMoves[index] : new CastleMove(choices[index]);
                        double grade = length <= MaxMovesPerPosition ? 0 : probe.MoveValue(move);
                        int slot = Math.Min(candidates, MaxMovesPerPosition - 1);
                        if (candidates == MaxMovesPerPosition && grade <= grades[slot]) continue;
                        while (slot > 0 && grade > grades[slot - 1])
                        {
                            order[slot] = order[slot - 1];
                            grades[slot] = grades[slot - 1];
                            slot--;
                        }
                        order[slot] = index;
                        grades[slot] = grade;
                        candidates = Math.Min(candidates + 1, MaxMovesPerPosition);
                    }

                    for (int j = 0; j < candidates; j++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (successors++ == MaxSuccessors || Stopwatch.GetTimestamp() >= deadline) return plan.Count > 0;
                        if (j > 0)
                        {
                            probe.State.CopyFrom(line.State);
                            if (refill) ResolveProbeRefill();
                        }
                        var move = depth == 0 ? legalMoves[order[j]] : new CastleMove(choices[order[j]]);
                        probe.Apply(move);
                        bool complete = probe.PlayerToMove != seat || probe.IsChance && probe.State.tasks.Count == 0 ||
                            probe.State.phase != Phase.RoundEnd;
                        bool recordMove = !line.SawRefill && !refill;
                        // At a decision, reserve enough value for the pending effect to
                        // keep its payment and recruitment steps alongside faster lines.
                        double value = BoardValue(seat, round);
                        if (complete)
                        {
                            if (value <= best) continue;
                            best = value;
                            plan.Clear();
                            for (int p = 0; p < line.Length; p++) plan.Add(line.Prefix[p]);
                            if (recordMove) plan.Add(move);
                            continue;
                        }
                        if (!probe.IsChance)
                        {
                            probe.FillAnalysisChoices(continuation, prioritizeParallelIncome);
                            double pending = 0;
                            foreach (var choice in continuation)
                                pending = Math.Max(pending, probe.MoveValue(new CastleMove(choice)));
                            value += .65 * pending;
                        }
                        int slot = Math.Min(filled, Width - 1);
                        if (filled == Width && value <= next[slot].Value || !reached.Add(keys.ReadPublic(probe.State)))
                            continue;
                        var candidate = next[slot];
                        while (slot > 0 && value > next[slot - 1].Value)
                        {
                            next[slot] = next[slot - 1];
                            slot--;
                        }
                        next[slot] = candidate;
                        candidate.State.CopyFrom(probe.State);
                        candidate.Value = value;
                        candidate.SawRefill = line.SawRefill || refill;
                        Array.Copy(line.Prefix, candidate.Prefix, line.Length);
                        candidate.Length = line.Length;
                        if (recordMove) candidate.Prefix[candidate.Length++] = move;
                        filled = Math.Min(filled + 1, Width);
                    }
                }
                (current, next) = (next, current);
                count = filled;
            }
            return plan.Count > 0;
        }

        void ResolveProbeRefill()
        {
            // For candidate comparison use a common hypothetical draw. Its
            // choices are excluded from the returned prefix. The simulation
            // reveals a natural refill and plans again on the observed card.
            bool steward = probe.State.tasks[0].arg < 3;
            int remaining = (steward ? probe.State.stewardDeck : probe.State.diplomatDeck).Count;
            probe.ResolveChance(new Random(RefillSeed + 307 * probe.State.round + 17 * remaining + (steward ? 1 : 2)));
        }

        double BoardValue(int seat, int round)
        {
            double ResourceValue(Player player) =>
                .4 * Math.Min(10, player.Get(Resource.Coin)) + .55 * player.Get(Resource.Seal) +
                .35 * (player.Get(Resource.Food) + player.Get(Resource.Iron) + player.Get(Resource.Pearl));

            double Value(int playerSeat)
            {
                probe.Score(playerSeat, score);
                var player = probe.State.players[playerSeat];
                return score.total + ResourceValue(player) + .12 * player.Get(Resource.Influence) +
                    .35 * (State.RoundCount - round) * player.lantern.Count;
            }

            return Value(seat) - Value(1 - seat);
        }
    }
}

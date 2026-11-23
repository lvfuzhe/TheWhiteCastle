# MCTS + 启发式 Rollout 桌游 AI 移植包

这份文档可单独复制到其他项目。把第 2 节的 C# 提取为 `MctsSearch.cs`，用目标游戏的规则实现状态接口，再用第 3 节的示例检查搜索结果。搜索核心使用纯 C# 8 和标准库，可运行在 Unity 脚本或独立 .NET 工具中。第 4 至 6 节涵盖首页席位配置、弱档与全知强档、四套独立权重、自动调参和对弈评测。第 7 节的提示词可直接带到新项目会话。

模板用于轮流行动的 2 人及以上游戏。一次搜索固定一个根座位，树中每层按当前行动玩家自己的收益选择子节点。每次模拟使用启发式走法补全局面，回传各座位的收益向量。根节点最终按访问次数选走法，访问数相同时选根玩家平均收益较高的一手。

## 1. 接入目标游戏

| 方法或状态 | 目标游戏负责的工作 |
| --- | --- |
| 快照与 `CopyFrom` | 在主线程截取独立的搜索快照。将棋盘、当前行动者、阶段、资源、待处理动作和模拟所需的随机状态复制进可复用缓冲区。用数组或已预分配的集合复用内存。 |
| `WriteMoves` / `Apply` | 以稳定的顺序写入所有合法行动。走法是可按值判等的结构体，包含重放所需的来源、目标、数量或动作类型。执行一步后更新阶段和当前行动者。规则允许跳过时生成显式 `Pass`。 |
| `IsChance` / `ResolveChance` | 把发牌、补牌、掷骰或首次揭示隐藏信息标成随机边界。模板在边界停止扩树，由 rollout 解析。`IsChance` 为真时，解析一次后推进随机事件或进入下一阶段。 |
| `SampleHidden` | 为普通信息档按规则替换所有未知内容，并初始化模拟随机状态。输入快照由观察者视角创建，保留公开信息、已知牌和未知内容的可行集合。完全公开的游戏可以留空。 |
| `MoveValue` | 给合法行动快速打分，负责扩树和 rollout 排序。适合计算即时收益、资源变化、风险增量和可用机会。 |
| `Evaluate` | 给每个座位写入同一量纲的有限收益，建议范围 `[-1, 1]`。终局使用获胜、并列和游戏规则规定的同分规则。截断状态使用当前分、可实现的后续收益和风险。 |

状态类型实现 `IMctsState<TState, TMove>`。`TState` 用引用类型，`TMove` 用实现 `IEquatable<TMove>` 的值类型。座位从 `0` 编号到 `playerCount - 1`。`WriteMoves` 每次写入唯一走法，`MoveValue` 和 `Evaluate` 使用有限数值，`Evaluate` 每次覆盖全部座位的输出。稳定的走法顺序让相同分数的候选在固定种子下可复现。同一个树节点的座位和合法动作集合应由当前信息和行动历史确定。若模拟之间在隐藏揭示前就可能产生不同的行动者或合法集合，应在分歧处截断树，或者为该规则实现信息集搜索或随机节点。

弱档每次迭代重新采样未知信息。若输入含真实牌堆，先按观察者视角构建快照，规范化未知牌的可行集合，再独立采样。用两份公开信息相同、隐藏顺序不同的快照验证同种子下的决策一致性。强档使用第 4 节的完整信息快照，并设置 `sampleHidden: false`。模拟规则可以直接推进已确定的发牌，其余随机边界交给 rollout。

### C# 的 `GameState` 复制

- 将真实局面视为主线程所有。轮到 AI 时截取一次根快照。每个并行搜索器拥有自己的模拟状态、走法数组、收益数组和树节点存储。每次 MCTS 迭代把根快照复制回同一个模拟缓冲区。
- 预先为牌堆、弃牌、供给区和玩家区分配容量。固定长度数组用 `Array.Copy`，列表用预留容量的 `Clear` 加 `AddRange`。复制全部会影响模拟的可变数据，包括挂起动作、阶段、计分标记和随机数状态。动画、UI、复盘及撤销历史可由各自的快照负责。避免在迭代热路径里序列化、反序列化或构造整套状态对象。Azul 在包含可空枚举的二维数组上使用逐格复制，以规避 IL2CPP 的装箱。 [状态复制参考](../Assets/Scripts/AzulSimulation.cs)
- 先验证复制等价性、根快照隔离、随机状态复位和跨回合模拟，再在预热后用 `Stopwatch` 和 `GC.GetAllocatedBytesForCurrentThread` 同时测量耗时与分配。Azul 的 `check` 对比 20,000 次导出再导入和预分配复制，并断言预热后的复用复制在 .NET 工具中分配为 0 B。Unity 和 IL2CPP 应在目标设备上单独测量。 [基准代码](../Tools/AzulAi/Program.cs)

## 2. 可复制的 C# 搜索核心

`maxMoves` 是单一状态的合法动作上限，`treeDepth` 和 `rolloutSteps` 是独立的深度上限，随机事件也占一个 rollout 步。一个搜索器实例拥有一套可写缓冲区，同时只运行一个搜索。`createBuffer` 返回与输入快照内存独立的状态。`CopyFrom` 每次重置全部可变数据。`TryFindMove` 在终局或等待随机事件时返回 `false`，此时由规则层推进。时间上限以毫秒计，只在迭代之间检查。固定种子复测时使用 `milliseconds: 0`。

```csharp
using System;
using System.Diagnostics;
using System.Threading;

namespace PortableBoardAi
{
    public interface IMctsState<TState, TMove>
    {
        bool IsTerminal { get; }
        bool IsChance { get; }
        int PlayerToMove { get; }
        void CopyFrom(TState source);
        void SampleHidden(Random random);
        void ResolveChance(Random random);
        int WriteMoves(TMove[] destination);
        void Apply(TMove move);
        double MoveValue(TMove move);
        void Evaluate(double[] utilities);
    }

    public sealed class MctsSearch<TState, TMove>
        where TState : class, IMctsState<TState, TMove>
        where TMove : struct, IEquatable<TMove>
    {
        private struct Node
        {
            public TMove Move;
            public int FirstChild, NextSibling, ChildCount, Visits;
        }

        private readonly TState simulation;
        private readonly TMove[] moves;
        private readonly int[] path;
        private readonly double[] utilities;
        private readonly int playerCount, treeDepth, rolloutSteps;
        private readonly double exploration, noiseProbability, noiseAmplitude;
        private Node[] nodes = Array.Empty<Node>();
        private double[] totals = Array.Empty<double>();
        private int nodeCount;

        public MctsSearch(Func<TState> createBuffer, int playerCount, int maxMoves,
            int treeDepth = 16, int rolloutSteps = 22, double exploration = 0.75,
            double noiseProbability = 0.10, double noiseAmplitude = 0.5)
        {
            if (createBuffer == null) throw new ArgumentNullException(nameof(createBuffer));
            if (playerCount < 2) throw new ArgumentOutOfRangeException(nameof(playerCount));
            if (maxMoves < 1) throw new ArgumentOutOfRangeException(nameof(maxMoves));
            if (treeDepth < 1) throw new ArgumentOutOfRangeException(nameof(treeDepth));
            if (rolloutSteps < 0) throw new ArgumentOutOfRangeException(nameof(rolloutSteps));
            if (!(exploration >= 0) || double.IsInfinity(exploration))
                throw new ArgumentOutOfRangeException(nameof(exploration));
            if (!(noiseProbability >= 0 && noiseProbability <= 1))
                throw new ArgumentOutOfRangeException(nameof(noiseProbability));
            if (!(noiseAmplitude >= 0) || double.IsInfinity(noiseAmplitude))
                throw new ArgumentOutOfRangeException(nameof(noiseAmplitude));

            simulation = createBuffer() ?? throw new ArgumentException("The state buffer is missing.", nameof(createBuffer));
            this.playerCount = playerCount;
            this.treeDepth = treeDepth;
            this.rolloutSteps = rolloutSteps;
            this.exploration = exploration;
            this.noiseProbability = noiseProbability;
            this.noiseAmplitude = noiseAmplitude;
            moves = new TMove[maxMoves];
            path = new int[checked(treeDepth + 1)];
            utilities = new double[playerCount];
        }

        public bool TryFindMove(TState snapshot, int iterations, int seed, out TMove move,
            bool sampleHidden = true, int milliseconds = 0, CancellationToken cancellation = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (ReferenceEquals(snapshot, simulation)) throw new ArgumentException("Use a detached snapshot.", nameof(snapshot));
            if (iterations < 0) throw new ArgumentOutOfRangeException(nameof(iterations));
            if (milliseconds < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
            cancellation.ThrowIfCancellationRequested();
            move = default;
            if (snapshot.IsTerminal || snapshot.IsChance) return false;

            var started = Stopwatch.GetTimestamp();
            var random = new Random(seed);
            var rootPlayer = snapshot.PlayerToMove;
            simulation.CopyFrom(snapshot);
            var count = ReadMoves();
            move = BestHeuristicMove(count, random, false);
            if (count == 1 || iterations == 0) return true;

            var requiredNodes = checked(iterations + 1);
            if (nodes.Length < requiredNodes)
            {
                nodes = new Node[requiredNodes];
                totals = new double[checked(requiredNodes * playerCount)];
            }
            nodeCount = 1;
            nodes[0] = default;
            Array.Clear(totals, 0, playerCount);
            path[0] = 0;
            for (var iteration = 0; iteration < iterations; iteration++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (iteration > 0 && milliseconds > 0 &&
                    (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency >= milliseconds)
                    break;

                simulation.CopyFrom(snapshot);
                if (sampleHidden) simulation.SampleHidden(random);

                var node = 0;
                var depth = 0;
                while (depth < treeDepth && !simulation.IsTerminal && !simulation.IsChance)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var wideningLimit = 3 + (int)(1.6 * Math.Sqrt(nodes[node].Visits));
                    var child = nodes[node].ChildCount < wideningLimit ? Expand(node) : 0;
                    var expanded = child != 0;
                    if (!expanded) child = BestChild(node, simulation.PlayerToMove);
                    simulation.Apply(nodes[child].Move);
                    path[++depth] = child;
                    node = child;
                    if (expanded) break;
                }

                for (var step = 0; step < rolloutSteps && !simulation.IsTerminal; step++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (simulation.IsChance) simulation.ResolveChance(random);
                    else simulation.Apply(BestHeuristicMove(ReadMoves(), random, true));
                }
                simulation.Evaluate(utilities);
                for (var index = 0; index <= depth; index++)
                {
                    var visited = path[index];
                    nodes[visited].Visits++;
                    for (var seat = 0; seat < playerCount; seat++)
                        totals[visited * playerCount + seat] += utilities[seat];
                }
            }

            var best = 0;
            for (var child = nodes[0].FirstChild; child != 0; child = nodes[child].NextSibling)
                if (best == 0 || nodes[child].Visits > nodes[best].Visits ||
                    (nodes[child].Visits == nodes[best].Visits && Mean(child, rootPlayer) > Mean(best, rootPlayer)))
                    best = child;
            if (best != 0) move = nodes[best].Move;
            return true;
        }

        private int ReadMoves()
        {
            var count = simulation.WriteMoves(moves);
            if (count < 1 || count > moves.Length)
                throw new InvalidOperationException("A decision state must write one or more legal moves within the buffer.");
            return count;
        }

        private TMove BestHeuristicMove(int count, Random random, bool allowNoise)
        {
            var useNoise = allowNoise && noiseProbability > 0 && random.NextDouble() < noiseProbability;
            var bestIndex = 0;
            var bestValue = double.NegativeInfinity;
            for (var index = 0; index < count; index++)
            {
                var value = simulation.MoveValue(moves[index]);
                if (useNoise) value += noiseAmplitude * random.NextDouble();
                if (value <= bestValue) continue;
                bestValue = value;
                bestIndex = index;
            }
            return moves[bestIndex];
        }

        private int Expand(int parent)
        {
            var count = ReadMoves();
            if (nodes[parent].ChildCount >= count) return 0;
            var bestIndex = -1;
            var bestValue = double.NegativeInfinity;
            for (var index = 0; index < count; index++)
            {
                var move = moves[index];
                var child = nodes[parent].FirstChild;
                while (child != 0 && !nodes[child].Move.Equals(move)) child = nodes[child].NextSibling;
                if (child != 0) continue;
                var value = simulation.MoveValue(move);
                if (value <= bestValue) continue;
                bestValue = value;
                bestIndex = index;
            }
            if (bestIndex < 0) return 0;

            var created = nodeCount++;
            nodes[created] = new Node { Move = moves[bestIndex], NextSibling = nodes[parent].FirstChild };
            Array.Clear(totals, created * playerCount, playerCount);
            nodes[parent].FirstChild = created;
            nodes[parent].ChildCount++;
            return created;
        }

        private int BestChild(int parent, int player)
        {
            var best = 0;
            var bestValue = double.NegativeInfinity;
            var parentLog = Math.Log(nodes[parent].Visits);
            for (var child = nodes[parent].FirstChild; child != 0; child = nodes[child].NextSibling)
            {
                var value = Mean(child, player) + exploration * Math.Sqrt(parentLog / nodes[child].Visits);
                if (value <= bestValue) continue;
                bestValue = value;
                best = child;
            }
            if (best == 0) throw new InvalidOperationException("A visited decision node has no selectable child.");
            return best;
        }

        private double Mean(int node, int player) => totals[node * playerCount + player] / nodes[node].Visits;
    }
}
```

## 3. 可运行的最小验证

下面是独立的取石子规则。两名玩家轮流取一枚或两枚，取到最后一枚的玩家获胜。起始四枚时，取一枚可以留下三枚的必胜局面。把本节放入 `Smoke.cs`，与第 2 节一起编译为控制台程序，执行后应输出 `PASS`。在 Unity 使用第 2 节时，`Smoke.cs` 可留在独立验证项目。

```csharp
using System;
using System.Threading;
using PortableBoardAi;

internal sealed class Stones : IMctsState<Stones, int>
{
    public int Remaining = 4;
    public bool UseChance;
    public int PlayerToMove { get; private set; }
    public bool IsTerminal => Remaining == 0;
    public bool IsChance { get; private set; }

    public void CopyFrom(Stones source)
    {
        Remaining = source.Remaining;
        PlayerToMove = source.PlayerToMove;
        UseChance = source.UseChance;
        IsChance = source.IsChance;
    }

    public void SampleHidden(Random random) { }
    public void ResolveChance(Random random)
    {
        if (!IsChance) throw new InvalidOperationException("No pending chance event.");
        IsChance = false;
    }

    public int WriteMoves(int[] destination)
    {
        var count = Math.Min(2, Remaining);
        for (var index = 0; index < count; index++) destination[index] = index + 1;
        return count;
    }

    public void Apply(int move)
    {
        if (IsChance || move < 1 || move > 2 || move > Remaining) throw new InvalidOperationException("Illegal move.");
        Remaining -= move;
        PlayerToMove = 1 - PlayerToMove;
        IsChance = UseChance && !IsTerminal;
    }

    public double MoveValue(int move) => move;

    public void Evaluate(double[] utilities)
    {
        utilities[PlayerToMove] = IsTerminal ? -1 : 0;
        utilities[1 - PlayerToMove] = IsTerminal ? 1 : 0;
    }
}

internal static class Smoke
{
    public static void Main()
    {
        var root = new Stones();
        var engine = new MctsSearch<Stones, int>(() => new Stones(), playerCount: 2, maxMoves: 2);
        if (!engine.TryFindMove(root, 0, 17, out var fallback) || fallback != 2)
            throw new Exception("Heuristic fallback failed.");
        if (!engine.TryFindMove(root, 128, 17, out var first) || first != 1 ||
            !engine.TryFindMove(root, 128, 17, out var replay) || first != replay ||
            root.Remaining != 4 || root.PlayerToMove != 0)
            throw new Exception("Search, reproducibility or snapshot isolation failed.");
        if (engine.TryFindMove(new Stones { Remaining = 0 }, 128, 17, out _))
            throw new Exception("Terminal state returned a move.");
        var chanceRoot = new Stones { UseChance = true };
        if (!engine.TryFindMove(chanceRoot, 128, 17, out var throughChance) || throughChance != 1)
            throw new Exception("Rollout did not handle the chance boundary.");
        chanceRoot.Apply(1);
        if (engine.TryFindMove(chanceRoot, 128, 17, out _))
            throw new Exception("A pending chance event returned a move.");
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            try
            {
                engine.TryFindMove(root, 128, 17, out _, cancellation: stop.Token);
                throw new Exception("Search ignored cancellation.");
            }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("PASS");
    }
}
```

## 4. 首页席位设置与 AI 信息权限

按选定人数显示每个席位的姓名输入框，每个输入框下提供 `玩家 / 强 / 弱` 三态选择。每席独立配置，Azul 的按钮按 `玩家 → 弱 → 强 → 玩家` 循环。姓名留空时用控制类型和席位号生成默认名。开始游戏时把当前有效席位的姓名和控制类型写入本局配置，计分、排行榜和复盘沿用这份姓名。 [首页与开局](../Assets/Scripts/AzulBootstrap.cs) · [席位按钮与 AI 接入](../Assets/Scripts/AzulAiUi.cs)

| 席位 | 出手方式与可见信息 |
| --- | --- |
| 玩家 | 接收手动操作，按正常游戏规则显示信息。 |
| 弱 | 启发式 rollout 使用该席可见信息。未知牌、隐藏资源和未揭示结果由独立模拟随机数采样。 |
| 强 | 开启全知模式。该席的搜索可读取开局已随机生成的全部游戏信息，例如牌堆顺序、隐藏手牌、预生成事件，以及重现已确定后续发牌所需的随机状态。 |

全知信息放进强档的独立搜索快照。随玩家未来行动而变化的结果仍由模拟规则推进。例如 Azul 的强档保留真实袋序和随机状态，结算后可准确预测补袋与分发。结算前，预测特征只使用已经确定的袋序前缀，因为本轮弃砖仍会改变补袋内容。两档共用合法走法和计分规则，并用各自的搜索种子与独立缓冲区。 [全知搜索与预判](../Assets/Scripts/AzulAi.cs) · [已知分发的模拟](../Assets/Scripts/AzulSimulation.cs)

在 Unity 主线程创建快照，后台执行搜索，再回到主线程提交。进入人工席、撤销、切局或返回首页时，按当前流程取消或丢弃已经失效的任务。提交前核对局面版本、轮到的席位、回合阶段和动作合法性。混合对局中应验证每次出手都使用对应席位的强度和人数预设。

## 5. 共享估值与四套独立权重

四套预设共用公开特征的走法打分与局面估值函数，各自保存特征权重、探索系数和 rollout 噪声。强档增加全知预判函数。2 人局增加对手估值函数。通过强度与人数选择预设，3 人和 4 人共用 `multi`，在复测中分别覆盖。四套预设各自对照同档当前基线，独立训练、验收、应用。 [搜索器与预设](../Assets/Scripts/AzulAi.cs)

| 预设 | 公共特征与独立权重 | 强档未来预判 | 双人对手估值 |
| --- | --- | --- | --- |
| `weak-2p` | 启用 | 关闭 | 启用 |
| `weak-multi` | 启用 | 关闭 | 关闭 |
| `strong-2p` | 启用 | 启用 | 启用 |
| `strong-multi` | 启用 | 启用 | 关闭 |

| 特征 | 计算方法 |
| --- | --- |
| 即时收益 | 本手新增得分、资源和目标进度，扣除本手新增的消耗或罚分。 |
| 后续机会 | 计算仍可完成的目标、可用位置、资源组合或剩余回合。未完成目标按完成概率或进度折算。 |
| 下一手罚分风险 | 根据公开可拿资源和本方容纳能力，估算额外溢出、弃置或惩罚。多人局可按出手顺序折扣。 |
| 下一轮罚分风险 | 在当前轮已结算的局面，按剩余槽位和公开分布模型评估下一轮溢出风险。没有真实分布时使用明确记录的近似模型。 |
| 双人对手特征 | 用 `OpponentDraftWeight` 估算本手改变公开供应后压低对手多少拿取收益，用 `OpponentFloorWeight` 估算对手下一手至少会新增多少罚分。 |
| 强档完全信息特征 | 用 `ForecastWeight` 估算强档已知的未来供应能带来多少收益。权重为零可做预判特征的开关对照。 |

例如先为每席计算 `raw = 当前得分 + 加权潜在收益 - 加权风险`，再选取该席与领先对手的分差 `margin`，用 `margin / (10 + Abs(margin))` 压到 `[-1, 1]`。常数 `10` 只是分差量级的起点，应按目标游戏的得分范围调整。终局直接根据游戏目标、胜负及并列计算收益。合作游戏应按团队目标定义每席收益。

用差值区分已得分和未来价值。地板上已有的惩罚由现有扣分特征处理，`VisibleFloorRiskWeight` 和 `NextRoundFloorRiskWeight` 衡量预期新增的风险。强档预判只加尚未折进局面分的价值。移植时应给共享风险、强档预判和双人对手模块各写典型局面测试，并检查扩展在适用的档位与人数下启用。

## 6. 对弈评测与贝叶斯调参

### `iterate` 与 `apply`

1. 为四套预设分别定义版本、参数范围和默认值。`iterate` 通过 `--mode weak|strong` 和 `--players 2|multi` 选择本轮基线与目标文件。候选只改动该档适用的参数。
2. 在基线附近采样，用高斯过程拟合参数到配对平均分差的关系，按期望改进选出下一组参数。同一阶段的候选使用相同的种子换座对打。用互相独立的种子做粗筛、复排、预筛和终测。将搜索预算逐步提高到接近实战的水平，把终测留给复排后仍有优势的候选。基线、档位与搜索预算一致的历史训练观测可以用于后续提议，送入本轮排名的候选要在本轮种子下重新评测。
3. 每轮先保存 JSON，记录档位、参数版本、基线、候选、种子、评测预算、配对结果和 `EligibleToApply`。Azul 的验收条件是候选不同于当前基线，终测至少 48 对对局并覆盖所选人数和墙面，配对分差的近似 95% 区间下界大于零，且配对胜率至少 50%。`quick` 用于试跑，`standard` 和 `deep` 用于自动迭代。较长的评测可以预设轮数，并为最终确认留出一批新种子。
4. 输出 `eligible to apply=False` 后，默认用新种子继续迭代。首个 `eligible to apply=True` 对应的报告保存后，自动执行 `apply` 更新目标预设并退出。`apply` 重算验收指标并验证报告版本、档位、人数和当前基线，然后持锁替换预设文件。基线在调参期间变更时，保留报告供排查。

`--once` 只跑一轮，`--rounds N` 限制最大轮数，`--no-apply` 只写报告。`--seed` 指定起始种子，`--jobs` 设置并行度。按 `Ctrl+C` 停止时保留已完成的报告。四个档位分别执行，下面是强档双人局的默认自动流程。 [调参实现](../Tools/AzulAi/AiIteration.cs) · [贝叶斯提议](../Tools/AzulAi/Tuner.cs)

```powershell
dotnet run --project Tools/AzulAi/AzulAi.Tools.csproj -c Release -- iterate deep --mode strong --players 2
dotnet run --project Tools/AzulAi/AzulAi.Tools.csproj -c Release -- apply 'Logs/ai-tuning/strong/2p/报告文件名.json'
```

### Azul 的 `deep` 配置

强档双人局每轮搜索一个参数组，最多粗筛 12 个候选（每组 24 对，每步 320 次搜索），最多复排 4 个候选（32 对，每步 1200 次）。历史终测可提名一个候选参加复排和实战预筛。基线变动后，只移植基线值相同的参数组，整套权重在当前基线和新种子上重新对比。每轮至多实战预筛 2 个候选。首批打 24 对，分差的 95% 区间上界低于零时结束该候选的筛选，其余补到 48 对。首批领先的候选换种子再打 48 对。两批都领先、合计平均分差至少 0.5 分、合计配对胜率至少 50% 才有资格进入独立终测。终测使用新的种子，场数按合计预筛波动预先确定在 96 至 768 对。预筛和终测沿用游戏内搜索预算，每步最多 3200 次、5000 毫秒。`--rounds N` 可限制运行轮数。

其他档位的预算如下。

| 阶段 | 参评方案 | 每组对局数 | 每步搜索上限 |
| --- | --- | --- | --- |
| 粗筛 | 48 个试验位中，当前预设直接记零分差，其余 47 组参评 | 24 对 | 64 次 |
| 复筛 | 粗筛排名最高的 6 组不同候选 | 32 对 | 弱档 120 次，强档 240 次 |
| 终测 | 复筛第一名 | 96 对 | 弱档 240 次，强档 720 次 |

终测采用与游戏相同的迭代上限，并用固定迭代预算复现结果。控制台每完成 12 对终测会打印一次进度。JSON 报告保存在 `Logs/ai-tuning/{weak|strong}/{2p|multi}`。`Rerank` 记录复排种子、预算和排名，强档双人局的 `Focused` 还记录参数组、复用观测、预筛结果及是否跳过终测。强档双人局复排没有正分候选时直接结束本轮。 [分组搜索](../Tools/AzulAi/AiFocusedIteration.cs)

仓库根目录下的 Bash 脚本默认跑一轮强档双人局并生成报告。用 `--mode` 和 `--players` 切换目标，加 `--apply` 可在终测通过时更新预设。 [执行脚本](../Tools/AzulAi/iterate-deep.sh)

```bash
./Tools/AzulAi/iterate-deep.sh --seed 64253191 --jobs 4
```

### `match` 与 `preset-match`

`match` 比较当前强档和弱档，可以选择 2、3、4 人局和墙面模式。每个种子打两局，交换两档座位，两边使用相同的每步搜索次数。多人局的其他席位使用当前弱档预设。`--pairs` 指每种人数和墙面的配对数。报告保存在 `Logs/ai-matches`。 [对弈实现](../Tools/AzulAi/AiIteration.cs)

`preset-match` 比较两套或三套强档双人权重。输入可以是 `current`、预设 JSON，或报告中的 `#challenger` / `#incumbent`。`--pairs` 指每个组合的总配对数，彩色和灰色墙面各半。报告保存到 `Logs/ai-preset-match`，含分墙面胜负、配对分差和每步耗时。用新种子、`--iterations 3200 --milliseconds 5000 --promotion-report` 可按当前实战预算为选定候选生成独立应用报告。 [预设对打实现](../Tools/AzulAi/AiPresetMatch.cs)

```powershell
dotnet run --project Tools/AzulAi/AzulAi.Tools.csproj -c Release -- match --players all --wall both --pairs 24 --iterations 144 --seed 41769013
dotnet run --project Tools/AzulAi/AzulAi.Tools.csproj -c Release -- preset-match --preset current --preset 'Logs/ai-tuning/strong/2p/报告文件名.json#challenger' --pairs 96 --iterations 720
```

| 指标 | 统计口径 |
| --- | --- |
| 逐局胜率 | 每局按终局分数与游戏的同分规则判胜负。Azul 同分时比较完成的横行数，再同则记平局。 |
| 配对分差和配对胜率 | 每对用同种子换座后的两局平均分差作为一个样本。正分差计一胜，零分差计半胜。调参使用这组指标判断是否应用。 |
| 多人局第一名份额 | 统计参评席位和其他席位的全桌第一名份额，并列者平分份额。 |

提交 `e6e3b66` 采用了种子 `725114287` 的独立复验结果。192 对测试每步固定 720 次搜索，候选的平均分差为 `+1.45`，近似 95% 区间为 `[+0.17, +2.73]`，配对胜率为 `55.7%`，通过验收并写入强档双人预设。 [强档双人预设](../Assets/Resources/Azul/ai-parameters-strong-2p.json)

### 多轮未通过时怎么调整

- **先判断优势在哪一步消失。** 固定候选和基准，用粗筛预算跑一批新种子，再用同一批新种子提高每步搜索次数。前后两次比较分别揭示换样本和提高预算对分差的影响。如果候选在接近实战预算时持续落后，优先改筛选或缩小搜索范围。如果固定候选仍小幅领先、区间跨过零，可为该候选预先设定更大的独立样本量再验证。
- **再按参数组缩小范围。** 围绕当前预设，每次只动一组，如对手抢砖与罚分、下轮预测、探索系数与 rollout 噪声。先固定其余参数和种子，做一次功能开关对照或小范围搜索。Azul 的 `compare --duel-only` 和 `compare --risk-only` 可分别检查对手估值和罚分风险，完整 `compare` 还包含下轮预测的开关对照。[对照命令](../README.md)
- **接近实战预算的调参仍无收益时，再试新的局面判断。** 例如在 Azul 的截断局面中，判断对手能否下一手拿齐所需的砖，在本轮结算时完成墙面横行并触发终局。用典型局面确认特征何时触发，再让旧估值和新估值以相同出招时限换座对弈，同时记录胜率、分差和每步耗时。

接入验收包含规则与模拟走法一致、搜索不修改快照、固定种子可复现、弱档对隐藏顺序独立、终局和跳过行动得到正确处理、同种子换座评测、复用状态的时间与分配统计。将纯启发式 `iterations = 0` 作为最小可运行基线，再用 `match` 评估搜索和新增特征的收益。

## 7. 导入新项目会话的提示词

把本文件复制到目标仓库的 `docs/MCTS-ROLLOUT-AI.md`，或与下面的提示词一起附到新会话。

```text
请读取我附上的《MCTS + 启发式 Rollout 桌游 AI 移植包》，或当前仓库的 docs/MCTS-ROLLOUT-AI.md，并把这个框架接入当前项目。

1. 检查当前仓库的规则、状态结构、合法行动、回合推进、随机和隐藏信息、终局及同分规则。复用现有规则，按本文模板实现 MCTS、启发式 rollout 和搜索接口。C# 项目在开始搜索时创建独立根快照，每次迭代以 CopyFrom 将根状态重置到预分配缓冲区。复用走法、树节点与收益数组。验证快照隔离、随机数复位和预热后的复制耗时、内存分配。

2. 首页按人数显示各席位的姓名输入框，输入框下提供独立的玩家 / 强 / 弱开关。开局保存姓名和控制类型。强档启用全知模式，搜索可读取开局已随机生成的全部游戏信息和重现这些结果所需的随机状态。弱档从观察者视角采样未知信息。保留合法动作和阶段约束，后台搜索支持取消，回到主线程校验局面和动作后出手。

3. 共用公开特征的走法评分和局面估值，实现即时收益、后续机会及下一手或下一轮的罚分风险。为强档加独立的全知预判函数，为双人局加独立的对手估值函数。弱双人、弱多人、强双人、强多人各自保存完整权重和搜索参数，并单独训练、复测和应用。

4. 实现 check、iterate 和 apply。用高斯过程和期望改进提议候选，分组搜索，同阶段用同种子换座对比，跨阶段使用独立种子。先写报告，再读取 eligible to apply。为 False 时自动换种子继续，为 True 时自动调用 apply 并退出。为单轮、最大轮数、只出报告及手动应用提供参数。应用前验证档位、报告、门槛和当前基线。

5. 在同一命令行工具实现 match 和 preset-match，对不同档位、当前权重和历史候选做同种子换座测试。提供固定搜索次数和实战时间上限的对比，输出逐局胜率、平局、配对分差与区间、每步耗时，以及可复跑的报告。多人局注明其他席位的预设并记录全桌第一名份额。执行最小验证，给出实际可运行的命令、结果和文件路径，按目标仓库的工作约定交付。
```

在 Azul 仓库可查看原始搜索、状态复制、调参与对弈入口。移植包自带模板，在目标项目中使用时只需复制本文件。[搜索与估值](../Assets/Scripts/AzulAi.cs) · [状态复制](../Assets/Scripts/AzulSimulation.cs) · [迭代与对弈](../Tools/AzulAi/AiIteration.cs) · [参数提议](../Tools/AzulAi/Tuner.cs)

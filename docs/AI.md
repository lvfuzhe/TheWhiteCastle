# 姬路城 AI 搜索与评测

首页先选 2、3 或 4 人，为每个席位保存姓名和玩家、强 AI 或弱 AI 控制类型。强 AI 可读取开局确定的骰子和牌序，弱 AI 只使用公开信息并采样未知内容。每次搜索建立独立快照，规划当前席位的动作链，后台搜索支持取消，主线程提交前复核局面和合法动作。

四套预设通过文件名对应强弱档和人数。常规 MCTS 终局回报使用 25% 第一名结果和 75% 压缩分差。多人局按并列第一份额计算结果项，终局规则和同分顺序由规则层提供。[预设目录](../assets/Resources/AI/)

## 双人弱档的公开信息搜索

双人局选择「弱」即启用这套搜索。AI 根据已亮出的房间牌、双方的行动牌和灯笼记录重建两类剩余牌池。搜索快照跳过存档中的牌堆、预掷骰值和随机数状态。

放骰和子行动共用双人强档的规则启发式及三轮权重。试走结算时评估部署、库存、园丁留骰、灯笼和连锁支付，并在补牌或换轮掷骰处暂停。`forecast` 为 0。

`publicDuelPolicy` 复用双人强档的 66 输出放骰策略头。推理时将未来骰值和牌堆顺序的输入置零。MCTS 扩展合法放骰时，策略分在合法落点之间居中，并与规则启发分合并排序。子行动和短模拟按规则启发式选择，残局仍按规则精确求胜率。

| 全局手数 | 搜索 |
| --- | --- |
| 开局选牌、1–15 | MCTS 在树内独立抽样补牌和新一轮骰值，按揭示结果搜索不同后续动作。前中局短模拟结束后使用公开盘面估值。树进入第 17–18 手时试算精确胜率。 |
| 16–18 | 期望极小极大搜索遍历合法动作。补牌分支按剩余牌池等概率加权，双方各自最大化按游戏规则结算的胜率。两类牌池至多各剩一张时复用确定性残局求解。 |

正式预设的 MCTS 每次决策最多 12,000 次迭代。第 16–18 手求解持续到完成或取消。真实出招在确认或随机结果揭示处结束，揭示后按新盘面重新规划。显式传入 `--milliseconds` 后，残局未能完成精确搜索时回退到 MCTS。评测报告的 `PublicWinProbability` 记录已完成求解的胜率，调优按换座后的实际胜率排序。

`public-duel-train` 可从换座对局记录回放公开盘面，按种子拆分训练集和留出集，生成价值模型候选预设。首批候选的留出预测误差较低，在固定 256 次迭代的换座对弈中为 8 胜 16 负，因此正式预设沿用规则估值。

种子 `612569` 的 16 对换座测试中，将新档限制在每次决策 1,000 次迭代和 2 秒，对旧弱档为 14 胜 18 负。配对胜率的 95% 区间为 26.1%–61.4%。这批对局测的是限时配置。报告位于 `Logs/public-duel/final-budget-1000-match.json`。

## 双人强档的分阶段搜索

手数按全桌放骰计。强档使用本局已生成的后续骰序和补牌顺序。候选 αβ 完成后立即采用本手计划。搜索按实际行动席位处理换轮先手和园丁收益。

| 全局手数 | 搜索 | 叶估值 |
| --- | --- | --- |
| 开局先选牌 | 遍历桌上 3 个起始资源与行动牌组合，每个组合直接试走。 | 第 13 手放骰前调用价值模型。 |
| 1–4 | 仅运行先验，直接采用试走评分最高的计划。第 1 手把后选起始组合和放骰作为一次决策。 | 第 13 手放骰前调用价值模型。第二轮园丁结算和第三轮骰值揭示都先于叶估值。 |
| 5–10 | 使用同一套先验与候选 αβ，搜到第三轮起点。 | 第 13 手放骰前调用价值模型。 |
| 11–16 | 先验和候选 αβ 都搜到终局。 | 按终局胜负和分差估值。第 16 手的先验按己方终局得分排序。 |
| 17–18 | 专用求解器精确结算。 | 终局规则分与同分规则。 |

### 先验与候选 αβ

规则按首轮行动顺序的反序选牌。先选牌的一方在首轮后手落骰，在独立的 300 秒预算内逐个试走 3 个组合。后选牌的一方紧接着执行全局第 1 手。AI 为每个剩余组合试走资源结算和确认，再将对应落点一起排序，最多保留 10 条组合路线，每个剩余组合至少留一条。两种选牌搜索都按己方后续落点宽度 1、3、5 逐遍比较，采用最近一次完整比较的最佳计划。后选牌、任选资源、选牌确认及第 1 手完整放骰行动使用同一个 300 秒预算。执行时仍按规则逐步确认。

- **先验**负责为当前手筛选并重排放骰落点。第 1、2 手的纯落骰候选和己方后续落点都保留最多 5 个，第 3–15 手保留最多 10 个。对手每手走启发式首选，双方按启发式结算子动作。第 1–4 手直接采用已完成评估中评分最高的计划。若一个落点都未评完，就使用启发式首选。第 5–15 手将重排前 5 个交给候选 αβ，先验超时时使用原启发式前 5 个。第 16 手逐个评估合法根落点，按己方终局得分取前 5 个。
- **候选 αβ**负责选择第 5–16 手实际执行的计划。从先验提供的根落点出发，通常根和树内各保留最多 5 个落点。己方节点取最大值，对手节点取最小值，并用置换表和 αβ 界限剪枝。符合条件时，同一落点会试第二条子动作结算路线。搜索完成后直接出手。超时时采用最后一遍完成的计划，无法完成任何一遍时沿用先验或 MCTS 的计划。

第 1–16 手各有一个 300 秒截止时间。第 1–4 手的筛选和试走共用这个预算，第 5–16 手的先验、候选 αβ 和必要的回退共用这个预算。先验可以用到该截止时间，候选 αβ 使用剩余时间。命令行可以进一步限制单手时间。

启发式评分按模拟盘面的实际轮次取权重。第 1–6 手用第一轮权重，第 7–12 手用第二轮权重，第 13–18 手用第三轮权重。第 11–15 手共用终局先验和终局 αβ。第 11–12 手的试走还会经过第二轮轮末结算，进入第三轮后随盘面切换权重。

第 12 手的候选排序从放骰前开始。载入已经放骰的第 12 手盘面时，从当前子行动开始搜索终局。第一轮轮末结算独立使用 100 秒。第二轮轮末结算盘面直接精确搜索到第 13 手边界。第 17–18 手用终局计分专用求解器，持续到完成或取消。

版本 `da0e194` 在正式预算下测了从选牌到第 18 手的 23 个固定决策点，累计搜索耗时 26 分 12 秒。逐手耗时和后续复测见[实验归档](#实验归档)，本机原始报告位于 `Logs/duel-wide-timing/report.json`。

### 正式预算自对弈终局得分

`4d317c9` 使用历史批次 `208741593` 的 4 个独立种子，每个种子跑一局双人强档自对弈。先选牌和第 1–16 手各用正式的 300 秒上限，轮末及末两手按正式路由搜索。4 局都从选牌打完第 18 手，并通过规则回放计分校验。

| 种子 | 首轮先落骰席位 | 首轮后落骰席位 | 两席均分 |
| --- | ---: | ---: | ---: |
| `72173442` | 57 | 60 | 58.50 |
| `833614664` | 61 | 67 | 64.00 |
| `1007024373` | 79 | 47 | 63.00 |
| `1939511611` | 46 | 49 | 47.50 |
| 平均 | 60.75 | 55.75 | 58.25 |

8 个终局分数的范围为 46–79，中位数 58.50。胜方均分 63.75，负方均分 52.75。两席合计每局平均 116.50 分。候选搜索 2 次在时限内未完成一遍，采用合法的先验计划。4 局并行运行用时约 13 分 24 秒，每局两席累计搜索耗时平均 10 分 44 秒。自对弈均分反映本批盘面的得分水平。

本机汇总为 `Logs/strong-2p-selfplay-4d317c9/summary.json`，逐局回放存于同目录的 `games/`。

双人擂台用 `--budget unlimited-duel` 取消候选搜索的时间上限，局面评测用 `--unlimited-duel`。原有的 `--milliseconds 0` 仍用于历史固定迭代回放。强双人调优和晋级按独立种子换座后的实际胜率排序，晋级仍需至少 48 对，且胜率区间下界超过 50%。混合回报和分差继续记录。

### 候选 MCTS 对照

擂台预设 `duel-candidate-mcts` 从当前双人强档派生。它复用候选落点、备选结算路线、第三轮起点估值和终局回报。树按真实行动席位用 UCT 选路线，新增节点用贪心策略模拟到同一估值边界，根节点采用访问最多的路线。先验和候选搜索共用单手限时，开局选牌、第二轮轮末求解、第 17–18 手求解和超时回退沿用当前强档。

以下命令在同一批 8 个种子上各跑 16 局，每个种子交换席位。两边共享每次候选决策的墙钟时间上限，MCTS 另设 20,000 次迭代上限。`--cap-duel-boundary` 给第二轮轮末求解应用同一限时，预留八分之一给两边共用的常规 MCTS 回退。第 17–18 手仍精确求解。规则回放校验通过后逐局保存记录。

```powershell
foreach ($ms in 1500, 6000) {
    dotnet run --project tools/WhiteCastle.Ai -c Release -- preset-match --players 2 --budget live --iterations 20000 --milliseconds $ms --cap-duel-boundary --pairs 8 --jobs 4 --seed 174192313 --preset current --preset duel-candidate-mcts --checkpoints "Logs/duel-candidate-mcts/capped-checkpoints-$ms" --output "Logs/duel-candidate-mcts/paired-$ms.json"
}
```

| 候选决策限时 | MCTS 对 αβ | MCTS 配对胜率及 95% 区间 | MCTS 平均分差 | 候选搜索回退 αβ / MCTS | 候选决策平均耗时 αβ / MCTS |
| --- | ---: | ---: | ---: | ---: | ---: |
| 1.5 秒 | 12 胜 4 负 | 75.0%（48.8%–100%） | +5.88 | 98/141 · 8/141 | 1.27 / 1.41 秒 |
| 6 秒 | 9 胜 7 负 | 56.3%（34.0%–78.5%） | +3.63 | 58/137 · 9/140 | 4.21 / 4.79 秒 |

1.5 秒组有 5 对双胜、2 对各胜一局、1 对双负。6 秒组有 2 对双胜、5 对各胜一局、1 对双负。MCTS 在这两组各有 16 和 45 次候选决策触及迭代上限，多数发生在第三轮。第 17–18 手精确求解的最长单次耗时分别为 26.94 秒和 1.00 秒。完整记录在 `Logs/duel-candidate-mcts/paired-1500.json` 和 `Logs/duel-candidate-mcts/paired-6000.json`。

短预算下 MCTS 更常完成候选搜索，并取得较高胜率。两组胜率区间均跨过 50%。该实验使用当时的 `fa55104` 配置。正式强档继续使用候选 αβ。

### 第 5 手搜索和第 16 手胜负核验

基线为 `4d317c9` 正式双人强档。4 局正式自对弈中，第 5 手两次用完 300 秒并采用先验计划，其余 46 次第 5–16 手候选 αβ 均完成。第 16 手的既有规则回归也记录了候选裁剪漏掉强制胜利的局面。

擂台预设 `duel-search-tuning` 启用两项调整。第 5 手先把先验给出的根候选搜到第 13 手前，树内每节点最多比较 2 个落点，前 3 层可尝试备选结算，然后继续以现行宽度搜索。第 16 手在原计划生成后，从本手剩余预算中最多使用 5 秒核验胜负，只有证明另一条路线能强制获胜才改招。

| 对照 | 结果 |
| --- | --- |
| 第 5 手的 4 个正式自对弈盘面，45 秒等时重搜 | 基线完成 0/4，候选完成 4/4。候选用 19.18–31.35 秒完成第一遍，4 个盘面均把剩余预算用于更宽搜索。 |
| 第 5 手改招后的续弈，后续决策 2 秒 | 2 个盘面改招，胜负均相同。一个盘面保持领先 13 分，一个盘面从落后 13 分变为落后 24 分。 |
| 第 16 手核验 | 已知漏胜局面在 5 秒核验内找回强制胜路，在末两手精确对弈后获胜。4 个正式自对弈盘面均耗完核验预算，并执行原计划。 |
| 4 个新种子换座，整局每次决策 5 秒 | 候选 4 胜 4 负，平均分差 +0.88，配对区间 −0.41 至 +2.16。第 5 手双方均采用先验，第 16 手未因核验而改招。 |

整局筛选使用 `--cap-duel-boundary`，末两手仍精确求解。候选留在评测预设。数据位于 `Logs/duel-search-tuning/paired-5s.json`、`fixed/fixed.json` 和 `continuations/report.json`。

`1233944215` 的第 1 手联合搜索中，宽度 5 的 10 条路线有 8 条得到上限 `1.0`，导致最高分路线只能按候选顺序取舍。后续工作见[第 13 手价值模型训练计划](#第-13-手价值模型训练计划)。

### 已归档的分步扩宽实验

分步扩宽与限时筛选候选的实验预设和搜索实现归档于提交 `99b4c97`。该预设保留 100 秒候选搜索硬上限，30 秒后停止继续扩宽已完成的搜索，并为候选筛选分配 35% 的硬预算。

6 个固定盘面的实战预算对照中，3 个首轮盘面从 100 秒降至 30 秒，完成遍数从 2 增至 4。实验档在第 1 手和第 13 手各改选一次，两次落点的参考效用均下降。

种子 `183928307` 的 2 对实战预算试跑中，实验档赢 1 局、输 3 局，终局均分为 51.25 对 60.00。本批每席每局搜索耗时从 251.0 秒降至 128.4 秒，两边均完成了实际进入的候选 αβ。固定盘面和整局报告保存在 `Logs/duel-progressive/`。现行工具的 `autotune trace` 可回放记录中的动作，重新搜索使用归档提交。

### 策略与价值模型

策略和价值分别用一个本地 CPU 网络。策略输出对应 66 个放骰索引，并与即时落点估值合成排序。正式预设在前两个候选中给启发式首选保留一个名额。落点可通过最少量的合法印章兑换解锁。价值网络只在第三轮起始盘面调用。训练工具随机走合法的前两轮，并从第二轮后段分叉，为第三轮价值标签使用带候选筛选的终局搜索。训练与验证按种子分组。以下命令生成训练数据和资源权重，Python 训练需要 NumPy 和 PyTorch。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-data --seeds 960 --jobs 5 --seed 27651
python tools/train_duel_models.py
```

随附权重使用 960 个种子，生成 14,400 条策略样本及 1,838 条价值样本。留出集上，单独策略模型的前 3 和前 8 候选召回率为 37.1% 和 60.6%。价值模型的终局回报符号准确率为 81.6%，30 组有明显结果差异的同种子分叉中排序正确率为 70.0%。

采用窄搜再扩宽前，正式预算的 4 局换座对局对旧强档为 2 胜 2 负。本地报告为 `Logs/duel-training/paired-live.json`。其中前段 7 个和中段 4 个超时放骰局面，用最终搜索在单手 15 秒预算下复测，11 个均完成到对应边界的搜索。复测只比较这些局面的搜索完成情况。

### 第 13 手价值模型训练计划

闭合第二轮结算并揭示第三轮骰值后，第 13 手放骰前的盘面是价值模型的评估边界。模型服务于选牌、第 1–10 手和第二轮轮末。现役 `duel-value.json` 为 201 输入、160 隐藏单元、单输出。训练以同局可选路线的排序为主，比较时固定策略网、规则启发式和搜索预算。

使用 .NET 8 的 `duel-data` 采集和标注局面，Python、NumPy 和 CPU 版 PyTorch 训练，`duel-eval` 对照固定盘面。Windows 环境已跑通这条流程。24 个宽搜种子得到 86 条第 13 手样本，16 个精确证明种子在每局面 1 秒预算下得到第 16–18 手标签，第 13、14 手覆盖为零。冒烟数据位于 `Logs/duel-value-plan/`。以下待执行命令均从仓库根目录运行。 [采集工具](../tools/WhiteCastle.Ai/DuelTraining.cs) · [训练脚本](../tools/train_duel_models.py)

**1. 采集宽搜基线并训练两套 v1 候选**

先用 240 个种子。`--hard-value` 从第 12 手分叉，用候选终局搜索给第 13 手打标签，并在部分局面扩大教师宽度。两种训练方式使用同一批二进制数据和训练种子。脚本按对局种子分组切分，两条分叉和双方视角留在同一组。候选权重写到 `Logs` 下。

```powershell
$study = 'Logs/duel-value-h13'
dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-data --hard-value --seeds 240 --jobs 4 --seed 11675022 --out "$study/data-240"
python tools/train_duel_models.py --value-only --data "$study/data-240" --out "$study/v1-240-finetuned" --baseline assets/Resources/AI --seed 27651 --initialize
python tools/train_duel_models.py --value-only --data "$study/data-240" --out "$study/v1-240-scratch" --baseline assets/Resources/AI --seed 27651
```

**2. 固定评测盘面，对照现役和候选**

用独立种子生成一次评测盘面，然后给三套模型逐次传入同一盘面文件和限时。`--value-model` 会替换单次命令中所有被测预设的价值网，因此每条命令只评一套模型。`duel-eval` 采集的是放骰前盘面，其参考值来自最多三手的宽候选搜索。选牌联合决策和第二轮轮末另用完整对局或回放对照。

```powershell
$study = 'Logs/duel-value-h13'
dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-eval --seeds 16 --seed 11675023 --jobs 4 --reference-ms 10000 --output "$study/atlas.json"
python -c "import json; from pathlib import Path; p=Path('Logs/duel-value-h13'); rows=json.loads((p/'atlas.json').read_text(encoding='utf-8')); (p/'positions.json').write_text(json.dumps([r['Sample'] for r in rows if r['Sample']['Hand'] <= 10]), encoding='utf-8')"
dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-eval --positions "$study/positions.json" --preset current --jobs 4 --timed-count 4 --milliseconds 30000 --output "$study/eval-current.json"
foreach ($variant in 'v1-240-finetuned', 'v1-240-scratch') {
    dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-eval --positions "$study/positions.json" --preset current --value-model "$study/$variant/duel-value.json" --jobs 4 --timed-count 4 --milliseconds 30000 --output "$study/eval-$variant.json"
}
```

在同种子分叉上统计排序正确率、并列率和选中路线相对教师最优的效用损失，另记 MAE、参考搜索完成率和回退次数。比较 `ReferenceLoss` 时取双方均有有效参考值的盘面，并记录实际完成样本数。

**3. 扩大训练集，补足最高分并列的局面**

先让 960 种子的宽搜基线覆盖更多局面。随后补采现行搜索里旧模型同评为 `1.0`、宽教师能分出优劣的路线。待补工具为第 13 手叶局面导出、按原始种子归并多条分叉、以及在 `train_duel_models.py` 中加入同盘面成对排序损失和并列率统计。对照组继续使用现有的回归损失。下面是用现有工具先执行的扩样和回归基线命令。

```powershell
$study = 'Logs/duel-value-h13'
dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-data --hard-value --seeds 960 --jobs 4 --seed 11675024 --out "$study/data-960"
python tools/train_duel_models.py --value-only --data "$study/data-960" --out "$study/v1-960-finetuned" --baseline assets/Resources/AI --seed 27651 --initialize
python tools/train_duel_models.py --value-only --data "$study/data-960" --out "$study/v1-960-scratch" --baseline assets/Resources/AI --seed 27651
```

**4. 小批试采精确胜负标签**

先用同一批 32 个种子比较每局面 10 秒和 30 秒的证明覆盖率。`--win-value` 在第 13、14、16–18 手写入已证明的规则胜负，超时局面跳过。分差辅助标签来自续弈。按手数检查覆盖率与胜负分布，确认第 13 手样本足够并分手数报告留出效果。v2 的首个输出估计胜率，第二个输出在训练时学习分差。

```powershell
$study = 'Logs/duel-value-h13'
foreach ($ms in 10000, 30000) {
    dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-data --win-value --seeds 32 --jobs 4 --seed 11675025 --proof-ms $ms --out "$study/proof-$ms"
}
```

覆盖率达标后扩大对应证明预算下的样本。以下示例使用 30 秒预算和 240 个新种子。v1 初始化 v2 时只复用隐藏层。按第 13 手的排序、胜负准确率和 Brier 分数与 v1 比较。

```powershell
$study = 'Logs/duel-value-h13'
dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-data --win-value --seeds 240 --jobs 4 --seed 11675028 --proof-ms 30000 --out "$study/proof-240"
python tools/train_duel_models.py --value-only --data "$study/proof-240" --out "$study/v2-240-finetuned" --baseline assets/Resources/AI --seed 27651 --initialize
python tools/train_duel_models.py --value-only --data "$study/proof-240" --out "$study/v2-240-scratch" --baseline assets/Resources/AI --seed 27651
```

**5. 独立种子换座和正式验收**

待补 `preset-match` 的逐方模型入口，使基线和候选分别读取自己的价值权重，并在报告保存模型路径和哈希。现有预设解析只加载游戏内模型。入口完成后，先做 8 对短预算换座筛选，筛过后用独立种子跑至少 48 对正式预算对局。以下命令中的 `--second-value-model` 为待实现参数。示例以 v1 微调候选为参赛模型；实际使用固定盘面评测选出的权重。

```powershell
$study = 'Logs/duel-value-h13'
$valueModel = "$study/v1-960-finetuned/duel-value.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- preset-match --players 2 --budget live --milliseconds 30000 --cap-duel-boundary --pairs 8 --jobs 4 --seed 11675026 --preset current --preset current --second-value-model $valueModel --checkpoints "$study/checkpoints-screen" --output "$study/paired-screen.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- preset-match --players 2 --budget live --pairs 48 --jobs 4 --seed 11675027 --preset current --preset current --second-value-model $valueModel --checkpoints "$study/checkpoints-final" --output "$study/paired-final.json"
```

候选在正式对局的配对胜率区间下界超过 50% 后，再替换游戏权重并运行 AI 回归及本机构建。 [固定盘面评测](../tools/WhiteCastle.Ai/DuelEvaluation.cs) · [换座擂台](../tools/WhiteCastle.Ai/Matches.cs)

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- check
python tools/build_project.py
```

### 候选排序与叶值对照

`duel-eval` 从新种子生成固定放骰局面，也可读取之前保存的局面文件。参考搜索逐个评估全部可达根落点，最多推进三手，树内保留 7 个候选，到深度边界用规则启发估值。报告中的损失是相对这棵参考树的效用差。报告同时记录只用第一条贪心结算是否会损失效用，以及各排序前两、前三个候选中的最佳效用。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-eval --seeds 8 --seed 58473291 --jobs 4
$positions = (Get-ChildItem Logs/duel-evaluation/positions-*.json | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
dotnet run --project tools/WhiteCastle.Ai -c Release -- duel-eval --positions $positions --timed-count 2 --milliseconds 15000 --milliseconds 30000 --preset current
```

在候选预设中，`duelOrdering` 可设为 `heuristic` 或 `diverse`，后者在前两个名额里保留一个启发式最优落点。`duelHeuristicLeaves` 可用手写估值替换第三轮起点的价值推理。`duelWidenMilliseconds` 可设扩宽软截止，第一遍仍有完整的硬预算。计时报告记录首次完成时间、最终候选宽度、完成遍数、改招次数和回退耗时。变更深层宽度时重建搜索界限，局面叶值可跨遍复用。

训练对照可在 `duel-data` 加 `--wide-policy --hard-value`，并把权重输出到单独的目录。策略标签会用宽参考搜索覆盖全部可达根落点，价值标签使用同种子第 12 手分叉和更宽的终局复标。训练脚本的 `--baseline assets/Resources/AI` 会在同一留出集报告随附模型的指标，附加 `--initialize` 可从随附模型继续微调。

种子 `58473291` 的 64 个局面中，允许第二条结算路线让 22 个局面的参考效用提高。前两候选的平均效用损失如下。

| 手数 | 混合排序 | 手写排序 | 给手写首选保留一个名额 |
| --- | ---: | ---: | ---: |
| 1–6 | 0.137 | 0.096 | 0.104 |
| 7–12 | 0.190 | 0.208 | 0.175 |
| 13–15 | 0.107 | 0.097 | 0.093 |

在其中 16 个计时局面上，30 秒硬预算下将扩宽软截止设为 15 秒，落点 16 次一致，完成率均为 16/16，出手中位数从 30 降到 15 秒。第三轮起点换成手写叶值后，开局六个计时局面的参考损失从 0.190 增到 0.208。记录在 `Logs/duel-evaluation/ordering.json` 和 `Logs/duel-evaluation/timed.json`。

另取两个新种子的 16 个局面，在当时正式的 60 秒硬预算下对照 15 秒扩宽软截止。两组均完成 16 个局面。出手中位数从 52.7 降到 15 秒，但 3 个局面改选了落点，平均参考损失从 0.174 增到 0.207，因此正式预设继续使用完整扩宽预算。记录在 `Logs/duel-evaluation/soft-60s.json`。

新一批 240 个种子上，策略微调使同一留出集的前三召回从 24.2% 增到 28.1%，前两召回均为 19.0%。价值微调未超过原模型，原模型在这批留出标签上的 MAE 为 0.327。记录在 `Logs/duel-evaluation/training/finetuned-holdout.txt`。

6 秒等时预算下，多样候选先以 12 胜 4 负通过初筛，再在 48 对新种子测试中赢 59 局、输 37 局，平均领先 3.74 分。配对混合回报为 59.4%，95% 区间 52.8%–66.0%。推迟执行 MCTS 后的 15 秒等时预算复测中，多样候选赢 10 局、输 6 局，平均领先 3.69 分。记录在 `Logs/duel-evaluation/paired-diverse-confirm-6s.json` 和 `Logs/duel-evaluation/paired-diverse-15s.json`。

另用 4 对新种子对比旧纯 MCTS 强档，6 秒等时预算下多样候选赢 5 局、输 3 局，平均领先 6 分。60 秒对照覆盖固定盘面，整局棋力结果来自上述 6 秒和 15 秒预算。旧强档对局记录在 `Logs/duel-evaluation/paired-diverse-mcts-6s.json`。

在固定的 16 个局面上用 15 秒预算复测推迟执行 MCTS，15 个成功完成 αβ 的局面均无需运行 MCTS，剩余一个局面走合法回退。记录在 `Logs/duel-evaluation/deferred-fallback-15s.json`。

## 预设和评估

### 搜索超参数

下表为游戏内各档位的当前配置。每套预设的搜索参数在三轮中通用，轮内评估权重从同一预设的 `rounds` 读取。

| 预设字段 | 弱双人 `weak-2p` | 弱多人 `weak-multi` | 强双人 `strong-2p` | 强多人 `strong-multi` | 用途 | Autotune |
| --- | ---: | ---: | ---: | ---: | --- | --- |
| `iterations` | 12000 | 56 | 3200 | 3200 | 一次回合搜索的 MCTS 迭代上限。 | 沿用基线 |
| `milliseconds` | 无固定时限 | 160 | 30000 | 5000 | 一次回合搜索的时间上限，单位为毫秒，树遍历和模拟也检查截止时间。 | 沿用基线 |
| `treeDepth` | 36 | 12 | 26 | 22 | 树内路径的最大深度。 | `search` |
| `rolloutSteps` | 16 | 15 | 32 | 28 | 离开搜索树后最多模拟的步数，随机事件解析占一步。 | `search` |
| `exploration` | 0.78 | 0.82 | 0.82 | 0.87 | 提高访问较少的子节点在选择阶段的优先级。 | `search` |
| `noiseProbability` | 0.14 | 0.16 | 0.12 | 0.12 | 每次模拟选招启用随机扰动的概率。 | `search` |
| `noiseAmplitude` | 0.45 | 0.48 | 0.45 | 0.44 | 启用扰动时，每个候选走法额外加上的随机分值上限。 | `search` |

节点扩展上限由固定公式 `3 + floor(1.6 * sqrt(访问次数))` 计算。CLI 的 `search` 组以当前基线为中心，探索系数、扰动概率、扰动幅度、树深和模拟步数的候选范围分别向两侧扩展 0.45、0.14、0.35、5、7，并裁到字段的上下界。[预设目录](../assets/Resources/AI/) · [搜索实现](../assets/Scripts/AI/MctsSearch.cs) · [实战预算](../assets/Scripts/AI/CastleSearch.cs) · [调优分组](../tools/WhiteCastle.Ai/Tuning.cs)

同一回合内，不同顺序的动作在相同搜索深度到达相同局面时，共享后续搜索，每条入边各自记录访问次数和回报。局面比较包括有序待结算任务。弱多人档在未知事件揭示前结束树内遍历，强档的局面键同时包含已知的牌序与预掷骰子。

输出回合计划前，AI 用规则试走相邻动作的两种顺序，确认局面一致后把兑换后移。若确认后还有下一次决策，且直接确认只会保留该次兑换涉及的库存，AI 把兑换留给下一次决策，这也适用于换轮。搜索回报相差至多 0.015 且两条边各访问至少 8 次时，可推迟的兑换让位于确认。[计划结算](../assets/Scripts/AI/CastleTurnPlan.cs)

### 评估特征

下表字段位于预设的 `rounds` 数组。游戏第 1、2、3 轮对应 `rounds[0]`、`rounds[1]`、`rounds[2]`。

| 轮内字段 | 作用 | 适用档位 | 调优组 |
| --- | --- | --- | --- |
| `score` | 在未终局的局面估值中加权规则计分。 | 全部 | `round-N/evaluation` |
| `immediate` | 在选招评分中加权本手的得分、资源收支和效果收益。 | 全部 | `round-N/evaluation` |
| `opportunity` | 衡量后续行动和资源用途，包括园丁后续触发、灯笼、廷臣及影响力的潜在收益。 | 全部 | `round-N/evaluation` |
| `warrior` | 加权已经兑现的武士分，以及本手廷臣入城或武士部署带来的武士分变化。各轮独立调优。 | 全部 | `round-N/evaluation` |
| `sealRetention` | 每枚净消耗的大名印给兑换增加的机会成本，也提高未终局可保留印章的价值。四套预设第 1、2、3 轮分别为 0.85、0.65、0.40。 | 全部 | `round-N/evaluation` |
| `nextMoveRisk` | 衡量下一手手头金币不足、印章不足及资源接近上限造成的机会损失。 | 全部 | `round-N/risk` |
| `nextRoundRisk` | 用下一轮的留币需求和资源占用估计后续风险。 | 全部，第 1、2 轮 | `round-1/risk`、`round-2/risk` |
| `forecast` | 用已知补牌评估城内行动机会，第 1、2 轮也用下轮已知骰子估计供给。 | 强档 | `round-N/forecast` |
| `opponentSupply` | 衡量取走骰子或占用位置前后，对手最佳公开选择的价值差。局面估值也计入公开供给。 | 双人 | `round-N/opponent` |
| `opponentCost` | 衡量对手最佳公开选择的金币成本变化，局面估值也计入现金等风险。 | 双人 | `round-N/opponent` |
| `actionChain` | 试走放骰、支付、任选资源和兑换，衡量实际结算及后续可达行动。 | 全部 | `round-N/features` |
| `gardenIncome` | 按已入队的轮末收益、剩余放骰次数和对应桥留骰机会估算园丁后续收益。 | 全部 | `round-N/features` |
| `opponentPlacement` | 比较取骰和占位前后的合法放置，计入左端灯笺、新露端点与个人领地。 | 双人 | `round-N/features` |
| `deployment` | 按可负担的园丁、武士和家臣部署预估收益，计入训练场的奖励和晋升后的亮色行动，并用放骰后的钱币估算落点。 | 全部 | `round-N/features` |
| `inventoryUse` | 根据剩余放骰和可部署棋子估计粮食、铁、珍珠的可用量，压低多余库存的估值。与园丁收益和行动链联用时，也评估留骰与部署的收益。 | 全部 | `round-N/features` |
| `lanternGrowth` | 根据剩余个人放骰次数估计灯笼的后续收益，给能换牌的晋升和有望接续晋升的首次觐见估值。 | 全部 | `round-N/features` |
| `chainPaymentPenalty` | 试走已触发的后续行动。缺资源导致放弃时，每条候选路线扣一次分，轮末扣四分之一。试走纳入先到账的奖励和可用的大名印兑换。 | 全部 | `round-N/features` |

`chainPaymentPenalty` 取值为 0 到 8，其他特征权重取值为 0 到 1。旧预设缺少字段时按 0 读取。游戏内强双人档三轮的 `chainPaymentPenalty` 都为 4，`actionChain` 分别为 0.72、0.65、0.65。行动链最多细评 4 个候选。强双人档的根节点细评在部署连锁中每步保留最多 4 条路线，最多结算 16 个后续选择，用已结算完的路线比较净收益和缺资源扣分。第三轮的完整结算可获得完整连锁加分。

基础结算试走 2 步，结合库存估值的放骰和支付等入口试走 6 步。树内、Rollout 和未找到完整结算路线时沿用快速试走，部署路线最多 8 步，可重试先到的任选资源。弱档在随机揭示前暂停。开启连锁支付检查后，Rollout 还会细评园丁、武士、主要行动二选一和个人领地。

子行动搜索保留家臣、武士、园丁，以及实际能触发这些行动的个人领地和任意色或指定色城堡行动。独立资源奖励按启发式结算，容易溢出的奖励可以留到支付之后。不同取资或兑换能满足不同的待付费用时，保留对应路线，费用检查也计入同一连锁内的多笔支付。投井和其他只取资的主行动仍参与放骰比较。

MCTS 在结算已触发的家臣、武士和园丁行动时，优先保留实际付得起的部署。候选动作会排除主动放弃，并在缺少部署资源但可用大名印补足时保留兑换。对需要先付激活费的部署，单独检查激活费与后续部署费用，并保护待结算行动所需的大名印。兑换后移也会检查新的动作顺序能否执行部署。没有可用棋子或确实无法支付时仍可结束这项行动。家臣已完成觐见或晋升后，第二步需要额外兑换才能完成时仍可结束该家臣行动。

强双人档按结算后的净收益比较行动。各档武士和付费园丁均按可执行的连锁估值。1 铁武士计入白底奖励，5 铁武士结算两块训练场。左侧免费园丁计入部署、印刷奖励和有机会触发的轮末收益，家臣计入部署或晋升、白卷轴及新增灯笼的后续收益。井、灯笼、白卷轴和纯资源个人领地按实际到账的收益估值。粮食、铁和珍珠超过剩余部署需求时，额外库存的边际价值降低。资源能支付同一行动中已待结算的费用时，仍有即时价值。

强双人档复核只增加库存的放骰计划。先试走估值最高的最多 8 个合法落点，找出本手可兑现的部署。再模拟应手及可能的轮末结算，比较实际库存与扣掉本手新增资源后的下一手路线。可兑现的分差给取资路线提供准备收益，同轮能用旧库存走完同一条连锁时，准备收益为 0。替换计划须至少多 2 分，再覆盖按 80% 计入的准备收益，并在 4 次配对应手模拟中得到更高的平均回报。

计划只拿资源时，强双人档会复核粮食能否支付下一个园丁、钱币和珍珠能否支付家臣觐见晋升，以及金币能否支付右侧园丁的轮末收益。比较有无本手额外资源时，使用规则重放下一次放骰及途中的轮末结算，按真正增加的结算收益给准备分。两项复核与树搜索共享限时。

放置估值先结算骰点差，再把左侧骰子带来的灯笼资源按库存上限入账，之后才估算落点的可支付行动。例如手里有 4 铁时，左骰灯笼带来的 1 铁可以打开 5 铁训练场。右骰仍可能凭落点和后续行动获得更高的净收益。

关闭 `duelSelfishPrior` 的预设在第三轮全桌第 4 手使用 MCTS。

全桌第 5 手结算所有合法兑换和子行动，再按对手末手拿到的盘面分组。分组考虑可选桥骰的颜色、点数和左右位置，可用落点、城堡卡牌和补牌顺序，以及可用的大名恩赐。每组保留我方规则分最高的一条，同分优先白鹭走得更远。搜索逐组求对手的最佳应对，再比较终局分差。全桌第 6 手直接按规则分和白鹭位置选择最优路线。搜索支持取消。

弱双人和弱多人档全局使用 MCTS。末手沿用普通的候选生成和估值，模拟结束时按终局规则分计算回报。

### 调优组

| `--group` / `-Group` | 适用档位 | 本周期可变字段 |
| --- | --- | --- |
| `round-1/evaluation`、`round-2/evaluation`、`round-3/evaluation` | 全部 | 所选轮的 `score`、`immediate`、`opportunity`、`warrior`、`sealRetention` |
| `round-1/features`、`round-2/features`、`round-3/features` | 全部 | 所选轮的 `actionChain`、`gardenIncome`、`deployment`、`inventoryUse`、`lanternGrowth`、`chainPaymentPenalty`。双人档还包括 `opponentPlacement` |
| `round-1/risk`、`round-2/risk` | 全部 | 所选轮的 `nextMoveRisk`、`nextRoundRisk` |
| `round-3/risk` | 全部 | 第 3 轮的 `nextMoveRisk` |
| `round-1/forecast`、`round-2/forecast`、`round-3/forecast` | 强档 | 所选轮的 `forecast` |
| `round-1/opponent`、`round-2/opponent`、`round-3/opponent` | 双人 | 所选轮的 `opponentSupply`、`opponentCost` |
| `search` | 全部 | 全局的 `exploration`（树搜索探索系数）、`noiseProbability`（模拟选招启用扰动的概率）、`noiseAmplitude`（扰动幅度）、`treeDepth`（树深上限）、`rolloutSteps`（模拟步数上限） |

强双人有 16 组，弱双人和强多人各 13 组，弱多人有 10 组。第 3 轮的 `nextRoundRisk` 在估值中恒为零。各组均沿用基线的 `iterations` 和 `milliseconds`。[评分实现](../assets/Scripts/AI/CastleHeuristics.cs) · [预设字段](../assets/Scripts/AI/AiPreset.cs) · [分组定义](../tools/WhiteCastle.Ai/Tuning.cs)

## 工具验证

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- check
dotnet run --project tools/WhiteCastle.Ai -c Release -- match --players all --pairs 2 --iterations 4 --seed 27651
dotnet run --project tools/WhiteCastle.Ai -c Release -- match --players 2 --pairs 1 --budget live --seed 71039
```

match 使用相同 seed 交换参评席位，报告保存座次、排名、分数、动作、耗时、迭代数、平均分差和全桌第一名份额。preset-match 支持两个到四个预设两两比较，`match --replay` 可按报告内嵌的现役预设和种子复跑。历史实验的动作记录可用 `autotune trace` 查看。

普通 `match` 和 `preset-match` 可用 `--checkpoints 路径` 在每局结束并通过规则回放校验后，立即保存成绩、动作和预设。双人报告的 `Timings` 按预设汇总开局选牌、各手和轮末结算的 P50、P95、搜索方式及回退次数。

### 第三轮搜索对照

正式强双人档末两手按手间盘面和规则分搜索。以下实验预设前两轮每手限时 5 秒，第三轮每手使用 15 秒、12000 次 MCTS 迭代或 384000 个对抗搜索节点的上限。擂台记录实际耗时、对抗搜索节点和采用的算法。

| 实验预设 | 第三轮行为 |
| --- | --- |
| `strong-2p-endgame-mcts-15s.json` | 现有 MCTS 和复核逻辑，增加搜索预算，树深仍为 26。 |
| `strong-2p-endgame-hybrid.json` | 前四手与 15 秒 MCTS 相同。倒数两手先用最多 2.5 秒的 α–β 枚举全部合法行动，沿用强档可见的牌堆顺序。未完成求解时用剩余预算跑 MCTS。 |
| `strong-2p-endgame-minimax.json` | 整个第三轮用完整信息的 Minimax，按真实牌堆顺序补牌。倒数两手先尝试全合法动作的 α–β 精确求解，其余情况用迭代加深和 α–β 剪枝，根节点最多保留 12 个分支，后续节点最多 5 个，深度按动作计。 |

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --budget live --pairs 4 --jobs 4 --seed 123205313 --preset current --preset tools/WhiteCastle.Ai/Presets/strong-2p-endgame-mcts-15s.json --preset tools/WhiteCastle.Ai/Presets/strong-2p-endgame-hybrid.json --preset tools/WhiteCastle.Ai/Presets/strong-2p-endgame-minimax.json
```

## 调优与诊断

以下命令在仓库根目录运行。合并脚本支持强档双人。弱档或多人档可单独调用 `autotune run --mode weak|strong --players 2|multi --no-apply`。

```powershell
$aiProject = 'tools/WhiteCastle.Ai/WhiteCastle.Ai.csproj'
$cycle = '.\tools\WhiteCastle.Ai\autotune-cycle.ps1'
```

调优报告位于 `Logs/ai-tuning/strong-2p/`。启用分阶段搜索的双人强档粗筛、排序和预筛分别用每手 1、2、4 秒，其他档位分别用 8、24、64 次迭代。终测使用预设实战预算。应用要求至少 48 对，配对混合回报区间下界超过 50%。

### 五步合并调优

1. **冻结特征集合。** 在仓库根目录运行合并脚本。脚本保存当前预设快照，本周期固定规则、特征、回报和搜索预算。
2. **搜索权重。** 脚本调用 `autotune run --mode strong --players 2 --no-apply`。每个周期只搜索一个参数组，默认优先选择当前基线和可比配置下试验覆盖最少的一组。贝叶斯优化用高斯过程和期望改进提出候选，用同一阶段的相同种子换座对比，并为各阶段使用独立种子。
3. **整理报告并检查门槛。** 脚本调用 `autotune collect` 建立索引。`CandidateChanged` 表示是否有不同于基线的终测候选。`EligibleToApply` 表示该候选是否通过原调优报告的应用门槛。两项分别记录。
4. **批量擂台。** 有终测候选时，用当前基线和候选做同种子换座擂台。没有终测候选时，脚本生成候选列表，等待人工选择。人工候选通过 `-SelectedReport` 和 `-CandidatePreset` 进入擂台阶段。
5. **分歧诊断。** 脚本调用 `autotune diverge` 生成完整回放 HTML。展开对应种子和对局即可检查首处分歧、后续行动和终局。

```powershell
& $cycle -Mode strong -Players 2 -Jobs 4
& $cycle -Mode strong -Players 2 -Jobs 4 -Pairs 96 -Iterations 3200 -Milliseconds 5000 -ApplyEligible
```

默认擂台为 8 对，单次搜索预算为 4 秒，MCTS 最多 320 次迭代。每对包含原座和换座两局，`-Pairs 96` 共运行 192 局，`-Milliseconds 5000` 可把单次搜索预算改为 5 秒。擂台约每 30 秒报告已完成的局数，每局结束后保存动作和比分，全部结束后写入结果 JSON。每次运行一个固定种子周期，下一轮由使用者显式启动。运行清单位于 `Logs/ai-diagnostics/autotune-cycle-*.json`，记录基线快照、调优报告、`Group`、`TuningSeed`、`ArenaSeed`、候选名单、人工候选路径、擂台报告、分歧报告和应用结果。候选列表也显示选中的组。

需要集中验证一组时，从[调优组表](#调优组)选择组名，用脚本的 `-Group` 或 CLI 的 `--group` 开启新周期。CLI 的 `--game-round 1|2|3` 将可选组限制在指定轮次，`search` 在按轮筛选时不可选。从已有报告继续步骤 4 和 5 时，组别由报告确定。

```powershell
& $cycle -Mode strong -Players 2 -Jobs 4 -Group round-2/opponent
dotnet run --project $aiProject -c Release -- autotune run --mode strong --players 2 --group round-2/opponent --no-apply
```

`-ApplyEligible` 在擂台及分歧报告生成后，使用原终测报告应用达标的终测候选。它的判定依据是原终测门槛。人工诊断、历史分歧回归和特征消融由使用者执行。人工选择的候选仅用于本次诊断。需要人工复核后再应用时，运行第一条命令，复核通过后显式执行 `apply`。

```powershell
$weightReport = Read-Host '输入通过复核的调优报告 JSON 路径'
dotnet run --project $aiProject -c Release -- apply $weightReport
```

### 没有终测候选时继续擂台

`CandidateChanged=False` 时，从 `Logs/ai-diagnostics/candidate-list-*.html` 查看候选，再把同名的 `candidate-list-*.json` 路径和表中的 `Id` 填入下方脚本。调优报告和周期清单没有 `Candidates` 数组。候选列表的 `Report` 字段指向原调优报告，用于继续步骤 4 和 5。省略 `-Seed` 时沿用原报告的起始种子，显式设置 `-Seed` 可使用新擂台样本。

```powershell
$listPath = (Resolve-Path -LiteralPath (Read-Host '输入 candidate-list-*.json 的路径') -ErrorAction Stop).Path
$list = Get-Content -LiteralPath $listPath -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
if ($null -eq $list.Candidates) { throw "请选择 candidate-list-*.json。当前文件为 $listPath" }
$id = [int]::Parse((Read-Host '输入表中的候选 Id'))
$selected = $list.Candidates | Where-Object Id -eq $id | Select-Object -First 1
if ($null -eq $selected) { throw "找不到候选 Id $id。列表中的 Id 为 $($list.Candidates.Id -join ', ')" }
$candidate = Join-Path (Split-Path -Parent $listPath) "candidate-$id.json"
$selected.Preset | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $candidate -Encoding UTF8 -ErrorAction Stop
& $cycle -SelectedReport $list.Report -CandidatePreset $candidate -Pairs 96 -Iterations 3200 -Milliseconds 5000
```

### 查看分歧局面

选择擂台 JSON，脚本按记录回放全部种子的原座与换座对局，并在 JSON 同目录生成一个 `.trace.html`。在浏览器中展开种子，再展开任一对局。默认定位到首处分歧，可以用下拉框或完整行动记录跳到任意一步，切换行动前后的局面，并查看合法选项、分项得分和完整状态 JSON。行动一致的对局也会列出，从开局开始查看。

`.divergence.html` 和 `.trace.html` 都内嵌公共棋盘、卡牌、骰子和棋子素材，可以离线打开。点击卡牌或板块可放大。选中动作后，棋盘标出取骰位置和行动目标，动作下方显示资源和估算分数变化。展开两局后可勾选同步，按相同步号查看两局的行动前后画面。

```powershell
$arenaReport = Read-Host '输入擂台报告 JSON 路径'
dotnet run --project $aiProject -c Release -- autotune trace --report $arenaReport
```

### 强双人部署估值实验

部署候选在三轮使用 `deployment = 1`，`gardenIncome` 依次为 `0.85`、`0.45`、`0`。1 铁和 3 铁训练场各计一次行动奖励，5 铁训练场计两次奖励。家臣晋升估计计入楼层分差和武士乘数，房间的后续收益从可激活的亮色行动中取最高估值。前两轮的园丁收益按留骰机会估算。[部署候选](../tools/WhiteCastle.Ai/Presets/strong-2p-deployment.json)

回放时，每次骰子实际放到水井算一次投井。牌和板块触发的水井收益单独观察。园丁分左侧免金币奖励和右侧付金币奖励，部署本身都要支付粮食。家臣按终局楼层统计，城门家臣单列。5 铁训练场的第二次奖励属于同一次武士部署。

```powershell
$deploymentPreset = 'tools/WhiteCastle.Ai/Presets/strong-2p-deployment.json'
dotnet run --project $aiProject -c Release -- autotune arena --preset current --preset $deploymentPreset --pairs 48 --iterations 320 --milliseconds 0 --seed 1729007311 --jobs 6
```

这批独立种子共 96 局。每局平均投井次数从 2.07 降至 1.77，武士从 1.33 增至 2.07，晋升家臣从 1.67 增至 1.96，终局均分从 39.60 升至 42.69。3 铁武士从 0.06 增至 0.32，5 铁武士从 0.91 增至 0.93。第 1 轮左侧园丁从 0.73 降至 0.51，第 3 轮右侧园丁从 1.00 降至 0.91。另用种子 `1276133087` 做了 8 局实战预算试跑。候选赢 5 局，两边平均都投井 2.38 次，候选平均武士更少。现有结果用于候选筛选，正式应用门槛仍使用实战预算。

### 强双人库存与灯笼实验

用种子 `14936347` 的 24 对换座对局定位问题。从记录的放骰前局面试走合法落点与后续动作，找出带粮过轮时可放园丁，以及第 1 轮可换牌晋升的路线。候选调低难以花掉的库存收益，估算园丁的留骰机会，以及换牌后剩余个人放骰可带来的灯笼收益。前两轮沿现有行动链短名单试走最多 6 步，跨过补牌时沿用该档位的信息范围。[实验预设](../tools/WhiteCastle.Ai/Presets/strong-2p-economy.json)

| 种子 | 回放位置 | 原计划 | 同一局面用候选搜索 |
| --- | --- | --- | --- |
| `502687946` | 原座，第 1 轮第 25 步 | 有 2 粮仍投井 | 放左侧园丁 |
| `775449557` | 原座，第 1 轮第 23 步 | 投井并选粮食 | 觐见、晋升一层并拿到旧灯笼卡 |
| `220618279` | 原座，第 1 轮第 30 步 | 有 2 粮仍投井 | 改走武士连锁，仍错过园丁 |

独立换座时同时记录第 1、2 轮轮末粮食、通过留骰获得轮末奖励机会的园丁数、第 1 轮新增灯笼卡、投井和终局分数。

```powershell
$economyPreset = 'tools/WhiteCastle.Ai/Presets/strong-2p-economy.json'
dotnet run --project $aiProject -c Release -- autotune arena --preset current --preset $deploymentPreset --preset $economyPreset --pairs 32 --iterations 256 --milliseconds 0 --seed 87139031 --jobs 7
```

固定预算下，库存与灯笼候选对正式版赢 43/64 局，均分高 3.31。第 1 轮平均余粮从 3.63 降至 2.52，左侧园丁从 0.44 增至 0.63，新灯笼卡从 0.44 增至 0.53。第 2 轮平均余粮从 3.03 升至 3.56，获得轮末奖励机会的园丁数从 1.14 降至 0.88。对上一部署候选赢 35/64 局，均分差的配对区间跨过零。另用种子 `100826211` 做了 12 局实战预算试跑。候选对正式版赢 9 局，均分高 3.50，平均搜索迭代从 3163 降至 2718，前两轮的园丁轮末奖励机会也更少。该配置作为实验候选保留。

### 历史实验

旧开局候选曾加权第 1 轮左侧园丁，并对 1 铁武士额外扣分。与库存和灯笼实验的 80 局独立换座中，开局候选第 1 轮左侧园丁从 0.26 增至 0.60，结算的第 1 轮园丁奖励从 0.25 增至 0.46，轮末余粮从 2.88 降至 2.83，1 铁武士从 0.30 降至 0.25。第 1 轮新增灯笼卡从 0.65 降至 0.43。候选赢 37 局，均分低 1.94，配对分差区间跨过零。

用候选复跑同一个放骰前局面时，种子 `1744325113` 换座第 1 轮第 13 步从 1 铁武士改为左侧园丁。种子 `1533514820` 原座第 1 轮第 28 步从 1 铁武士改为 3 铁武士，后续通过个人领地行动放左侧园丁。

更强的第 1 轮权重在独立的 48 局固定预算中把 1 铁武士从 0.27 降至 0.17，余粮从 2.54 增至 3.25。基本候选在 12 局实战预算中对正式版赢 5 局，均分高 0.67，第 1 轮余粮从 2.42 降至 1.33，1 铁武士从 0 增至 0.33。这些开局特征已从评估中移除。

#### 强双人连锁支付实验

连锁支付候选三轮均设 `chainPaymentPenalty = 4`。例如右侧园丁的激活需付 3 钱、后续触发的家臣觐见需再付 2 钱，两笔都要在各自结算时付得起。训练场、个人板块或城堡行动触发的后续支付也按同样方式检查。家臣已完成一次部署后的可选第二步，以及纯资源奖励都不触发这项缺款扣分。[连锁支付候选](../tools/WhiteCastle.Ai/Presets/strong-2p-chain-payment.json)

右侧园丁已上场时，放骰会考虑对应桥留骰的机会，并用放骰和灯笼后的钱币估算轮末是否能再激活。轮末收入按先付激活费、再估算后续行动的顺序计价。轮末激活后的连锁缺款只扣 1 分，因为本次激活来自轮末结算。

```powershell
$paymentPreset = 'tools/WhiteCastle.Ai/Presets/strong-2p-chain-payment.json'
dotnet run --project $aiProject -c Release -- autotune arena --preset $economyPreset --preset $paymentPreset --pairs 12 --iterations 256 --milliseconds 0 --seed 407213879 --jobs 6
```

旧开局候选与连锁支付候选的 24 局历史换座中，轮末付费园丁的触发机会由 9 次增至 14 次，两边各完成 6 次付费激活。放骰后因当前缺款而跳过的行动两边各 3 次。候选赢 12 局，均分低 2。游戏内强双人档随后启用即时重扣和轮末轻扣，并将实际结算估值扩展到三轮的直接部署选择。[游戏内强双人预设](../assets/Resources/AI/strong-2p.json)

## 抓取 BGA 竞技场复盘

```powershell
python tools/fetch_bga_replays.py
```

省略 `--username` 时交互输入用户名，密码输入时不回显。批处理可从环境变量 `BGA_USERNAME` 和 `BGA_PASSWORD` 读取凭据。会话仅在本次运行中保存在内存。

默认从给定玩家的姬路城历史抓取最多 30 局。可通过一个或多个 `--stats-url` 更换玩家列表，`--limit 0` 取消扫描总量上限，`--per-source-limit` 限制每份历史的桌数，`--list-only` 只列桌号和复盘链接。工具按 BGA 的竞技场计分字段筛选，只取两名真人正常打完的对局，跳过认输，并按桌号去重。共同对局计入双方的来源额度，复盘只抓取一次。 [默认对局列表](https://boardgamearena.com/gamestats?player=98231251&game_id=2242)

```powershell
python tools/fetch_bga_replays.py --stats-url 'https://boardgamearena.com/gamestats?player=98231251&game_id=2242' --limit 10
```

默认输出位于 `Logs/bga-replays/`。`index.json` 记录来源、桌号、官方复盘链接、对局元数据及下载结果。每局对应一个以桌号命名的 JSON，保留 BGA 的事件顺序和事件参数。可以直接用官方链接看棋盘回放。本地 JSON 是 BGA 原始事件记录，尚未转换为本项目的规则命令或逐步局面快照。尚未生成的复盘会请求 BGA 准备归档。重跑时复用已下载的复盘，`--refresh` 会重新下载。单桌失败会记入索引并继续抓取。用 `--append` 把新来源加到现有下载索引，并保留旧桌。

## 实验归档

历史逐手计时、BGA 先验收尾和原工程记录保留在 Git 提交 `edd2f55`。查看历史对局用 `autotune trace`，重跑历史候选使用对应的源代码版本。BGA 实验冻结分组存于[评测数据](../tools/WhiteCastle.Ai/bga-multiplayer-split.json)。

```powershell
git show edd2f55:docs/AI-DUEL-TIMING.md
git show edd2f55:docs/AI-HANDOFF.md
git show edd2f55:docs/IMPLEMENTATION.md
git show edd2f55:docs/PHYSICAL_LAYOUT.md
git show edd2f55:docs/VALIDATION.md
```

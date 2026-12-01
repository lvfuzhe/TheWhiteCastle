# AI 实验交接

## 当前状态

- 游戏内强双人档使用原有启发式 MCTS 和残局精确搜索。BGA 动作先验可通过候选预设启用，只影响 MCTS 根节点放骰动作的扩展顺序，正式预设仍关闭。
- 首版 BGA 动作先验用同一位玩家的 22 桌、198 手训练，另留 7 桌、63 手验证，前三命中率为 34.1%。人工偏好训练入口已接入，首版使用实际放骰选择。强度 `0.75` 在 8 对实战预算对局中胜 9/16 局，平均分差 +0.50，配对区间 −1.00 至 +2.00。
- 多玩家模型已用四位玩家的 58 桌、522 手实战落骰训练。整桌和整位玩家留出的对数损失均下降约 0.021，前三命中率分别提高 6.34 和 0.58 个百分点。 [离线对照](AI.md#多玩家放骰排序对照)
- 多玩家候选的 4 对实战预算试跑胜 5/8 局，配对均分 +1.00，95% 区间为 −1.65 至 +3.65。配对混合回报区间下界为 42.1%，本轮停在试跑阶段。 [实战预算试跑](AI.md#多玩家先验实战预算试跑)
- 试跑抽出的 32 个局面中，3200 次固定迭代复现了三处实战首次分歧，并发现 5 处落骰变化。每处用 8 个种子、每手 512 次迭代由基线续跑，平均分差有 4 处增加、1 处下降。局面来自三个试跑种子，保留为离线回归材料。 [落骰分歧复核](AI.md#多玩家先验落骰分歧复核)
- 8 对新种子的独立实战筛选中，多玩家候选 8 胜 8 负，配对均分 +2.94，95% 区间为 −1.87 至 +7.74。配对混合回报区间下界为 38.9%，本轮停在筛选阶段。 [独立实战筛选](AI.md#多玩家先验独立实战筛选)
- 独立实战记录抽取的 32 个局面，在 3200 次迭代下复现了八对的首次分歧。8 处落骰变化用每手 512 次迭代配对续跑，第一轮 4 处平均 −0.84，第二、三轮 4 处平均 +8.63。局面结果支持按轮次比较先验，整局筛选仍采用独立换座。 [独立局面复核](AI.md#独立局面的落骰复核)
- 按轮次消融用八个新种子做了三组换座。仅第二、三轮启用先验，在每手 512 次固定迭代下对全程先验 8 胜 8 负，对正式基线 7 胜 9 负。三组的配对混合回报区间均跨过 50%。 [按轮次消融](AI.md#多玩家先验按轮次消融)
- 后两轮先验在 8 对新种子的实战预算筛选中 7 胜 9 负，配对均分 −1.31，95% 区间为 −5.02 至 +2.40。配对混合回报区间下界为 32.4%，本轮停在筛选阶段。 [后两轮实战筛选](AI.md#后两轮先验实战预算筛选)
- 已用高手实战落骰对首批 24 道盲评题自动生成成对标签，并按冻结切分复训。整桌和整位玩家留出的前三命中率分别提高 1.71 和 3.13 个百分点，对数损失分别上升约 0.0101 和 0.0093。成对候选和报告在 `Logs/bga-training/multiplayer-observed/`。 [成对训练对照](AI.md#高手实战选择的成对训练对照)
- 成对模型对原多玩家模型的 8 对固定预算换座中 5 胜 11 负，配对均分 −5.06，95% 区间为 −12.69 至 +2.57。配对混合回报为 35.4%，本轮停在固定预算筛选。 [成对模型换座](AI.md#成对训练模型换座对照)
- 成对模型的首次分歧复核已完成。512 次迭代复现 7 对首次分歧和 1 对一致走法。三处负例的首次分歧各不相同，三处同落骰对照在配对续跑中的结果有升有降。成对候选结束筛选，局面留作回归。 [首次分歧复核](AI.md#成对训练模型首次分歧复核)
- 跨报告回归复跑了 8 个落骰根。512 次迭代复现 7 处分歧，3200 次迭代的 4 处分歧均更换了动作组合。补齐 4 处原落骰分歧的配对续跑后，2 处平均分差增加、2 处下降。历史反例支持将本轮结果保留作离线回归。 [跨报告回归](AI.md#成对训练分歧跨报告回归)
- 第三轮第 4 手超时候选在 6 个历史超时局面中复现 3 个增分，在 8 对短预算新种子中复现 2 个增分。独立实战 8 胜 8 负，配对混合回报为 51.1%，95% 区间下界 49.7%，本轮停在筛选。候选用 `retainFourthHandImprovement` 启用。 [第 4 手实验](AI.md#第三轮第-4-手超时保留已验证计划)
- 最后一手落骰后压缩缓存键，5 个两边均完成证明的回归局面减少了 22%–49% 的节点，终局分差及排名一致。独立实战 7 胜 9 负，配对混合回报区间下界 36.8%，本轮停在筛选。`1225584760` 和 `1470674407` 可用于对照同局面下的证明超时。 [末手缓存实验](AI.md#最后一手落骰后的缓存键)
- 第 4 手预算复核从两份实战报告提取 12 对同局面，按原迭代数重建计划。`1225584760` 在共同节点上限下两种缓存给出同一结果。另 13 个独立旧种子上，2048 次迭代对 512 次增分 4 处、持平 9 处，胜负一致。 [第 4 手预算复核](AI.md#第-4-手初始计划与证明预算复核)
- 第 4 手 MCTS 上限 5 秒的候选在 8 个单路复核局面上得到相同最终计划。正式预算独立换座 8 胜 8 负，配对混合回报为 50.5%，95% 区间下界 49.7%，本轮停在筛选。两处超时后增分与一处基线证明增分可用于回归。 [时间分配实验](AI.md#第-4-手-mcts-与证明的时间分配)
- 第 4 手证明的访问数排序，在 29 个固定节点对照中验证分差增加 4 处、下降 3 处、持平 22 处。8 对短预算独立换座整局走法一致，双方各完成 2 次证明。候选停在短预算筛选。 [访问数排序实验](AI.md#第-4-手证明按-mcts-访问数排列备选落骰)
- 最近几轮集中在离线诊断。已比较同落骰续招、一条和两条备选、贪心复核、两手搜索以及终局复核。独立的 15 个局面上，64 次迭代的终局复核平均 +1.16 分，有备选时平均用时 49.41 秒。0 次与 16 次终局复核分别为 −0.38 和 −1.05 分。现有结果适合保留为离线回归材料。先暂停继续扫这些预算和备选数量。

## 后续步骤

1. **保留已复现的回归局面。** 首次分歧报告中的三处负例 `1160358442`、`165790083`、`1354402018`，以及净胜对照 `489131275` 和走法一致对照 `1283046785`，可用于检查后续改动的影响。水井取舍可对照 `222313441` 和 `1158227424`，卡牌行换序可对照 `709609664` 的动作序号 29。
2. **新候选从可重复的问题出发。** 多个独立种子出现同一问题且有对照支持时，只做一项可消融的改动。BGA 训练继续使用高手实战选择和冻结桌号，实战比较以正式强双人档为基线。
3. **沿用实战门槛。** 固定预算对照支持新候选时，再用实战预算对正式档独立筛选。配对混合回报区间下界超过 50% 时，进入至少 48 对新种子的正式终测。

## 新会话提示词

```text
读取 docs/AI-HANDOFF.md 和 AGENTS.md，继续姬路城强双人 AI 实验。先看 docs/AI.md 的「第 4 手证明按 MCTS 访问数排列备选落骰」。排序、时间分配、末手缓存和保留已验证计划均已完成本轮筛选。`668424699` 和 `1225584760` 可用于对照固定节点收益。

优先检查多个独立种子是否出现同一个规则或搜索问题，使用已有回归报告核对反例。有可验证的假设时，完成一项单变量改动和独立种子换座。证据分散时，记录可以复现的结论。

BGA 训练继续使用高手实战选择和冻结桌号。正式强双人档作为实战基线，进入 48 对正式终测前，独立实战筛选的配对混合回报区间下界必须超过 50%。将方法、结论、报告路径更新到 Markdown，完成适用检查和构建后提交本地 Git，并报告哈希。
```

## 多玩家 BGA 清单

本地索引按桌号去重后包含 94 桌，其中 93 桌可提取 837 手。认输对局 `953426620` 保留在索引中供核对。

| BGA 玩家 | 已索引 | 可用桌数 | 可提取手数 |
| --- | ---: | ---: | ---: |
| [98231251](https://boardgamearena.com/gamestats?player=98231251&game_id=2242) | 30 | 29 | 261 |
| [100834823](https://boardgamearena.com/gamestats?player=100834823&game_id=2242) | 16 | 16 | 144 |
| [98145473](https://boardgamearena.com/gamestats?player=98145473&game_id=2242) | 16 | 16 | 144 |
| [96797895](https://boardgamearena.com/gamestats?player=96797895&game_id=2242) | 16 | 16 | 144 |
| [100745631](https://boardgamearena.com/gamestats?player=100745631&game_id=2242) | 16 | 16 | 144 |

以下命令从每位新增玩家取最多 16 桌，保留原索引并按桌号去重。`Logs/bga-training/inventory.json` 记录逐桌手数、跳过原因和各玩家小计。多个目标玩家的共同对局会计入各自的小计。

```powershell
python tools/fetch_bga_replays.py --append --limit 0 --per-source-limit 16 `
  --stats-url 'https://boardgamearena.com/gamestats?player=100834823&game_id=2242' `
  --stats-url 'https://boardgamearena.com/gamestats?player=98145473&game_id=2242' `
  --stats-url 'https://boardgamearena.com/gamestats?player=96797895&game_id=2242' `
  --stats-url 'https://boardgamearena.com/gamestats?player=100745631&game_id=2242'
dotnet run --project tools/WhiteCastle.Ai -c Release -- inventory-bga
```

| 冻结切分 | 桌数 | 手数 |
| --- | ---: | ---: |
| 训练 | 58 | 522 |
| 整桌留出 | 19 | 171 |
| 整位玩家留出 | 16 | 144 |

训练集保留首版训练的 22 桌。整桌留出沿用首版的 7 桌，并从另外三位训练玩家各取 4 桌，按 `SHA-256("471029:<桌号>")` 升序选取。整位玩家留出包含 `100745631` 的全部 16 桌。三个集合的桌号互斥。 [冻结桌号](bga-multiplayer-split.json)

## 入口与数据

- 正式基线在 [strong-2p.json](../assets/Resources/AI/strong-2p.json)，抓取、训练和偏好标注见 [AI.md](AI.md#抓取-bga-竞技场复盘)。
- 本地索引为 `Logs/bga-replays/index.json`，首版模型在 `Logs/bga-training/strong-2p-bga.json`，旧实验报告在 `Logs/bga-training/strength-sweep/`。这些文件由 Git 忽略。新会话优先读取报告的摘要，具体局面按种子查阅。
- `Logs/bga-training/multiplayer/` 含多玩家候选 `strong-2p-bga.json`、离线报告 `report.json`、实战试跑报告 `live-pilot.json`、固定迭代对照 `root-comparison.json`、终局续跑报告 `placement-continuations.json` 和独立筛选报告 `live-independent.json`。
- 同目录的 `root-comparison-independent.json` 和 `placement-continuations-independent.json` 记录独立筛选局面的固定迭代对照与终局续跑。
- 同目录的 `strong-2p-bga-rounds-2-3.json`、`round-ablation.json` 和 `live-rounds-2-3.json` 分别是后两轮候选、消融对打和实战筛选报告。
- `Logs/bga-training/multiplayer-observed/` 含成对模型 `strong-2p-bga.json`、离线报告 `report.json` 和固定预算换座报告 `fixed-head-to-head.json`。
- 同目录的 `fixed-head-to-head.divergence.html`、`first-divergences.json` 和 `first-divergences-chain.json` 分别保存回放、首次分歧的根节点复跑和同落骰分歧的终局续跑。
- 同目录的 `first-divergences-budget-check.json` 保存同一批落骰根的三档固定迭代结果，`first-divergences-placement.json` 保存 4 处改落骰的终局续跑。
- `Logs/fourth-hand-review/` 保存第 4 手候选 `strong-2p-retain-improvement.json`、历史证明回归 `historical-node-budget.json`、短预算换座 `fixed-independent.json`、同节点上限复核 `fixed-node-budget.json`、实战预算换座 `live-independent.json` 和逐局回放 `live-independent.divergence.html`。
- `Logs/compact-last-hand/` 保存末手缓存候选 `strong-2p-compact-last-hand.json`、固定节点报告 `fixed-nodes-compact.json`、`live-nodes-baseline.json`、`live-nodes-compact.json`，以及独立换座 `fixed-independent.json`、`live-independent.json` 和对应 `.divergence.html` 回放。
- `Logs/fourth-hand-hints/` 保存第 4 手同局面复核 `matched-roots.json` 和独立种子固定迭代对照 `independent-iterations.json`。
- `Logs/fourth-hand-timing/` 保存时间分配候选 `strong-2p-mcts-5s.json`、单路对照 `paired-positions.json`、实战换座 `live-independent.json` 和回放 `live-independent.divergence.html`。
- `Logs/fourth-hand-placement-order/` 保存访问数排序候选 `strong-2p-visit-order.json`、排名和固定节点报告 `fixed-nodes.json`、独立换座 `fixed-independent.json` 和回放 `fixed-independent.divergence.html`。
- 低预算实验提交为 `7110ad8`。构建和提交遵循仓库的 [AGENTS.md](../AGENTS.md)。

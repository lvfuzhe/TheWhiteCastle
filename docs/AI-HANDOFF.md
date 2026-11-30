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
- 最近几轮集中在离线诊断。已比较同落骰续招、一条和两条备选、贪心复核、两手搜索以及终局复核。独立的 15 个局面上，64 次迭代的终局复核平均 +1.16 分，有备选时平均用时 49.41 秒。0 次与 16 次终局复核分别为 −0.38 和 −1.05 分。现有结果适合保留为离线回归材料。先暂停继续扫这些预算和备选数量。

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
- 低预算实验提交为 `7110ad8`。构建和提交遵循仓库的 [AGENTS.md](../AGENTS.md)。

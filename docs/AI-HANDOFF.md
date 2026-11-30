# AI 实验交接

## 当前状态

- 游戏内强双人档使用原有启发式 MCTS 和残局精确搜索。BGA 动作先验可通过候选预设启用，只影响 MCTS 根节点放骰动作的扩展顺序，正式预设仍关闭。
- 首版 BGA 动作先验用同一位玩家的 22 桌、198 手训练，另留 7 桌、63 手验证，前三命中率为 34.1%。人工偏好训练入口已接入，首版使用实际放骰选择。强度 `0.75` 在 8 对实战预算对局中胜 9/16 局，平均分差 +0.50，配对区间 −1.00 至 +2.00。
- 多玩家模型已用四位玩家的 58 桌、522 手实战落骰训练。整桌和整位玩家留出的对数损失均下降约 0.021，前三命中率分别提高 6.34 和 0.58 个百分点。多玩家模型的实战预算试跑待进行。 [离线对照](AI.md#多玩家放骰排序对照)
- 最近几轮集中在离线诊断。已比较同落骰续招、一条和两条备选、贪心复核、两手搜索以及终局复核。独立的 15 个局面上，64 次迭代的终局复核平均 +1.16 分，有备选时平均用时 49.41 秒。0 次与 16 次终局复核分别为 −0.38 和 −1.05 分。现有结果适合保留为离线回归材料。先暂停继续扫这些预算和备选数量。

## 下一步

1. **用实战预算确认。** 用多玩家候选与当前正式强双人档在全新种子上做小规模换座试跑，同时记录胜负、配对分差、耗时和完成迭代数。结果支持继续时，再进至少 48 对的正式终测。现有应用门槛是配对混合回报区间下界超过 50%。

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
- 多玩家候选与报告分别为 `Logs/bga-training/multiplayer/strong-2p-bga.json` 和 `Logs/bga-training/multiplayer/report.json`。
- 低预算实验提交为 `7110ad8`。构建和提交遵循仓库的 [AGENTS.md](../AGENTS.md)。

# AI 实验交接

## 当前状态

- 游戏内强双人档使用原有启发式 MCTS 和残局精确搜索。BGA 动作先验可通过候选预设启用，只影响 MCTS 根节点放骰动作的扩展顺序，正式预设仍关闭。
- 本地有 30 局 BGA 双人竞技场复盘。首版动作先验用同一位玩家的 22 桌、198 手训练，另留 7 桌、63 手验证，前三命中率为 34.1%。人工偏好训练入口已接入，首版使用实际放骰选择。强度 `0.75` 在 8 对实战预算对局中胜 9/16 局，平均分差 +0.50，配对区间 −1.00 至 +2.00。
- 最近几轮集中在离线诊断。已比较同落骰续招、一条和两条备选、贪心复核、两手搜索以及终局复核。独立的 15 个局面上，64 次迭代的终局复核平均 +1.16 分，有备选时平均用时 49.41 秒。0 次与 16 次终局复核分别为 −0.38 和 −1.05 分。现有结果适合保留为离线回归材料。先暂停继续扫这些预算和备选数量。

## 下一步

1. **先做多玩家数据清单。** 用 `tools/fetch_bga_replays.py` 的重复 `--stats-url` 接入不同高手的历史。计划扩充到 60–100 局完整双人竞技场对局，按桌号去重，列出每个玩家的可用对局和可提取手数。新增来源时把原 30 局一并列入。把所有相关对局按整桌切分，有足够玩家时再做整位玩家留出。先冻结切分，再训练。
2. **用现有模型做对照。** 运行 `train-bga`，固定正式基线、模型结构和根节点先验强度。比较原单玩家模型和新多玩家模型的留出集对数损失及前三命中率。若有人工复盘，先收集一小批同一局面下的 A/B 偏好，并保留相当和不确定选项；训练和留出各自使用专属桌号。
3. **用实战预算确认。** 在全新种子上做小规模换座试跑，同时记录胜负、配对分差、耗时和完成迭代数。结果支持继续时，再进至少 48 对的正式终测。现有应用门槛是配对混合回报区间下界超过 50%。

## 多玩家 BGA 清单

本地索引包含原玩家 `98231251` 的 30 桌，其中 29 桌可提取 261 手，该玩家的一桌认输对局 `953426620` 保留在索引中供核对。四个新增玩家的历史均要求登录 BGA，尚未取得新复盘。

| BGA 玩家 | 已索引 | 可用桌数 | 可提取手数 |
| --- | ---: | ---: | ---: |
| [98231251](https://boardgamearena.com/gamestats?player=98231251&game_id=2242) | 30 | 29 | 261 |
| [100834823](https://boardgamearena.com/gamestats?player=100834823&game_id=2242) | 待抓取 | 待核验 | 待核验 |
| [98145473](https://boardgamearena.com/gamestats?player=98145473&game_id=2242) | 待抓取 | 待核验 | 待核验 |
| [96797895](https://boardgamearena.com/gamestats?player=96797895&game_id=2242) | 待抓取 | 待核验 | 待核验 |
| [100745631](https://boardgamearena.com/gamestats?player=100745631&game_id=2242) | 待抓取 | 待核验 | 待核验 |

在仓库根目录的终端运行以下命令。抓取工具会提示登录，每位新增玩家先取最多 16 桌，保留原 30 桌并按桌号去重。

```powershell
python tools/fetch_bga_replays.py --append --limit 0 --per-source-limit 16 `
  --stats-url 'https://boardgamearena.com/gamestats?player=100834823&game_id=2242' `
  --stats-url 'https://boardgamearena.com/gamestats?player=98145473&game_id=2242' `
  --stats-url 'https://boardgamearena.com/gamestats?player=96797895&game_id=2242' `
  --stats-url 'https://boardgamearena.com/gamestats?player=100745631&game_id=2242'
dotnet run --project tools/WhiteCastle.Ai -c Release -- inventory-bga
```

`Logs/bga-training/inventory.json` 记录逐桌手数、跳过原因和各来源玩家小计。总体按桌号计数，共同对局会计入双方的玩家小计。如果首轮不足 60 张可用桌，可以逐步提高每位玩家的上限，重跑时复用已下载的复盘。数据齐备后冻结具体桌号，旧模型报告里的 22 张训练桌须从两个评估集排除。若安排整位玩家留出，该玩家参加过的所有桌都划入同一留出集。

## 入口与数据

- 正式基线在 [strong-2p.json](../assets/Resources/AI/strong-2p.json)，抓取、训练和偏好标注见 [AI.md](AI.md#抓取-bga-竞技场复盘)。
- 本地索引为 `Logs/bga-replays/index.json`，首版模型在 `Logs/bga-training/strong-2p-bga.json`，旧实验报告在 `Logs/bga-training/strength-sweep/`。这些文件由 Git 忽略。新会话优先读取报告的摘要，具体局面按种子查阅。
- 低预算实验提交为 `7110ad8`。构建和提交遵循仓库的 [AGENTS.md](../AGENTS.md)。

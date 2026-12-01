# AI 实验收尾

现行强双人档作为正式版本。它使用 [强双人预设](../assets/Resources/AI/strong-2p.json) 和现有的 MCTS、残局精确搜索。第三轮第 4 手超时沿用 MCTS 计划，末两手按规则分求解。第 4 手变体和 BGA 放骰先验均已结束筛选，正式配置以既有基线交付。 [搜索与评测](AI.md)

## 筛选结果

| 候选 | 对局预算 | 胜负 | 配对混合回报 | 95% 区间 | 本地报告 |
| --- | --- | --- | ---: | ---: | --- |
| 多玩家 BGA 放骰先验 | 实战 | 8 胜 8 负 | 52.7% | 38.9%–66.6% | `Logs/bga-training/multiplayer/live-independent.json` |
| 仅后两轮启用 BGA 先验 | 实战 | 7 胜 9 负 | 44.8% | 32.4%–57.1% | `Logs/bga-training/multiplayer/live-rounds-2-3.json` |
| 成对训练 BGA 先验（对原多玩家模型） | 固定预算 | 5 胜 11 负 | 35.4% | 17.4%–53.4% | `Logs/bga-training/multiplayer-observed/fixed-head-to-head.json` |
| 第 4 手超时保留已验证计划 | 实战 | 8 胜 8 负 | 51.1% | 49.7%–52.6% | `Logs/fourth-hand-review/live-independent.json` |
| 末手缓存键压缩 | 实战 | 7 胜 9 负 | 43.0% | 36.8%–49.1% | `Logs/compact-last-hand/live-independent.json` |
| 第 4 手 MCTS 上限 5 秒 | 实战 | 8 胜 8 负 | 50.5% | 49.7%–51.4% | `Logs/fourth-hand-timing/live-independent.json` |
| 第 4 手按 MCTS 访问数排序 | 短预算 | 8 胜 8 负 | 50.0% | 50.0%–50.0% | `Logs/fourth-hand-placement-order/fixed-independent.json` |

上述独立筛选各用 8 个种子换座。实战筛选要求区间下界超过 50% 才进入至少 48 对的新种子正式终测。

## 回归材料

- BGA 训练使用 58 桌、522 手高手实战放骰，整桌留出 19 桌、整位玩家留出 16 桌。原始复盘与索引在 `Logs/bga-replays/`，样本清点在 `Logs/bga-training/inventory.json`。 [冻结桌号](bga-multiplayer-split.json)
- 成对训练首次分歧可用 `1160358442`、`165790083`、`1354402018` 做回归，`489131275` 和 `1283046785` 分别提供增分和走法一致对照。报告位于 `Logs/bga-training/multiplayer-observed/first-divergences*.json`。
- 第 4 手保留已验证计划的历史回归位于 `Logs/fourth-hand-review/historical-node-budget.json`。末手缓存的同节点对照位于 `Logs/compact-last-hand/live-nodes-*.json`，5 个两边均完成证明的局面减少了 22%–49% 的节点，分差和排名一致。
- 第 4 手初始计划、时间和排序的对照分别位于 `Logs/fourth-hand-hints/matched-roots.json`、`Logs/fourth-hand-timing/paired-positions.json` 和 `Logs/fourth-hand-placement-order/fixed-nodes.json`。排序的收益和反例可看 `668424699` 与 `1225584760`。

## 查看与复现

`Logs/` 是本地数据目录。现行 `autotune trace` 可用实验对打 JSON 生成回放，并展示原报告的预设。重新运行实验搜索或 BGA 训练时，在单独工作树使用归档版本，并把所需本地报告或复盘放到该工作树的对应 `Logs/` 路径。

```powershell
git worktree add --detach ../TheWhiteCastle-ai-archive 0174fce
git show 0174fce:docs/AI.md
```

## 收尾验证

规则、素材和 AI 工具检查通过。清理前后用 3 个固定种子换座，6 局逐动作、迭代数、搜索节点和得分一致，报告位于 `Logs/ai-closeout/`。Windows 构建和 AI 席位冒烟通过。完整界面冒烟停在滚动视口的按钮裁剪断言，日志位于 `Builds/Validation/player-smoke.log`。

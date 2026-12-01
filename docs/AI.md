# 姬路城 AI 搜索与评测

首页先选 2、3 或 4 人，为每个席位保存姓名和玩家、强 AI 或弱 AI 控制类型。强 AI 可读取开局确定的骰子和牌序，弱 AI 只使用公开信息并采样未知内容。每次搜索建立独立快照，规划当前席位到确认前的动作链，后台搜索支持取消，主线程提交前复核局面和合法动作。

四套预设通过文件名对应强弱档和人数。终局回报使用 25% 第一名结果和 75% 压缩分差。多人局按并列第一份额计算结果项，终局规则和同分顺序由规则层提供。[预设目录](../assets/Resources/AI/)

## 预设和评估

### 搜索超参数

下表为游戏内各档位的当前配置。每套预设的搜索参数在三轮中通用，轮内评估权重从同一预设的 `rounds` 读取。

| 预设字段 | 弱双人 `weak-2p` | 弱多人 `weak-multi` | 强双人 `strong-2p` | 强多人 `strong-multi` | 用途 | Autotune |
| --- | ---: | ---: | ---: | ---: | --- | --- |
| `iterations` | 64 | 56 | 3200 | 3200 | 一次回合搜索的 MCTS 迭代上限。 | 沿用基线 |
| `milliseconds` | 160 | 160 | 30000 | 5000 | 一次回合搜索的时间上限，单位为毫秒，树遍历和模拟也检查截止时间。 | 沿用基线 |
| `treeDepth` | 12 | 12 | 26 | 22 | 树内路径的最大深度。 | `search` |
| `rolloutSteps` | 16 | 15 | 32 | 28 | 离开搜索树后最多模拟的步数，随机事件解析占一步。 | `search` |
| `exploration` | 0.78 | 0.82 | 0.82 | 0.87 | 提高访问较少的子节点在选择阶段的优先级。 | `search` |
| `noiseProbability` | 0.14 | 0.16 | 0.12 | 0.12 | 每次模拟选招启用随机扰动的概率。 | `search` |
| `noiseAmplitude` | 0.45 | 0.48 | 0.45 | 0.44 | 启用扰动时，每个候选走法额外加上的随机分值上限。 | `search` |

节点扩展上限由固定公式 `3 + floor(1.6 * sqrt(访问次数))` 计算。CLI 的 `search` 组以当前基线为中心，探索系数、扰动概率、扰动幅度、树深和模拟步数的候选范围分别向两侧扩展 0.45、0.14、0.35、5、7，并裁到字段的上下界。[预设目录](../assets/Resources/AI/) · [搜索实现](../assets/Scripts/AI/MctsSearch.cs) · [实战预算](../assets/Scripts/AI/CastleSearch.cs) · [调优分组](../tools/WhiteCastle.Ai/Tuning.cs)

同一回合内，不同顺序的动作在相同搜索深度到达相同局面时，共享后续搜索，每条入边各自记录访问次数和回报。局面比较包括有序待结算任务。弱档在未知事件揭示前结束树内遍历，强档的局面键同时包含已知的牌序与预掷骰子。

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

强双人档第三轮前 3 手使用 MCTS，每手上限为 30 秒和 3200 次迭代。全桌第 4 手的总时间上限同样为 30 秒，MCTS 阶段最多用 2.5 秒，且至多占调用预算的一半，剩余时间用于按终局分差做精确搜索。搜索先验证 MCTS 路线，再逐条生成其他合法路线，并用第 5、6 手的结果淘汰无法超过当前最佳分差的候选。超时沿用 MCTS 计划。仅按迭代次数运行时，第 4 手使用 MCTS。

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

match 使用相同 seed 交换参评席位，报告保存座次、排名、分数、动作、耗时、迭代数、平均分差和全桌第一名份额。preset-match 支持两个到四个预设两两比较，match --replay 可按报告内嵌的预设和 seed 复跑。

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

#### 第三轮第 4 手超时保留已验证计划

在多玩家先验试跑、独立筛选、后两轮筛选和首版先验实战筛选中，正式档有 14 个不同种子在第三轮第 4 手证明超时。原流程先以精确应手评估 MCTS 计划，再逐条证明其他完整计划。超时时会回到原 MCTS 计划。候选仅打开 `retainFourthHandImprovement`，允许保留已经完成应手验证、且严格优于原计划的当前最优计划。日志将这类超时记为 `fourth-hand-improved`。正式预设缺省关闭该开关。

回归选用最早的多玩家实战试跑及其独立筛选。逐局重放，提取正式档出手的第三轮第 4 手。以原记录的完整计划为起点，证明超时的局面使用原记录节点数作为固定上限，原先求解成功的局面多留一个节点以允许末尾检查。对两条计划都用正式残局求解器走完末两手，核对规则终局分差和排名。成功求解对照从原记录的精确计划开始，因此节点耗用可以与原先从 MCTS 起步的证明不同。

已核验两份报告的 24 局。正式档的 6 个历史超时局面中，3 个在固定节点上限前找到并验证了更优计划，另 3 个保留原计划。6 个原先完整求解的对照局面均保留原计划。`386681210`、`45118664` 和 `460676159` 的精确终局分差分别增加 10、5 和 2 分，其中 `386681210` 从负局变为胜局。

```powershell
$review = 'Logs/fourth-hand-review'
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune fourth-hand-compare `
  --report Logs/bga-training/multiplayer/live-pilot.json `
  --report Logs/bga-training/multiplayer/live-independent.json `
  --jobs 3 --output "$review/historical-node-budget.json"
$candidate = Join-Path $review 'strong-2p-retain-improvement.json'
$preset = Get-Content -Raw -Encoding UTF8 assets/Resources/AI/strong-2p.json | ConvertFrom-Json
$preset | Add-Member -NotePropertyName retainFourthHandImprovement -NotePropertyValue $true -Force
$preset | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 $candidate
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --pairs 8 --jobs 3 `
  --seed 1549617568 --iterations 128 --milliseconds 6000 --preset $candidate --preset current `
  --output "$review/fixed-independent.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune fourth-hand-compare `
  --report "$review/fixed-independent.json" --output "$review/fixed-node-budget.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --budget live --pairs 8 --jobs 4 `
  --seed 2142712581 --preset $candidate --preset current --output "$review/live-independent.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune diverge `
  --report "$review/live-independent.json" --output "$review/live-independent.divergence.html"
```

短预算换座使用 8 个新种子，双方共用每手 128 次迭代和 6 秒上限。16 局回放核验通过，每对在开始第三轮第 4 手前行动一致，6 对全局一致。`887245473` 和 `532682455` 在证明超时后分别保留了多得 7 分和 3 分的完整计划，后者从同分判负变为胜局。用这两局基线的节点数 `218954` 和 `231613` 复跑，也分别得到同样的 7 分和 3 分增益。候选 9 胜 7 负，配对均分差 +0.63，95% 区间为 −0.26 至 +1.51。配对混合回报为 52.6%，95% 区间为 48.4% 至 56.7%。

实战筛选用另一批 8 个种子，每手 3200 次迭代和 30 秒上限。16 局回放通过。候选 8 胜 8 负，配对均分差 +0.19，95% 区间为 −0.81 至 +1.18。配对混合回报为 51.1%，95% 区间为 49.7% 至 52.6%。候选负责该手的 8 局中，2 局完整求解、3 局超时后保留了已验证计划、3 局沿用 MCTS 计划。基线为 2 局完整求解、6 局沿用 MCTS 计划。种子 `154997167` 在第 4 手前已发生分歧，其余 7 对到该手前动作一致。进入 48 对终测要求区间下界超过 50%，本轮停在实战筛选，候选保留为实验配置。

#### 最后一手落骰后的缓存键

两人第三轮最后一手落骰后，合法后续行动和终局计分已不依赖桥上骰子、端点侧或放置区的骰子占用。候选打开 `compactLastHandKey`，仅在精确末手求解的已落骰状态省去这些缓存字段。落骰前保留骰子完整信息，缓存仍区分行动队列、资源、单位、卡牌与影响力等结算状态。候选从正式档生成，实战只切换这一项。

固定节点回归从上一轮的短预算及实战报告提取正式档第 4 手局面，沿用原计划和原节点上限。两套诊断都保留已证明更优的计划，便于区分搜索增益和提前完整求解。终局分差及排名由正式档末两手精确搜索复核。短预算对照的原始结果使用上一轮 `Logs/fourth-hand-review/fixed-node-budget.json`。

```powershell
$review = 'Logs/compact-last-hand'
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune fourth-hand-compare `
  --report Logs/fourth-hand-review/fixed-independent.json --compact-last-hand-key --jobs 2 `
  --output "$review/fixed-nodes-compact.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune fourth-hand-compare `
  --report Logs/fourth-hand-review/live-independent.json --jobs 2 --output "$review/live-nodes-baseline.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune fourth-hand-compare `
  --report Logs/fourth-hand-review/live-independent.json --compact-last-hand-key --jobs 2 `
  --output "$review/live-nodes-compact.json"
$candidate = Join-Path $review 'strong-2p-compact-last-hand.json'
$preset = Get-Content -Raw -Encoding UTF8 assets/Resources/AI/strong-2p.json | ConvertFrom-Json
$preset | Add-Member -NotePropertyName compactLastHandKey -NotePropertyValue $true -Force
$preset | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 $candidate
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --pairs 8 --jobs 3 `
  --seed 2025638737 --iterations 128 --milliseconds 6000 --preset $candidate --preset current `
  --output "$review/fixed-independent.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune diverge `
  --report "$review/fixed-independent.json" --output "$review/fixed-independent.divergence.html"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --budget live --pairs 8 --jobs 4 `
  --seed 1295517155 --preset $candidate --preset current --output "$review/live-independent.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune diverge `
  --report "$review/live-independent.json" --output "$review/live-independent.divergence.html"
```

16 个固定节点回归局面来自 16 个独立种子。两边均完成证明的 5 个局面终局分差与排名一致，候选减少 22% 至 49% 的节点。短预算局面 `2038257206` 在相同上限内从超时变为完整证明，分差仍为 +3。旧实战局面 `2001984704` 与 `97017529` 各多验证了 1 分，其余未完整求解的回归局面分差和排名一致。

短预算换座为 8 胜 8 负，配对均分差 −1.13，95% 区间为 −3.72 至 +1.47。配对混合回报为 48.9%，95% 区间为 44.1% 至 53.7%。16 局回放通过。候选在负责第 4 手的 7 局中完整证明 2 局，基线负责该手的 9 局均超时。`724016911` 在第 4 手才分歧，候选完成证明并多得 1 分。3 对换座局在第 4 手前已有分歧，实战预算筛选延续固定节点回归观察到的求解收益，并按独立批次判定整局表现。

实战预算另取 8 个独立种子，双方每手最多 3200 次迭代和 30 秒。16 局回放通过。候选 7 胜 9 负，配对均分差 −4.31，95% 区间为 −9.42 至 +0.80。配对混合回报为 43.0%，95% 区间为 36.8% 至 49.1%。候选完成第 4 手证明 2/7 局，基线为 5/9 局。8 对中有 4 对全局一致、3 对在第 4 手前已经分歧。

其余一对 `1225584760` 在同局面开始第 4 手。候选 MCTS 完成 286 次迭代，证明访问 1151871 个节点后超时。基线 MCTS 完成 2068 次迭代，证明访问 2360574 个节点后完成，第 4 手行动席位的终局分差多 14 分。反向对照 `1470674407` 的两局全局动作一致，候选完成证明，基线超时。这两对记录了实战中搜索起点和节点吞吐量的波动。候选保留作实验配置，实战区间下界 36.8%，本轮停在筛选阶段。

#### 第 4 手初始计划与证明预算复核

逐局重放两个独立实战筛选。从换座局中选取第三轮第 4 手前动作完全一致、搜索从落骰前开始的局面。固定局面和原决策种子，按两局各自实际完成的 MCTS 迭代数重建初始完整计划，再由正式档精确求解末两手，比较规则终局分差和排名。重建关闭时间限制，回合内复核可用时间因此也会变化。

末手缓存实验的每条重建计划都交给两种缓存键的证明器。节点上限取该对换座局两次实际访问数的较小值，原先完成证明的记录在取最小值前加 1，给末尾检查留出空间。两边均保留已证明严格更优的计划，并用正式档精确求解末两手核对结果。该对照固定初始计划及节点上限。第 4 手超时保留计划的报告只用于独立比较初始计划的质量。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune fourth-hand-hints `
  --report Logs/compact-last-hand/live-independent.json `
  --report Logs/fourth-hand-review/live-independent.json `
  --jobs 4 --output Logs/fourth-hand-hints/matched-roots.json
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune fourth-hand-hints `
  --report Logs/bga-training/multiplayer/live-rounds-2-3.json `
  --report Logs/bga-training/strength-sweep/live.json `
  --baseline-iterations 512 --baseline-iterations 2048 --jobs 4 `
  --output Logs/fourth-hand-hints/independent-iterations.json
```

两份实战报告共 16 对，12 对到第 4 手前保持相同走法。11 对记录了不同的 MCTS 迭代数。较高迭代数在 `95560180`、`534948083` 和 `2026265434` 分别使初始计划多 1、3、4 分，其余 8 对的分差持平，11 对排名均一致。

固定迭代复核从另外两份旧实战报告提取正式档的第 4 手局面，每个种子取首个符合条件的局面，共 13 个独立种子。2048 次相对 512 次，4 个局面增加 2 至 5 分，9 个持平，平均增加 1.00 分。13 个局面的胜负一致。`668424699` 从落后 4 分变成同分判负，保留为分差增加但胜负未变的对照。

`1225584760` 的 286 次和 2068 次迭代重建出同一条计划，精确应手后的分差为 +6。在共同的 1151871 节点上限内，两种缓存都验证到 +7，两边均未完成证明。原实战的 14 分差出现在不同证明节点数下，这批控制结果无法将其归因于缓存键或所记录的 MCTS 迭代数。在 5 个缓存复核种子中，`95560180` 和 `1470674407` 的两条重建计划均只有压缩键能在共同上限内完成证明。`997570312` 的同一初始计划和节点上限也复现了压缩键的局面收益，已验证分差从 +19 提至 +22。

本轮的直接比较覆盖初始计划价值和固定节点的局面证明。固定迭代下的增分信号可重复，仍需在同局面、相同总时限下验证增加 MCTS 时间后留给证明的时间是否足够。本轮保留为诊断，正式实战独立筛选仍采用配对混合回报 95% 区间下界超过 50% 的终测门槛。

#### 第 4 手 MCTS 与证明的时间分配

候选从正式强双人档复制，仅将 `fourthHandMctsMilliseconds` 设为 `5000`。缺省和 `0` 使用原来的 2500 毫秒。第 4 手 MCTS 及回合内复核合计至多占总预算一半，证明使用到原总截止时间为止。双方均使用每手 3200 次迭代和 30 秒上限，复核、精确证明和超时回退沿用正式配置。

同局面对照复用 `1225584760`、`1470674407` 两个历史超时反例，另选固定迭代复核中初始计划增分的 4 个种子和同分的 2 个种子。每种子取报告中正式档出手的第 4 手，固定原局面和决策种子，单路运行并交替先跑的预设。记录证明前的计划、实际 MCTS 迭代数、耗时、证明节点和最终计划。用正式档精确求解末两手，分别核对初始计划和最终计划的分差及排名。样本用于诊断两个阶段的时间取舍。

```powershell
$timing = 'Logs/fourth-hand-timing'
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune fourth-hand-timing `
  --report Logs/compact-last-hand/live-independent.json `
  --report Logs/bga-training/multiplayer/live-rounds-2-3.json `
  --report Logs/bga-training/strength-sweep/live.json `
  --seed 1225584760 --seed 1470674407 --seed 26609697 --seed 1835129146 `
  --seed 416021376 --seed 668424699 --seed 1998853090 --seed 420460566 `
  --mcts-milliseconds 5000 --output "$timing/paired-positions.json"
$candidate = Join-Path $timing 'strong-2p-mcts-5s.json'
$preset = Get-Content -Raw -Encoding UTF8 assets/Resources/AI/strong-2p.json | ConvertFrom-Json
$preset | Add-Member -NotePropertyName fourthHandMctsMilliseconds -NotePropertyValue 5000 -Force
$preset | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 $candidate
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --budget live --pairs 8 --jobs 4 `
  --seed 1052710991 --preset $candidate --preset current --output "$timing/live-independent.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune diverge `
  --report "$timing/live-independent.json" --output "$timing/live-independent.divergence.html"
```

单路同局面对照中，候选在 3 个局面多跑了 684、821 和 962 次迭代，并在 8 个局面全部达到 3200 次。8 个局面的初始计划、最终计划、规则分差和排名均逐项一致。每边完整证明 6 个，超时 2 个。历史反例 `1225584760` 和 `1470674407` 在单路下两边都完成了证明，均达到 3200 次迭代。

4 路正式预算筛选使用另一批 8 个种子，16 局回放通过。每对在第 4 手前走法一致，3 对全局一致。候选和基线各负责 8 次第 4 手，平均完成 MCTS 迭代数分别为 2571 和 1500，平均证明节点数分别为 2192925 和 2453736，完整证明分别为 2 局和 3 局。`2039619285` 与 `1977353681` 的两边都超时，候选计划各多 3 分。`1426844292` 的候选超时，基线完成证明，基线多 3 分。这三对的胜负均一致。

候选 8 胜 8 负，配对均分差 +0.19，95% 区间 −0.48 至 +0.85。配对混合回报为 50.5%，95% 区间为 49.7% 至 51.4%。区间下界低于 50%，本轮停在筛选。三处有分差的局面保留作第 4 手时间分配的回归材料。

#### 第 4 手证明按 MCTS 访问数排列备选落骰

从既有的 4 份实战报告提取正式档第 4 手，同一种子只取首个局面。用原决策种子和固定 512 次迭代重建初始计划。把该计划置于规则枚举首位，比较历史落骰在原枚举和按根访问数排序时的位置。`1426844292`、`1225584760`、`95560180`、`26609697` 和 `668424699` 的历史完整计划比重建计划多 2 至 14 分，历史落骰在访问数排序中提前 11 至 29 位。`416021376` 的历史计划多 3 分，排序却从第 5 退到第 12。

候选配置仅开启 `orderFourthHandPlacements`。有可用的 MCTS 落骰根时，初始计划仍先证明，其余已访问的放骰分支按访问数降序枚举，未访问的放骰按原序跟随。非放骰动作保留原位置，后续动作和证明的规则、评分、时限均沿用正式档。离线证明从同一初始计划出发，各给 100 万节点，两边都保留预算耗尽前验证的更优计划，以便比较节点使用效果。整局换座采用正式档的超时回退行为。

```powershell
$order = 'Logs/fourth-hand-placement-order'
$sources = @(
  '--report', 'Logs/fourth-hand-timing/live-independent.json',
  '--report', 'Logs/compact-last-hand/live-independent.json',
  '--report', 'Logs/bga-training/multiplayer/live-rounds-2-3.json',
  '--report', 'Logs/bga-training/strength-sweep/live.json'
)
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune fourth-hand-hints @sources `
  --placement-iterations 512 --proof-nodes 1000000 --jobs 4 --output "$order/fixed-nodes.json"
$candidate = Join-Path $order 'strong-2p-visit-order.json'
$preset = Get-Content -Raw -Encoding UTF8 assets/Resources/AI/strong-2p.json | ConvertFrom-Json
$preset | Add-Member -NotePropertyName orderFourthHandPlacements -NotePropertyValue $true -Force
$preset | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 $candidate
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --pairs 8 --jobs 3 `
  --seed 1146315613 --iterations 128 --milliseconds 6000 --preset $candidate --preset current `
  --output "$order/fixed-independent.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune diverge `
  --report "$order/fixed-independent.json" --output "$order/fixed-independent.divergence.html"
```

最初的试跑仅在 MCTS 首选落骰时读取访问数，遗漏了首选兑换但仍有落骰候选的根。修正后改按根局面判定，并重新运行固定节点对照和独立换座。修正前的短预算试跑另存为 `fixed-pilot-place-only.json`。

29 个不同种子的固定节点对照中，两边都完成证明的 7 个局面具有相同分差及排名。候选在其中 4 个局面少用节点，1 个持平，2 个多用节点。全样本中，候选在预算耗尽前多验证分差 4 处、少验证 3 处、持平 22 处，平均变化 +0.10 分，胜负均一致。`668424699` 由 +5 提至 +9。反例 `1225584760` 的历史落骰从第 26 提前至第 10，两边仍超时，候选只保留了 +6，基线已验证到 +7。

短预算独立换座使用每手 128 次迭代、6 秒上限，16 局回放通过。8 对整局走法均一致，双方分别完成 2 次第 4 手证明、超时 6 次。候选 8 胜 8 负，配对均分差为 0，配对混合回报及 95% 区间均为 50.0%。

访问数排序对完成证明的局面有升有降，短预算对打也未出现计划收益。本轮停在短预算筛选。进入 48 对正式终测仍要求独立实战筛选的配对混合回报 95% 区间下界超过 50%。

## 调优与诊断

以下命令在仓库根目录运行。合并脚本支持强档双人。弱档或多人档可单独调用 `autotune run --mode weak|strong --players 2|multi --no-apply`。

```powershell
$aiProject = 'tools/WhiteCastle.Ai/WhiteCastle.Ai.csproj'
$cycle = '.\tools\WhiteCastle.Ai\autotune-cycle.ps1'
```

调优报告位于 `Logs/ai-tuning/strong-2p/`。粗筛、排序和预筛分别用 8、24、64 次迭代，终测使用预设实战预算。应用要求至少 48 对，配对混合回报区间下界超过 50%。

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

默认擂台为 8 对、每手最多 320 次固定迭代。每对包含原座和换座两局，`-Pairs 96` 共运行 192 局，`-Milliseconds 5000` 是单次搜索预算。擂台约每 30 秒报告已完成的局数，并在每对结束时报告配对进度；全部结束后写入结果 JSON。每次运行一个固定种子周期，下一轮由使用者显式启动。运行清单位于 `Logs/ai-diagnostics/autotune-cycle-*.json`，记录基线快照、调优报告、`Group`、`TuningSeed`、`ArenaSeed`、候选名单、人工候选路径、擂台报告、分歧报告和应用结果。候选列表也显示选中的组。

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

### 人工分歧诊断与特征验证

#### 抓取 BGA 竞技场复盘

```powershell
python tools/fetch_bga_replays.py
```

省略 `--username` 时交互输入用户名，密码输入时不回显。批处理可从环境变量 `BGA_USERNAME` 和 `BGA_PASSWORD` 读取凭据。会话仅在本次运行中保存在内存。

抓取账号见 [BGA 复盘工具登录资料](../tools/bga-replay-login.md)。

默认从给定玩家的姬路城历史抓取最多 30 局。可通过一个或多个 `--stats-url` 更换玩家列表，`--limit 0` 取消扫描总量上限，`--per-source-limit` 限制每份历史的桌数，`--list-only` 只列桌号和复盘链接。工具按 BGA 的竞技场计分字段筛选，只取两名真人正常打完的对局，跳过认输，并按桌号去重。共同对局计入双方的来源额度，复盘只抓取一次。 [默认对局列表](https://boardgamearena.com/gamestats?player=98231251&game_id=2242)

```powershell
python tools/fetch_bga_replays.py --stats-url 'https://boardgamearena.com/gamestats?player=98231251&game_id=2242' --limit 10
```

默认输出位于 `Logs/bga-replays/`。`index.json` 记录来源、桌号、官方复盘链接、对局元数据及下载结果。每局对应一个以桌号命名的 JSON，保留 BGA 的事件顺序和事件参数。可以直接用官方链接看棋盘回放。本地 JSON 是 BGA 原始事件记录，尚未转换为本项目的规则命令或逐步局面快照。尚未生成的复盘会请求 BGA 准备归档。重跑时复用已下载的复盘，`--refresh` 会重新下载。单桌失败会记入索引并继续抓取。用 `--append` 把新来源加到现有下载索引，并保留旧桌。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- inventory-bga
```

清点命令用与训练相同的规则提取放骰，输出 `Logs/bga-training/inventory.json`。清单包含所有历史来源的玩家，也可重复使用 `--player` 加入其他玩家。每桌记录双方玩家、各目标玩家的可提取手数和跳过原因。总体桌数按桌号去重，逐玩家小计可以包含同一桌。`--index` 可指定索引文件，`--output` 可指定清单文件。

#### 用复盘训练放骰排序

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- train-bga
```

训练器读取 `Logs/bga-replays/index.json`，按事件还原每次落骰前的 BGA 合法候选、钱币和灯笼，剔除撤销的走法及未打完整的对局。默认学习来源网址指定玩家的已确认落骰，可用 `--player` 显式指定一个或多个玩家。留出集按整桌切分，`--seed` 控制切分。用 `--index` 和 `--output` 可更换输入和输出目录。

输出 `Logs/bga-training/strong-2p-bga.json` 和 `report.json`。候选预设只给强双人 MCTS 的根节点放骰扩展排序加上有界模型分。测试报告记录留出集命中率、对数损失，以及训练和留出局面的候选分数。完整行动链、模拟回报和终局求解沿用现有搜索。

复盘人员可以从报告中挑选标记为 `training` 的局面。标注文件是 JSON 数组，每条记录使用报告的桌号、事件 UID，以及两个合法候选的骰子 ID 和落点 ID。 `Result` 可填 `a`、`b`、`tie` 或 `uncertain`。成对偏好替换该手的实战走法标签，`uncertain` 跳过该手。用同一个索引、玩家筛选和种子运行 `train-bga --labels 路径`，留出桌的标注会被拒绝。

```json
[
  {
    "Table": "桌号",
    "Uid": "事件 UID",
    "DieA": 1,
    "SpaceA": "action-space-main-board-well",
    "DieB": 2,
    "SpaceB": "action-space-main-board-steward-1",
    "Result": "a"
  }
]
```

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --preset current --preset Logs/bga-training/strong-2p-bga.json --pairs 48 --iterations 64 --milliseconds 0 --seed 129173017 --jobs 6
```

首批复盘用 22 桌 198 手训练，剩余 7 桌 63 手的前三命中率为 34.1%。64 次固定迭代对打中候选胜 57/96 局，平均分差为 +0.72，配对区间为 −1.07 至 +2.50。现有强双人预设继续作为正式配置。按实战预算验证时，可用 `preset-match --budget live --promotion-report` 生成应用报告，并沿用现有应用门槛。

用同一模型系数和强双人基线比较先验强度 `0`、`0.375`、`0.75`。初筛种子为 `51300181`，三组两两比较共用 24 对，每手 64 次迭代，最多并行跑 6 对。强度 `0.375` 对基线胜 22/48 局，均分差 −0.29。强度 `0.75` 对基线和 `0.375` 均胜 27/48 局，均分差分别为 +1.17 和 +1.96。初筛报告位于 `Logs/bga-training/strength-sweep/screen.json`。

强度 `0.75` 用独立种子 `91083271` 并行跑 8 对实战预算对局，每手上限为 3200 次迭代和 30 秒。候选胜 9/16 局，均分差 +0.50，配对分差区间为 −1.00 至 +2.00。候选与基线的平均计划耗时分别为 19.36 秒和 18.57 秒，平均迭代分别为 2750 和 2734 次。这轮试跑尚未确认实战收益，强度 `0.75` 保留为实验候选。实战报告位于 `Logs/bga-training/strength-sweep/live.json`。

#### 多玩家放骰排序对照

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- train-bga --split docs/bga-multiplayer-split.json
```

`--split` 从冻结清单读取玩家和桌号。`--baseline` 指向包含首版 `strong-2p-bga.json` 和 `report.json` 的目录，默认为 `Logs/bga-training`。输出默认写入 `Logs/bga-training/multiplayer`。工具会追踪原模型的训练桌，并验证留出玩家未出现在训练或整桌留出的任一席位。若用 `--labels` 加入人工偏好，标注只接受冻结训练桌的局面。

多玩家模型用 58 桌、522 手实际落骰训练，沿用 13 项特征和正则化参数 `0.04`。候选从当前正式强双人预设生成，根节点先验强度沿用 `0.75`。离线比较直接用两套模型的放骰分数计算对数损失和命中率。 [冻结桌号](bga-multiplayer-split.json)

| 留出集 | 桌数 / 手数 | 对数损失（单玩家 → 多玩家） | 前三命中率（单玩家 → 多玩家） |
| --- | ---: | ---: | ---: |
| 整桌 | 19 / 171 | 2.9610 → 2.9404 | 32.88% → 39.22% |
| 整位玩家 `100745631` | 16 / 144 | 2.9348 → 2.9142 | 31.25% → 31.83% |

`report.json` 的 `Comparison` 记录两套模型在两个留出集上的指标。整位玩家留出来自同一人的 16 桌，首位命中率由 18.06% 降至 16.32%。

#### BGA 落骰盲评

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- review-bga
```

打开 `Logs/bga-training/multiplayer/preference-review.html`。首批 24 题来自 24 张冻结训练桌，四位训练玩家每轮各两题。每题比较实际选择和得分更高的模型首选，优先抽取分歧大的局面。页面将两种来源均匀分配到 A、B，并打乱题序。通过 BGA 链接定位到指定落骰前，可结合棋盘和下一步行动空间判断。

页面允许选 A、B、相当或不确定，并导出已作答局面的 JSON。留空的局面继续采用实际落骰，不确定的局面从训练样本排除。收到人工标注后，用同一冻结清单复训，并与当前多玩家模型对照两个留出集。输出写到独立目录，便于配对比较。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- train-bga --split docs/bga-multiplayer-split.json --labels <导出的JSON路径> --output Logs/bga-training/multiplayer-reviewed
```

#### 高手实战选择的成对训练对照

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- review-bga --observed
dotnet run --project tools/WhiteCastle.Ai -c Release -- train-bga --split docs/bga-multiplayer-split.json --labels Logs/bga-training/multiplayer/observed-preferences.json --output Logs/bga-training/multiplayer-observed
```

`--observed` 用 BGA 复盘中已确认的实际落骰为同一批 24 对生成偏好。训练仍用同样的 58 桌、522 手，只有这 24 手改为在实际走法与模型首选之间训练，其余 498 手继续使用全部合法落骰。模型特征、正则化、先验强度和留出局面均沿用首版多玩家对照。

| 留出集 | 对数损失（原模型 → 成对训练） | 首位命中率 | 前三命中率 |
| --- | ---: | ---: | ---: |
| 整桌，171 手 | 2.9404 → 2.9505 | 18.91% → 20.08% | 39.22% → 40.93% |
| 整位玩家，144 手 | 2.9142 → 2.9234 | 16.32% → 15.63% | 31.83% → 34.95% |

两个留出集的前三命中率均提高，对数损失也均上升。此轮记录的是改用成对训练的效果，依据仍是同一批实战落骰。成对候选保留作离线对照。

#### 成对训练模型换座对照

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --pairs 8 --jobs 4 --seed 1694911253 --iterations 512 --milliseconds 0 --preset Logs/bga-training/multiplayer-observed/strong-2p-bga.json --preset Logs/bga-training/multiplayer/strong-2p-bga.json --output Logs/bga-training/multiplayer-observed/fixed-head-to-head.json
```

成对训练模型和原多玩家模型用八个新种子换座对打。每手固定 512 次迭代，两套预设使用相同的搜索配置和 `0.75` 的先验强度，唯一差异是训练得到的 13 项系数。

成对模型 5 胜 11 负，配对平均分差 −5.06，95% 区间为 −12.69 至 +2.57。配对混合回报为 35.4%，95% 区间为 17.4% 至 53.4%。三对换座局两局皆负，配对分差分别为 −16.50、−20.00 和 −17.50，是负分差的主要来源。两个留出集上的前三命中率提升在这批固定预算对局里没有转化为整局优势，成对候选停在固定预算筛选阶段。

| 预设 | 平均每次计划耗时 | 平均完成迭代数 |
| --- | ---: | ---: |
| 成对训练模型 | 1.86 秒 | 443.4 |
| 原多玩家模型 | 1.88 秒 | 452.9 |

已回放核验 16 局，报告位于 `Logs/bga-training/multiplayer-observed/fixed-head-to-head.json`。

#### 成对训练模型首次分歧复核

```powershell
$observed = 'Logs/bga-training/multiplayer-observed'
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune diverge --report "$observed/fixed-head-to-head.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune root-compare --report "$observed/fixed-head-to-head.json" --first-divergence --iterations 512 --jobs 4 --output "$observed/first-divergences.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-compare --report "$observed/first-divergences.json" --iterations 512 --jobs 3 --output "$observed/first-divergences-chain.json"
```

`--first-divergence` 从每对换座局提取首次动作分歧所在的落骰根。两局全程走法一致时，取第一个可比较的落骰根。两边均启用先验时，报告中的 `Baseline` 对应对打报告的 B，`Prior` 对应 A。这里 B 是原多玩家模型，A 是成对训练模型。两套计划复跑后，续跑统一由关闭先验的正式配置接手。

固定搜索种子及 512 次迭代复现了 7 对的首次分歧和 1 对的一致走法。8 个局面中有 7 处扩展顺序变化、4 处落骰变化和 3 处同落骰的后续行动变化。两套模型在同局面使用的合法根候选和原启发式分完全一致。

| 种子 | 轮 / 手 / 席 | 首次分歧（原多玩家 → 成对训练） | 对打配对分差 | 64 次迭代续跑平均分差 |
| --- | --- | --- | ---: | ---: |
| `1160358442` | 1 / 4 / 1 | 白 3 落城外（园丁 / 家臣）→ 红 4 落红色领地 | −16.50 | −4.00 |
| `165790083` | 1 / 3 / 1 | 同落骰，先选卡牌第 3 行 → 先选第 1 行 | −20.00 | +8.00 |
| `1354402018` | 1 / 1 / 1 | 同落骰，选择园丁位置 `1` 并结算奖励 → 选择位置 `5` | −17.50 | −6.00 |
| `489131275` | 2 / 5 / 2 | 同落骰，园丁位置 `4` → 位置 `1`，后续行动也不同 | +7.50 | 0.00 |
| `1283046785` | 1 / 1 / 1 | 完整计划一致 | 0.00 | — |

`1160358442` 中，城外落点的先验加分从 0.1311 降到 0.0590，扩展序号从 12 变为 13，访问从 45 降到 40。领地落点的扩展序号保持 35，访问从 38 增到 41，成为成对模型选招。另两处负例和净胜对照的落骰扩展序号保持一致，访问数分别从 203、65、122 变为 209、67、127。完整计划和逐候选统计保存在 `first-divergences.json`。

三处同落骰分歧均始于 MCTS 生成计划。另取 8 个续跑种子、每手 512 次迭代后，`165790083` 平均 −26.50 分，8 次中有 7 次下降。`1354402018` 平均 +0.75 分，`489131275` 平均 +13.50 分且 8 次均改善。两档续跑同时更换了预算和种子，可复用这些局面检验后续改动。三处负例的首次分歧分别是落骰、卡牌行顺序和园丁位置，当前样本没有支持同一项改动的重复证据。成对候选结束筛选。

交接文档记录了回归材料和新会话入口。 [后续步骤](AI-HANDOFF.md#后续步骤) · [新会话提示词](AI-HANDOFF.md#新会话提示词)

#### 成对训练分歧跨报告回归

从原有 8 对固定预算对局各取一个落骰根，核验回放，再保持局面和搜索种子固定，复跑每手 64、512、3200 次迭代。512 次用于核对原始计划，其他两档用于检查同一分歧在预算变化后是否仍出现。对原来 512 次迭代下改变落骰的全部 4 个局面，分别执行两条完整计划，再由关闭先验的正式强双人档接手双方，每手固定 512 次迭代。每个局面沿用同落骰复核中的 8 个成对续跑种子，按原行动席位计算成对模型相对原多玩家模型的终局分差变化。

```powershell
$observed = 'Logs/bga-training/multiplayer-observed'
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune root-compare --report "$observed/fixed-head-to-head.json" --first-divergence --jobs 2 --output "$observed/first-divergences-budget-check.json"
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-compare --report "$observed/first-divergences.json" --placement-differences --iterations 512 --jobs 4 --output "$observed/first-divergences-placement.json"
```

按对局种子、动作序号和回放侧关联根节点与续跑报告。交叉核对使用 `Logs/bga-training/multiplayer/placement-continuations.json`、`Logs/bga-training/multiplayer/placement-continuations-independent.json` 和 `Logs/bga-training/strength-sweep/chain-comparison.json`。这些历史报告也用相同的 8 个续跑种子和每手 512 次迭代，根计划来自 3200 次迭代，并比较多玩家或首版先验与正式档。

| 根搜索迭代 | 扩展顺序不同 | 最终落骰不同 | 完整计划不同 |
| ---: | ---: | ---: | ---: |
| 64 | 4 | 0 | 0 |
| 512 | 7 | 4 | 7 |
| 3200 | 7 | 3 | 4 |

16 局回放通过。512 次迭代下的完整计划、根候选、启发式分、扩展顺序、访问数和平均回报都与旧复核一致。两模型在每档使用的合法根候选与原启发式分逐项相同。3200 次迭代时，4 处分歧都使用了不同于 512 次迭代的动作组合。`165790083` 和 `489131275` 各自回到两模型走法一致，`1160358442` 从改落骰变为同落骰后的卡牌行换序，`1354402018` 从改园丁位置变为改落骰而选同一园丁位置。`1283046785` 在三档都保持两模型一致。

从历史报告反查，在 3200 次迭代时改变落骰的 13 个多玩家局面中，512 次时只有 5 个仍有落骰分歧。只有 `386681210` 的动作序号 81 保留两边原来的落骰，后续行动仍发生变化。此结果与成对模型样本一起表明，分歧的具体动作对搜索预算敏感。

四处改落骰的分歧均始于 MCTS。新续跑的两条计划均合法结算，4 个局面的平均分差变化各有 2 个为正、2 个为负。旧续跑同时用了更低预算和另一组种子，两档之间分差换号的 `1310870144` 和 `1160358442` 可作为回归对照。

| 对局种子 / 动作序号 | 原多玩家 → 成对模型 | 旧续跑均分差（64 次 / 3 种子） | 新续跑均分差（512 次 / 8 种子） | 新续跑增 / 平 / 减 |
| --- | --- | ---: | ---: | --- |
| `1310870144` / 4 | `place:6:1` → `place:4:3` | +3.33 | −9.38 | 1 / 1 / 6 |
| `1160358442` / 15 | `place:7:5` → `place:2:8` | −4.00 | +11.00 | 7 / 0 / 1 |
| `1032360615` / 49 | `place:12:6` → `place:11:6` | 0.00 | +7.50 | 6 / 1 / 1 |
| `222313441` / 17 | `place:6:5` → `place:8:7` | −3.00 | −5.13 | 1 / 0 / 7 |

同落骰回归中，`165790083` 的两条完整计划从卡牌行换序处分歧，512 次续跑平均 −26.50 分。首版先验的 `709609664` 动作序号 29 也先在卡牌行换序处分歧，执行后结算至同一局面，8 次续跑全持平。园丁换位在 `1354402018`、`489131275` 的续跑中分别为 +0.75、+13.50 分，首版先验的 `709609664` 动作序号 103 则为 −1.63 分。续跑衡量两条完整计划的效果，包括分歧之后各自的动作。

`222313441` 和试跑的 `1158227424` 动作序号 9 的最终计划都有白 6 落城外改为较小白骰落水井，续跑分别为 −5.13 和 +4.00 分。`222313441` 中，原多玩家模型的 MCTS 也选水井，资源复核将其改到城外。该局面在 3200 次迭代时两套最终计划都落城外。独立筛选的 `1314375016` 动作序号 24 则从水井改为城外，续跑为 −5.25 分。这些局面可同时复核资源积累和部署两边的取舍。

跨种子复核确认了同局面计划对迭代预算的敏感性，卡牌行、园丁位置和水井取舍的证据仍分散。本轮停在离线回归。复核确认 24 条 BGA 成对标签都来自冻结训练桌上的高手实战选择，原报告的训练、整桌留出和整位玩家留出与冻结清单一致。实战筛选以正式强双人档为基线，独立批次的配对混合回报 95% 区间下界超过 50% 才进入 48 对新种子的正式终测。 [冻结桌号](bga-multiplayer-split.json)

#### 多玩家先验实战预算试跑

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --budget live --pairs 4 --jobs 4 --seed 1373268094 --preset Logs/bga-training/multiplayer/strong-2p-bga.json --preset current --output Logs/bga-training/multiplayer/live-pilot.json
```

试跑在四个独立种子各换座一次，两个预设均使用每手 3200 次迭代和 30 秒的上限。两者的预设差异是候选启用了强度 `0.75` 的多玩家放骰先验。试跑沿用自动调优筛选条件，候选的配对混合回报区间下界超过 50% 时进入至少 48 对的独立终测。

候选胜 5 局、负 3 局，配对平均分差 +1.00，95% 区间为 −1.65 至 +3.65。四个种子的配对分差分别为 +5、−1、0、0。配对混合回报为 56.0%，95% 区间为 42.1%–69.9%，本轮停在试跑阶段。

| 预设 | 平均每次计划耗时 | 平均完成迭代数 |
| --- | ---: | ---: |
| 多玩家候选 | 11.77 秒 | 2745.1 |
| 正式强双人档 | 12.02 秒 | 2787.9 |

耗时来自同一台 Windows 主机的 4 路并行试跑。逐局动作、得分和搜索统计见本地 `Logs/bga-training/multiplayer/live-pilot.json`。

#### 多玩家先验落骰分歧复核

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune root-compare --report Logs/bga-training/multiplayer/live-pilot.json --positions 32 --jobs 4 --output Logs/bga-training/multiplayer/root-comparison.json
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-compare --report Logs/bga-training/multiplayer/root-comparison.json --placement-differences --jobs 4 --output Logs/bga-training/multiplayer/placement-continuations.json
```

从四对试跑中取 32 个落骰前局面，用相同局面和搜索种子比较两套预设。样本包括 2 处首次落骰分歧、1 处相同落骰后的首次行动分歧、10 处共同计划和 19 处分歧后的局面。

| 每手固定迭代 | 扩展顺序变化 | 落骰变化 | 完整计划变化 |
| --- | ---: | ---: | ---: |
| 64 | 32 | 3 | 7 |
| 512 | 32 | 8 | 10 |
| 3200 | 32 | 5 | 9 |

3200 次迭代复现了三处实战首次分歧的完整计划。种子 `429722180` 首手从白 2 落一层房间 2 改为红 4 落一层房间 1，种子 `1158227424` 首手从黑 6 落一层房间 1 改为二层房间 1。种子 `386681210` 的首次分歧是相同落骰后的家臣选择，三次配对续跑分差均持平。种子 `45118664` 的原始换座两局全程行动一致。

五处落骰变化都始于 MCTS。把每处的两套完整计划各执行一次，再由基线替双方每手搜索 512 次，用另外 8 个相同种子分别续跑至终局。四处平均分差改善，一处下降，五个局面等权平均 +6.35 分。

| 对局种子 | 轮次 / 放骰序号 | 候选相对基线的平均终局分差 | 8 次续跑的分差变化范围 |
| --- | ---: | ---: | ---: |
| `429722180` | 1 / 1 | +4.63 | −22 至 +25 |
| `1158227424` | 1 / 1 | +13.13 | +7 至 +21 |
| `1158227424` | 1 / 2 | +4.00 | −10 至 +11 |
| `1158227424` | 3 / 3 | −0.50 | −1 至 0 |
| `386681210` | 2 / 6 | +10.50 | −2 至 +14 |

五处来自三个试跑种子，续跑统一使用基线接手，所得分差衡量的是从单个局面换一条计划后的结果。`1158227424` 的首手在八次续跑都改善，该种子的实战换座平均分差为 −1。结果保留作离线回归材料。

#### 多玩家先验独立实战筛选

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --budget live --pairs 8 --jobs 4 --seed 1857706093 --preset Logs/bga-training/multiplayer/strong-2p-bga.json --preset current --output Logs/bga-training/multiplayer/live-independent.json
```

筛选使用八个新种子，每个种子换座一次，沿用试跑的两套预设、实战预算和并发数。终测筛选条件是这批对局单独计算的配对混合回报区间下界超过 50%。

候选 8 胜 8 负，配对平均分差 +2.94，95% 区间为 −1.87 至 +7.74。配对混合回报为 52.7%，95% 区间为 38.9% 至 66.6%，这一轮停在筛选阶段。正式强双人档继续使用现行配置。

| 预设 | 平均每次计划耗时 | 平均完成迭代数 |
| --- | ---: | ---: |
| 多玩家候选 | 12.65 秒 | 2727.3 |
| 正式强双人档 | 12.54 秒 | 2692.6 |

试跑与独立筛选合计 12 对、24 局，候选 13 胜 11 负，配对平均分差 +2.29，95% 区间为 −0.98 至 +5.57。合计仅用于汇总两轮表现，筛选判定取独立批次。

#### 独立局面的落骰复核

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune root-compare --report Logs/bga-training/multiplayer/live-independent.json --positions 32 --jobs 4 --output Logs/bga-training/multiplayer/root-comparison-independent.json
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-compare --report Logs/bga-training/multiplayer/root-comparison-independent.json --placement-differences --jobs 4 --output Logs/bga-training/multiplayer/placement-continuations-independent.json
```

在未参与上一轮局面复核的八个对局种子上，沿用相同的局面抽取规则和固定迭代预算。对 3200 次迭代时改变落骰的全部局面，再用第一轮复核的八个续跑种子、每手 512 次迭代成对续跑。按首轮和后两轮分别查看分差变化，以检验首轮收益是否能在新局面复现。

抽取的 32 个局面包含 5 处首次落骰分歧、3 处首次后续行动分歧、10 处共同计划和 14 处分歧后的局面。3200 次迭代复现了八对实战局的首次完整计划分歧，样本中共改变 8 处落骰和 13 条完整计划。64 和 512 次迭代下分别改变 9 处和 4 处落骰。

| 落骰变化所在轮次 | 原试跑局面数 | 原试跑续跑平均分差 | 独立局面数 | 独立续跑平均分差 | 独立局面改善 / 下降 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 第一轮 | 3 | +7.25 | 4 | −0.84 | 2 / 2 |
| 第二、三轮 | 2 | +5.00 | 4 | +8.63 | 4 / 0 |
| 合计 | 5 | +6.35 | 8 | +3.89 | 6 / 2 |

独立样本中第一轮的四处落骰变化在第 2 至第 4 手，抽到的 7 个首手局面均保留原落骰。原试跑中的两处首手续跑改善因此缺少同类独立样本。三个实战配对分差为负的种子都先在第一轮落骰处分歧，按种子 `70512283`、`1314375016`、`1870288005` 排列，首次不同计划的续跑均分分别为 +7.25、−5.25、−6.25。

第二、三轮在两个样本中的平均分差均为正，可作为后续按轮次做消融的依据。独立的 8 处落骰变化来自 6 个实战种子，续跑统一由基线接手，整局实战是否受益仍取决于独立换座结果。

#### 多玩家先验按轮次消融

强双人候选可在 `placementPolicy.startRound` 指定开始应用根节点先验的轮次。缺省、`0` 与 `1` 都从第一轮启用。该实验从多玩家候选复制预设，只将 `startRound` 设为 `2`，沿用原模型系数及强度 `0.75`。

```powershell
$multi = 'Logs/bga-training/multiplayer'
$full = Join-Path $multi 'strong-2p-bga.json'
$later = Join-Path $multi 'strong-2p-bga-rounds-2-3.json'
$preset = Get-Content -Raw -Encoding UTF8 $full | ConvertFrom-Json
$preset.placementPolicy | Add-Member -NotePropertyName startRound -NotePropertyValue 2 -Force
$preset | ConvertTo-Json -Depth 32 | Set-Content -Encoding UTF8 $later
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --pairs 8 --jobs 4 --seed 1262816187 --iterations 512 --milliseconds 0 --preset $later --preset $full --preset current --output (Join-Path $multi 'round-ablation.json')
```

正式基线、全程先验及第二、三轮先验两两对打，每组共用八个新种子并逐个换座。每手使用 512 次固定迭代，便于在相同搜索量下比较。这一预算与实战档有所不同。

| 比较（由左侧预设计分） | 胜负 | 配对均分差与 95% 区间 | 配对混合回报与 95% 区间 |
| --- | ---: | ---: | ---: |
| 第二、三轮先验对全程先验 | 8 胜 8 负 | +0.31 [−3.76, +4.39] | 50.6% [36.6%, 64.6%] |
| 第二、三轮先验对正式基线 | 7 胜 9 负 | +0.81 [−5.26, +6.88] | 50.5% [32.6%, 68.4%] |
| 全程先验对正式基线 | 9 胜 7 负 | +0.44 [−3.92, +4.80] | 54.9% [39.8%, 69.9%] |

第二、三轮先验与正式基线的八对换座局均复现了相同的第一轮行动。关闭首轮先验对全程先验的直接比较接近持平，对正式基线的配对混合回报点估计低于全程先验。三组区间均跨过 50%，按轮次启用的配置保留作实验候选。已回放核验 48 局，报告位于 `Logs/bga-training/multiplayer/round-ablation.json`。

#### 后两轮先验实战预算筛选

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune arena --players 2 --budget live --pairs 8 --jobs 4 --seed 1603746971 --preset Logs/bga-training/multiplayer/strong-2p-bga-rounds-2-3.json --preset current --output Logs/bga-training/multiplayer/live-rounds-2-3.json
```

复用按轮次消融的后两轮候选与正式基线，分别使用每手 3200 次迭代和 30 秒的上限。八个新种子各打两局并交换席位，本批次的配对混合回报区间下界超过 50% 才进入终测。

后两轮候选 7 胜 9 负，配对平均分差 −1.31，95% 区间为 −5.02 至 +2.40。配对混合回报为 44.8%，95% 区间为 32.4% 至 57.1%。本轮停在筛选阶段，后两轮候选保留作实验配置。

| 预设 | 平均每次计划耗时 | 平均完成迭代数 |
| --- | ---: | ---: |
| 后两轮候选 | 14.28 秒 | 2745.4 |
| 正式强双人档 | 14.16 秒 | 2784.8 |

#### 放骰根节点对照

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune root-compare --report Logs/bga-training/strength-sweep/live.json --positions 32 --jobs 6 --output Logs/bga-training/strength-sweep/root-comparison.json
```

工具从换座记录中提取同局面下的共同计划、落骰与后续行动分歧，以及分歧后的局面。固定搜索种子后，分别以 64、512、3200 次迭代复跑两套预设。报告保存起始快照、各候选的原启发式分、先验加分、扩展顺序、访问数和平均模拟回报，以及 MCTS 原选招和复核后的完整计划。末段直接进入精确求解的局面不参与抽样。等迭代复跑无时间上限，实战档按时间启动的精确复核不在本诊断范围内。

3200 次迭代下的不同计划用规则分别执行，随后每次采用相同的续跑种子，由基线替双方每手搜索 64 次，比较起始席位的终局分差。这项指标受续跑预算限制。报告中的墙钟耗时也受并行任务影响。

实战试跑抽出的 32 个局面包括 5 个落骰分歧、3 个后续行动分歧、10 个共同计划和 14 个分歧后的局面。64、512、3200 次迭代下，先验分别改变 7、7、3 个最终落骰。三个预算下 32 个局面的根扩展顺序均有变化。3200 次下完整计划共变化 10 个，其中三个改变落骰的局面在各自三次续跑中的平均终局分差变化为 −3.67、−2.33 和 +0.67 分。当前结果支持继续观察低预算表现。正式档仍使用现行配置，暂缓扩大实战对打与复盘训练。

#### 同落骰行动链对照

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-compare --report Logs/bga-training/strength-sweep/root-comparison.json --jobs 6 --output Logs/bga-training/strength-sweep/chain-comparison.json
```

工具筛出 3200 次迭代时落骰相同而完整计划不同的局面，按原搜索种子复跑并逐条核对计划。报告记录共同动作前缀、首次分歧，以及 MCTS 生成、兑换后移、回合复核各阶段的计划。两边都能精确求解时直接比较终局分。第三轮第 4 手的精确求解上限为 100 万节点和 20 秒。未能精确求解的局面各用 8 个相同种子，由基线替双方每手搜索 512 次并续跑至终局。

加上 `--placement-differences` 可用同一流程复核改变落骰的局面。报告的 `Placement` 为基线落骰，`PriorPlacement` 为候选落骰。

此轮 7 个局面的首次分歧均来自 MCTS 的后续动作。7 个局面均采用成对续跑。先验相对基线的平均终局分差在 3 个局面下降、3 个持平、1 个上升。三处下降分别是白底奖励 −5.13、园丁选择 −1.63 和主行动选择 −6.00 分。园丁局面在每手 64 次迭代的三次续跑里平均增加 11 分，提高续跑预算并换用 8 个种子后转为下降。当前样本尚未定位到同一种反复漏选的行动链。

#### 离线双路线复核

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-review --report Logs/bga-training/strength-sweep/root-comparison.json --jobs 6 --output Logs/bga-training/strength-sweep/chain-review.json
```

工具重建 3200 次迭代的搜索树，记录原始 MCTS 计划沿线各动作的访问数和平均回报。从原选和备选各至少访问 8 次的落骰后分支中，按备选在两条边间的访问占比排序。按顺序试走到确认，选首条保持落骰且结算局面不同的路线。用 4 次成对短续跑决定是否替换，再用 8 个固定种子、每手 512 次迭代评估终局分差。两阶段采用同一落骰，报告保留被拒绝的备选及其终局结果。

原有 7 例中找到 6 条可复核路线，短续跑接受了两条。白底奖励和园丁路线的平均终局分差分别增加 5.13 和 1.63 分。主行动例的武士分支已访问 25 次，单条备选名额被另一条相对访问量更高的分支占用。独立种子 `163446889` 的 6 对换座局中，先验与现行配置各胜 6 局；这些对局用于提取局面。从中抽取 20 个放骰前局面，3200 次迭代下仅出现 1 处同落骰计划分歧。原型比较两条路线的短续跑得分相同，保留原计划。备选在 8 次终局续跑中平均多 1.13 分，单次分差变化介于 −4 和 +4 分。复核暂作为离线工具，独立样本还不足以支持接入实战或启动 48 对终测。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-review --report Logs/bga-training/strength-sweep/root-comparison.json --alternatives 2 --jobs 4 --output Logs/bga-training/strength-sweep/chain-review-width-known.json
```

`--alternatives 2` 在同一次运行中比较一个和两个备选名额。相同落骰且结算局面重复的路线共用一个名额，短续跑评分相同时保留先比较的路线。两种名额设置共用原计划的终局续跑结果。`--include-agreements` 也复核基线与先验计划完全一致的局面。

原有 7 例中，两个备选名额把平均终局分差收益从 +0.96 提高到 +1.82。新增的替换找回了访问 25 次的武士路线，8 次续跑都多 6 分。独立样本来自种子 `1072741187` 的 8 对换座对局。抽取的 16 个局面里有 15 个保持相同落骰，其中 13 个原计划一致。两个名额设置都只替换了同一条路线，终局分差收益均为 0。该并行试验中，平均离线复核耗时从 36.65 毫秒增加到 60.97 毫秒。结果记录在 `chain-review-width-known.json` 和 `chain-review-width-holdout.json`，双名额复核继续作为离线诊断。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-recheck --report Logs/bga-training/strength-sweep/chain-review-width-holdout.json --jobs 4 --output Logs/bga-training/strength-sweep/chain-recheck-holdout.json
```

`chain-recheck` 复用双路线复核的候选和终局分差。搜索复核用 4 个独立于终局续跑的种子，让基线每手以 64 次迭代完整走完接下来的两手放骰和途中轮末结算，再用现有局面估值比较。评分持平时优先保留原计划，其次保留先比较的备选。

原有 7 个局面中，搜索复核平均终局分差收益为 +1.13 分，贪心复核为 +1.82 分。独立的 15 个局面中，搜索复核替换 4 次，1 例改善、2 例下降，其余分差持平，全组平均分差收益为 −0.43 分。贪心复核只替换 1 次，分差持平。搜索复核在有备选的 8 个独立局面平均耗时 9.55 秒，该耗时取自并行离线运行。搜索复核保留为离线诊断。旧样本结果位于 `chain-recheck-known.json`。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-recheck --report Logs/bga-training/strength-sweep/chain-review-width-holdout.json --terminal --jobs 4 --output Logs/bga-training/strength-sweep/chain-recheck-terminal-holdout.json
```

`--terminal` 从同一个两手观察点续跑至终局，沿用每手 64 次迭代和相同的 4 个种子，按规则分差选择路线。三种复核共用候选，并用先前每手 512 次迭代、8 个独立种子得到的终局分差评估所选路线。

旧样本的 7 个局面中，终局复核替换 3 次，全组平均收益 +2.23 分。独立样本的 15 个局面中，终局复核替换 5 次，其中 3 例改善、1 例下降、1 例持平。全组平均收益 +1.16 分，同组贪心和两手搜索复核分别为 0 和 −0.43 分。在有备选的 8 个独立局面中，延长至终局平均增加 38.76 秒，包含两手搜索的平均用时为 49.41 秒。耗时取自同一批并行离线运行，终局模式用于离线诊断。旧样本结果位于 `chain-recheck-terminal-known.json`。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune chain-recheck --report Logs/bga-training/strength-sweep/chain-review-width-holdout.json --terminal-iterations 16 --jobs 2 --output Logs/bga-training/strength-sweep/chain-recheck-terminal-16-holdout.json
```

`--terminal-iterations` 指定终局复核的每手迭代数。预算低于 64 时，从各条路线结算后的局面以该预算续跑全局。`0` 次使用现有启发式选招，两组均沿用强双人档的精确残局处理。两手搜索对照仍使用每手 64 次迭代。

| 终局复核每手迭代 | 旧样本 7 例平均分差收益 | 独立样本 15 例平均分差收益 | 独立样本有备选的 8 例平均终局续跑耗时 |
| ---: | ---: | ---: | ---: |
| 0 | +0.48 | −0.38 | 9.02 秒 |
| 16 | −0.36 | −1.05 | 19.79 秒 |

两档共用上一轮的候选、选择种子和 512 次迭代的终局验证结果。耗时来自本轮并行运行，单列低预算终局续跑。两档在独立样本上平均分差均下降，继续保留为离线诊断。报告位于 `Logs/bga-training/strength-sweep/`，文件名为 `chain-recheck-terminal-0-known.json`、`chain-recheck-terminal-0-holdout.json`、`chain-recheck-terminal-16-known.json` 和 `chain-recheck-terminal-16-holdout.json`。

#### 复盘 AI 分歧

1. **准备材料。** 展开多个独立种子的分歧，保留种子、规则变体、席位、行动前局面、两种合法动作、执行结果、预设和相关估值源码。
2. **提交给大模型分析。** 将材料与下方提示词一起提供给大模型。
3. **人工审核。** 已有特征能表达该信号时回到步骤 2 调权重。证据不足时回到步骤 4 增加独立样本。只有同一盲点反复出现且现有特征无法表达时，本轮才新增一个特征。
4. **消融与回归。** 更新评分函数、预设默认值和参数映射，准备只切换该特征权重的两份预设。生成消融计划，再用独立种子换座对打，并复跑此前保存的代表性分歧与反例。记录合法性、实际胜负或第一名份额、耗时及该类决策是否改善。
5. **冻结并重开周期。** 消融和回归通过后，按仓库要求验证改动，冻结更新后的特征集合，再从五步流程的步骤 1 开始。特征、规则、回报或预算变更后，只复用仍可比较的历史观测。

```text
请根据附件逐例核对两套 AI 的决策，包括种子、规则变体、局面、合法动作和结果。找出多个独立样本反复出现的信号，并用反例交叉检查。请判断应当调已有权重、补充样本，还是新增一个特征。

若建议新增特征，给出规则依据、所需状态、公式和范围、适用档位、评分入口、权重为零的预期，以及独立种子消融和历史局面回归的验证标准。
```

```powershell
dotnet run --project $aiProject -c Release -- check
dotnet run --project $aiProject -c Release -- autotune ablate --group new-feature --output Logs/ai-diagnostics/ablation-plan.json
$ablationSeed = [int](Read-Host '输入独立消融实验的起始种子')
dotnet run --project $aiProject -c Release -- autotune arena --preset Logs/ai-diagnostics/feature-off.json --preset Logs/ai-diagnostics/feature-on.json --pairs 8 --iterations 320 --milliseconds 0 --seed $ablationSeed --jobs 4
```

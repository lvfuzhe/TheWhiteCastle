# 姬路城 AI 搜索与评测

首页先选 2、3 或 4 人，为每个席位保存姓名和玩家、强 AI 或弱 AI 控制类型。强 AI 可读取开局确定的骰子和牌序，弱 AI 只使用公开信息并采样未知内容。每次搜索建立独立快照，规划当前席位到确认前的动作链，后台搜索支持取消，主线程提交前复核局面和合法动作。

四套预设位于 assets/Resources/AI/。启发式估值使用资源变化、即时得分、园丁收益、武士乘数、低现金风险、高溢出压力和对手选择空间。终局回报使用 25% 第一名结果和 75% 压缩分差。多人局按并列第一份额计算结果项，终局规则和同分顺序由规则层提供。

## 工具验证

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- check
dotnet run --project tools/WhiteCastle.Ai -c Release -- match --players all --pairs 2 --iterations 4 --seed 27651
dotnet run --project tools/WhiteCastle.Ai -c Release -- match --players 2 --pairs 1 --budget live --seed 71039
```

match 使用相同 seed 交换参评席位，报告保存座次、排名、分数、动作、耗时、迭代数、平均分差和全桌第一名份额。preset-match 可比较两个或三个预设，match --replay 可按报告内嵌的预设和 seed 复跑。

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
5. **分歧诊断。** 脚本调用 `autotune diverge` 并保存擂台分歧 HTML。人工用配对种子打开 `autotune trace` 检查局面，再决定调权重、补样本或验证新特征。

```powershell
& $cycle -Mode strong -Players 2 -Jobs 4
& $cycle -Mode strong -Players 2 -Jobs 4 -Pairs 96 -Iterations 3200 -Milliseconds 5000 -ApplyEligible
```

默认擂台为 8 对、每手最多 320 次固定迭代。每次运行一个固定种子周期，下一轮由使用者显式启动。运行清单位于 `Logs/ai-diagnostics/autotune-cycle-*.json`，记录基线快照、调优报告、`Group`、`TuningSeed`、`ArenaSeed`、候选名单、人工候选路径、擂台报告、分歧报告和应用结果。候选列表也显示选中的组。

强档双人有 13 组。第 1 至 3 轮各有 `evaluation`、`risk`、`forecast` 和 `opponent`，组名采用 `round-N/组名`。`search` 横跨三轮。`forecast` 仅用于强档，`opponent` 仅用于双人档。CLI 可用 `--game-round 1|2|3` 将自动选组限制在指定轮次。

需要集中验证一组时，用脚本的 `-Group` 或 CLI 的 `--group` 开启新周期。从已有报告继续步骤 4 和 5 时，组别由报告确定。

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

`CandidateChanged=False` 时，从 `Logs/ai-diagnostics/candidate-list-*.html` 查看候选。对应 JSON 中的 `Id` 从 0 编号，与 `Candidates` 数组下标一致。根据阶段表现选定候选后，用原报告继续步骤 4 和 5。省略 `-Seed` 时沿用原报告的起始种子，显式设置 `-Seed` 可使用新擂台样本。如果列表为空，本轮没有可供挑选的候选。

```powershell
$listPath = Read-Host '输入候选列表 JSON 路径'
$list = Get-Content -LiteralPath $listPath -Raw -Encoding UTF8 | ConvertFrom-Json
$id = [int](Read-Host '输入候选 Id')
if ($id -lt 0 -or $id -ge $list.Candidates.Count) { throw '候选 Id 超出范围' }
$candidate = Join-Path (Split-Path -Parent $listPath) "candidate-$id.json"
$list.Candidates[$id].Preset | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $candidate -Encoding UTF8
& $cycle -SelectedReport $list.Report -CandidatePreset $candidate -Pairs 96 -Iterations 3200 -Milliseconds 5000
```

### 查看分歧局面

从 `.divergence.html` 或擂台 JSON 选一对对局。`--seed` 使用该配对的对局种子，报告顶部的起始种子只用于生成整批配对。追踪使用报告保存的预设、预算或动作记录，展示首个不同动作和对应的盘面。含墙面、地图等规则变体的项目从配对记录恢复变体。追踪报告默认写入 `Logs/ai-diagnostics/`。

```powershell
$arenaReport = Read-Host '输入擂台报告 JSON 路径'
$pairSeed = [int](Read-Host '输入选中配对的对局种子')
dotnet run --project $aiProject -c Release -- autotune trace --report $arenaReport --seed $pairSeed
```

### 人工分歧诊断与特征验证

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

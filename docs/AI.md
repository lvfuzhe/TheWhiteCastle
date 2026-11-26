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

## 五步合并调优

[autotune-cycle.ps1](../tools/WhiteCastle.Ai/autotune-cycle.ps1) 编排强档双人的固定种子周期。各阶段使用独立的种子组，同阶段用同一批种子换座比较。每次运行一个周期，更换种子需显式启动下一周期。

1. **冻结特征集合。** 保存当前预设快照，固定规则、评估特征和搜索预算。
2. **搜索权重。** 脚本调用 `autotune run --mode strong --players 2 --no-apply`。贝叶斯优化按参数组生成候选。粗筛、排序和预筛分别用 8、24、64 次迭代，独立终测用预设实战预算。报告写入 `Logs/ai-tuning/strong-2p/`。
3. **整理报告并检查门槛。** 脚本调用 `autotune collect`，读取 `EligibleToApply` 和 `CandidateChanged`。配对混合回报区间下界须超过中性值 50%，并完成至少 48 对终测。应用时还要复核报告、终局记录和当前基线。
4. **批量擂台。** 有终测候选时执行同种子换座。没有终测候选时，导出从 0 编号的候选 JSON 和 HTML，供人工选择后续跑。
5. **分歧诊断。** 根据擂台报告生成 `.divergence.html`。选取报告中的配对种子，用 `autotune trace` 查看分歧前后的局面和两套预设的动作。

以下命令在仓库根目录运行。默认擂台为 8 对、每手 320 次固定迭代。第二条命令会在擂台和分歧报告生成后，应用通过原调优报告门槛的终测候选。

```powershell
.\tools\WhiteCastle.Ai\autotune-cycle.ps1 -Mode strong -Players 2 -Jobs 4
.\tools\WhiteCastle.Ai\autotune-cycle.ps1 -Mode strong -Players 2 -Jobs 4 -Pairs 96 -Iterations 3200 -Milliseconds 5000 -ApplyEligible
```

`Logs/ai-diagnostics/autotune-cycle-时间戳.json` 记录基线快照、调优报告、`TuningSeed`、`ArenaSeed`、候选列表、擂台报告和应用结果。原报告通过门槛后，可以用 `apply` 手动应用。弱档或多人档用 `autotune run --mode weak|strong --players 2|multi --no-apply` 生成各自的报告。

### 人工选择候选

`Id` 对应 `Candidates` 的数组下标。保留原调优报告，导出选中的预设，再从步骤 4 继续。省略 `-Seed` 时使用原报告的种子，指定 `-Seed` 可为擂台另选样本。人工候选用于诊断，正式应用需要当前流程的独立终测报告。

```powershell
$listPath = Read-Host '输入 candidate-list JSON 路径'
$list = Get-Content -LiteralPath $listPath -Raw -Encoding UTF8 | ConvertFrom-Json
$candidate = 'Logs/ai-diagnostics/candidate-0.json'
$list.Candidates[0].Preset | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $candidate -Encoding UTF8
.\tools\WhiteCastle.Ai\autotune-cycle.ps1 -SelectedReport $list.Report -CandidatePreset $candidate -Pairs 96 -Iterations 3200 -Milliseconds 5000
```

### 查看分歧局面

从 `.divergence.html` 复制对应条目的命令，或输入擂台报告路径和该条目的配对种子。页面重放记录中的公共开局，在首个不同动作处显示行动前盘面和两种动作的结果。输出位于 `Logs/ai-diagnostics/`。

```powershell
$report = Read-Host '输入擂台 JSON 路径'
$pairSeed = [int](Read-Host '输入选中配对的 Seed')
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune trace --report $report --seed $pairSeed
```

### 人工诊断与特征验证

把多个独立种子的分歧局面、合法动作、对局结果和现有估值一并交给大模型。已有特征能够解释分歧时回到权重搜索，证据不足时补擂台样本。跨种子出现同一盲点并经人工审核后，每轮最多加入一个特征。

`autotune ablate --group new-feature` 生成消融计划。用两份只差该权重的预设执行擂台。用同种子换座复测，检查历史分歧和反例。通过消融和回归后，冻结更新后的特征集合并开始下一周期。

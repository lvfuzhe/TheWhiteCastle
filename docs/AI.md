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

## 五步合并调优流程

tools/WhiteCastle.Ai/autotune-cycle.ps1 是调优唯一编排入口。它只运行一个固定 seed 周期，阶段使用该 seed 派生互不重叠的测试区间。未通过应用门槛时停止当前周期，不自动换 seed。

1. **冻结特征集合。** 保存 assets/Resources/AI/strong-2p.json 基线快照，固定规则、特征、回报和搜索预算。
2. **搜索权重。** 调用 autotune run --mode strong --players 2 --quality deep --no-apply，生成阶段候选和终测报告。
3. **整理报告并检查门槛。** 调用 autotune collect，读取 EligibleToApply 和 CandidateChanged，此时不覆盖基线。
4. **批量擂台。** CandidateChanged=true 时，以当前基线和候选进行同 seed 换座擂台，保存逐局动作和混合回报。
5. **分歧诊断。** 有擂台报告时生成 .divergence.html。没有最终候选时生成候选列表，人工选择候选后重新进入步骤 4。

```powershell
.\tools\WhiteCastle.Ai\autotune-cycle.ps1 -Mode strong -Players 2 -Jobs 4 -Seed 67331
```

通过门槛后自动应用：

```powershell
.\tools\WhiteCastle.Ai\autotune-cycle.ps1 -Mode strong -Players 2 -Jobs 4 -Seed 67331 -Pairs 96 -Iterations 3200 -Milliseconds 5000 -ApplyEligible
```

### 候选选择分支

当 CandidateChanged=false 时，脚本生成：

```text
Logs/ai-diagnostics/candidate-list-时间戳.json
Logs/ai-diagnostics/candidate-list-时间戳.html
```

人工选择候选并继续步骤 4：

```powershell
$list = Get-Content -Raw -Encoding UTF8 Logs/ai-diagnostics/candidate-list-时间戳.json | ConvertFrom-Json
$list.Candidates[0].Preset | ConvertTo-Json -Depth 12 | Set-Content Logs/ai-diagnostics/candidate-1.json -Encoding UTF8
.\tools\WhiteCastle.Ai\autotune-cycle.ps1 -SelectedReport $list.Report -CandidatePreset Logs/ai-diagnostics/candidate-1.json -Seed 67331
```

候选擂台通过后，用 autotune diverge 生成分歧页面，再使用原 seed 和预算复现首个动作分歧。人工新增特征时，每轮最多新增一个特征，完成消融和历史分歧回归后再冻结特征集合并启动下一周期。

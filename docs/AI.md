# 姬路城 AI 搜索与评测

首页先选 2、3 或 4 人，再为每个席位填写姓名并选择「玩家」「强」或「弱」。姓名和控制类型随对局保存，旧存档缺少控制类型时按玩家席处理。AI 搜索在后台运行，设置、撤销、切换对局和应用暂停会取消待完成的搜索。提交走法时，主线程会再检查对局实例、历史帧、席位、阶段和当前合法走法。

开局一次生成三轮的全部骰子，每轮开始时揭示对应点数。强档从快照读取真实剩余牌序和后续骰子，用于搜索和下一轮估值。弱档保留已公开的版图、起始组合、个人卡牌、已获得的灯笼和当前骰子，每次迭代重新采样剩余牌序和未来骰子。补牌和揭示新一轮骰子仍是弱档的扩树边界，之后从新揭示的信息继续 rollout。

AI 每次搜索规划当前席位到确认前的动作链，将放骰、收益选择、自由行动和确认依次交给规则执行。搜索树已探索的后续动作按访问次数选择，其余动作按启发式评分补完。弱档遇到揭牌等隐藏信息揭示时暂停规划，等新信息公开后继续。动画和回放仍逐步执行每条合法指令。

四套 JSON 预设位于 `assets/Resources/AI/`。启发式估计用资源变化、即时得分、预期园丁收益和武士乘数等信息为行动排序，另扣除低现金、高溢出和过季印章不足的预期损失。下一轮用公开资源余量近似风险。强档估计已知补牌和下一轮骰面的价值，双人档独立估计当前走法压缩对手选择并增加其落骰成本的程度。模拟提前截断时，将综合局势的领先幅度映射到估计胜算，并压缩大幅领先或落后的影响。到达终局后，按游戏计分和最终行动顺序判定，第一名的胜负值为 +1，其余席位为 −1。终局回报取 25% 胜负值与 75% 归一化分差。双人局分差是双方最终得分之差。多人局的冠军按领先第二名的分差获得分差回报，其余席位统一获得 −0.25 的失败回报。分差再用 `tanh(分差 / 12)` 映射到 −1 至 +1。同分仍有顺位，合法终局没有并列冠军。

每套预设的 `rounds` 依次保存三轮的估值权重。武士权重独立保存并按第 1、2、3 轮递增，影响武士行动、训练场收益、武士乘数和相关成员选择。第一轮提高资源、成员积累和后续收益的权重，第二轮在积累和得分之间取中间值，第三轮提高已得分、即时收益和武士终局价值的权重。起始选牌用第一轮权重，轮末结算用所属轮次，模拟揭示下一轮骰子后即切换。历史报告中的单套权重可作为三个轮次共用的候选重新比较，正式应用须使用新版评估报告。

## 运行命令

在仓库根目录运行，工具使用 .NET 8。固定次数报告可用相同配置重跑。实战预算的截止时间受机器速度和负载影响。报告逐条保存实际走法和回放信息，规划耗时和实际迭代数记录在该计划的第一条走法上。

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- check
dotnet run --project tools/WhiteCastle.Ai -c Release -- match --players all --pairs 2 --iterations 4 --seed 27651
dotnet run --project tools/WhiteCastle.Ai -c Release -- match --players 2 --pairs 1 --budget live --seed 71039

dotnet run --project tools/WhiteCastle.Ai -c Release -- iterate quick --mode weak --players 2 --seed 17391 --once --no-apply --output Logs/ai-integration/weak-2.json
dotnet run --project tools/WhiteCastle.Ai -c Release -- preset-match --mode weak --players 2 --preset current --preset 'Logs/ai-integration/weak-2.json#challenger' --pairs 2 --iterations 4 --seed 39315 --output Logs/ai-integration/preset.json
dotnet run --project tools/WhiteCastle.Ai -c Release -- preset-match --replay Logs/ai-integration/preset.json
```

`match` 支持 `--players 2|3|4|multi|all`。每个种子打两局，交换参评方案所在的两个座位。同一人数的多对比赛轮换参评座位。多人局其余席位默认使用当前 `weak-multi`，可用 `--others strong` 或指定完整预设。报告保存每局命令、座次、排名、分数、每步耗时和迭代数，以及配对平均分差和全桌第一名份额。份额数组依次表示参评 A、B，以及按座号排列的其余席位。配对胜负得分中，A 夺冠记 1，B 夺冠记 0，其他席位夺冠记 0.5。混合回报逐局计算，使用 25% 胜负值和 75% 归一化分差，再将结果映射到 0% 至 100%。多人局中，A 夺冠时计入正的冠军领先分差，B 夺冠时计入负的冠军领先分差，其他席位夺冠时该局回报为中性的 50%。每对换座对局的平均回报作为一个样本，按样本均值和标准误计算近似 95% 区间。单对样本的区间留空。

`preset-match` 接受两个或三个 `--preset`，值可以是 `current`、当前档位名、独立预设路径，或训练报告路径后附 `#challenger`、`#incumbent`。`--budget fixed` 以相同的固定迭代数比较，`--budget live` 默认使用各预设自己的迭代和时间上限。可用 `--iterations`、`--milliseconds` 覆盖预算，`--milliseconds 0` 表示不限时间。用 `--output` 指定报告路径。

## 独立训练与应用

```powershell
dotnet run --project tools/WhiteCastle.Ai -c Release -- iterate standard --mode strong --players 2 --rounds 4 --jobs 2
dotnet run --project tools/WhiteCastle.Ai -c Release -- iterate standard --mode strong --players 2 --game-round 1 --once --no-apply --seed 317843 --jobs 2
dotnet run --project tools/WhiteCastle.Ai -c Release -- auto --mode strong --players 2 --quality standard --seed 317843 --jobs 2
dotnet run --project tools/WhiteCastle.Ai -c Release -- autotune run --mode strong --players 2
dotnet run --project tools/WhiteCastle.Ai -c Release -- apply path/to/eligible-report.json
```

`--mode weak|strong` 与 `--players 2|multi` 指定唯一预设。每轮调整一组参数，依次轮换估值、风险、搜索、预判及对手估值中适用的组。高斯过程以混合回报拟合结果，再以期望改进挑选候选。各阶段按混合回报排名。双人局混合回报相同时用平均分差区分。同阶段共用本轮固定 seed 的换座计划，粗筛、复排、预筛和终测使用互不重叠的派生区间。终测使用该档游戏内预算，三人和四人都参加多人档终测。未通过时停止当前周期，下一组 seed 由人工显式启动。

用 `--game-round 1|2|3` 只调所选游戏轮次的权重，候选仍通过整局对弈来评估。`--rounds N` 控制调参轮数。当前双人 `deep` 每次调参要跑 720 局，其中终测占 192 局。可以先用有限轮数的 `standard` 看终测分差及区间，候选在独立种子下仍占优时再考虑 `deep`。用 Ctrl+C 可停止长跑，已写入的报告可以继续用于比较。

`auto` 先筛选各参数组，再统一复排和预筛。`standard` 的三个阶段分别使用 4、12、32 次迭代，`deep` 使用 8、24、64 次。预筛回报区间下界超过 50% 时，至多选一个候选用游戏内预算做独立终测。`standard` 每种人数终测 48 对，`deep` 终测 96 对。先保存筛选报告，再进行终测并逐对显示进度。终测达标后自动应用。

`auto --screen-only` 跑完预筛后结束。`--no-apply` 保留手动应用步骤。`--minutes N` 设置总时限，`standard` 默认 15 分钟，`deep` 默认 45 分钟，0 表示不限时。`--jobs` 控制并发，机器有余量时会留出至少一个逻辑处理器，Windows 下以低于普通的优先级运行。可以用 `--game-round 1|2|3` 限定轮次权重。

### 五步合并调优流程

`Tools/WhiteCastle.Ai/autotune-cycle.ps1` 将冻结特征、权重搜索、报告门槛、同种子换座擂台和分歧 HTML 合并为一个固定 seed 周期。候选未通过时周期停止，不自动更换 seed 重试。候选存在时生成擂台报告，候选不存在时直接为调优报告生成分歧 HTML。人工从 HTML 选择局面后，再用原 seed 和预算复现。

当最终 `Challenger` 与 `Incumbent` 相同时，脚本先生成 `candidate-list.json` 和 `candidate-list.html`，列出各阶段的候选预设。人工将一个 `Preset` 导出为 JSON，再用同一报告和 seed 继续步骤 4。

```powershell
$list = Get-Content -Raw -Encoding UTF8 Logs/ai-diagnostics/candidate-list-时间戳.json | ConvertFrom-Json
$list.Candidates[0].Preset | ConvertTo-Json -Depth 12 | Set-Content Logs/ai-diagnostics/candidate-1.json -Encoding UTF8
.\tools\WhiteCastle.Ai\autotune-cycle.ps1 -SelectedReport $list.Report -CandidatePreset Logs/ai-diagnostics/candidate-1.json -Seed 67331
```

```powershell
.\tools\WhiteCastle.Ai\autotune-cycle.ps1 -Mode strong -Players 2 -Jobs 4 -Seed 67331
```

通过门槛后自动应用时增加 `-ApplyEligible`。需要另一组随机样本时显式修改 `-Seed` 启动新的周期。

```powershell
.\tools\WhiteCastle.Ai\autotune-cycle.ps1 -Mode strong -Players 2 -Jobs 4 -Seed 67332 -Pairs 96 -Iterations 3200 -Milliseconds 5000 -ApplyEligible
```

正式应用要求至少 48 对实战预算对局，且混合回报区间下界超过中性的 50%。多人档每种人数至少 24 对。手动 `apply` 会复算门槛、用规则重播终测结果，并在文件锁内验证当前基线后原子替换对应预设。旧报告中的候选可以重新评测，应用时使用新回报下生成的终测报告。

对历史候选做正式的新种子终测时，可用 `preset-match --preset current --preset '报告.json#challenger' --mode strong --players 2 --pairs 48 --budget live --promotion-report --seed 317843`。得到达标报告后可手动应用，并按仓库约定构建新版。

## 本次验证

测试使用 `Logs/ai-integration/` 保存最小运行结果。其中的四份 `weak-2.json`、`weak-multi.json`、`strong-2.json`、`strong-multi.json` 均跑完四阶段，试跑报告均为 `EligibleToApply=false`。初始预设随游戏发布，试跑分差不能确定哪套预设有稳定优势。

| 路径 | 结果 |
| --- | --- |
| `Logs/ai-integration/check.txt` | 370 次规则和走法比对，6 次掷骰、3 次补牌随机状态复位，弱档对隐藏顺序独立，快照隔离、终局同分和取消测试通过。本机 .NET 预热后 20,000 次 `CopyFrom` 平均 3.37 μs，共分配 0 B。 |
| `Logs/ai-integration/fixed.json` | 每种人数各 2 对，固定每步最多 4 次搜索。强档对弱档在 2、3、4 人桌的配对平均分差分别为 −2.00、+3.00、+3.25 分，三个区间均跨过 0。 |
| `Logs/ai-integration/live.json` | 双人实战预算换座 1 对，报告记录实测耗时和每步迭代。 |
| `Logs/ai-integration/preset.json` 和 `preset-replay.json` | 当前弱双人与历史候选换座 2 对。复跑的 4 局走法与分数相同。 |
| `Logs/ai-integration/apply-rejected.txt` | 拒绝未达标报告，预设 SHA-256 校验一致。 |
| `Builds/Validation/ai-seats.log` | Windows 强、弱、玩家混合席位、设置暂停后台出手、对局移交和存档往返验证通过。 |
| `Builds/Validation/player-smoke.log` | 全界面烟测停在按钮滚动视口的抗锯齿裁切断言。 |

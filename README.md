# 姬路城 · The White Castle

团结引擎 / Unity 本地触控桌游工程。当前实现 **基础版 2–4 人**；Matcha、Promo、单人模式素材完整保留，暂不启用相应规则。

## 运行

- 使用 **团结引擎 1.6.13 / 2022.3.61t14** 打开本目录，打开 `assets/Scenes/WhiteCastle.unity`，点击 Play。首次导入会自动创建和配置场景。
- `White Castle > Build Mac` 输出 `Builds/Mac/TheWhiteCastle.app`。
- `White Castle > Build Windows` 输出 `Builds/Windows/TheWhiteCastle.exe`。默认 3840×2160 无边框全屏，**实际 Canvas 参考分辨率为 3840×2160**。

```powershell
# 规则测试 + 素材完整性
powershell -ExecutionPolicy Bypass -File tools/run_checks.ps1
# 原生工程验证与 Windows 构建（可传 --editor）
python tools/build_project.py
# 原生运行、截图、存档回放检查，使用隔离存档
powershell -ExecutionPolicy Bypass -File tools/smoke_project.ps1
```

在 macOS 上运行 `python3 tools/build_project.py`，会验证工程并构建 macOS 应用。

## 双人局面分析网页

在仓库根目录运行 `dotnet run --project tools/WhiteCastle.Web -c Release`（需要 .NET 8），打开 [本机分析网页](http://127.0.0.1:5077)。选择开局选牌或第 1–18 手，用种子生成可编辑的示例局面。主版图和双方个人版图会显示卡牌、骰子、资源、白鹭和家族成员。点选版图上的组件可打开对应的编辑项，也可以直接展开「编辑局面」。修改会即时预览，点击「应用修改」后会重新列出合法动作。

点击「开始搜索」以双人弱档 ISMCTS 持续分析当前决策。每个动作显示访问次数和占比，占比是该动作的访问次数除以搜索总次数。搜索同时轮流对所有合法动作采样到终局，显示双方均分和平均分差。点击「停止」会保留最后一批结果。可以执行选中的动作并继续分析下一步。

「我方策略」和「对手策略」可以独立选择压低另一方得分、提高自身得分或正常（弱档）。我方是当前局面的行动玩家。实时搜索和终局比较都使用双方选定的目标，切换任一策略会清空上一组分析结果。

在左侧「保存与载入局面」中命名并保存当前局面，包括通过校验的未应用编辑、手数和种子。载入会恢复局面，并使用当时选定的搜索设置。配置保存在项目的 `UserSettings/AnalysisConfigurations` 目录，重启本机分析服务后仍可载入。

勾选合法动作、设置每个动作的样本数，再点击「比较选中动作」。工具会先执行各选项，再用相同的弱档续走策略和公开信息抽样模拟到终局。比较默认按平均分差排序，同时显示己方和对手的终局均分、模拟胜率及分差标准差。可以随时停止，保留各动作已完成且样本数相同的结果。

网页在两种情况下开放大名印兑换。领取当前奖励会超过 5 枚大名印时，可以按溢出数量兑换等量钱币，或用 2 枚大名印兑换 1 份粮食、铁或珍珠。兑换与领取一次结算。执行动作缺少粮食、铁、珍珠或钱币时，兑换与付款一次结算，每种资源只补所缺数量。

同一笔奖励的固定资源先到账，多份任意资源按粮食、铁、珍珠的最终分配列出。只要存在能收全的分配，网页就会预留空间给行动链中紧接着必领的固定资源，省略会造成溢出的选项。遇到可能花费资源的动作时，保留领取选择。

双人第 17、18 手在确认时自动结算终局兑换。按顺序尝试换两种不同的资源、换一份资源、换两份相同的资源。兑换后的终局总分必须提高，否则直接确认。分析网页和正式游戏共用此规则。

## 功能

- 2 / 3 / 4 人主页、姓名、随机先手和顺时针座位；顶排玩家版图旋转 180°。
- 三轮九回合、起始组合逆序选择、双人牌库、桥梁两端取骰、灯笼、点差钱币、叠骰和颜色限制。
- 家臣、园丁、武士、行动牌交换、个人领地、水井、自由兑换、白鹭跨过检查点时自选支付和轮末结算；连锁行动及收益顺序可选。
- 合法行动及当前玩家闪烁，区块单指拖动、双指旋转与捏合缩放、旋转矩形碰撞，长按卡牌，骰子 / 棋子 / 抽牌 / 翻面动效。
- 家臣、园丁和武士棋子带立体侧缘和阴影。点击个人版图中的任意一枚棋子，整排上移一格露出下方收益，再点一次复位。
- 全 UI 文字使用 Noto Sans CJK TextMeshPro SDF 动态多图集字体；3840×2160 画布下随版图缩放和旋转仍保持清晰笔画。验证截图以原生 4K 采集，不放大低分辨率画面。
- 骰子和不可选行动保持原样显示，以闪烁边框标记可选项。起始选牌从当前玩家个人版图正上方弹出，卡牌保持 44×68 mm，与玩家同向并随其移动 / 旋转 / 缩放；操作栏提供显示 / 隐藏入口。
- 个人面板顶部使用 BGA 式横向操作栏，包含当前提示、自由兑换、收益选择和撤销 / 确定，随玩家区整体移动、旋转和缩放；取骰、落骰及执行动作通过版图上的高亮位置操作。兑换选项直接显示在栏内。
- 起始选牌、普通回合和轮末园丁收益均须结算完毕后点击“确定”才交接给下一位；自由兑换或获取收益不会自动换人。
- 钱币与红扇子分数按 BGA 坐标并排显示在大名印图标右侧，姓名显示在右上角旗帜区域；个人区移除灯笼弹窗、成员数量、大名印计数及顶部时间流逝轨文字。
- 独立确定性规则层、深拷贝快照、合法命令校验、JSON 刷盘写入与备份恢复。
- 默认按 **65 寸、16:9** 换算实体毫米尺寸：先按 1:1 排入全部版图和工具区，只有放不下时才整桌统一等比缩小；更大屏幕不自动放大。
- 在公共或个人版图上以双指捏合、张开或转动，可独立调整该区块的尺寸与朝向。放大到相邻区块或屏幕边界时停止。通过“设置 → 恢复桌面布局”还原所有区块。

## 素材迁移

`assets/bga` 已**整体移动**至 **`assets/Resources/Bga`**，全部原图、PNG、索引、校验和离线浏览页保留。

- [离线素材浏览](assets/Resources/Bga/index.html)
- [来源与数量](assets/Resources/Bga/README.md)
- [原始文件清单](assets/Resources/Bga/manifest.json)
- [迁移后校验](assets/Resources/Bga/verification.json)

运行时通过 `Resources.Load<Texture2D>("Bga/...")` 引用无扩展名路径；抓取 / 校验脚本已同步修改，不再创建旧目录。中文字体使用 Noto Sans CJK SC，许可证随资源保存于 `assets/Resources/Fonts/OFL.txt`。

## 代码入口

| 目录 / 文件 | 职责 |
| --- | --- |
| `assets/Scripts/Rules/` | 数据、基础版卡牌与板块、合法行动、行动队列、计分 |
| `assets/Scripts/WhiteCastleApp.cs` | 桌面、玩家、图片、触控、动效、撤销 |
| `assets/Scripts/WhiteCastleMenus.cs` | 主页、选择、计分、排行、回放 |
| `assets/Scripts/WhiteCastleBoardActions.cs` | 版图高亮、行动热点、家臣选择、辅助操作分类 |
| `assets/Scripts/WhiteCastleDraftPopup.cs` | 起始选牌浮层、同尺寸与朝向、跟随定位、显隐 |
| `assets/Scripts/WhiteCastleHistory.cs` | JSON 快照、刷盘保存、备份与校验 |
| `assets/Scripts/WhiteCastlePhysicalLayout.cs` | 65 寸默认尺寸、几何验证与布局恢复 |
| `assets/Scripts/Tabletop/` | 版图触控、碰撞与动效组件 |
| `assets/Editor/WhiteCastleProject.cs` | 场景、导入设置、原生验证与构建 |
| `tests/WhiteCastle.Rules.Tests/` | .NET 8 回归测试与 240 局完整模拟 |

对局存档位于 `Application.persistentDataPath/WhiteCastleMatches`。各档的搜索、模型与估值配置见 [AI 策略与参数](docs/AI.md)。

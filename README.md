# 姬路城 · The White Castle

基于 `TabletopFeatureReference` 的团结引擎 / Unity 本地触控桌游工程。当前实现 **基础版 2–4 人**；Matcha、Promo、单人模式素材完整保留，暂不启用相应规则。

## 运行

- 使用 **团结引擎 1.6.13 / 2022.3.61t14** 打开本目录，打开 `assets/Scenes/WhiteCastle.unity`，点击 Play。首次导入会自动创建和配置场景。
- `White Castle > Build Windows` 输出 `Builds/Windows/TheWhiteCastle.exe`。默认 3840×2160 无边框全屏，**实际 Canvas 参考分辨率为 3840×2160**。
- `White Castle > Build Android` 输出 `Builds/Android/TheWhiteCastle.apk`：ARM64、Android 6.0+，独立 APK，使用本地调试密钥签名。构建与校验步骤见 [Android 说明](docs/ANDROID.md)。实体触控桌尚未验收。

```powershell
# 规则测试 + 素材完整性
powershell -ExecutionPolicy Bypass -File tools/run_checks.ps1
# 原生工程验证与 Windows 构建（可传 -EnginePath）
powershell -ExecutionPolicy Bypass -File tools/build_project.ps1 -Target Windows
# Android：先在团结 Hub 安装匹配版本的 Android Build Support
python tools/setup_android.py --accept-licenses
powershell -ExecutionPolicy Bypass -File tools/build_project.ps1 -Target Android
python tools/verify_apk.py
# 原生运行、截图、存档回放检查，使用隔离存档
powershell -ExecutionPolicy Bypass -File tools/smoke_project.ps1
```

## 功能

- 2 / 3 / 4 人主页、姓名、随机先手和顺时针座位；顶排玩家版图旋转 180°。
- 三轮九回合、起始组合逆序选择、双人牌库、桥梁两端取骰、灯笼、点差钱币、叠骰和颜色限制。
- 家臣、园丁、武士、行动牌交换、个人领地、水井、自由兑换、跨季自选支付和轮末结算；连锁行动及收益顺序可选。
- 合法行动及当前玩家闪烁，区块拖拽和旋转矩形碰撞，双指旋转 / 双指轻点转向，长按卡牌，骰子 / 棋子 / 抽牌 / 翻面动效。
- 全 UI 文字使用 Noto Sans CJK TextMeshPro SDF 动态多图集字体；3840×2160 画布下随版图缩放和旋转仍保持清晰笔画。验证截图以原生 4K 采集，不放大低分辨率画面。
- 骰子和不可选行动保持原样显示，以闪烁边框标记可选项。起始选牌从当前玩家个人版图正上方弹出，卡牌保持 44×68 mm，与玩家同向并随其移动 / 旋转 / 缩放；操作栏提供显示 / 隐藏入口。
- 个人面板顶部使用 BGA 式横向操作栏，包含当前提示、自由兑换、收益选择和撤销 / 确定，随玩家区整体移动、旋转和缩放；取骰、落骰及执行动作通过版图上的高亮位置操作。兑换选项直接显示在栏内。
- 起始选牌、普通回合和轮末园丁收益均须结算完毕后点击“确定”才交接给下一位；自由兑换或获取收益不会自动换人。
- 钱币与红扇子分数按 BGA 坐标并排显示在大名印图标右侧，姓名显示在右上角旗帜区域；个人区移除灯笼弹窗、成员数量、大名印计数及顶部影响力文字。
- 独立确定性规则层、深拷贝快照、合法命令校验、JSON 刷盘写入与备份恢复。
- 默认按 **65 寸、16:9** 换算实体毫米尺寸：先按 1:1 排入全部版图和工具区，只有放不下时才整桌统一等比缩小；更大屏幕不自动放大。
- “设置 → 尺寸缩放”提供公共缩放条和恢复默认尺寸。主版图、个人版图、卡牌等保持固定比例，围绕当前位置缩放；放大上限由区域碰撞和屏幕边界决定。说明见 [尺寸缩放](docs/PHYSICAL_LAYOUT.md)。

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
| `assets/Scripts/WhiteCastlePhysicalLayout.cs` | 65 寸默认尺寸、统一缩放滑块、碰撞上限、恢复与持久化 |
| `assets/Scripts/Tabletop/` | 从参考包移植的通用交互组件 |
| `assets/Editor/WhiteCastleProject.cs` | 场景、导入设置、原生验证与构建 |
| `tests/WhiteCastle.Rules.Tests/` | .NET 8 回归测试与 240 局完整模拟 |

规则映射、存档位置、测试范围见 [实现说明](docs/IMPLEMENTATION.md)。

`TabletopFeatureReference` 已同步新增 [4K 与实体尺寸规范](TabletopFeatureReference/docs/PHYSICAL_SCALE_4K.md) 和同一份纯 C# `TabletopPhysicalLayout` 模块；索引、清单、内部哈希和参考 ZIP 均可重新生成校验。

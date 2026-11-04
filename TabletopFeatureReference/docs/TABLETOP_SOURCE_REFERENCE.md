# 桌游功能参考源码包使用说明

本说明依据[多人本地触控桌游需求说明](LOCAL_MULTIPLAYER_TOUCH_REQUIREMENTS.md)，整理当前 Splendor 项目中可供其它桌游参考的功能实现。

统一规范：[65 寸 4K 与尺寸缩放](PHYSICAL_SCALE_4K.md)。设置菜单必须包含 **尺寸缩放**入口，面板仅保留公共滑块和恢复默认尺寸。`TabletopPhysicalLayout.cs` 提供毫米换算、默认布局适配及碰撞限制的缩放计算。项目使用原生 **3840×2160** 参考画布，以 65 寸屏上的真实组件大小为默认，固定所有区域尺寸比例。

交付形式为现有源码快照、功能索引和移植说明。保留原有类名、规则和调用关系；其它项目可以按功能阅读、选取和修改，不要求接入公共接口或统一框架。

## 1. 获取与目录

在本项目根目录运行：

```powershell
python scripts/package_tabletop_reference.py
```

输出位置为 `Builds/Reference/TabletopFeatureReference.zip`，旁边附有同名 `.zip.sha256` 校验文件。

解压后的主目录为 `TabletopFeatureReference/`：

```text
TabletopFeatureReference/
├── README.md                         # 包内阅读入口
├── FEATURE_INDEX.md                  # 按需求编号生成的源码位置和方法行号
├── MANIFEST.json                     # 文件来源、大小、SHA-256、源项目版本
├── SHA256SUMS.txt                    # 包内文件校验值
├── assets/
│   ├── Scripts/                     # 运行时完整源码，包括 partial 类依赖
│   ├── Editor/                      # 构建、图标设置、导入及验证源码
│   └── Shaders/                     # 当前 UGUI 使用的 Shader 源码
├── docs/                            # 需求、布局、回放及本说明
├── Packages/manifest.json            # 源项目依赖参考
├── ProjectSettings/ProjectVersion.txt
└── scripts/package_tabletop_reference.py
```

源码以生成压缩包时的工作区内容为准；`FEATURE_INDEX.md` 的行号针对包内快照生成。`MANIFEST.json` 同时保留 Git HEAD 作为定位信息，文件哈希用于确认实际打包内容。

## 2. 内容范围与依赖

- 运行时源码完整保留在 [assets/Scripts](../assets/Scripts)，用于查看各功能之间的真实调用关系。
- `SplendorGame.cs`、`SplendorHistoryUi.cs`、`SplendorFinalScores.cs` 是同一个 `partial class SplendorGame`，阅读时应结合使用。
- `Tabletop*.cs` 包含具体的手势、碰撞、闪烁、浮动展示、飞行动画和图形绘制实现。
- 编辑器源码完整保留在 [assets/Editor](../assets/Editor)，其中的构建参数、资源路径和验证断言属于源项目示例。
- 包含 UGUI Shader 源码及源项目的引擎版本、依赖清单，便于查看实现环境。
- 不包含场景、Prefab、材质资产、字体、卡牌数据、图片、用户历史记录、EXE 或 APK。该压缩包是源码阅读和移植参考，不是可直接运行的完整工程。
- 原源码仍引用 `Resources/Splendor/...`、`Assets/Scenes/Splendor.unity` 等路径；移植相关功能时应改为目标项目自己的数据与资源。
- 现有编辑器验证脚本使用原场景、对象名和规则字段，且完整 PlayCheck 的结束路径会退出编辑器；应阅读并调整后再在目标工程运行。

本包不增加新接口、基类或组件化约束，也不修改正在使用的游戏源码。

## 3. 按功能阅读和移植

### 3.1 显示、座位与布局

阅读 [SplendorGame.cs](../assets/Scripts/SplendorGame.cs) 中的 `Awake`、`BuildInterface`、`BuildPlayerSeats`、`LayoutPlayerRows`、`GetPlayerAtSeat`、`ResetTableLayout`。

- Windows 请求 3840×2160 无边框全屏，Android 使用横屏和设备分辨率；目标项目的实际 Canvas 参考分辨率统一为 3840×2160。
- 2/3/4 人分别采用 1+1、1+2、2+2 的上下排布局，顶部版图朝向 180°，每排整体水平居中。
- 玩家身份索引和屏幕座位索引分别处理，切换布局时保持玩家数据对应关系。
- 移植时替换版图尺寸、公共区域边界和座位映射；65/75 寸设备上的物理触控手感仍需在目标硬件验证。

尺寸布局同时阅读 [TabletopPhysicalLayout.cs](../assets/Scripts/TabletopPhysicalLayout.cs) 与 [尺寸缩放规范](PHYSICAL_SCALE_4K.md)。以 65 寸 4K 屏上的实体卡牌和版图大小生成默认布局，再使用一个公共系数缩放主版图、个人版图、卡牌等区域。区域中心和旋转保持不变，最大尺寸由实际旋转矩形碰撞、固定工具栏和屏幕边界决定。

### 3.2 拖拽、碰撞和旋转

阅读 [TabletopBoardGesture.cs](../assets/Scripts/TabletopBoardGesture.cs)，以及 `SplendorGame.ConfigureBoardCollisions`、`BuildCardTray`。

- `Configure` 保存默认位置与角度，`SetBlockers` 设置需要避让的其它版图。
- `MovePointer` 处理单指位移、双指角度变化，并按小步移动以阻止快速穿越障碍。
- `IsPlacementValid`、`OverlapOnAxes` 和 `ClampToParent` 检测旋转后的矩形碰撞与桌面边界。
- `ConfigureRelay` 协调子元素、滚动列表和整块版图之间的手势。
- `SetInputSuspended`、禁用与失焦处理清理触点，供设置菜单和回放模式使用。

### 3.3 闪烁和长按查看

阅读 [TabletopTokenPulse.cs](../assets/Scripts/TabletopTokenPulse.cs)、[TabletopBoardPulse.cs](../assets/Scripts/TabletopBoardPulse.cs)、[TabletopLongPress.cs](../assets/Scripts/TabletopLongPress.cs)、[TabletopFloatingCard.cs](../assets/Scripts/TabletopFloatingCard.cs)。

- `TabletopTokenPulse.SetAvailable` 控制当前合法行动的光晕；合法性由 `RefreshBankAvailability`、`RefreshMarketPurchaseGlow` 等游戏方法判断。
- `TabletopBoardPulse.SetActive` 控制当前行动玩家版图的明亮闪烁。
- 长按阈值为 0.55 秒，拖动、第二触点导致的点击资格变化、失焦和禁用等情况会取消或结束查看。
- `ShowPurchasedDetails`、`ClosePurchasedDetails` 结合浮动卡牌完成抽出与收回，展示内容取自 Splendor 已购牌。
- 移植到手牌、角色能力或其它隐藏区时，需替换内容来源及可查看条件。

### 3.4 拿取、抽牌和翻面动效

阅读 [TabletopMotion.cs](../assets/Scripts/TabletopMotion.cs)，再查看 `SplendorGame` 中的 `FlyToken`、`FlyCardToPlayer`、`AnimateMarketRefill`、`ReserveBlind`。

- `Fly` 创建临时图像，在真实起点与目标之间移动，保留尺寸比例并适配目标版图朝向。
- 使用 `delay` 和 `duration` 控制错峰与时长；`flip` 与 `back` 提供翻面展示。
- `departed`、`landed` 回调协调显示数量与动效，`WhenFinished` 在整组动效结束后继续流程。
- `CompleteImmediately` 会执行尚未完成的相关回调；`DiscardImmediately` 丢弃预览动效并不执行这些回调。移植时应根据目标游戏的真实提交时机选用。
- 支付预览和真实规则状态在源项目中分开处理，不能仅凭画面位置判断规则动作已经完成。

### 3.5 主页、设置、撤销与回合

阅读 `SplendorGame` 中的 `BuildStartScreen`、`BuildSettings`、`BuildPlayerSeats`、`NewGame`、`ConfirmPending`、`CancelCurrentAction`、`CancelOrUndo`、`EndTurn`。

- 主页先选择人数，再开始游戏；主页同时包含排行榜和关闭游戏入口。
- 左下角设置统一包含返回游戏、撤销上一步、**尺寸缩放**、返回主页和关闭菜单。
- 在 `BuildSettings` 菜单结构中增加 **尺寸缩放**按钮；尺寸面板只提供一个公共缩放条和 **恢复默认尺寸**，打开时暂停桌面交互，关闭后恢复原交互状态。滑动即时应用并自动保存，默认 100% 对应 65 寸 4K 默认实体尺寸；区域比例固定，放大至碰撞或屏幕边界前停止。
- 原游戏 `BuildSettings` 提供菜单与暂停逻辑参考；目标项目按 [统一尺寸规范](PHYSICAL_SCALE_4K.md) 接入新增按钮、公共缩放和恢复行为。
- 个人版图包含撤销和确认；按钮是否可操作由当前玩家、预览、动画和弹窗状态共同决定。
- `CaptureState`、`RestoreState` 使用拷贝的状态保存与还原，避免历史快照跟随当前数据改变。
- 普通预览、设置内撤回、暗抽后的归还宝石具有不同边界，移植时按目标游戏规则调整。
- 每局随机指定起始玩家，玩家索引按顺时针座位映射推进；15 分终局和收尾轮属于 Splendor 规则，应替换。

### 3.6 终局计分与排行榜

阅读 [SplendorFinalScores.cs](../assets/Scripts/SplendorFinalScores.cs)，以及 [SplendorMatchHistory.cs](../assets/Scripts/SplendorMatchHistory.cs) 中的 `Rank` 和 `SplendorHistoryUi.RefreshRankings`。

- 可参考计分表的生成、姓名编辑、最小化/恢复和保存入口。
- 每局每位玩家产生独立排行条目，同名玩家不会直接合并；支持按人数筛选。
- 计分项目、发展牌数量、最高分优先及同分比较均为源游戏规则，目标项目应自行替换。
- 更新保存沿用同一对局 ID，避免重复创建同一局记录。

### 3.7 历史记录与回放

建议按以下顺序阅读：

1. [SplendorMatchHistory.cs](../assets/Scripts/SplendorMatchHistory.cs)：局面、帧、对局结果结构，以及 `Save`、`Load`、`TryLoad`。
2. [SplendorHistoryUi.cs](../assets/Scripts/SplendorHistoryUi.cs)：`BeginMatchRecording`、`ExportHistoryState`、`RecordReplayFrame`、`ImportHistoryState`。
3. 同一文件中的 `SaveFinishedMatch`、`OpenReplay`、`SeekReplay`、`RefreshHistoryReadOnlyState`、`ResetHistoryViews`。
4. [SplendorHistoryValidation.cs](../assets/Editor/SplendorHistoryValidation.cs)：读写、备份、重复保存、跳转、只读与退出清理的检查思路。

记录流程：

```text
开局 -> BeginMatchRecording -> 记录初始局面
动作/确认/撤销等记录点 -> RecordReplayFrame -> 导出独立局面快照
终局保存 -> SaveFinishedMatch -> 校验数据 -> 写入临时文件 -> 刷盘并保留备份
```

回放流程：

```text
打开历史 -> 选择对局 -> OpenReplay -> SeekReplay(步骤)
        -> 导入该帧状态 -> 刷新桌面 -> 禁用游戏操作
退出回放 -> 恢复版图父级、层级与默认布局 -> 清理回放容器 -> 返回历史入口
```

移植时重点替换：

- 局面中的玩家、牌库、市场、筹码、得分等字段，以及对应校验逻辑。
- `ExportHistoryState` 与 `ImportHistoryState` 中的状态转换。
- 动作记录点、行动说明、终局条件、排名与计分项目。
- 回放时隐藏信息的可见性规则，以及进入和退出回放的界面处理。
- 原记录目录 `Application.persistentDataPath/Matches` 和记录格式版本；其它游戏若要读取旧记录，需要明确迁移策略。

参考实现恢复的是各步局面，不会按行动文字重新执行游戏规则，也不会逐帧重播原动画。原回放仅从主页或已结束牌局进入；若目标项目允许进行中的牌局临时进入回放，还需自行保存并恢复现场。

## 4. 需求与当前源码的差异

| 需求表述 | 包内当前实现 | 移植时的处理 |
| --- | --- | --- |
| 两指点击旋转 | 根据两个触点夹角变化连续旋转 | 若需要双指轻点后旋转固定角度，应另外调整触发方式 |
| 所有区块具有碰撞体积 | 对卡牌区、筹码区、玩家版图使用旋转矩形和分离轴检测；未使用物理 Collider | 按目标项目的区块划分配置碰撞范围 |
| 隐藏区域长按弹出 | 已购牌详情长按浮出；预留牌采用显示/隐藏按钮 | 替换目标隐藏区的数据、权限和展示方式 |
| 设置中返回游戏、撤回 | 源界面文字为“返回”“撤销上一步” | 按目标项目统一文案和撤回边界 |
| 设置中的尺寸缩放 | 提供默认毫米布局和碰撞上限计算模块；原菜单源码供结构参考 | 增加尺寸缩放按钮、单一滑块和恢复默认；按 65 寸 4K 默认实体大小固定比例缩放 |
| 历史回放 | 状态快照复盘；原回放中所有预留牌正面展示 | 自行选择信息可见性及是否需要动画回放 |
| Windows、Android 和 65/75 寸桌面 | 包含相关显示、构建及触控源码 | 本次打包未执行构建或实体桌面硬件验证 |

## 5. 检查与更新

- 打包脚本会检查每项需求对应的入口方法是否存在，再生成文件位置和行号。
- 写入 ZIP 后重新打开，检查 CRC、内部 SHA-256、文件清单及新增说明文档的本地链接。
- 运行时、编辑器和 Shader 源码按原始字节保存，打包不修改源码或游戏数据。
- 源项目已有的验证源码仅作为行为检查参考；随包提供不代表本次重新运行了游戏验证。
- 更新源码后重新运行打包命令即可生成新的参考快照。

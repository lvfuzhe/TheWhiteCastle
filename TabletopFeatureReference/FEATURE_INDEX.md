# 按需求定位功能源码

编号对应原始需求的章节与条目。文件链接指向包内原始完整源码；行号针对本次快照生成。

| 需求编号 | 功能 | 当前实现 |
| --- | --- | --- |
| 1 | 运行环境、4K 显示与平台 | Windows 4K 全屏、Android 横屏、多点触控、逻辑画布及构建设置；硬件适配需目标项目验证。 |
| 1.a | 65 寸原生 4K 画布与尺寸缩放 | 3840×2160、65 寸屏上的真实卡牌和版图大小为默认 100%；主版图、个人版图、卡牌等尺寸比例固定，以当前位置的区域碰撞和屏幕边界限制放大。 |
| 2.a | 2/3/4 人默认布局与顶部朝向 | 上下两排按人数居中，顶部默认 180°；保留玩家身份和座位的对应关系。 |
| 2.b | 区块拖拽与碰撞 | 源实现使用旋转矩形碰撞和小步位移，未使用物理 Collider。 |
| 2.c | 个人版图双指旋转 | 当前为双指连续旋转手势；需求中的两指点击固定角度旋转需目标项目另行调整。 |
| 3.a | 可执行行动明亮闪烁 | 闪烁表现与合法性判断分开，目标项目替换可执行行动条件。 |
| 3.b | 当前行动玩家版图闪烁 | 按当前玩家、终局、弹窗状态控制个人版图光晕。 |
| 3.c | 长按弹出与收回 | 0.55 秒长按已购牌区域后浮出，释放收回；隐藏区的数据与可见性需按目标规则替换。 |
| 3.d | 拿取、抽牌、移动与翻面 | 临时图像飞行、目标角度、延迟、翻面与起飞/落地回调；区分预览和真实提交。 |
| 4.a | 主页与人数、开始、排行、关闭 | 主页菜单和排行榜入口，源项目支持 2/3/4 人筛选。 |
| 4.b | 左下角设置、尺寸缩放与恢复默认 | 设置菜单须增加“尺寸缩放”按钮，面板仅保留公共缩放条与恢复默认尺寸；默认 65 寸 4K 实体大小，所有区域固定比例，放大止于碰撞。原菜单结构与碰撞求解供接入参考，详见尺寸缩放规范。 |
| 4.c | 个人撤销与确认 | 状态副本、普通预览撤销和暗抽锁定边界，保留原规则以便阅读。 |
| 4.d | 终局计分与排行 | 计分表、姓名编辑和排序结构；发展牌/贵族计分与同分规则需要替换。 |
| 4.e | 历史保存与只读回放 | JSON、临时文件刷盘与备份、快照跳转、只读保护和退出清理；不重播原动作动画。 |
| 4.f | 随机先手与顺时针行动 | 随机先手、座位映射及下一位玩家；15 分终局与收尾轮为 Splendor 规则。 |

## 1 运行环境、4K 显示与平台

Windows 4K 全屏、Android 横屏、多点触控、逻辑画布及构建设置；硬件适配需目标项目验证。

- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `Awake`：第 183 行。
  - `BuildInterface`：第 235 行。
- [assets/Editor/SplendorBuild.cs](assets/Editor/SplendorBuild.cs)
  - `Configure`：第 50 行。
  - `BuildWindows`：第 101 行。
  - `BuildAndroid`：第 105 行。

## 1.a 65 寸原生 4K 画布与尺寸缩放

3840×2160、65 寸屏上的真实卡牌和版图大小为默认 100%；主版图、个人版图、卡牌等尺寸比例固定，以当前位置的区域碰撞和屏幕边界限制放大。

- [assets/Scripts/TabletopPhysicalLayout.cs](assets/Scripts/TabletopPhysicalLayout.cs)
  - `UniformFit`：第 78 行。
  - `Arrange`：第 84 行。
  - `CollisionLimitedScale`：第 61 行。

## 2.a 2/3/4 人默认布局与顶部朝向

上下两排按人数居中，顶部默认 180°；保留玩家身份和座位的对应关系。

- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `BuildPlayerSeats`：第 347 行。
  - `LayoutPlayerRows`：第 498 行。
  - `GetPlayerAtSeat`：第 1844 行。
  - `ResetTableLayout`：第 492 行。

## 2.b 区块拖拽与碰撞

源实现使用旋转矩形碰撞和小步位移，未使用物理 Collider。

- [assets/Scripts/TabletopBoardGesture.cs](assets/Scripts/TabletopBoardGesture.cs)
  - `Configure`：第 26 行。
  - `SetBlockers`：第 36 行。
  - `MovePointer`：第 120 行。
  - `IsPlacementValid`：第 181 行。
  - `OverlapOnAxes`：第 201 行。
- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `ConfigureBoardCollisions`：第 486 行。

## 2.c 个人版图双指旋转

当前为双指连续旋转手势；需求中的两指点击固定角度旋转需目标项目另行调整。

- [assets/Scripts/TabletopBoardGesture.cs](assets/Scripts/TabletopBoardGesture.cs)
  - `BeginPointer`：第 109 行。
  - `MovePointer`：第 120 行。
  - `ConfigureRelay`：第 51 行。
  - `SetInputSuspended`：第 43 行。

## 3.a 可执行行动明亮闪烁

闪烁表现与合法性判断分开，目标项目替换可执行行动条件。

- [assets/Scripts/TabletopTokenPulse.cs](assets/Scripts/TabletopTokenPulse.cs)
  - `Configure`：第 11 行。
  - `SetAvailable`：第 17 行。
- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `RefreshBankAvailability`：第 1653 行。
  - `RefreshMarketPurchaseGlow`：第 1890 行。

## 3.b 当前行动玩家版图闪烁

按当前玩家、终局、弹窗状态控制个人版图光晕。

- [assets/Scripts/TabletopBoardPulse.cs](assets/Scripts/TabletopBoardPulse.cs)
  - `Configure`：第 13 行。
  - `SetActive`：第 21 行。
- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `RefreshActionText`：第 1855 行。

## 3.c 长按弹出与收回

0.55 秒长按已购牌区域后浮出，释放收回；隐藏区的数据与可见性需按目标规则替换。

- [assets/Scripts/TabletopLongPress.cs](assets/Scripts/TabletopLongPress.cs)
  - `Configure`：第 20 行。
  - `Advance`：第 36 行。
- [assets/Scripts/TabletopFloatingCard.cs](assets/Scripts/TabletopFloatingCard.cs)
  - `Configure`：第 18 行。
  - `RetractTo`：第 29 行。
- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `ShowPurchasedDetails`：第 599 行。
  - `ClosePurchasedDetails`：第 649 行。

## 3.d 拿取、抽牌、移动与翻面

临时图像飞行、目标角度、延迟、翻面与起飞/落地回调；区分预览和真实提交。

- [assets/Scripts/TabletopMotion.cs](assets/Scripts/TabletopMotion.cs)
  - `Fly`：第 31 行。
  - `WhenFinished`：第 55 行。
  - `CompleteImmediately`：第 117 行。
  - `DiscardImmediately`：第 141 行。
- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `FlyToken`：第 1312 行。
  - `FlyCardToPlayer`：第 1329 行。
  - `AnimateMarketRefill`：第 1370 行。
  - `ReserveBlind`：第 1395 行。

## 4.a 主页与人数、开始、排行、关闭

主页菜单和排行榜入口，源项目支持 2/3/4 人筛选。

- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `BuildStartScreen`：第 769 行。
  - `ConfigurePlayerCount`：第 813 行。
  - `NewGame`：第 850 行。
  - `QuitGame`：第 680 行。
- [assets/Scripts/SplendorHistoryUi.cs](assets/Scripts/SplendorHistoryUi.cs)
  - `OpenRankings`：第 188 行。
  - `RefreshRankings`：第 204 行。

## 4.b 左下角设置、尺寸缩放与恢复默认

设置菜单须增加“尺寸缩放”按钮，面板仅保留公共缩放条与恢复默认尺寸；默认 65 寸 4K 实体大小，所有区域固定比例，放大止于碰撞。原菜单结构与碰撞求解供接入参考，详见尺寸缩放规范。

- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `BuildSettings`：第 520 行。
  - `ToggleSettings`：第 565 行。
  - `CloseSettings`：第 577 行。
  - `CancelOrUndo`：第 1100 行。
  - `ShowStartScreen`：第 828 行。
- [assets/Scripts/TabletopPhysicalLayout.cs](assets/Scripts/TabletopPhysicalLayout.cs)
  - `CollisionLimitedScale`：第 61 行。

## 4.c 个人撤销与确认

状态副本、普通预览撤销和暗抽锁定边界，保留原规则以便阅读。

- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `BuildPlayerSeats`：第 347 行。
  - `CaptureState`：第 691 行。
  - `RestoreState`：第 716 行。
  - `ConfirmPending`：第 1023 行。
  - `CancelCurrentAction`：第 1042 行。

## 4.d 终局计分与排行

计分表、姓名编辑和排序结构；发展牌/贵族计分与同分规则需要替换。

- [assets/Scripts/SplendorFinalScores.cs](assets/Scripts/SplendorFinalScores.cs)
  - `BuildFinalScoreUi`：第 15 行。
  - `ShowFinalScores`：第 39 行。
  - `BuildFinalScoreTable`：第 90 行。
  - `CommitFinalPlayerNames`：第 78 行。
- [assets/Scripts/SplendorMatchHistory.cs](assets/Scripts/SplendorMatchHistory.cs)
  - `Rank`：第 188 行。

## 4.e 历史保存与只读回放

JSON、临时文件刷盘与备份、快照跳转、只读保护和退出清理；不重播原动作动画。

- [assets/Scripts/SplendorMatchHistory.cs](assets/Scripts/SplendorMatchHistory.cs)
  - `Save`：第 126 行。
  - `Load`：第 153 行。
  - `TryLoad`：第 170 行。
- [assets/Scripts/SplendorHistoryUi.cs](assets/Scripts/SplendorHistoryUi.cs)
  - `BeginMatchRecording`：第 30 行。
  - `ExportHistoryState`：第 36 行。
  - `RecordReplayFrame`：第 52 行。
  - `ImportHistoryState`：第 62 行。
  - `SaveFinishedMatch`：第 88 行。
  - `OpenReplay`：第 238 行。
  - `SeekReplay`：第 259 行。
  - `RefreshHistoryReadOnlyState`：第 283 行。
  - `ResetHistoryViews`：第 311 行。

## 4.f 随机先手与顺时针行动

随机先手、座位映射及下一位玩家；15 分终局与收尾轮为 Splendor 规则。

- [assets/Scripts/SplendorGame.cs](assets/Scripts/SplendorGame.cs)
  - `NewGame`：第 850 行。
  - `GetPlayerAtSeat`：第 1844 行。
  - `EndTurn`：第 1511 行。

## 附加阅读

- [移植说明与需求差异](docs/TABLETOP_SOURCE_REFERENCE.md)
- [历史记录和回放说明](docs/SPLENDOR_HISTORY.md)
- [原布局和交互细节](docs/SPLENDOR_TABLETOP_LAYOUT.md)
- [65 寸 4K 默认尺寸、设置入口与尺寸缩放规范](docs/PHYSICAL_SCALE_4K.md)
- [回放验证源码](assets/Editor/SplendorHistoryValidation.cs)
- [整局行为验证源码](assets/Editor/SplendorPlayCheck.cs)

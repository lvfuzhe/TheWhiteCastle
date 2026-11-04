# 4K 默认实体尺寸与尺寸缩放规范

2026-11-04 更新：将校准替换为尺寸缩放，界面仅保留公共缩放条和恢复默认尺寸。此规范适用于后续移植项目；历史 Splendor 源码保留旧作者坐标，不代表已满足新增规范。通用模块为 [TabletopPhysicalLayout.cs](../assets/Scripts/TabletopPhysicalLayout.cs)，不依赖 Unity。

## 默认尺寸

实际 Canvas 参考尺寸为 `3840×2160`，默认按 65 英寸、16:9 有效显示区域计算。排除边框，不依赖系统 DPI。设对角线 `D` 英寸、画布 `W×H`：

```text
k = D × 25.4 / sqrt(W² + H²)
有效屏幕毫米尺寸 = (W × k, H × k)
画布单位 / mm = 1 / k
```

实体组件先按毫米尺寸排入全部版图、工具区、上下玩家排、间距和边缘工具条。只有完整桌面放不下时才统一缩小：

```text
fit = min(1, availableWidthMm / tableWidthMm, availableHeightMm / tableHeightMm)
默认组件尺寸 = 实体毫米尺寸 × 画布单位/mm × fit
默认位置和间距也乘 fit
```

组件尺寸可以来自实测、出版规格或有记录的推算。推算必须标注，不能把图片像素当成毫米。默认能放下则保持 1:1，不为填满屏幕自动放大。不同运行分辨率通过 CanvasScaler 等比映射，参考画布保持 4K。

## 尺寸操作

- 标题为 **尺寸缩放**，仅一个缩放条和 **恢复默认尺寸**，允许常规关闭按钮、只读当前百分比和当前上限。移除毫米 / 对角线输入、标尺、保存或应用按钮。
- 默认尺寸定义为 **100%**。手动公共系数 `zoom` 同时作用于主版图、个人版图、卡牌、骰子、棋子和所属工具区域。各自宽高比及区域之间的尺寸比固定；内部按钮、动画和碰撞框随之同步。
- `zoom` 围绕各区域**当前中心**改变尺寸，保留中心位置和旋转。不能把位置或间距一起扩大来避开碰撞。
- 允许放大超过 100%；上限是当前布局中任何区域将发生碰撞或越界前的最大有效值。检测包含实际旋转矩形、既有安全间距、固定工具条及屏幕边界，不能只用原始排版矩形或固定百分比。
- 区域中心和旋转固定时，正系数缩小应始终保留可放置性；据此可对实际碰撞谓词二分求上限。上界由画布与旋转区域几何推导，不人为限制为 100% / 200%。
- 用户移动或旋转区域后须重新计算可用上限；缩放弹窗锁住桌面操作时，可在每次打开时重算。缩放实时应用，不能出现一帧穿透或重叠。
- 恢复默认尺寸回到 `zoom=1`，尽量保留位置和旋转。若当前位置放不下默认尺寸，则先恢复默认布局。恢复布局也须重新限制当前缩放值。
- 自动保存单一尺寸系数，重新进入对局时按新布局上限限制。视觉操作不追加规则命令，不修改局面、撤销栈或回放帧。长按详情保留为辅助查看。

## 接入

`Arrange` / `UniformFit` 负责生成默认布局；移植项目保留各区域根节点的默认缩放，应用同一个 `zoom`，不要分别 Fit。示意：

```csharp
// 默认布局：65 寸毫米映射 + 整桌必要适配。
var result = TabletopPhysicalLayout.Arrange(new PhysicalDisplay(), playerCount,
    mainBoardMm, playerBlockIncludingUiMm, controlsMm, gapMm: 12, edgeMm: reservedEdgeMm);
// 将 placement 应用到区域；记录各区域默认 localScale。

// upper 由当前旋转区域在画布中的投影推导。
// CanPlace 临时将所有区域设为 defaultLocalScale * candidate，
// 使用与拖拽相同的碰撞 / 边界检测，然后在 finally 中恢复当前缩放。
double maximum = TabletopPhysicalLayout.CollisionLimitedScale(CanPlace, minimum, upper);
double zoom = Math.Max(minimum, Math.Min(requested, maximum));
// 只改所有根节点 localScale；不改 anchoredPosition 或 rotation。
```

Unity 项目可复用 `TabletopBoardGesture.IsPlacementValid()` 的旋转矩形 SAT 检测。固定工具栏加入同一阻挡集合；飞行图像起终点和尺寸从变换后的节点读取。游戏内实际接入示例位于姬路城项目的 `WhiteCastlePhysicalLayout.cs`，本参考包保留通用纯 C# 计算与接入规范。

## 验收

- 检查 Canvas 实际参考分辨率；2 / 3 / 4 人默认尺寸无重叠、不越界、顶部朝向正确。
- 默认放得下保持 1:1，放不下才统一适配；手动放大能超过 100%，在实际碰撞 / 屏幕边界处停止。
- 主版图、个人版图、卡牌、骰子及动画共用比例；缩放不移动中心、不改变角度。
- 分别移动区域靠近、移远和旋转，验证上限随几何改变；验证固定边缘工具栏也阻止放大。
- 验证恢复默认尺寸、碰撞情况下的布局恢复、自动保存，以及规则局面 / 历史帧不变。
- 区分自动几何检查、引擎运行与实体屏幕 / Android 设备实测。没有目标设备时不声称已完成实机验收。

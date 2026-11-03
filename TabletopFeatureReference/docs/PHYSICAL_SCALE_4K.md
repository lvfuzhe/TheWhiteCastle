# 4K 与实体尺寸规范

此规范是对历史源码快照的新增要求，适用于后续移植项目。原 Splendor 快照仍保留其历史 1920×1080 作者坐标，不能据此认定已达到实体 1:1。新增通用模块为 [TabletopPhysicalLayout.cs](../assets/Scripts/TabletopPhysicalLayout.cs)，不依赖 Unity，可独立测试。

## 先毫米，后画布单位

设有效对角线为 `D` 英寸，Canvas 参考尺寸为 `W×H = 3840×2160`：

```text
k = D × 25.4 / sqrt(W² + H²)
屏幕有效宽（mm）= W × k
屏幕有效高（mm）= H × k
画布单位 / mm = 1 / k
```

只使用有效显示区域，排除边框。65 寸是默认配置，不是从不可靠的系统 DPI 推测得到的尺寸；实际面板为 64.5 寸或用户有实测数据时必须允许校准。运行分辨率不同的同一块屏幕可由 CanvasScaler 等比映射，但 Canvas 参考分辨率保持 3840×2160。

组件尺寸来自实体测量或可信出版数据；只有像素图时，不得把图像像素直接当毫米或宣称其尺寸已实测。可以用已知卡牌等参照物推算，但必须记录来源、标为推算值并提供校准。

## 整桌统一缩小

先排入所有实体组件、工具栏、上下排玩家、边距和间距。计算这一布局的占用矩形，然后：

```text
s = min(1, availableWidthMm / tableWidthMm, availableHeightMm / tableHeightMm)
最终组件尺寸 = 实体毫米尺寸 × 画布单位/mm × s
最终位置和间距也乘同一个 s
```

禁止每个版图分别 Fit，也禁止把宽高各缩放一次。65 寸放得下则 `s=1`；75 寸等更大屏幕不自动将实体组件放大。动作中的临时图片、翻面、起终点和碰撞范围必须匹配实际变换后的同一比例。

长按查看属于明确的辅助放大模式，可以大于实物，但关闭后不改变桌面布局。100 mm 校准尺按当前屏幕配置计算，不乘 `s`，否则无法校准屏幕本身。

固定在屏幕边缘的状态栏、设置按钮等，也要先把它们的画布占用换算为毫米保留带；不能只计算中央实体版图而漏掉屏幕工具条。

## 接入示例

```csharp
var display = new PhysicalDisplay { diagonalInches = 65 };
canvasScaler.referenceResolution = new Vector2(3840, 2160);
canvasScaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
double edgeMm = Math.Max(12, chromeReservedCanvasUnits / display.UnitsPerMillimetre);
var result = TabletopPhysicalLayout.Arrange(display, playerCount,
    mainBoardMm, playerBlockIncludingUiMm, controlsMm, gapMm: 12, edgeMm: edgeMm);
float u = (float)(result.unitsPerMillimetre * result.fitScale);
// 使用 placement.x/y 和 placement.millimetres × u 设置真实区块。
// 若内部保留旧作者坐标，换算只作用于该区块的本地变换；
// 不能再把整张 4K 桌面放大两倍，也不能再次给实体图片乘一次缩放。
```

`Arrange` 提供主版图 + 工具区 + 上下玩家排的常用布置。其它区块组合可以自行计算完整占用矩形，再复用 `UniformFit`，仍只使用一个公共系数。

## 验收

- 检查 Canvas 的实际参考尺寸，不能只看 Windows 请求的输出分辨率。
- 用 100 mm 标尺在目标屏幕实测，记录有效对角线和校准值。
- 验证 2 / 3 / 4 人默认布局、顶排 180°、碰撞和屏幕边界。
- 65 寸正常尺寸保持 1:1；超大版图触发 `0<s<1`；75 寸不触发无必要的放大。
- 比较主版图、玩家版图、卡牌和骰子的世界坐标边长，确认公共比例相同；动画中也必须保持该比例。
- 分开记录自动几何验证和实体设备实测；无实体设备时不得将自动测试写成实机验收。

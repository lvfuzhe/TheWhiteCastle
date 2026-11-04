# 桌游功能参考源码包

依据《多人本地触控桌游需求说明》整理的现有 Splendor 源码参考，供其它桌游选择功能、阅读实现和自行修改。

## 从这里开始

1. 阅读 [原始需求](docs/LOCAL_MULTIPLAYER_TOUCH_REQUIREMENTS.md)。
2. 使用 [按需求编号生成的源码索引](FEATURE_INDEX.md) 查找功能文件与入口方法。
3. 阅读 [移植说明与需求差异](docs/TABLETOP_SOURCE_REFERENCE.md)，按目标桌游调整规则、数据、界面和资源。
4. 回放功能优先阅读 `SplendorMatchHistory.cs` 与 `SplendorHistoryUi.cs`。
5. 新项目必须遵循 [65 寸原生 4K 与尺寸缩放规范](docs/PHYSICAL_SCALE_4K.md)：默认先按实体尺寸布置，放不下才统一缩小；尺寸操作只保留公共缩放条和恢复默认尺寸。各区域固定尺寸比例、围绕当前位置缩放，放大受区域碰撞及边界限制。通用计算模块为 `TabletopPhysicalLayout.cs`。

## 包含内容

- 16 个运行时 C# 文件：布局、手势、碰撞、闪烁、长按、飞行/翻面、菜单、撤销/确认、计分、排行与回放。
- 5 个编辑器 C# 文件：构建、图标、资源导入和行为验证参考。
- 1 个 Shader 文件，及原项目的依赖与引擎版本参考。
- 需求、源码索引、移植说明、历史和布局说明。
- 原始来源及 SHA-256 清单，和可重新生成此包的脚本。

## 使用范围

历史源文件保持原始字节，保留 `Splendor` 类名、partial 类和原游戏规则；另新增独立的 `TabletopPhysicalLayout.cs`，不重构历史游戏规则。原 Splendor 的 1920×1080 作者坐标属于历史实现，新项目的实际参考 Canvas 应为 3840×2160。

本包不含场景、Prefab、材质资产、字体、卡牌数据和图片，也不包含用户记录或游戏安装包。应按功能参考和修改，完整运行原游戏仍需原工程的资源与场景。

目前的双指操作为连续旋转；碰撞为 UGUI 旋转矩形检测；长按展示取自已购牌；回放恢复状态快照且不会重播原动画。具体差异见移植说明。

`SplendorGame.cs`、`SplendorHistoryUi.cs`、`SplendorFinalScores.cs` 为同一 partial 类。回放及计分代码应结合完整调用关系阅读。

源项目的 Editor 脚本保留原场景路径、构建配置和验证流程；运行前应按目标项目调整。本次交付只验证打包结果，未重新执行引擎构建或游戏行为验证。

## 校验与重新生成

`MANIFEST.json` 记录来源和原文件哈希；`SHA256SUMS.txt` 覆盖除自身以外的全部包内文件。

在解压目录运行 `python scripts/package_tabletop_reference.py` 可重新生成此参考包；脚本需要 Python 3.10 或更高版本及标准库。

本包从当前工作区生成，因此文件哈希比单独的 Git HEAD 更准确地描述该源码快照。

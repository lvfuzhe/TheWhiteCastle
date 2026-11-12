# 验证记录

日期：2026-11-06（Asia/Shanghai）。

收益按钮图标更新验证：2026-11-10（Asia/Shanghai），重新执行原生构建、4K Player 交互检查和 APK 校验。

个人资源与自由行动入口更新：2026-11-10（Asia/Shanghai），原生检查覆盖获得 / 支付大名印图标、钱币与分数可见字形，以及自由行动在撤销左侧固定、展开 / 收起、全部合法兑换真实点击和撤销恢复。

全屏启动修复验证：2026-11-11（Asia/Shanghai），覆盖上次窗口退出的实际回归。先把既有显示偏好设为 1280×720 窗口，再不带全屏 / 分辨率参数启动：程序自动恢复无边框全屏，之后稳定；退出后再次启动，首次可见即全屏，且无重复恢复日志。此前只验证已保存全屏的启动情况，未覆盖引擎偏好覆盖默认值。开发机显示器并非 4K，4K 渲染仍通过独立原生渲染目标检查。

工位操作更新：2026-11-11（Asia/Shanghai），取骰 / 落骰 / 选择行动以明亮闪烁的版图工位操作；支付后行动同样从版图执行，操作栏不重复显示。10 类工位专项检查与完整四人局实际按钮回归通过，保留 220 帧记录。

骰子归位与叠放更新：2026-11-11（Asia/Shanghai），修正主版图和个人版图的工位中心，逐颗显示已放置骰子，第二颗使用错位、侧边与阴影。2 / 3 / 4 人专项检查和完整四人局回归通过；人工核对原生截图中第一颗居中及两颗重叠的立体层次。

桥梁补位更新：2026-11-11（Asia/Shanghai），取骰后保留空位，确定后中间骰子向取走的一侧平滑补位，另一端保持不动；只剩一颗时也按取骰侧归边。2 / 3 / 4 人逐次从左右取骰，覆盖所有剩余数量、空桥、75% 缩放 / 180° 旋转，以及确认撤销、保存 / 读回 / 回放。

个人操作区更新：2026-11-12（Asia/Shanghai），删除顶部状态栏，将操作区收为 13 mm 单行锚点；按钮不足一行时向玩家局部上方扩展，允许浮在其他模块之上。上下玩家 18 个收益选项自动排成三行，覆盖点选、旋转、75% 缩放、自由行动展开收起、设置弹窗层级和撤销；完整四人局回归通过，保留 220 帧记录。

颜色骰子板块归位：2026-11-12（Asia/Shanghai），公共版图卡牌旁的 13 个颜色标记及水井两个板块，改用 BGA 槽位中心坐标和 20 px 等比板块尺寸。逐项解析归档 CSS 的槽位 left / top 并加半块宽高，核对 15 个中心与既有规则行序一致；人工对比原生 4K 截图，房间标记覆盖各自印刷槽位中心。

## 已执行

| 检查 | 结果 |
| --- | --- |
| 独立 .NET 8 规则与物理布局回归 | PASS：74,200 项断言 |
| 完整规则模拟 | PASS：80 种子 × 2 / 3 / 4 人，共 240 局、37,795 次命令；非确定命令不能切换玩家、阶段、轮次或回合 |
| 设置随机性回归 | PASS：额外 300 种子，检查菱形槽、房间至少两色及颜色数量 |
| 迁移素材 | PASS：76 个原文件、73 张原图、142 张卡面、157 张组件、299 次像素裁切比对、372 个浏览页链接 |
| 团结引擎原生工程验证 | `WHITE_CASTLE_VALIDATION_OK` |
| Windows 64 位构建 | `WHITE_CASTLE_BUILD_OK` |
| Windows Player 运行检查 | `WHITE_CASTLE_SMOKE_OK`，220 帧记录 |
| Android ARM64 IL2CPP 构建 | `WHITE_CASTLE_ANDROID_BUILD_OK`，独立 APK |
| APK 完整性 / 清单 / 签名 | `WHITE_CASTLE_APK_VERIFIED`：ZIP CRC、包名、版本、minSdk 23、targetSdk 35、ARM64 IL2CPP 和 apksigner 验证通过 |
| 原生交互 | 默认区块无重叠、双指轻点转向、大幅拖动的边界 / 碰撞、实际选骰 / 落骰按钮、撤销均通过 |
| Windows 全屏启动 | 已保存窗口模式启动自动恢复全屏；已保存全屏启动无重复切换；通过实际窗口边界 / 边框和恢复日志检查。早期恢复只执行于 Windows 正式运行，独立截图检查保留其测试窗口 |
| 测试显示设置隔离 | `WHITE_CASTLE_DISPLAY_PREFS_PRESERVED`：完整 4K Player 检查前后全部既有 Screenmanager 显示偏好完全一致，测试脚本用 `finally` 恢复，避免窗口测试影响正式启动 |
| 界面清理 | 首页规则速览及底部宣传文字、游戏页右侧规则 / 尺寸入口及底部尺寸说明已移除；人工核对首页和四人桌面截图，尺寸缩放由设置进入 |
| 65 寸原生 4K 物理布局 | 2 / 3 / 4 人默认保持 1:1；尺寸滑块控制所有区域，主版图 / 卡牌共用比例，中心和旋转不变 |
| 尺寸缩放 | 单一滑块与恢复默认；超过 100% 的放大受区域碰撞限制；移近 / 移远 / 旋转改变上限；边界停止、恢复、保存及规则状态不变 |
| BGA 式个人面板 | 顶部状态文字及背景条已删除，保留操作按钮；版图取骰 / 落骰 / 执行动作、栏内收益选择与撤销 / 确认通过完整四人局实际按钮验证；钱币 / 红扇子分数位于大名印右侧，姓名位于右上角旗帜区域 |
| 4K 文字渲染 | PASS：Noto Sans CJK TextMeshPro 动态 SDFAA 多图集、界面字符覆盖和字体重新加载检查；所有代码生成的 UI 文字已替换，运行时检查无旧版 Text 组件 |
| 4K 截图验收 | PASS：3840×2160 RenderTexture 直接绘制并读回；核对首页、2 / 3 / 4 人、顶部玩家、75% 缩放、终局和回放截图尺寸及文字细节，无插值放大 |
| 正常显示与可选提示 | 桥梁骰子关闭状态调色，不可选按钮保留正常颜色 / 透明度，合法骰子及辅助操作通过闪烁边框标记 |
| 版图工位操作 | `WHITE_CASTLE_WORKSTATION_OK` 覆盖 10 类场景：成员选择、园丁、武士、家臣晋升、领地、白底行动、大名恩惠、骰子板块、支付后行动及混合顺序。合法目标金色亮面 / 边框随时间闪烁，所选对象青色；原图无文字按钮覆盖，主要行动未出现在辅助栏。75% 缩放下实际射线命中、执行、撤销、再次点击取消及局面 / 历史一致性通过 |
| 骰子居中与叠放 | `WHITE_CASTLE_DICE_STACK_OK`：2 / 3 / 4 人实际落骰；第一颗正面居中，3 / 4 人两颗分别绘制并正确排序，侧边 / 投影和 16 mm 正面比例一致。动画直接落到新骰面，静态副本落地前隐藏；个人工位居中、2 人普通工位禁止叠放、75% 缩放、180° 旋转、保存 / 读回 / 回放及撤销后保留第一颗通过 |
| 卡旁颜色板块居中 | 13 个房间标记与两个水井板块的中心、尺寸及行序与归档 BGA 槽位一致；一层三行、二层两行不再依赖卡牌中心偏移，水井可选位置与实际板块共用中心 / 尺寸。原生 4K 截图核对印刷槽位中心，公共缩放及旋转沿用版图变换 |
| 桥梁确认后补位 | `WHITE_CASTLE_BRIDGE_OK`：2 / 3 / 4 人交替取左右骰，确认前的剩余骰不移位；确认后中间骰平滑补位、原另一端固定、剩余一颗归指定边，多个中间骰等距排列。确认只增加规则确认帧；移动结束后可选骰高亮恢复；撤销 / 存档 / 回放保留取骰空位与正确方向 |
| 顶部玩家收益按钮 | 操作区已移除滚动与所有 Mask，收益按钮完整显示；2 / 3 / 4 人起始选择、旋转 180° 的顶部收益按钮实际射线命中检查通过 |
| 多行浮动操作按钮 | `WHITE_CASTLE_ACTION_ROWS_OK`：上下座位各 18 项收益自动向上排成三行，固定自由行动 / 撤销 / 确定的位置不变；所有合法按钮无裁切、无横向滚动、无相互重叠，覆盖其他模块仍可命中；随个人区域移动 / 旋转 / 缩放，设置遮罩优先，收益执行与撤销恢复正确 |
| 起始选牌浮层 | 44×68 mm 卡牌在当前玩家区域正上方、按同一朝向弹出；显隐不改局面或帧数；旋转 / 移动 / 缩放跟随及卡面真实点击命中通过 |
| 灯笼卡牌归位 | 所有初始资源卡翻面进入对应资源背面；#1 / #4 / #7 另有独立钱币 / 大名印 / 分数敕令卡，各保留两张，其他起始卡各一张；家臣晋升旧牌排在其后。保持整体右移一张卡牌宽度、Unity `+90°` 等效方向及 BGA 56px 步进；核对每张具体背面、数量、可见性、旋转和坐标 |
| 起始敕令专项回归 | PASS：真实选牌按钮覆盖全部 9 张资源卡，先移除其他组合后再选最后一项；上下座位及 75% 缩放下动画起点、尺寸、方向正确；动画中撤销清除卡牌与临时节点；#1 / #4 / #7 的 JSON 保存 / 读回和只读回放保留两张；人工核对三组原生 4K 截图，两类收益图标均露出 |
| 显式确定后交接 | 起始选牌、普通回合、轮末园丁收益均须确定；收益未完不可确定，待确定时可兑换，重新加载快照保持等待；仍为每人九次落骰 |
| 栏内自由兑换 | 固定入口位于撤销左侧，点击后在同一栏展开所有合法 trade 选项，再次点击收起；上下座位核对所有合法按钮真实射线命中，四种兑换执行后资源扣增、未打开弹窗、未换玩家，撤销恢复原局面和帧数；显隐不改局面、帧数或固定入口位置 |
| 个人资源显示 | 大名印数量与左上实物印章图标逐枚一致，获得 / 支付 / 撤销 / 读档 / 回放同步；钱币与分数采用独立数字底，运行时核对实际 TMP 可见字形、无溢出，并人工核对原生截图中的零值与非零数量 |
| BGA 收益按钮图标 | 起始收益、任意资源选择、组合收益和自由兑换使用原版资源 / 行动图标及数量；按内容测量按钮宽度，检查图标与文字未越界、数字未截断、图标不拦截点击；上下座位、75% 缩放、完整四人局实际按钮与原生 4K 截图通过 |
| 参考框架扩展 | 15 组功能、16 个运行时源码；参考 ZIP、索引、清单、哈希验证通过 |
| 原生持久化与回放 | 完整四人局、JSON 保存 / 读回、终局计分、跳步、只读保护通过 |

构建和运行的最终日志未发现 C# 编译错误、缺失图片或运行异常。

本次开发机显示器为 1920×1080，普通窗口高度受到桌面限制，故烟测使用独立的真实 4K 渲染目标；测试 Canvas 与指针射线使用同一相机，正文、字号、区域尺寸、旋转、Mask 和 SDF 材质保持实际 UI。正式运行仍使用原生 4K 全屏 Canvas。该检查验证 4K 像素输出，不代表已完成实体屏幕或 Android 实机验收。

连续通过确定按钮保存时发现 Mono 在 Windows 上替换已有备份可能失败，已改为刷盘后重命名并保留 / 恢复前一份存档；实际按钮推进整局验证中未再出现保存失败。另模拟重命名中断、只剩备份文件，历史列表仍能发现并读回完整 220 帧。引擎对递归 `Effect.children` 类型仍有序列化深度提示，规则快照、保存读回和回放检查通过。

## 产物

- `Builds/Windows/TheWhiteCastle.exe`：Windows 入口，需保持同目录数据文件完整。
- `Builds/Android/TheWhiteCastle.apk`：Android 6.0+ / ARM64 安装测试包，使用本地调试密钥签名。
- `Builds/Android/verification.json`、`TheWhiteCastle.apk.sha256`：APK 校验结果与 SHA-256。
- `Builds/Validation/unity-android-build.log`：Android 原生构建日志。
- `Builds/Validation/unity-build.log`：原生验证与构建日志。
- `Builds/Validation/player-smoke.log`：原生运行日志。
- `Builds/Validation/startup-saved-windowed.log`、`startup-relaunch-fullscreen.log`、`startup-window-result.json`：保存窗口偏好后正常启动、全屏再次启动的日志与实际窗口边界采样结果。
- `Builds/Validation/smoke-result.txt`：运行检查结果。
- `Builds/Validation/home.png`、`draft-2/3/4.png`、`table-2/3/4.png`、`scores.png`、`replay.png`：3840×2160 原生截图，用于检查界面和字体边缘。
- `Builds/Validation/table-4-scaled.png`、`size-scaling.png`、`physical-layout-*.json`：尺寸缩放截图 / 几何结果。
- `Builds/Validation/draft-top.png`、`draft-top-rewards.png`：顶部玩家起始选牌浮层及收益按钮显示检查。
- `Builds/Validation/inline-exchanges-top.png`：顶部玩家在个人操作栏内兑换并等待确定。
- `Builds/Validation/free-actions-expanded-top.png`、`free-actions-expanded-bottom.png`：固定的自由行动入口、展开后的合法兑换和当前大名印 / 钱币显示。
- `Builds/Validation/workstation-principal-choice.png`、`workstation-courtier.png`、`workstation-tile-any.png`、`workstation-pay.png`、`workstation-die-placement.png`：原生 4K 工位闪烁、行动选择和落骰目标截图。
- `Builds/Validation/dice-centered-2/3/4.png`、`dice-personal-centered.png`、`dice-stack-3/4.png`：原生 4K 单骰居中、个人工位和双骰叠放截图。
- `Builds/Validation/bridge-before-confirm-2/3/4.png`、`bridge-after-confirm-2/3/4.png`、`bridge-single-left-3.png`、`bridge-single-right-2/4.png`：原生 4K 确认前空位、确认后补位及单颗归边截图。
- `Builds/Validation/action-rows-top.png`、`action-rows-bottom.png`：原生 4K 顶部状态栏移除、三行按钮向上扩展及覆盖版图显示截图。
- `Builds/Validation/color-tiles-before-detail.png`、`color-tiles-after-detail.png`：原生 4K 卡旁颜色标记修复前后局部对比。
- `Builds/Validation/reward-resource-choices-top.png`、`reward-resource-choices-bottom.png`：上下玩家个人操作栏中的 BGA 资源图标、数量及实际选择按钮。
- `Builds/Validation/lantern-start-1.png`、`lantern-start-4.png`、`lantern-start-7.png`：三种起始资源与额外敕令同时叠放的原生 4K 截图。
- `TabletopFeatureReference/Builds/Reference/TabletopFeatureReference.zip`：加入 4K 物理尺寸规范的可分发参考包。
- `Builds/Validation/History/`：隔离测试存档，不使用正式玩家存档。

`Builds/`、引擎缓存、临时参考页和测试中间文件均在 `.gitignore` 中。

## 未执行

Android 实机运行、65 / 75 寸实体触控桌验收。当前可玩范围为基础版 2–4 人，未启用 Matcha、Promo 和单人规则。

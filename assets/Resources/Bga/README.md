# 姬路城（The White Castle）BGA 素材

抓取日期：2026-11-02（Asia/Shanghai）。BGA 游戏 ID：`2242`，资源版本：`260825-0951`。

双击 [`index.html`](index.html) 可以离线浏览、搜索并筛选素材；点击图片可打开原始尺寸。

## 收录范围

已下载该版本游戏 CSS / JavaScript 引用的全部 **51 张游戏图片**，以及游戏介绍页媒体清单中的 **22 张宣传图片**，共 **73 张原始图片**，下载失败数为 **0**。包含基础版、Matcha 扩展、Promo、单人模式、棋盘、玩家面板、骰子、棋子、图标、背景和宣传图。

按 BGA CSS 中的编号及图集位置导出 **142 张卡面图片**：108 个正面、34 个背面或敕令图。此数量统计图片文件，**不代表 142 张实体卡牌**；共用卡背单独保存，单人卡的正反面分别保存。原始卡面上的运行时文字（例如 BGA 叠加的起始资源卡编号）不写入图片，编号保留在文件名和索引中。

| 卡牌类型 | 基础版正面 | Matcha 正面 | Promo 正面 |
| --- | ---: | ---: | ---: |
| 大名 `daimyo` | 9 | 3 | 1 |
| 花园 `garden` | 10 | 6 | 2 |
| 管家 `steward` | 15 | 3 | 0 |
| 外交官 `diplomat` | 12 | 3 | 0 |
| 起始资源 `starting-resources` | 9 | 3 | 0 |
| 起始行动 `starting-action` | 3 | 1 | 0 |
| 书法 `calligraphy` | 0 | 8 | 0 |
| 插花 `flower` | 0 | 8 | 0 |
| 单人 `solo` | 9 | 3 | 0 |
| 正面合计 | 67 | 38 | 3 |

另外保存基础版的 3 张敕令图；它们按 BGA 的卡背图集定义列为 `decree/*-back.png`。卡背合计：基础版 18 张、Matcha 16 张。基础版起始资源图集有一个透明空位，已按 BGA CSS 排除，不作为卡牌导出。

另导出 **157 张组件图片**：12 张骰子板块、28 张庭院板块正反面、20 张茶仪板块正反面、8 张睡莲板块、24 张棋子、33 张图标、24 个骰面、8 张玩家面板。

## 目录

- `original/img/`：原始游戏图片，保持 BGA 的文件名与基础版 / `matcha/` / `promo/` 目录。
- `cards/{base,matcha,promo}/`：按卡牌类型和 BGA 编号保存的独立 PNG 图片。
- `components/{base,matcha,promo}/`：独立棋子、图标、骰面、板块和玩家面板。
- `media/`：游戏介绍页的全部媒体原图，含 10 种语言的标题图及 7 张展示照片。
- `previews/cards-*.jpg`：各版本所有卡面的缩略总览，仅用于核对，原尺寸卡面在 `cards/`。
- `sources/`：公开游戏介绍页、游戏元数据、用于确定素材与坐标的原始 CSS / JavaScript。
- `manifest.json`：每个原始下载文件的来源 URL、尺寸、字节数、SHA-256、抓取版本与汇总。
- `cards.json`、`components.json`：每张导出图片的类型、来源图集、裁切边界、尺寸与 SHA-256；卡牌索引保留 BGA `type` / `type_arg`。
- `verification.json`：最近一次完整性核对结果。

独立图片使用图集中的原始像素，不放大、不重绘；PNG 的透明通道保留。原图的部分尺寸不能整除格数，裁切使用相邻共享的舍入边界，避免越界、间隙或一像素重叠。跨卡牌共用的卡背不推测配对关系，索引保留 BGA 的卡背类别。

## 再次抓取

在项目根目录运行，需要 Python 3.10+、Pillow 和 `curl`（Windows 自带 `curl.exe`）：

```powershell
python -m pip install -r tools/requirements.txt
python tools/fetch_bga_assets.py
```

默认复用已经下载的文件。刷新公开版本元数据并重新下载：

```powershell
python tools/fetch_bga_assets.py --refresh
```

不联网，使用已有素材重新导出卡面、组件和浏览页：

```powershell
python tools/fetch_bga_assets.py --offline
python tools/verify_bga_assets.py
```

来源游戏页：<https://en.boardgamearena.com/gamepanel?game=thewhitecastle>。下载范围限定于此游戏公开页面所引用的资源和媒体清单，不包括账号专属数据或 BGA 平台通用资源。

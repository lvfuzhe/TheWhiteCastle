"""Archive public BGA White Castle assets and export their CSS-defined sprites."""

from __future__ import annotations

import argparse
from collections import Counter
from concurrent.futures import ThreadPoolExecutor, as_completed
from datetime import datetime, timezone
import hashlib
import html
import json
import math
from pathlib import Path
import re
import shutil
import subprocess
from urllib.parse import urljoin, urlparse

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "assets" / "Resources" / "Bga"
SOURCES = OUT / "sources"
GAME = "thewhitecastle"
PANEL = f"https://en.boardgamearena.com/gamepanel?game={GAME}"
URL_RE = re.compile(r"url\([\"']?([^\)\"']+)")
ATTR_RE = re.compile(r'\[([\w-]+)=(?:"([^"]+)"|([^\]]+))\]')


def dump(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def download(url, path, *, image=False, refresh=False):
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.is_file() and path.stat().st_size and not refresh:
        if image:
            with Image.open(path) as im:
                im.verify()
        return
    temp = path.with_name(path.name + ".part")
    cmd = [
        "curl.exe" if shutil.which("curl.exe") else "curl", "--fail", "--silent",
        "--show-error", "--location", "--compressed", "--user-agent", "Mozilla/5.0",
        "--connect-timeout", "10", "--max-time", "90", "--retry", "2",
        "--retry-delay", "2", "--output", str(temp), url,
    ]
    result = subprocess.run(cmd, capture_output=True, text=True, timeout=300)
    if result.returncode:
        temp.unlink(missing_ok=True)
        raise RuntimeError(f"{url}: {result.stderr.strip()}")
    if image:
        with Image.open(temp) as im:
            im.verify()
    temp.replace(path)


def metadata(refresh=False):
    panel = SOURCES / "gamepanel.html"
    download(PANEL, panel, refresh=refresh)
    text = panel.read_text(encoding="utf-8")
    match = re.search(r"globalUserInfos\s*=\s*", text)
    if not match:
        raise RuntimeError("Public game panel did not expose game metadata")
    info = json.JSONDecoder().raw_decode(text[match.end():])[0]
    game = next(g for g in info["game_list"] if g["name"] == GAME)
    dump(SOURCES / "game-metadata.json", game)
    return game


def read_rules(css):
    rules = []
    for match in re.finditer(r"([^{}]+)\{([^{}]*)\}", css):
        selector, body = match.groups()
        properties = {}
        for declaration in body.split(";"):
            if ":" in declaration:
                key, value = declaration.split(":", 1)
                properties[key.strip()] = value.strip()
        for item in selector.split(","):
            rules.append((item.strip(), properties))
    return rules


def scope(path):
    return "matcha" if "/matcha/" in path else "promo" if "/promo/" in path else "base"


def original_record(path, url, kind):
    record = {
        "path": path.relative_to(OUT).as_posix(), "url": url, "kind": kind,
        "bytes": path.stat().st_size, "sha256": sha256(path),
    }
    if kind == "image":
        with Image.open(path) as im:
            record.update(width=im.width, height=im.height, format=im.format)
    return record


def harvest(game, workers, refresh=False):
    base = f"https://x.boardgamearena.net/data/themereleases/current/games/{GAME}/{game['version']}/"
    originals = [original_record(SOURCES / "gamepanel.html", PANEL, "source")]
    for ext in ("css", "js"):
        name = f"{GAME}.{ext}"
        download(base + name, SOURCES / name, refresh=refresh)
        originals.append(original_record(SOURCES / name, base + name, "source"))
    css = (SOURCES / f"{GAME}.css").read_text("utf-8")
    js = (SOURCES / f"{GAME}.js").read_text("utf-8")
    refs = set(URL_RE.findall(css))
    refs.update(re.findall(r"/?img/[\w./-]+\.(?:png|jpg|jpeg|webp|svg|gif|mp3|ogg|woff2?|ttf)", js))
    jobs = [(urljoin(base, ref.lstrip("/")), OUT / "original" / ref.lstrip("/")) for ref in sorted(refs)]
    # Public game-panel media are separate from the in-game asset bundle.
    media = game["media"]
    for category, values in media.items():
        entries = enumerate(values) if isinstance(values, list) else values.items()
        for key, stamp in entries:
            ext = "jpg" if category in ("display", "banner") else "png"
            ref = f"{category}/{key}.{ext}"
            jobs.append((f"https://x.boardgamearena.net/data/gamemedia/{GAME}/{ref}?h={stamp}", OUT / "media" / ref))
    errors = []
    with ThreadPoolExecutor(max_workers=workers) as pool:
        pending = {pool.submit(download, url, path, image=True, refresh=refresh): (url, path) for url, path in jobs}
        for future in as_completed(pending):
            url, path = pending[future]
            try:
                future.result()
                record = original_record(path, url, "image")
                record["scope"] = scope(url) if "/games/" in url else "media"
                originals.append(record)
                print(f"OK {record['path']} {record['width']}x{record['height']}", flush=True)
            except Exception as exc:
                errors.append({"url": url, "path": path.relative_to(OUT).as_posix(), "error": str(exc)})
                print(f"FAILED {url}: {exc}", flush=True)
    return base, css, originals, errors


def attrs(selector):
    return {m.group(1): m.group(2) or m.group(3) for m in ATTR_RE.finditer(selector)}


def resolve_style(rules, cls, element_attrs, extra_classes=()):
    matched = []
    element_classes = {cls, *extra_classes}
    for index, (selector, props) in enumerate(rules):
        if not selector.startswith("." + cls) or any(c in selector for c in " >:+~"):
            continue
        required_classes = set(re.findall(r"\.([\w-]+)", re.sub(r"\[[^\]]*\]", "", selector)))
        if not required_classes.issubset(element_classes):
            continue
        required_attrs = attrs(selector)
        if any(element_attrs.get(k) != v for k, v in required_attrs.items()):
            continue
        matched.append((len(required_attrs) + len(required_classes), index, selector, props))
    style = {}
    applied = []
    for specificity, index, selector, props in sorted(matched):
        applied.append(selector)
        for key, value in props.items():
            if key == "background-position":
                parts = value.split()
                style["background-position-x"] = parts[0]
                style["background-position-y"] = parts[1] if len(parts) > 1 else "50%"
            else:
                style[key] = value
    return style, applied


def crop_box(source_size, columns, rows, position_x="0", position_y="0"):
    def cell_index(value, count):
        if value == "0":
            return 0
        if not value.endswith("%"):
            raise RuntimeError(f"Unsupported sprite position {value}")
        coordinate = (count - 1) * float(value.rstrip("%")) / 100
        if abs(coordinate - round(coordinate)) > .001:
            raise RuntimeError(f"Sprite position is not aligned to its grid: {value}, {count}")
        return round(coordinate)
    col = cell_index(position_x, columns)
    row = cell_index(position_y, rows)
    width, height = source_size
    # Shared rounded boundaries prevent a one-pixel gap or overlap on odd-sized atlases.
    return (round(col * width / columns), round(row * height / rows),
            round((col + 1) * width / columns), round((row + 1) * height / rows))


def export_catalog(css):
    """Evaluate the simple, explicit sprite CSS cascade, retaining BGA type IDs."""
    rules = read_rules(css)
    definitions = []
    classes = ["twc-main-card-art", "twc-daimyo-card-art", "twc-garden-card-art", "twc-solo-card-art"]
    candidates = set()
    for cls in classes:
        for selector, props in rules:
            if not selector.startswith("." + cls) or any(c in selector for c in " >:+~"):
                continue
            a = attrs(selector)
            if cls == "twc-main-card-art" and "data-type" in a:
                if "data-type-arg" in a:
                    side = a.get("data-side", "back")
                    candidates.add((cls, a["data-type"], a["data-type-arg"], side))
            elif cls in ("twc-daimyo-card-art", "twc-garden-card-art") and "data-type" in a:
                candidates.add((cls, a["data-type"], "", "front"))
            elif cls == "twc-solo-card-art" and "data-type" in a:
                for side in ("front", "back"):
                    candidates.add((cls, a["data-type"], "", side))
    # Shared backs need no data-type-arg in BGA's CSS.
    for typ in ("starting-action", "steward", "diplomat"):
        candidates.add(("twc-main-card-art", typ, "", "back"))
    for cls, typ, arg, side in sorted(candidates):
        element_attrs = {"data-type": typ, "data-side": side, "data-type-arg": arg}
        style, applied = resolve_style(rules, cls, element_attrs, (side,) if cls == "twc-solo-card-art" else ())
        image_match = URL_RE.search(style.get("background-image", ""))
        if not image_match:
            raise RuntimeError(f"No image resolved for {(cls, typ, arg, side)}")
        ref = image_match.group(1)
        image_path = OUT / "original" / ref
        size = style.get("background-size", "100%")
        with Image.open(image_path) as source:
            # CSS background-size is atlas width relative to one card's width.
            if size == "cover":
                columns, rows = 1, 1
                width, height = source.size
            else:
                columns = round(float(size.split()[0].rstrip("%")) / 100)
                width = source.width / columns
                landscape = cls in ("twc-daimyo-card-art", "twc-garden-card-art")
                ratio = (93 / 60.10834) if landscape else (60.10834 / 93)
                estimated_height = width / ratio
                rows = round(source.height / estimated_height)
                if rows < 1 or abs(source.height / rows - estimated_height) > max(3, estimated_height * .025):
                    raise RuntimeError(f"Cannot infer card grid for {ref}: {source.size}, columns={columns}")
                height = source.height / rows
            box = crop_box(source.size, columns, rows, style.get("background-position-x", "0"), style.get("background-position-y", "0"))
            if box[2] > source.width or box[3] > source.height:
                raise RuntimeError(f"Out of bounds sprite: {ref} {box}")
            family = {"twc-main-card-art": typ, "twc-daimyo-card-art": "daimyo", "twc-garden-card-art": "garden", "twc-solo-card-art": "solo"}[cls]
            ident = arg if cls == "twc-main-card-art" else typ
            ident = f"{int(ident):02d}" if ident.isdigit() else ident or "shared"
            name = f"{ident}-{side}.png"
            target = OUT / "cards" / scope(ref) / family / name
            target.parent.mkdir(parents=True, exist_ok=True)
            source.crop(box).save(target)
        definitions.append({
            "path": target.relative_to(OUT).as_posix(), "scope": scope(ref), "family": family,
            "type": typ, "type_arg": arg or None, "side": side,
            "source": image_path.relative_to(OUT).as_posix(), "crop": list(box),
            "grid": [columns, rows], "width": box[2] - box[0], "height": box[3] - box[1],
            "sha256": sha256(target), "selectors": applied,
        })
    return sorted(definitions, key=lambda item: item["path"])


def export_components(css):
    rules = read_rules(css)
    definitions = []
    candidates = []
    classes = {
        "twc-die-tile-art": "die-tiles", "twc-yard-tile-art": "yard-tiles",
        "twc-ceremony-tile-art": "ceremony-tiles", "twc-water-lily-tile-art": "water-lily-tiles",
        "twc-player-piece-art": "pieces", "twc-icon-art": "icons", "twc-dice-icon": "dice",
    }
    for cls, family in classes.items():
        types = sorted({attrs(sel)["data-type"] for sel, _ in rules
                        if sel.startswith("." + cls + "[") and "data-type" in attrs(sel)})
        for typ in types:
            if family == "pieces":
                variants = [(name, {"data-color": color}) for name, color in
                            [("red", "#df2a20"), ("blue", "#5e96d0"), ("yellow", "#e4b54c"), ("green", "#0a9e36")]]
            elif family == "dice":
                variants = [(str(number), {"data-side": str(number)}) for number in range(1, 7)]
            elif family in ("yard-tiles", "ceremony-tiles"):
                variants = [(side, {"data-side": side}) for side in ("front", "back")]
            else:
                variants = [("", {})]
            for suffix, extra in variants:
                style, selectors = resolve_style(rules, cls, {"data-type": typ, **extra})
                ref = URL_RE.search(style["background-image"]).group(1)
                size = style["background-size"].split()
                columns = round(float(size[0].rstrip("%")) / 100)
                if len(size) > 1 and size[1].endswith("%"):
                    rows = round(float(size[1].rstrip("%")) / 100)
                else:
                    with Image.open(OUT / "original" / ref) as im:
                        rows = {"die-tiles": 1 if "/promo/" in ref else 2,
                                "yard-tiles": 2, "ceremony-tiles": 2,
                                "water-lily-tiles": 1, "pieces": 1,
                                "dice": 1 if "/matcha/" in ref else 3}[family]
                ident = f"{int(typ):02d}" if typ.isdigit() else typ
                filename = ident + ("-" + suffix if suffix else "") + ".png"
                candidates.append((ref, family, filename, columns, rows,
                                   style.get("background-position-x", "0"), style.get("background-position-y", "0"), selectors))
    for variant in ("base", "matcha"):
        ref = "img/" + ("matcha/" if variant == "matcha" else "") + "twc-player-boards.png"
        for name, px, py in [("blue", "0", "0"), ("green", "100%", "0"), ("yellow", "0", "100%"), ("red", "100%", "100%")]:
            candidates.append((ref, "player-boards", name + ".png", 2, 2, px, py, []))
    for ref, family, filename, columns, rows, px, py, selectors in candidates:
        source_path = OUT / "original" / ref
        target = OUT / "components" / scope(ref) / family / filename
        target.parent.mkdir(parents=True, exist_ok=True)
        with Image.open(source_path) as source:
            box = crop_box(source.size, columns, rows, px, py)
            if box[0] < 0 or box[1] < 0 or box[2] > source.width or box[3] > source.height:
                raise RuntimeError(f"Out of bounds component: {ref} {box}")
            source.crop(box).save(target)
        definitions.append({"path": target.relative_to(OUT).as_posix(), "scope": scope(ref), "family": family,
                            "source": source_path.relative_to(OUT).as_posix(), "crop": list(box),
                            "grid": [columns, rows], "width": box[2] - box[0], "height": box[3] - box[1],
                            "sha256": sha256(target), "selectors": selectors})
    return sorted(definitions, key=lambda item: item["path"])


def create_gallery(manifest, cards, components):
    labels = {
        "base": "基础版", "matcha": "Matcha 扩展", "promo": "Promo", "media": "宣传素材",
        "daimyo": "大名卡", "garden": "花园卡", "calligraphy": "书法卡", "flower": "插花卡",
        "decree": "敕令卡", "diplomat": "外交官卡", "steward": "管家卡", "solo": "单人卡",
        "starting-action": "起始行动卡", "starting-resources": "起始资源卡",
        "die-tiles": "骰子板块", "yard-tiles": "庭院板块", "ceremony-tiles": "茶仪板块",
        "water-lily-tiles": "睡莲板块", "pieces": "棋子", "icons": "图标", "dice": "骰子",
        "player-boards": "玩家面板",
    }
    groups = [("卡牌", cards), ("组件", components), ("原始素材", [r for r in manifest["originals"] if r["kind"] == "image"])]
    figures = []
    for group, entries in groups:
        for entry in entries:
            path = entry["path"]
            family = labels.get(entry.get("family", ""), Path(path).parent.name)
            scope_label = labels.get(entry.get("scope", ""), "")
            caption = f"{scope_label} · {family} · {Path(path).stem}"
            side = {"front": "正面", "back": "背面"}.get(entry.get("side"), "")
            figures.append(f'<figure data-group="{group}" data-scope="{entry.get("scope", "")}" data-side="{entry.get("side", "")}" data-search="{html.escape(caption + " " + path, quote=True)}">'
                           f'<a href="{path}" target="_blank" rel="noopener"><img src="{path}" loading="lazy" alt="{html.escape(caption, quote=True)}"></a>'
                           f'<figcaption>{html.escape(caption)}<small>{side} {entry["width"]} × {entry["height"]}</small><code>{path}</code></figcaption></figure>')
    summary = manifest["summary"]
    page = '''<!doctype html>
<html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>姬路城 · BGA 素材目录</title><style>
body{margin:0;background:#f4f2ec;color:#242824;font:15px/1.6 system-ui,sans-serif}header,main{max-width:1450px;margin:auto;padding:24px}h1{margin:0;font-size:28px}p{margin:8px 0}nav{display:flex;gap:12px;flex-wrap:wrap;margin-top:20px}input,select{padding:9px 12px;border:1px solid #aab2ab;border-radius:4px;background:white;font:inherit}input{min-width:240px}#gallery{display:grid;grid-template-columns:repeat(auto-fill,minmax(210px,1fr));gap:18px}figure{margin:0;padding:14px;background:white;border:1px solid #dadcd5;border-radius:5px;min-width:0}figure[hidden]{display:none}figure a{display:flex;align-items:center;justify-content:center;height:260px;background:repeating-conic-gradient(#f2f2ee 0% 25%,#e5e7e2 0% 50%) 50%/18px 18px}img{max-width:100%;max-height:260px;object-fit:contain}figcaption{margin-top:10px}small,code{display:block;color:#5b645c}code{font-size:11px;overflow-wrap:anywhere}a{color:#315844}footer{padding:24px}#count{font-variant-numeric:tabular-nums}
</style><header><h1>姬路城 · BGA 素材目录</h1>
<p>基础版 / Matcha / Promo · BGA 版本 __VERSION__</p>
<p>__ORIGINALS__ 张原始图片，__CARDS__ 张卡面图片（含正反面），__COMPONENTS__ 张组件图片。保留原始分辨率。</p>
<p><a href="manifest.json">来源与校验清单</a> · <a href="cards.json">卡牌索引</a> · <a href="components.json">组件索引</a> · <a href="README.md">说明</a></p>
<nav><select id="group" aria-label="素材类别"><option>卡牌</option><option>组件</option><option>原始素材</option><option value="">全部类别</option></select>
<select id="scope" aria-label="版本"><option value="">全部版本</option><option value="base">基础版</option><option value="matcha">Matcha 扩展</option><option value="promo">Promo</option><option value="media">宣传素材</option></select>
<select id="side" aria-label="卡面"><option value="">正反面</option><option value="front">正面</option><option value="back">背面</option></select>
<input id="search" placeholder="搜索类别、编号、文件名" aria-label="搜索素材"></nav><p id="count" aria-live="polite"></p></header>
<main id="gallery">__FIGURES__</main><footer>单击图片打开原始尺寸。共用卡背单独列出；卡面图片数不是实体卡牌数量。透明图未添加背景。</footer>
<script>
const items=Array.from(document.querySelectorAll('figure'));
const fields=['group','scope','side','search'].map(id=>document.getElementById(id));
function filter(){const [group,scope,side,query]=fields.map(e=>e.value.toLowerCase().trim());let visible=0;for(const item of items){const d=item.dataset;item.hidden=!!((group&&d.group!==group)||(scope&&d.scope!==scope)||(side&&d.side!==side)||(query&&!d.search.toLowerCase().includes(query)));if(!item.hidden)visible++;}document.getElementById('count').textContent=`当前显示 ${visible} 项`;}
fields.forEach(e=>e.addEventListener('input',filter));filter();
</script></html>'''
    for key, value in {"__VERSION__": manifest["version"], "__ORIGINALS__": summary["original_images"],
                       "__CARDS__": len(cards), "__COMPONENTS__": len(components), "__FIGURES__": "\n".join(figures)}.items():
        page = page.replace(key, str(value))
    (OUT / "index.html").write_text(page, encoding="utf-8")
    # Contact sheets allow checking every crop without executing page scripts.
    previews = OUT / "previews"
    previews.mkdir(exist_ok=True)
    for variant in ("base", "matcha", "promo"):
        entries = [card for card in cards if card["scope"] == variant]
        cols, cell_width, cell_height = 8, 174, 262
        sheet = Image.new("RGB", (cols * cell_width, math.ceil(len(entries) / cols) * cell_height + 42), "#eae7df")
        draw = ImageDraw.Draw(sheet)
        font = ImageFont.truetype("C:/Windows/Fonts/arial.ttf", 12) if Path("C:/Windows/Fonts/arial.ttf").exists() else ImageFont.load_default()
        draw.text((12, 10), f"The White Castle / {variant} / {len(entries)} card faces", fill="#222222", font=font)
        for index, entry in enumerate(entries):
            x, y = (index % cols) * cell_width + 8, (index // cols) * cell_height + 42
            with Image.open(OUT / entry["path"]) as original:
                thumb = original.convert("RGBA")
                thumb.thumbnail((cell_width - 16, cell_height - 42), Image.Resampling.LANCZOS)
                sheet.paste(thumb, (x + (cell_width - 16 - thumb.width) // 2, y), thumb)
            draw.text((x, y + cell_height - 39), entry["family"], fill="#222222", font=font)
            draw.text((x, y + cell_height - 23), Path(entry["path"]).stem, fill="#555555", font=font)
        sheet.save(previews / f"cards-{variant}.jpg", quality=92)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--refresh", action="store_true", help="refresh public game metadata")
    parser.add_argument("--offline", action="store_true", help="re-export downloaded sources without network")
    parser.add_argument("--workers", type=int, default=4)
    args = parser.parse_args()
    SOURCES.mkdir(parents=True, exist_ok=True)
    if args.offline:
        manifest = json.loads((OUT / "manifest.json").read_text("utf-8"))
        css = (SOURCES / f"{GAME}.css").read_text("utf-8")
    else:
        game = metadata(args.refresh)
        previous_path = OUT / "manifest.json"
        previous = json.loads(previous_path.read_text("utf-8")) if previous_path.exists() else {}
        refresh_assets = args.refresh or bool(previous and previous.get("version") != game["version"])
        base, css, originals, errors = harvest(game, args.workers, refresh_assets)
        manifest = {
            "game": GAME, "bga_game_id": game["id"], "version": game["version"],
            "retrieved_at": datetime.now(timezone.utc).isoformat(), "game_panel": PANEL,
            "asset_base_url": base, "originals": sorted(originals, key=lambda x: x["path"]),
            "download_errors": errors,
        }
        dump(OUT / "manifest.json", manifest)
        if any("/games/" in error["url"] for error in errors):
            raise SystemExit("In-game downloads failed; fix downloads before splitting cards.")
    cards = export_catalog(css)
    components = export_components(css)
    dump(OUT / "cards.json", cards)
    dump(OUT / "components.json", components)
    manifest["summary"] = {
        "original_files": len(manifest["originals"]), "original_images": sum(r["kind"] == "image" for r in manifest["originals"]),
        "in_game_images": sum(r["kind"] == "image" and r["scope"] != "media" for r in manifest["originals"]),
        "media_images": sum(r["kind"] == "image" and r["scope"] == "media" for r in manifest["originals"]),
        "card_images": len(cards), "cards_by_scope": dict(Counter(c["scope"] for c in cards)),
        "cards_by_family": dict(Counter(c["family"] for c in cards)),
        "component_images": len(components), "components_by_family": dict(Counter(c["family"] for c in components)),
        "card_fronts": sum(c["side"] == "front" for c in cards),
        "card_backs": sum(c["side"] == "back" for c in cards),
    }
    dump(OUT / "manifest.json", manifest)
    create_gallery(manifest, cards, components)
    print(json.dumps(manifest["summary"], ensure_ascii=False, indent=2), flush=True)


if __name__ == "__main__":
    main()

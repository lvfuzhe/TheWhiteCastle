"""Verify archive coverage, file hashes, and every exported sprite against its atlas."""

from datetime import datetime, timezone
import json

from PIL import Image

from fetch_bga_assets import OUT, URL_RE, dump, sha256


def main():
    manifest = json.loads((OUT / "manifest.json").read_text("utf-8"))
    cards = json.loads((OUT / "cards.json").read_text("utf-8"))
    components = json.loads((OUT / "components.json").read_text("utf-8"))
    problems = []
    if manifest["download_errors"]:
        problems.append({"downloads": manifest["download_errors"]})
    originals = manifest["originals"]
    for item in originals + cards + components:
        path = OUT / item["path"]
        try:
            if sha256(path) != item["sha256"]:
                raise ValueError("SHA-256 differs from manifest")
            if "width" in item:
                with Image.open(path) as im:
                    im.load()
                    if list(im.size) != [item["width"], item["height"]]:
                        raise ValueError("Image dimensions differ from manifest")
            if "source" in item:
                with Image.open(OUT / item["source"]) as atlas, Image.open(path) as sprite:
                    expected = atlas.crop(tuple(item["crop"])).convert("RGBA")
                    if sprite.convert("RGBA").tobytes() != expected.tobytes():
                        raise ValueError("Exported pixels differ from original crop")
        except Exception as exc:
            problems.append({"path": item["path"], "error": str(exc)})
    paths = [item["path"] for item in cards + components]
    if len(paths) != len(set(paths)):
        problems.append("Duplicate exported paths")
    css = (OUT / "sources/thewhitecastle.css").read_text("utf-8")
    css_refs = set(URL_RE.findall(css))
    available = {item["path"] for item in originals}
    for ref in css_refs:
        if "original/" + ref not in available:
            problems.append({"missing_css_reference": ref})
    # Compare the index to all explicit public CSS card IDs, not a guessed deck size.
    import re
    from fetch_bga_assets import attrs, read_rules
    js = (OUT / "sources/thewhitecastle.js").read_text("utf-8")
    js_refs = {ref.lstrip("/") for ref in re.findall(r"/?img/[\w./-]+\.(?:png|jpg|jpeg|webp|svg|gif|mp3|ogg|woff2?|ttf)", js)}
    for ref in js_refs:
        if "original/" + ref not in available:
            problems.append({"missing_javascript_reference": ref})
    metadata = json.loads((OUT / "sources/game-metadata.json").read_text("utf-8"))
    media_refs = set()
    for category, values in metadata["media"].items():
        keys = range(len(values)) if isinstance(values, list) else values.keys()
        for key in keys:
            ext = "jpg" if category in ("display", "banner") else "png"
            ref = f"media/{category}/{key}.{ext}"
            media_refs.add(ref)
            if ref not in available:
                problems.append({"missing_game_panel_media": ref})
    represented = {(c["family"], str(c["type_arg"]) if c["type_arg"] else str(c["type"]), c["side"]) for c in cards}
    selector_count = 0
    for selector, properties in read_rules(css):
        a = attrs(selector)
        if selector.startswith(".twc-main-card-art") and "data-type-arg" in a:
            key = (a["data-type"], a["data-type-arg"], a.get("data-side", "back"))
        elif selector.startswith(".twc-daimyo-card-art") and "data-type" in a:
            key = ("daimyo", a["data-type"], "front")
        elif selector.startswith(".twc-garden-card-art") and "data-type" in a:
            key = ("garden", a["data-type"], "front")
        elif selector.startswith(".twc-solo-card-art") and "data-type" in a:
            for side in ("front", "back"):
                if ("solo", a["data-type"], side) not in represented:
                    problems.append({"missing_card_selector": selector, "side": side})
            selector_count += 1
            continue
        else:
            continue
        selector_count += 1
        if key not in represented:
            problems.append({"missing_card_selector": selector})
    indexed = set(paths)
    on_disk = {p.relative_to(OUT).as_posix() for folder in ("cards", "components") for p in (OUT / folder).rglob("*.png")}
    if indexed != on_disk:
        problems.append({"unindexed_exports": sorted(on_disk - indexed), "missing_exports": sorted(indexed - on_disk)})
    gallery = (OUT / "index.html").read_text("utf-8")
    gallery_refs = re.findall(r'<img src="([^"]+)"', gallery)
    if len(gallery_refs) != manifest["summary"]["original_images"] + len(cards) + len(components):
        problems.append("Gallery item count differs from image indexes")
    for ref in gallery_refs:
        if not (OUT / ref).is_file():
            problems.append({"broken_gallery_image": ref})
    report = {
        "verified_at": datetime.now(timezone.utc).isoformat(), "version": manifest["version"],
        "passed": not problems, "original_files_verified": len(originals),
        "original_images_verified": manifest["summary"]["original_images"],
        "css_image_references_verified": len(css_refs), "card_selectors_verified": selector_count,
        "javascript_image_references_verified": len(js_refs), "game_panel_media_verified": len(media_refs),
        "card_images_verified": len(cards), "component_images_verified": len(components),
        "exact_pixel_crops_verified": len(cards) + len(components), "gallery_images_verified": len(gallery_refs),
        "checks": ["download completeness", "original and export SHA-256", "full image decoding",
                   "image dimensions", "exact original crop pixels including alpha", "CSS card ID coverage",
                   "CSS and JavaScript image reference coverage", "game panel media coverage",
                   "unique and exhaustive export paths", "local gallery image links"],
        "problems": problems,
    }
    dump(OUT / "verification.json", report)
    print(json.dumps(report, ensure_ascii=False, indent=2), flush=True)
    raise SystemExit(0 if not problems else 1)


if __name__ == "__main__":
    main()

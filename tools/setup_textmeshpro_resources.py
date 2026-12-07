"""Install Unity's bundled TextMeshPro essential assets with their original GUIDs."""

from __future__ import annotations

import argparse
import io
from pathlib import Path, PurePosixPath
import re
import tarfile


def desktop_sprite_metadata(data: bytes) -> bytes:
    data = re.sub(
        rb"(?m)^  - serializedVersion: \d+\r?\n    buildTarget: Android\r?\n(?:    [^\r\n]*\r?\n)*",
        b"",
        data,
    )
    return re.sub(rb"(?m)^    androidETC2FallbackOverride: [^\r\n]*\r?\n", b"", data)


def essential_archive(root: Path, editor: Path | None) -> bytes:
    cached = root / "Library/PackageCache/com.unity.textmeshpro@3.0.9/Package Resources/TMP Essential Resources.unitypackage"
    if cached.is_file():
        return cached.read_bytes()
    if editor is None:
        raise FileNotFoundError("Unity TextMeshPro 3.0.9 is not in PackageCache; pass the editor path")
    editor_dir = editor.resolve().parent
    resources = editor_dir.parent / "Resources" if editor_dir.name == "MacOS" else editor_dir / "Data/Resources"
    package_root = resources / "PackageManager/Editor"
    bundles = sorted(package_root.glob("com.unity.textmeshpro-*.tgz"))
    if not bundles:
        raise FileNotFoundError("The selected Unity installation does not bundle TextMeshPro")
    with tarfile.open(bundles[-1], "r:gz") as bundle:
        member = next((item for item in bundle.getmembers()
                       if item.isfile() and item.name.endswith("/Package Resources/TMP Essential Resources.unitypackage")), None)
        if member is None:
            raise FileNotFoundError("TextMeshPro package has no essential resources archive")
        stream = bundle.extractfile(member)
        if stream is None:
            raise FileNotFoundError("Unable to read TextMeshPro essential resources")
        return stream.read()


def install(root: Path, payload: bytes) -> tuple[int, int]:
    asset_root = next((path for path in root.iterdir() if path.is_dir() and path.name.lower() == "assets"), None)
    if asset_root is None:
        raise FileNotFoundError("Unity project's Assets directory was not found")

    written = skipped = 0
    with tarfile.open(fileobj=io.BytesIO(payload), mode="r:gz") as package:
        records = [member for member in package.getmembers()
                   if member.isfile() and member.name.endswith("/pathname")]
        for record in records:
            guid_folder = record.name.rsplit("/", 1)[0]
            relative = package.extractfile(record).read().decode("utf-8").strip()
            parts = PurePosixPath(relative).parts
            if not parts or parts[0].lower() != "assets" or ".." in parts:
                raise ValueError(f"Unexpected Unity asset path: {relative}")
            target = asset_root.joinpath(*parts[1:])
            target.parent.mkdir(parents=True, exist_ok=True)
            for suffix, output in (("asset", target), ("asset.meta", Path(str(target) + ".meta"))):
                try:
                    member = package.getmember(guid_folder + "/" + suffix)
                except KeyError:
                    continue
                source = package.extractfile(member)
                if source is None:
                    continue
                data = source.read()
                if suffix == "asset.meta" and relative == "Assets/TextMesh Pro/Sprites/EmojiOne.png":
                    desktop_data = desktop_sprite_metadata(data)
                    if output.is_file() and output.read_bytes() == data and data != desktop_data:
                        output.write_bytes(desktop_data)
                        written += 1
                        continue
                    data = desktop_data
                if output.is_file():
                    if output.read_bytes() != data:
                        if (relative == "Assets/TextMesh Pro/Resources/TMP Settings.asset"
                                and suffix == "asset"):
                            meta = Path(str(output) + ".meta")
                            try:
                                expected_meta = package.extractfile(package.getmember(guid_folder + "/asset.meta"))
                            except KeyError:
                                expected_meta = None
                            if (expected_meta is not None and meta.is_file()
                                    and meta.read_bytes() == expected_meta.read()):
                                skipped += 1
                                continue
                        raise FileExistsError(f"Refusing to replace a different project asset: {output}")
                    skipped += 1
                else:
                    output.write_bytes(data)
                    written += 1
    return written, skipped


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--editor", type=Path, help="Unity/Tuanjie Editor executable")
    args = parser.parse_args()
    created, unchanged = install(args.root.resolve(), essential_archive(args.root.resolve(), args.editor))
    print(f"TextMeshPro essential assets installed: {created} files created, {unchanged} already present.")


if __name__ == "__main__":
    main()

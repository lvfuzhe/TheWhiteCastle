"""Validate or build the game. With no target, build for the host OS."""

import argparse
from pathlib import Path
import subprocess
import sys

from setup_textmeshpro_resources import essential_archive, install


HOST_TARGETS = {"darwin": "Mac", "win32": "Windows"}
TARGETS = {
    "Mac": ("BuildMac", "unity-mac-build.log", "WHITE_CASTLE_MAC_BUILD_OK"),
    "Windows": ("BuildWindows", "unity-build.log", "WHITE_CASTLE_BUILD_OK"),
    "Android": ("BuildAndroid", "unity-android-build.log", "WHITE_CASTLE_ANDROID_BUILD_OK"),
    "Validate": ("Validate", "unity-build.log", "WHITE_CASTLE_VALIDATION_OK"),
}


def default_editor(root: Path):
    if sys.platform == "win32":
        return Path(r"C:\Program Files\Tuanjie 2022.3.61t14\Editor\Tuanjie.exe")
    if sys.platform == "darwin":
        version = (root / "ProjectSettings/ProjectVersion.txt").read_text().splitlines()[0].split()[-1]
        install_root = Path("/Applications/Tuanjie")
        executable = Path("Tuanjie.app/Contents/MacOS/Tuanjie")
        editors = [install_root / executable, install_root / "Hub/Editor" / version / executable]
        return next((path for path in editors if path.is_file()), editors[0])
    return None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target", choices=TARGETS, default=HOST_TARGETS.get(sys.platform))
    parser.add_argument("--editor", type=Path, help="Path to the Tuanjie editor executable")
    args = parser.parse_args()
    if args.target is None:
        parser.error("No default build target for this host. Pass --target.")
    root = Path(__file__).resolve().parents[1]
    editor = args.editor or default_editor(root)
    if editor is None or not editor.is_file():
        parser.error(f"Tuanjie editor not found at {editor}. Pass --editor.")
    editor = editor.resolve()

    created, unchanged = install(root, essential_archive(root, editor))
    print(f"TextMeshPro essential assets installed: {created} files created, {unchanged} already present.", flush=True)

    method, log_name, marker = TARGETS[args.target]
    output = root / "Builds/Validation"
    output.mkdir(parents=True, exist_ok=True)
    log = output / log_name
    command = [str(editor), "-batchmode", "-nographics", "-projectPath", str(root),
               "-executeMethod", f"WhiteCastle.Editor.WhiteCastleProject.{method}",
               "-quit", "-logFile", str(log)]
    if args.target == "Android":
        command.extend(("-buildTarget", "Android"))
    result = subprocess.run(command, cwd=root)
    if result.returncode or not log.is_file() or marker not in log.read_text(encoding="utf-8", errors="replace"):
        sys.exit(f"{args.target} failed. See {log}")
    print(f"Success: {args.target}. Log: {log}")


if __name__ == "__main__":
    main()

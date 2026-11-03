"""Fetch the Android toolchain pinned by Tuanjie 2022.3.61t14's module manifest.

Downloads stay under ignored Builds/Toolchain. No SDK binaries or licenses are
added to the source repository. Uses only official Tuanjie / Google endpoints.
"""
from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path
import os
import shutil
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[1]
CACHE = ROOT / "Builds" / "Toolchain"
GOOGLE = "https://dl.google.com/android/repository/"
PACKAGES = [
    ("ndk", GOOGLE + "android-ndk-r23b-windows.zip", "NDK", True),
    ("jdk", "https://download.tuanjie.cn/download_tuanjie/open-jdk/open-jdk-win-x64/"
     "jdk11.0.14.1-1_85218201fea144521d643808d167605d6d46cd4fe44ee4001991a3a4b76fdd64.zip", "OpenJDK", True),
    ("commandline", GOOGLE + "commandlinetools-win-8092744_latest.zip", "SDK/cmdline-tools/6.0", True),
    ("platformtools", GOOGLE + "platform-tools_r32.0.0-windows.zip", "SDK/platform-tools", True),
    ("buildtools", GOOGLE + "build-tools_r34-windows.zip", "SDK/build-tools/34.0.0", True),
    ("platform35", GOOGLE + "platform-35_r01.zip", "SDK/platforms/android-35", True),
]


def download(package):
    name, url, _, _ = package
    destination = CACHE / (name + ".zip")
    if destination.is_file() and zipfile.is_zipfile(destination):
        print(f"Cached: {name}", flush=True)
        return package, destination
    temporary = destination.with_suffix(".part")
    result = subprocess.run(["curl.exe", "-f", "-L", "-s", "-S", "--connect-timeout", "20",
                             "--max-time", "1800", "--retry", "3", "-C", "-", "-o", str(temporary), url])
    if result.returncode:
        raise RuntimeError(f"Download failed: {name} (curl {result.returncode})")
    if not zipfile.is_zipfile(temporary):
        raise RuntimeError(f"Invalid ZIP: {name}")
    temporary.replace(destination)
    print(f"Downloaded: {name} ({destination.stat().st_size / 1048576:.1f} MiB)", flush=True)
    return package, destination


def install(package, archive, android):
    name, _, relative, strip = package
    destination = android / relative
    destination.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(archive) as zipped:
        files = [info for info in zipped.infolist() if not info.is_dir()]
        roots = {info.filename.split("/")[0] for info in files}
        prefix = next(iter(roots)) + "/" if strip and len(roots) == 1 else ""
        for info in files:
            relative_name = info.filename[len(prefix):] if prefix else info.filename
            target = (destination / relative_name).resolve()
            if not target.is_relative_to(destination.resolve()):
                raise RuntimeError(f"Unsafe archive path: {info.filename}")
            target.parent.mkdir(parents=True, exist_ok=True)
            with zipped.open(info) as source, target.open("wb") as output:
                shutil.copyfileobj(source, output, length=1024 * 1024)
    print(f"Installed: {name} -> {destination}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine-path", type=Path, default=Path("C:/Program Files/Tuanjie 2022.3.61t14"))
    parser.add_argument("--download-only", action="store_true")
    parser.add_argument("--toolchain-path", type=Path, default=CACHE / "Installed",
                        help="Writable SDK / NDK / JDK directory; engine installation is left unchanged.")
    parser.add_argument("--accept-licenses", action="store_true", help="Accept Android SDK licenses via sdkmanager.")
    args = parser.parse_args()
    CACHE.mkdir(parents=True, exist_ok=True)
    module = args.engine_path / "Editor/Data/PlaybackEngines/AndroidPlayer/UnityEditor.Android.Extensions.dll"
    if not args.download_only and not module.is_file():
        parser.error("Install the matching Android Build Support module through Tuanjie Hub first.")
    android = args.toolchain_path.resolve()
    with ThreadPoolExecutor(max_workers=6) as pool:
        for future in as_completed([pool.submit(download, package) for package in PACKAGES]):
            package, path = future.result()
            if not args.download_only:
                install(package, path, android)
    if not args.download_only:
        required = ["OpenJDK/bin/java.exe", "NDK/ndk-build.cmd", "SDK/platform-tools/adb.exe",
                    "SDK/build-tools/34.0.0/apksigner.bat", "SDK/platforms/android-35/android.jar"]
        for relative in required:
            if not (android / relative).is_file():
                raise RuntimeError(f"Toolchain incomplete: {relative}")
        environment = os.environ.copy()
        environment["JAVA_HOME"] = str(android / "OpenJDK")
        if args.accept_licenses:
            log_path = CACHE / "licenses.log"
            with log_path.open("w", encoding="utf-8") as log:
                subprocess.run([str(android / "SDK/cmdline-tools/6.0/bin/sdkmanager.bat"),
                                "--sdk_root=" + str(android / "SDK"), "--licenses"],
                               input="y\n" * 100, text=True, env=environment, stdout=log, stderr=subprocess.STDOUT, check=True)
            print(f"SDK licenses accepted; log: {log_path}", flush=True)
        print("ANDROID_TOOLCHAIN_OK", flush=True)


if __name__ == "__main__":
    main()

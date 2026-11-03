"""Check APK integrity, manifest, ARM64 IL2CPP payload and Android signature."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("apk", nargs="?", type=Path, default=ROOT / "Builds/Android/TheWhiteCastle.apk")
    parser.add_argument("--tools-root", type=Path, default=ROOT / "Builds/Toolchain/Installed")
    args = parser.parse_args()
    apk = args.apk.resolve()
    tools = args.tools_root.resolve()
    build_tools = tools / "SDK/build-tools/34.0.0"
    environment = os.environ.copy()
    environment["JAVA_HOME"] = str(tools / "OpenJDK")
    if not apk.is_file():
        raise SystemExit(f"APK missing: {apk}")
    with zipfile.ZipFile(apk) as archive:
        broken = archive.testzip()
        if broken:
            raise SystemExit(f"APK CRC failure: {broken}")
        names = archive.namelist()
        if "AndroidManifest.xml" not in names or "lib/arm64-v8a/libil2cpp.so" not in names:
            raise SystemExit("Android manifest or ARM64 IL2CPP library is missing")
        abis = sorted({name.split("/")[1] for name in names if name.startswith("lib/") and name.endswith(".so")})
    badging = subprocess.run([str(build_tools / "aapt.exe"), "dump", "badging", str(apk)],
                             capture_output=True, text=True, encoding="utf-8", check=True).stdout
    manifest = {}
    for key, pattern in {
        "package": r"package: name='([^']+)'",
        "version_code": r"versionCode='([^']+)'",
        "version_name": r"versionName='([^']+)'",
        "min_sdk": r"sdkVersion:'([^']+)'",
        "target_sdk": r"targetSdkVersion:'([^']+)'",
        "launch_activity": r"launchable-activity: name='([^']+)'",
    }.items():
        found = re.search(pattern, badging)
        if not found:
            raise SystemExit(f"APK manifest field missing: {key}")
        manifest[key] = found.group(1)
    expected = {"package": "com.tabletop.thewhitecastle", "version_code": "1", "version_name": "1.0.0", "min_sdk": "23", "target_sdk": "35"}
    if any(manifest[key] != value for key, value in expected.items()) or abis != ["arm64-v8a"]:
        raise SystemExit(f"Unexpected APK configuration: {manifest}, {abis}")
    signature = subprocess.run([str(build_tools / "apksigner.bat"), "verify", "--verbose", "--print-certs", str(apk)],
                               env=environment, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if signature.returncode:
        raise SystemExit("APK signature verification failed:\n" + signature.stdout + signature.stderr)
    fingerprint = re.search(r"certificate SHA-256 digest: ([0-9a-f]+)", signature.stdout, re.IGNORECASE)
    digest = hashlib.sha256()
    with apk.open("rb") as stream:
        for block in iter(lambda: stream.read(8 * 1024 * 1024), b""):
            digest.update(block)
    report = {"passed": True, "apk": str(apk.relative_to(ROOT)), "bytes": apk.stat().st_size,
              "sha256": digest.hexdigest(), "manifest": manifest, "abis": abis,
              "zip_crc_passed": True, "signature_verified": True,
              "certificate_sha256": fingerprint.group(1) if fingerprint else None,
              "device_runtime_tested": False}
    report_path = apk.parent / "verification.json"
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    (apk.parent / (apk.name + ".sha256")).write_text(digest.hexdigest() + "  " + apk.name + "\n", encoding="ascii")
    print(json.dumps(report, ensure_ascii=False, indent=2))
    print("WHITE_CASTLE_APK_VERIFIED")


if __name__ == "__main__":
    main()

"""Export existing tabletop feature sources as a documented reference ZIP."""

from __future__ import annotations

import argparse
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import posixpath
import re
import subprocess
import tempfile
import zipfile


ROOT = Path(__file__).resolve().parents[1]
PACKAGE = "TabletopFeatureReference"
GAME = "assets/Scripts/SplendorGame.cs"
HISTORY = "assets/Scripts/SplendorHistoryUi.cs"
STORE = "assets/Scripts/SplendorMatchHistory.cs"

# Each entry maps an original requirement to existing declarations. No game code
# is extracted, renamed or rewritten: full source files keep their dependencies.
FEATURES = [
    ("1", "运行环境、4K 显示与平台", [
        (GAME, ["private void Awake(", "private void BuildInterface("]),
        ("assets/Editor/SplendorBuild.cs", ["private static void Configure(", "public static void BuildWindows(", "public static void BuildAndroid("]),
    ], "Windows 4K 全屏、Android 横屏、多点触控、逻辑画布及构建设置；硬件适配需目标项目验证。"),
    ("1.a", "65 寸原生 4K 画布与尺寸缩放", [
        ("assets/Scripts/TabletopPhysicalLayout.cs", ["public static double UniformFit(", "public static PhysicalLayoutResult Arrange(", "public static double CollisionLimitedScale("]),
    ], "3840×2160、65 寸屏上的真实卡牌和版图大小为默认 100%；主版图、个人版图、卡牌等尺寸比例固定，以当前位置的区域碰撞和屏幕边界限制放大。"),
    ("2.a", "2/3/4 人默认布局与顶部朝向", [
        (GAME, ["private void BuildPlayerSeats(", "private void LayoutPlayerRows(", "private int GetPlayerAtSeat(", "private void ResetTableLayout("]),
    ], "上下两排按人数居中，顶部默认 180°；保留玩家身份和座位的对应关系。"),
    ("2.b", "区块拖拽与碰撞", [
        ("assets/Scripts/TabletopBoardGesture.cs", ["public void Configure(", "public void SetBlockers(", "private void MovePointer(", "public bool IsPlacementValid(", "private static bool OverlapOnAxes("]),
        (GAME, ["private void ConfigureBoardCollisions("]),
    ], "源实现使用旋转矩形碰撞和小步位移，未使用物理 Collider。"),
    ("2.c", "个人版图双指旋转", [
        ("assets/Scripts/TabletopBoardGesture.cs", ["private void BeginPointer(", "private void MovePointer(", "public void ConfigureRelay(", "public void SetInputSuspended("]),
    ], "当前为双指连续旋转手势；需求中的两指点击固定角度旋转需目标项目另行调整。"),
    ("3.a", "可执行行动明亮闪烁", [
        ("assets/Scripts/TabletopTokenPulse.cs", ["public void Configure(", "public void SetAvailable("]),
        (GAME, ["private void RefreshBankAvailability(", "private void RefreshMarketPurchaseGlow("]),
    ], "闪烁表现与合法性判断分开，目标项目替换可执行行动条件。"),
    ("3.b", "当前行动玩家版图闪烁", [
        ("assets/Scripts/TabletopBoardPulse.cs", ["public void Configure(", "public void SetActive("]),
        (GAME, ["private void RefreshActionText("]),
    ], "按当前玩家、终局、弹窗状态控制个人版图光晕。"),
    ("3.c", "长按弹出与收回", [
        ("assets/Scripts/TabletopLongPress.cs", ["public void Configure(", "private void Advance("]),
        ("assets/Scripts/TabletopFloatingCard.cs", ["public void Configure(", "public void RetractTo("]),
        (GAME, ["private void ShowPurchasedDetails(", "private void ClosePurchasedDetails("]),
    ], "0.55 秒长按已购牌区域后浮出，释放收回；隐藏区的数据与可见性需按目标规则替换。"),
    ("3.d", "拿取、抽牌、移动与翻面", [
        ("assets/Scripts/TabletopMotion.cs", ["public void Fly(", "public void WhenFinished(", "public void CompleteImmediately(", "public void DiscardImmediately("]),
        (GAME, ["private void FlyToken(", "private void FlyCardToPlayer(", "private void AnimateMarketRefill(", "private void ReserveBlind("]),
    ], "临时图像飞行、目标角度、延迟、翻面与起飞/落地回调；区分预览和真实提交。"),
    ("4.a", "主页与人数、开始、排行、关闭", [
        (GAME, ["private void BuildStartScreen(", "private void ConfigurePlayerCount(", "private void NewGame(", "private void QuitGame("]),
        (HISTORY, ["private void OpenRankings(", "private void RefreshRankings("]),
    ], "主页菜单和排行榜入口，源项目支持 2/3/4 人筛选。"),
    ("4.b", "左下角设置、尺寸缩放与恢复默认", [
        (GAME, ["private void BuildSettings(", "private void ToggleSettings(", "private void CloseSettings(", "private void CancelOrUndo(", "private void ShowStartScreen("]),
        ("assets/Scripts/TabletopPhysicalLayout.cs", ["public static double CollisionLimitedScale("]),
    ], "设置菜单须增加“尺寸缩放”按钮，面板仅保留公共缩放条与恢复默认尺寸；默认 65 寸 4K 实体大小，所有区域固定比例，放大止于碰撞。原菜单结构与碰撞求解供接入参考，详见尺寸缩放规范。"),
    ("4.c", "个人撤销与确认", [
        (GAME, ["private void BuildPlayerSeats(", "private GameSnapshot CaptureState(", "private void RestoreState(", "private void ConfirmPending(", "private void CancelCurrentAction("]),
    ], "状态副本、普通预览撤销和暗抽锁定边界，保留原规则以便阅读。"),
    ("4.d", "终局计分与排行", [
        ("assets/Scripts/SplendorFinalScores.cs", ["private void BuildFinalScoreUi(", "private void ShowFinalScores(", "private void BuildFinalScoreTable(", "private void CommitFinalPlayerNames("]),
        (STORE, ["public static List<SplendorRankingEntry> Rank("]),
    ], "计分表、姓名编辑和排序结构；发展牌/贵族计分与同分规则需要替换。"),
    ("4.e", "历史保存与只读回放", [
        (STORE, ["public void Save(", "public List<SplendorMatchRecord> Load(", "private static bool TryLoad("]),
        (HISTORY, ["private void BeginMatchRecording(", "private SplendorHistoryState ExportHistoryState(", "private void RecordReplayFrame(", "private void ImportHistoryState(", "private void SaveFinishedMatch(", "private void OpenReplay(", "private void SeekReplay(", "private void RefreshHistoryReadOnlyState(", "private void ResetHistoryViews("]),
    ], "JSON、临时文件刷盘与备份、快照跳转、只读保护和退出清理；不重播原动作动画。"),
    ("4.f", "随机先手与顺时针行动", [
        (GAME, ["private void NewGame(", "private int GetPlayerAtSeat(", "private void EndTurn("]),
    ], "随机先手、座位映射及下一位玩家；15 分终局与收尾轮为 Splendor 规则。"),
]

GUIDE = "docs/TABLETOP_SOURCE_REFERENCE.md"
DOCUMENTS = [
    "docs/LOCAL_MULTIPLAYER_TOUCH_REQUIREMENTS.md",
    "docs/SPLENDOR_HISTORY.md",
    "docs/SPLENDOR_TABLETOP_LAYOUT.md",
    "docs/PHYSICAL_SCALE_4K.md",
    GUIDE,
]
CONFIGURATION = ["Packages/manifest.json", "ProjectSettings/ProjectVersion.txt"]
PACKAGER = "scripts/package_tabletop_reference.py"


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def declaration_line(data: bytes, declaration: str) -> int:
    # Fail rather than publish a stale or ambiguous function index.
    lines = data.decode("utf-8-sig").splitlines()
    matches = [i for i, line in enumerate(lines, 1) if line.lstrip().startswith(declaration)]
    if len(matches) != 1:
        raise ValueError(f"Expected one declaration for {declaration!r}; found {len(matches)}")
    return matches[0]


def feature_index(payloads: dict[str, bytes]) -> bytes:
    lines = [
        "# 按需求定位功能源码", "",
        "编号对应原始需求的章节与条目。文件链接指向包内原始完整源码；行号针对本次快照生成。", "",
        "| 需求编号 | 功能 | 当前实现 |", "| --- | --- | --- |",
    ]
    lines.extend(f"| {code} | {title} | {note} |" for code, title, _, note in FEATURES)
    for code, title, sources, note in FEATURES:
        lines.extend(["", f"## {code} {title}", "", note, ""])
        for path, declarations in sources:
            lines.append(f"- [{path}]({path})")
            for declaration in declarations:
                line = declaration_line(payloads[path], declaration)
                method = declaration.split("(", 1)[0].rsplit(" ", 1)[-1]
                lines.append(f"  - `{method}`：第 {line} 行。")
    lines.extend(["", "## 附加阅读", "",
        f"- [移植说明与需求差异]({GUIDE})",
        "- [历史记录和回放说明](docs/SPLENDOR_HISTORY.md)",
        "- [原布局和交互细节](docs/SPLENDOR_TABLETOP_LAYOUT.md)",
        "- [65 寸 4K 默认尺寸、设置入口与尺寸缩放规范](docs/PHYSICAL_SCALE_4K.md)",
        "- [回放验证源码](assets/Editor/SplendorHistoryValidation.cs)",
        "- [整局行为验证源码](assets/Editor/SplendorPlayCheck.cs)", ""])
    return "\n".join(lines).encode("utf-8")


def package_readme(runtime: int, editor: int, shaders: int) -> bytes:
    return f"""# 桌游功能参考源码包

依据《多人本地触控桌游需求说明》整理的现有 Splendor 源码参考，供其它桌游选择功能、阅读实现和自行修改。

## 从这里开始

1. 阅读 [原始需求](docs/LOCAL_MULTIPLAYER_TOUCH_REQUIREMENTS.md)。
2. 使用 [按需求编号生成的源码索引](FEATURE_INDEX.md) 查找功能文件与入口方法。
3. 阅读 [移植说明与需求差异]({GUIDE})，按目标桌游调整规则、数据、界面和资源。
4. 回放功能优先阅读 `SplendorMatchHistory.cs` 与 `SplendorHistoryUi.cs`。
5. 遵循 [65 寸原生 4K 与尺寸缩放规范](docs/PHYSICAL_SCALE_4K.md)：在 **设置**菜单添加 **尺寸缩放**按钮，面板仅保留一个缩放条与 **恢复默认尺寸**。默认 100% 对应 65 寸、3840×2160 屏上的真实卡牌和版图大小，放不下才统一适配。主版图、个人版图、卡牌等区域比例固定，围绕当前位置同步缩放，放大止于区域碰撞或屏幕边界。通用计算模块为 `TabletopPhysicalLayout.cs`。

## 包含内容

- {runtime} 个运行时 C# 文件：布局、手势、碰撞、闪烁、长按、飞行/翻面、菜单、撤销/确认、计分、排行与回放。
- {editor} 个编辑器 C# 文件：构建、图标、资源导入和行为验证参考。
- {shaders} 个 Shader 文件，及原项目的依赖与引擎版本参考。
- 需求、源码索引、移植说明、历史和布局说明。
- 原始来源及 SHA-256 清单，和可重新生成此包的脚本。

## 使用范围

保留 `Splendor` 类名、partial 类和原游戏规则作为功能参考；独立的 `TabletopPhysicalLayout.cs` 提供默认毫米布局及碰撞限制的公共缩放计算。实际参考 Canvas 统一为 **3840×2160**，默认采用 **65 寸**屏上的实体组件大小。设置入口、缩放条和恢复默认尺寸按统一规范接入。

本包不含场景、Prefab、材质资产、字体、卡牌数据和图片，也不包含用户记录或游戏安装包。应按功能参考和修改，完整运行原游戏仍需原工程的资源与场景。

目前的双指操作为连续旋转；碰撞为 UGUI 旋转矩形检测；长按展示取自已购牌；回放恢复状态快照且不会重播原动画。具体差异见移植说明。

`SplendorGame.cs`、`SplendorHistoryUi.cs`、`SplendorFinalScores.cs` 为同一 partial 类。回放及计分代码应结合完整调用关系阅读。

源项目的 Editor 脚本保留原场景路径、构建配置和验证流程；运行前应按目标项目调整。本次交付只验证打包结果，未重新执行引擎构建或游戏行为验证。

## 校验与重新生成

`MANIFEST.json` 记录来源和原文件哈希；`SHA256SUMS.txt` 覆盖除自身以外的全部包内文件。

在解压目录运行 `python scripts/package_tabletop_reference.py` 可重新生成此参考包；脚本需要 Python 3.10 或更高版本及标准库。

本包从当前工作区生成，因此文件哈希比单独的 Git HEAD 更准确地描述该源码快照。
""".encode("utf-8")


def check_links(payloads: dict[str, bytes]) -> None:
    for name in sorted(path for path in payloads if path.endswith(".md")):
        text = payloads[name].decode("utf-8")
        for target in re.findall(r"\]\(([^)]+)\)", text):
            if target.startswith(("https://", "http://", "#")):
                continue
            target = target.split("#", 1)[0].strip("<>")
            resolved = posixpath.normpath(posixpath.join(posixpath.dirname(name), target))
            # The guide intentionally links to the original source directories.
            is_directory = any(path.startswith(resolved.rstrip("/") + "/") for path in payloads)
            if resolved not in payloads and not is_directory:
                raise ValueError(f"Broken package link in {name}: {target}")


def git_head() -> str | None:
    try:
        result = subprocess.run(["git", "rev-parse", "HEAD"], cwd=ROOT, check=True,
                                capture_output=True, text=True)
        return result.stdout.strip()
    except (OSError, subprocess.CalledProcessError):
        return None


def collect_payloads() -> tuple[dict[str, bytes], dict]:
    entries: list[tuple[str, str]] = []
    for directory, extension, kind in (
        ("assets/Scripts", "*.cs", "runtime_source"),
        ("assets/Editor", "*.cs", "editor_source"),
        ("assets/Shaders", "*.shader", "shader_source"),
    ):
        paths = sorted((ROOT / directory).glob(extension))
        if not paths:
            raise FileNotFoundError(f"No {extension} sources found in {directory}")
        entries.extend((path.relative_to(ROOT).as_posix(), kind) for path in paths)
    entries.extend((path, "documentation") for path in DOCUMENTS)
    entries.extend((path, "configuration_reference") for path in CONFIGURATION)
    entries.append((PACKAGER, "packager"))

    payloads: dict[str, bytes] = {}
    files = []
    counts = {kind: sum(entry_kind == kind for _, entry_kind in entries)
              for kind in ("runtime_source", "editor_source", "shader_source")}
    for name, kind in entries:
        if name in payloads:
            raise ValueError(f"Duplicate input path: {name}")
        payloads[name] = (ROOT / name).read_bytes()
        files.append({"path": name, "source": name, "kind": kind,
                      "size_bytes": len(payloads[name]), "sha256": sha256(payloads[name])})

    payloads["FEATURE_INDEX.md"] = feature_index(payloads)
    payloads["README.md"] = package_readme(counts["runtime_source"], counts["editor_source"], counts["shader_source"])
    for name in ("README.md", "FEATURE_INDEX.md"):
        files.append({"path": name, "source": None, "kind": "generated_documentation",
                      "size_bytes": len(payloads[name]), "sha256": sha256(payloads[name])})
    check_links(payloads)

    manifest = {
        "format_version": 1,
        "package": PACKAGE,
        "purpose": "Existing-source reference plus 65-inch native 4K physical-scale layout extension",
        "snapshot": "working_tree",
        "created_at": datetime.now(timezone(timedelta(hours=8))).isoformat(timespec="seconds"),
        "git_head": git_head(),
        "engine_version": payloads["ProjectSettings/ProjectVersion.txt"].decode("utf-8-sig").strip(),
        "requirement_groups": len(FEATURES),
        "source_counts": counts,
        "source_files_preserved_verbatim": True,
        "extensions": [{"id": "physical_scale_4k", "canvas": [3840, 2160], "default_diagonal_inches": 65,
                        "source": "assets/Scripts/TabletopPhysicalLayout.cs",
                        "settings_entry": "设置 → 尺寸缩放",
                        "size_controls": ["一个公共缩放条", "恢复默认尺寸"],
                        "default_size": "Physical card and board dimensions on a 65-inch 4K screen; shared fit only when required",
                        "policy": "real-size default fit; one fixed-ratio size slider and reset; fixed centres; collision-limited enlargement"}],
        "verification_scope": "Archive integrity, manifest, payload hashes, feature declarations and documentation links only",
        "exclusions": ["scenes", "prefabs", "material assets", "fonts", "game catalogue data", "images",
                       "user match records", "binaries", "Unity meta files"],
        "files": sorted(files, key=lambda entry: entry["path"]),
    }
    payloads["MANIFEST.json"] = (json.dumps(manifest, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    payloads["SHA256SUMS.txt"] = "".join(
        f"{sha256(data)}  {name}\n" for name, data in sorted(payloads.items())
    ).encode("utf-8")
    return payloads, manifest


def verify_archive(path: Path, expected: dict[str, bytes] | None = None) -> dict:
    with zipfile.ZipFile(path) as archive:
        names = archive.namelist()
        if len(names) != len(set(names)):
            raise ValueError("Archive contains duplicate paths")
        for name in names:
            parts = PurePosixPath(name).parts
            if not parts or parts[0] != PACKAGE or ".." in parts or "\\" in name:
                raise ValueError(f"Invalid archive path: {name}")
        if archive.testzip() is not None:
            raise ValueError("Archive CRC verification failed")
        prefix = PACKAGE + "/"
        payloads = {name[len(prefix):]: archive.read(name) for name in names}
    if expected is not None and payloads != expected:
        raise ValueError("Archive differs from the captured working-tree payloads")

    manifest = json.loads(payloads["MANIFEST.json"])
    expected_names = {entry["path"] for entry in manifest["files"]} | {"MANIFEST.json", "SHA256SUMS.txt"}
    if set(payloads) != expected_names:
        raise ValueError("Archive file list does not match the manifest")
    checksum_names = set()
    for line in payloads["SHA256SUMS.txt"].decode("utf-8").splitlines():
        digest, name = line.split("  ", 1)
        if name in checksum_names or sha256(payloads[name]) != digest:
            raise ValueError(f"Invalid internal checksum: {name}")
        checksum_names.add(name)
    if checksum_names != set(payloads) - {"SHA256SUMS.txt"}:
        raise ValueError("Internal checksum coverage is incomplete")
    for entry in manifest["files"]:
        data = payloads[entry["path"]]
        if len(data) != entry["size_bytes"] or sha256(data) != entry["sha256"]:
            raise ValueError(f"Manifest mismatch: {entry['path']}")
    if payloads["FEATURE_INDEX.md"] != feature_index(payloads):
        raise ValueError("Feature index is not consistent with the packaged sources")
    check_links(payloads)
    return {"files": len(payloads), "requirement_groups": manifest["requirement_groups"],
            "source_counts": manifest["source_counts"], "verified": True}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verify", type=Path, metavar="ZIP", help="Verify an existing reference archive without writing files")
    parser.add_argument("--sync-metadata", action="store_true", help="Refresh generated README, index, manifest and checksums beside the source files")
    args = parser.parse_args()
    if args.verify:
        print(json.dumps(verify_archive(args.verify), ensure_ascii=False, indent=2))
        return

    payloads, _ = collect_payloads()
    if args.sync_metadata:
        for name in ("README.md", "FEATURE_INDEX.md", "MANIFEST.json", "SHA256SUMS.txt"):
            (ROOT / name).write_bytes(payloads[name])
    output = ROOT / "Builds/Reference" / f"{PACKAGE}.zip"
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary: Path | None = None
    try:
        with tempfile.NamedTemporaryFile(dir=output.parent, prefix=PACKAGE + "-", suffix=".tmp", delete=False) as handle:
            temporary = Path(handle.name)
        with zipfile.ZipFile(temporary, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
            for name, data in sorted(payloads.items()):
                archive.writestr(f"{PACKAGE}/{name}", data)
        verification = verify_archive(temporary, payloads)
        os.replace(temporary, output)
        temporary = None
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)

    digest = sha256(output.read_bytes())
    output.with_suffix(".zip.sha256").write_text(f"{digest}  {output.name}\n", encoding="utf-8")
    print(json.dumps({"archive": str(output), "size_bytes": output.stat().st_size,
                      "sha256": digest, **verification}, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()

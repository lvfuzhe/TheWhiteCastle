# 构建约定

- 每次完成游戏代码、资源或运行配置的修改后，自动按本机系统构建。macOS 执行 `python3 tools/build_project.py`，更新 `Builds/Mac/TheWhiteCastle.app`。Windows 执行 `python tools/build_project.py`，更新 `Builds/Windows/TheWhiteCastle.exe`。
- 仅当用户明确要求构建 APK 时才执行 Android 构建。

# 提交约定

- 每次完成任务并完成适用的检查和构建后，自动将本次任务的改动提交到本地 Git 仓库，并报告提交哈希。

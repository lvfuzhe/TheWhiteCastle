# 构建约定

- 每次完成游戏代码、资源或运行配置的修改后，自动执行 `powershell -ExecutionPolicy Bypass -File tools/build_project.ps1 -Target Windows`，更新 `Builds/Windows/TheWhiteCastle.exe`。
- 仅当用户明确要求构建 APK 时才执行 Android 构建。

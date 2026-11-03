# Android 构建与安装

## 配置

- 引擎：团结 1.6.13 / 2022.3.61t14，安装匹配的 Android Build Support。
- 包名：`com.tabletop.thewhitecastle`。
- 版本：`1.0.0`，versionCode `1`。
- 架构：ARM64，IL2CPP；minSdk 23（Android 6.0），targetSdk 35。
- 输出：独立 APK，不导出 Android Studio 工程，不启用 AAB 或 OBB。
- 签名：Unity 本地调试密钥，适用于本地安装测试；发布商店时需自行使用正式发布密钥。
- 横屏、多点触控；运行时画布按设备分辨率缩放。

## 可重建步骤

```powershell
# 在团结 Hub 为当前引擎安装 Android Build Support，然后执行：
python tools/setup_android.py --accept-licenses
powershell -ExecutionPolicy Bypass -File tools/build_project.ps1 -Target Android
python tools/verify_apk.py
```

工具链使用该引擎官方模块清单中的 OpenJDK 11.0.14.1、NDK r23b、SDK Build Tools 34.0.0、Platform 35、Platform Tools 32.0.0、Command-Line Tools 6.0。

`setup_android.py` 从团结与 Google 官方地址下载到 `Builds/Toolchain/`，解压到 `Builds/Toolchain/Installed/`，避开系统安装目录写入权限。ZIP 解压校验 CRC 并阻止路径越界。`--accept-licenses` 通过 sdkmanager 接受 SDK 许可证，日志保存在工具链目录。

构建脚本使用 `-buildTarget Android`，校验原生构建成功标记。编辑器从项目内工具链选择 SDK / NDK / JDK；也可通过环境变量 `WHITECASTLE_ANDROID_TOOLS` 指定替代工具链根目录（其中应包含 `SDK`、`NDK`、`OpenJDK`）。

## 校验和安装

生成文件：

- `Builds/Android/TheWhiteCastle.apk`
- `Builds/Android/TheWhiteCastle.apk.sha256`
- `Builds/Android/verification.json`
- `Builds/Validation/unity-android-build.log`

`verify_apk.py` 检查整个 APK 的 ZIP CRC、包名、版本、最低 / 目标 SDK、启动 Activity、ARM64 IL2CPP 库和 apksigner 签名；记录文件 SHA-256。

开启设备 USB 调试并授权连接后安装：

```powershell
& Builds/Toolchain/Installed/SDK/platform-tools/adb.exe devices
& Builds/Toolchain/Installed/SDK/platform-tools/adb.exe install -r Builds/Android/TheWhiteCastle.apk
```

当前未进行 Android 设备运行或 65 / 75 寸触控桌验收。包验证通过不等于已完成设备运行验收。

源码仓库排除了 APK、工具链、缓存、Gradle 产物及私钥；完整原始素材和 Unity `.meta` 文件随源码提交。`.gitattributes` 保留参考包和 BGA 档案的原始字节，避免 Git 换行转换破坏其哈希清单。

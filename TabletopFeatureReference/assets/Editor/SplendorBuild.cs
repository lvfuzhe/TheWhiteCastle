using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Splendor.EditorTools
{
    public static class SplendorBuild
    {
        public const string ScenePath = "Assets/Scenes/Splendor.unity";

        [MenuItem("Splendor/Validate Project")]
        public static void ValidateProject()
        {
            SplendorAppIcons.Validate();
            if (PlayerSettings.defaultScreenWidth != 3840 || PlayerSettings.defaultScreenHeight != 2160)
                throw new Exception("Player display defaults must remain 3840x2160.");
            if (PlayerSettings.fullScreenMode != FullScreenMode.FullScreenWindow)
                throw new Exception("Player must use borderless fullscreen.");
            var scene = EditorSceneManager.OpenScene(ScenePath);
            if (UnityEngine.Object.FindObjectOfType<SplendorGame>() == null)
                throw new Exception("SplendorGame is missing from the scene.");
            foreach (var root in scene.GetRootGameObjects())
                foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                    if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(transform.gameObject) > 0)
                        throw new Exception("Missing script: " + transform.name);
            Require<TextAsset>("Splendor/data/carddb");
            Require<TextAsset>("Splendor/data/nobledb");
            Require<Texture2D>("Splendor/original/img/bg2");
            Require<Font>("Splendor/fonts/ChineseUI");
            if (Shader.Find("Splendor/UI") == null) throw new Exception("Splendor/UI shader is missing.");
            for (var id = 1; id <= 90; id++) Require<Texture2D>("Splendor/cards/" + id.ToString("000"));
            for (var id = 1; id <= 12; id++) Require<Texture2D>("Splendor/nobles/" + id.ToString("00"));
            foreach (var color in new[] { "white", "blue", "green", "red", "black", "gold" })
                Require<Texture2D>("Splendor/sprites/tokens/" + color);
            foreach (var color in new[] { "white", "blue", "green", "red", "black" })
                Require<Texture2D>("Splendor/sprites/gems/" + color);
            for (var level = 1; level <= 3; level++) Require<Texture2D>("Splendor/card_backs/base_" + level);
            Debug.Log("SPLENDOR_VALIDATION_OK: scene, scripts, 3840x2160 fullscreen, original catalogues, 90 cards, 12 nobles, 6 tokens, Chinese font.");
        }

        private static void Require<T>(string path) where T : UnityEngine.Object
        {
            if (Resources.Load<T>(path) == null) throw new Exception("Missing resource: " + path);
        }

        private static void Configure()
        {
            PlayerSettings.companyName = "Splendor Prototype";
            PlayerSettings.productName = "Splendor";
            PlayerSettings.bundleVersion = "0.1.0";
            PlayerSettings.defaultScreenWidth = 3840;
            PlayerSettings.defaultScreenHeight = 2160;
            PlayerSettings.defaultIsNativeResolution = true;
            PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;
            PlayerSettings.resizableWindow = false;
            PlayerSettings.runInBackground = true;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            PlayerSettings.allowedAutorotateToPortrait = false;
            PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
            PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Standalone, "com.splendor.prototype");
            PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.splendor.prototype");
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARMv7 | AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel23;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel35;
            PlayerSettings.Android.bundleVersionCode = 1;
            PlayerSettings.Android.useCustomKeystore = false;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
            SplendorAppIcons.Configure();
            EnsureUiMaterialAsset();
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            AssetDatabase.SaveAssets();
        }

        public static void ConfigureForProject() { Configure(); }

        private static void EnsureUiMaterialAsset()
        {
            var shader = Shader.Find("Splendor/UI");
            if (shader == null) throw new Exception("Splendor/UI shader is missing.");
            const string path = "Assets/Resources/Splendor/SplendorUI.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(shader) { name = "Splendor UI Material" };
                AssetDatabase.CreateAsset(material, path);
            }
            else material.shader = shader;
            EditorUtility.SetDirty(material);
        }

        [MenuItem("Splendor/Build Windows EXE")]
        public static void BuildWindows() { Build(BuildTarget.StandaloneWindows64, "Builds/Windows/Splendor.exe"); }

        // APK generation is a separate, explicitly invoked entry point.
        [MenuItem("Splendor/Build Android APK")]
        public static void BuildAndroid()
        {
            EditorUserBuildSettings.buildAppBundle = false;
            Build(BuildTarget.Android, "Builds/Android/Splendor.apk");
        }

        private static void Build(BuildTarget target, string path)
        {
            Configure();
            ValidateProject();
            var group = BuildPipeline.GetBuildTargetGroup(target);
            if (!BuildPipeline.IsBuildTargetSupported(group, target))
                throw new Exception("Build support is missing for " + target);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath }, locationPathName = path,
                target = target, options = BuildOptions.None
            });
            Debug.Log("SPLENDOR_BUILD_" + target + ": " + report.summary.result + " (" + report.summary.totalSize + " bytes)");
            if (report.summary.result != BuildResult.Succeeded) throw new Exception("Build failed: " + target);
        }
    }
}

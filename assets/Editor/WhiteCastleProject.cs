using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace WhiteCastle.Editor
{
    [InitializeOnLoad]
    public static class WhiteCastleProject
    {
        const string ScenePath="Assets/Scenes/WhiteCastle.unity";
        static WhiteCastleProject() { EditorApplication.delayCall+=EnsureScene; }
        static void EnsureScene()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode || File.Exists(ScenePath)) return;
            var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            new GameObject("WhiteCastleApp").AddComponent<WhiteCastleApp>();
            EditorSceneManager.SaveScene(scene,ScenePath);Configure();
        }
        [MenuItem("White Castle/Configure Project")]
        public static void Configure()
        {
            PlayerSettings.companyName="Tabletop";PlayerSettings.productName="The White Castle";
            PlayerSettings.bundleVersion="1.0.0";PlayerSettings.defaultScreenWidth=3840;PlayerSettings.defaultScreenHeight=2160;
            PlayerSettings.fullScreenMode=FullScreenMode.FullScreenWindow;PlayerSettings.runInBackground=true;
            PlayerSettings.defaultInterfaceOrientation=UIOrientation.LandscapeLeft;
            PlayerSettings.allowedAutorotateToPortrait=false;PlayerSettings.allowedAutorotateToPortraitUpsideDown=false;
            PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Standalone,"com.tabletop.thewhitecastle");
            PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android,"com.tabletop.thewhitecastle");
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone,ScriptingImplementation.Mono2x);
            PlayerSettings.SetApiCompatibilityLevel(BuildTargetGroup.Standalone,ApiCompatibilityLevel.NET_Standard_2_0);
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android,ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures=AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion=AndroidSdkVersions.AndroidApiLevel23;
            PlayerSettings.Android.targetSdkVersion=AndroidSdkVersions.AndroidApiLevel35;
            PlayerSettings.Android.bundleVersionCode=1;
            PlayerSettings.Android.useCustomKeystore=false;
            EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(ScenePath,true)};
            AssetDatabase.SaveAssets();
        }
        [MenuItem("White Castle/Validate Project")]
        public static void Validate()
        {
            EnsureScene();Configure();
            if(Resources.Load<Font>("Fonts/ChineseUI")==null) throw new Exception("Chinese font missing");
            string[] essentials={"Bga/original/img/twc-main-board","Bga/original/img/twc-logo","Bga/original/img/twc-background-dark"};
            foreach(string path in essentials) Require(path);
            foreach(var card in Catalog.Cards.Values) Require(card.Asset);
            for(int i=1;i<=10;i++) Require(Catalog.GardenAsset(i));
            for(int i=1;i<=9;i++) Require(Catalog.DaimyoAsset(i));
            for(int i=0;i<16;i++) Require(Catalog.YardAsset(i));
            foreach(var color in Catalog.Colors) for(int value=1;value<=6;value++) Require("Bga/components/base/dice/"+color+"-"+value);
            foreach(var color in Catalog.PlayerColors)
            {
                Require("Bga/components/base/player-boards/"+color);
                foreach(var piece in new[]{"courtier","warrior","gardener","influence"}) Require("Bga/components/base/pieces/"+piece+"-"+color);
            }
            foreach(int count in new[]{2,3,4})
            {
                var rules=Rules.NewGame(count,2026);int turns=0;
                for(int step=0;rules.State.phase!=Phase.Finished && step<2000;step++)
                {
                    var choices=rules.Choices();var c=choices.FirstOrDefault(x=>x.id=="confirm")??choices.FirstOrDefault(x=>x.id=="skip"||x.id=="stop")??choices.First(x=>!x.id.StartsWith("trade:"));
                    if(c.id=="confirm" && rules.State.phase==Phase.Playing) turns++;rules.Apply(c.id);
                }
                if(rules.State.phase!=Phase.Finished || turns!=count*9) throw new Exception("Match validation failed: "+count);
            }
            var scene=EditorSceneManager.OpenScene(ScenePath);
            foreach(var go in scene.GetRootGameObjects()) foreach(var component in go.GetComponentsInChildren<Transform>(true))
                if(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(component.gameObject)>0) throw new Exception("Missing script");
            Debug.Log("WHITE_CASTLE_VALIDATION_OK: native scene, font, base-game assets and complete 2/3/4-player matches.");
        }
        static void Require(string path) { if(Resources.Load<Texture2D>(path)==null) throw new Exception("Missing artwork: "+path); }
        [MenuItem("White Castle/Build Windows")]
        public static void BuildWindows()
        {
            Validate();Directory.CreateDirectory("Builds/Windows");
            var report=BuildPipeline.BuildPlayer(EditorBuildSettings.scenes,"Builds/Windows/TheWhiteCastle.exe",BuildTarget.StandaloneWindows64,BuildOptions.None);
            if(report.summary.result!=BuildResult.Succeeded) throw new Exception("Windows build failed: "+report.summary.result);
            Debug.Log("WHITE_CASTLE_BUILD_OK: "+report.summary.totalSize+" bytes");
        }
        [MenuItem("White Castle/Build Android")]
        public static void BuildAndroid()
        {
            if(!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android,BuildTarget.Android))
                throw new Exception("Android Build Support is missing. Run tools/setup_android.py first.");
            ConfigureAndroidTools();
            Validate();Directory.CreateDirectory("Builds/Android");
            EditorUserBuildSettings.buildAppBundle=false;
            EditorUserBuildSettings.exportAsGoogleAndroidProject=false;
            EditorUserBuildSettings.androidBuildSystem=AndroidBuildSystem.Gradle;
            const string output="Builds/Android/TheWhiteCastle.apk";
            var report=BuildPipeline.BuildPlayer(EditorBuildSettings.scenes,output,BuildTarget.Android,BuildOptions.CompressWithLz4HC);
            if(report.summary.result!=BuildResult.Succeeded) throw new Exception("Android build failed: "+report.summary.result);
            Debug.Log("WHITE_CASTLE_ANDROID_BUILD_OK: "+Path.GetFullPath(output)+" ("+report.summary.totalSize+" bytes)");
        }
        static void ConfigureAndroidTools()
        {
            string root=Environment.GetEnvironmentVariable("WHITECASTLE_ANDROID_TOOLS");
            if(string.IsNullOrEmpty(root)) root=Path.GetFullPath("Builds/Toolchain/Installed");
            if(!Directory.Exists(root)) return; // Use the tools selected in the editor preferences.
            var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("UnityEditor.Android.AndroidExternalToolsSettings"))
                .FirstOrDefault(t=>t!=null);
            if(type==null) throw new Exception("Android External Tools settings unavailable");
            string[] properties={"jdkRootPath","sdkRootPath","ndkRootPath"};
            string[] folders={"OpenJDK","SDK","NDK"};
            string[] preferences={"JdkUseEmbedded","SdkUseEmbedded","NdkUseEmbedded"};
            for(int i=0;i<properties.Length;i++)
            {
                string path=Path.GetFullPath(Path.Combine(root,folders[i]));
                if(!Directory.Exists(path)) throw new Exception("Android toolchain directory missing: "+path);
                var property=type.GetProperty(properties[i],System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static);
                if(property==null) throw new Exception("Android toolchain setting unavailable: "+properties[i]);
                EditorPrefs.SetBool(preferences[i],false);property.SetValue(null,path,null);
            }
        }
    }
    public sealed class WhiteCastleTextureImport : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            if(!assetPath.StartsWith("Assets/Resources/Bga/",StringComparison.OrdinalIgnoreCase)) return;
            var importer=(TextureImporter)assetImporter;
            importer.textureType=TextureImporterType.Default;importer.mipmapEnabled=false;importer.alphaIsTransparency=true;
            importer.npotScale=TextureImporterNPOTScale.None;importer.maxTextureSize=4096;
            importer.textureCompression=TextureImporterCompression.Uncompressed;importer.isReadable=false;
        }
    }
}

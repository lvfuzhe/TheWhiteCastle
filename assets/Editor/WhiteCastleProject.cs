using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using TMPro;

namespace WhiteCastle.Editor
{
    [InitializeOnLoad]
    public static class WhiteCastleProject
    {
        const string ScenePath="Assets/Scenes/WhiteCastle.unity";
        static WhiteCastleProject() { EditorApplication.delayCall+=EnsureScene; }
        static void EnsureScene()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode) return;
            EnsureTextResources();
            if(File.Exists(ScenePath)) return;
            var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            new GameObject("WhiteCastleApp").AddComponent<WhiteCastleApp>();
            EditorSceneManager.SaveScene(scene,ScenePath);Configure();
        }
        static void EnsureTextResources()
        {
            var sdfShader=AssetDatabase.LoadAssetAtPath<Shader>("Assets/TextMesh Pro/Shaders/TMP_SDF-Mobile.shader");
            if(sdfShader==null)
            {
                var start=new System.Diagnostics.ProcessStartInfo("python","\""+Path.GetFullPath("tools/setup_textmeshpro_resources.py")+"\" --editor \""+EditorApplication.applicationPath+"\"");
                start.WorkingDirectory=Path.GetFullPath(".");start.UseShellExecute=false;start.CreateNoWindow=true;
                start.RedirectStandardOutput=true;start.RedirectStandardError=true;
                using(var process=System.Diagnostics.Process.Start(start))
                {
                    string output=process.StandardOutput.ReadToEnd(),error=process.StandardError.ReadToEnd();process.WaitForExit();
                    if(process.ExitCode!=0) throw new Exception("TextMeshPro asset setup failed: "+error);
                    Debug.Log(output.Trim());
                }
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                sdfShader=AssetDatabase.LoadAssetAtPath<Shader>("Assets/TextMesh Pro/Shaders/TMP_SDF-Mobile.shader");
            }
            if(sdfShader==null)
                throw new Exception("TextMeshPro mobile SDF shader did not import");
            // The player build keeps shaders referenced by assets, while Shader.Find
            // may not resolve a newly imported package shader before it is collected.
            var shaderUtilities=typeof(TMP_FontAsset).Assembly.GetType("TMPro.ShaderUtilities",true);
            var cachedShader=shaderUtilities.GetField("k_ShaderRef_MobileSDF",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
            if(cachedShader==null) throw new Exception("TextMeshPro mobile SDF shader reference is unavailable");
            cachedShader.SetValue(null,sdfShader);
            EnsureFallbackSettings();

            const string fontPath="Assets/Resources/Fonts/ChineseUI SDF.asset";
            var font=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(fontPath);
            if(font!=null && (font.atlasTextures==null || font.atlasTextures.Length==0 || font.atlasTextures[0]==null))
            {AssetDatabase.DeleteAsset(fontPath);font=null;}
            if(font==null)
            {
                var source=AssetDatabase.LoadAssetAtPath<Font>("Assets/Resources/Fonts/ChineseUI.otf");
                if(source==null) throw new Exception("Noto Sans CJK source font is missing");
                font=TMP_FontAsset.CreateFontAsset(source,96,9,GlyphRenderMode.SDFAA,2048,2048,AtlasPopulationMode.Dynamic,true);
                if(font==null) throw new Exception("Unable to create the Noto Sans CJK SDF font asset");
                var primaryAtlas=font.atlasTextures[0];
                font.name="ChineseUI SDF";primaryAtlas.name="ChineseUI SDF Atlas";
                if(!primaryAtlas.Reinitialize(font.atlasWidth,font.atlasHeight,TextureFormat.Alpha8,false)) throw new Exception("Unable to allocate Chinese SDF atlas");
                var clearPixels=new Color32[font.atlasWidth*font.atlasHeight];primaryAtlas.SetPixels32(clearPixels);primaryAtlas.Apply(false,false);primaryAtlas.filterMode=FilterMode.Bilinear;
                var cachedPrimaryAtlas=font.atlasTexture;
                if(cachedPrimaryAtlas!=primaryAtlas) throw new Exception("TMP Chinese SDF primary atlas cache is invalid");
                AssetDatabase.CreateAsset(font,fontPath);
                foreach(var texture in font.atlasTextures)
                    if(texture!=null && !AssetDatabase.Contains(texture)) {texture.filterMode=FilterMode.Bilinear;AssetDatabase.AddObjectToAsset(texture,font);}
                if(font.material!=null && !AssetDatabase.Contains(font.material)) AssetDatabase.AddObjectToAsset(font.material,font);
            }
            var codepoints=new HashSet<uint>(Enumerable.Range(32,95).Select(c=>(uint)c));
            foreach(var path in Directory.GetFiles("Assets/Scripts","*.cs",SearchOption.AllDirectories))
                foreach(char character in File.ReadAllText(path)) if(!char.IsControl(character) && !char.IsSurrogate(character)) codepoints.Add(character);
            foreach(char character in "，。！？：；、（）《》【】『』“”‘’·…→←×÷％￥「」") codepoints.Add(character);
            var requested=codepoints.OrderBy(c=>c).ToArray();font.TryAddCharacters(requested,out _);
            font.ReadFontAssetDefinition();
            var missing=requested.Where(c=>!font.HasCharacter((int)c)).ToArray();
            if(missing.Length>0)
                throw new Exception("Noto Sans CJK SDF is missing UI glyphs: "+string.Join(" ",missing.Select(c=>char.ConvertFromUtf32((int)c)).ToArray()));
            foreach(var atlas in font.atlasTextures) if(atlas!=null) {atlas.filterMode=FilterMode.Bilinear;atlas.anisoLevel=0;EditorUtility.SetDirty(atlas);}
            foreach(var atlas in font.atlasTextures) if(atlas!=null && !AssetDatabase.Contains(atlas)) AssetDatabase.AddObjectToAsset(atlas,font);
            if(font.material!=null && !AssetDatabase.Contains(font.material)) AssetDatabase.AddObjectToAsset(font.material,font);
            var settings=Resources.Load<TMP_Settings>("TMP Settings");var serialized=new SerializedObject(settings);
            var defaultFont=serialized.FindProperty("m_defaultFontAsset");if(defaultFont==null)throw new Exception("TMP default font setting is missing");
            defaultFont.objectReferenceValue=font;SetBool(serialized,"m_IsTextObjectScaleStatic",false);serialized.ApplyModifiedPropertiesWithoutUndo();
            if(TMP_Settings.fallbackFontAssets!=null) TMP_Settings.fallbackFontAssets.Clear();
            EditorUtility.SetDirty(font);EditorUtility.SetDirty(settings);AssetDatabase.SaveAssets();AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
        static void EnsureFallbackSettings()
        {
            const string settingsPath="Assets/TextMesh Pro/Resources/TMP Settings.asset";
            var settings=AssetDatabase.LoadAssetAtPath<TMP_Settings>(settingsPath);
            if(settings==null) settings=Resources.Load<TMP_Settings>("TMP Settings");
            if(settings==null) throw new Exception("TMP essential settings could not be loaded");
            var serialized=new SerializedObject(settings);
            SetString(serialized,"m_defaultFontAssetPath","Fonts/ChineseUI SDF");
            SetFloat(serialized,"m_defaultFontSize",36);
            SetFloat(serialized,"m_defaultAutoSizeMinRatio",.5f);
            SetFloat(serialized,"m_defaultAutoSizeMaxRatio",2f);
            SetVector(serialized,"m_defaultTextMeshProTextContainerSize",new Vector2(20,5));
            SetVector(serialized,"m_defaultTextMeshProUITextContainerSize",new Vector2(200,50));
            SetBool(serialized,"m_enableWordWrapping",true);
            SetBool(serialized,"m_enableExtraPadding",true);
            SetBool(serialized,"m_enableKerning",true);
            SetBool(serialized,"m_EnableRaycastTarget",true);
            SetBool(serialized,"m_IsTextObjectScaleStatic",false);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
        static SerializedProperty Find(SerializedObject target,string name) {return target.FindProperty(name);}
        static void SetString(SerializedObject target,string name,string value) {var p=Find(target,name);if(p!=null)p.stringValue=value;}
        static void SetFloat(SerializedObject target,string name,float value) {var p=Find(target,name);if(p!=null)p.floatValue=value;}
        static void SetBool(SerializedObject target,string name,bool value) {var p=Find(target,name);if(p!=null)p.boolValue=value;}
        static void SetVector(SerializedObject target,string name,Vector2 value) {var p=Find(target,name);if(p!=null)p.vector2Value=value;}
        [MenuItem("White Castle/Configure Project")]
        public static void Configure()
        {
            EnsureTextResources();
            PlayerSettings.companyName="Tabletop";PlayerSettings.productName="The White Castle";
            PlayerSettings.bundleVersion="1.0.0";PlayerSettings.defaultScreenWidth=3840;PlayerSettings.defaultScreenHeight=2160;
            PlayerSettings.fullScreenMode=FullScreenMode.FullScreenWindow;PlayerSettings.runInBackground=true;
            PlayerSettings.defaultIsNativeResolution=true;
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
            var uiFont=Resources.Load<TMP_FontAsset>("Fonts/ChineseUI SDF");
            var sdfShader=AssetDatabase.LoadAssetAtPath<Shader>("Assets/TextMesh Pro/Shaders/TMP_SDF-Mobile.shader");
            if(uiFont==null || uiFont.atlasRenderMode!=GlyphRenderMode.SDFAA || uiFont.sourceFontFile==null ||
                sdfShader==null || uiFont.material==null || uiFont.material.shader!=sdfShader || uiFont.atlasTexture==null || TMP_Settings.defaultFontAsset!=uiFont)
                throw new Exception("Dynamic 4K Chinese SDF font missing or invalid");
            if(Shader.Find("TextMeshPro/Mobile/Distance Field")==null) throw new Exception("TextMeshPro SDF shader is missing");
            var required=new HashSet<uint>(Enumerable.Range(32,95).Select(c=>(uint)c));
            foreach(var path in Directory.GetFiles("Assets/Scripts","*.cs",SearchOption.AllDirectories))
                foreach(char character in File.ReadAllText(path)) if(!char.IsControl(character) && !char.IsSurrogate(character)) required.Add(character);
            uiFont.ReadFontAssetDefinition();
            var missing=required.Where(c=>!uiFont.HasCharacter((int)c)).ToArray();
            if(missing.Length>0)
                throw new Exception("Chinese SDF font glyph coverage is incomplete: "+missing.Length);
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
        [MenuItem("White Castle/Build Mac")]
        public static void BuildMac()
        {
            Validate();Directory.CreateDirectory("Builds/Mac");
            var report=BuildPipeline.BuildPlayer(EditorBuildSettings.scenes,"Builds/Mac/TheWhiteCastle.app",BuildTarget.StandaloneOSX,BuildOptions.None);
            if(report.summary.result!=BuildResult.Succeeded) throw new Exception("Mac build failed: "+report.summary.result);
            Debug.Log("WHITE_CASTLE_MAC_BUILD_OK: "+report.summary.totalSize+" bytes");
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
            if (!assetPath.StartsWith("Assets/Resources/Bga/", StringComparison.OrdinalIgnoreCase) &&
                !assetPath.Equals("Assets/Resources/BoardScenery/Figures.png", StringComparison.OrdinalIgnoreCase)) return;
            var importer=(TextureImporter)assetImporter;
            importer.textureType=TextureImporterType.Default;importer.mipmapEnabled=false;importer.alphaIsTransparency=true;
            importer.npotScale=TextureImporterNPOTScale.None;importer.maxTextureSize=4096;
            importer.textureCompression=TextureImporterCompression.Uncompressed;importer.isReadable=false;
        }
    }
}

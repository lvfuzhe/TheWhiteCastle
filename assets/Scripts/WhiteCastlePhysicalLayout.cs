using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TabletopReference;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteCastle
{
    [Serializable]
    public sealed class WhiteCastleSizeSettings
    {
        public int version=1;
        public float scale=1;
    }

    public sealed partial class WhiteCastleApp
    {
        const float DisplayDiagonalInches=65;
        // Fixed estimates from the source art and 44 x 68 mm cards. User resizing
        // never changes individual dimensions or the ratios between components.
        const float MainWidthMm=660,MainHeightMm=660f*1150f/2250f;
        const float PlayerWidthMm=210,PlayerHeightMm=210f*1145f/1750f;
        const float PlayerHeaderMm=4,PlayerFooterMm=4,PlayerSideMm=6;
        const float PlayerControlsWidthMm=210,PlayerControlsHeightMm=34,PlayerControlsGapMm=3;
        const float CardWidthMm=44,CardHeightMm=68,DieSideMm=16;
        const float MinimumSizeScale=.5f;
        PhysicalLayoutResult physicalLayout;
        float sizeScale=1,sizeSaveAt=-1;
        readonly List<RectTransform> sizeRegions=new List<RectTransform>();
        readonly List<Vector3> defaultRegionScales=new List<Vector3>();
        float BoardUnitsPerMm { get { return 1140f/MainWidthMm; } }
        float PlayerUnitsPerMm { get { return 1750f/PlayerWidthMm; } }
        float PlayerArtHeight { get { return PlayerHeightMm*PlayerUnitsPerMm; } }
        float PlayerArtOffset { get { return (PlayerFooterMm-PlayerHeaderMm-PlayerControlsHeightMm-PlayerControlsGapMm)*.5f*PlayerUnitsPerMm; } }
        float PlayerBlockWidthMm { get { return PlayerWidthMm+2*PlayerSideMm; } }
        float PlayerBlockHeightMm { get { return PlayerHeightMm+PlayerControlsHeightMm+PlayerControlsGapMm+PlayerHeaderMm+PlayerFooterMm; } }
        Vector2 PlayerArtCenter { get { return new Vector2(0,PlayerArtOffset); } }
        Vector2 PlayerControlsCenter { get { return PlayerArtCenter+new Vector2(0,(PlayerHeightMm*.5f+PlayerControlsGapMm+PlayerControlsHeightMm*.5f)*PlayerUnitsPerMm); } }
        float PhysicalUnits { get { return (float)(physicalLayout.unitsPerMillimetre*physicalLayout.fitScale)*sizeScale; } }

        void LoadSizeSettings()
        {
            if(Environment.GetCommandLineArgs().Contains("-whiteCastleSmoke")) return;
            var path=SizeSettingsPath();
            if(!File.Exists(path)) return;
            try
            {
                var saved=JsonUtility.FromJson<WhiteCastleSizeSettings>(File.ReadAllText(path));
                if(saved==null || saved.version!=1 || float.IsNaN(saved.scale) || float.IsInfinity(saved.scale) || saved.scale<MinimumSizeScale)
                    throw new ArgumentException("Invalid size scale");
                sizeScale=saved.scale;
            }
            catch(Exception e) {Debug.LogWarning("使用默认尺寸："+e.Message);}
        }
        static string SizeSettingsPath()
        {return Path.Combine(Environment.GetCommandLineArgs().Contains("-whiteCastleSmoke")?ValidationPath():Application.persistentDataPath,"WhiteCastleSize.json");}
        void SaveSizeSettings()
        {
            if(sizeSaveAt<0) return;
            try
            {
                File.WriteAllText(SizeSettingsPath(),JsonUtility.ToJson(new WhiteCastleSizeSettings{scale=sizeScale},true));
                sizeSaveAt=-1;
            }
            catch(Exception e) {sizeSaveAt=Time.unscaledTime+2;Debug.LogWarning("尺寸设置保存失败："+e.Message);}
        }
        PhysicalLayoutResult CalculatePhysicalLayout(int players)
        {
            var display=new PhysicalDisplay {diagonalInches=DisplayDiagonalInches};
            double edge=Math.Max(12,84/display.UnitsPerMillimetre);
            const double gap=12;
            int bottomCount=(players+1)/2,topCount=players/2;
            var footprint=new PhysicalSize(Math.Max(MainWidthMm,bottomCount*PlayerBlockWidthMm+(bottomCount-1)*gap),
                MainHeightMm+2*gap+2*PlayerBlockHeightMm);
            var screen=display.Millimetres;
            double fit=TabletopPhysicalLayout.UniformFit(new PhysicalSize(screen.width-2*edge,screen.height-2*edge),footprint);
            var placements=new PhysicalPlacement[players+1];
            placements[0]=new PhysicalPlacement{id="main",millimetres=new PhysicalSize(MainWidthMm,MainHeightMm)};
            for(int p=0;p<players;p++)
            {
                bool top=p>0 && p<=topCount;
                int count=top?topCount:bottomCount,column=top?p-1:p==0?0:p-topCount;
                placements[p+1]=new PhysicalPlacement{id="player-"+p,
                    x=(column-(count-1)*.5)*(PlayerBlockWidthMm+gap),
                    y=(top?1:-1)*(MainHeightMm*.5+gap+PlayerBlockHeightMm*.5),rotation=top?180:0,
                    millimetres=new PhysicalSize(PlayerBlockWidthMm,PlayerBlockHeightMm)};
            }
            return new PhysicalLayoutResult{fitScale=fit,unitsPerMillimetre=display.UnitsPerMillimetre,
                unscaledFootprint=footprint,placements=placements};
        }
        void PlacePhysical(RectTransform rect,PhysicalPlacement placement)
        {
            float units=(float)(physicalLayout.unitsPerMillimetre*physicalLayout.fitScale);
            rect.anchoredPosition=new Vector2((float)placement.x*units,(float)placement.y*units);
            rect.localScale=Vector3.one*((float)placement.millimetres.width*units/rect.sizeDelta.x);
            rect.localRotation=Quaternion.Euler(0,0,(float)placement.rotation);
        }
        void InitializeSizeRegions()
        {
            sizeRegions.Clear();defaultRegionScales.Clear();
            foreach(var gesture in gestures)
            {
                var region=(RectTransform)gesture.transform;
                sizeRegions.Add(region);defaultRegionScales.Add(region.localScale);
            }
            float saved=sizeScale;sizeScale=1;
            ApplySizeScale(saved);
        }
        void SetRegionScale(float scale)
        {
            for(int i=0;i<sizeRegions.Count;i++) sizeRegions[i].localScale=defaultRegionScales[i]*scale;
        }
        bool CanPlaceSizeScale(double scale)
        {
            if(double.IsNaN(scale) || double.IsInfinity(scale) || scale<MinimumSizeScale) return false;
            try {SetRegionScale((float)scale);return gestures.All(g=>g.IsPlacementValid());}
            finally {SetRegionScale(sizeScale);}
        }
        float MaximumSizeScale()
        {
            // Oriented AABBs give a finite viewport-derived upper bound. Actual SAT
            // tests also include neighbouring regions and fixed utility controls.
            double upper=double.MaxValue;var corners=new Vector3[4];
            foreach(var region in sizeRegions)
            {
                region.GetWorldCorners(corners);
                var points=corners.Select(p=>table.InverseTransformPoint(p)).ToArray();
                double width=(points.Max(p=>p.x)-points.Min(p=>p.x))/sizeScale;
                double height=(points.Max(p=>p.y)-points.Min(p=>p.y))/sizeScale;
                upper=Math.Min(upper,Math.Min(table.rect.width/width,table.rect.height/height));
            }
            return (float)TabletopPhysicalLayout.CollisionLimitedScale(CanPlaceSizeScale,MinimumSizeScale,Math.Max(MinimumSizeScale,upper));
        }
        void ApplySizeScale(float requested)
        {
            if(float.IsNaN(requested) || float.IsInfinity(requested)) return;
            float next=Mathf.Clamp(requested,MinimumSizeScale,MaximumSizeScale());
            SetRegionScale(next);sizeScale=next;sizeSaveAt=Time.unscaledTime+.35f;
        }
        void RestoreDefaultSize()
        {
            // Keep positions when possible; restore layout only if 100% would collide.
            if(!CanPlaceSizeScale(1)) foreach(var gesture in gestures) gesture.ResetLayout();
            ApplySizeScale(1);SaveSizeSettings();
        }
        void ResetTableLayout()
        {
            foreach(var gesture in gestures) gesture.ResetLayout();
            ApplySizeScale(sizeScale);
        }
        Vector2 BoardSizeMm(float width,float height) {return new Vector2(width,height)*BoardUnitsPerMm;}
        Vector2 PlayerSizeMm(float width,float height) {return new Vector2(width,height)*PlayerUnitsPerMm;}
        Vector2 PlayerPoint(float x,float y)
        {
            var art=FitArtwork(new Vector2(1750,PlayerArtHeight),new Vector2(1750,1145));
            return new Vector2((x/1750f-.5f)*art.x,(.5f-y/1145f)*art.y)+PlayerArtCenter;
        }
        static Vector2 FitArtwork(Vector2 bounds,Vector2 original)
        {return original*Mathf.Min(bounds.x/original.x,bounds.y/original.y);}
        Vector2 PhysicalTargetSize(RectTransform target,float widthMm,float heightMm)
        {
            float x=flightLayer.InverseTransformVector(target.TransformVector(Vector3.right)).magnitude;
            float y=flightLayer.InverseTransformVector(target.TransformVector(Vector3.up)).magnitude;
            return new Vector2(widthMm*PhysicalUnits/x,heightMm*PhysicalUnits/y);
        }
        void ShowSizeScaling()
        {
            var box=Modal("尺寸缩放",new Vector2(1000,580));
            Label(box,"主版图、个人版图、卡牌与棋子按固定比例同步缩放。",new Vector2(0,150),new Vector2(900,60),24);
            Label(box,"放大到区域接近相碰或屏幕边缘时停止。移动区域后，可重新打开此面板调整。",new Vector2(0,90),new Vector2(890,65),21,muted);
            var value=Label(box,"",new Vector2(0,15),new Vector2(900,50),28,accent);
            var track=Rect(box,"SizeSlider",new Vector2(0,-60),new Vector2(800,64));
            Box(track,"Track",Vector2.zero,new Vector2(800,12),new Color(.18f,.28f,.29f));
            var fillArea=Rect(track,"FillArea",Vector2.zero,new Vector2(800,12));
            var fill=Box(fillArea,"Fill",Vector2.zero,Vector2.zero,accent);
            var handles=Rect(track,"HandleArea",Vector2.zero,new Vector2(772,64));
            var handle=Box(handles,"Handle",Vector2.zero,new Vector2(28,60),paper);
            var slider=track.gameObject.AddComponent<Slider>();
            slider.fillRect=fill;slider.handleRect=handle;slider.targetGraphic=handle.GetComponent<Graphic>();
            slider.direction=Slider.Direction.LeftToRight;slider.minValue=MinimumSizeScale;slider.maxValue=MaximumSizeScale();
            slider.SetValueWithoutNotify(sizeScale);
            Action updateValue=()=>value.text=(sizeScale*100).ToString("0.0",CultureInfo.InvariantCulture)+"%   /   当前上限 "+
                (slider.maxValue*100).ToString("0.0",CultureInfo.InvariantCulture)+"%";
            slider.onValueChanged.AddListener(x=>{ApplySizeScale(x);slider.SetValueWithoutNotify(sizeScale);updateValue();});
            Button(box,"恢复默认尺寸",new Vector2(0,-185),new Vector2(380,64),()=>
            {
                RestoreDefaultSize();slider.maxValue=MaximumSizeScale();slider.SetValueWithoutNotify(sizeScale);updateValue();
            });
            updateValue();
        }
        void ValidatePhysicalGeometry()
        {
            var scaler=root.GetComponent<CanvasScaler>();
            if(scaler.referenceResolution!=new Vector2(3840,2160)) throw new Exception("Physical layout requires a native 4K canvas");
            if(gestures.Any(g=>!g.IsPlacementValid())) throw new Exception("Physical blocks overlap or escape the canvas");
            for(int i=0;i<sizeRegions.Count;i++)
                if(Vector3.Distance(sizeRegions[i].localScale,defaultRegionScales[i]*sizeScale)>.0001f)
                    throw new Exception("Region ratios changed during resizing");
            var corners=new Vector3[4];board.GetWorldCorners(corners);
            float width=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[3]));
            if(Math.Abs(width-MainWidthMm*PhysicalUnits)>.1) throw new Exception("Main board physical width mismatch");
            foreach(var card in cardRects)
            {
                if(card.Key>=5 && card.Key<10) continue;
                card.Value.GetWorldCorners(corners);
                float actual=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[3]));
                if(Math.Abs(actual-CardWidthMm*PhysicalUnits)>.1) throw new Exception("Cards do not share the physical table scale");
            }
            var screen=new PhysicalDisplay{diagonalInches=DisplayDiagonalInches}.Millimetres;
            var report="{\"canvas\":[3840,2160],\"diagonalInches\":65"+
                ",\"screenWidthMm\":"+screen.width.ToString("0.###",CultureInfo.InvariantCulture)+",\"screenHeightMm\":"+screen.height.ToString("0.###",CultureInfo.InvariantCulture)+
                ",\"fitScale\":"+physicalLayout.fitScale.ToString("0.######",CultureInfo.InvariantCulture)+
                ",\"sizeScale\":"+sizeScale.ToString("0.######",CultureInfo.InvariantCulture)+
                ",\"collisionMaximum\":"+MaximumSizeScale().ToString("0.######",CultureInfo.InvariantCulture)+",\"mainBoardWidthMm\":660}";
            File.WriteAllText(Path.Combine(ValidationPath(),"physical-layout-"+Game.State.players.Length+(Math.Abs(sizeScale-1)>.00001f?"-scaled":"")+".json"),report);
        }
    }
}

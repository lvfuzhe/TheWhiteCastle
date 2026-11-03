using System;
using System.Globalization;
using System.IO;
using System.Linq;
using TabletopReference;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteCastle
{
    [Serializable]
    public sealed class WhiteCastleDisplayProfile
    {
        public int version=1;
        public float diagonalInches=65;
        // Estimated board dimensions, explicitly exposed for real-world calibration.
        // Main board: calibrated against the 44 x 68 mm card slots; art is 2250 x 1150.
        public float mainWidthMm=660,mainHeightMm=660f*1150f/2250f;
        public float playerWidthMm=210,playerHeightMm=210f*1145f/1750f;
        public bool customDimensions;
        public void Validate()
        {
            if(version!=1 || !Valid(diagonalInches,30,120) || !Valid(mainWidthMm,100,1800) || !Valid(mainHeightMm,80,1200)
                || !Valid(playerWidthMm,80,650) || !Valid(playerHeightMm,60,650)) throw new ArgumentException("屏幕或版图毫米尺寸无效");
            if(Math.Abs(mainWidthMm/mainHeightMm/(2250f/1150f)-1)>.03f || Math.Abs(playerWidthMm/playerHeightMm/(1750f/1145f)-1)>.03f)
                throw new ArgumentException("版图宽高比例与原图差异超过 3%，请核对毫米单位和实体边缘尺寸。");
        }
        static bool Valid(float v,float min,float max) {return !float.IsNaN(v) && !float.IsInfinity(v) && v>=min && v<=max;}
    }

    public sealed partial class WhiteCastleApp
    {
        const float PlayerHeaderMm=14,PlayerFooterMm=40,PlayerSideMm=6;
        const float CardWidthMm=44,CardHeightMm=68,DieSideMm=16;
        WhiteCastleDisplayProfile displayProfile;
        PhysicalLayoutResult physicalLayout;
        Text layoutStatus;
        readonly RectTransform[] lanternAnchors=new RectTransform[4];
        float BoardUnitsPerMm { get { return 1140f/displayProfile.mainWidthMm; } }
        float PlayerUnitsPerMm { get { return 1750f/displayProfile.playerWidthMm; } }
        float PlayerArtHeight { get { return displayProfile.playerHeightMm*PlayerUnitsPerMm; } }
        float PlayerArtOffset { get { return (PlayerFooterMm-PlayerHeaderMm)*.5f*PlayerUnitsPerMm; } }

        void LoadDisplayProfile()
        {
            displayProfile=new WhiteCastleDisplayProfile();
            if(Environment.GetCommandLineArgs().Contains("-whiteCastleSmoke")) return;
            var path=DisplayProfilePath();
            if(!File.Exists(path)) return;
            try {var loaded=JsonUtility.FromJson<WhiteCastleDisplayProfile>(File.ReadAllText(path));loaded.Validate();displayProfile=loaded;}
            catch(Exception e) {Debug.LogWarning("使用默认 65 寸物理布局："+e.Message);}
        }

        PhysicalLayoutResult CalculatePhysicalLayout(int players)
        {
            displayProfile.Validate();
            var display=new PhysicalDisplay {diagonalInches=displayProfile.diagonalInches};
            // Reserve the fixed 4K status/utility strip in millimetres before fitting.
            double edge=Math.Max(12,84/display.UnitsPerMillimetre);
            return TabletopPhysicalLayout.Arrange(display,players,
                new PhysicalSize(displayProfile.mainWidthMm,displayProfile.mainHeightMm),
                new PhysicalSize(displayProfile.playerWidthMm+2*PlayerSideMm,displayProfile.playerHeightMm+PlayerHeaderMm+PlayerFooterMm),
                new PhysicalSize(280,280d*584/560),gapMm:12,edgeMm:edge);
        }
        static string DisplayProfilePath()
        {return Path.Combine(Environment.GetCommandLineArgs().Contains("-whiteCastleSmoke")?ValidationPath():Application.persistentDataPath,"WhiteCastleDisplay.json");}
        void PlacePhysical(RectTransform rect,PhysicalPlacement placement)
        {
            float units=(float)(physicalLayout.unitsPerMillimetre*physicalLayout.fitScale);
            rect.anchoredPosition=new Vector2((float)placement.x*units,(float)placement.y*units);
            rect.localScale=Vector3.one*((float)placement.millimetres.width*units/rect.sizeDelta.x);
            rect.localRotation=Quaternion.Euler(0,0,(float)placement.rotation);
        }
        Vector2 BoardSizeMm(float width,float height) {return new Vector2(width,height)*BoardUnitsPerMm;}
        Vector2 PlayerSizeMm(float width,float height) {return new Vector2(width,height)*PlayerUnitsPerMm;}
        Vector2 PlayerPoint(float x,float y)
        {
            var art=FitArtwork(new Vector2(1750,PlayerArtHeight),new Vector2(1750,1145));
            return new Vector2((x/1750f-.5f)*art.x,(.5f-y/1145f)*art.y+PlayerArtOffset);
        }
        static Vector2 FitArtwork(Vector2 bounds,Vector2 original)
        {return original*Mathf.Min(bounds.x/original.x,bounds.y/original.y);}
        Vector2 PlayerFooterPoint(float xMm,float downMm)
        {return new Vector2(xMm*PlayerUnitsPerMm,PlayerArtOffset-PlayerArtHeight*.5f-downMm*PlayerUnitsPerMm);}
        Vector2 PhysicalTargetSize(RectTransform target,float widthMm,float heightMm)
        {
            float physicalUnits=(float)(physicalLayout.unitsPerMillimetre*physicalLayout.fitScale);
            float x=flightLayer.InverseTransformVector(target.TransformVector(Vector3.right)).magnitude;
            float y=flightLayer.InverseTransformVector(target.TransformVector(Vector3.up)).magnitude;
            return new Vector2(widthMm*physicalUnits/x,heightMm*physicalUnits/y);
        }
        string PhysicalLayoutDescription()
        {
            return displayProfile.diagonalInches.ToString("0.#",CultureInfo.InvariantCulture)+" 寸 · 3840×2160 · "+
                (physicalLayout.fitScale>=.999999?"实体 1:1":"整桌等比 "+(physicalLayout.fitScale*100).ToString("0.0",CultureInfo.InvariantCulture)+"%")+
                (displayProfile.customDimensions?" · 自定义尺寸":" · 版图尺寸为推算值，可校准");
        }

        void ShowPhysicalCalibration()
        {
            var box=Modal("65 寸 / 4K · 实体尺寸校准",new Vector2(1080,920));
            Label(box,"按屏幕有效对角线及实体版图的毫米尺寸计算；放不下时整桌统一等比缩小。",new Vector2(0,342),new Vector2(1000,70),21);
            string[] captions={"屏幕有效对角线（英寸）","主版图宽（毫米）","主版图高（毫米）","玩家版图宽（毫米）","玩家版图高（毫米）"};
            float[] values={displayProfile.diagonalInches,displayProfile.mainWidthMm,displayProfile.mainHeightMm,displayProfile.playerWidthMm,displayProfile.playerHeightMm};
            var fields=new InputField[5];
            for(int i=0;i<fields.Length;i++)
            {
                float y=255-i*62;
                Label(box,captions[i],new Vector2(-165,y),new Vector2(500,50),23,null,TextAnchor.MiddleLeft);
                var rect=Box(box,"MillimetreInput",new Vector2(300,y),new Vector2(235,48),new Color(.16f,.26f,.27f));
                var input=rect.gameObject.AddComponent<InputField>();var text=Label(rect,"",Vector2.zero,new Vector2(215,44),24);
                input.textComponent=text;input.contentType=InputField.ContentType.DecimalNumber;input.characterLimit=9;
                input.text=values[i].ToString("0.###",CultureInfo.InvariantCulture);fields[i]=input;
            }
            Label(box,"默认主版图 660×337.33 mm、玩家版图 210×137.4 mm 为推算值；卡牌按 44×68 mm。\n更换实测值后，原图保持比例，卡牌与棋子共用同一物理尺度。",new Vector2(0,-105),new Vector2(990,96),20,muted);
            // The ruler always represents 100 physical millimetres, without applying the table-fit shrink.
            float rulerWidth=(float)new PhysicalDisplay{diagonalInches=displayProfile.diagonalInches}.UnitsPerMillimetre*100/2;
            Box(box,"100mmRuler",new Vector2(0,-205),new Vector2(rulerWidth,3),accent);
            for(int i=0;i<=10;i++) Box(box,"RulerTick",new Vector2(-rulerWidth/2+i*rulerWidth/10,-205),new Vector2(1,i%5==0?16:8),accent);
            Label(box,"100 mm 校准尺（不含整桌缩小系数）",new Vector2(0,-250),new Vector2(850,44),21,accent);
            var error=Label(box,"",new Vector2(0,-300),new Vector2(980,44),18,accent);
            Button(box,"恢复推算默认值",new Vector2(-255,-380),new Vector2(380,62),()=>ApplyDisplayProfile(new WhiteCastleDisplayProfile(),error));
            Button(box,"保存并应用",new Vector2(255,-380),new Vector2(380,62),()=>
            {
                var parsed=new float[5];
                for(int i=0;i<5;i++) if(!float.TryParse(fields[i].text,NumberStyles.Float,CultureInfo.InvariantCulture,out parsed[i])) {error.text="请输入有效数字。";return;}
                ApplyDisplayProfile(new WhiteCastleDisplayProfile {diagonalInches=parsed[0],mainWidthMm=parsed[1],mainHeightMm=parsed[2],
                    playerWidthMm=parsed[3],playerHeightMm=parsed[4],customDimensions=true},error);
            });
        }
        void ApplyDisplayProfile(WhiteCastleDisplayProfile profile,Text error)
        {
            try
            {
                profile.Validate();
                File.WriteAllText(DisplayProfilePath(),JsonUtility.ToJson(profile,true));
                displayProfile=profile;motion.DiscardImmediately();BuildTable();Refresh();
            }
            catch(Exception e) {error.text=e.Message;}
        }
        void ValidatePhysicalRuler()
        {
            var ruler=overlay.GetComponentsInChildren<RectTransform>().First(x=>x.name=="100mmRuler");var corners=new Vector3[4];ruler.GetWorldCorners(corners);
            double actual=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[3]));
            double expected=new PhysicalDisplay{diagonalInches=displayProfile.diagonalInches}.UnitsPerMillimetre*100;
            if(Math.Abs(actual-expected)>.1) throw new Exception("Calibration ruler was changed by the table shrink factor");
        }
        void ValidatePhysicalGeometry()
        {
            var scaler=root.GetComponent<CanvasScaler>();
            if(scaler.referenceResolution!=new Vector2(3840,2160)) throw new Exception("Physical layout requires a native 4K canvas");
            if(gestures.Any(g=>!g.IsPlacementValid())) throw new Exception("Physical blocks overlap or escape the canvas");
            var corners=new Vector3[4];board.GetWorldCorners(corners);
            float width=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[3]));
            double expected=displayProfile.mainWidthMm*physicalLayout.unitsPerMillimetre*physicalLayout.fitScale;
            if(Math.Abs(width-expected)>.1) throw new Exception("Main board physical width mismatch");
            foreach(var card in cardRects)
            {
                if(card.Key>=5 && card.Key<10) continue;
                card.Value.GetWorldCorners(corners);
                float actual=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[3]));
                double expectedCard=CardWidthMm*physicalLayout.unitsPerMillimetre*physicalLayout.fitScale;
                if(Math.Abs(actual-expectedCard)>.1) throw new Exception("Cards do not share the physical table scale");
            }
            var screen=new PhysicalDisplay{diagonalInches=displayProfile.diagonalInches}.Millimetres;
            var report="{\"canvas\":[3840,2160],\"diagonalInches\":"+displayProfile.diagonalInches.ToString(CultureInfo.InvariantCulture)+
                ",\"screenWidthMm\":"+screen.width.ToString("0.###",CultureInfo.InvariantCulture)+",\"screenHeightMm\":"+screen.height.ToString("0.###",CultureInfo.InvariantCulture)+
                ",\"fitScale\":"+physicalLayout.fitScale.ToString("0.######",CultureInfo.InvariantCulture)+",\"mainBoardWidthMm\":"+displayProfile.mainWidthMm.ToString(CultureInfo.InvariantCulture)+"}";
            File.WriteAllText(Path.Combine(ValidationPath(),"physical-layout-"+Game.State.players.Length+(physicalLayout.fitScale<1?"-shrunk":"")+".json"),report);
        }
    }
}

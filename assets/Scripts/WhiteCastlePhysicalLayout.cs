using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Tabletop;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        const float DisplayDiagonalInches=65;
        // Fixed estimates from the source art and 44 x 68 mm cards. User resizing
        // never changes individual dimensions or the ratios between components.
        const float MainWidthMm=660,MainHeightMm=660f*1150f/2250f;
        const float PlayerWidthMm=210,PlayerHeightMm=210f*1145f/1750f;
        const float PlayerHeaderMm=4,PlayerFooterMm=4,PlayerSideMm=6;
        const float PlayerControlsWidthMm=210,PlayerControlsHeightMm=13,PlayerControlsGapMm=3;
        const float CardWidthMm=44,CardHeightMm=68,DieSideMm=16;
        PhysicalLayoutResult physicalLayout;
        float BoardUnitsPerMm { get { return 1140f/MainWidthMm; } }
        float PlayerUnitsPerMm { get { return 1750f/PlayerWidthMm; } }
        float PlayerArtHeight { get { return PlayerHeightMm*PlayerUnitsPerMm; } }
        float PlayerArtOffset { get { return (PlayerFooterMm-PlayerHeaderMm-PlayerControlsHeightMm-PlayerControlsGapMm)*.5f*PlayerUnitsPerMm; } }
        float PlayerBlockWidthMm { get { return PlayerWidthMm+2*PlayerSideMm; } }
        float PlayerBlockHeightMm { get { return PlayerHeightMm+PlayerControlsHeightMm+PlayerControlsGapMm+PlayerHeaderMm+PlayerFooterMm; } }
        Vector2 PlayerArtCenter { get { return new Vector2(0,PlayerArtOffset); } }
        Vector2 PlayerControlsCenter { get { return PlayerArtCenter+new Vector2(0,(PlayerHeightMm*.5f+PlayerControlsGapMm+PlayerControlsHeightMm*.5f)*PlayerUnitsPerMm); } }
        float PhysicalUnits(RectTransform region)
        {return region.localScale.x*(region==board?BoardUnitsPerMm:PlayerUnitsPerMm);}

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
        void ResetTableLayout()
        {
            foreach(var gesture in gestures) gesture.ResetLayout();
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
        void ValidatePhysicalGeometry()
        {
            var scaler=root.GetComponent<CanvasScaler>();
            if(scaler.referenceResolution!=new Vector2(3840,2160)) throw new Exception("Physical layout requires a native 4K canvas");
            if(gestures.Any(g=>!g.IsPlacementValid())) throw new Exception("Physical blocks overlap or escape the canvas");
            foreach(var gesture in gestures)
            {
                var scale=gesture.transform.localScale;
                if(scale.x<=0 || scale.x!=scale.y || scale.x!=scale.z)
                    throw new Exception("Region aspect ratio changed during resizing");
            }
            var corners=new Vector3[4];
            foreach(var card in cardRects)
            {
                var region=card.Key<5?board:seats[card.Key-10];
                card.Value.GetWorldCorners(corners);
                float width=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[3]));
                if(Math.Abs(width-CardWidthMm*PhysicalUnits(region))>.1)
                    throw new Exception("Card width does not match its region scale");
            }
            var screen=new PhysicalDisplay{diagonalInches=DisplayDiagonalInches}.Millimetres;
            var report="{\"canvas\":[3840,2160],\"diagonalInches\":65"+
                ",\"screenWidthMm\":"+screen.width.ToString("0.###",CultureInfo.InvariantCulture)+",\"screenHeightMm\":"+screen.height.ToString("0.###",CultureInfo.InvariantCulture)+
                ",\"fitScale\":"+physicalLayout.fitScale.ToString("0.######",CultureInfo.InvariantCulture)+
                ",\"regionUnitsPerMm\":["+string.Join(",",gestures.Select(g=>PhysicalUnits((RectTransform)g.transform).ToString("0.######",CultureInfo.InvariantCulture)))+
                "],\"mainBoardWidthMm\":660}";
            File.WriteAllText(Path.Combine(ValidationPath(),"physical-layout-"+Game.State.players.Length+".json"),report);
        }
    }
}

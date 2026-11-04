using System;

namespace TabletopReference
{
    /// <summary>Physical dimensions in millimetres; independent of Unity and display DPI metadata.</summary>
    [Serializable]
    public struct PhysicalSize
    {
        public double width, height;
        public PhysicalSize(double width, double height) { this.width=width; this.height=height; }
        public void Validate()
        {
            if(double.IsNaN(width) || double.IsInfinity(width) || double.IsNaN(height) || double.IsInfinity(height) || width<=0 || height<=0)
                throw new ArgumentOutOfRangeException("size","Physical dimensions must be finite and positive.");
        }
    }

    [Serializable]
    public sealed class PhysicalDisplay
    {
        public int canvasWidth=3840, canvasHeight=2160;
        public double diagonalInches=65;
        public PhysicalSize Millimetres
        {
            get
            {
                if(canvasWidth<=0 || canvasHeight<=0 || double.IsNaN(diagonalInches) || double.IsInfinity(diagonalInches) || diagonalInches<=0)
                    throw new ArgumentOutOfRangeException("display");
                double factor=diagonalInches*25.4/Math.Sqrt((double)canvasWidth*canvasWidth+(double)canvasHeight*canvasHeight);
                return new PhysicalSize(canvasWidth*factor,canvasHeight*factor);
            }
        }
        public double UnitsPerMillimetre { get { return canvasWidth/Millimetres.width; } }
    }

    public sealed class PhysicalPlacement
    {
        public string id;
        public double x, y, rotation;
        public PhysicalSize millimetres;
    }

    public sealed class PhysicalLayoutResult
    {
        public double fitScale, unitsPerMillimetre;
        public PhysicalSize unscaledFootprint;
        public PhysicalPlacement[] placements;
    }

    /// <summary>
    /// Build the complete table at 1:1 first, including control blocks and gaps.
    /// Apply one shared scale, capped at one, only if that entire footprint cannot fit.
    /// </summary>
    public static class TabletopPhysicalLayout
    {
        /// <summary>
        /// Largest shared size factor at fixed region centres/angles. The caller tests all
        /// oriented regions, fixed controls and viewport bounds, then restores probe transforms.
        /// Shrinking must preserve validity; upperBound comes from viewport geometry, not a UI cap.
        /// </summary>
        public static double CollisionLimitedScale(Func<double,bool> canPlace,double minimum,double upperBound)
        {
            if(canPlace==null) throw new ArgumentNullException("canPlace");
            if(double.IsNaN(minimum) || double.IsInfinity(minimum) || minimum<=0 ||
                double.IsNaN(upperBound) || double.IsInfinity(upperBound) || upperBound<minimum)
                throw new ArgumentOutOfRangeException("scale");
            if(!canPlace(minimum)) throw new InvalidOperationException("The minimum scale must have a valid layout.");
            if(canPlace(upperBound)) return upperBound;
            double low=minimum,high=upperBound;
            for(int i=0;i<40;i++)
            {
                double middle=(low+high)*.5;
                if(canPlace(middle)) low=middle;else high=middle;
            }
            return low;
        }

        public static double UniformFit(PhysicalSize available,PhysicalSize required)
        {
            available.Validate();required.Validate();
            return Math.Min(1,Math.Min(available.width/required.width,available.height/required.height));
        }

        public static PhysicalLayoutResult Arrange(PhysicalDisplay display,int players,PhysicalSize mainBoard,
            PhysicalSize playerBlock,PhysicalSize controls,double gapMm=12,double edgeMm=12)
        {
            if(display==null) throw new ArgumentNullException("display");
            if(players<2 || players>4) throw new ArgumentOutOfRangeException("players");
            mainBoard.Validate();playerBlock.Validate();controls.Validate();
            if(double.IsNaN(gapMm) || double.IsInfinity(gapMm) || gapMm<0 || double.IsNaN(edgeMm) || double.IsInfinity(edgeMm) || edgeMm<0)
                throw new ArgumentOutOfRangeException("spacing");
            int bottomCount=(players+1)/2,topCount=players/2;
            double middleWidth=mainBoard.width+gapMm+controls.width;
            double middleHeight=Math.Max(mainBoard.height,controls.height);
            double rowWidth=bottomCount*playerBlock.width+(bottomCount-1)*gapMm;
            var footprint=new PhysicalSize(Math.Max(middleWidth,rowWidth),middleHeight+2*gapMm+2*playerBlock.height);
            var screen=display.Millimetres;
            var available=new PhysicalSize(screen.width-2*edgeMm,screen.height-2*edgeMm);
            double fit=UniformFit(available,footprint);
            var blocks=new PhysicalPlacement[players+2];
            blocks[0]=new PhysicalPlacement {id="main",x=-(controls.width+gapMm)/2,y=0,millimetres=mainBoard};
            blocks[1]=new PhysicalPlacement {id="controls",x=(mainBoard.width+gapMm)/2,y=0,millimetres=controls};
            for(int p=0;p<players;p++)
            {
                bool top=p>0 && p<=topCount;
                int count=top?topCount:bottomCount,column=top?p-1:p==0?0:p-topCount;
                blocks[p+2]=new PhysicalPlacement {id="player-"+p,
                    x=(column-(count-1)*.5)*(playerBlock.width+gapMm),
                    y=(top?1:-1)*(middleHeight/2+gapMm+playerBlock.height/2),
                    rotation=top?180:0,millimetres=playerBlock};
            }
            return new PhysicalLayoutResult {fitScale=fit,unitsPerMillimetre=display.UnitsPerMillimetre,
                unscaledFootprint=footprint,placements=blocks};
        }
    }
}

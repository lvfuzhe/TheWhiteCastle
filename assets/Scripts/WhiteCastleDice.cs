using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        // BGA die-tile slots on its 900 x 460 board: left/top + half the 20px tile.
        // State order is three rows per steward room, two per diplomat room, then the well.
        static readonly Vector2[] dieTileCenters={
            new Vector2(363,309),new Vector2(363,336),new Vector2(363,364),
            new Vector2(560,309),new Vector2(560,336),new Vector2(560,364),
            new Vector2(758,309),new Vector2(758,336),new Vector2(758,364),
            new Vector2(402,211),new Vector2(402,266),new Vector2(600,210),new Vector2(600,266),
            new Vector2(340,421),new Vector2(340,447)
        };
        Vector2 DieTilePoint(int index)
        {
            var art=FitArtwork(board.sizeDelta,new Vector2(2250,1150));var center=dieTileCenters[index];
            return new Vector2((center.x/900f-.5f)*art.x,(.5f-center.y/460f)*art.y);
        }
        Vector2 DieTileSize()
        {
            var art=FitArtwork(board.sizeDelta,new Vector2(2250,1150));return Vector2.one*(art.x*20f/900f);
        }
        IEnumerable<Die> BridgeLayoutDice()
        {
            var state=Game.State;
            if(state.phase==Phase.Playing && state.placed)
            {
                // Before confirmation, keep the hole left by the taken die. Derive its
                // original row from history so save/load, undo and replay agree as well.
                var frames=IsReplay?replay.frames:Recording.frames;
                for(int i=IsReplay?ReplayIndex:frames.Count-1;i>=0;i--)
                {
                    var before=frames[i].state;
                    if(before.phase!=state.phase || before.round!=state.round || before.turn!=state.turn || before.active!=state.active) break;
                    if(!before.placed) return before.bridge;
                }
            }
            return state.bridge;
        }
        bool SingleBridgeDieOnRight(int color,IEnumerable<Die> layout)
        {
            var row=layout.Where(d=>d.color==color).ToArray();if(row.Length!=1) return false;
            var frames=IsReplay?replay.frames:Recording.frames;
            for(int i=IsReplay?ReplayIndex:frames.Count-1;i>=0;i--)
            {
                var before=frames[i].state.bridge.Where(d=>d.color==color).OrderBy(d=>d.value).ThenBy(d=>d.id).ToArray();
                if(before.Length==2 && before.Any(d=>d.id==row[0].id))
                    return before[0].id==row[0].id; // The other (right) end was taken.
            }
            return false;
        }
        Vector2 BridgeDiePoint(int color,int index,int count,bool singleOnRight=false)
        {
            // Fixed left/right landing areas from BGA; evenly distribute the interior.
            float x=count<=1?(singleOnRight?250.8333f:75.8333f):Mathf.Lerp(75.8333f,250.8333f,index/(float)(count-1));
            return BoardPoint(x,new[]{178.3333f,390.8333f,604.1667f}[color]);
        }
        void AnimateBridgeDice(Dictionary<int,Vector2> sources)
        {
            foreach(var pair in sources)
            {
                if(!dieRects.TryGetValue(pair.Key,out var target) || Vector2.Distance(pair.Value,target.anchoredPosition)<.01f) continue;
                var source=Rect(board,"BridgeSlideSource",pair.Value,target.sizeDelta);
                target.gameObject.SetActive(false);
                motion.Fly(target.GetComponent<Image>().sprite,source,target,target.sizeDelta,duration:.32f,slide:true,
                    landed:()=>
                    {
                        if(target==null) return;target.gameObject.SetActive(true);
                        var pulse=target.GetComponent<TabletopTokenPulse>();pulse.SetAvailable(pulse.IsAvailable);
                    });
                Destroy(source.gameObject);
            }
        }
        void ValidateBridgeDice()
        {
            if(dieRects.Count!=Game.State.bridge.Count) throw new Exception("Smoke: bridge view has an incorrect number of dice");
            for(int color=0;color<3;color++)
            {
                var dice=Game.State.bridge.Where(d=>d.color==color).OrderBy(d=>d.value).ThenBy(d=>d.id).ToArray();
                for(int i=0;i<dice.Length;i++)
                {
                    var target=dieRects[dice[i].id];
                    if(!motion.IsBusy && !target.gameObject.activeInHierarchy) throw new Exception("Smoke: bridge die stayed hidden after sliding");
                    if(i>0 && target.anchoredPosition.x<=dieRects[dice[i-1].id].anchoredPosition.x)
                        throw new Exception("Smoke: bridge dice no longer follow ascending value/id order");
                    if(Game.State.phase!=Phase.Playing || !Game.State.placed)
                    {
                        float x=dice.Length==1?(SingleBridgeDieOnRight(color,Game.State.bridge)?250.8333f:75.8333f):75.8333f+175f*i/(dice.Length-1);
                        var expected=BoardPoint(x,new[]{178.3333f,390.8333f,604.1667f}[color]);
                        if(Vector2.Distance(target.anchoredPosition,expected)>.01f)
                            throw new Exception("Smoke: confirmed bridge dice do not occupy fixed ends with evenly spaced interiors");
                    }
                }
            }
        }
        Vector2 PlayerDomainPoint(int row)
        {
            // BGA: left=237, width=63; top=84/160/237, height=59 on a 700px board.
            return PlayerPoint(671.25f,new[]{283.75f,473.75f,666.25f}[row]);
        }
        Vector2 DiceStackOffset(Space space,int index,bool personal)
        {
            if(index==0 || personal) return Vector2.zero;
            // The first face stays at the exact printed center. Later dice rise above it.
            // The well can hold more than two dice; start another pair to its right.
            return BoardSizeMm((space.id==7?index/2*19:0)+index%2*4.8f,index%2*4.8f);
        }
        void RenderPlacedDice(RectTransform slot,Space space,bool personal)
        {
            var size=personal?PlayerSizeMm(DieSideMm,DieSideMm):BoardSizeMm(DieSideMm,DieSideMm);
            var shadowOffset=personal?PlayerSizeMm(1.1f,-1.5f):BoardSizeMm(1.1f,-1.5f);
            var depth=personal?PlayerSizeMm(0,-1.2f):BoardSizeMm(0,-1.2f);
            Color[] sides={new Color(.46f,.10f,.08f),new Color(.09f,.10f,.12f),new Color(.52f,.54f,.56f)};
            for(int index=0;index<space.dice.Count;index++)
            {
                var die=space.dice[index];var visual=Rect(slot,"PlacedDie_"+die.id,DiceStackOffset(space,index,personal),size);
                var shadow=Box(visual,"DieShadow",shadowOffset,size,new Color(0,0,0,index%2==1?.52f:.30f));
                shadow.GetComponent<TabletopRoundedRectGraphic>().cornerRadius=size.x*.13f;shadow.GetComponent<Graphic>().raycastTarget=false;
                var side=Box(visual,"DieSide",depth,size,sides[die.color]);
                side.GetComponent<TabletopRoundedRectGraphic>().cornerRadius=size.x*.12f;side.GetComponent<Graphic>().raycastTarget=false;
                var face=Image(visual,"DieFace","Bga/components/base/dice/"+Catalog.Colors[die.color]+"-"+die.value,Vector2.zero,size);
                placedDieRects[die.id]=face.rectTransform;
            }
        }
        void ValidatePlacedDice()
        {
            if(placedDieRects.Count!=Game.State.spaces.Sum(s=>s.dice.Count))
                throw new Exception("Smoke: occupied workstation is not rendering every die");
            var corners=new Vector3[4];
            foreach(var space in Game.State.spaces)
            {
                var slot=spaceRects[space.id];
                if(slot.Cast<Transform>().Count(t=>t.name.StartsWith("PlacedDie_"))!=space.dice.Count)
                    throw new Exception("Smoke: workstation dice count differs from its game state");
                for(int index=0;index<space.dice.Count;index++)
                {
                    var die=space.dice[index];var face=placedDieRects[die.id];var visual=(RectTransform)face.parent;
                    if(visual.parent!=slot || face.anchoredPosition!=Vector2.zero ||
                        (index==0 && visual.anchoredPosition!=Vector2.zero) ||
                        face.GetComponent<Image>().sprite!=Sprite("Bga/components/base/dice/"+Catalog.Colors[die.color]+"-"+die.value))
                        throw new Exception("Smoke: first die is off-center or a stacked face is incorrect");
                    face.GetWorldCorners(corners);
                    float side=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[3]));
                    if(Mathf.Abs(side-DieSideMm*PhysicalUnits((RectTransform)slot.parent))>.1f || visual.Find("DieSide")==null || visual.Find("DieShadow")==null ||
                        (!motion.IsBusy && !visual.gameObject.activeInHierarchy))
                        throw new Exception("Smoke: die scale, depth, shadow or landed visibility is incorrect");
                    if(index>0 && (visual.anchoredPosition==Vector2.zero || visual.GetSiblingIndex()<=placedDieRects[space.dice[index-1].id].parent.GetSiblingIndex()))
                        throw new Exception("Smoke: stacked dice do not expose the lower face in the correct drawing order");
                }
            }
        }
    }
}

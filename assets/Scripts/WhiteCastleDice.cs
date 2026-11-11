using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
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
                    if(Mathf.Abs(side-DieSideMm*PhysicalUnits)>.1f || visual.Find("DieSide")==null || visual.Find("DieShadow")==null ||
                        (!motion.IsBusy && !visual.gameObject.activeInHierarchy))
                        throw new Exception("Smoke: die scale, depth, shadow or landed visibility is incorrect");
                    if(index>0 && (visual.anchoredPosition==Vector2.zero || visual.GetSiblingIndex()<=placedDieRects[space.dice[index-1].id].parent.GetSiblingIndex()))
                        throw new Exception("Smoke: stacked dice do not expose the lower face in the correct drawing order");
                }
            }
        }
    }
}

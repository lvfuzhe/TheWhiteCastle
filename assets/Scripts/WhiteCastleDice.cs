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
                    landed:()=>ShowBridgeDie(target));
                Destroy(source.gameObject);
            }
        }
        static void ShowBridgeDie(RectTransform target)
        {
            if (target == null) return;
            target.gameObject.SetActive(true);
            var pulse = target.GetComponent<TabletopTokenPulse>();
            pulse.SetAvailable(pulse.IsAvailable);
        }
        Dictionary<int, RectTransform> CaptureRoundDice()
        {
            var sources = new Dictionary<int, RectTransform>();
            foreach (var pair in dieRects.Concat(placedDieRects))
                sources.Add(pair.Key, CaptureFlightSource(pair.Value, "RoundDieSource"));
            return sources;
        }
        void AnimateRoundDice(State previous, Dictionary<int, RectTransform> sources)
        {
            const float collectDuration = .4f;
            const float rollPause = .14f;
            var collection = Rect(board, "RoundDiceOnBridges", Vector2.zero, Vector2.zero);
            var oldDice = previous.bridge.Concat(previous.spaces.SelectMany(space => space.dice))
                .ToLookup(die => die.color);
            var bridgeIds = new HashSet<int>(previous.bridge.Select(die => die.id));

            int remaining = Game.State.bridge.Count;
            for (int color = 0; color < Catalog.Colors.Length; color++)
            {
                var collected = oldDice[color].OrderBy(die => die.value).ThenBy(die => die.id).ToArray();
                var rolled = Game.State.bridge.Where(die => die.color == color)
                    .OrderBy(die => die.value).ThenBy(die => die.id).ToArray();
                var faces = Enumerable.Range(1, 6).Select(value => Sprite(DieAsset(color, value))).ToArray();
                for (int index = 0; index < rolled.Length; index++)
                {
                    var die = collected[index];
                    var target = dieRects[rolled[index].id];
                    var size = target.sizeDelta;
                    var staged = DieFace(collection, "CollectedDie_" + die.id, die,
                        BridgeDiePoint(color, index, rolled.Length), size);
                    target.gameObject.SetActive(false);

                    // Dice still on this bridge slide into the restored row.
                    if (sources.TryGetValue(die.id, out var source) &&
                        Vector3.Distance(source.position, staged.rectTransform.position) > .01f)
                    {
                        staged.gameObject.SetActive(false);
                        motion.Fly(staged.sprite, source, staged.rectTransform, size, duration: collectDuration,
                            slide: bridgeIds.Contains(die.id),
                            landed: () => { if (staged != null) staged.gameObject.SetActive(true); });
                    }

                    float delay = collectDuration + rollPause + (color + index) * .04f;
                    motion.RollDie(staged, faces, die.value - 1, target.GetComponent<Image>().sprite, delay, () =>
                    {
                        if (staged != null) staged.gameObject.SetActive(false);
                        ShowBridgeDie(target);
                        if (--remaining == 0 && collection != null) Destroy(collection.gameObject);
                    }, rollSound: color == 0 && index == 0 ? () => sounds.Play(TableSound.Roll) : null);
                }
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
                        float x=dice.Length==1?(Game.State.SingleBridgeDieOnRight(color)?250.8333f:75.8333f):75.8333f+175f*i/(dice.Length-1);
                        var expected=BoardPoint(x,new[]{178.3333f,390.8333f,604.1667f}[color]);
                        if(Vector2.Distance(target.anchoredPosition+TabletopPieceDepth.DieBaseOffset(target.rect.size),expected)>.01f)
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
        Vector2 DiceStackOffset(int index,bool personal)
        {
            if(index==0 || personal) return Vector2.zero;
            // The bottom die rests on the printed center. Stagger later dice so both faces remain visible.
            return new Vector2(8.2909f, 8.2909f);
        }
        static readonly Vector2 BoardDieSize = new Vector2(27.6364f, 27.6364f);
        static readonly Vector2 PlayerDieSize = new Vector2(133.3333f, 133.3333f);
        static readonly Vector2 WellDieSize = new Vector2(19.8636f, 19.8636f);
        const int WellDicePerRow = 4;

        // Use the strip to the right of both reward tiles. Three rows can fit a full four-player round.
        Vector2 WellDiePoint(int index) => BoardArtworkPoint(913 + index % WellDicePerRow * 57,
            1036 + index / WellDicePerRow * 47);
        static string DieAsset(int color, int value) => "Bga/components/base/dice/" + Catalog.Colors[color] + "-" + value;
        Image DieFace(Transform parent,string name,Die die,Vector2 baseCenter,Vector2 size)
        {
            var face=Image(parent,name,DieAsset(die.color,die.value),
                baseCenter-TabletopPieceDepth.DieBaseOffset(size),size);
            face.gameObject.AddComponent<TabletopPieceDepth>().IsDie=true;
            return face;
        }
        static Vector2 PlacedDieSize(bool well, bool personal) => well ? WellDieSize : personal ? PlayerDieSize : BoardDieSize;

        void RenderPlacedDice(RectTransform slot,Space space,bool personal)
        {
            bool well = space.id == 7;
            var layout = well ? Rect(board, "WellDice", Vector2.zero, Vector2.zero) : slot;
            var size = PlacedDieSize(well, personal);
            for(int index=0;index<space.dice.Count;index++)
            {
                var die = space.dice[index];
                var center = well ? WellDiePoint(index) : DiceStackOffset(index, personal);
                var visual = Rect(layout, "PlacedDie_" + die.id, center, size);
                var face=DieFace(visual,"DieFace",die,Vector2.zero,size);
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
                bool well = space.id == 7;
                var layout = well ? (RectTransform)board.Find("WellDice") : slot;
                if (layout.Cast<Transform>().Count(t => t.name.StartsWith("PlacedDie_")) != space.dice.Count ||
                    (well && slot.Cast<Transform>().Any(t => t.name.StartsWith("PlacedDie_"))))
                    throw new Exception("Smoke: workstation dice count differs from its game state");
                for(int index=0;index<space.dice.Count;index++)
                {
                    var die=space.dice[index];var face=placedDieRects[die.id];var visual=(RectTransform)face.parent;
                    var baseCenter = face.TransformPoint(face.rect.center + TabletopPieceDepth.DieBaseOffset(face.rect.size));
                    var expectedBase = layout.TransformPoint(well ? WellDiePoint(index) : DiceStackOffset(index,space.owner>=0));
                    if(visual.parent!=layout || Vector3.Distance(baseCenter,expectedBase)>.01f ||
                        face.GetComponent<Image>().sprite!=Sprite("Bga/components/base/dice/"+Catalog.Colors[die.color]+"-"+die.value))
                        throw new Exception("Smoke: die base is off-center or a stacked face is incorrect");
                    face.GetWorldCorners(corners);
                    float side=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[3]));
                    if(Mathf.Abs(side-PlacedDieSize(well, space.owner >= 0).x * slot.parent.localScale.x)>.1f ||
                        face.GetComponent<TabletopPieceDepth>()?.IsDie!=true ||
                        (!motion.IsBusy && !visual.gameObject.activeInHierarchy))
                        throw new Exception("Smoke: die scale, depth, shadow or landed visibility is incorrect");
                    if(!well && index>0 && (visual.anchoredPosition==Vector2.zero || visual.GetSiblingIndex()<=placedDieRects[space.dice[index-1].id].parent.GetSiblingIndex()))
                        throw new Exception("Smoke: stacked dice do not expose the lower face in the correct drawing order");
                }
            }
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        void RaiseUiLayer(RectTransform layer,int order)
        {
            var canvas=layer.gameObject.AddComponent<Canvas>();canvas.overrideSorting=true;canvas.sortingOrder=order;
            canvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1;
            layer.gameObject.AddComponent<GraphicRaycaster>();
        }
        float LayoutActionRows(RectTransform content,List<RectTransform> buttons)
        {
            const float left=-505,firstRight=85,right=505,gap=8,rowGap=12;
            float x=left,y=0,rowHeight=52;
            foreach(var button in buttons)
            {
                float limit=y==0?firstRight:right;
                if(x+button.rect.width>limit)
                {x=left;y+=rowHeight+rowGap;rowHeight=52;}
                button.anchorMin=button.anchorMax=button.pivot=new Vector2(.5f,.5f);
                button.anchoredPosition=new Vector2(x+button.rect.width*.5f,y);
                x+=button.rect.width+gap;rowHeight=Mathf.Max(rowHeight,button.rect.height);
            }
            // Overflow extends in the player's local upward direction. The one-row anchor
            // remains fixed for layout/collision; additional buttons float over other modules.
            content.sizeDelta=new Vector2(1010,y+rowHeight);
            return y+rowHeight*.5f;
        }
        void ValidateActionRows()
        {
            foreach(var seat in seats.Take(Game.State.players.Length))
            {
                var controls=seat.Find("PlayerActions_"+Array.IndexOf(seats,seat)) as RectTransform;
                if(controls==null || controls.GetComponent<Canvas>()==null || !controls.GetComponent<Canvas>().overrideSorting ||
                    controls.GetComponentsInChildren<ScrollRect>(true).Length!=0 || controls.GetComponentsInChildren<Mask>(true).Length!=0 ||
                    controls.GetComponentsInChildren<RectMask2D>(true).Length!=0)
                    throw new Exception("Smoke: personal actions must float above modules without clipping or scrolling");
                if(controls.GetComponentsInChildren<TMP_Text>().Any(t=>t.transform.parent==controls &&
                    (t.text.StartsWith("第 ") || t.text.Contains("等待其他玩家") || t.text=="对局结束")))
                    throw new Exception("Smoke: personal status bar remains visible");
                foreach (var button in controls.GetComponentsInChildren<Button>())
                {
                    var color = button.targetGraphic.color;
                    if (button.GetComponent<TabletopTokenPulse>() != null ||
                        (!button.interactable && (color.r != color.g || color.g != color.b)))
                        throw new Exception("Smoke: personal buttons pulse or are not grey when disabled");
                }
            }
            if(IsReplay) return;
            var rects=auxiliaryChoiceButtons.Where(p=>p.Key!="free-toggle").Select(p=>(RectTransform)p.Value.transform).ToList();
            rects.Add((RectTransform)actions.Find("FreeActionsToggle"));
            rects.Add((RectTransform)actions.Find("Button_撤销"));rects.Add((RectTransform)actions.Find("Button_确定"));
            var corners=new Vector3[4];
            for(int i=0;i<rects.Count;i++)
            {
                rects[i].GetWorldCorners(corners);var points=corners.Select(c=>actions.InverseTransformPoint(c)).ToArray();
                if(points.Min(p=>p.x)<-525 || points.Max(p=>p.x)>525 || points.Min(p=>p.y)<-33)
                    throw new Exception("Smoke: action row grew sideways or downwards");
                for(int j=i+1;j<rects.Count;j++)
                {
                    var center=actions.InverseTransformPoint(rects[i].position);var other=actions.InverseTransformPoint(rects[j].position);
                    if(Mathf.Abs(center.x-other.x)<(rects[i].rect.width+rects[j].rect.width)*.5f-1 &&
                        Mathf.Abs(center.y-other.y)<(rects[i].rect.height+rects[j].rect.height)*.5f-1)
                        throw new Exception("Smoke: wrapped action buttons overlap one another");
                }
            }
        }
        IEnumerator SmokeActionRows(string output)
        {
            foreach(int player in new[]{0,1})
            {
                StartGame(4,5200+player);
                for(int step=0;Game.State.phase==Phase.Draft && step<300;step++)
                    Game.Apply(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
                if(Game.State.phase!=Phase.Playing) throw new Exception("Smoke: action-row setup did not finish drafting");
                var setup=Game.State.Copy();setup.active=player;setup.placed=true;setup.tasks.Clear();
                setup.players[player].resources=new[]{0,0,0,3,4,0,0};
                setup.tasks.Add(new Effect("order",1,0,Enumerable.Range(0,18).Select(i=>Catalog.Gain((Resource)(i%7),i%3+1)).ToArray()));
                Game=new Rules(setup);Recording=new Match();History.Append(Recording,Game.State,"Action rows validation");BuildTable();Refresh();
                if(player==1) seats[player].localScale*=.75f;
                yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                var fixedFree=(RectTransform)auxiliaryChoiceButtons["free-toggle"].transform;
                var fixedPosition=fixedFree.anchoredPosition;string before=JsonUtility.ToJson(Game.State);int frames=Recording.frames.Count;
                var effects=auxiliaryChoiceButtons.Where(p=>p.Key.StartsWith("effect:")).Select(p=>(RectTransform)p.Value.transform).ToArray();
                if(effects.Select(r=>r.anchoredPosition.y).Distinct().Count()<3)
                    throw new Exception("Smoke: eighteen rewards did not expand to multiple action rows");
                foreach(var button in auxiliaryChoiceButtons.Values.Where(b=>b.interactable)) ValidateButtonRaycast(button);
                var highest=effects.OrderByDescending(r=>r.anchoredPosition.y).First();
                if(seats[player].rect.Contains(seats[player].InverseTransformPoint(highest.position)))
                    throw new Exception("Smoke: upper action rows did not extend beyond the personal region");
                // A later sibling in the main canvas must not cover a floating action or steal its click.
                var blocker=Box(table,"OtherModuleForActionCheck",table.InverseTransformPoint(highest.position),new Vector2(240,100),panel);
                yield return new WaitForEndOfFrame();ValidateButtonRaycast(highest.GetComponent<Button>());
                Destroy(blocker.gameObject);yield return null;
                var stage=player==0?"bottom":"top";
                CaptureValidation(Path.Combine(output,"action-rows-"+stage+".png"));
                var corners=new Vector3[4];highest.GetWorldCorners(corners);
                var previous=corners.Select(c=>(Vector2)root.InverseTransformPoint(c)).ToArray();
                var seat=seats[player];var originalPosition=seat.anchoredPosition;var originalRotation=seat.localRotation;
                seat.anchoredPosition+=new Vector2(20,10);seat.localRotation*=Quaternion.Euler(0,0,12);
                yield return new WaitForEndOfFrame();ValidateActionRows();
                if(highest.rotation!=seat.rotation) throw new Exception("Smoke: floating action rows did not rotate with their player");
                highest.GetWorldCorners(corners);
                if(Vector2.Distance(previous[0],root.InverseTransformPoint(corners[0]))<1)
                    throw new Exception("Smoke: floating action rows did not follow the moved personal region");
                seat.anchoredPosition=originalPosition;seat.localRotation=originalRotation;
                ShowSettings();yield return new WaitForEndOfFrame();
                var pointer=new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current)
                    {position=RectTransformUtility.WorldToScreenPoint(UiEventCamera,highest.position)};
                var hits=new List<UnityEngine.EventSystems.RaycastResult>();UnityEngine.EventSystems.EventSystem.current.RaycastAll(pointer,hits);
                if(hits.Count==0 || !hits[0].gameObject.transform.IsChildOf(overlay))
                    throw new Exception("Smoke: floating actions cover a settings modal");
                CloseOverlay();yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                auxiliaryChoiceButtons["free-toggle"].onClick.Invoke();yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                foreach(var button in auxiliaryChoiceButtons.Values.Where(b=>b.interactable)) ValidateButtonRaycast(button);
                auxiliaryChoiceButtons["free-toggle"].onClick.Invoke();yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                if(JsonUtility.ToJson(Game.State)!=before || Recording.frames.Count!=frames ||
                    ((RectTransform)auxiliaryChoiceButtons["free-toggle"].transform).anchoredPosition!=fixedPosition)
                    throw new Exception("Smoke: expanding/collapsing action rows changed the match or moved fixed controls");
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="effect:17"));while(motion.IsBusy) yield return null;
                if(Recording.frames.Count!=frames+1) throw new Exception("Smoke: top-row reward could not be executed");
                Undo();yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                if(JsonUtility.ToJson(Game.State)!=before || Recording.frames.Count!=frames)
                    throw new Exception("Smoke: wrapped reward undo did not restore the match");
                Debug.Log("WHITE_CASTLE_ACTION_ROWS_OK: "+stage+"; three rows, overflow hit testing, rotation, scaling, modal layering and undo");
                ResetTableLayout();
            }
        }
    }
}

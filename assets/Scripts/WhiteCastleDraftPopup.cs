using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        bool draftShown=true;
        int draftOwner=-1;
        RectTransform draftPopup;
        readonly List<RectTransform> draftCardRects=new List<RectTransform>();

        void ClearDraftPopup()
        {
            draftPopup=null;draftCardRects.Clear();
            if(draftLayer!=null) Clear(draftLayer);
        }
        void BuildDraftPopup(Choice[] choices)
        {
            const float gap=6,padding=6;
            float width=choices.Length*CardWidthMm+(choices.Length-1)*gap+2*padding;
            float height=2*CardHeightMm+gap+24;
            draftPopup=Box(draftLayer,"StartingCombinations",Vector2.zero,PlayerSizeMm(width,height),new Color(.06f,.13f,.15f,1));
            Label(draftPopup,"选择起始资源与行动牌",PlayerSizeMm(0,height*.5f-12),PlayerSizeMm(width-8,12),Mathf.RoundToInt(5*PlayerUnitsPerMm),accent);
            for(int i=0;i<choices.Length;i++)
            {
                var choice=choices[i];int index=int.Parse(choice.id.Split(':')[1]);
                var pair=Button(draftPopup,"",PlayerSizeMm((i-(choices.Length-1)*.5f)*(CardWidthMm+gap),-6),
                    PlayerSizeMm(CardWidthMm,2*CardHeightMm+gap),()=>Choose(choice.id),true,Color.clear);
                pair.name="BoardAction_"+choice.id;boardChoiceButtons[choice.id]=pair;
                Glow((RectTransform)pair.transform,true);Relay((RectTransform)pair.transform,seats[Game.State.active]);
                float cardY=(CardHeightMm+gap)*.5f;
                var resources=Image(pair.transform,"Resources",choice.asset,PlayerSizeMm(0,cardY),PlayerSizeMm(CardWidthMm,CardHeightMm));
                var action=Image(pair.transform,"StartingAction",Catalog.Cards[Game.State.draftActions[index]].Asset,
                    PlayerSizeMm(0,-cardY),PlayerSizeMm(CardWidthMm,CardHeightMm));
                resources.raycastTarget=true;action.raycastTarget=true;
                draftCardRects.Add(resources.rectTransform);draftCardRects.Add(action.rectTransform);
            }
            UpdateDraftPopupPose();
        }
        void UpdateDraftPopupPose()
        {
            if(draftPopup==null || draftOwner<0 || seats[draftOwner]==null) return;
            var seat=seats[draftOwner];
            float scale=draftLayer.InverseTransformVector(seat.TransformVector(Vector3.right)).magnitude;
            draftPopup.localScale=Vector3.one*scale;draftPopup.rotation=seat.rotation;
            var point=new Vector3(0,seat.rect.yMax+6*PlayerUnitsPerMm+draftPopup.rect.height*.5f,0);
            draftPopup.anchoredPosition=draftLayer.InverseTransformPoint(seat.TransformPoint(point));
            // Keep the entire fixed-size popup visible after a player drags or rotates their panel.
            var corners=new Vector3[4];draftPopup.GetWorldCorners(corners);
            var local=corners.Select(c=>draftLayer.InverseTransformPoint(c)).ToArray();
            var bounds=draftLayer.rect;var delta=Vector2.zero;
            float left=local.Min(c=>c.x),right=local.Max(c=>c.x),bottom=local.Min(c=>c.y),top=local.Max(c=>c.y);
            if(left<bounds.xMin+12) delta.x=bounds.xMin+12-left;
            else if(right>bounds.xMax-12) delta.x=bounds.xMax-12-right;
            if(bottom<bounds.yMin+12) delta.y=bounds.yMin+12-bottom;
            else if(top>bounds.yMax-12) delta.y=bounds.yMax-12-top;
            draftPopup.anchoredPosition+=delta;
        }
        void ValidateDraftPopup()
        {
            if(draftPopup==null || draftCardRects.Count!=Game.Choices().Count(c=>c.id.StartsWith("draft:"))*2)
                throw new Exception("Smoke: starting-card popup is missing");
            UpdateDraftPopupPose();Canvas.ForceUpdateCanvases();
            var seat=seats[Game.State.active];var corners=new Vector3[4];
            if(Quaternion.Angle(draftPopup.rotation,seat.rotation)>.01f)
                throw new Exception("Smoke: starting-card popup does not face its player");
            foreach(var card in draftCardRects)
            {
                card.GetWorldCorners(corners);
                float width=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[3]));
                float height=Vector3.Distance(root.InverseTransformPoint(corners[0]),root.InverseTransformPoint(corners[1]));
                float units=PhysicalUnits(seat);
                if(Mathf.Abs(width-CardWidthMm*units)>.1f || Mathf.Abs(height-CardHeightMm*units)>.1f)
                    throw new Exception("Smoke: starting cards do not match table card dimensions");
            }
            var center=seat.InverseTransformPoint(draftPopup.position);
            if(center.y<=seat.rect.yMax) throw new Exception("Smoke: starting-card popup is not above its player");
            var pair=boardChoiceButtons.First(c=>c.Key.StartsWith("draft:")).Value;
            ValidateButtonRaycast(pair,draftCardRects[0]);
        }
        void ValidateButtonRaycast(Button button,RectTransform hitArea=null)
        {
            Canvas.ForceUpdateCanvases();
            var graphic=hitArea==null?button.targetGraphic:hitArea.GetComponent<Graphic>();var label=button.GetComponentInChildren<TMP_Text>();
            if(!button.interactable || graphic.canvasRenderer.cull || (label!=null && !string.IsNullOrEmpty(label.text) && label.canvasRenderer.cull))
                throw new Exception("Smoke: legal action button is hidden or culled");
            var pointer=new PointerEventData(EventSystem.current){position=RectTransformUtility.WorldToScreenPoint(UiEventCamera,hitArea==null?button.transform.position:hitArea.position)};
            var hits=new List<RaycastResult>();EventSystem.current.RaycastAll(pointer,hits);
            if(hits.Count==0 || (hits[0].gameObject!=button.gameObject && !hits[0].gameObject.transform.IsChildOf(button.transform)))
                throw new Exception("Smoke: legal action button is obscured or outside its clipping mask: "+button.name+"; depth="+graphic.depth+"; hits="+string.Join(",",hits.Take(4).Select(h=>h.gameObject.name).ToArray()));
        }
        void ValidateNormalDice()
        {
            Canvas.ForceUpdateCanvases();
            foreach(var rect in dieRects.Values)
            {
                var image=rect.GetComponent<Image>();var button=rect.GetComponent<Button>();
                if(image.color!=Color.white || button.transition!=Selectable.Transition.None || image.canvasRenderer.GetColor().a<.99f)
                    throw new Exception("Smoke: bridge dice were dimmed based on availability");
                if(rect.GetComponent<TabletopPieceDepth>()?.IsDie!=true)
                    throw new Exception("Smoke: bridge die is missing its depth effect");
                if(rect.GetComponent<TabletopTokenPulse>().IsAvailable!=button.interactable)
                    throw new Exception("Smoke: selectable dice are missing their pulsing highlight");
                if(!motion.IsBusy && (rect.Find("LegalGlow").GetComponent<Image>().enabled!=button.interactable ||
                    rect.Find("LegalFill").GetComponent<Graphic>().enabled!=button.interactable))
                    throw new Exception("Smoke: a bridge die lost its highlight after moving");
            }
        }
    }
}

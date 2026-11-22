using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        sealed class ActionButtonPart
        {
            public string text,icon;
            public ActionButtonPart(string text=null,string icon=null) {this.text=text;this.icon=icon;}
        }
        static string ResourceIcon(Resource resource)
        {
            return new[]{"food","iron","pearl","coin","seal","vp","action-passage-of-time","resource"}[(int)resource];
        }
        static void AddResourceParts(List<ActionButtonPart> parts,Resource resource,string quantity)
        {
            parts.Add(new ActionButtonPart(icon:ResourceIcon(resource)));
            parts.Add(new ActionButtonPart(quantity));
        }
        static void AddEffectParts(List<ActionButtonPart> parts,Effect effect)
        {
            switch(effect.kind)
            {
                case "gain":
                    AddResourceParts(parts,(Resource)effect.arg,"+"+effect.amount);return;
                case "all":
                    bool first=true;
                    foreach(var child in effect.children)
                    {
                        if(!first) parts.Add(new ActionButtonPart("＋"));
                        AddEffectParts(parts,child);first=false;
                    }
                    return;
                case "pay":
                    parts.Add(new ActionButtonPart("支付"));
                    AddResourceParts(parts,(Resource)effect.arg,effect.amount.ToString());
                    parts.Add(new ActionButtonPart("→"));AddEffectParts(parts,effect.children[0]);return;
            }
            string icon=null;
            switch(effect.kind)
            {
                case "lantern":icon="action-lantern";break;
                case "well":icon="action-well";break;
                case "courtier":case "audience":case "climb":icon="action-courtier";break;
                case "gardener":icon="action-gardener";break;
                case "garden-repeat":icon="action-gardener";break;
                case "warrior":icon="action-warrior";break;
                case "domain":case "tile-color":icon="action-personal-domain";break;
                case "influence":icon="action-passage-of-time";break;
                case "tile-any":icon="action-any-die-tile";break;
                case "tile-red":icon="action-red-die-tile";break;
                case "tile-black":icon="action-black-die-tile";break;
                case "tile-white":icon="action-white-die-tile";break;
                case "tile-light":icon="action-light-background";break;
            }
            if(icon!=null) parts.Add(new ActionButtonPart(icon:icon));
            parts.Add(new ActionButtonPart(Catalog.Describe(effect)));
        }
        List<ActionButtonPart> AuxiliaryButtonParts(string id)
        {
            var parts=new List<ActionButtonPart>();
            if(id.StartsWith("resource:"))
            {
                parts.Add(new ActionButtonPart("获得"));
                AddResourceParts(parts,(Resource)int.Parse(id.Split(':')[1]),"+1");
            }
            else if(id.StartsWith("trade:"))
            {
                var resource=(Resource)int.Parse(id.Split(':')[1]);
                AddResourceParts(parts,Resource.Seal,resource==Resource.Coin?"1":"2");
                parts.Add(new ActionButtonPart("→"));AddResourceParts(parts,resource,"1");
            }
            else if(id.StartsWith("effect:") || id.StartsWith("pay-effect:"))
            {
                var task=Game.State.tasks[0];
                var effect=task.children[int.Parse(id.Split(':')[1])];
                AddEffectParts(parts,task.kind=="round-gardens"?Catalog.Garden(Game.State.gardens[effect.arg]):effect);
            }
            else if(id=="pay") AddEffectParts(parts,Game.State.tasks[0]);
            else if(id=="claim-seals")
            {
                parts.Add(new ActionButtonPart("领取"));
                AddResourceParts(parts,Resource.Seal,"+"+Game.State.tasks[0].amount);
            }
            else if(id=="cross")
            {
                parts.Add(new ActionButtonPart("支付"));int influence=Game.Current.Get(Resource.Influence);
                AddResourceParts(parts,Resource.Seal,Rules.InfluenceCrossingCost(influence).ToString());
                parts.Add(new ActionButtonPart("→"));parts.Add(new ActionButtonPart(icon:"action-passage-of-time"));
                parts.Add(new ActionButtonPart(Catalog.CrossCheckpoint));
            }
            return parts;
        }
        Button AuxiliaryButton(Transform parent,string id,string label,Action action)
        {
            var parts=AuxiliaryButtonParts(id);
            var button=Button(parent,label,Vector2.zero,new Vector2(Mathf.Clamp(label.Length*24+24,128,330),48),action,personal:true);
            if(parts.Count==0) return button;
            Clear(button.transform);
            // BGA embeds its original resource/action art next to quantities in the button.
            // Real Image children stay sharp and inherit the panel's rotation, scale and stencil mask.
            var row=Rect(button.transform,"ActionContent",Vector2.zero,Vector2.zero);
            var elements=new List<RectTransform>();float width=0;bool exchange=id.StartsWith("trade:");float gap=exchange?3:4;
            foreach(var part in parts)
            {
                RectTransform element;
                if(part.icon!=null)
                    element=Image(row,"ActionIcon_"+part.icon,"Bga/components/base/icons/"+part.icon,Vector2.zero,Vector2.one*(exchange?28:32)).rectTransform;
                else
                {
                    var text=Label(row,part.text,Vector2.zero,new Vector2(1,38),20);
                    text.enableWordWrapping=false;text.overflowMode=TextOverflowModes.Overflow;
                    element=text.rectTransform;element.sizeDelta=new Vector2(Mathf.Ceil(text.GetPreferredValues(part.text).x),38);
                }
                width+=element.sizeDelta.x+gap;elements.Add(element);
            }
            width-=gap;row.sizeDelta=new Vector2(width,38);float x=-width*.5f;
            foreach(var element in elements)
            {element.anchoredPosition=new Vector2(x+element.sizeDelta.x*.5f,0);x+=element.sizeDelta.x+gap;}
            ((RectTransform)button.transform).sizeDelta=new Vector2(Mathf.Max(128,width+(exchange?16:24)),48);
            return button;
        }
        void ValidateAuxiliaryIcons()
        {
            if(IsReplay) return;
            var corners=new Vector3[4];
            foreach(var entry in auxiliaryChoiceButtons)
            {
                var row=entry.Value.transform.Find("ActionContent") as RectTransform;
                if(row==null)
                {
                    if(entry.Key.StartsWith("card-row:") || entry.Key.StartsWith("resource:") || entry.Key.StartsWith("effect:") || entry.Key.StartsWith("pay-effect:") ||
                        entry.Key.StartsWith("trade:") || entry.Key=="pay" || entry.Key=="cross" || entry.Key=="claim-seals")
                        throw new Exception("Smoke: auxiliary reward/exchange button has no inline content: "+entry.Key);
                    continue;
                }
                var button=(RectTransform)entry.Value.transform;
                foreach(RectTransform element in row)
                {
                    element.GetWorldCorners(corners);
                    foreach(var corner in corners)
                        if(!button.rect.Contains(button.InverseTransformPoint(corner)))
                            throw new Exception("Smoke: auxiliary icon/quantity escapes its button: "+entry.Key);
                    var image=element.GetComponent<Image>();
                    if(image!=null && (image.sprite==null || image.raycastTarget || !image.preserveAspect))
                        throw new Exception("Smoke: auxiliary icon is missing, distorted or intercepts clicks: "+entry.Key);
                    var text=element.GetComponent<TMP_Text>();
                    if(text!=null && (text.enableWordWrapping || text.GetPreferredValues(text.text).x>element.rect.width+.1f))
                        throw new Exception("Smoke: auxiliary quantity text is truncated: "+entry.Key);
                }
            }
        }
    }
}

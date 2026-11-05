using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        readonly Dictionary<string,Button> boardChoiceButtons=new Dictionary<string,Button>();
        readonly Dictionary<string,Button> auxiliaryChoiceButtons=new Dictionary<string,Button>();

        static bool IsBoardEffect(Effect effect)
        {
            string[] kinds={"principal-choice","courtier","audience","climb","gardener","warrior","domain","light","favor"};
            return kinds.Contains(effect.kind) || effect.kind.StartsWith("tile-") || effect.children.Any(IsBoardEffect);
        }
        bool IsAuxiliaryChoice(Choice choice)
        {
            string id=choice.id;
            if(id=="skip" || id=="stop" || id=="pay" || id=="cross" || id.StartsWith("resource:")) return true;
            return id.StartsWith("effect:") && !IsBoardEffect(Game.State.tasks[0].children[int.Parse(id.Split(':')[1])]);
        }
        Button BoardAction(Choice choice,RectTransform parent,Vector2 position,Vector2 size,string text="")
        {
            var button=Button(parent,text,position,size,()=>Choose(choice.id),true,new Color(.95f,.76f,.25f,.12f));
            button.name="BoardAction_"+choice.id;boardChoiceButtons[choice.id]=button;
            Glow((RectTransform)button.transform,true);
            var owner=gestures.First(g=>parent==g.transform || parent.IsChildOf(g.transform));
            Relay((RectTransform)button.transform,(RectTransform)owner.transform);
            if(!string.IsNullOrEmpty(text)) button.GetComponentInChildren<Text>().fontSize=owner.transform==board?16:42;
            return button;
        }
        void CardRowAction(Choice choice,RectTransform card,int row,int count)
        {
            float height=card.rect.height/count;
            BoardAction(choice,card,new Vector2(0,card.rect.height*.5f-(row+.5f)*height),new Vector2(card.rect.width,height));
        }
        static Vector2 CourtierPoint(int room)
        { return room==0?new Vector2(1015,715):room==6?new Vector2(765,226):roomPoints[room-1]; }
        void InvokeTableChoice(Choice choice)
        {
            if(choice.id.StartsWith("place:"))
            {
                var parts=choice.id.Split(':');int die=int.Parse(parts[1]),space=int.Parse(parts[2]);
                dieRects[die].GetComponent<Button>().onClick.Invoke();spaceRects[space].GetComponent<Button>().onClick.Invoke();return;
            }
            if(choice.id.StartsWith("climb:")) boardChoiceButtons["courtier:"+choice.id.Split(':')[1]].onClick.Invoke();
            Button button;
            if(boardChoiceButtons.TryGetValue(choice.id,out button) || auxiliaryChoiceButtons.TryGetValue(choice.id,out button))
            {button.onClick.Invoke();return;}
            if(choice.id=="confirm") {actions.GetComponentsInChildren<Button>().First(b=>b.name=="Button_确认").onClick.Invoke();return;}
            throw new Exception("No table or auxiliary control for legal choice: "+choice.id);
        }
        static string ActionFamily(Effect effect)
        {
            if(effect.kind=="courtier" || effect.kind=="audience" || effect.kind=="climb") return "courtier";
            if(effect.kind=="gardener" || effect.kind=="warrior") return effect.kind;
            foreach(var child in effect.children) {var family=ActionFamily(child);if(family!=null) return family;}
            return null;
        }
        void RefreshBoardActions(List<Choice> choices)
        {
            if(IsReplay) return;
            var s=Game.State;int player=s.active;
            // The initial resource/action pairs are selected directly on the main board.
            var drafts=choices.Where(c=>c.id.StartsWith("draft:")).ToArray();
            if(drafts.Length>0)
            {
                var tray=Box(board,"StartingCombinations",Vector2.zero,board.sizeDelta*new Vector2(.94f,.84f),panel);
                Label(tray,"选择起始资源与行动牌",new Vector2(0,tray.rect.height*.5f-22),new Vector2(700,38),24,accent);
                float w=(tray.rect.width-24)/drafts.Length;
                for(int i=0;i<drafts.Length;i++)
                {
                    int index=int.Parse(drafts[i].id.Split(':')[1]);
                    var pair=BoardAction(drafts[i],tray,new Vector2((i-(drafts.Length-1)*.5f)*w,-8),new Vector2(w-8,tray.rect.height-66));
                    Image(pair.transform,"Resources",drafts[i].asset,new Vector2(0,70),BoardSizeMm(CardWidthMm,CardHeightMm));
                    Image(pair.transform,"StartingAction",Catalog.Cards[s.draftActions[index]].Asset,new Vector2(0,-70),BoardSizeMm(CardWidthMm,CardHeightMm));
                }
            }
            foreach(var choice in choices)
            {
                var parts=choice.id.Split(':');int index;
                switch(parts[0])
                {
                    case "garden":
                        index=int.Parse(parts[1]);
                        BoardAction(choice,board,BoardPoint(80+(index%2)*164,297+(index/2)*213),BoardSizeMm(CardHeightMm,CardWidthMm));break;
                    case "yard":
                        index=int.Parse(parts[1]);
                        BoardAction(choice,board,BoardPoint(index==0?1335:index==1?1325:1135,index==0?370:index==1?191:192),BoardSizeMm(40,30));break;
                    case "audience":
                        BoardAction(choice,board,BoardPoint(1015,715),BoardSizeMm(35,20),"觐见");break;
                    case "domain":
                        index=int.Parse(parts[1]);
                        BoardAction(choice,seats[player],PlayerPoint(675,285+index*190),PlayerSizeMm(22,22));break;
                    case "favor":
                        index=int.Parse(parts[1]);
                        BoardAction(choice,board,BoardPoint(765,226)+BoardSizeMm((index-1)*CardHeightMm/3,0),BoardSizeMm(CardHeightMm/3,CardWidthMm));break;
                    case "tile":
                        index=int.Parse(parts[1]);
                        CardRowAction(choice,cardRects[index],int.Parse(parts[2]),Catalog.Cards[s.rooms[index]].rows.Length);break;
                    case "light":
                        int cardId=s.tasks[0].arg>0?s.tasks[0].arg:s.players[player].actionCard;
                        int room=Array.IndexOf(s.rooms,cardId);var target=cardRects[room>=0?room:10+player];
                        CardRowAction(choice,target,int.Parse(parts[1]),Catalog.Cards[cardId].rows.Length);break;
                    case "well-tile":
                        BoardAction(choice,board,BoardPoint(567,705+int.Parse(parts[1])*42),BoardSizeMm(16,16));break;
                    case "principal":
                        index=parts[1]=="courtier"?0:parts[1]=="gardener"?1:2;
                        BoardAction(choice,seats[player],PlayerPoint(1080,285+index*190),PlayerSizeMm(61,20),choice.label);break;
                    case "effect":
                        var effect=s.tasks[0].children[int.Parse(parts[1])];
                        if(!IsBoardEffect(effect)) break;
                        string family=ActionFamily(effect);index=family=="courtier"?0:family=="gardener"?1:2;
                        // Different alternatives occupy separate bands on the relevant reserve row.
                        var siblings=choices.Where(c=>c.id.StartsWith("effect:") && IsBoardEffect(s.tasks[0].children[int.Parse(c.id.Split(':')[1])]) && ActionFamily(s.tasks[0].children[int.Parse(c.id.Split(':')[1])])==family).ToList();
                        float rowHeight=20f/siblings.Count;
                        BoardAction(choice,seats[player],PlayerPoint(1080,285+index*190)+PlayerSizeMm(0,(siblings.IndexOf(choice)-(siblings.Count-1)*.5f)*rowHeight),PlayerSizeMm(61,rowHeight),choice.label);break;
                }
            }
            var climbs=choices.Where(c=>c.id.StartsWith("climb:")).ToArray();
            foreach(var group in climbs.GroupBy(c=>int.Parse(c.id.Split(':')[1])))
            {
                int piece=group.Key,location=s.players[player].courtiers[piece];
                var peers=climbs.Select(c=>int.Parse(c.id.Split(':')[1])).Distinct().Where(i=>s.players[player].courtiers[i]==location).ToList();
                var source=CourtierPoint(location)+new Vector2(player*16,38);
                var selection=Button(board,(piece+1).ToString(),BoardPoint(source.x,source.y)+BoardSizeMm((peers.IndexOf(piece)-(peers.Count-1)*.5f)*12,0),BoardSizeMm(10,10),()=>{selectedCourtier=piece;Refresh();});
                selection.name="SelectCourtier_"+piece;boardChoiceButtons["courtier:"+piece]=selection;
                Glow((RectTransform)selection.transform,true);Relay((RectTransform)selection.transform,board);
                if(piece!=selectedCourtier) continue;
                foreach(var choice in group)
                {
                    int room=int.Parse(choice.id.Split(':')[2]);var point=CourtierPoint(room);
                    BoardAction(choice,board,BoardPoint(point.x,point.y),BoardSizeMm(room==6?60:40,room==6?35:55));
                }
            }
        }
    }
}

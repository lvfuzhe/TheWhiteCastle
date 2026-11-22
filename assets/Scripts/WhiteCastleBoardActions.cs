using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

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
            if(id=="pay" || id=="skip" || id=="stop" || id=="cross" || id=="claim-seals" ||
                id.StartsWith("skip-effect:") || id.StartsWith("resource:") || id.StartsWith("trade:")) return true;
            return id.StartsWith("effect:") && !IsBoardEffect(Game.State.tasks[0].children[int.Parse(id.Split(':')[1])]);
        }
        Button BoardAction(Choice choice,RectTransform parent,Vector2 position,Vector2 size)
        {
            var button=Button(parent,"",position,size,()=>Choose(choice.id),true,Color.clear);
            button.name="BoardAction_"+choice.id;boardChoiceButtons[choice.id]=button;
            Glow((RectTransform)button.transform,true,true);
            var owner=gestures.First(g=>parent==g.transform || parent.IsChildOf(g.transform));
            Relay((RectTransform)button.transform,(RectTransform)owner.transform);
            return button;
        }
        // Diplomat cards 201-208 have a large lower scroll, while 209-212 have a large upper one.
        static readonly Rect[] DiplomatLowerTallBounds =
        {
            UnityEngine.Rect.MinMaxRect(0f, .035f, .96f, .34f),
            UnityEngine.Rect.MinMaxRect(0f, .35f, .96f, .95f)
        };
        static readonly Rect[] DiplomatUpperTallBounds =
        {
            UnityEngine.Rect.MinMaxRect(0f, .035f, .96f, .645f),
            UnityEngine.Rect.MinMaxRect(0f, .655f, .96f, .95f)
        };

        void CardRowAction(Choice choice, RectTransform card, int row, int cardId)
        {
            int count = Catalog.Cards[cardId].rows.Length;
            if (count == 2)
            {
                var art = FitArtwork(card.rect.size, card.GetComponent<Image>().sprite.rect.size);
                var bounds = (cardId <= 208 ? DiplomatLowerTallBounds : DiplomatUpperTallBounds)[row];
                var center = new Vector2(bounds.center.x - .5f, .5f - bounds.center.y);
                BoardAction(choice, card, Vector2.Scale(art, center), Vector2.Scale(art, bounds.size));
                return;
            }
            float height=card.rect.height/count;
            BoardAction(choice,card,new Vector2(0,card.rect.height*.5f-(row+.5f)*height),new Vector2(card.rect.width,height));
        }
        static Vector2 CourtierPoint(int room)
        { return room==0?new Vector2(1015,715):roomPoints[room-1]; }

        void DaimyoFavorAction(Choice choice, int slot)
        {
            var size = DaimyoCardSize();
            var center = DaimyoFavorPoint(slot);
            center.y = DaimyoCardPoint().y;
            BoardAction(choice, board, center, new Vector2(size.x / 3f, size.y));
        }
        // Bounds in the board artwork's 900 × 460 coordinates, ordered by iron cost.
        static readonly Rect[] trainingYardBounds =
        {
            new Rect(751, 188, 112, 82),
            new Rect(779, 99, 112, 82),
            new Rect(656, 99, 112, 82)
        };
        // The five-iron yard has a front tile in the left slot and a back tile to its right.
        static readonly Rect[] trainingYardTileBounds =
        {
            new Rect(752, 189, 46, 35.47264f),
            new Rect(780, 100, 46, 35.47264f),
            new Rect(656, 100, 46, 35.47264f),
            new Rect(709, 100, 46, 35.47264f)
        };
        static readonly Vector2 WarriorPieceSize = new Vector2(23, 28);

        Rect TrainingYardBoardRect(Rect artworkBounds)
        {
            var art = FitArtwork(board.sizeDelta, new Vector2(2250, 1150));
            var scale = art.x / 900f;
            var bottomLeft = new Vector2(artworkBounds.xMin - 450f, 230f - artworkBounds.yMax) * scale;
            return new Rect(bottomLeft, artworkBounds.size * scale);
        }

        Vector2 WarriorPiecePoint(int yard, int player)
        {
            var bounds = TrainingYardBoardRect(trainingYardBounds[yard]);
            const float colorPitch = 30f;
            float lane = player - (Game.State.players.Length - 1) * .5f;
            float frontSlotY = bounds.yMin + 26.5f;
            return new Vector2(bounds.center.x + lane * colorPitch, frontSlotY + (ReserveSlots - 1) * WarriorStackStep);
        }

        void TrainingYardAction(Choice choice, int tile)
        {
            var artwork = (RectTransform)board.Find("YardTile_" + tile);
            artwork.GetComponent<Image>().raycastTarget = false;
            var outline = Rect(artwork, "LegalGlow", Vector2.zero, artwork.sizeDelta)
                .gameObject.AddComponent<TabletopYardOutline>();
            var pulse = artwork.gameObject.AddComponent<TabletopTokenPulse>();
            pulse.Configure(outline, boardTarget: true, expand: false);
            pulse.SetAvailable(true);

            var button = artwork.gameObject.AddComponent<Button>();
            button.targetGraphic = outline;
            button.transition = Selectable.Transition.None;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() => Choose(choice.id));
            boardChoiceButtons[choice.id] = button;
        }

        Vector2 OutsideActionPoint(string family)
        {
            float x=family=="gardener"?710:family=="courtier"?790:870;
            var art=FitArtwork(board.sizeDelta,new Vector2(2250,1150));
            return new Vector2((x/900f-.5f)*art.x,(.5f-438f/460f)*art.y);
        }
        void InvokeTableChoice(Choice choice)
        {
            if(!auxiliaryChoiceButtons.ContainsKey(choice.id) && (choice.id.StartsWith("trade:") || IsAuxiliaryChoice(choice)))
                auxiliaryChoiceButtons["free-toggle"].onClick.Invoke();
            if(choice.id.StartsWith("place:"))
            {
                var parts=choice.id.Split(':');int die=int.Parse(parts[1]),space=int.Parse(parts[2]);
                if(selectedDie!=die) dieRects[die].GetComponent<Button>().onClick.Invoke();
                spaceRects[space].GetComponent<Button>().onClick.Invoke();return;
            }
            if(choice.id.StartsWith("climb:") && selectedCourtier!=int.Parse(choice.id.Split(':')[1]))
                boardChoiceButtons["courtier:"+choice.id.Split(':')[1]].onClick.Invoke();
            Button button;
            if(boardChoiceButtons.TryGetValue(choice.id,out button) || auxiliaryChoiceButtons.TryGetValue(choice.id,out button))
            {button.onClick.Invoke();return;}
            if(choice.id=="confirm") {actions.GetComponentsInChildren<Button>().First(b=>b.name=="Button_确定").onClick.Invoke();return;}
            throw new Exception("No table or auxiliary control for legal choice: "+choice.id);
        }
        static string ActionFamily(Effect effect)
        {
            if(effect.kind=="courtier" || effect.kind=="audience" || effect.kind=="climb") return "courtier";
            if(effect.kind=="gardener" || effect.kind=="warrior") return effect.kind;
            foreach(var child in effect.children) {var family=ActionFamily(child);if(family!=null) return family;}
            return null;
        }
        void BoardEffectAction(Choice choice,Effect effect,int band=0,int bands=1)
        {
            string family=ActionFamily(effect);int player=Game.State.active;
            if(family!=null)
            {
                int row=family=="courtier"?0:family=="gardener"?1:2;float height=20f/bands;
                BoardAction(choice,seats[player],PlayerPoint(1080,285+row*190)+PlayerSizeMm(0,(band-(bands-1)*.5f)*height),PlayerSizeMm(61,height));return;
            }
            if(effect.kind=="pay" || effect.kind=="all" || effect.kind=="sequence")
            {foreach(var child in effect.children.Where(IsBoardEffect)) BoardEffectAction(choice,child,band,bands);return;}
            switch(effect.kind)
            {
                case "domain": case "tile-color":
                    for(int row=0;row<3;row++) if(Game.CanActivateDomain(row))
                        BoardAction(choice,seats[player],PlayerDomainPoint(row),PlayerSizeMm(22,22));
                    break;
                case "favor":
                    BoardAction(choice,board,BoardPoint(765,226),BoardSizeMm(CardHeightMm,CardWidthMm));break;
                case "light":
                    var target=cardRects[10+player];BoardAction(choice,target,Vector2.zero,target.sizeDelta);break;
            }
        }
        void RefreshBoardActions(List<Choice> choices)
        {
            if(IsReplay) return;
            var s=Game.State;int player=s.active;
            var drafts=choices.Where(c=>c.id.StartsWith("draft:")).ToArray();
            if(drafts.Length>0 && draftShown) BuildDraftPopup(drafts);
            foreach(var choice in choices)
            {
                var parts=choice.id.Split(':');int index;
                switch(parts[0])
                {
                    case "card-row":
                        var cardTask=s.tasks[0];int cardRoom=Array.IndexOf(s.rooms,cardTask.amount);
                        int cardKey=cardRoom>=0?cardRoom:s.players[player].actionCard==cardTask.amount?10+player:cardTask.arg;
                        CardRowAction(choice,cardRects[cardKey],int.Parse(parts[1]),cardTask.amount);break;
                    case "garden":
                        index=int.Parse(parts[1]);
                        BoardAction(choice,board,GardenCardPoint(index),BoardSizeMm(CardHeightMm,CardWidthMm));break;
                    case "yard":
                        TrainingYardAction(choice, int.Parse(parts[1]));
                        break;
                    case "audience":
                        BoardAction(choice,board,BoardPoint(1015,715),BoardSizeMm(35,20));break;
                    case "domain":
                        index=int.Parse(parts[1]);
                        BoardAction(choice,seats[player],PlayerDomainPoint(index),PlayerSizeMm(22,22));break;
                    case "favor":
                        DaimyoFavorAction(choice,int.Parse(parts[1]));break;
                    case "tile": case "effect-tile":
                        int roomPart=parts.Length-2;
                        index=int.Parse(parts[roomPart]);
                        CardRowAction(choice,cardRects[index],int.Parse(parts[roomPart+1]),s.rooms[index]);break;
                    case "light":
                        int cardId=s.tasks[0].arg>0?s.tasks[0].arg:s.players[player].actionCard;
                        int room=Array.IndexOf(s.rooms,cardId);var target=cardRects[room>=0?room:10+player];
                        CardRowAction(choice,target,int.Parse(parts[1]),cardId);break;
                    case "principal":
                        BoardAction(choice,board,OutsideActionPoint(parts[1]),BoardSizeMm(22,22));break;
                    case "effect":
                        var effect=s.tasks[0].children[int.Parse(parts[1])];
                        if(!IsBoardEffect(effect)) break;
                        string family=ActionFamily(effect);
                        // Different alternatives occupy separate bands on the relevant reserve row.
                        var siblings=choices.Where(c=>c.id.StartsWith("effect:") && IsBoardEffect(s.tasks[0].children[int.Parse(c.id.Split(':')[1])]) && ActionFamily(s.tasks[0].children[int.Parse(c.id.Split(':')[1])])==family).ToList();
                        BoardEffectAction(choice,effect,siblings.IndexOf(choice),siblings.Count);break;
                }
            }
            var climbs=choices.Where(c=>c.id.StartsWith("climb:")).ToArray();
            foreach(var group in climbs.GroupBy(c=>int.Parse(c.id.Split(':')[1])))
            {
                int piece=group.Key;
                var source = (RectTransform)board.Find(CourtierName(player, piece));
                var selection=Button(board,"",source.anchoredPosition,source.sizeDelta,()=>{selectedCourtier=selectedCourtier==piece?-1:piece;Refresh();},true,Color.clear);
                selection.name="SelectCourtier_"+piece;boardChoiceButtons["courtier:"+piece]=selection;
                Glow((RectTransform)selection.transform,true,true,piece==selectedCourtier);Relay((RectTransform)selection.transform,board);
                if(piece!=selectedCourtier) continue;
                foreach(var choice in group)
                {
                    var parts = choice.id.Split(':');
                    int room = int.Parse(parts[2]);
                    if (room == 6)
                    {
                        if (parts.Length == 4) DaimyoFavorAction(choice, int.Parse(parts[3]));
                        else BoardAction(choice, board, DaimyoCardPoint(), DaimyoCardSize());
                    }
                    else
                    {
                        var point = CourtierPoint(room);
                        BoardAction(choice, board, BoardPoint(point.x, point.y), BoardSizeMm(40, 55));
                    }
                }
            }
        }
        void ValidateBoardTargets()
        {
            if(IsReplay) return;
            var choices=Game.Choices();
            foreach(var choice in choices.Where(c=>c.id.StartsWith("principal:")))
            {
                var target=(RectTransform)boardChoiceButtons[choice.id].transform;
                if(target.parent!=board || Vector2.Distance(target.anchoredPosition,OutsideActionPoint(choice.id.Split(':')[1]))>.01f ||
                    auxiliaryChoiceButtons.ContainsKey(choice.id))
                    throw new Exception("Smoke: outside-wall action choice must highlight its printed icon beside the die");
            }
            foreach(var entry in boardChoiceButtons.Where(x=>!x.Key.StartsWith("draft:")))
            {
                if(auxiliaryChoiceButtons.ContainsKey(entry.Key) || entry.Value.transform.IsChildOf(actions))
                    throw new Exception("Smoke: board operation was duplicated in the personal action bar: "+entry.Key);
                if (!entry.Key.StartsWith("yard:")) ValidateWorkstation((RectTransform)entry.Value.transform,true);
                if(entry.Value.GetComponentsInChildren<TMP_Text>().Any(t=>!string.IsNullOrEmpty(t.text)))
                    throw new Exception("Smoke: board workstation has a text button covering the printed artwork");
            }
            foreach(var choice in choices)
            {
                var id=choice.id;
                if(id.StartsWith("draft:") || id=="confirm" || IsAuxiliaryChoice(choice)) continue;
                if(id.StartsWith("place:"))
                {
                    var parts=id.Split(':');ValidateWorkstation(dieRects[int.Parse(parts[1])],true);
                    if(selectedDie==int.Parse(parts[1])) ValidateWorkstation(spaceRects[int.Parse(parts[2])],true);
                }
                else if(id.StartsWith("climb:"))
                {
                    var parts=id.Split(':');ValidateWorkstation((RectTransform)boardChoiceButtons["courtier:"+parts[1]].transform,true);
                    if(selectedCourtier==int.Parse(parts[1]) && !boardChoiceButtons.ContainsKey(id))
                        throw new Exception("Smoke: selected courtier has no highlighted destination");
                }
                else if(!boardChoiceButtons.ContainsKey(id)) throw new Exception("Smoke: legal board operation has no workstation: "+id);
            }
            foreach(var entry in spaceRects)
                ValidateWorkstation(entry.Value,selectedDie>=0 && choices.Any(c=>c.id=="place:"+selectedDie+":"+entry.Key));
            if(auxiliaryChoiceButtons.ContainsKey("cancel-die") || auxiliaryChoiceButtons.ContainsKey("cancel-courtier"))
                throw new Exception("Smoke: selection controls remain in the action bar");
        }
        void ValidateWorkstation(RectTransform target,bool active)
        {
            var pulse=target.GetComponent<TabletopTokenPulse>();var fill=target.Find("LegalFill").GetComponent<Graphic>();
            var glow=target.Find("LegalGlow").GetComponent<Image>();
            if(pulse==null || pulse.IsAvailable!=active || glow.enabled!=active || fill.enabled!=active || fill.raycastTarget || glow.raycastTarget)
                throw new Exception("Smoke: workstation highlight is missing or does not match legal availability");
        }
    }
}

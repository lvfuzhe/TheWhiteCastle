using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using TMPro;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        RenderTexture validationTarget;
        Camera validationCamera;
        bool freeActionsShown;
        int freeActionsOwner=-1;
        Button scoreDock;
        RectTransform scorePanel;
        Button replayPrevious, replayPlay, replayNext;
        Slider replaySlider;
        TMP_Text replayPlayText, replayProgress;
        void PrepareValidationCanvas(Canvas canvas,CanvasScaler scaler)
        {
            // A real 4K render target keeps UI rasterization and pointer tests independent
            // of the development monitor's maximum desktop/window resolution.
            validationTarget=new RenderTexture(3840,2160,24,RenderTextureFormat.ARGB32);
            validationTarget.name="Native4KValidation";validationTarget.antiAliasing=1;
            if(!validationTarget.Create()) throw new Exception("Unable to create native 4K validation target");
            validationCamera=new GameObject("Native4KValidationCamera").AddComponent<Camera>();
            validationCamera.orthographic=true;validationCamera.orthographicSize=1080;
            validationCamera.transform.position=new Vector3(0,0,-100);
            validationCamera.clearFlags=CameraClearFlags.SolidColor;validationCamera.backgroundColor=Color.black;
            validationCamera.targetTexture=validationTarget;validationCamera.allowHDR=false;validationCamera.allowMSAA=false;
            canvas.renderMode=RenderMode.ScreenSpaceCamera;canvas.worldCamera=validationCamera;canvas.planeDistance=1;
            scaler.uiScaleMode=CanvasScaler.ScaleMode.ConstantPixelSize;scaler.scaleFactor=1;
        }
        Camera UiEventCamera { get {return root.GetComponent<Canvas>().worldCamera;} }
        static string ValidationPath()
        { return Path.GetFullPath(Path.Combine(Application.dataPath,Application.isEditor?"../Builds/Validation":"../../Validation")); }
        static void Top(RectTransform rect,float y)
        { rect.anchorMin=rect.anchorMax=new Vector2(.5f,1);rect.anchoredPosition=new Vector2(0,y); }
        static string MatchTime(Match match,bool dateOnly=false)
        { return DateTimeOffset.Parse(match.createdUtc,CultureInfo.InvariantCulture).ToOffset(TimeSpan.FromHours(8)).ToString(dateOnly?"yyyy-MM-dd":"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture); }
        RectTransform Scroll(Transform parent,Vector2 position,Vector2 size,float height)
        {
            var viewport=Box(parent,"ScrollViewport",position,size,new Color(0,0,0,.12f));
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll=viewport.gameObject.AddComponent<ScrollRect>();scroll.horizontal=false;scroll.movementType=ScrollRect.MovementType.Clamped;
            var content=Rect(viewport,"Content",Vector2.zero,new Vector2(size.x,Mathf.Max(height,size.y)));
            content.anchorMin=content.anchorMax=new Vector2(.5f,1);content.pivot=new Vector2(.5f,1);content.anchoredPosition=Vector2.zero;
            scroll.viewport=viewport;scroll.content=content;scroll.scrollSensitivity=35;return content;
        }
        void RefreshActions(List<Choice> choices)
        {
            RefreshActionButtons(actions,Game.State.active,choices);
            var auxiliary=choices.Where(IsAuxiliaryChoice)
                .Where(c=>c.id.StartsWith("trade:")==freeActionsShown || c.id=="claim-seals" || c.id=="cross").ToList();
            var items=new List<Tuple<string,string,Action>>();
            if(!freeActionsShown && choices.Any(x=>x.id.StartsWith("draft:"))) items.Add(Tuple.Create("draft-toggle",draftShown?"隐藏起始选牌":"显示起始选牌",(Action)(()=>{draftShown=!draftShown;Refresh();})));
            foreach(var choice in auxiliary)
            {
                var option=choice;string label=option.label;
                if(option.id.StartsWith("trade:"))
                {
                    int resource=int.Parse(option.id.Split(':')[1]);
                    label=resource==3?"1印换1钱":"2印换1"+new[]{"粮","铁","珠"}[resource];
                }
                items.Add(Tuple.Create(option.id,label,(Action)(()=>Choose(option.id))));
            }
            var content=Rect(actions,"AuxiliaryActions",Vector2.zero,new Vector2(1010,52));
            var buttons=new List<RectTransform>();
            foreach(var item in items)
            {
                var button=AuxiliaryButton(content,item.Item1,item.Item2,item.Item3);
                auxiliaryChoiceButtons[item.Item1]=button;
                buttons.Add((RectTransform)button.transform);
            }
            float height=LayoutActionRows(content,buttons);
            if(!string.IsNullOrEmpty(notice) || !string.IsNullOrEmpty(History.Error))
                Label(actions,string.IsNullOrEmpty(notice)?History.Error:notice,new Vector2(0,height+18),new Vector2(1000,27),16,accent);
        }
        void RefreshActionButtons(RectTransform controls,int player,List<Choice> choices)
        {
            bool active=!IsReplay && Game.State.active==player;
            var free=Button(controls,freeActionsShown && active?"收起自由行动":"自由行动",new Vector2(176,0),new Vector2(150,52),
                ()=>{freeActionsShown=!freeActionsShown;Refresh();},active && choices.Any(c=>c.id.StartsWith("trade:")),personal:true);
            free.name="FreeActionsToggle";
            if(active) auxiliaryChoiceButtons["free-toggle"]=free;
            Button(controls,"撤销",new Vector2(318,0),new Vector2(118,52),Undo,active && CanUndoStep,personal:true);
            Button(controls,"确定",new Vector2(448,0),new Vector2(118,52),()=>Choose("confirm"),active && choices.Any(x=>x.id=="confirm"),personal:true);
        }
        RectTransform Modal(string title,Vector2? size=null,string dismissLabel="关闭")
        {
            CancelAi();
            Clear(overlay);Clear(inspectLayer);
            Box(overlay,"InputBlocker",Vector2.zero,new Vector2(1920,1080),new Color(0,0,0,.72f));
            var dimensions=size??new Vector2(1180,860);
            var modal=Box(overlay,title,Vector2.zero,dimensions,panel);
            Label(modal,title,new Vector2(0,dimensions.y*.5f-58),new Vector2(dimensions.x-160,65),32,accent);
            Button(modal,dismissLabel,new Vector2(dimensions.x*.5f-70,dimensions.y*.5f-50),new Vector2(100,44),CloseOverlay);
            foreach(var g in gestures) g.SetInputSuspended(true);
            foreach(var pulse in seatPulses) pulse.SetActive(false);
            return modal;
        }
        void CloseOverlay()
        {
            Clear(overlay);foreach(var g in gestures) g.SetInputSuspended(IsReplay);
            if (Game == null || !table.gameObject.activeSelf) return;
            // Escape can close the overlay mid-flight. Keep the landing views until the pieces arrive.
            if (motion.IsBusy) motion.WhenFinished(!IsReplay && Game.State.phase == Phase.Finished ? (Action)ShowScores : Refresh);
            else Refresh();
        }
        void ShowSettings()
        {
            if(!table.gameObject.activeSelf) return;
            var box=Modal(IsReplay?"回放设置":"游戏设置",new Vector2(660,650));
            Button(box,"返回游戏",new Vector2(0,165),new Vector2(460,62),CloseOverlay);
            var soundRow = Box(box, "SettingsSound", new Vector2(0,85), new Vector2(460,62), new Color(.16f,.26f,.27f));
            sounds.AddToggle(soundRow, Label(soundRow, "音效", Vector2.zero, soundRow.sizeDelta));
            Button undo = null;
            undo = Button(box,"撤销整个回合",new Vector2(0,5),new Vector2(460,62),()=>
            {
                UndoTurn();
                // Keep input suspended between consecutive resets, including on AI turns.
                undo.interactable = CanUndoTurn;
            },CanUndoTurn);
            Button(box,"恢复桌面布局",new Vector2(0,-75),new Vector2(460,62),()=>{ResetTableLayout();CloseOverlay();});
            Button(box,"返回主页",new Vector2(0,-155),new Vector2(460,62),()=>{SaveProgress();ShowHome();});
            Button(box,"保存并退出",new Vector2(0,-235),new Vector2(460,62),()=>{SaveProgress();Application.Quit();});
        }
        void ShowScores()
        {
            if (Game.State.phase != Phase.Finished) return;
            var scores = Game.Scores();
            float halfHeight = (392 + (scores.Length - 1) * 94) * .5f;
            scorePanel = Modal("终局计分 · " + Game.State.players[scores[0].player].name + " 获胜",
                new Vector2(1180, 2 * halfHeight), dismissLabel: "最小化");
            scoreDock.gameObject.SetActive(false);

            var headers = new[] { "家族", "局中分", "余资", Catalog.TimeTrackName, "家臣", "园丁", "武士", "总分" };
            for (int i = 0; i < headers.Length; i++)
                Label(scorePanel, headers[i], new Vector2(-475 + i * 137, halfHeight - 166), new Vector2(i == 0 ? 150 : 120, 50), 23, accent);
            for (int row = 0; row < scores.Length; row++)
            {
                var score = scores[row];
                var cells = new[] { Game.State.players[score.player].name, ""+score.earned, ""+score.resources, ""+score.influence,
                    ""+score.castle, ""+score.garden, ""+score.warrior, ""+score.total };
                float y = halfHeight - 249 - row * 94;
                Box(scorePanel, "ScoreRow", new Vector2(0, y), new Vector2(1120, 78), new Color(.13f,.23f,.24f));
                for (int col = 0; col < cells.Length; col++)
                    Label(scorePanel, cells[col], new Vector2(-475 + col * 137, y), new Vector2(col == 0 ? 150 : 120, 70), col == 7 ? 32 : 23, clanColors[score.player]);
            }
            Label(scorePanel,"同分时按第三轮结算后的行动顺序排名。",new Vector2(0,-halfHeight+67),new Vector2(1000,50),20,muted);
            if(!IsReplay && !finishedSaved) {finishedSaved=History.Save(Recording,false);SaveProgress();}
            if(History.Error!=null) Label(scorePanel,History.Error,new Vector2(0,-halfHeight+24),new Vector2(1100,32),18,accent);
        }
        void ShowHistory() { ShowHistoryMode(false); }
        void ShowHistoryMode(bool ranking)
        {
            var box=Modal(ranking?"排行榜":"历史对局 / 回放");
            Button(box,"历史对局",new Vector2(-310,295),new Vector2(250,52),()=>ShowHistoryMode(false));
            Button(box,"排行榜",new Vector2(0,295),new Vector2(250,52),()=>ShowHistoryMode(true));
            int[] filters={0,2,3,4};
            for(int i=0;i<filters.Length;i++)
            { int filter=filters[i];Button(box,filter==0?"全部":filter+" 人",new Vector2(-180+i*120,215),new Vector2(100,44),()=>{historyFilter=filter;ShowHistoryMode(ranking);},true,historyFilter==filter?new Color(.45f,.31f,.14f):panel); }
            var matches=History.All().Where(x=>historyFilter==0 || x.frames[0].state.players.Length==historyFilter).ToList();
            if(matches.Count==0) Label(box,"尚无已完成对局。完成游戏后会自动保存。",Vector2.zero,new Vector2(1000,100),26,muted);
            if(!ranking)
            {
                var list=Scroll(box,new Vector2(0,-95),new Vector2(1090,520),matches.Count*112);
                for(int i=0;i<matches.Count;i++)
                {
                    var match=matches[i];var state=match.frames.Last().state;var scores=new Rules(state).Scores();
                    var row=Box(list,"Match",new Vector2(0,-i*112-52),new Vector2(1060,100),new Color(.13f,.23f,.24f));
                    Top(row,-i*112-52);
                    Label(row,MatchTime(match)+" UTC+8 · "+state.players.Length+" 人 · "+match.frames.Count+" 步\n"+
                        string.Join("    ",scores.Select(x=>state.players[x.player].name+" "+x.total+" 分").ToArray()),new Vector2(-70,0),new Vector2(860,92),20,null,TextAnchor.MiddleLeft);
                    Button(row,"回放",new Vector2(438,0),new Vector2(140,65),()=>OpenReplay(match));
                }
            }
            else
            {
                var entries=matches.SelectMany(m=>new Rules(m.frames.Last().state).Scores().Select(s=>new {match=m,score=s})).OrderByDescending(x=>x.score.total).ToArray();
                var list=Scroll(box,new Vector2(0,-95),new Vector2(1090,520),entries.Length*76);
                for(int i=0;i<entries.Length;i++)
                {
                    var entry=entries[i];var state=entry.match.frames.Last().state;
                    var entryLabel=Label(list,(i+1)+".  "+state.players[entry.score.player].name+"     "+entry.score.total+" 分     "+state.players.Length+" 人局     "+MatchTime(entry.match,true),new Vector2(-30,-i*76-38),new Vector2(970,70),24,i<3?accent:paper);Top(entryLabel.rectTransform,-i*76-38);
                }
            }
        }
        public void OpenReplay(Match match)
        {
            History.Check(match);SaveProgress();replay=match;replayPlaying=false;ReplayIndex=0;
            Game=new Rules(match.frames[0].state);selectedDie=selectedCourtier=-1;BuildTable();Refresh();
        }
        public void Seek(int index)
        {
            if(!IsReplay) return;
            replayPlaying=false;
            ShowReplayFrame(index);
        }
        void ShowReplayFrame(int index)
        {
            int last=replay.frames.Count-1;
            index=Mathf.Clamp(index,0,last);
            if(index==last) replayPlaying=false;
            if(index==ReplayIndex) {RefreshReplayPanel();return;}
            if (index != last && scorePanel != null && scorePanel.parent == overlay) Clear(overlay);
            motion.DiscardImmediately();ReplayIndex=index;
            Game=new Rules(replay.frames[ReplayIndex].state);selectedDie=selectedCourtier=-1;Refresh();
        }
        void BuildReplayPanel(RectTransform chrome)
        {
            var bar=Box(chrome,"ReplayControls",Vector2.zero,new Vector2(1260,40),panel);
            bar.anchorMin=bar.anchorMax=new Vector2(.5f,0);
            bar.anchoredPosition=new Vector2(0,21);
            RaiseUiLayer(bar,12);

            Button Control(string label,float x,float width,Action onClick)
            {
                var button=Button(bar,label,new Vector2(x,0),new Vector2(width,34),onClick);
                var colors=button.colors;
                colors.disabledColor=new Color(.55f,.55f,.55f);
                button.colors=colors;
                return button;
            }
            replayPrevious=Control("上一步",-546,134,()=>Seek(ReplayIndex-1));
            replayPlay=Control("播放",-411,118,()=>
            {
                replayPlaying=!replayPlaying;
                replayAt=Time.unscaledTime+.9f;
                if(replayPlaying && ReplayIndex==replay.frames.Count-1) ShowReplayFrame(0);
                else RefreshReplayPanel();
            });
            replayPlayText=replayPlay.GetComponentInChildren<TMP_Text>();
            replayNext=Control("下一步",-276,134,()=>Seek(ReplayIndex+1));

            var timeline=Box(bar,"ReplaySeek",new Vector2(26,0),new Vector2(432,34),new Color(.12f,.21f,.22f));
            var track=Box(timeline,"Track",Vector2.zero,new Vector2(408,8),new Color(.31f,.42f,.40f));
            track.GetComponent<Graphic>().raycastTarget=false;
            var fill=Box(track,"Fill",Vector2.zero,Vector2.zero,accent);
            fill.GetComponent<Graphic>().raycastTarget=false;
            var handleArea=Rect(timeline,"HandleArea",Vector2.zero,new Vector2(408,0));
            var handle=Box(handleArea,"Handle",Vector2.zero,new Vector2(24,26),accent);
            replaySlider=timeline.gameObject.AddComponent<Slider>();
            replaySlider.fillRect=fill;replaySlider.handleRect=handle;replaySlider.targetGraphic=handle.GetComponent<Graphic>();
            replaySlider.minValue=0;replaySlider.maxValue=replay.frames.Count-1;replaySlider.wholeNumbers=true;
            replaySlider.interactable=replay.frames.Count>1;
            replaySlider.onValueChanged.AddListener(value=>Seek((int)value));

            replayProgress=Label(bar,"",new Vector2(300,0),new Vector2(108,34),19);
            replayProgress.enableWordWrapping=false;
            replayProgress.enableAutoSizing=true;replayProgress.fontSizeMin=13;replayProgress.fontSizeMax=19;
            Control("终局",407,96,()=>{Seek(replay.frames.Count-1);ShowScores();}).interactable = replay.complete;
            Control("退出回放",535,142,()=>{ShowHome();ShowHistory();});
        }
        void RefreshReplayPanel()
        {
            int count=replay.frames.Count;
            replayPrevious.interactable=ReplayIndex>0;
            replayNext.interactable=ReplayIndex<count-1;
            replayPlay.interactable=count>1;
            replayPlayText.text=replayPlaying?"暂停":"播放";
            replaySlider.SetValueWithoutNotify(ReplayIndex);
            replayProgress.text=$"{ReplayIndex+1} / {count}";
        }

        IEnumerator SmokeScoreMinimization()
        {
            yield return new WaitForEndOfFrame();
            var dismiss = scorePanel.GetComponentsInChildren<Button>().Single();
            if (dismiss.name != "Button_最小化" || scoreDock.gameObject.activeSelf)
                throw new Exception("Smoke: the score panel should offer only a minimize button");
            ValidateButtonRaycast(dismiss);
            string before = JsonUtility.ToJson(Game.State);
            int frame = ReplayIndex;
            dismiss.onClick.Invoke();
            yield return new WaitForEndOfFrame();
            var settings = table.Find("Button_设置");
            if (overlay.childCount != 0 || !scoreDock.gameObject.activeSelf ||
                (IsReplay ? settings != null : settings == null || Mathf.Abs(settings.position.y - scoreDock.transform.position.y) > .01f ||
                    settings.position.x >= scoreDock.transform.position.x))
                throw new Exception("Smoke: minimized scores must use the bottom-left button beside settings or at its replay position");
            ValidateButtonRaycast(scoreDock);
            scoreDock.onClick.Invoke();
            yield return new WaitForEndOfFrame();
            if (scorePanel.parent != overlay || JsonUtility.ToJson(Game.State) != before || ReplayIndex != frame)
                throw new Exception("Smoke: restoring the scores changed the game or replay position");
            Debug.Log("WHITE_CASTLE_SCORE_DOCK_OK: replay=" + IsReplay);
        }

        IEnumerator SmokeReplayControls(Match saved)
        {
            OpenReplay(saved);
            yield return new WaitForEndOfFrame();
            var slider=replaySlider;
            var bar=(RectTransform)slider.transform.parent;
            var position=bar.position;
            ValidateButtonRaycast(replayPlay);
            ValidateButtonRaycast(replayNext);
            if(replayPrevious.interactable || Vector3.Dot(bar.right,root.right)<.99f || !bar.IsChildOf(table.Find("TableChrome")))
                throw new Exception("Smoke: replay controls must face the screen independently of the active seat");

            int last=saved.frames.Count-1;
            int otherSeat=saved.frames.FindIndex(last/4,frame=>frame.state.active!=saved.frames[0].state.active);
            if(otherSeat<=0) throw new Exception("Smoke: replay test match did not change seats");
            Vector2 PointerAt(int step)
            {
                var area=(RectTransform)slider.handleRect.parent;
                float x=Mathf.Lerp(area.rect.xMin,area.rect.xMax,step/(float)last);
                return RectTransformUtility.WorldToScreenPoint(UiEventCamera,area.TransformPoint(new Vector2(x,0)));
            }
            var pointer=new PointerEventData(EventSystem.current){button=PointerEventData.InputButton.Left,position=PointerAt(otherSeat)};
            var hits=new List<RaycastResult>();
            EventSystem.current.RaycastAll(pointer,hits);
            if(hits.Count==0 || ExecuteEvents.GetEventHandler<IDragHandler>(hits[0].gameObject)!=slider.gameObject)
                throw new Exception("Smoke: replay timeline cannot be hit");
            pointer.pointerPressRaycast=hits[0];
            ExecuteEvents.Execute(slider.gameObject,pointer,ExecuteEvents.pointerDownHandler);
            if(ReplayIndex!=otherSeat) throw new Exception("Smoke: clicking the timeline did not seek to the selected step");
            foreach(int step in new[]{last,last/2})
            {
                pointer.position=PointerAt(step);
                ExecuteEvents.Execute(slider.gameObject,pointer,ExecuteEvents.dragHandler);
                if(ReplayIndex!=step || replaySlider!=slider || bar.position!=position || replayProgress.text!=$"{step+1} / {last+1}")
                    throw new Exception("Smoke: dragging across turns must keep the same timeline and update the displayed step");
            }
            ExecuteEvents.Execute(slider.gameObject,pointer,ExecuteEvents.pointerUpHandler);

            int start=ReplayIndex;
            replayPlay.onClick.Invoke();
            float timeout=Time.unscaledTime+3f;
            while(ReplayIndex==start && Time.unscaledTime<timeout) yield return null;
            if(ReplayIndex!=start+1 || !replayPlaying || replayPlayText.text!="暂停")
                throw new Exception("Smoke: replay playback did not advance the timeline");
            replayPlay.onClick.Invoke();
            if(replayPlaying || replayPlayText.text!="播放") throw new Exception("Smoke: replay did not pause");
            replayPrevious.onClick.Invoke();
            if(ReplayIndex!=start || slider.value!=start) throw new Exception("Smoke: replay step buttons did not update the timeline");
            Seek(last-1);
            replayPlay.onClick.Invoke();
            timeout=Time.unscaledTime+3f;
            while(replayPlaying && Time.unscaledTime<timeout) yield return null;
            if(replayPlaying || ReplayIndex!=last || replayNext.interactable || replayPlayText.text!="播放")
                throw new Exception("Smoke: replay did not stop at the last step");
            replayPlay.onClick.Invoke();
            if(ReplayIndex!=0 || !replayPlaying) throw new Exception("Smoke: replay could not restart from the beginning");
            bar.Find("Button_终局").GetComponent<Button>().onClick.Invoke();
            if (ReplayIndex != last || replayPlaying) throw new Exception("Smoke: the score shortcut must seek to the final frame");
            yield return SmokeScoreMinimization();
            Seek(start);
            if (overlay.childCount != 0 || scoreDock.gameObject.activeSelf)
                throw new Exception("Smoke: going back in replay left the final score overlay visible");
            Debug.Log("WHITE_CASTLE_REPLAY_CONTROLS_OK: fixed timeline, raycast, continuous drag, playback, pause and restart");
        }

        void CaptureValidation(string path)
        {
            if(validationTarget==null || validationTarget.width!=3840 || validationTarget.height!=2160 ||
                Mathf.Abs(root.rect.width-3840)>.1f || Mathf.Abs(root.rect.height-2160)>.1f)
                throw new Exception("Text validation requires a native 3840x2160 render target and canvas");
            if(root.GetComponentsInChildren<Text>(true).Length!=0) throw new Exception("Smoke: legacy bitmap UI text remains");
            foreach(var text in root.GetComponentsInChildren<TMP_Text>())
            {
                if(text.font!=font)
                    throw new Exception("Smoke: UI text is not using an approved SDF font");
                text.ForceMeshUpdate();
            }
            Canvas.ForceUpdateCanvases();validationCamera.Render();
            var previous=RenderTexture.active;Texture2D capture=null;
            try
            {
                RenderTexture.active=validationTarget;capture=new Texture2D(3840,2160,TextureFormat.RGB24,false);
                capture.ReadPixels(new Rect(0,0,3840,2160),0,0);capture.Apply();File.WriteAllBytes(path,capture.EncodeToPNG());
            }
            finally {RenderTexture.active=previous;if(capture!=null)Destroy(capture);}
        }
        void ValidateEmbeddedActions()
        {
            ValidateActionRows();
            ValidateBridgeDice();
            ValidatePlacedDice();
            ValidateBoardTargets();
            ValidateAuxiliaryIcons();
            if(actions==null || actions.parent!=seats[Game.State.active] || table.Find("Actions")!=null || gestures.Count!=Game.State.players.Length+1)
                throw new Exception("Smoke: controls must be embedded in the current player's region");
            var corners=new Vector3[4];
            for(int p=0;p<Game.State.players.Length;p++)
            {
                if (!motion.IsBusy) ValidateResourceTrack(p);
                var seat=seats[p];var controls=(RectTransform)seat.Find("PlayerActions_"+p);var art=(RectTransform)seat.Find("DomainArt");
                controls.GetWorldCorners(corners);
                if(corners.Select(c=>seat.InverseTransformPoint(c)).Any(c=>!seat.rect.Contains(c)))
                    throw new Exception("Smoke: controls escape the player region's collision rectangle");
                if(controls.rect.width<=controls.rect.height*3 || controls.anchoredPosition.y-controls.rect.height*controls.localScale.y*.5f<=art.anchoredPosition.y+art.rect.height*.5f)
                    throw new Exception("Smoke: controls must form a horizontal strip above the artwork");
                var buttons=seat.GetComponentsInChildren<Button>();
                if(buttons.Any(b=>b.name.StartsWith("Button_灯笼 ×")) || seat.GetComponentsInChildren<TMP_Text>().Any(t=>t.transform.parent==seat && (t.text.Contains(Catalog.TimeTrackName) || t.text.StartsWith("家臣 "))))
                    throw new Exception("Smoke: removed player footer or influence display remains");
                foreach(var button in buttons.Where(b=>b.name=="Button_撤销" || b.name=="Button_确定"))
                    if(button.transform.parent!=controls) throw new Exception("Smoke: undo/confirm must live inside the control panel");
                if(!IsReplay && controls.GetComponentsInChildren<Button>().Count(b=>b.name=="Button_撤销" || b.name=="Button_确定")!=2)
                    throw new Exception("Smoke: embedded undo/confirm buttons are missing");
                if(!IsReplay && controls.Find("Button_撤销").GetComponent<Button>().interactable!=(p==Game.State.active && CanUndoStep))
                    throw new Exception("Smoke: personal undo button does not respect turn/reveal boundaries");
                var coin=seat.Find("CoinCounter");
                if(coin==null || (!motion.IsBusy && coin.GetComponentInChildren<TMP_Text>().text!=Game.State.players[p].Get(Resource.Coin).ToString()))
                    throw new Exception("Smoke: board coin counter does not reflect the game state");
                var seals=seat.Find("SealStock");
                if(seals==null || (!motion.IsBusy && seals.childCount!=Game.State.players[p].Get(Resource.Seal)) ||
                    seals.GetComponentsInChildren<Image>().Any(i=>i.sprite!=Sprite("Bga/components/base/icons/seal") || (!motion.IsBusy && !i.enabled)))
                    throw new Exception("Smoke: gained daimyo seals are missing from the player board");
                foreach(string counter in new[]{"CoinCounter","PointCounter"})
                {
                    var icon = seat.Find(counter);
                    var text = icon.GetComponentInChildren<TMP_Text>();
                    text.ForceMeshUpdate();
                    if(text.enableWordWrapping || text.textInfo.characterCount==0 || !text.textInfo.characterInfo[0].isVisible ||
                        text.isTextOverflowing || text.transform.parent != icon || icon.childCount != 1)
                        throw new Exception("Smoke: player counter must show its number directly on the icon");
                }
                var points=(RectTransform)seat.Find("PointCounter");var name=(RectTransform)seat.Find("PlayerName");
                if(points==null || (!motion.IsBusy && points.GetComponentInChildren<TMP_Text>().text!=Game.State.players[p].Get(Resource.Point).ToString()) ||
                    points.anchoredPosition.x<=((RectTransform)coin).anchoredPosition.x || name==null || name.GetComponentInChildren<TMP_Text>().text!=Game.State.players[p].name)
                    throw new Exception("Smoke: BGA coin, red-fan score or player name display is invalid");
                var player=Game.State.players[p];var expectedLanterns=new List<string>();
                int resource=player.startingResource;
                if(resource>0) expectedLanterns.Add("Bga/cards/base/starting-resources/"+(resource<=3?"pearl":resource<=6?"iron":"food")+"-back");
                if(resource==1) expectedLanterns.Add("Bga/cards/base/decree/coin-back");
                if(resource==4) expectedLanterns.Add("Bga/cards/base/decree/seal-back");
                if(resource==7) expectedLanterns.Add("Bga/cards/base/decree/vp-back");
                expectedLanterns.AddRange(player.lanternCards.Select(id=>"Bga/cards/base/"+Catalog.Cards[id].family+"/shared-back"));
                int lanternCount=expectedLanterns.Count;
                for(int cardIndex=0;cardIndex<lanternCount;cardIndex++)
                {
                    var lanternCard=seat.Find("LanternCard_"+cardIndex) as RectTransform;
                    if(lanternCard==null)
                        throw new Exception("Smoke: lantern reward card is missing from the player lantern area");
                    if(Mathf.Abs(Mathf.DeltaAngle(90,lanternCard.localEulerAngles.z))>.01f ||
                        Vector2.Distance(lanternCard.anchoredPosition,LanternCardPoint(cardIndex))>.1f)
                        throw new Exception("Smoke: lantern cards do not use the BGA rotated stacked layout");
                    var image=lanternCard.GetComponent<Image>();
                    if(image==null || image.sprite!=Sprite(expectedLanterns[cardIndex]) || (!motion.IsBusy && !image.enabled))
                        throw new Exception("Smoke: lantern card has the wrong resource/decree/action back or remains hidden");
                }
                if(seat.GetComponentsInChildren<RectTransform>(true).Count(x=>x.name.StartsWith("LanternCard_"))!=lanternCount)
                    throw new Exception("Smoke: lantern area card count does not match the game state");
            }
            if(!IsReplay)
            {
                var free=(RectTransform)actions.Find("FreeActionsToggle");
                var undo=(RectTransform)actions.Find("Button_撤销");
                var confirm=(RectTransform)actions.Find("Button_确定");
                if(free==null || free.anchoredPosition.x>=undo.anchoredPosition.x || undo.anchoredPosition.x>=confirm.anchoredPosition.x ||
                    free.parent!=actions || free.GetComponent<Button>().interactable!=Game.Choices().Any(c=>c.id.StartsWith("trade:")))
                    throw new Exception("Smoke: free-action toggle must be fixed immediately before undo and confirm");
                int shownTrades=auxiliaryChoiceButtons.Keys.Count(k=>k.StartsWith("trade:"));
                if(shownTrades!=(freeActionsShown?Game.Choices().Count(c=>c.id.StartsWith("trade:")):0))
                    throw new Exception("Smoke: free-action expansion does not match the executable exchanges");
            }
        }
        IEnumerator SmokeStartingLanterns(string output)
        {
            // Exercise the current draft pool and a saved draft containing the retired card.
            for(int resource=1;resource<=9;resource++)
            {
                bool retiredCard=resource==4;
                int seed;
                for(seed=1;seed<1000;seed++)
                {
                    var setup=Rules.NewGame(4,seed).State;int secondPlayer=setup.order[2];
                    bool top=secondPlayer==1 || secondPlayer==2;
                    if((retiredCard || setup.draftResources[4]==resource) && top==(resource%2==1)) break;
                }
                if(seed==1000) throw new Exception("Smoke: unable to prepare starting resource "+resource);
                StartGame(4,seed);
                if(retiredCard)
                {
                    var setup=Game.State.Copy();
                    setup.draftResources[4]=resource;
                    var savedDraft=new Match();
                    History.Append(savedDraft,setup,"Legacy starting resource draft");
                    Resume(savedDraft);
                }
                if(resource%2==0) seats[Game.State.order[2]].localScale*=.75f;
                int first=Game.State.active;
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="draft:0"));
                while(motion.IsBusy) yield return null;
                for(int step=0;Game.State.active==first && step<100;step++)
                {
                    InvokeTableChoice(Game.Choices().First(c=>!c.id.StartsWith("trade:")));
                    while(motion.IsBusy) yield return null;
                }
                if(Game.State.active==first) throw new Exception("Smoke: first draft player did not confirm");
                yield return new WaitForEndOfFrame();ValidateDraftPopup();
                int player=Game.State.active;
                var choice=Game.Choices().Single(c=>c.id=="draft:4");
                var source=(RectTransform)boardChoiceButtons[choice.id].transform.Find("Resources");
                ValidateButtonRaycast(boardChoiceButtons[choice.id],source);
                var corners=new Vector3[4];source.GetWorldCorners(corners);
                var a=flightLayer.InverseTransformPoint(corners[0]);var b=flightLayer.InverseTransformPoint(corners[3]);
                var upper=flightLayer.InverseTransformPoint(corners[1]);
                var sourceSize=new Vector2(Vector3.Distance(a,b),Vector3.Distance(a,upper));
                var sourcePosition=(Vector2)flightLayer.InverseTransformPoint(source.TransformPoint(source.rect.center));
                var sourceRotation=source.rotation;
                string before=JsonUtility.ToJson(Game.State);int frames=Recording.frames.Count;
                int expectedCount=resource==1 || resource==4 || resource==7?2:1;
                InvokeTableChoice(choice);
                var draftFront = Sprite("Bga/cards/base/starting-resources/" + resource.ToString("00") + "-front");
                var decree = expectedCount == 2 ? Sprite(StartingDecreeAsset(resource)) : null;
                var cardFlights = flightLayer.GetComponentsInChildren<Image>().Where(image => image.sprite == draftFront || image.sprite == decree).ToArray();
                if(cardFlights.Length!=expectedCount || Game.State.active!=player || Game.Current.startingResource!=resource ||
                    Game.Current.lantern.Count!=expectedCount)
                    throw new Exception("Smoke: starting resource "+resource+" is missing its resource/decree flight");
                foreach(var flight in cardFlights)
                    if(Vector2.Distance(flight.rectTransform.sizeDelta,sourceSize)>.1f ||
                        Vector2.Distance(flight.rectTransform.anchoredPosition,sourcePosition)>.1f ||
                        Quaternion.Angle(flight.rectTransform.rotation,sourceRotation)>.01f)
                        throw new Exception("Smoke: draft flight does not start at the selected card's scaled position, size and rotation");
                Undo();yield return null;
                if(JsonUtility.ToJson(Game.State)!=before || Recording.frames.Count!=frames || motion.IsBusy ||
                    flightLayer.childCount!=0 || lanternCardRects[player].Count!=0)
                    throw new Exception("Smoke: undo during the resource/decree flights left cards or source anchors behind");
                InvokeTableChoice(Game.Choices().Single(x=>x.id==choice.id));
                while(motion.IsBusy) yield return null;
                ValidateEmbeddedActions();ValidateTableGeometry();
                if(lanternCardRects[player].Count!=expectedCount)
                    throw new Exception("Smoke: starting resource "+resource+" has an incorrect visible lantern stack");
                if(expectedCount==2)
                {
                    yield return new WaitForEndOfFrame();CaptureValidation(Path.Combine(output,"lantern-start-"+resource+".png"));
                    string selected=JsonUtility.ToJson(Game.State);var saved=History.Autosave();
                    if(saved==null || JsonUtility.ToJson(saved.frames.Last().state)!=selected)
                        throw new Exception("Smoke: starting resource/decree did not survive JSON save/load");
                    Resume(saved);ValidateEmbeddedActions();
                    OpenReplay(saved);Seek(saved.frames.Count-1);ValidateEmbeddedActions();
                    Choose("confirm");Undo();
                    if(JsonUtility.ToJson(Game.State)!=selected || lanternCardRects[player].Count!=2)
                        throw new Exception("Smoke: resource/decree replay changed the selected state or lost a card");
                }
                Debug.Log("WHITE_CASTLE_STARTING_LANTERN_OK: resource="+resource+", visibleCards="+expectedCount+", player="+player);
            }
            ResetTableLayout();
        }
        static void SmokeObsoleteSave(State ready, string output)
        {
            var path = Path.Combine(output, "obsolete-save.json");
            var match = new Match();
            History.Append(match, ready, "Old save validation");
            match.frames[0].state.version = State.LegacyDiceVersion - 1;
            File.WriteAllText(path, JsonUtility.ToJson(match));
            if (History.Load(path) != null || History.Error != null)
                throw new Exception("Smoke: obsolete saves must be skipped");
            File.Delete(path);
            Debug.Log("WHITE_CASTLE_OBSOLETE_SAVE_OK");
        }
        static void SmokePreRolledSave(State ready, string output)
        {
            var path = Path.Combine(output, "legacy-round-dice.json");
            var match = new Match();
            History.Append(match, ready, "Legacy dice validation");
            var legacy = match.frames[0].state;
            legacy.version = State.LegacyDiceVersion;
            legacy.random = 12345;
            legacy.upcomingDice = null;
            File.WriteAllText(path, JsonUtility.ToJson(match));
            var upgraded = History.Load(path)?.frames[0].state;
            if (upgraded == null || upgraded.version != State.CurrentVersion ||
                !upgraded.upcomingDice.Take(9).SequenceEqual(new[] { 3,4,5,3,6,1,1,3,5 }))
                throw new Exception("Smoke: legacy dice schedule did not survive the Unity save loader");
            File.Delete(path);
            Debug.Log("WHITE_CASTLE_PREROLLED_SAVE_OK");
        }
        IEnumerator SmokeBoardWorkstations(string output)
        {
            StartGame(4,1111);
            for(int step=0;Game.State.phase==Phase.Draft && step<300;step++)
                Game.Apply(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
            if(Game.State.phase!=Phase.Playing) throw new Exception("Smoke: workstation setup draft did not finish");
            var ready=Game.State.Copy();var player=ready.players[ready.active];player.resources=new[]{7,7,7,20,5,0,0};player.courtiers[0]=0;
            SmokeObsoleteSave(ready, output);
            yield return SmokeMemberLandings(ready, output);
            yield return SmokeCourtierLayout(ready);
            yield return SmokeDaimyoClimb(ready, output);
            yield return SmokeRoundAndOrder(ready);
            yield return SmokeFiveIronYard(ready);
            yield return SmokeYardScrollAndTrack(ready, output);
            yield return SmokeAutomaticRewards(ready);
            yield return SmokeRoundEndGardenPayments(ready);
            yield return SmokeInfluenceFlight(ready);
            yield return SmokeResourceGains(ready);
            yield return SmokeResourceSpending(ready);
            var scenarios=new[]{Catalog.Do("principal-choice"),Catalog.Do("gardener"),Catalog.Do("warrior"),Catalog.Do("courtier"),
                Catalog.Do("domain"),Catalog.Do("light"),Catalog.Do("favor"),Catalog.Do("tile-any"),Catalog.Pay(Resource.Seal,1,Catalog.Do("courtier")),
                new Effect("order",1,0,Catalog.All(Catalog.Gain(Resource.Seal),Catalog.Do("courtier")),Catalog.Do("domain"),Catalog.Do("light"),Catalog.Do("favor"),Catalog.Do("tile-any"))};
            for(int scenario=0;scenario<scenarios.Length;scenario++)
            {
                var setup=ready.Copy();setup.tasks.Clear();setup.tasks.Add(scenarios[scenario]);
                bool domainIcon = scenarios[scenario].kind == "domain";
                if (domainIcon) setup.domainBonusMask = 1 << 1;
                Game=new Rules(setup);Recording=new Match();History.Append(Recording,Game.State,"Workstation validation");
                selectedDie=selectedCourtier=-1;BuildTable();Refresh();
                if(scenario%2!=0) board.localScale*=.75f;
                yield return new WaitForEndOfFrame();ValidateEmbeddedActions();ValidateNormalDice();
                if (domainIcon && (boardChoiceButtons.ContainsKey("domain:1") ||
                    !boardChoiceButtons.ContainsKey("domain:0") || !boardChoiceButtons.ContainsKey("domain:2")))
                    throw new Exception("Smoke: a chained Domain icon highlights only the unused columns");
                if (scenarios[scenario].kind == "warrior")
                {
                    for (int tile = 0; tile < setup.yards.Length; tile++)
                    {
                        var tileRect = (RectTransform)board.Find("YardTile_" + tile);
                        var outline = tileRect.GetComponentInChildren<TabletopYardOutline>();
                        ValidateButtonRaycast(tileRect.GetComponent<Button>());
                        var corner = tileRect.TransformPoint(new Vector2(tileRect.rect.xMin + 2f, tileRect.rect.yMax - 2f));
                        var point = RectTransformUtility.WorldToScreenPoint(UiEventCamera, corner);
                        if (outline == null || !outline.enabled || outline.rectTransform.rect.size != tileRect.rect.size ||
                            outline.IsRaycastLocationValid(point, UiEventCamera))
                            throw new Exception("Smoke: training yard highlight does not follow the tile silhouette");
                    }
                }
                var choice=Game.Choices().FirstOrDefault(c=>c.id.StartsWith("climb:"))??
                    Game.Choices().First(c=>c.id!="skip" && !c.id.StartsWith("trade:"));
                string before=JsonUtility.ToJson(Game.State);int frames=Recording.frames.Count;
                if(choice.id.StartsWith("climb:"))
                {
                    string source="courtier:"+choice.id.Split(':')[1];
                    boardChoiceButtons[source].onClick.Invoke();ValidateBoardTargets();
                    boardChoiceButtons[source].onClick.Invoke();
                    if(selectedCourtier!=-1 || boardChoiceButtons.ContainsKey(choice.id)) throw new Exception("Smoke: tapping a courtier again did not cancel its selection");
                    boardChoiceButtons[source].onClick.Invoke();yield return new WaitForEndOfFrame();
                    if(JsonUtility.ToJson(Game.State)!=before || Recording.frames.Count!=frames) throw new Exception("Smoke: courtier selection changed rules/history");
                }
                if (IsAuxiliaryChoice(choice)) ValidateButtonRaycast(auxiliaryChoiceButtons[choice.id]);
                else
                {
                    var button=boardChoiceButtons[choice.id];ValidateButtonRaycast(button);
                    var border=button.transform.Find("LegalGlow").GetComponent<Graphic>();float minimum=border.color.a,maximum=minimum;
                    float pulseDeadline=Time.realtimeSinceStartup+1.2f;
                    while(maximum-minimum<.08f && Time.realtimeSinceStartup<pulseDeadline)
                    {
                        yield return null;minimum=Mathf.Min(minimum,border.color.a);maximum=Mathf.Max(maximum,border.color.a);
                    }
                    if(maximum-minimum<.08f) throw new Exception("Smoke: workstation highlight is not visibly pulsing");
                }
                if(scenario==0 || scenario==2 || scenario==3 || scenario==7 || scenario==8)
                    CaptureValidation(Path.Combine(output,"workstation-"+scenarios[scenario].kind+".png"));
                InvokeTableChoice(choice);while(motion.IsBusy) yield return null;
                if(choice.id=="pay")
                {
                    yield return new WaitForEndOfFrame();
                    ValidateButtonRaycast(auxiliaryChoiceButtons["skip"]);
                }
                if(Recording.frames.Count!=frames+1 || Game.State.active!=setup.active) throw new Exception("Smoke: board workstation did not execute exactly one command");
                ValidateEmbeddedActions();bool reveal=UndoPolicy.RevealsInformation(setup,Game.State);
                string executed=JsonUtility.ToJson(Game.State);int afterFrames=Recording.frames.Count;
                Undo();yield return null;
                if(reveal)
                {
                    if(JsonUtility.ToJson(Game.State)!=executed || Recording.frames.Count!=afterFrames || CanUndoStep)
                        throw new Exception("Smoke: personal undo crossed a revealed-card action");
                    ShowSettings();yield return new WaitForEndOfFrame();
                    overlay.GetComponentsInChildren<Button>().Single(b=>b.name=="Button_撤销整个回合").onClick.Invoke();
                    CloseOverlay();
                    yield return null;
                }
                if(JsonUtility.ToJson(Game.State)!=before || Recording.frames.Count!=frames) throw new Exception("Smoke: workstation undo did not restore its allowed state");
                ValidateEmbeddedActions();Debug.Log("WHITE_CASTLE_WORKSTATION_OK: "+scenarios[scenario].kind+"; command="+choice.id);
            }
            ResetTableLayout();
        }
        IEnumerator SmokeRoundAndOrder(State ready)
        {
            var setup = ready.Copy();
            setup.placed = true;
            setup.turn = 3 * setup.players.Length - 1;
            var placedDice = new List<Die>();
            foreach (int space in new[] { 0, 7, 8 + setup.active * 3 })
            {
                var die = setup.bridge.First();
                setup.bridge.Remove(die);
                setup.spaces[space].dice.Add(die);
                placedDice.Add(die);
            }
            for (int position = 0; position < setup.order.Length; position++)
            {
                var player = setup.players[setup.order[position]];
                player.resources[(int)Resource.Influence] = position;
            }
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Round and turn-order validation");
            BuildTable(); Refresh();
            var roundStart = BoardArtworkPoint(2097, 40);
            var roundEnd = BoardArtworkPoint(2097, 97.5f);
            var round = (RectTransform)board.Find("RoundMarker");
            if (Vector2.Distance(round.anchoredPosition, roundStart) > .1f)
                throw new Exception("Smoke: the round marker must start over the first numeral at the upper right");
            var oldDice = setup.bridge.Concat(placedDice).ToArray();
            var nextFaces = setup.upcomingDice.Take(oldDice.Length).ToArray();
            var starts = Enumerable.Range(0, setup.order.Length)
                .Select(i => ((RectTransform)board.Find("TurnOrder_" + i)).anchoredPosition).ToArray();
            InvokeTableChoice(Game.Choices().Single(choice => choice.id == "confirm"));
            round = (RectTransform)board.Find("RoundMarker");
            var leader = (RectTransform)board.Find("TurnOrder_0");
            var bridges = board.Find("RoundDiceOnBridges");
            if (bridges == null || dieRects.Values.Any(die => die.gameObject.activeSelf) || placedDieRects.Count != 0)
                throw new Exception("Smoke: new dice must stay hidden until their roll on the bridge");
            foreach (var die in oldDice)
            {
                var collected = bridges.Find("CollectedDie_" + die.id);
                if (collected == null || (placedDice.Contains(die) && collected.gameObject.activeSelf) ||
                    !Game.State.bridge.Where(rolled => rolled.color == die.color)
                        .Any(rolled => Vector3.Distance(dieRects[rolled.id].position, collected.position) < .01f))
                    throw new Exception("Smoke: old dice must be collected directly onto the bridge of their own color");
            }
            if (!motion.IsBusy || Game.State.round != 2 || Vector2.Distance(round.anchoredPosition, roundStart) > .1f ||
                leader.anchoredPosition != starts.Last() || leader.GetComponent<Image>().sprite !=
                    Sprite("Bga/components/base/pieces/heron-" + Catalog.PlayerColors[setup.order.Last()]))
                throw new Exception("Smoke: the new leader must start at its previous slot while the round marker is still on I");
            while (motion.IsBusy) yield return null;
            yield return null;
            ValidateBridgeDice();
            ValidatePlacedDice();
            if (!Game.State.bridge.OrderBy(die => die.id).Select(die => die.value).SequenceEqual(nextFaces))
                throw new Exception("Smoke: the new bridge dice must reveal the stored results");
            if (board.Find("RoundDiceOnBridges") != null || dieRects.Count != oldDice.Length)
                throw new Exception("Smoke: the rolled dice must replace the temporary dice on the bridges");
            if (Vector2.Distance(leader.anchoredPosition, starts[0]) > .01f || Vector2.Distance(round.anchoredPosition, roundEnd) > .1f)
                throw new Exception("Smoke: the new round and leader must land in their printed slots");
            Debug.Log("WHITE_CASTLE_ROUND_ORDER_OK: round numeral, seat order, and dice transition");
        }
        IEnumerator SmokeAutomaticRewards(State ready)
        {
            var setup = ready.Copy();
            setup.placed = true;
            setup.gardens[0] = 1;
            setup.rooms[3] = 202; // Light row advances the heron.
            setup.tasks.Add(Catalog.Do("gardener"));
            setup.players[setup.active].resources = new[] { 7, 4, 0, 4, 5, 0, 4 };
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Automatic reward validation");
            selectedDie = selectedCourtier = -1;
            BuildTable();
            Refresh();
            InvokeTableChoice(Game.Choices().Single(c => c.id == "garden:0"));
            while(motion.IsBusy) yield return null;
            yield return new WaitForEndOfFrame();
            var row = boardChoiceButtons["tile:3:1"];
            if (row.transform.parent != cardRects[3] || boardChoiceButtons.ContainsKey("pay"))
                throw new Exception("Smoke: a paid any-color tile must open castle workstations directly");
            ValidateButtonRaycast(row);
            row.onClick.Invoke();
            while (motion.IsBusy) yield return null;
            yield return new WaitForEndOfFrame();
            if (Game.Current.Get(Resource.Coin) != 0 || Game.Current.Get(Resource.Influence) != 5 ||
                Game.Current.Get(Resource.Seal) != 5)
                throw new Exception("Smoke: the row must execute on one tap and leave the crossing unpaid");
            ValidateButtonRaycast(auxiliaryChoiceButtons["cross"]);
            auxiliaryChoiceButtons["cross"].onClick.Invoke();
            if (Game.Current.Get(Resource.Influence) != 6 || Game.Current.Get(Resource.Seal) != 4)
                throw new Exception("Smoke: the crossing button must charge once and advance the heron");
            while (motion.IsBusy) yield return null;

            setup.gardens[0] = 3;
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Paid garden reward validation");
            Refresh();
            InvokeTableChoice(Game.Choices().Single(c => c.id == "garden:0"));
            if (!auxiliaryChoiceButtons.ContainsKey("pay") || boardChoiceButtons.ContainsKey("pay"))
                throw new Exception("Smoke: entering the garden must immediately offer its printed payment in the action bar");
            while(motion.IsBusy) yield return null;
            yield return new WaitForEndOfFrame();
            ValidateButtonRaycast(auxiliaryChoiceButtons["pay"]);
            auxiliaryChoiceButtons["pay"].onClick.Invoke();
            if (Game.Current.Get(Resource.Coin) != 1 || Game.State.tasks.Single().kind != "courtier")
                throw new Exception("Smoke: paying the garden reward must charge once and start its printed action");
            while (motion.IsBusy) yield return null;

            setup.tasks.Clear();
            setup.tasks.Add(Catalog.Do("warrior"));
            setup.yards[0] = 11;
            setup.well = new[] { 0, 4 };
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Seal overflow validation");
            Refresh();
            InvokeTableChoice(Game.Choices().Single(c => c.id == "yard:0"));
            while(motion.IsBusy) yield return null;
            yield return new WaitForEndOfFrame();
            if (Game.Current.Get(Resource.Coin) != 5 || Game.Current.Get(Resource.Iron) != 4 ||
                Game.Choices().Any(c => c.id == "confirm"))
                throw new Exception("Smoke: the well must grant fixed rewards while seal overflow awaits a decision");
            ValidateButtonRaycast(auxiliaryChoiceButtons["claim-seals"]);
            auxiliaryChoiceButtons["claim-seals"].onClick.Invoke();
            if (Game.Current.Get(Resource.Seal) != 5 || !Game.Choices().Any(c => c.id == "confirm"))
                throw new Exception("Smoke: the claim button must settle the final reward within capacity");
            Debug.Log("WHITE_CASTLE_AUTOMATIC_REWARDS_OK");
        }
        IEnumerator SmokeRoundEndGardenPayments(State ready)
        {
            var setup = ready.Copy();
            setup.turn = setup.players.Length * 3 - 1;
            setup.placed = true;
            int player = setup.active;
            setup.players[player].resources = new[] { 7, 7, 7, 9, 0, 0, 0 };
            setup.players[player].gardeners = new[] { 0, 2, 4, -1, -1 };
            setup.gardens[0] = 2;
            setup.gardens[2] = 3;
            setup.gardens[4] = 4;
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Round-end garden payments validation");
            BuildTable();
            Refresh();
            InvokeTableChoice(Game.Choices().Single(choice => choice.id == "confirm"));
            while (motion.IsBusy) yield return null;
            if (Game.State.phase != Phase.RoundEnd || Game.State.active != player ||
                auxiliaryChoiceButtons.Keys.Count(id => id.StartsWith("pay-effect:")) != 3 || boardChoiceButtons.Count != 0)
                throw new Exception("Smoke: round-end member payments must appear directly as personal action buttons");

            foreach (var (family, destination) in new[] { ("gardener", "garden:1"), ("courtier", "audience"), ("warrior", "yard:0") })
            {
                yield return new WaitForEndOfFrame();
                var pay = auxiliaryChoiceButtons["pay-effect:0"];
                ValidateButtonRaycast(pay);
                if (pay.transform.Find("ActionContent/ActionIcon_action-" + family) == null)
                    throw new Exception("Smoke: the round-end payment button must identify its member action");
                int coins = Game.Current.Get(Resource.Coin);
                pay.onClick.Invoke();
                while (motion.IsBusy) yield return null;
                yield return new WaitForEndOfFrame();
                if (Game.Current.Get(Resource.Coin) != coins - 3 || Game.State.tasks[0].kind != family || auxiliaryChoiceButtons.ContainsKey("pay"))
                    throw new Exception("Smoke: one payment click must charge three coins and open the member's actual destinations");
                ValidateButtonRaycast(boardChoiceButtons[destination]);
                auxiliaryChoiceButtons["skip"].onClick.Invoke();
            }
            if (!Game.Choices().Any(choice => choice.id == "confirm"))
                throw new Exception("Smoke: resolving the three member payments must leave round-end confirmation available");
            Debug.Log("WHITE_CASTLE_ROUND_END_GARDEN_PAYMENTS_OK: direct buttons, one payment each, and member destinations");

            setup.players[player].gardeners = new[] { 0, -1, -1, -1, -1 };
            setup.gardens[0] = 7;
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Single round-end garden validation");
            BuildTable();
            Refresh();
            int beforeCoins = Game.Current.Get(Resource.Coin);
            InvokeTableChoice(Game.Choices().Single(choice => choice.id == "confirm"));
            while (motion.IsBusy) yield return null;
            yield return new WaitForEndOfFrame();
            if (!boardChoiceButtons.TryGetValue("round-garden:0", out var garden) ||
                Game.Current.Get(Resource.Coin) != beforeCoins || Game.Choices().Any(choice => choice.id == "confirm"))
                throw new Exception("Smoke: a single round-end garden must wait for the highlighted card to be clicked");
            ValidateButtonRaycast(garden);
            garden.onClick.Invoke();
            if (Game.Current.Get(Resource.Coin) != beforeCoins + 3 || !Game.Choices().Any(choice => choice.id == "confirm"))
                throw new Exception("Smoke: clicking the single garden must grant its reward and unlock round-end confirmation");
            while (motion.IsBusy) yield return null;
            Debug.Log("WHITE_CASTLE_SINGLE_ROUND_END_GARDEN_OK: the garden reward waits for an explicit click");
        }
        IEnumerator SmokeInfluenceFlight(State ready)
        {
            var setup = ready.Copy();
            setup.placed = true;
            setup.rooms[3] = 202;
            setup.tasks.Add(Catalog.Do("tile-light"));
            int player = setup.active;
            var peers = Enumerable.Range(0, setup.players.Length).Where(index => index != player).ToArray();
            foreach (var (index, influence, stamp) in new[] { (player, 4, 1), (peers[0], 4, 2), (peers[1], 5, 3), (peers[2], 6, 4) })
            {
                setup.players[index].resources[(int)Resource.Influence] = influence;
                setup.players[index].influenceStamp = stamp;
            }
            setup.stamp = 4;
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Heron flight validation");
            BuildTable(); Refresh();
            board.localRotation = Quaternion.Euler(0f, 0f, 180f);
            board.localScale *= .8f;

            Vector2 start = BoardArtworkPoint(675, 133);
            Vector2 gate = BoardArtworkPoint(734, 119);
            var reward = boardChoiceButtons["tile:3:1"];
            var origin = reward.transform.position;
            reward.onClick.Invoke();
            var marker = (RectTransform)board.Find("Influence_" + player);
            var formerStack = (RectTransform)board.Find("Influence_" + peers[0]);
            var heron = flightLayer.GetComponentsInChildren<Image>().Single(image => image.sprite ==
                Sprite("Bga/components/base/icons/action-passage-of-time"));
            if (Vector3.Distance(heron.transform.position, origin) > .05f || marker.anchoredPosition != start ||
                formerStack.anchoredPosition != BoardArtworkPoint(675, 119) || Game.Current.Get(Resource.Influence) != 5)
                throw new Exception("Smoke: the heron must start at the reward while both affected markers start in their old slots");

            do { yield return null; } while (motion.IsBusy && Vector2.Distance(marker.anchoredPosition, start) < .01f);
            if (!motion.IsBusy || !heron.isActiveAndEnabled || Vector3.Distance(heron.transform.position, origin) < .01f ||
                Vector2.Distance(marker.anchoredPosition, gate) < .01f)
                throw new Exception("Smoke: the heron and influence marker must move at the same time");
            while (motion.IsBusy) yield return null;
            if (Vector2.Distance(marker.anchoredPosition, gate) > .01f ||
                Vector2.Distance(formerStack.anchoredPosition, start) > .01f ||
                !auxiliaryChoiceButtons.ContainsKey("cross"))
                throw new Exception($"Smoke: expected gate {gate} and remaining stack {start}; " +
                    $"got {marker.anchoredPosition} and {formerStack.anchoredPosition}, crossing available={auxiliaryChoiceButtons.ContainsKey("cross")}");

            auxiliaryChoiceButtons["cross"].onClick.Invoke();
            marker = (RectTransform)board.Find("Influence_" + player);
            if (marker.anchoredPosition != gate || Game.Current.Get(Resource.Influence) != 6)
                throw new Exception("Smoke: paying the crossing must start a new flight from the gate");
            while (motion.IsBusy) yield return null;
            yield return new WaitForEndOfFrame();
            if (Vector2.Distance(marker.anchoredPosition, BoardArtworkPoint(884, 119)) > .01f || board.Find("HeronFlightDestination") != null)
                throw new Exception("Smoke: the crossing must land above the existing influence marker");
            Debug.Log("WHITE_CASTLE_INFLUENCE_FLIGHT_OK: reward source, simultaneous movement, gate crossing and stacking on a rotated board");
        }
        IEnumerator SmokeResourceGains(State ready)
        {
            var setup = ready.Copy();
            setup.placed = true;
            int player = setup.active;
            setup.players[player].resources = new[] { 1, 2, 3, 4, 1, 6, 0 };
            var reward = Catalog.All(Catalog.Gain(Resource.Food, 2), Catalog.Gain(Resource.Iron), Catalog.Gain(Resource.Pearl, 2),
                Catalog.Gain(Resource.Coin, 3), Catalog.Gain(Resource.Seal, 2), Catalog.Gain(Resource.Point, 2));
            setup.tasks.Add(new Effect("order", 1, 0, reward));
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Resource animation validation");
            BuildTable(); Refresh();
            var seat = seats[player];
            seat.localRotation = Quaternion.Euler(0, 0, 180);
            seat.localScale *= .75f;
            InvokeTableChoice(Game.Choices().Single(choice => choice.id == "effect:0"));

            var markers = Enumerable.Range(0, 3).Select(index => (RectTransform)seat.Find("ResourceCube_" + index)).ToArray();
            var coin = seat.Find("CoinCounter").GetComponentInChildren<TMP_Text>();
            var fan = seat.Find("PointCounter").GetComponentInChildren<TMP_Text>();
            var seals = seat.Find("SealStock").GetComponentsInChildren<Image>();
            var tokens = flightLayer.GetComponentsInChildren<Image>();
            var tracked = TrackedResourceFlights(tokens);
            if (tokens.Count(image => image.sprite == Sprite("Bga/components/base/icons/coin")) != 3 ||
                tokens.Count(image => image.sprite == Sprite("Bga/components/base/icons/seal")) != 2 ||
                tokens.Count(image => image.sprite == Sprite("Bga/components/base/icons/vp")) != 2 ||
                tracked[0].Length != 2 || tracked[1].Length != 1 || tracked[2].Length != 2 ||
                coin.text != "4" || fan.text != "6" || seals.Count(image => image.enabled) != 1 ||
                markers.Where((marker, index) => marker.anchoredPosition != ResourceSlotPoint(index, index + 1)).Any())
                throw new Exception("Smoke: resources must start at their previous values with one flight per gained token");

            var destinations = new[] { 3, 3, 5 }.Select((value, track) =>
                (Vector2)seat.TransformPoint(ResourceSlotPoint(track, value))).ToArray();
            var startDistances = tracked.Select((group, track) => Vector2.Distance(group[0].rectTransform.position, destinations[track])).ToArray();
            var approaching = new bool[3];
            do { yield return null; } while (motion.IsBusy && markers[0].anchoredPosition == ResourceSlotPoint(0, 1));
            if (!motion.IsBusy || markers.Where((marker, index) => marker.anchoredPosition.y <= ResourceSlotPoint(index, index + 1).y).Any())
                throw new Exception("Smoke: the three markers must move up on the rotated player board");
            while (motion.IsBusy)
            {
                for (int track = 0; track < tracked.Length; track++)
                {
                    var flight = tracked[track][0];
                    approaching[track] |= flight != null && Vector2.Distance(flight.rectTransform.position, destinations[track]) < startDistances[track] * .5f;
                }
                yield return null;
            }
            if (!approaching.All(value => value) || coin.text != "7" || fan.text != "8" || seals.Count(image => image.enabled) != 3)
                throw new Exception("Smoke: resource numbers and seals must show their totals when the tokens land");
            ValidateResourceTrack(player);
            Debug.Log("WHITE_CASTLE_RESOURCE_FLIGHTS_OK: tracks, coin, seal and fan land on a rotated player board");
        }
        IEnumerator SmokeResourceSpending(State ready)
        {
            var setup = ready.Copy();
            setup.placed = true;
            int player = setup.active;
            setup.players[player].resources = new[] { 3, 3, 3, 4, 4, 0, 0 };
            // Simultaneous payments and an iron reward in the same command.
            setup.tasks.Add(new Effect("order", 1, 0, new Effect("sequence", 1, 0,
                Catalog.Gain(Resource.Food, -1), Catalog.Gain(Resource.Iron, -2), Catalog.Gain(Resource.Pearl, -1),
                Catalog.Gain(Resource.Coin, -2), Catalog.Gain(Resource.Seal, -2), Catalog.Gain(Resource.Iron))));
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Resource spending validation");
            BuildTable(); Refresh();
            var seat = seats[player];
            seat.localRotation = Quaternion.Euler(0, 0, 180);
            seat.localScale *= .75f;
            InvokeTableChoice(Game.Choices().Single(choice => choice.id == "effect:0"));

            var markers = Enumerable.Range(0, 3).Select(index => (RectTransform)seat.Find("ResourceCube_" + index)).ToArray();
            var coin = seat.Find("CoinCounter").GetComponentInChildren<TMP_Text>();
            var seals = seat.Find("SealStock");
            var tokens = flightLayer.GetComponentsInChildren<Image>();
            var coinFlights = tokens.Where(image => image.sprite == Sprite("Bga/components/base/icons/coin")).ToArray();
            var tracked = TrackedResourceFlights(tokens);
            if (coinFlights.Length != 2 || tokens.Count(image => image.sprite == Sprite("Bga/components/base/icons/seal")) != 2 ||
                Vector2.Distance(coinFlights[0].rectTransform.position, coin.transform.parent.position) > .05f ||
                coin.text != "3" || seals.GetComponentsInChildren<Image>().Count(image => image.enabled) != 3 ||
                markers.Where((marker, index) => marker.anchoredPosition != ResourceSlotPoint(index, 3)).Any())
                throw new Exception("Smoke: payments must fly out from the stock and slides must start at the old slots");
            if (tracked[0].Length != 1 || tracked[1].Length != 3 || tracked[2].Length != 1 || tracked[1][2].enabled ||
                tracked.Where((group, track) => !group[0].enabled || Vector2.Distance(group[0].rectTransform.position, markers[track].position) > .05f).Any())
                throw new Exception("Smoke: tracked payments must depart from their old slots one icon per unit, with the iron gain queued");

            do { yield return null; } while (motion.IsBusy && markers[0].anchoredPosition == ResourceSlotPoint(0, 3));
            if (markers.Where((marker, index) => marker.anchoredPosition.y >= ResourceSlotPoint(index, 3).y).Any())
                throw new Exception("Smoke: the three spent resource markers must move down the rotated tracks");
            bool sawIronDrop = false;
            bool sawIronGain = false;
            while (motion.IsBusy)
            {
                sawIronDrop |= markers[1].anchoredPosition.y < ResourceSlotPoint(1, 2).y;
                var incoming = tracked[1][2];
                if (incoming != null && incoming.enabled)
                {
                    if (tracked[1].Take(2).Any(flight => flight != null && flight.isActiveAndEnabled))
                        throw new Exception("Smoke: the iron gain must wait for both outgoing iron tokens");
                    sawIronGain = true;
                }
                yield return null;
            }
            if (!sawIronDrop || !sawIronGain || coin.text != "2" || seals.childCount != 2 || seals.GetComponentsInChildren<Image>().Any(image => !image.enabled))
                throw new Exception("Smoke: spending and then regaining iron must visit the lower slot before returning; outgoing stock must settle");
            ValidateResourceTrack(player);
            Debug.Log("WHITE_CASTLE_RESOURCE_SPENDING_OK: descending tracks, outgoing coins and seals, and mixed changes on a rotated player board");
        }
        Image[][] TrackedResourceFlights(Image[] tokens)
        {
            return new[] { "food", "iron", "pearl" }.Select(icon =>
            {
                var sprite = Sprite("Bga/components/base/icons/" + icon);
                return tokens.Where(image => image.sprite == sprite).ToArray();
            }).ToArray();
        }
        IEnumerator SmokeFiveIronYard(State ready)
        {
            foreach(int first in new[]{2,3})
            {
                var setup=ready.Copy();setup.placed=true;setup.yards[2]=2;setup.yards[3]=13;
                setup.tasks.Clear();setup.tasks.Add(Catalog.Do("warrior"));
                setup.players[setup.active].resources[(int)Resource.Iron]=5;
                Game=new Rules(setup);Recording=new Match();History.Append(Recording,Game.State,"Five-iron yard validation");
                selectedDie=selectedCourtier=-1;BuildTable();Refresh();yield return new WaitForEndOfFrame();

                Button YardButton(int tile) => board.Find("YardTile_"+tile).GetComponent<Button>();
                int second=first==2?3:2;
                int coins=Game.Current.Get(Resource.Coin),deployed=Game.Current.warriors.Count(i=>i>=0);
                ValidateButtonRaycast(YardButton(first));ValidateButtonRaycast(YardButton(second));
                YardButton(first).onClick.Invoke();while(motion.IsBusy) yield return null;
                if(Game.Current.Get(Resource.Coin)!=coins+(first==3?5:0) || Game.Current.Get(Resource.Iron)!=0 ||
                    Game.Current.warriors.Count(i=>i==2)!=1 || YardButton(first)!=null)
                    throw new Exception("Smoke: first five-iron tile must resolve its own action and deploy once");
                if(first==2)
                {
                    if(YardButton(second)!=null || !boardChoiceButtons.ContainsKey("garden:0"))
                        throw new Exception("Smoke: the second yard tile must wait for the gardener action");
                    InvokeTableChoice(Game.Choices().Single(c=>c.id=="skip"));
                }
                yield return new WaitForEndOfFrame();
                ValidateButtonRaycast(YardButton(second));YardButton(second).onClick.Invoke();
                if(second==2)
                {
                    if(!boardChoiceButtons.ContainsKey("garden:0")) throw new Exception("Smoke: the second yard tile must open its own action");
                    InvokeTableChoice(Game.Choices().Single(c=>c.id=="skip"));
                }
                if(Game.Current.Get(Resource.Coin)!=coins+5 || Game.Current.Get(Resource.Iron)!=0 ||
                    Game.Current.warriors.Count(i=>i>=0)!=deployed+1 || !Game.Choices().Any(c=>c.id=="confirm"))
                    throw new Exception("Smoke: both yard tiles must resolve for one payment and deployment");
                Debug.Log("WHITE_CASTLE_FIVE_IRON_YARD_OK: first tile="+first);
            }
        }
        IEnumerator SmokeYardScrollAndTrack(State ready, string output)
        {
            var setup = ready.Copy();
            setup.placed = true;
            setup.yards[0] = 14;
            setup.rooms[3] = 208; // Its lower scroll is larger.
            setup.rooms[4] = 209; // Its upper scroll is larger.
            setup.tasks.Add(Catalog.Do("warrior"));
            setup.players[0].resources[(int)Resource.Influence] = 11;
            setup.players[1].resources[(int)Resource.Influence] = 11;
            setup.players[2].resources[(int)Resource.Influence] = 15;
            setup.players[0].influenceStamp = 6;
            setup.players[1].influenceStamp = 5;
            setup.stamp = 6;
            Game = new Rules(setup);
            Recording = new Match(); History.Append(Recording, Game.State, "Yard scroll validation");
            selectedDie = selectedCourtier = -1; BuildTable(); Refresh();
            yield return new WaitForEndOfFrame();

            var upper = (RectTransform)board.Find("Influence_0");
            var lower = (RectTransform)board.Find("Influence_1");
            var single = (RectTransform)board.Find("Influence_2");
            if (Vector2.Distance(lower.anchoredPosition, BoardArtworkPoint(1280, 133)) > .01f ||
                Vector2.Distance(single.anchoredPosition, BoardArtworkPoint(1604, 133)) > .01f ||
                Mathf.Abs(upper.anchoredPosition.x - lower.anchoredPosition.x) > .01f ||
                upper.anchoredPosition.y <= lower.anchoredPosition.y || upper.GetSiblingIndex() <= lower.GetSiblingIndex())
                throw new Exception("Smoke: influence markers must stack up from each printed center in arrival order");
            // The widest opaque corner of the influence token is 44.5 px from the center of its 81 px sprite.
            float influenceRadius = single.rect.width * 44.5f / 81f;
            if (influenceRadius < BoardArtworkSize(new Vector2(26, 0)).x || influenceRadius > BoardArtworkSize(new Vector2(28, 0)).x)
                throw new Exception("Smoke: the influence marker must fill the printed circle");
            for (int i = 0; i < setup.order.Length; i++)
            {
                var heron = (RectTransform)board.Find("TurnOrder_" + i);
                var baseCenter = heron.anchoredPosition + Vector2.Scale(heron.rect.size, new Vector2(-2f / 170f, -54f / 153f));
                var printedCenter = turnOrderCenters[i];
                var baseSize = Vector2.Scale(heron.rect.size, new Vector2(114f / 170f, 44f / 153f));
                var inner = BoardArtworkSize(new Vector2(81, 30));
                var outer = BoardArtworkSize(new Vector2(89, 37));
                if (Vector2.Distance(baseCenter, BoardArtworkPoint(printedCenter.x, printedCenter.y)) > 1f ||
                    baseSize.x < inner.x || baseSize.y < inner.y || baseSize.x > outer.x || baseSize.y > outer.y)
                    throw new Exception("Smoke: the heron base must sit centered and fill its printed turn-order space");
            }
            var coin = seats[setup.active].Find("CoinCounter").GetComponentInChildren<TMP_Text>();
            if (coin.color != Color.white || (coin.fontStyle & FontStyles.Bold) == 0 || coin.fontSizeMax < 60)
                throw new Exception("Smoke: coin count needs readable bold white numerals");

            boardChoiceButtons["yard:0"].onClick.Invoke();
            while (motion.IsBusy) yield return null;
            var choices = Game.Choices().Where(c => c.id.StartsWith("tile:")).ToArray();
            if (choices.Length != 8 || boardChoiceButtons.Count != 8)
                throw new Exception("Smoke: yard scroll must offer the eight light castle actions");
            foreach (var choice in choices)
            {
                var button = boardChoiceButtons[choice.id];
                if (button.transform.parent != cardRects[choice.target])
                    throw new Exception("Smoke: yard scroll must highlight rows on their castle cards");
                ValidateButtonRaycast(button);
            }
            ValidateDiplomatScroll("tile:3:0", .05f, .33f);
            ValidateDiplomatScroll("tile:4:0", .05f, .64f);
            CaptureValidation(Path.Combine(output, "yard-scroll-and-track.png"));
            Game.State.tasks[0] = Catalog.Do("tile-any");
            Refresh();
            yield return new WaitForEndOfFrame();
            ValidateDiplomatScroll("tile:3:1", .36f, .94f);
            ValidateDiplomatScroll("tile:4:1", .66f, .94f);
            Debug.Log("WHITE_CASTLE_YARD_SCROLL_TRACK_OK");

            void ValidateDiplomatScroll(string id, float top, float bottom)
            {
                var target = (RectTransform)boardChoiceButtons[id].transform;
                var card = (RectTransform)target.parent;
                var art = FitArtwork(card.rect.size, card.GetComponent<Image>().sprite.rect.size);
                float targetTop = .5f - (target.anchoredPosition.y + target.rect.yMax) / art.y;
                float targetBottom = .5f - (target.anchoredPosition.y + target.rect.yMin) / art.y;
                if (Mathf.Abs(targetTop - top) > .025f || Mathf.Abs(targetBottom - bottom) > .025f)
                    throw new Exception("Smoke: second-floor highlight and hit area must follow each printed scroll");
                ValidateButtonRaycast(boardChoiceButtons[id]);
            }
        }
        IEnumerator SmokeDiceStacks(string output)
        {
            for(int count=2;count<=4;count++)
            {
                StartGame(count,2000+count);
                for(int step=0;Game.State.phase==Phase.Draft && step<300;step++)
                    Game.Apply(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
                if(Game.State.phase!=Phase.Playing) throw new Exception("Smoke: dice stack setup draft did not finish");
                foreach(var player in Game.State.players) player.resources[(int)Resource.Coin]=30;
                Recording=new Match();History.Append(Recording,Game.State,"Dice stack validation");BuildTable();Refresh();
                if(count==3) {board.localScale*=.75f;board.localRotation=Quaternion.Euler(0,0,180);}
                var first=Game.Choices().First(c=>c.id.StartsWith("place:") && c.target==0);
                int firstDie=int.Parse(first.id.Split(':')[1]),firstPlayer=Game.State.active;
                InvokeTableChoice(first);
                if(placedDieRects[firstDie].parent.gameObject.activeSelf || motion.FlightCount==0)
                    throw new Exception("Smoke: placed die duplicated its landing view during flight");
                while(motion.IsBusy) yield return null;
                ValidatePlacedDice();yield return new WaitForEndOfFrame();
                CaptureValidation(Path.Combine(output,"dice-centered-"+count+".png"));
                for(int step=0;Game.State.active==firstPlayer && step<200;step++)
                {
                    var choices=Game.Choices();
                    var next=choices.FirstOrDefault(c=>c.id=="skip" || c.id=="stop")??choices.FirstOrDefault(c=>c.id=="confirm")??choices.First(c=>!c.id.StartsWith("trade:"));
                    InvokeTableChoice(next);while(motion.IsBusy) yield return null;
                }
                if(Game.State.active==firstPlayer) throw new Exception("Smoke: first dice turn did not confirm");
                if(count==2)
                {
                    if(Game.Choices().Any(c=>c.id.StartsWith("place:") && c.target==0)) throw new Exception("Smoke: two-player castle workstation accepted a second die");
                    seats[Game.State.active].localScale*=.75f;
                    Game.Current.resources[(int)Resource.Food] = 0;
                    var red = Game.Ends().Last(d => d.color == 0);
                    var personal=Game.Choices().Single(c=>c.id==$"place:{red.id}:{8 + Game.State.active * 3}");
                    InvokeTableChoice(personal);
                    if (Game.Current.Get(Resource.Food) != 1 || Game.State.tasks.Count == 0)
                        throw new Exception("Smoke: the red personal die space must collect its leftmost food before the card action");
                    while(motion.IsBusy) yield return null;
                    ValidatePlacedDice();yield return new WaitForEndOfFrame();CaptureValidation(Path.Combine(output,"dice-personal-centered.png"));
                }
                else
                {
                    string before=JsonUtility.ToJson(Game.State);int frames=Recording.frames.Count;
                    var second=Game.Choices().First(c=>c.id.StartsWith("place:") && c.target==0);int secondDie=int.Parse(second.id.Split(':')[1]);
                    InvokeTableChoice(second);
                    if(Game.State.spaces[0].dice.Count!=2 || placedDieRects[secondDie].parent.gameObject.activeSelf)
                        throw new Exception("Smoke: incoming stacked die has no separate flight target");
                    while(motion.IsBusy) yield return null;
                    ValidatePlacedDice();ValidateTableGeometry();yield return new WaitForEndOfFrame();
                    CaptureValidation(Path.Combine(output,"dice-stack-"+count+".png"));
                    SaveProgress();var saved=History.Autosave();if(saved==null) throw new Exception("Smoke: dice stack did not save");
                    Resume(saved);ValidatePlacedDice();OpenReplay(saved);Seek(saved.frames.Count-1);ValidatePlacedDice();
                    Resume(saved);Undo();yield return null;ValidatePlacedDice();
                    if(Game.State.spaces[0].dice.Count!=1 || Recording.frames.Count!=frames || JsonUtility.ToJson(Game.State)!=before)
                        throw new Exception("Smoke: stack undo failed to preserve the centered first die");
                }
                Debug.Log("WHITE_CASTLE_DICE_STACK_OK: players="+count+"; base centered; depth, landing, undo and persistence checked");
                ResetTableLayout();
            }
        }
        IEnumerator SmokeWellDice(string output)
        {
            StartGame(4, 2067);
            while (Game.State.phase == Phase.Draft)
                Game.Apply(Game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);
            var state = Game.State;
            state.turn = 11;
            state.players[state.active].resources[(int)Resource.Coin] = 30;
            state.spaces[7].dice.AddRange(state.bridge.Take(11));
            state.bridge.RemoveRange(0, 11);
            Recording = new Match();
            History.Append(Recording, state, "Well dice validation");
            Refresh();

            var placement = Game.Choices().First(choice => choice.target == 7 && choice.id.StartsWith("place:"));
            InvokeTableChoice(placement);
            int arriving = int.Parse(placement.id.Split(':')[1]);
            if (!motion.IsBusy || placedDieRects[arriving].parent.gameObject.activeSelf)
                throw new Exception("Smoke: the incoming well die has no separate landing view");
            while (motion.IsBusy) yield return null;
            ValidatePlacedDice();

            var dice = state.spaces[7].dice.Select(die => placedDieRects[die.id]).ToArray();
            var lowerRight = BoardArtworkPoint(1125, 1150);
            var upperLeft = BoardArtworkPoint(875, 1009);
            var occupied = new List<Rect>();
            foreach (var die in dice)
            {
                // The visible front face and sides must fit beyond the rewards, above the board edge.
                var center = ((RectTransform)die.parent).anchoredPosition;
                var topFace = center + die.anchoredPosition;
                var half = die.rect.size * .5f;
                var bounds = UnityEngine.Rect.MinMaxRect(topFace.x - half.x, center.y - half.y, center.x + half.x, topFace.y + half.y);
                if (bounds.xMin < upperLeft.x || bounds.xMax > lowerRight.x || bounds.yMin < lowerRight.y - 1f ||
                    bounds.yMax > upperLeft.y + 1f || occupied.Any(existing => existing.Overlaps(bounds)))
                    throw new Exception("Smoke: well dice overlap each other or leave the right-side area");
                occupied.Add(bounds);
            }
            yield return new WaitForEndOfFrame();
            CaptureValidation(Path.Combine(output, "well-dice.png"));
            OpenReplay(Recording);
            Seek(1);
            ValidatePlacedDice();
            Debug.Log("WHITE_CASTLE_WELL_DICE_OK: twelve dice, separate landing, no overlap and replay");
        }

        IEnumerator SmokeBridgeDice(string output)
        {
            for(int count=2;count<=4;count++)
            {
                StartGame(count,3100+count);
                for(int step=0;Game.State.phase==Phase.Draft && step<300;step++)
                    Game.Apply(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
                if(Game.State.phase!=Phase.Playing) throw new Exception("Smoke: bridge setup draft did not finish");
                foreach(var player in Game.State.players) player.resources[(int)Resource.Coin]=30;
                Recording=new Match();History.Append(Recording,Game.State,"Bridge validation");BuildTable();Refresh();
                if(count==3) board.localScale*=.75f;
                int taken=0;
                while(Game.State.bridge.Any(d=>d.color==0))
                {
                    if(count==3) board.localRotation=Quaternion.Euler(0,0,180);
                    ValidateBridgeDice();
                    var beforePositions=dieRects.ToDictionary(p=>p.Key,p=>p.Value.anchoredPosition);
                    var row=Game.State.bridge.Where(d=>d.color==0).OrderBy(d=>d.value).ThenBy(d=>d.id).ToArray();
                    int dieId=(taken%2==0?row.First():row.Last()).id;
                    InvokeTableChoice(Game.Choices().Single(c=>c.id=="place:"+dieId+":7"));
                    while(motion.IsBusy) yield return null;
                    foreach(var pair in dieRects)
                        if(Vector2.Distance(beforePositions[pair.Key],pair.Value.anchoredPosition)>.01f)
                            throw new Exception("Smoke: bridge dice rearranged before the player confirmed");
                    for(int step=0;!Game.Choices().Any(c=>c.id=="confirm") && step<200;step++)
                    {
                        var choices=Game.Choices();
                        InvokeTableChoice(choices.FirstOrDefault(c=>c.id=="skip" || c.id=="stop")??choices.First(c=>!c.id.StartsWith("trade:")));
                        while(motion.IsBusy) yield return null;
                    }
                    string pending=JsonUtility.ToJson(Game.State);int frames=Recording.frames.Count;
                    SaveProgress();var saved=History.Autosave();if(saved==null) throw new Exception("Smoke: pending bridge layout did not save");
                    Resume(saved);OpenReplay(saved);Seek(saved.frames.Count-1);
                    foreach(var pair in dieRects)
                        if(Vector2.Distance(beforePositions[pair.Key],pair.Value.anchoredPosition)>.01f)
                            throw new Exception("Smoke: pending bridge gap did not survive save/load/replay");
                    Resume(saved);if(count==3) board.localRotation=Quaternion.Euler(0,0,180);
                    if(taken==0) {yield return new WaitForEndOfFrame();CaptureValidation(Path.Combine(output,"bridge-before-confirm-"+count+".png"));}
                    string pendingRecording=JsonUtility.ToJson(Recording);
                    InvokeTableChoice(Game.Choices().Single(c=>c.id=="confirm"));
                    int changed=dieRects.Count(p=>Vector2.Distance(beforePositions[p.Key],p.Value.anchoredPosition)>.01f);
                    if(motion.FlightCount!=changed || (row.Length>2 ? changed==0 : changed!=0))
                        throw new Exception("Smoke: confirmation must slide only when at least one middle die can fill the gap");
                    while(motion.IsBusy) yield return null;
                    ValidateBridgeDice();ValidateNormalDice();
                    var remaining=Game.State.bridge.Where(d=>d.color==0).OrderBy(d=>d.value).ThenBy(d=>d.id).ToArray();
                    if(remaining.Length==1)
                    {
                        bool rightEnd = taken % 2 == 0;
                        var expected=BoardPoint(rightEnd?250.8333f:75.8333f,178.3333f);
                        var lastDie = dieRects[remaining[0].id];
                        if(Vector2.Distance(lastDie.anchoredPosition+TabletopPieceDepth.DieBaseOffset(lastDie.rect.size),expected)>.01f)
                            throw new Exception("Smoke: the final bridge die moved from its original end");
                        yield return new WaitForEndOfFrame();CaptureValidation(Path.Combine(output,"bridge-single-"+(rightEnd?"right":"left")+"-"+count+".png"));
                    }
                    else if(remaining.Length>1)
                    {
                        int untouchedEnd=(taken%2==0?row.Last():row.First()).id;
                        if(Vector2.Distance(beforePositions[untouchedEnd],dieRects[untouchedEnd].anchoredPosition)>.01f)
                            throw new Exception("Smoke: confirmation moved an occupied bridge end instead of only its middle dice");
                    }
                    if(taken==0) {yield return new WaitForEndOfFrame();CaptureValidation(Path.Combine(output,"bridge-after-confirm-"+count+".png"));}
                    string confirmed=JsonUtility.ToJson(Game.State);int confirmedFrames=Recording.frames.Count;
                    Undo();yield return null;
                    if(JsonUtility.ToJson(Game.State)!=confirmed || Recording.frames.Count!=confirmedFrames || CanUndoStep)
                        throw new Exception("Smoke: personal undo crossed the bridge confirmation into the previous turn");
                    if(remaining.Length==1)
                    {
                        var confirmedSave = History.Autosave();
                        OpenReplay(confirmedSave);Seek(confirmedSave.frames.Count-1);
                        ValidateLastBridgeEnd();
                        Resume(confirmedSave);
                        ValidateLastBridgeEnd();
                    }
                    Resume(JsonUtility.FromJson<Match>(pendingRecording));yield return null;
                    if(JsonUtility.ToJson(Game.State)!=pending || Recording.frames.Count!=frames)
                        throw new Exception("Smoke: pending bridge save did not restore its turn");
                    foreach(var pair in dieRects)
                        if(Vector2.Distance(beforePositions[pair.Key],pair.Value.anchoredPosition)>.01f)
                            throw new Exception("Smoke: undoing confirmation did not restore the bridge gap");
                    InvokeTableChoice(Game.Choices().Single(c=>c.id=="confirm"));while(motion.IsBusy) yield return null;
                    ValidateBridgeDice();taken++;

                    void ValidateLastBridgeEnd()
                    {
                        int last = remaining[0].id;
                        if(Vector2.Distance(dieRects[last].anchoredPosition,beforePositions[last])>.01f)
                            throw new Exception("Smoke: the remaining bridge end changed after replaying or reopening a confirmed turn");
                    }
                }
                if(taken!=count+1) throw new Exception("Smoke: bridge regression missed a remaining-dice count");
                Debug.Log("WHITE_CASTLE_BRIDGE_OK: players="+count+"; both ends, all counts, pending gaps, confirmation slides, undo and replay");
                ResetTableLayout();
            }
        }
        IEnumerator SmokeCardActions(string output)
        {
            for(int count=2;count<=4;count++) for(int matches=1;matches<=2;matches++)
            {
                StartGame(count,7200+count*10+matches);
                for(int step=0;Game.State.phase==Phase.Draft && step<300;step++)
                    Game.Apply(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
                if(Game.State.phase!=Phase.Playing) throw new Exception("Smoke: card-action draft did not finish");
                Game.Current.resources=new[]{0,0,0,30,2,0,0};Game.State.rooms[0]=102;
                Array.Copy(matches==1?new[]{1,2,0}:new[]{1,0,0},Game.State.roomColors,3);
                Recording=new Match();History.Append(Recording,Game.State,"Card action validation");BuildTable();Refresh();
                if(count==3) {board.localScale*=.75f;board.localRotation=Quaternion.Euler(0,0,180);}
                int player=Game.State.active,die=Game.Ends().Last(d=>d.color==0).id;
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="place:"+die+":0"));while(motion.IsBusy) yield return null;
                yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                var rows=Game.Choices().Where(c=>c.id.StartsWith("card-row:")).ToArray();
                if(rows.Length!=matches || Game.Current.Get(Resource.Iron)!=0 || Game.Current.Get(Resource.Influence)!=0)
                    throw new Exception("Smoke: matched card actions executed automatically or lost a row");
                foreach(var row in rows)
                {
                    var button=boardChoiceButtons[row.id];ValidateButtonRaycast(button);
                    if(button.transform.parent!=cardRects[0]) throw new Exception("Smoke: matching action highlight is not on the triggering room card");
                }
                var glow=boardChoiceButtons[rows[0].id].transform.Find("LegalGlow").GetComponent<Graphic>();
                float until=Time.realtimeSinceStartup+1.2f;
                while(glow.color.a<.85f && Time.realtimeSinceStartup<until) yield return null;
                if(glow.color.a<.85f) throw new Exception("Smoke: the card action's highlight never becomes bright");
                CaptureValidation(Path.Combine(output,"card-actions-"+matches+"-"+count+".png"));
                string before=JsonUtility.ToJson(Game.State);int frames=Recording.frames.Count;
                InvokeTableChoice(rows.Last());while(motion.IsBusy) yield return null;ValidateEmbeddedActions();
                if(Game.Current.Get(Resource.Iron)!=2 || Game.State.active!=player || Recording.frames.Count!=frames+1)
                    throw new Exception("Smoke: card action did not execute its reward exactly once");
                if(matches==2)
                {
                    var remaining=boardChoiceButtons["card-row:1"];
                    if(remaining.transform.parent!=cardRects[0] || boardChoiceButtons.ContainsKey(rows.Last().id))
                        throw new Exception("Smoke: the remaining card action did not stay on the triggering room card");
                    yield return new WaitForEndOfFrame();ValidateButtonRaycast(remaining);
                    CaptureValidation(Path.Combine(output,"card-actions-remaining-"+count+".png"));
                }
                Undo();yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                if(JsonUtility.ToJson(Game.State)!=before || Recording.frames.Count!=frames) throw new Exception("Smoke: card action undo did not restore pending rows");
                var saved=History.Autosave();if(saved==null) throw new Exception("Smoke: pending card actions did not save");
                OpenReplay(saved);Seek(saved.frames.Count-1);ValidateEmbeddedActions();
                if(boardChoiceButtons.Keys.Any(k=>k.StartsWith("card-row:")) || auxiliaryChoiceButtons.Keys.Any(k=>k.StartsWith("card-row:")))
                    throw new Exception("Smoke: card-row actions remained interactive in replay");
                Resume(saved);ValidateEmbeddedActions();
                for(int action=0;Game.Choices().Any(c=>c.id.StartsWith("card-row:")) && action<3;action++)
                {
                    InvokeTableChoice(Game.Choices().Last(c=>c.id.StartsWith("card-row:")));
                    while(motion.IsBusy) yield return null;
                }
                if(Game.Current.Get(Resource.Iron)!=2 || Game.Current.Get(Resource.Influence)!=(matches==2?1:0) ||
                    Game.State.active!=player || !Game.Choices().Any(c=>c.id=="confirm"))
                    throw new Exception("Smoke: all card rows must settle before the explicit turn confirmation");
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="confirm"));while(motion.IsBusy) yield return null;
                if(Game.State.active==player) throw new Exception("Smoke: card-action turn did not advance on confirmation");
                Debug.Log("WHITE_CASTLE_CARD_ACTIONS_OK: players="+count+"; matchingRows="+matches+"; placement, card highlight, remaining row, undo, save/replay and confirmation");
                ResetTableLayout();
            }
            StartGame(4,7301);
            for(int step=0;Game.State.phase==Phase.Draft && step<300;step++)
                Game.Apply(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
            Game.Current.resources=new[]{0,0,0,30,0,0,0};Game.State.rooms[0]=101;Array.Copy(new[]{0,0,1},Game.State.roomColors,3);
            Recording=new Match();History.Append(Recording,Game.State,"Card cost validation");BuildTable();Refresh();
            int costDie=Game.Ends().Last(d=>d.color==0).id;InvokeTableChoice(Game.Choices().Single(c=>c.id=="place:"+costDie+":0"));
            while(motion.IsBusy) yield return null;
            yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
            if(!boardChoiceButtons.ContainsKey("card-row:1") || boardChoiceButtons.ContainsKey("card-row:0"))
                throw new Exception("Smoke: an unaffordable row must leave one highlighted action on the card");
            string pending=JsonUtility.ToJson(Game.State);SaveProgress();var pendingSave=History.Autosave();
            if(pendingSave==null || JsonUtility.ToJson(pendingSave.frames.Last().state)!=pending)
                throw new Exception("Smoke: compound pending card rows lost effects in JSON persistence");
            Resume(pendingSave);InvokeTableChoice(Game.Choices().Single(c=>c.id=="card-row:1"));
            while(motion.IsBusy) yield return null;
            yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
            if(Game.Current.Get(Resource.Seal)!=1 || Game.Current.Get(Resource.Point)!=1 || !boardChoiceButtons.ContainsKey("card-row:0"))
                throw new Exception("Smoke: the card reward did not unlock its remaining payment action");
            string beforePay=JsonUtility.ToJson(Game.State);InvokeTableChoice(Game.Choices().Single(c=>c.id=="card-row:0"));
            if(Game.Current.Get(Resource.Seal)!=0 || Game.State.tasks[0].kind!="courtier" ||
                !auxiliaryChoiceButtons.ContainsKey("skip") || !boardChoiceButtons.ContainsKey("audience"))
                throw new Exception("Smoke: card-row payment was not applied once before the member action");
            Undo();yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
            if(JsonUtility.ToJson(Game.State)!=beforePay) throw new Exception("Smoke: payment-row undo did not restore its exact pending action");
            Debug.Log("WHITE_CASTLE_CARD_COSTS_OK: executable count, compound JSON persistence, reward unlock, single payment and undo");
        }
        IEnumerator SmokeOutsideActions(string output)
        {
            for(int count=2;count<=4;count++) for(int space=5;space<=6;space++)
            {
                StartGame(count,7400+count*10+space);
                for(int step=0;Game.State.phase==Phase.Draft && step<300;step++)
                    Game.Apply(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
                if(Game.State.phase!=Phase.Playing) throw new Exception("Smoke: outside-action draft did not finish");
                Game.Current.resources=new[]{7,7,7,30,2,0,0};
                Recording=new Match();History.Append(Recording,Game.State,"Outside action validation");BuildTable();Refresh();
                if(count==3) {board.localScale*=.75f;board.localRotation=Quaternion.Euler(0,0,180);}
                int die=Game.Ends().Last().id,player=Game.State.active;
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="place:"+die+":"+space));
                while(motion.IsBusy) yield return null;
                yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                var families=space==5?new[]{"gardener","courtier"}:new[]{"courtier","warrior"};
                var principal=Game.Choices().Where(c=>c.id.StartsWith("principal:")).ToArray();
                if(principal.Length!=2 || families.Any(f=>!principal.Any(c=>c.id=="principal:"+f)))
                    throw new Exception("Smoke: outside workstation exposes the wrong pair of actions");
                var slot=spaceRects[space];var left=(RectTransform)boardChoiceButtons["principal:"+families[0]].transform;
                var right=(RectTransform)boardChoiceButtons["principal:"+families[1]].transform;
                if(left.parent!=board || right.parent!=board || left.anchoredPosition.x>=slot.anchoredPosition.x || right.anchoredPosition.x<=slot.anchoredPosition.x ||
                    Mathf.Abs(left.anchoredPosition.y-slot.anchoredPosition.y)>10.3636f ||
                    auxiliaryChoiceButtons.Keys.Any(k=>k.StartsWith("principal:")))
                    throw new Exception("Smoke: outside actions are not on the two sides of the occupied workstation");
                foreach(string family in families) ValidateButtonRaycast(boardChoiceButtons["principal:"+family]);
                float deadline=Time.realtimeSinceStartup+1.2f;
                while(left.Find("LegalGlow").GetComponent<Graphic>().color.a<.85f && Time.realtimeSinceStartup<deadline) yield return null;
                CaptureValidation(Path.Combine(output,"outside-actions-"+space+"-"+count+".png"));
                string before=JsonUtility.ToJson(Game.State);int frames=Recording.frames.Count;
                SaveProgress();var saved=History.Autosave();if(saved==null) throw new Exception("Smoke: outside action choice did not save");
                Resume(saved);ValidateEmbeddedActions();
                if(Game.State.active!=player || !boardChoiceButtons.ContainsKey("principal:"+families[0]))
                    throw new Exception("Smoke: outside choice did not survive reload");
                foreach(string family in families)
                {
                    InvokeTableChoice(Game.Choices().Single(c=>c.id=="principal:"+family));
                    if(Game.State.tasks.Count==0 || Game.State.tasks[0].kind!=family || Recording.frames.Count!=frames+1 || Game.State.active!=player ||
                        boardChoiceButtons.Keys.Any(k=>k.StartsWith("principal:")))
                        throw new Exception("Smoke: selecting an outside icon did not enter exactly its corresponding action");
                    ValidateEmbeddedActions();Undo();yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                    if(JsonUtility.ToJson(Game.State)!=before || Recording.frames.Count!=frames)
                        throw new Exception("Smoke: outside icon undo did not restore the pair of choices");
                }
                OpenReplay(saved);Seek(saved.frames.Count-1);ValidateEmbeddedActions();
                if(boardChoiceButtons.Keys.Any(k=>k.StartsWith("principal:"))) throw new Exception("Smoke: outside action remains interactive in replay");
                Debug.Log("WHITE_CASTLE_OUTSIDE_ACTIONS_OK: players="+count+"; workstation="+space+"; left="+families[0]+"; right="+families[1]+"; placement, hit tests, reload, both actions, undo and replay");
                ResetTableLayout();
            }
        }
        IEnumerator SmokeUndoBoundaries(string output)
        {
            for(int count=2;count<=4;count++)
            {
                StartGame(count,7800+count);
                for(int step=0;Game.State.phase==Phase.Draft && step<300;step++)
                    Game.Apply(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
                if(Game.State.phase!=Phase.Playing) throw new Exception("Smoke: undo setup did not finish drafting");
                Game.Current.resources=new[]{0,0,0,30,5,0,0};
                Recording=new Match();History.Append(Recording,Game.State,"Undo boundary validation");BuildTable();Refresh();
                if(count==3) seats[Game.State.active].localScale*=.75f;
                string turnStart=JsonUtility.ToJson(Game.State);int player=Game.State.active;
                if(CanUndoStep || CanUndoTurn) throw new Exception("Smoke: initial recorded turn has an undo target");
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="trade:3"));string afterFirst=JsonUtility.ToJson(Game.State);
                while(motion.IsBusy) yield return null;
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="trade:3"));
                while(motion.IsBusy) yield return null;
                yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                actions.Find("Button_撤销").GetComponent<Button>().onClick.Invoke();
                if(JsonUtility.ToJson(Game.State)!=afterFirst || Recording.frames.Count!=2) throw new Exception("Smoke: personal undo did not undo exactly one safe operation");
                var saved=History.Autosave();if(saved==null) throw new Exception("Smoke: undo boundary did not save");
                Resume(saved);yield return new WaitForEndOfFrame();
                actions.Find("Button_撤销").GetComponent<Button>().onClick.Invoke();
                if(JsonUtility.ToJson(Game.State)!=turnStart || Recording.frames.Count!=1 || CanUndoStep)
                    throw new Exception("Smoke: personal undo did not stop at the current turn start after reloading");
                Undo();if(JsonUtility.ToJson(Game.State)!=turnStart) throw new Exception("Smoke: repeated personal undo crossed its turn start");
                for(int trade=0;trade<2;trade++)
                {
                    InvokeTableChoice(Game.Choices().Single(c=>c.id=="trade:3"));
                    while(motion.IsBusy) yield return null;
                }
                int die=Game.Ends().Last().id;InvokeTableChoice(Game.Choices().Single(c=>c.id=="place:"+die+":5"));
                while(motion.IsBusy) yield return null;
                for(int step=0;Game.State.tasks.Count>0 && step<50;step++)
                {InvokeTableChoice(Game.Choices().First(c=>c.id=="skip" || c.id=="stop"));while(motion.IsBusy)yield return null;}
                if(!Game.Choices().Any(c=>c.id=="confirm")) throw new Exception("Smoke: undo whole-turn setup did not settle");
                ShowSettings();yield return new WaitForEndOfFrame();
                var reset=overlay.GetComponentsInChildren<Button>().Single(b=>b.name=="Button_撤销整个回合");ValidateButtonRaycast(reset);
                if(count==4) CaptureValidation(Path.Combine(output,"undo-settings-turn.png"));reset.onClick.Invoke();yield return null;
                if (overlay.childCount==0 || reset.interactable)
                    throw new Exception("Smoke: the menu must stay open and stop at the first frame");
                CloseOverlay();
                if(JsonUtility.ToJson(Game.State)!=turnStart || Recording.frames.Count!=1 || CanUndoStep || CanUndoTurn)
                    throw new Exception("Smoke: settings undo did not remove all operations of the in-progress turn");
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="trade:3"));
                while(motion.IsBusy) yield return null;
                die=Game.Ends().Last().id;InvokeTableChoice(Game.Choices().Single(c=>c.id=="place:"+die+":5"));while(motion.IsBusy)yield return null;
                for(int step=0;Game.State.tasks.Count>0 && step<50;step++)
                {InvokeTableChoice(Game.Choices().First(c=>c.id=="skip" || c.id=="stop"));while(motion.IsBusy)yield return null;}
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="confirm"));while(motion.IsBusy)yield return null;
                string nextTurn=JsonUtility.ToJson(Game.State);int afterConfirm=Recording.frames.Count;
                Undo();yield return null;ValidateEmbeddedActions();
                if(Game.State.active==player || JsonUtility.ToJson(Game.State)!=nextTurn || Recording.frames.Count!=afterConfirm || CanUndoStep)
                    throw new Exception("Smoke: personal undo crossed into the previous confirmed turn");
                saved=History.Autosave();Resume(saved);yield return null;
                if(CanUndoStep || !CanUndoTurn) throw new Exception("Smoke: confirmed handoff undo permissions changed after loading");
                ShowSettings();yield return new WaitForEndOfFrame();
                overlay.GetComponentsInChildren<Button>().Single(b=>b.name=="Button_撤销整个回合").onClick.Invoke();CloseOverlay();yield return null;
                if(JsonUtility.ToJson(Game.State)!=turnStart || Recording.frames.Count!=1)
                    throw new Exception("Smoke: settings at the new turn did not cancel the entire previous turn");
                var reveal=Game.State.Copy();reveal.placed=true;reveal.players[player].resources=new[]{0,0,7,30,5,0,0};
                reveal.players[player].courtiers[0]=0;reveal.rooms[0]=102;reveal.tasks.Clear();reveal.tasks.Add(Catalog.Do("courtier"));
                Game=new Rules(reveal);Recording=new Match();History.Append(Recording,Game.State,"Card reveal undo validation");BuildTable();Refresh();
                int stewardRemaining = reveal.stewardDeck.Count;
                string diplomatRemaining = reveal.diplomatDeck.Count.ToString();
                if (board.Find("StewardDeck").GetComponentInChildren<TMP_Text>().text != stewardRemaining.ToString() ||
                    board.Find("DiplomatDeck").GetComponentInChildren<TMP_Text>().text != diplomatRemaining)
                    throw new Exception("Smoke: each castle deck back must show its own remaining card count");
                string beforeReveal=JsonUtility.ToJson(Game.State);InvokeTableChoice(Game.Choices().Single(c=>c.id=="climb:0:1"));
                var takenCard = cardRects[10 + player].GetComponent<Image>();
                if (takenCard.enabled || cardRects[0].GetComponent<Image>()!=null || !CanUndoStep)
                    throw new Exception("Smoke: room must be empty while its known card flies to the player");
                while (motion.IsBusy) yield return null;
                if (!takenCard.enabled || cardRects[0].GetComponent<Image>()!=null)
                    throw new Exception("Smoke: taking the card must leave the room empty until the light action");
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="light:2"));
                var refill=cardRects[0].GetComponent<Image>();
                if (refill==null || refill.enabled ||
                    board.Find("StewardDeck").GetComponentInChildren<TMP_Text>().text != (stewardRemaining - 1).ToString() ||
                    board.Find("DiplomatDeck").GetComponentInChildren<TMP_Text>().text != diplomatRemaining)
                    throw new Exception("Smoke: the new card should now fly from the deck");
                string afterReveal=JsonUtility.ToJson(Game.State);int revealFrames=Recording.frames.Count;Undo();
                if(JsonUtility.ToJson(Game.State)!=afterReveal || Recording.frames.Count!=revealFrames || CanUndoStep)
                    throw new Exception("Smoke: personal undo crossed a revealed card");
                while(motion.IsBusy)yield return null;
                if (!refill.enabled) throw new Exception("Smoke: the replacement did not appear after it landed");
                yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                if(count==4) CaptureValidation(Path.Combine(output,"undo-reveal-locked.png"));
                SaveProgress();saved=History.Autosave();string revealedRecording=JsonUtility.ToJson(saved);Resume(saved);ValidateEmbeddedActions();
                if(CanUndoStep) throw new Exception("Smoke: saved revealed-card history lost its undo barrier");
                InvokeTableChoice(Game.Choices().Single(c=>c.id=="trade:3"));
                if(!CanUndoStep) throw new Exception("Smoke: safe operation after a reveal cannot be undone");
                Undo();yield return null;ValidateEmbeddedActions();
                if(JsonUtility.ToJson(Game.State)!=afterReveal || CanUndoStep) throw new Exception("Smoke: personal undo did not stop at the revealed state");
                Undo();if(JsonUtility.ToJson(Game.State)!=afterReveal) throw new Exception("Smoke: repeated personal undo crossed the revealed card");
                ShowSettings();yield return new WaitForEndOfFrame();
                overlay.GetComponentsInChildren<Button>().Single(b=>b.name=="Button_撤销整个回合").onClick.Invoke();CloseOverlay();yield return null;
                if(JsonUtility.ToJson(Game.State)!=beforeReveal || Recording.frames.Count!=1)
                    throw new Exception("Smoke: explicit settings reset did not cancel the whole reveal turn");
                saved=JsonUtility.FromJson<Match>(revealedRecording);OpenReplay(saved);Seek(saved.frames.Count-1);Undo();UndoTurn();ShowSettings();yield return new WaitForEndOfFrame();
                if(overlay.GetComponentsInChildren<Button>().Single(b=>b.name=="Button_撤销整个回合").interactable ||
                    JsonUtility.ToJson(Game.State)!=afterReveal || saved.frames.Count!=revealFrames)
                    throw new Exception("Smoke: either undo mode remained active in replay");
                CloseOverlay();Debug.Log("WHITE_CASTLE_UNDO_LIMITS_OK: players="+count+"; personal step, handoff, card reveal, safe post-reveal step, settings whole-turn reset, persistence and replay");
                ResetTableLayout();
            }
        }
        PointerEventData TestFinger(int id,Vector2 position)
        {
            return new PointerEventData(EventSystem.current)
            {
                pointerId=id,position=position,eligibleForClick=true,
                pointerPressRaycast=new RaycastResult{module=root.GetComponent<GraphicRaycaster>()}
            };
        }
        IEnumerator Pinch(TabletopBoardGesture region,float scale,float angle,TabletopBoardGesture relay=null)
        {
            var firstTarget=relay==null?region:relay;
            var center=RectTransformUtility.WorldToScreenPoint(UiEventCamera,region.transform.position);
            var start=new Vector2(80,0);
            var first=TestFinger(100,center-start);
            var second=TestFinger(101,center+start);
            firstTarget.OnPointerDown(first);region.OnPointerDown(second);
            if(first.eligibleForClick || second.eligibleForClick)
                throw new Exception("Smoke: pinch must cancel clicks on both touches");
            var end=(Vector2)(Quaternion.Euler(0,0,angle)*start)*scale;
            first.position=center-end;second.position=center+end;
            yield return new WaitForEndOfFrame();
            firstTarget.OnPointerUp(first);region.OnPointerUp(second);
        }
        private static void ValidateLongPressTolerance()
        {
            // Route presses and moves through the real input module and a draggable board.
            // Advancing only the hold timer would miss UGUI's independent drag threshold.
            var system = EventSystem.current;
            var module = system.GetComponent<StandaloneInputModule>();
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var press = typeof(StandaloneInputModule).GetMethod("ProcessTouchPress", flags);
            var drag = module.GetType().GetMethod("ProcessDrag", flags);
            var advance = typeof(TabletopLongPress).GetMethod("Advance", flags);
            var root = new GameObject("HoldTest", typeof(RectTransform), typeof(Canvas));
            try
            {
                var canvas = root.GetComponent<Canvas>();
                var table = new GameObject("Table", typeof(RectTransform)).GetComponent<RectTransform>();
                table.SetParent(root.transform, false);
                table.sizeDelta = new Vector2(2000f, 1200f);
                var board = new GameObject("Board", typeof(RectTransform)).AddComponent<TabletopBoardGesture>();
                var rect = (RectTransform)board.transform;
                rect.SetParent(table, false);
                rect.sizeDelta = new Vector2(400f, 300f);
                board.Configure();
                var card = new GameObject("HoldTarget", typeof(RectTransform));
                card.transform.SetParent(rect, false);
                var hold = card.AddComponent<TabletopLongPress>();
                card.AddComponent<TabletopBoardGesture>().ConfigureRelay(board);
                int shown = 0, released = 0;
                hold.IsAvailable = true;
                hold.Configure(() => shown++, () => released++);

                PointerEventData Down(GameObject target, int id = 70)
                {
                    var p = new PointerEventData(system) { pointerId = id, position = new Vector2(500, 500),
                        pointerCurrentRaycast = new RaycastResult { gameObject = target } };
                    press.Invoke(module, new object[] { p, true, false });
                    return p;
                }
                void Up(PointerEventData p) => press.Invoke(module, new object[] { p, false, true });
                void Move(PointerEventData p, Vector2 delta)
                {
                    p.position += delta;
                    p.delta = delta;
                    drag.Invoke(module, new object[] { p });
                }
                void Wait(float seconds) => advance.Invoke(hold, new object[] { seconds });
                var normalThreshold = system.pixelDragThreshold;
                foreach (var scale in new[] { 1f, 0.5f })
                {
                    canvas.scaleFactor = scale;
                    var limit = 12f * scale;
                    var before = shown;
                    board.ResetLayout();
                    var point = Down(card);
                    Move(point, Vector2.right * limit);
                    if (point.dragging || rect.anchoredPosition != Vector2.zero)
                        throw new Exception($"UGUI moved the board at the inclusive hold limit of {limit} px.");
                    Wait(0.54f);
                    if (shown != before) throw new Exception("Short touch opened card details.");
                    Wait(0.55f);
                    if (shown != before + 1 || point.eligibleForClick) throw new Exception("Long-press duration or click consumption changed.");
                    Move(point, Vector2.left);
                    Wait(0.60f);
                    if (point.dragging || released != before || shown != before + 1)
                        throw new Exception("Minor movement closed or reopened card details.");
                    Up(point);
                    if (released != shown) throw new Exception("Long-press release failed.");

                    point = Down(card);
                    Move(point, Vector2.right * (limit + 1f));
                    if (!point.dragging || point.eligibleForClick || rect.anchoredPosition != Vector2.zero)
                        throw new Exception($"Crossing the hold limit at {limit + 1f} px must cancel the tap without moving the board.");
                    Move(point, Vector2.left * (limit + 1f));
                    Wait(0.55f);
                    Up(point);

                    point = Down(card);
                    Move(point, Vector2.one * (limit * 0.8f));
                    if (!point.dragging) throw new Exception("Diagonal movement did not use radial tolerance.");
                    Wait(0.55f);
                    Up(point);
                    point = Down(card);
                    var second = Down(board.gameObject, 71);
                    Wait(0.55f);
                    if (point.eligibleForClick || point.useDragThreshold || second.useDragThreshold)
                        throw new Exception("Second contact did not take over the board gesture.");
                    Up(second);
                    Up(point);

                    point = Down(card);
                    hold.OnPointerExit(point);
                    Wait(0.55f);
                    Up(point);
                    point = Down(card);
                    hold.SendMessage("OnApplicationFocus", false);
                    Wait(0.55f);
                    Up(point);
                    if (shown != before + 1 || released != shown) throw new Exception("A cancelled hold still opened card details.");

                    point = Down(card);
                    Wait(0.55f);
                    Move(point, Vector2.right * (limit + 1f));
                    if (!point.dragging || shown != before + 2 || released != shown)
                        throw new Exception("Dragging did not dismiss the open details.");
                    Up(point);

                    hold.IsAvailable = false;
                    point = Down(card);
                    Move(point, Vector2.right * (normalThreshold - 1));
                    if (point.dragging) throw new Exception("An inactive detail target dragged too early.");
                    Move(point, Vector2.right);
                    if (!point.dragging || system.pixelDragThreshold != normalThreshold)
                        throw new Exception("Non-inspectable controls lost their usual drag threshold.");
                    Up(point);
                    hold.IsAvailable = true;
                }
                Debug.Log("Long press passed through UGUI at 4K and half scale: 0.55s, 12 units, drag, exit, extra finger and focus.");
            }
            finally { UnityEngine.Object.Destroy(root); }
        }

        static void ValidateTouchContacts(MultiTouchManager manager)
        {
            var module = UnityEngine.EventSystems.EventSystem.current.GetComponent<UnityEngine.EventSystems.StandaloneInputModule>();
            // Hosts without a touchscreen still exercise the real input module with synthetic samples.
            if (!Input.touchSupported) Debug.Log("No touchscreen detected. Testing simulated contacts only.");
            if (manager == null || module.inputOverride != manager || (Input.touchSupported && !Input.multiTouchEnabled) || Input.simulateMouseWithTouches)
                throw new InvalidOperationException("The UI must receive ten direct touch contacts without mouse emulation.");
            var collect = typeof(MultiTouchManager).GetMethod("CollectFrame",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var sampled = typeof(MultiTouchManager).GetField("sampledFrame",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var touches = new Touch[11];
            Func<int, Touch> read = i => touches[i];
            void Frame(int count, int expected)
            {
                collect.Invoke(manager, new object[] { count, read });
                sampled.SetValue(manager, Time.frameCount);
                if (manager.ActiveCount != expected) throw new InvalidOperationException("Unexpected number of live fingers.");
            }
            for (int i = 0; i < 11; i++)
                touches[i] = new Touch { fingerId = 70 + i, phase = TouchPhase.Began, position = new Vector2(i * 40, 500) };
            Frame(11, 10);
            if (module.input.touchCount != 10 || module.input.GetTouch(9).fingerId != 79)
                throw new InvalidOperationException("An eleventh contact reached the UI.");
            for (int i = 0; i < 11; i++) touches[i].phase = TouchPhase.Moved;
            Array.Reverse(touches);
            Frame(11, 10);
            if (module.input.GetTouch(0).fingerId != 70 || module.input.GetTouch(9).fingerId != 79)
                throw new InvalidOperationException("The driver changed ownership by reordering fingers.");
            touches[1].phase = TouchPhase.Ended;
            Frame(11, 9);
            if (module.input.touchCount != 10 || module.input.GetTouch(9).phase != TouchPhase.Ended)
                throw new InvalidOperationException("The released contact was not delivered to the UI.");
            touches[1] = new Touch { fingerId = 100, phase = TouchPhase.Began };
            Frame(11, 10);
            if (module.input.GetTouch(9).fingerId != 100) throw new InvalidOperationException("An old contact claimed the new slot.");
            touches[1] = new Touch { fingerId = 101, phase = TouchPhase.Began };
            Frame(11, 10);
            if (module.input.touchCount != 11 || module.input.GetTouch(9).phase != TouchPhase.Canceled ||
                module.input.GetTouch(10).fingerId != 101)
                throw new InvalidOperationException("Same-frame cancellation and replacement lost an event.");
            Frame(0, 0);
            if (module.input.touchCount != 10 || module.input.GetTouch(0).phase != TouchPhase.Canceled)
                throw new InvalidOperationException("Missing fingers did not send cancellation.");
            for (int i = 0; i < 10; i++) touches[i].phase = TouchPhase.Began;
            Frame(10, 10);
            manager.SendMessage("OnApplicationFocus", false);
            if (manager.ActiveCount != 0) throw new InvalidOperationException("Focus loss kept touch contacts.");
            manager.SendMessage("OnApplicationFocus", true);
            Frame(0, 0);
            if (module.input.touchCount != 10 || module.input.GetTouch(9).phase != TouchPhase.Canceled)
                throw new InvalidOperationException("Losing focus left an active pointer.");
            Frame(0, 0);
            if (module.input.touchCount != 0) throw new InvalidOperationException("Cancellations were repeated.");
            Debug.Log("Ten-touch UI input, overflow, slot reuse, missing contacts and focus loss passed.");
        }

        IEnumerator SmokeRepeatedManagementUndo()
        {
            StartGame(3, 14617);
            string opening = JsonUtility.ToJson(Game.State);
            int first = Game.State.order[0];
            for (int i = 0; i < 3; i++)
            {
                if (Game.State.active != (first + 2 - i) % 3)
                    throw new Exception("Smoke: reverse draft order inconsistent with physical seats");
                for (int step = 0; Game.State.draftIndex == i && step < 50; step++)
                {
                    Choose(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
                    while (motion.IsBusy) yield return null;
                }
                if (Game.State.draftIndex != i + 1) throw new Exception("Smoke: draft did not advance");
            }
            if (Game.State.active != first || Game.State.phase != Phase.Playing)
                throw new Exception("Smoke: wrong first seat after draft");
            string afterDraft = JsonUtility.ToJson(Game.State);
            ShowSettings();
            yield return new WaitForEndOfFrame();
            var undo = overlay.GetComponentsInChildren<Button>().Single(b=>b.name=="Button_撤销整个回合");
            for (int remaining = 2; remaining >= 0; remaining--)
            {
                ValidateButtonRaycast(undo);
                undo.onClick.Invoke();
                yield return null;
                if (Game.State.draftIndex != remaining || undo.interactable != (remaining > 0))
                    throw new Exception("Smoke: overlapping or missing consecutive turn resets");
            }
            CloseOverlay();
            if (JsonUtility.ToJson(Game.State) != opening || Recording.frames.Count != 1)
                throw new Exception("Smoke: repeated undo changed the opening");
            for (int step = 0; Game.State.phase == Phase.Draft && step < 150; step++)
                Game.Apply(Game.Choices().First(c=>!c.id.StartsWith("trade:")).id);
            if (JsonUtility.ToJson(Game.State) != afterDraft)
                throw new Exception("Smoke: replaying the same draft changed the setup or dice");
            Debug.Log("WHITE_CASTLE_CONSECUTIVE_UNDO_OK");
        }

        IEnumerator SmokeBoardGestures(string output)
        {
            ValidateTouchContacts(EventSystem.current.GetComponent<MultiTouchManager>());
            ValidateLongPressTolerance();
            yield return SmokeBoardContact();
            var activePulse = seatPulses[Game.State.active];
            var pulseMaterial = activePulse.GetComponent<Graphic>().material;
            if (!activePulse.IsActive || !pulseMaterial.HasProperty("_GlowStrength"))
                throw new Exception("Smoke: the current seat must render the gold halo");
            activePulse.RenderPulse(0f);
            var brightColor = pulseMaterial.GetColor("_StrokeColor");
            if (brightColor.b < .89f || pulseMaterial.GetFloat("_GlowStrength") < .99f)
                throw new Exception("Smoke: missing bright white phase");
            activePulse.RenderPulse(.55f);
            if (pulseMaterial.GetColor("_StrokeColor").a > .21f || pulseMaterial.GetFloat("_GlowStrength") > .01f)
                throw new Exception("Smoke: the gold halo must dim at half of a 1.1 s cycle");
            var regions=gestures.Select(g=>(RectTransform)g.transform).ToArray();
            var positions=regions.Select(r=>r.anchoredPosition).ToArray();
            var angles=regions.Select(r=>r.localRotation).ToArray();
            var sizes=regions.Select(r=>r.localScale).ToArray();
            string state=JsonUtility.ToJson(Game.State);int frames=Recording.frames.Count;
            for(int i=0;i<regions.Length;i++)
            {
                float factor=.72f+i*.04f;
                float twist=i%2==0?12f:-12f;
                var relay=i==0?cardRects[0].GetComponent<TabletopBoardGesture>():null;
                yield return Pinch(gestures[i],factor,twist,relay);
                if(Vector3.Distance(regions[i].localScale,sizes[i]*factor)>.001f ||
                    Quaternion.Angle(regions[i].localRotation,angles[i]*Quaternion.Euler(0,0,twist))>.05f)
                    throw new Exception("Smoke: simultaneous rotation and pinch failed on "+regions[i].name);
                for(int j=i+1;j<regions.Length;j++)
                    if(regions[j].localScale!=sizes[j] || regions[j].localRotation!=angles[j])
                        throw new Exception("Smoke: a pinch transformed its neighbours");
            }
            if(regions.Where((r,i)=>r.anchoredPosition!=positions[i]).Any())
                throw new Exception("Smoke: rotation/pinch moved a region centre");
            ValidateTableGeometry();ValidateEmbeddedActions();
            CaptureValidation(Path.Combine(output,"table-4-transformed.png"));
            CloseOverlay();ValidateTableGeometry();
            if(Vector3.Distance(board.localScale,sizes[0]*.72f)>.001f)
                throw new Exception("Smoke: UI refresh lost the board scale");

            ShowSettings();
            if(overlay.GetComponentInChildren<Slider>()!=null || overlay.GetComponentsInChildren<Button>().Length!=6)
                throw new Exception("Smoke: settings still contain the global size control");
            overlay.GetComponentsInChildren<Button>().Single(b=>b.name=="Button_恢复桌面布局").onClick.Invoke();
            for(int i=0;i<regions.Length;i++)
                if(regions[i].localScale!=sizes[i] || regions[i].localRotation!=angles[i] || regions[i].anchoredPosition!=positions[i])
                    throw new Exception("Smoke: settings did not restore the default layout");

            var seat=seats[0];var seatGesture=gestures[1];
            var settings=table.Find("Button_设置").GetComponent<Button>();
            ValidateButtonRaycast(settings);
            seat.position+=table.TransformPoint(table.rect.min+new Vector2(8,8))-seat.TransformPoint(seat.rect.min);
            if(!seatGesture.IsPlacementValid()) throw new Exception("Smoke: the settings button prevents a board from covering it");
            Canvas.ForceUpdateCanvases();
            var covered=TestFinger(102,RectTransformUtility.WorldToScreenPoint(UiEventCamera,settings.transform.position));
            var hits=new List<RaycastResult>();EventSystem.current.RaycastAll(covered,hits);
            if(hits.Count==0 || !hits[0].gameObject.transform.IsChildOf(seat))
                throw new Exception("Smoke: the player board must receive pointer input over the settings button");
            seat.anchoredPosition=positions[1];

            yield return Pinch(seatGesture,3f,0f);
            if(seat.localScale.x<=sizes[1].x || seat.localScale.x>=sizes[1].x*1.25f || !seatGesture.IsPlacementValid())
                throw new Exception("Smoke: neighbouring boards did not limit enlargement");
            var safeSize=seat.localScale;
            seat.localScale*=1.002f;
            if(seatGesture.IsPlacementValid()) throw new Exception("Smoke: pinch stopped before the collision boundary");
            seat.localScale=safeSize;
            yield return Pinch(seatGesture,.1f,0f);
            if(Vector3.Distance(seat.localScale,sizes[1]*.15f)>.001f)
                throw new Exception("Smoke: pinching inward did not recover from the enlargement limit");

            seat.anchoredPosition=new Vector2(table.rect.xMin+seat.rect.width*seat.localScale.x*.5f+5f,0);
            yield return Pinch(seatGesture,3f,0f);
            if(seat.localScale.x>=sizes[1].x*.25f || !seatGesture.IsPlacementValid())
                throw new Exception("Smoke: screen edge did not stop enlargement");
            var center=RectTransformUtility.WorldToScreenPoint(UiEventCamera,seat.position);
            yield return PanBoard(seatGesture, center, new Vector2(20000,20000));
            if(!seatGesture.IsPlacementValid()) throw new Exception("Smoke: drag escaped bounds after pinching");
            ResetTableLayout();
            if(JsonUtility.ToJson(Game.State)!=state || Recording.frames.Count!=frames)
                throw new Exception("Smoke: board transformations changed gameplay or history");
            Debug.Log("WHITE_CASTLE_BOARD_GESTURES_OK: independent pinch, rotation, bounds, collision and settings reset");
        }
        IEnumerator PanBoard(TabletopBoardGesture gesture, Vector2 start, Vector2 delta, TabletopBoardGesture relay = null)
        {
            var target = relay == null ? gesture : relay;
            var a = TestFinger(102, start - Vector2.right * 24);
            var b = TestFinger(103, start + Vector2.right * 24);
            target.OnPointerDown(a);
            gesture.OnPointerDown(b);
            target.OnBeginDrag(a);
            gesture.OnBeginDrag(b);
            a.position += delta;
            b.position += delta;
            gesture.OnDrag(b);
            target.OnDrag(a);
            yield return new WaitForEndOfFrame();
            target.OnPointerUp(a);
            gesture.OnPointerUp(b);
            if (a.eligibleForClick || b.eligibleForClick)
                throw new Exception("Smoke: two-finger pan leaked a click");
        }

        IEnumerator SmokeBoardContact()
        {
            var area = Rect(table, "ContactTest", Vector2.zero, table.rect.size);
            var moving = Rect(area, "MovingBoard", Vector2.zero, new Vector2(200, 100));
            var obstacle = Rect(area, "Neighbor", new Vector2(205.75f, 0), new Vector2(200, 300));
            var gesture = moving.gameObject.AddComponent<TabletopBoardGesture>();
            gesture.Configure();
            gesture.SetBlockers(new[] { obstacle });

            IEnumerator Drag(Vector2 delta)
            {
                var start = RectTransformUtility.WorldToScreenPoint(UiEventCamera, moving.position);
                var end = RectTransformUtility.WorldToScreenPoint(UiEventCamera, moving.position + area.TransformVector(delta));
                return PanBoard(gesture, start, end - start);
            }

            var solo = TestFinger(102, RectTransformUtility.WorldToScreenPoint(UiEventCamera, moving.position));
            gesture.OnPointerDown(solo);
            var duplicate = TestFinger(solo.pointerId, solo.position + Vector2.right * 60);
            gesture.OnPointerDown(duplicate);
            if (!solo.eligibleForClick || duplicate.eligibleForClick)
                throw new Exception("Smoke: a repeated touch ID must not start a pair");
            gesture.OnPointerUp(duplicate);
            gesture.OnBeginDrag(solo);
            solo.position += Vector2.left * 80;
            gesture.OnDrag(solo);
            yield return new WaitForEndOfFrame();
            gesture.OnPointerUp(solo);
            if (moving.anchoredPosition != Vector2.zero || solo.eligibleForClick)
                throw new Exception("Smoke: a single swipe moved the board or retained its click");

            yield return Drag(new Vector2(-24, 0));
            if (Vector2.Distance(moving.anchoredPosition, new Vector2(-24, 0)) > .05f || !gesture.IsPlacementValid())
                throw new Exception("Smoke: a board inside the clearance margin must drag away at its current size");

            gesture.ResetLayout();
            moving.localRotation = obstacle.localRotation = Quaternion.Euler(0, 0, 30);
            Vector2 normal = obstacle.right;
            Vector2 tangent = obstacle.up;
            obstacle.anchoredPosition = normal * 206.1f;
            yield return Drag(normal * 80 + tangent * 40);
            if (Mathf.Abs(Vector2.Dot(moving.anchoredPosition, tangent) - 40) > .05f || !gesture.IsPlacementValid())
                throw new Exception("Smoke: a diagonal drag must slide along the neighboring board");

            gesture.ResetLayout();
            obstacle.localRotation = Quaternion.identity;
            obstacle.anchoredPosition = new Vector2(206.4f, 0);
            yield return Pinch(gesture, 1f, 18f);
            var angle = moving.localEulerAngles.z;
            if (angle < .1f || angle > 2f || !gesture.IsPlacementValid())
                throw new Exception("Smoke: rotation must use the small remaining gap");
            yield return Pinch(gesture, 1f, -angle);
            if (Mathf.Abs(Mathf.DeltaAngle(0, moving.localEulerAngles.z)) > .02f)
                throw new Exception("Smoke: rotation must reverse at contact");
            yield return Pinch(gesture, 1.5f, 0f);
            if (moving.localScale.x > 1.005f || !gesture.IsPlacementValid())
                throw new Exception("Smoke: growth must stop at the neighboring board");
            yield return Drag(new Vector2(-30, 0));
            yield return Pinch(gesture, 1.2f, 0f);
            if (moving.localScale.x < 1.19f || !gesture.IsPlacementValid())
                throw new Exception("Smoke: dragging away must make room to grow again");

            gesture.ResetLayout();
            var center = moving.position;
            var first = TestFinger(103, RectTransformUtility.WorldToScreenPoint(UiEventCamera, center - area.TransformVector(new Vector3(80,0))));
            var second = TestFinger(104, RectTransformUtility.WorldToScreenPoint(UiEventCamera, center + area.TransformVector(new Vector3(80,0))));
            gesture.OnPointerDown(first); gesture.OnPointerDown(second);
            gesture.OnInitializePotentialDrag(second);
            second.position = RectTransformUtility.WorldToScreenPoint(UiEventCamera, center + area.TransformVector(new Vector3(40,0)));
            yield return new WaitForEndOfFrame();
            gesture.OnPointerUp(first);
            if (Vector2.Distance(moving.anchoredPosition, new Vector2(-20,0)) > .05f || Mathf.Abs(moving.localScale.x - .75f) > .001f)
                throw new Exception("Smoke: pinch did not follow the midpoint and distance together");
            var stopped = moving.anchoredPosition;
            second.position = RectTransformUtility.WorldToScreenPoint(UiEventCamera, center + area.TransformVector(new Vector3(16,0)));
            gesture.OnDrag(second);
            yield return new WaitForEndOfFrame();
            if (moving.anchoredPosition != stopped || second.eligibleForClick || second.useDragThreshold)
                throw new Exception("Smoke: remaining contact moved the board or regained a click");
            var replacement = TestFinger(105, second.position - Vector2.right * 48);
            gesture.OnPointerDown(replacement);
            yield return new WaitForEndOfFrame();
            if (moving.anchoredPosition != stopped || Mathf.Abs(moving.localScale.x - .75f) > .001f)
                throw new Exception("Smoke: replacing a finger caused a jump");
            var shift = RectTransformUtility.WorldToScreenPoint(UiEventCamera, center + area.TransformVector(new Vector3(-24,0)))
                - RectTransformUtility.WorldToScreenPoint(UiEventCamera, center);
            second.position += shift;
            replacement.position += shift;
            yield return new WaitForEndOfFrame();
            gesture.OnPointerUp(second);
            gesture.OnPointerUp(replacement);
            if (Vector2.Distance(moving.anchoredPosition, stopped + new Vector2(-24,0)) > .05f || replacement.eligibleForClick)
                throw new Exception("Smoke: a new pair could not pan from its own midpoint");

            Destroy(area.gameObject);
            Debug.Log("WHITE_CASTLE_BOARD_CONTACT_OK");
        }

        IEnumerator SmokeCardAndControlEdges()
        {
            var backing = Box(root, "Edge test background", Vector2.zero, new Vector2(3840, 2160), Color.black);
            var size = new Vector2(170, 118);
            var rotation = Quaternion.Euler(0, 0, 2.5f);
            var card = Rect(backing, "Test card", new Vector2(-330, 0), size).gameObject.AddComponent<TabletopCardImage>();
            card.material = boardSurfaceMaterial;
            var white = Texture2D.whiteTexture;
            card.sprite = UnityEngine.Sprite.Create(white, new UnityEngine.Rect(0, 0, white.width, white.height), new Vector2(.5f, .5f));
            card.rectTransform.localRotation = rotation;

            var button = Button(backing, "", new Vector2(-110, 0), size, () => {}, color: Color.white);
            button.transform.localRotation = rotation;
            var action = Rect(backing, "Test action", new Vector2(110, 0), size);
            action.localRotation = rotation;
            Glow(action, true, workstation: true);
            var yard = Rect(backing, "Test arch", new Vector2(330, 0), size).gameObject.AddComponent<TabletopYardOutline>();
            yard.rectTransform.localRotation = rotation;
            yard.material = boardSurfaceMaterial;

            var viewport = Rect(backing, "Clipped menu viewport", new Vector2(0, -130), new Vector2(80, 30));
            viewport.gameObject.AddComponent<RectMask2D>();
            Button(viewport, "", Vector2.zero, new Vector2(160, 30), () => {}, color: Color.white);
            // Fix the pulse at a bright sample independent of startup frame timing.
            yield return null;
            var halo = action.Find("LegalGlow").GetComponent<Graphic>();
            halo.color = Color.white;
            action.Find("LegalFill").GetComponent<Graphic>().enabled = false;
            yield return new WaitForEndOfFrame();

            Canvas.ForceUpdateCanvases();
            validationCamera.Render();

            var previous = RenderTexture.active;
            var sample = new Texture2D(880, 250, TextureFormat.RGB24, false);
            RenderTexture.active = validationTarget;
            sample.ReadPixels(new UnityEngine.Rect(1480, 920, sample.width, sample.height), 0, 0, false);
            RenderTexture.active = previous;
            var colors = sample.GetPixels32();
            int clippedRow = 30 * sample.width;
            if (colors[clippedRow + 440].r < 240 || colors[clippedRow + 385].r > 10 || colors[clippedRow + 495].r > 10)
                throw new Exception("Smoke: the antialiased button ignored its scroll viewport");
            if (colors[160 * sample.width + 550].r > 10)
                throw new Exception("Smoke: the action outline filled its center");
            var blended = new int[4];
            for (int i = 70 * sample.width; i < colors.Length; i++)
            {
                int region = i % sample.width / 220;
                byte red = colors[i].r;
                if (red > 12 && red < 240) blended[region]++;
            }
            Destroy(sample);
            Destroy(card.sprite);
            backing.gameObject.SetActive(false);
            Destroy(backing.gameObject);
            string result = string.Join(", ", blended);
            if (blended.Any(count => count < 30))
                throw new Exception("Smoke: missing edge coverage on cards, buttons, action outlines or training tiles: " + result);
            Debug.Log("WHITE_CASTLE_CARD_AND_CONTROL_AA_OK: 4K, 2.5 degrees, blended pixels per element: " + result);
        }

        private static void CheckSoundSettings(TabletopAudio audio, Toggle toggle)
        {
            var sources = audio.GetComponents<AudioSource>();
            foreach (TableSound cue in Enum.GetValues(typeof(TableSound)))
                if (!sources.Any(s => s.clip != null && s.clip.name == cue.ToString() && !s.playOnAwake && !s.loop))
                    throw new Exception("Missing tabletop sound: " + cue);
            const string key = "Tabletop.SoundEnabled";
            bool saved = PlayerPrefs.HasKey(key);
            bool original = PlayerPrefs.GetInt(key, 1) != 0;
            if (toggle == null || toggle.isOn != original || !toggle.targetGraphic.raycastTarget)
                throw new Exception("Sound toggle does not match saved settings");
            try
            {
                toggle.isOn = true;
                audio.Click();
                toggle.isOn = false;
                foreach (TableSound cue in Enum.GetValues(typeof(TableSound))) audio.Play(cue);
                if (sources.Any(s => s.isPlaying) || PlayerPrefs.GetInt(key, 1) != 0)
                    throw new Exception("Muted sounds or preference failed");
                toggle.isOn = true;
                if (PlayerPrefs.GetInt(key, 0) != 1) throw new Exception("Sound did not turn back on");
            }
            finally
            {
                toggle.isOn = original;
                if (!saved) PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }
        }

        IEnumerator Smoke()
        {
            string output=ValidationPath();Directory.CreateDirectory(output);
            if (Environment.GetCommandLineArgs().Contains("-aiOnly")) { yield return SmokeAiSeats(); yield break; }
            if (Environment.GetCommandLineArgs().Contains("-boardGesturesOnly"))
            {
                while (!UnityEngine.Rendering.SplashScreen.isFinished) yield return null;
                for (var count = 2; count <= 4; count++)
                {
                    StartGame(count, 2026 + count);
                    while (Game.State.phase == Phase.Draft)
                        Game.Apply(Game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);
                    Refresh();
                    yield return new WaitForEndOfFrame();
                    ValidateTableGeometry();
                }
                yield return SmokeBoardGestures(output);
                Application.Quit(0);
                yield break;
            }
            if (Environment.GetCommandLineArgs().Contains("-roundDiceOnly"))
            {
                while (!UnityEngine.Rendering.SplashScreen.isFinished) yield return null;
                StartGame(2,728);
                while (Game.State.phase == Phase.Draft)
                    Game.Apply(Game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);
                var ready = Game.State.Copy();
                yield return null;
                SmokePreRolledSave(ready,output);
                yield return SmokeRoundAndOrder(ready);
                Application.Quit(0);
                yield break;
            }
            Debug.Log("WHITE_CASTLE_RENDER_SIZE: "+validationTarget.width+"x"+validationTarget.height+"; native render texture, no screenshot upscaling");
            while (!UnityEngine.Rendering.SplashScreen.isFinished) yield return null;
            StartGame(2, 728);
            ShowSettings();
            CheckSoundSettings(sounds, overlay.GetComponentInChildren<Toggle>());
            CloseOverlay();
            ShowHome();
            yield return SmokeCardAndControlEdges();
            yield return new WaitForSeconds(.8f);CaptureValidation(Path.Combine(output,"home.png"));
            yield return new WaitForSeconds(.3f);
            yield return SmokeReserveRows(output);
            yield return SmokeStartingLanterns(output);
            yield return SmokeBoardWorkstations(output);
            yield return SmokeDiceStacks(output);
            yield return SmokeWellDice(output);
            yield return SmokeBridgeDice(output);
            yield return SmokeActionRows(output);
            yield return SmokeCardActions(output);
            yield return SmokeOutsideActions(output);
            yield return SmokeUndoBoundaries(output);
            yield return SmokeRepeatedManagementUndo();
            bool topRewardsVerified=false;
            var inlineTradesVerified=new HashSet<string>();
            var resourceScreenshots=new HashSet<bool>();
            for(int count=2;count<=4;count++)
            {
                StartGame(count,2026+count);yield return new WaitForEndOfFrame();
                ValidateDraftPopup();ValidateNormalDice();
                string beforeToggle=JsonUtility.ToJson(Game.State);int toggleFrames=Recording.frames.Count;
                auxiliaryChoiceButtons["draft-toggle"].onClick.Invoke();
                if(draftPopup!=null || boardChoiceButtons.Keys.Any(k=>k.StartsWith("draft:"))) throw new Exception("Smoke: hiding starting cards left active card targets");
                auxiliaryChoiceButtons["draft-toggle"].onClick.Invoke();yield return new WaitForEndOfFrame();ValidateDraftPopup();
                if(beforeToggle!=JsonUtility.ToJson(Game.State) || toggleFrames!=Recording.frames.Count) throw new Exception("Smoke: popup visibility changed game state");
                if(count==4)
                {
                    yield return Pinch(seats[Game.State.active].GetComponent<TabletopBoardGesture>(),.75f,15f);
                    seats[Game.State.active].anchoredPosition+=new Vector2(20,10);ValidateDraftPopup();
                    ResetTableLayout();ValidateDraftPopup();
                }
                CaptureValidation(Path.Combine(output,"draft-"+count+".png"));yield return new WaitForSeconds(.2f);
                while(Game.State.phase==Phase.Draft)
                {
                    var c=Game.Choices().First(x=>!x.id.StartsWith("trade:"));
                    if(c.id.StartsWith("draft:")) {yield return new WaitForEndOfFrame();ValidateDraftPopup();}
                    bool top=Mathf.Abs(Mathf.DeltaAngle(0,seats[Game.State.active].localEulerAngles.z))>170;
                    ValidateEmbeddedActions();
                    if(c.id.StartsWith("resource:") && resourceScreenshots.Add(top))
                    {
                        yield return new WaitForEndOfFrame();
                        CaptureValidation(Path.Combine(output,"reward-resource-choices-"+(top?"top":"bottom")+".png"));
                    }
                    if(top && IsAuxiliaryChoice(c))
                    {
                        yield return new WaitForEndOfFrame();ValidateButtonRaycast(auxiliaryChoiceButtons[c.id]);
                        if(!topRewardsVerified) {CaptureValidation(Path.Combine(output,"draft-top-rewards.png"));yield return null;}
                        topRewardsVerified=true;
                    }
                    else if(top && c.id.StartsWith("draft:")) {CaptureValidation(Path.Combine(output,"draft-top.png"));yield return null;}
                    if(c.id=="confirm")
                    {
                        int waitingPlayer=Game.State.active,waitingFrames=Recording.frames.Count;
                        yield return new WaitForSeconds(.15f);
                        if(Game.State.active!=waitingPlayer || Recording.frames.Count!=waitingFrames)
                            throw new Exception("Smoke: initial selection advanced without confirmation");
                        if(Game.Choices().Any(x=>x.id.StartsWith("trade:")))
                        {
                            freeActionsShown=false;Refresh();
                            string beforeExpand=JsonUtility.ToJson(Game.State);int expandFrames=Recording.frames.Count;
                            var fixedPosition=((RectTransform)auxiliaryChoiceButtons["free-toggle"].transform).anchoredPosition;
                            yield return new WaitForEndOfFrame();ValidateButtonRaycast(auxiliaryChoiceButtons["free-toggle"]);
                            auxiliaryChoiceButtons["free-toggle"].onClick.Invoke();yield return new WaitForEndOfFrame();
                            ValidateEmbeddedActions();
                            foreach(var legal in Game.Choices().Where(x=>x.id.StartsWith("trade:"))) ValidateButtonRaycast(auxiliaryChoiceButtons[legal.id]);
                            if(JsonUtility.ToJson(Game.State)!=beforeExpand || Recording.frames.Count!=expandFrames ||
                                ((RectTransform)auxiliaryChoiceButtons["free-toggle"].transform).anchoredPosition!=fixedPosition)
                                throw new Exception("Smoke: expanding free actions moved the toggle or changed the match");
                            CaptureValidation(Path.Combine(output,"free-actions-expanded-"+(top?"top":"bottom")+".png"));
                            auxiliaryChoiceButtons["free-toggle"].onClick.Invoke();yield return new WaitForEndOfFrame();ValidateEmbeddedActions();
                            if(auxiliaryChoiceButtons.Keys.Any(k=>k.StartsWith("trade:"))) throw new Exception("Smoke: collapsing free actions left exchanges visible");
                            auxiliaryChoiceButtons["free-toggle"].onClick.Invoke();yield return new WaitForEndOfFrame();
                        }
                        foreach(var trade in Game.Choices().Where(x=>x.id.StartsWith("trade:")).ToArray())
                        {
                            if(inlineTradesVerified.Contains(trade.id)) continue;
                            if(!freeActionsShown) auxiliaryChoiceButtons["free-toggle"].onClick.Invoke();
                            yield return new WaitForEndOfFrame();
                            var button=auxiliaryChoiceButtons[trade.id];ValidateButtonRaycast(button);
                            if(!button.transform.IsChildOf(actions) || overlay.childCount!=0)
                                throw new Exception("Smoke: exchange requires a popup instead of a personal-bar button");
                            string beforeTrade=JsonUtility.ToJson(Game.State);int oldFrames=Recording.frames.Count;
                            int resource=int.Parse(trade.id.Split(':')[1]),beforeSeal=Game.Current.Get(Resource.Seal),beforeResource=Game.Current.resources[resource];
                            InvokeTableChoice(trade);
                            if(overlay.childCount!=0 || Game.State.active!=waitingPlayer || Game.Current.resources[resource]!=beforeResource+1 ||
                                Game.Current.Get(Resource.Seal)!=beforeSeal-(resource==3?1:2) || Recording.frames.Count!=oldFrames+1 || !Game.Choices().Any(x=>x.id=="confirm"))
                                throw new Exception("Smoke: inline exchange changed the turn or failed to apply");
                            while(motion.IsBusy) yield return null;
                            ValidateEmbeddedActions();
                            actions.GetComponentsInChildren<Button>().First(b=>b.name=="Button_撤销").onClick.Invoke();
                            ValidateEmbeddedActions();
                            if(JsonUtility.ToJson(Game.State)!=beforeTrade || Recording.frames.Count!=oldFrames)
                                throw new Exception("Smoke: inline exchange undo failed");
                            inlineTradesVerified.Add(trade.id);
                        }
                        if(top)
                        {
                            yield return new WaitForEndOfFrame();ValidateButtonRaycast(actions.GetComponentsInChildren<Button>().First(b=>b.name=="Button_确定"));
                            CaptureValidation(Path.Combine(output,"inline-exchanges-top.png"));yield return null;
                        }
                    }
                    int previousPlayer=Game.State.active;
                    InvokeTableChoice(c);
                    if(c.id!="confirm" && Game.State.active!=previousPlayer) throw new Exception("Smoke: starting rewards advanced the player without confirmation");
                    while(motion.IsBusy) yield return null;
                }
                if(gestures.Any(g=>!g.IsPlacementValid())) throw new Exception("Smoke: default blocks overlap");
                Refresh();ValidateTableGeometry();ValidateEmbeddedActions();yield return new WaitForSeconds(.3f);ValidateNormalDice();CaptureValidation(Path.Combine(output,"table-"+count+".png"));yield return new WaitForSeconds(.2f);
            }
            if(!topRewardsVerified) throw new Exception("Smoke: top-player draft rewards were not exercised");
            if(inlineTradesVerified.Count!=4) throw new Exception("Smoke: not all four inline exchange types were exercised");
            yield return SmokeBoardGestures(output);
            // Exercise placement and undo while the public board is transformed.
            yield return Pinch(gestures[0],.75f,12f);ValidateTableGeometry();
            var placement=Game.Choices().First(x=>x.id.StartsWith("place:"));var parts=placement.id.Split(':');
            var beforeDieSelection=JsonUtility.ToJson(Game.State);int dieSelectionFrames=Recording.frames.Count;
            dieRects[int.Parse(parts[1])].GetComponent<Button>().onClick.Invoke();
            if(selectedDie!=int.Parse(parts[1])) throw new Exception("Smoke: die UI selection failed");
            ValidateBoardTargets();yield return new WaitForEndOfFrame();
            CaptureValidation(Path.Combine(output,"workstation-die-placement.png"));
            dieRects[int.Parse(parts[1])].GetComponent<Button>().onClick.Invoke();
            if(selectedDie!=-1 || JsonUtility.ToJson(Game.State)!=beforeDieSelection || Recording.frames.Count!=dieSelectionFrames)
                throw new Exception("Smoke: tapping the die again must cancel selection without changing history");
            ValidateBoardTargets();dieRects[int.Parse(parts[1])].GetComponent<Button>().onClick.Invoke();
            spaceRects[int.Parse(parts[2])].GetComponent<Button>().onClick.Invoke();
            if(!Game.State.placed) throw new Exception("Smoke: board placement button failed");
            while(motion.IsBusy) yield return null;
            actions.GetComponentsInChildren<Button>().First(b=>b.name=="Button_撤销").onClick.Invoke();
            if(Game.State.placed) throw new Exception("Smoke: undo failed");
            Choose(placement.id);
            while(motion.IsBusy) yield return null;
            ResetTableLayout();
            var random=new System.Random(2026);
            for(int step=0;Game.State.phase!=Phase.Finished && step<1800;step++)
            {
                var choices=Game.Choices().Where(x=>!x.id.StartsWith("trade:")).ToArray();
                var next=choices.FirstOrDefault(x=>x.id=="confirm")??choices[random.Next(choices.Length)];
                Refresh();ValidateEmbeddedActions();int previousFrames=Recording.frames.Count,previousPlayer=Game.State.active;
                InvokeTableChoice(next);
                if(Recording.frames.Count!=previousFrames+1) throw new Exception("Smoke: table control failed to execute "+next.id);
                if(next.id!="confirm" && Game.State.active!=previousPlayer) throw new Exception("Smoke: action advanced the player before confirmation");
                while(motion.IsBusy) yield return null;
                if(History.Error!=null) throw new Exception("Smoke: confirmation failed to save: "+History.Error);
                ValidateEmbeddedActions();
                if(step%20==0) {Refresh();yield return null;}
            }
            if(Game.State.phase!=Phase.Finished) throw new Exception("Smoke: match did not finish");
            Refresh();History.Check(Recording);History.Save(Recording,false);ShowScores();yield return new WaitForSeconds(.4f);
            yield return SmokeScoreMinimization();
            CaptureValidation(Path.Combine(output,"scores.png"));yield return new WaitForSeconds(.3f);
            // Simulate interruption between the two renames; history must discover the valid backup.
            var historyPath=Path.Combine(History.DirectoryPath,Recording.id+".json");
            File.Copy(historyPath,historyPath+".bak",true);File.Delete(historyPath);
            var saved=History.All().First(x=>x.id==Recording.id);
            if(saved.frames.Count!=Recording.frames.Count) throw new Exception("Smoke: backup-only history lost frames");
            File.Move(historyPath+".bak",historyPath);
            yield return SmokeReplayControls(saved);
            ValidateEmbeddedActions();ValidateTableGeometry();
            int frames=saved.frames.Count;Choose("confirm");Undo();
            if(saved.frames.Count!=frames) throw new Exception("Smoke: replay mutated history");
            yield return new WaitForSeconds(.3f);CaptureValidation(Path.Combine(output,"replay.png"));
            yield return new WaitForEndOfFrame();yield return null;
            Seek(saved.frames.Count-1);Seek(0);yield return new WaitForSeconds(.4f);
            Debug.Log("WHITE_CASTLE_SMOKE_OK: 2/3/4 seats, pointer gestures, collision, UI placement, nine turns, undo, JSON persistence, scoring, replay read-only.");
            File.WriteAllText(Path.Combine(output,"smoke-result.txt"),"WHITE_CASTLE_SMOKE_OK\n"+saved.frames.Count+" replay frames\n");
            Application.Quit(0);
        }
    }
}

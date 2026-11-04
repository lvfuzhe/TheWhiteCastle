using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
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
            var s=Game.State;
            string phase=s.phase==Phase.Draft?"起始组合 · 逆序挑选":s.phase==Phase.RoundEnd?"轮末 · 园丁收益":s.phase==Phase.Finished?"对局结束":"第 "+s.round+" / 3 轮 · 第 "+(s.turn/s.players.Length+1)+" / 3 手";
            Label(actions,(IsReplay?"历史回放  |  ":"")+phase,new Vector2(0,259),new Vector2(530,44),24,accent);
            string prompt=s.phase==Phase.Finished?"九次行动已完成":s.tasks.Count>0?Catalog.Describe(s.tasks[0]):s.phase==Phase.Draft?"选择一组资源卡和行动卡":s.placed?"可兑换大名印，然后确认本回合":selectedDie<0?"选择桥梁两端的一颗骰子":"选择落骰位置（亮框可直接点击）";
            Label(actions,s.players[s.active].name+" · "+prompt,new Vector2(0,206),new Vector2(525,60),21);
            if(IsReplay) {RefreshReplayPanel();return;}
            if(s.phase==Phase.Finished)
            {
                Button(actions,"查看终局计分",new Vector2(0,90),new Vector2(430,68),ShowScores);
                Button(actions,"保存并返回主页",new Vector2(0,-10),new Vector2(430,60),()=>{SaveProgress();ShowHome();});return;
            }
            var visible=choices.Where(x=>!x.id.StartsWith("trade:")).ToList();
            bool pickDie=s.phase==Phase.Playing && !s.placed && s.tasks.Count==0;
            if(pickDie)
            {
                if(selectedDie<0)
                    visible=visible.Where(x=>x.id.StartsWith("place:")).GroupBy(x=>x.id.Split(':')[1]).Select(group=>
                    {
                        var die=s.bridge.First(d=>d.id==int.Parse(group.Key));
                        return new Choice("select:"+die.id,Catalog.ColorNames[die.color]+"色 · "+die.value+" 点"+(Game.IsLow(die)?" · 附带灯笼收益":""),group.First().asset);
                    }).ToList();
                else visible=visible.Where(x=>x.id.StartsWith("place:"+selectedDie+":")).ToList();
            }
            float rowHeight=s.phase==Phase.Draft?150:86;
            var list=Scroll(actions,new Vector2(0,-18),new Vector2(530,376),visible.Count*rowHeight+8);
            for(int i=0;i<visible.Count;i++)
            {
                var choice=visible[i];float y=-rowHeight*(i+.5f)-3;
                var button=Button(list,"",new Vector2(0,y),new Vector2(512,rowHeight-8),()=>
                {
                    if(choice.id.StartsWith("select:")){selectedDie=int.Parse(choice.id.Split(':')[1]);Refresh();}else Choose(choice.id);
                });
                Top((RectTransform)button.transform,y);
                if(choice.asset!=null)
                {
                    Image(button.transform,"ChoiceArt",choice.asset,new Vector2(-205,0),new Vector2(78,rowHeight-16));
                    float textX=38;float textWidth=390;
                    if(s.phase==Phase.Draft)
                    {
                        int index=int.Parse(choice.id.Split(':')[1]);
                        Image(button.transform,"StartingAction",Catalog.Cards[s.draftActions[index]].Asset,new Vector2(-119,0),new Vector2(78,rowHeight-16));
                        textX=81;textWidth=290;
                    }
                    Label(button.transform,choice.label,new Vector2(textX,0),new Vector2(textWidth,rowHeight-18),19,null,TextAnchor.MiddleLeft);
                }
                else Label(button.transform,choice.label,Vector2.zero,new Vector2(485,rowHeight-20),20);
            }
            if(pickDie && selectedDie>=0) Button(actions,"重新选骰",new Vector2(-165,-236),new Vector2(175,42),()=>{selectedDie=-1;Refresh();});
            Button(actions,"兑换大名印",new Vector2(pickDie && selectedDie>=0?105:0,-236),new Vector2(260,42),ShowTrades,choices.Any(x=>x.id.StartsWith("trade:")));
            if(!string.IsNullOrEmpty(notice) || !string.IsNullOrEmpty(History.Error))
                Label(actions,string.IsNullOrEmpty(notice)?History.Error:notice,new Vector2(0,-275),new Vector2(530,35),16,accent);
        }
        RectTransform Modal(string title,Vector2? size=null)
        {
            Clear(overlay);Clear(inspectLayer);
            Box(overlay,"InputBlocker",Vector2.zero,new Vector2(1920,1080),new Color(0,0,0,.72f));
            var dimensions=size??new Vector2(1180,860);
            var modal=Box(overlay,title,Vector2.zero,dimensions,panel);
            Label(modal,title,new Vector2(0,dimensions.y*.5f-58),new Vector2(dimensions.x-160,65),32,accent);
            Button(modal,"关闭",new Vector2(dimensions.x*.5f-70,dimensions.y*.5f-50),new Vector2(100,44),CloseOverlay);
            foreach(var g in gestures) g.SetInputSuspended(true);
            foreach(var pulse in seatPulses) pulse.SetActive(false);
            return modal;
        }
        void CloseOverlay()
        {
            SaveSizeSettings();
            Clear(overlay);foreach(var g in gestures) g.SetInputSuspended(IsReplay);
            if(Game!=null && table.gameObject.activeSelf) Refresh();
        }
        void ShowTrades()
        {
            if(IsReplay) return;var box=Modal("自由兑换 · 大名印",new Vector2(720,570));
            var trades=Game.Choices().Where(x=>x.id.StartsWith("trade:")).ToArray();
            for(int i=0;i<trades.Length;i++)
            {
                var trade=trades[i];Button(box,trade.label,new Vector2(0,135-i*78),new Vector2(570,62),()=>{CloseOverlay();Choose(trade.id);if(Game.Choices().Any(x=>x.id.StartsWith("trade:")))ShowTrades();});
            }
        }
        void ShowSettings()
        {
            if(!table.gameObject.activeSelf) return;
            var box=Modal(IsReplay?"回放设置":"游戏设置",new Vector2(660,650));
            Button(box,"返回游戏",new Vector2(0,165),new Vector2(460,62),CloseOverlay);
            Button(box,"撤回上一步",new Vector2(0,80),new Vector2(460,62),()=>{CloseOverlay();Undo();},!IsReplay && Recording!=null && Recording.frames.Count>1);
            Button(box,"恢复桌面布局",new Vector2(0,-5),new Vector2(460,62),()=>{ResetTableLayout();CloseOverlay();});
            Button(box,"尺寸缩放",new Vector2(0,-85),new Vector2(460,62),ShowSizeScaling);
            Button(box,"返回主页",new Vector2(0,-165),new Vector2(460,62),()=>{SaveProgress();ShowHome();});
            Button(box,"保存并退出",new Vector2(0,-245),new Vector2(460,62),()=>{SaveProgress();Application.Quit();});
        }
        void ShowRules()
        {
            var box=Modal("姬路城 · 基础版速览");
            var text="每局三轮，每轮每人三次落骰。每轮结束按影响力重排顺序。\n\n"+
                "① 选桥梁最左或最右的骰子。左端另触发灯笼收益。\n② 按骰子与位置（叠放时上颗骰子）的点差支付 / 获得钱币。水井始终为 1 点。\n③ 结算落骰行动及其连锁收益，再按个人版图的确认。\n\n"+
                "园丁：支付粮食，放到没有本家园丁的花园。前两轮轮末，对应桥仍有骰子则再次获得收益。\n家臣：可各做一次觐见和晋升，顺序自选。2 钱币进门；2 / 5 珍珠晋升 1 / 2 层。入一、二层换取行动牌，旧牌背面加入灯笼。\n武士：支付 1 / 3 / 5 铁进入训练场，结算板块收益；5 铁场的终局乘数翻倍。\n\n"+
                "大名印：随时用 1 印换 1 钱币，2 印换 1 粮食 / 铁 / 珍珠。资源上限 7，印上限 5。\n影响力：越过三个季节关口可选择支付 1 / 2 / 3 印，也可放弃余下步数。\n\n"+
                "终局：游戏中得分 + 剩余资源 + 影响力 + 家臣 + 园丁 + 武士。城门 / 一层 / 二层 / 大名家臣分别 1 / 3 / 6 / 10 分。武士乘以城内家臣数（城门不算）。同分按最终行动顺序。\n\n"+
                "操作：长按卡牌放大；拖动背景或按钮移动区块；双指旋转玩家版图。撤销逐步恢复局面；历史回放只读。Matcha / Promo / 单人模式尚未启用。";
            var content=Scroll(box,new Vector2(0,-35),new Vector2(1070,650),1080);
            var description=Label(content,text,new Vector2(0,-540),new Vector2(1010,1060),23,null,TextAnchor.UpperLeft);Top(description.rectTransform,-540);
        }
        void ShowScores()
        {
            var box=Modal("终局计分 · "+Game.State.players[Game.Scores()[0].player].name+" 获胜");
            var headers=new[]{"家族","局中分","余资","影响力","家臣","园丁","武士","总分"};
            for(int i=0;i<headers.Length;i++) Label(box,headers[i],new Vector2(-475+i*137,240),new Vector2(i==0?150:120,50),23,accent);
            var scores=Game.Scores();
            for(int row=0;row<scores.Length;row++)
            {
                var score=scores[row];var cells=new[]{Game.State.players[score.player].name,""+score.earned,""+score.resources,""+score.influence,""+score.castle,""+score.garden,""+score.warrior,""+score.total};
                Box(box,"ScoreRow",new Vector2(0,150-row*94),new Vector2(1120,78),new Color(.13f,.23f,.24f));
                for(int col=0;col<cells.Length;col++) Label(box,cells[col],new Vector2(-475+col*137,150-row*94),new Vector2(col==0?150:120,70),col==7?32:23,clanColors[score.player]);
            }
            Label(box,"同分时按第三轮结算后的行动顺序排名。",new Vector2(0,-245),new Vector2(1000,50),20,muted);
            Button(box,"返回桌面",new Vector2(-310,-340),new Vector2(260,60),CloseOverlay);
            Button(box,"回放本局",new Vector2(0,-340),new Vector2(260,60),()=>OpenReplay(IsReplay?replay:Recording));
            Button(box,"返回主页",new Vector2(310,-340),new Vector2(260,60),()=>{SaveProgress();ShowHome();});
            if(!IsReplay && !finishedSaved) {finishedSaved=History.Save(Recording,false);SaveProgress();}
            if(History.Error!=null) Label(box,History.Error,new Vector2(0,-400),new Vector2(1100,40),18,accent);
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
            Game=new Rules(match.frames[0].state);selectedDie=-1;BuildTable();Refresh();
        }
        public void Seek(int index)
        {
            if(!IsReplay) return;motion.DiscardImmediately();ReplayIndex=Mathf.Clamp(index,0,replay.frames.Count-1);
            Game=new Rules(replay.frames[ReplayIndex].state);Refresh();
        }
        void RefreshReplayPanel()
        {
            Label(actions,(ReplayIndex+1)+" / "+replay.frames.Count+" 步\n"+replay.frames[ReplayIndex].label,new Vector2(0,95),new Vector2(510,150),24);
            Button(actions,"上一步",new Vector2(-175,-40),new Vector2(150,58),()=>Seek(ReplayIndex-1),ReplayIndex>0);
            Button(actions,replayPlaying?"暂停":"播放",new Vector2(0,-40),new Vector2(150,58),()=>{replayPlaying=!replayPlaying;replayAt=Time.unscaledTime+.9f;Refresh();});
            Button(actions,"下一步",new Vector2(175,-40),new Vector2(150,58),()=>Seek(ReplayIndex+1),ReplayIndex<replay.frames.Count-1);
            var sliderRect=Box(actions,"ReplaySeek",new Vector2(0,-125),new Vector2(470,24),new Color(.25f,.35f,.34f));
            var handle=Box(sliderRect,"Handle",Vector2.zero,new Vector2(26,42),accent);
            var slider=sliderRect.gameObject.AddComponent<Slider>();slider.handleRect=handle;slider.targetGraphic=handle.GetComponent<Graphic>();
            slider.minValue=0;slider.maxValue=replay.frames.Count-1;slider.wholeNumbers=true;slider.SetValueWithoutNotify(ReplayIndex);
            slider.onValueChanged.AddListener(x=>Seek((int)x));
            Button(actions,"查看终局",new Vector2(-135,-220),new Vector2(240,52),()=>{Seek(replay.frames.Count-1);ShowScores();});
            Button(actions,"退出回放",new Vector2(135,-220),new Vector2(240,52),()=>{ShowHome();ShowHistory();});
        }

        static void CaptureValidation(string path)
        { ScreenCapture.CaptureScreenshot(path,Mathf.Max(1,Mathf.RoundToInt(3840f/Screen.width))); }
        IEnumerator Smoke()
        {
            string output=ValidationPath();Directory.CreateDirectory(output);
            yield return new WaitForSeconds(.8f);CaptureValidation(Path.Combine(output,"home.png"));
            yield return new WaitForSeconds(.3f);
            for(int count=2;count<=4;count++)
            {
                StartGame(count,2026+count);yield return null;
                CaptureValidation(Path.Combine(output,"draft-"+count+".png"));yield return new WaitForSeconds(.2f);
                while(Game.State.phase==Phase.Draft)
                { var c=Game.Choices().First(x=>!x.id.StartsWith("trade:"));Game.Apply(c.id);History.Append(Recording,Game.State,Game.State.last); }
                if(gestures.Any(g=>!g.IsPlacementValid())) throw new Exception("Smoke: default blocks overlap");
                Refresh();ValidatePhysicalGeometry();yield return new WaitForSeconds(.3f);CaptureValidation(Path.Combine(output,"table-"+count+".png"));yield return new WaitForSeconds(.2f);
            }
            string beforeScaling=JsonUtility.ToJson(Game.State);int beforeFrames=Recording.frames.Count;
            var positions=sizeRegions.Select(r=>r.anchoredPosition).ToArray();
            var rotations=sizeRegions.Select(r=>r.localRotation).ToArray();
            ShowSizeScaling();
            if(overlay.GetComponentsInChildren<Slider>().Length!=1 || overlay.GetComponentsInChildren<InputField>().Length!=0 ||
                overlay.GetComponentsInChildren<Button>().Length!=2)
                throw new Exception("Smoke: size panel must contain only a slider, reset and close");
            var sizeSlider=overlay.GetComponentInChildren<Slider>();sizeSlider.value=.75f;
            if(Mathf.Abs(sizeScale-.75f)>.00001f) throw new Exception("Smoke: size slider failed to apply live");
            for(int i=0;i<sizeRegions.Count;i++)
                if(sizeRegions[i].anchoredPosition!=positions[i] || sizeRegions[i].localRotation!=rotations[i])
                    throw new Exception("Smoke: resizing moved or rotated a region");
            ValidatePhysicalGeometry();
            yield return new WaitForSeconds(.3f);CaptureValidation(Path.Combine(output,"size-scaling.png"));yield return new WaitForSeconds(.2f);
            CloseOverlay();
            var savedSize=JsonUtility.FromJson<WhiteCastleSizeSettings>(File.ReadAllText(SizeSettingsPath()));
            if(savedSize.scale!=.75f) throw new Exception("Smoke: size settings did not persist");
            yield return new WaitForSeconds(.3f);CaptureValidation(Path.Combine(output,"table-4-scaled.png"));yield return new WaitForSeconds(.2f);
            ShowSizeScaling();sizeSlider=overlay.GetComponentInChildren<Slider>();
            float defaultMaximum=sizeSlider.maxValue;sizeSlider.value=defaultMaximum;
            ApplySizeScale(defaultMaximum+.1f);ValidatePhysicalGeometry();
            if(sizeScale<=1 || Mathf.Abs(sizeScale-defaultMaximum)>.00001f || CanPlaceSizeScale(defaultMaximum+.001f))
                throw new Exception("Smoke: enlargement must stop at the actual collision, not 100% or an arbitrary cap");
            ApplySizeScale(.75f);actions.anchoredPosition+=new Vector2(-80,0);
            if(!CanPlaceSizeScale(sizeScale) || MaximumSizeScale()>=defaultMaximum-.01f)
                throw new Exception("Smoke: moving regions closer did not reduce the collision limit");
            CloseOverlay();ShowSizeScaling();
            if(overlay.GetComponentInChildren<Slider>().maxValue>=defaultMaximum-.01f)
                throw new Exception("Smoke: reopening did not recalculate the slider limit");
            actions.anchoredPosition=positions[1]+new Vector2(80,0);
            if(MaximumSizeScale()<=defaultMaximum+.005f)
                throw new Exception("Smoke: moving regions apart did not increase the collision limit");
            actions.anchoredPosition=positions[1]+new Vector2(-80,0);
            overlay.GetComponentsInChildren<Button>().First(b=>b.name=="Button_恢复默认尺寸").onClick.Invoke();
            if(Mathf.Abs(sizeScale-1)>.00001f || actions.anchoredPosition!=positions[1])
                throw new Exception("Smoke: restoring default size must resolve collisions");
            ApplySizeScale(.6f);seats[0].localRotation=Quaternion.Euler(0,0,30);
            if(!CanPlaceSizeScale(sizeScale) || MaximumSizeScale()>=defaultMaximum-.01f)
                throw new Exception("Smoke: rotated regions did not constrain the collision limit");
            RestoreDefaultSize();ApplySizeScale(.75f);
            actions.anchoredPosition=new Vector2(table.rect.xMax-actions.rect.width*defaultRegionScales[1].x*.75f/2-5,0);
            float edgeMaximum=MaximumSizeScale();ApplySizeScale(10);
            if(edgeMaximum>=.8f || !CanPlaceSizeScale(sizeScale) || CanPlaceSizeScale(edgeMaximum+.001f))
                throw new Exception("Smoke: screen edge did not stop enlargement");
            RestoreDefaultSize();CloseOverlay();ValidatePhysicalGeometry();
            if(JsonUtility.ToJson(Game.State)!=beforeScaling || Recording.frames.Count!=beforeFrames)
                throw new Exception("Smoke: size scaling changed gameplay or history");
            // Synthetic pointer events exercise the actual gesture component without a physical touch table.
            var gesture=seats[0].GetComponent<TabletopBoardGesture>();float angle=seats[0].localEulerAngles.z;
            var center=RectTransformUtility.WorldToScreenPoint(null,seats[0].position);
            var finger1=new PointerEventData(EventSystem.current){pointerId=100,position=center-new Vector2(40,0),eligibleForClick=true};
            var finger2=new PointerEventData(EventSystem.current){pointerId=101,position=center+new Vector2(40,0),eligibleForClick=true};
            gesture.OnPointerDown(finger1);gesture.OnPointerDown(finger2);gesture.OnPointerUp(finger1);gesture.OnPointerUp(finger2);
            if(Mathf.Abs(Mathf.DeltaAngle(angle,seats[0].localEulerAngles.z))<170) throw new Exception("Smoke: two-finger tap failed");
            gesture.ResetLayout();finger1.position=center;gesture.OnPointerDown(finger1);gesture.OnBeginDrag(finger1);
            finger1.position=center+new Vector2(20000,20000);gesture.OnDrag(finger1);gesture.OnEndDrag(finger1);
            if(!gesture.IsPlacementValid()) throw new Exception("Smoke: drag collision escaped bounds");gesture.ResetLayout();
            // Exercise the real UI command boundary, including animation, undo and confirmation.
            ApplySizeScale(.75f);ValidatePhysicalGeometry();
            var placement=Game.Choices().First(x=>x.id.StartsWith("place:"));var parts=placement.id.Split(':');
            dieRects[int.Parse(parts[1])].GetComponent<Button>().onClick.Invoke();
            if(selectedDie!=int.Parse(parts[1])) throw new Exception("Smoke: die UI selection failed");
            spaceRects[int.Parse(parts[2])].GetComponent<Button>().onClick.Invoke();
            if(!Game.State.placed) throw new Exception("Smoke: board placement button failed");
            yield return new WaitForSeconds(.7f);Undo();
            if(Game.State.placed) throw new Exception("Smoke: undo failed");
            Choose(placement.id);yield return new WaitForSeconds(.7f);
            RestoreDefaultSize();
            var random=new System.Random(2026);
            for(int step=0;Game.State.phase!=Phase.Finished && step<1800;step++)
            {
                var choices=Game.Choices().Where(x=>!x.id.StartsWith("trade:")).ToArray();
                var next=choices.FirstOrDefault(x=>x.id=="confirm")??choices[random.Next(choices.Length)];
                Game.Apply(next.id);History.Append(Recording,Game.State,Game.State.last);
                if(step%20==0) {Refresh();yield return null;}
            }
            if(Game.State.phase!=Phase.Finished) throw new Exception("Smoke: match did not finish");
            Refresh();History.Check(Recording);History.Save(Recording,false);ShowScores();yield return new WaitForSeconds(.4f);
            CaptureValidation(Path.Combine(output,"scores.png"));yield return new WaitForSeconds(.3f);
            var saved=History.All().First(x=>x.id==Recording.id);OpenReplay(saved);Seek(saved.frames.Count/2);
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

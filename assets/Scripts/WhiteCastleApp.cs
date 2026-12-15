using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp : MonoBehaviour
    {
        public Rules Game { get; private set; }
        public Match Recording { get; private set; }
        public bool IsReplay { get { return replay!=null; } }
        public int ReplayIndex { get; private set; }
        RectTransform root,home,table,board,actions,overlay,flightLayer,inspectLayer,draftLayer;
        RectTransform[] seats=new RectTransform[4];
        readonly Dictionary<string,Sprite> sprites=new Dictionary<string,Sprite>();
        readonly Dictionary<int,RectTransform> dieRects=new Dictionary<int,RectTransform>();
        readonly Dictionary<int,RectTransform> spaceRects=new Dictionary<int,RectTransform>();
        readonly Dictionary<int,RectTransform> placedDieRects=new Dictionary<int,RectTransform>();
        readonly Dictionary<int,RectTransform> cardRects=new Dictionary<int,RectTransform>();
        readonly Dictionary<int,List<RectTransform>> lanternCardRects=new Dictionary<int,List<RectTransform>>();
        readonly List<TabletopBoardGesture> gestures=new List<TabletopBoardGesture>();
        readonly List<TabletopBoardPulse> seatPulses=new List<TabletopBoardPulse>();
        TMP_FontAsset font;
        Material counterFontMaterial, coinFontMaterial, boardSurfaceMaterial;
        TabletopMotion motion;
        RectTransform inspectionSource;
        Match replay;
        Match resume;
        bool replayPlaying,finishedSaved;
        float replayAt;
        int selectedDie=-1,selectedCourtier=-1,playerCount=2,historyFilter;
        string notice="";
        readonly string[] names={"玩家 1","玩家 2","玩家 3","玩家 4"};
        readonly Color paper=new Color(.94f,.90f,.79f,1),ink=new Color(.10f,.16f,.17f,1),panel=new Color(.06f,.13f,.15f,.97f);
        readonly Color accent=new Color(.94f,.73f,.36f,1),muted=new Color(.65f,.73f,.72f,1);
        readonly Color[] clanColors={new Color(.35f,.70f,.97f),new Color(.98f,.45f,.38f),new Color(.39f,.84f,.57f),new Color(.98f,.82f,.33f)};

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
        static void ApplyDisplaySettings()
        {
#if !UNITY_EDITOR
            // The smoke harness owns its window and renders to an independent 4K target.
            if (Environment.GetCommandLineArgs().Contains("-whiteCastleSmoke")) return;
#if UNITY_STANDALONE_OSX
            int width = Display.main.systemWidth, height = Display.main.systemHeight;
#else
            const int width = 3840, height = 2160;
#endif
            if (Screen.fullScreenMode == FullScreenMode.FullScreenWindow &&
                Screen.width == width && Screen.height == height) return;
            Screen.SetResolution(width, height, FullScreenMode.FullScreenWindow);
            Debug.Log("WHITE_CASTLE_STARTUP_FULLSCREEN: requested borderless " + width + "x" + height);
#endif
        }

        void OnApplicationFocus(bool focused) { if (focused) ApplyDisplaySettings(); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if(FindObjectOfType<WhiteCastleApp>()==null) new GameObject("WhiteCastleApp").AddComponent<WhiteCastleApp>();
        }
        private TabletopAudio sounds;

        void Awake()
        {
            sounds = gameObject.AddComponent<TabletopAudio>();
            if(Environment.GetCommandLineArgs().Contains("-whiteCastleSmoke"))
            {
                History.OverrideDirectory=System.IO.Path.Combine(ValidationPath(),"History");
                Application.logMessageReceived+=(message,stack,type)=>{if(type==LogType.Exception)Application.Quit(1);};
            }
            Application.targetFrameRate=60;Application.runInBackground=true;
            font=Resources.Load<TMP_FontAsset>("Fonts/ChineseUI SDF");
            if(font==null) throw new Exception("4K SDF UI font asset is missing");
            var system=FindObjectOfType<EventSystem>();
            if(system==null) system=new GameObject("EventSystem",typeof(EventSystem)).GetComponent<EventSystem>();
            MultiTouchManager.Attach(system);
            var canvas=new GameObject("WhiteCastleCanvas",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),typeof(GraphicRaycaster));
            var rootCanvas = canvas.GetComponent<Canvas>();
            rootCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            rootCanvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1;
            boardSurfaceMaterial = new Material(Resources.Load<Shader>("BoardSurface"));
            var scaler=canvas.GetComponent<CanvasScaler>();scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution=new Vector2(3840,2160);scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
            if(Environment.GetCommandLineArgs().Contains("-whiteCastleSmoke")) PrepareValidationCanvas(canvas.GetComponent<Canvas>(),scaler);
            root=canvas.GetComponent<RectTransform>();
            Image(root,"Background","Bga/original/img/twc-background-dark",Vector2.zero,new Vector2(3840,2160)).preserveAspect=false;
            // Menus retain their authoring coordinates; the actual canvas and game table are native 4K.
            home=Rect(root,"Home",Vector2.zero,new Vector2(1920,1080));home.localScale=Vector3.one*2;
            table=Rect(root,"Table",Vector2.zero,new Vector2(3840,2160));
            draftLayer=Rect(root,"StartingCardsLayer",Vector2.zero,new Vector2(3840,2160));
            flightLayer=Rect(root,"Flights",Vector2.zero,new Vector2(3840,2160));motion=flightLayer.gameObject.AddComponent<TabletopMotion>();motion.Configure(boardSurfaceMaterial);
            inspectLayer=Rect(root,"LongPressDetails",Vector2.zero,new Vector2(1920,1080));
            inspectLayer.localScale=Vector3.one*2;
            overlay=Rect(root,"Overlay",Vector2.zero,new Vector2(1920,1080));
            overlay.localScale=Vector3.one*2;
            RaiseUiLayer(inspectLayer,30);RaiseUiLayer(overlay,40);
            resume=History.Autosave();ShowHome();
            if(Environment.GetCommandLineArgs().Contains("-whiteCastleSmoke")) StartCoroutine(Smoke());
        }
        void Update()
        {
            if(IsReplay && replayPlaying && Time.unscaledTime>=replayAt)
            {
                replayAt=Time.unscaledTime+.9f;
                ShowReplayFrame(ReplayIndex+1);
            }
            if(Input.GetKeyDown(KeyCode.Escape)) { if(overlay.childCount>0) CloseOverlay();else if(table.gameObject.activeSelf) ShowSettings(); }
            UpdateAi();
        }
        void LateUpdate() {UpdateDraftPopupPose();}
        void OnApplicationPause(bool paused) { aiPaused=paused; if(paused) { CancelAi(); SaveProgress(); } }
        void OnApplicationQuit() { CancelAi(); SaveProgress(); }
        void OnDestroy()
        {
            CancelAi();
            if (counterFontMaterial != null) Destroy(counterFontMaterial);
            if (coinFontMaterial != null) Destroy(coinFontMaterial);
            if (boardSurfaceMaterial != null) Destroy(boardSurfaceMaterial);
        }
        void SaveProgress()
        {
            if(Recording!=null && !IsReplay) History.Save(Recording);
        }
        Sprite Sprite(string path)
        {
            if(string.IsNullOrEmpty(path)) return null;
            Sprite result;if(sprites.TryGetValue(path,out result)) return result;
            var texture=Resources.Load<Texture2D>(path);
            if(texture==null) {Debug.LogError("Missing artwork: "+path);return null;}
            result=UnityEngine.Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),new Vector2(.5f,.5f),100);
            result.name=path;sprites[path]=result;return result;
        }
        RectTransform Rect(Transform parent,string name,Vector2 position,Vector2 size)
        {
            var go=new GameObject(name,typeof(RectTransform));go.transform.SetParent(parent,false);
            var rect=go.GetComponent<RectTransform>();rect.anchorMin=rect.anchorMax=rect.pivot=new Vector2(.5f,.5f);rect.sizeDelta=size;rect.anchoredPosition=position;return rect;
        }
        RectTransform Box(Transform parent,string name,Vector2 position,Vector2 size,Color color)
        {
            return BoardSurface(parent, name, position, size, color, 12f).rectTransform;
        }
        TabletopBoardSurface BoardSurface(Transform parent, string name, Vector2 position, Vector2 size,
            Color color, float cornerRadius, Texture artwork = null, float borderWidth = 0)
        {
            var surface = Rect(parent, name, position, size).gameObject.AddComponent<TabletopBoardSurface>();
            surface.color = color;
            surface.Configure(boardSurfaceMaterial, cornerRadius, artwork, borderWidth);
            return surface;
        }
        UnityEngine.UI.Image Image(Transform parent,string name,string asset,Vector2 position,Vector2 size)
        {
            var rect = Rect(parent, name, position, size);
            bool isCard = TabletopCardImage.IsCardAsset(asset);
            var image = isCard ? rect.gameObject.AddComponent<TabletopCardImage>() : rect.gameObject.AddComponent<Image>();
            if (isCard) image.material = boardSurfaceMaterial;
            image.sprite = Sprite(asset);
            image.preserveAspect = true;
            image.raycastTarget = false;
            return image;
        }
        TextMeshProUGUI Label(Transform parent,string text,Vector2 position,Vector2 size,int sizeFont=20,Color? color=null,TextAnchor align=TextAnchor.MiddleCenter)
        {
            var rect=Rect(parent,"Text",position,size);var label=rect.gameObject.AddComponent<TextMeshProUGUI>();label.font=font;label.text=text;label.fontSize=sizeFont;
            label.color=color??paper;label.alignment=TextAlignment(align);label.raycastTarget=false;label.enableWordWrapping=true;label.overflowMode=TextOverflowModes.Truncate;label.extraPadding=true;return label;
        }
        static TextAlignmentOptions TextAlignment(TextAnchor anchor)
        {
            switch(anchor)
            {
                case TextAnchor.MiddleLeft:return TextAlignmentOptions.MidlineLeft;
                case TextAnchor.MiddleRight:return TextAlignmentOptions.MidlineRight;
                case TextAnchor.UpperLeft:return TextAlignmentOptions.TopLeft;
                case TextAnchor.UpperCenter:return TextAlignmentOptions.Top;
                case TextAnchor.UpperRight:return TextAlignmentOptions.TopRight;
                case TextAnchor.LowerLeft:return TextAlignmentOptions.BottomLeft;
                case TextAnchor.LowerCenter:return TextAlignmentOptions.Bottom;
                case TextAnchor.LowerRight:return TextAlignmentOptions.BottomRight;
                default:return TextAlignmentOptions.Center;
            }
        }
        Button Button(Transform parent,string text,Vector2 position,Vector2 size,Action action,bool enabled=true,Color? color=null,bool personal=false)
        {
            var background = color ?? new Color(.16f,.26f,.27f);
            if (personal && !enabled) background = new Color(.24f, .24f, .24f);
            var rect=Box(parent,"Button_"+text,position,size,background);
            var button=rect.gameObject.AddComponent<Button>();
            button.targetGraphic = rect.GetComponent<Graphic>();
            button.interactable=enabled;
            var colors=button.colors;
            colors.highlightedColor = personal ? colors.normalColor : new Color(1,.87f,.60f);
            colors.pressedColor=new Color(.7f,.85f,.83f);
            colors.disabledColor=colors.normalColor;
            button.colors=colors;
            Label(rect,text,Vector2.zero,size-new Vector2(12,6),Mathf.Min(20,Mathf.FloorToInt((size.y-6)*.63f)),
                personal && !enabled ? new Color(.66f, .66f, .66f) : paper);
            button.onClick.AddListener(() =>
            {
                if (!button.interactable || motion.IsBusy) return;
                action();
                sounds.Click();
            });
            return button;
        }
        void Clear(Transform transform)
        {
            for(int i=transform.childCount-1;i>=0;i--) {var child=transform.GetChild(i);child.gameObject.SetActive(false);Destroy(child.gameObject);child.SetParent(null);}
        }
        void ShowHome()
        {
            sounds.StopAll();
            CancelAi();
            motion.DiscardImmediately();replayPlaying=false;replay=null;Clear(table);Clear(overlay);Clear(inspectLayer);Clear(home);ClearDraftPopup();
            gestures.Clear();seatPulses.Clear();home.gameObject.SetActive(true);table.gameObject.SetActive(false);
            Image(home,"Logo","Bga/original/img/twc-logo",new Vector2(0,340),new Vector2(640,210));
            Label(home,"姬路城",new Vector2(0,205),new Vector2(700,80),48,accent);
            for(int n=2;n<=4;n++) {int count=n;Button(home,n+" 人",new Vector2((n-3)*170,68),new Vector2(145,58),()=>{playerCount=count;ShowHome();},true,n==playerCount?new Color(.45f,.31f,.14f):panel);}
            for(int i=0;i<playerCount;i++)
            {
                int index=i;var fieldRect=Box(home,"PlayerName",new Vector2((i-(playerCount-1)*.5f)*240,-15),new Vector2(220,48),panel);
                var field=fieldRect.gameObject.AddComponent<TMP_InputField>();var text=Label(fieldRect,names[i],Vector2.zero,new Vector2(195,42),22,clanColors[i]);
                WindowsTouchKeyboard.Attach(field, () => field.isFocused && !field.readOnly);
                field.targetGraphic=fieldRect.GetComponent<Graphic>();field.textViewport=fieldRect;field.textComponent=text;field.characterLimit=12;field.pointSize=22;
                field.text=names[i];field.onValueChanged.AddListener(x=>names[index]=x);
                AddSeatControls(index,fieldRect.anchoredPosition.x);
            }
            Button(home,"开始游戏",new Vector2(0,-115),new Vector2(440,70),()=>StartGame(playerCount),true,new Color(.39f,.29f,.14f));
            var saved=History.Autosave();
            if(saved!=null && !saved.complete) Button(home,"继续上次对局",new Vector2(0,-205),new Vector2(440,56),()=>Resume(saved));
            Button(home,"排行榜 / 历史回放",new Vector2(0,-285),new Vector2(440,56),ShowHistory);
            Button(home,"退出游戏",new Vector2(0,-365),new Vector2(440,52),()=>Application.Quit());
            if(!string.IsNullOrEmpty(notice)) Label(home,notice,new Vector2(0,-510),new Vector2(1500,44),18,accent);
        }
        public void StartGame(int count,int? seed=null)
        {
            int openingSeed=seed??Guid.NewGuid().GetHashCode();
            Game=Rules.NewGame(count,openingSeed,names,seatControls);
            Recording=new Match {openingSeed=openingSeed};
            History.Append(Recording,Game.State,"开局");
            replay=null;finishedSaved=false;selectedDie=selectedCourtier=-1;BuildTable();Refresh();SaveProgress();
            sounds.Play(TableSound.Deal);
        }
        void Resume(Match saved)
        {
            Recording=saved;Game=new Rules(saved.frames[saved.frames.Count-1].state,resume:true);replay=null;finishedSaved=false;selectedDie=selectedCourtier=-1;BuildTable();Refresh();
        }
        void BuildTable()
        {
            CancelAi();
            motion.DiscardImmediately();
            freeActionsOwner=-1;freeActionsShown=false;
            draftOwner=-1;draftShown=true;ClearDraftPopup();
            Array.Clear(reserveRowsRaised,0,reserveRowsRaised.Length);
            home.gameObject.SetActive(false);table.gameObject.SetActive(true);Clear(table);Clear(overlay);gestures.Clear();seatPulses.Clear();
            if (!IsReplay)
            {
                var settingsButton = Button(table, "设置", new Vector2(-1810, -1010), new Vector2(90, 54), ShowSettings);
                settingsButton.transform.localScale = Vector3.one * 2;
            }
            int n = Game.State.players.Length;
            var mainArt = Sprite("Bga/original/img/twc-main-board").texture;
            board = BoardSurface(table, "MainBoard", Vector2.zero, MainBoardSize,
                Color.white, 0f, mainArt).rectTransform;
            board.localScale = Vector3.one * MainBoardScale;
            var boardGesture=board.gameObject.AddComponent<TabletopBoardGesture>();boardGesture.Configure();gestures.Add(boardGesture);
            actions=null;
            for(int p=0;p<n;p++)
            {
                var surface = BoardSurface(table, "Player_" + p, Vector2.zero,
                    PlayerBoardSize, panel, 12f);
                var seat = surface.rectTransform;
                PlacePlayerBoard(seat, p, n);seats[p]=seat;
                var gesture=seat.gameObject.AddComponent<TabletopBoardGesture>();gesture.Configure();gestures.Add(gesture);
                var pulse=seat.gameObject.AddComponent<TabletopBoardPulse>();pulse.Configure(surface);seatPulses.Add(pulse);
            }
            var chrome=Rect(table,"TableChrome",Vector2.zero,new Vector2(1920,1080));chrome.localScale=Vector3.one*2;
            var blockers = gestures.Select(gesture => (RectTransform)gesture.transform).ToList();
            if (IsReplay) BuildReplayPanel(chrome);
            scoreDock = Button(chrome, "终局计分", new Vector2(IsReplay ? -887 : -785, -505), new Vector2(126, 54), ShowScores);
            RaiseUiLayer((RectTransform)scoreDock.transform,12);
            scoreDock.gameObject.SetActive(false);
            blockers.Add((RectTransform)scoreDock.transform);
            foreach (var gesture in gestures) gesture.SetBlockers(blockers);
        }
        Vector2 BoardPoint(float x,float y)
        { var art=FitArtwork(board.sizeDelta,new Vector2(2250,1150));return new Vector2((x/1500f-.5f)*art.x,(.5f-y/767f)*art.y); }
        Vector2 BoardArtworkPoint(float x, float y)
        { return BoardPoint(x * 1500f / 2250f, y * 767f / 1150f); }
        Vector2 BoardArtworkSize(Vector2 size)
        { return size * (FitArtwork(board.sizeDelta, new Vector2(2250, 1150)).x / 2250f); }
        static readonly Vector2[] turnOrderCenters = {
            new Vector2(310,55), new Vector2(227,97), new Vector2(145,138), new Vector2(66,178)
        };
        // The heron's rectangular base fills the printed space while its body rises above it.
        static readonly Vector2 TurnOrderMarkerArtworkSize = new Vector2(126, 113.4f);
        static readonly Vector2 TurnOrderBaseFraction = new Vector2(-.012f, -.35f);
        static readonly Vector2 InfluenceMarkerArtworkSize = new Vector2(50, 50f * 78 / 81);
        // BGA's 900 x 460 layout puts the shachihoko over the printed round numerals.
        Vector2 RoundMarkerPoint(int round) => BoardArtworkPoint(2096.88f, 40f + (round - 1) * 57.5f);
        Vector2 TurnOrderMarkerPoint(int position, Vector2 size)
        {
            var center = turnOrderCenters[position];
            return BoardArtworkPoint(center.x, center.y) - Vector2.Scale(size, TurnOrderBaseFraction);
        }
        void RenderRoundAndOrder(State state)
        {
            var round = Image(board, "RoundMarker", "Bga/original/img/twc-round-marker", RoundMarkerPoint(state.round),
                BoardArtworkSize(new Vector2(58.76f, 87.5f)));
            var outline = round.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(1, 1, 1, .65f);
            outline.effectDistance = new Vector2(1.25f, 1.25f);
            var size = BoardArtworkSize(TurnOrderMarkerArtworkSize);
            for (int position = 0; position < state.order.Length; position++)
                Image(board, "TurnOrder_" + position, "Bga/components/base/pieces/heron-" + Catalog.PlayerColors[state.order[position]],
                    TurnOrderMarkerPoint(position, size), size);
        }

        void AnimateRoundAndOrder(State before)
        {
            var after = Game.State;
            if (before.round != after.round)
                motion.SlideTo((RectTransform)board.Find("RoundMarker"), RoundMarkerPoint(before.round), RoundMarkerPoint(after.round));
            for (int position = 0; position < after.order.Length; position++)
            {
                int previous = Array.IndexOf(before.order, after.order[position]);
                if (previous == position) continue;
                var marker = (RectTransform)board.Find("TurnOrder_" + position);
                motion.SlideTo(marker, TurnOrderMarkerPoint(previous, marker.sizeDelta), marker.anchoredPosition);
            }
        }
        static readonly int[] influenceCenters = {
            406, 494, 555, 615, 675, 734, 884, 944, 1004, 1064, 1125,
            1280, 1340, 1400, 1461, 1604, 1664, 1725, 1786, 1846, 1906
        };
        IEnumerable<(int player, Vector2 point)> InfluenceMarkerPositions(State state)
        {
            var stacks = Enumerable.Range(0, state.players.Length).GroupBy(p => state.players[p].Get(Resource.Influence));
            foreach (var stack in stacks)
            {
                int depth = 0;
                // Each occupied space starts at the printed center, with later arrivals above it.
                foreach (int player in stack.OrderBy(p => state.players[p].influenceStamp))
                {
                    yield return (player, BoardArtworkPoint(influenceCenters[stack.Key], 133 - depth * 14));
                    depth++;
                }
            }
        }
        void RenderInfluenceTrack(State state)
        {
            var size = BoardArtworkSize(InfluenceMarkerArtworkSize);
            foreach (var (player, point) in InfluenceMarkerPositions(state))
                Image(board, "Influence_" + player, "Bga/components/base/pieces/influence-" + Catalog.PlayerColors[player],
                    point, size);
        }

        RectTransform InfluenceRewardSource(string id)
        {
            if (boardChoiceButtons.TryGetValue(id, out var button) || auxiliaryChoiceButtons.TryGetValue(id, out button))
                return button.transform as RectTransform;
            if (id.StartsWith("place:")) return spaceRects[int.Parse(id.Split(':')[2])];
            return null;
        }

        void AnimateInfluenceTrack(State before, Vector3? rewardPosition)
        {
            var after = Game.State;
            if (!after.players.Where((player, index) => player.Get(Resource.Influence) != before.players[index].Get(Resource.Influence)).Any()) return;

            var oldPositions = InfluenceMarkerPositions(before).ToDictionary(marker => marker.player, marker => marker.point);
            foreach (var (player, point) in InfluenceMarkerPositions(after))
            {
                var start = oldPositions[player];
                if (start == point) continue;
                var marker = (RectTransform)board.Find("Influence_" + player);
                motion.SlideTo(marker, start, point);
                if (after.players[player].Get(Resource.Influence) <= before.players[player].Get(Resource.Influence)) continue;

                var size = Vector2.one * 40f;
                // Round-end rewards can start without a clicked control, so use the recipient's seat.
                var origin = rewardPosition ?? seats[player].TransformPoint(PlayerPoint(1535, 475));
                var source = Rect(board, "HeronFlightSource", board.InverseTransformPoint(origin), size);
                var destination = Rect(board, "HeronFlightDestination", point, size);
                motion.Fly(Sprite("Bga/components/base/icons/" + ResourceIcon(Resource.Influence)), source, destination, size,
                    landed: () => Destroy(destination.gameObject));
                Destroy(source.gameObject);
            }
        }
        // Straight sides of the printed card outlines, in 2250 x 1150 artwork pixels.
        static readonly float[] CastleCardAnchorX = { 957, 1449, 1941, 1196, 1689 };
        Vector2 CastleCardPoint(int room)
        {
            bool firstFloor = room < 3;
            var corner = BoardArtworkPoint(CastleCardAnchorX[room], firstFloor ? 730 : 485);
            var halfSize = BoardCardSize * .5f;
            return corner + new Vector2(firstFloor ? halfSize.x : -halfSize.x, -halfSize.y);
        }
        void RenderCastleDecks(State state)
        {
            RenderCastleDeck("StewardDeck", "steward", BoardArtworkPoint(659, 843), state.stewardDeck.Count);
            RenderCastleDeck("DiplomatDeck", "diplomat", BoardArtworkPoint(755, 601), state.diplomatDeck.Count);
        }
        void RenderCastleDeck(string deckName, string family, Vector2 center, int remaining)
        {
            var size = BoardCardSize;
            var back = Image(board, deckName, "Bga/cards/base/" + family + "/shared-back", center, size);
            back.raycastTarget = false;
            float bottom = -FitArtwork(size, back.sprite.rect.size).y * .5f;
            RenderCountBadge(back.transform, "DeckCountBadge", new Vector2(0, bottom), remaining);
        }
        // Centers of the printed workstations, matching the BGA 900px board slots.
        static readonly Vector2[] slotPoints={new Vector2(548.3333f,558.3333f),new Vector2(875,558.3333f),new Vector2(1205,558.3333f),
            new Vector2(611.6667f,395),new Vector2(940,395),new Vector2(1250,721.6667f),new Vector2(1381.6667f,721.6667f),new Vector2(420,710)};
        void Refresh()
        {
            Clear(board);Clear(inspectLayer);ClearDraftPopup();actions=null;dieRects.Clear();spaceRects.Clear();placedDieRects.Clear();cardRects.Clear();lanternCardRects.Clear();boardChoiceButtons.Clear();auxiliaryChoiceButtons.Clear();
            var s=Game.State;var choices=IsReplay?new List<Choice>():Game.Choices();
            if(freeActionsOwner!=s.active) {freeActionsOwner=s.active;freeActionsShown=false;}
            if(!choices.Any(c=>c.id.StartsWith("trade:"))) freeActionsShown=false;
            if(s.phase==Phase.Draft && draftOwner!=s.active) {draftOwner=s.active;draftShown=true;}
            for(int i=0;i<2;i++)
            {
                string resource=new[]{"coin","resource","food","pearl","iron"}[s.well[i]];
                var tile=Image(board,"WellTile_"+i,"Bga/components/base/die-tiles/"+resource,DieTilePoint(13+i),DieTileSize());
                HoldCard(tile.rectTransform,"Bga/components/base/die-tiles/"+resource,"水井的额外收益");
            }
            RenderRoundAndOrder(s);
            RenderInfluenceTrack(s);
            RenderCastleDecks(s);
            var bridgeLayout=BridgeLayoutDice();
            for(int c=0;c<3;c++)
            {
                var dice=s.bridge.Where(x=>x.color==c).OrderBy(x=>x.value).ThenBy(x=>x.id).ToArray();
                var layout=bridgeLayout.Where(x=>x.color==c).OrderBy(x=>x.value).ThenBy(x=>x.id).ToArray();
                for(int i=0;i<dice.Length;i++)
                {
                    var die=dice[i];int position=Array.FindIndex(layout,d=>d.id==die.id);
                    var pos=BridgeDiePoint(c,position,layout.Length,s.SingleBridgeDieOnRight(c));
                    var sprite=DieFace(board,"BridgeDie_"+die.id,die,pos,BoardDieSize);
                    sprite.raycastTarget=true;dieRects[die.id]=sprite.rectTransform;
                    bool enabled=choices.Any(x=>x.id.StartsWith("place:"+die.id+":"));
                    var button=sprite.gameObject.AddComponent<Button>();button.transition=Selectable.Transition.None;button.interactable=enabled;
                    button.onClick.AddListener(()=>{if(button.interactable && !motion.IsBusy){sounds.Click();selectedDie=selectedDie==die.id?-1:die.id;Refresh();}});
                    Glow(sprite.rectTransform,enabled,true,selectedDie==die.id);Relay(sprite.rectTransform,board);
                }
                for(int side=0;side<2;side++)
                {
                    int garden=c*2+side;var pos=GardenCardPoint(garden);
                    var card=Image(board,"Garden_"+garden,Catalog.GardenAsset(s.gardens[garden]),pos,LandscapeBoardCardSize);
                    HoldCard(card.rectTransform,Catalog.GardenAsset(s.gardens[garden]),"花园 "+(garden+1)+"："+Catalog.Describe(Catalog.Garden(s.gardens[garden])));
                    for(int p=0;p<s.players.Length;p++) if(s.players[p].gardeners.Contains(garden))
                        RenderBoardMember(p, 1, garden, 1);
                }
            }
            for(int r=0;r<5;r++)
            {
                var point=CastleCardPoint(r);
                var size = BoardCardSize;
                int cardId=s.rooms[r];
                if (cardId == 0) cardRects[r]=Rect(board,"EmptyRoom_"+r,point,size);
                else
                {
                    var asset=Catalog.Cards[cardId].Asset;
                    var card=Image(board,"RoomCard_"+r,asset,point,size);
                    cardRects[r]=card.rectTransform;
                    HoldCard(card.rectTransform,asset,"房间 "+(r+1));
                }
                int tile=r<3?r*3:9+(r-3)*2;
                for(int row=0;row<(r<3?3:2);row++) Image(board,"DieTile_"+(tile+row),"Bga/components/base/die-tiles/"+Catalog.Colors[s.roomColors[tile+row]],DieTilePoint(tile+row),DieTileSize());
            }
            var favorCard=Image(board,"Daimyo",Catalog.DaimyoAsset(s.daimyo),DaimyoCardPoint(),DaimyoCardSize());
            HoldCard(favorCard.rectTransform,Catalog.DaimyoAsset(s.daimyo),"大名恩惠：每格仅一名家臣");
            for (int tile = 0; tile < trainingYardTileBounds.Length; tile++)
            {
                var bounds = TrainingYardBoardRect(trainingYardTileBounds[tile]);
                string asset = Catalog.YardAsset(s.yards[tile]);
                var yard = Image(board, "YardTile_" + tile, asset, bounds.center, bounds.size);
                HoldCard(yard.rectTransform, asset, Catalog.Describe(Catalog.Yard(s.yards[tile])));
            }
            for(int i=0;i<8;i++)
            {
                int target=i;var point=BoardPoint(slotPoints[i].x,slotPoints[i].y);
                var option=choices.FirstOrDefault(x=>x.target==target && x.id.StartsWith("place:"+selectedDie+":"));
                var slot=Button(board,"",point,new Vector2(42,42),()=>Choose(option.id),option!=null,Color.clear);
                spaceRects[i]=(RectTransform)slot.transform;Glow((RectTransform)slot.transform,option!=null,true);Relay((RectTransform)slot.transform,board);
                var space=s.spaces[i];
                RenderPlacedDice((RectTransform)slot.transform,space,false);
            }
            for(int p=0;p<s.players.Length;p++)
            {
                var player=s.players[p];RefreshSeat(p,choices);
                foreach (var yard in player.warriors.Where(x => x >= 0).GroupBy(x => x))
                    RenderBoardMember(p, 2, yard.Key, yard.Count());
            }
            RenderCourtiers(s);
            RefreshBoardActions(choices);
            scoreDock.gameObject.SetActive(s.phase==Phase.Finished && overlay.childCount==0);
            if(IsReplay) RefreshReplayPanel();
            foreach(var g in gestures) g.SetInputSuspended(IsReplay || overlay.childCount>0);
        }
        void RefreshSeat(int index,List<Choice> choices)
        {
            var seat=seats[index];Clear(seat);var s=Game.State;var p=s.players[index];
            var art = Sprite("Bga/components/base/player-boards/" + Catalog.PlayerColors[index]).texture;
            var artSize = FitArtwork(new Vector2(1750, PlayerArtHeight), new Vector2(art.width, art.height));
            BoardSurface(seat, "DomainArt", PlayerArtCenter, artSize, Color.white, 0f, art).raycastTarget = false;
            // BGA name wrapper: right/top 15 px, white 70% background on a 700 px board.
            string seatName = p.control == SeatControl.Strong ? p.name + " · 强" :
                p.control == SeatControl.Weak ? p.name + " · 弱" : p.name;
            float nameWidth=Mathf.Clamp(seatName.Length*35+75,225,475),nameHeight=85;
            var nameplate=Box(seat,"PlayerName",PlayerPoint(1750-37.5f-nameWidth*.5f,37.5f+nameHeight*.5f),new Vector2(nameWidth,nameHeight),new Color(1,1,1,.7f));
            var nameText=Label(nameplate,seatName,Vector2.zero,new Vector2(nameWidth-40,nameHeight-15),35,Color.Lerp(clanColors[index],ink,.65f));
            nameText.fontStyle=FontStyles.Bold;nameText.enableAutoSizing=true;nameText.fontSizeMin=20;nameText.fontSizeMax=35;
            RenderResourceTrack(seat,p);
            RenderReserveRow(index,0,p.courtiers.Count(x=>x>=0));
            RenderReserveRow(index,1,p.gardeners.Count(x=>x>=0));
            RenderReserveRow(index,2,p.warriors.Count(x=>x>=0));
            // BGA: coin stock left=368, top=14, side=50 on a 700-wide board.
            var seals=Rect(seat,"SealStock",PlayerPoint(465,97.5f),new Vector2(890,170));
            for(int seal=0;seal<p.Get(Resource.Seal);seal++) RenderSeal(seals,seal);
            PlayerIconCounter(seat,"CoinCounter","coin",p.Get(Resource.Coin),new Vector2(982.5f,97.5f));
            PlayerIconCounter(seat,"PointCounter","vp",p.Get(Resource.Point),new Vector2(1115,97.5f));
            var actionCard=p.actionCard==0?null:Catalog.Cards[p.actionCard];
            if(actionCard!=null)
            {
                var card=Image(seat,"ActionCard",actionCard.Asset,PlayerPoint(1535,475),PlayerCardSize);cardRects[10+index]=card.rectTransform;
                HoldCard(card.rectTransform,actionCard.Asset,"个人领地行动牌");
            }
            var lanternAssets=new List<string>();
            if(HasStartingLantern(p.startingResource))
                lanternAssets.Add(StartingResourceLanternAsset(p.startingResource));
            var startingDecree=StartingDecreeAsset(p.startingResource);
            if(startingDecree!=null) lanternAssets.Add(startingDecree);
            lanternAssets.AddRange(p.lanternCards.Where(id=>Catalog.Cards.ContainsKey(id)).Select(LanternCardAsset));
            var lanternRects=new List<RectTransform>();lanternCardRects[index]=lanternRects;
            for(int cardIndex=0;cardIndex<lanternAssets.Count;cardIndex++)
            {
                var lanternCard=Image(seat,"LanternCard_"+cardIndex,lanternAssets[cardIndex],LanternCardPoint(cardIndex),PlayerCardSize);
                // BGA rotates the portrait card -90deg in CSS. Unity's y-up UI
                // uses the opposite sign to produce the same screen orientation.
                lanternCard.rectTransform.localRotation=Quaternion.Euler(0,0,90);
                lanternRects.Add(lanternCard.rectTransform);HoldCard(lanternCard.rectTransform,lanternAssets[cardIndex],"灯笼收益卡牌 "+(cardIndex+1));
            }
            for(int c=0;c<3;c++)
            {
                int target=8+index*3+c;var space=s.spaces[target];
                var option=choices.FirstOrDefault(x=>x.target==target && x.id.StartsWith("place:"+selectedDie+":"));
                var button=Button(seat,"",PlayerDomainPoint(c),new Vector2(166.6667f, 166.6667f),()=>Choose(option.id),option!=null,Color.clear);
                spaceRects[target]=(RectTransform)button.transform;Glow((RectTransform)button.transform,option!=null,true);
                RenderPlacedDice((RectTransform)button.transform,space,true);
            }
            var controls=Rect(seat,"PlayerActions_"+index,PlayerControlsCenter,new Vector2(1050,65));
            controls.localScale=Vector3.one*(1750f/1050f);
            RaiseUiLayer(controls,s.active==index?11:10);
            if(s.active==index) actions=controls;
            if(!IsReplay)
            {
                if(s.active==index) RefreshActions(choices);
                else RefreshActionButtons(controls,index,choices);
            }
            seatPulses[index].SetActive(!IsReplay && s.active==index && s.phase!=Phase.Finished && overlay.childCount==0);
            foreach(var button in seat.GetComponentsInChildren<Button>()) Relay((RectTransform)button.transform,seat);
        }
        void PlayerIconCounter(RectTransform seat,string name,string icon,int value,Vector2 point)
        {
            var image=Image(seat,name,"Bga/components/base/icons/"+icon,PlayerPoint(point.x,point.y),new Vector2(125f, 125f));
            bool coin = icon == "coin";
            int maxSize = coin ? 66 : 52;
            var text = Label(image.rectTransform, value.ToString(), Vector2.zero, new Vector2(100,76), maxSize, Color.white);
            if (coin)
            {
                if (coinFontMaterial == null) coinFontMaterial = CounterMaterial(font, Color.black, .12f);
                text.fontSharedMaterial = coinFontMaterial;
            }
            else
            {
                if (counterFontMaterial == null) counterFontMaterial = CounterMaterial(font, ink, .25f);
                text.fontSharedMaterial = counterFontMaterial;
            }
            text.name="CounterValue";text.fontStyle=FontStyles.Bold;text.enableWordWrapping=false;
            text.enableAutoSizing=true;text.fontSizeMin=24;text.fontSizeMax=maxSize;text.overflowMode=TextOverflowModes.Overflow;
        }
        static Material CounterMaterial(TMP_FontAsset counterFont, Color outline, float width)
        {
            var material = new Material(counterFont.material);
            material.SetColor(ShaderUtilities.ID_OutlineColor, outline);
            material.SetFloat(ShaderUtilities.ID_OutlineWidth, width);
            material.EnableKeyword("OUTLINE_ON");
            return material;
        }
        static bool HasStartingLantern(int resource)
        { return resource>0; }
        static string StartingDecreeAsset(int resource)
        {
            switch(resource)
            {
                case 1:return "Bga/cards/base/decree/coin-back";
                case 4:return "Bga/cards/base/decree/seal-back";
                case 7:return "Bga/cards/base/decree/vp-back";
                default:return null;
            }
        }
        static string StartingResourceLanternAsset(int resource)
        { return "Bga/cards/base/starting-resources/"+(resource<=3?"pearl":resource<=6?"iron":"food")+"-back"; }
        static string LanternCardAsset(int cardId)
        { var card=Catalog.Cards[cardId];return "Bga/cards/base/"+card.family+"/shared-back"; }
        Vector2 LanternCardPoint(int index)
        {
            // Center the rotated card's ribbon on the printed ribbon at the left of the cutout.
            const float leftEdge = 775f, ribbonCenterY = 960f, overlapStep = 140f;
            return PlayerPoint(leftEdge + PlayerCardSize.y * .5f + overlapStep * index, ribbonCenterY);
        }
        void Relay(RectTransform child,RectTransform owner)
        {
            if(child.GetComponent<TabletopBoardGesture>()!=null) return;
            var relay=child.gameObject.AddComponent<TabletopBoardGesture>();relay.ConfigureRelay(owner.GetComponent<TabletopBoardGesture>());
        }
        void Glow(RectTransform target,bool active,bool workstation=false,bool selected=false)
        {
            float scale=root.InverseTransformVector(target.TransformVector(Vector3.right)).magnitude;
            float padding=workstation?5f/Mathf.Max(.01f,scale):3;
            float borderWidth = workstation ? 3f / Mathf.Max(.01f, scale) : 3f;
            var halo = BoardSurface(target, "LegalGlow", Vector2.zero, target.sizeDelta + Vector2.one * (2 * padding),
                Color.white, 0f, borderWidth: borderWidth);
            halo.raycastTarget = false;
            Graphic fill=null;
            if(workstation)
            {
                fill=Box(target,"LegalFill",Vector2.zero,target.sizeDelta,Color.clear).GetComponent<Graphic>();fill.raycastTarget=false;
                fill.transform.SetAsFirstSibling();
            }
            var pulse=target.gameObject.AddComponent<TabletopTokenPulse>();pulse.Configure(halo,fill,workstation,selected);pulse.SetAvailable(active);
        }
        void HoldCard(RectTransform card,string asset,string caption)
        {
            card.GetComponent<UnityEngine.UI.Image>().raycastTarget=true;
            var hold=card.gameObject.AddComponent<TabletopLongPress>();hold.IsAvailable=true;
            hold.Configure(()=>Inspect(asset,caption,card),RetractInspection);Relay(card,card.GetComponentInParent<TabletopBoardGesture>().GetComponent<RectTransform>());
        }
        void Inspect(string asset,string caption,RectTransform source)
        {
            if(motion.IsBusy) return;Clear(inspectLayer);
            inspectionSource=source;
            var panel=Box(inspectLayer,"CardDetails",Vector2.zero,new Vector2(500,650),this.panel);
            panel.localRotation=Quaternion.Euler(0,0,source.eulerAngles.z);
            Label(panel,caption,new Vector2(0,275),new Vector2(460,65),22,accent);
            Image(panel,"Card",asset,new Vector2(0,-5),new Vector2(420,490));
            var floating=panel.gameObject.AddComponent<TabletopFloatingCard>();
            floating.Configure(inspectLayer.InverseTransformPoint(source.position),Vector2.zero,new Vector2(500,650),0);
        }
        void RetractInspection()
        {
            var floating=inspectLayer.GetComponentInChildren<TabletopFloatingCard>();
            if(floating==null) {Clear(inspectLayer);return;}
            floating.RetractTo(inspectionSource==null?Vector2.zero:(Vector2)inspectLayer.InverseTransformPoint(inspectionSource.position),()=>{});
        }
        RectTransform CaptureFlightSource(RectTransform source,string name)
        {
            if(source==null) return null;
            var corners=new Vector3[4];source.GetWorldCorners(corners);
            var origin=flightLayer.InverseTransformPoint(corners[0]);
            float width=Vector3.Distance(origin,flightLayer.InverseTransformPoint(corners[3]));
            float height=Vector3.Distance(origin,flightLayer.InverseTransformPoint(corners[1]));
            var anchor=Rect(flightLayer,name,flightLayer.InverseTransformPoint(source.TransformPoint(source.rect.center)),
                new Vector2(width,height));
            anchor.rotation=source.rotation;
            return anchor;
        }
        public void Choose(string id) => CommitChoice(id,false);

        void CommitChoice(string id,bool fromAi)
        {
            if(IsReplay || motion.IsBusy || (Game.Current.control != SeatControl.Human && !fromAi)) return;
            var old=Game.State.Copy();RectTransform source=null;
            var bridgeSources=id=="confirm"?dieRects.ToDictionary(pair=>pair.Key,pair=>pair.Value.anchoredPosition):null;
            if(id.StartsWith("place:")) dieRects.TryGetValue(int.Parse(id.Split(':')[1]),out source);
            RectTransform draftCardSource=null;string draftCardAsset=null;
            if(id.StartsWith("draft:"))
            {
                int draftIndex=int.Parse(id.Split(':')[1]);
                if(boardChoiceButtons.TryGetValue(id,out var draftButton) && draftIndex>=0 &&
                    draftIndex<old.draftResources.Length && HasStartingLantern(old.draftResources[draftIndex]))
                {
                    // Draft slots keep their IDs when earlier choices disappear from the popup.
                    draftCardSource=draftButton.transform.Find("Resources") as RectTransform;
                    draftCardAsset="Bga/cards/base/starting-resources/"+old.draftResources[draftIndex].ToString("00")+"-front";
                }
            }
            var anchor=CaptureFlightSource(source,"FlightSource");
            var draftAnchor=CaptureFlightSource(draftCardSource,"DraftCardFlightSource");
            Dictionary<int, RectTransform> roundDiceSources = null;
            try
            {
                var resourceChanges=Game.Apply(id);History.Append(Recording,Game.State,Game.State.last);selectedDie=selectedCourtier=-1;notice="";
                bool roundChanged = old.round != Game.State.round;
                if (roundChanged) roundDiceSources = CaptureRoundDice();
                var rewardSource = InfluenceRewardSource(id);
                Vector3? influenceOrigin = rewardSource == null ? (Vector3?)null : rewardSource.TransformPoint(rewardSource.rect.center);
                if(!id.StartsWith("trade:")) freeActionsShown=false;
                Refresh();
                if (roundChanged) AnimateRoundDice(old, roundDiceSources);
                else if(bridgeSources!=null) AnimateBridgeDice(bridgeSources);
                if(anchor!=null)
                {
                    var parts=id.Split(':');int dieId=int.Parse(parts[1]);RectTransform destination;
                    if(placedDieRects.TryGetValue(dieId,out destination))
                    {
                        var visual=destination.parent.gameObject;visual.SetActive(false);
                        motion.Fly(destination.GetComponent<Image>().sprite,anchor,destination,destination.sizeDelta,
                            landed:()=>{if(visual!=null)visual.SetActive(true);},
                            landingSound:()=>sounds.Play(TableSound.DiePlace));
                    }
                }
                AnimateCards(old,draftAnchor,draftCardAsset);
                AnimateMembers(old);
                AnimateResourceChanges(resourceChanges);
                AnimateInfluenceTrack(old, influenceOrigin);
                AnimateRoundAndOrder(old);
                if(Game.State.phase==Phase.Finished)
                {
                    History.Save(Recording,false);History.Save(Recording);finishedSaved=true;
                    if (motion.IsBusy) motion.WhenFinished(ShowScores);
                    else ShowScores();
                }
                else if(roundChanged || id=="confirm" || id.StartsWith("draft")) SaveProgress();
            }
            catch(Exception e)
            {
                motion.DiscardImmediately();
                notice=e.Message;Debug.LogException(e);Refresh();
            }
            finally
            {
                if(anchor!=null) Destroy(anchor.gameObject);
                // Fly snapshots its source immediately, so undo cannot leave source anchors behind.
                if(draftAnchor!=null) Destroy(draftAnchor.gameObject);
                if (roundDiceSources != null)
                    foreach (var roundSource in roundDiceSources.Values) Destroy(roundSource.gameObject);
            }
        }
        void AnimateCards(State old,RectTransform draftAnchor=null,string draftAsset=null)
        {
            int player=old.active;var current=Game.State.players[player];
            if (current.startingResource != old.players[player].startingResource ||
                current.actionCard != old.players[player].actionCard ||
                !old.rooms.SequenceEqual(Game.State.rooms))
                sounds.Play(TableSound.Card);
            if(draftAnchor!=null && HasStartingLantern(current.startingResource) && old.players[player].startingResource==0 &&
                lanternCardRects.TryGetValue(player,out var draftLanterns) && draftLanterns.Count>0)
            {
                var draftTarget=draftLanterns[0];var targetImage=draftTarget.GetComponent<Image>();targetImage.enabled=false;
                motion.Fly(Sprite(StartingResourceLanternAsset(current.startingResource)),draftAnchor,draftTarget,draftTarget.sizeDelta,
                    flip:true,back:Sprite(draftAsset),landed:()=>{if(targetImage!=null)targetImage.enabled=true;});
                var decreeAsset=StartingDecreeAsset(current.startingResource);
                if(decreeAsset!=null && draftLanterns.Count>1)
                {
                    var decreeTarget=draftLanterns[1];var decreeImage=decreeTarget.GetComponent<Image>();decreeImage.enabled=false;
                    motion.Fly(Sprite(decreeAsset),draftAnchor,decreeTarget,decreeTarget.sizeDelta,delay:.12f,
                        landed:()=>{if(decreeImage!=null)decreeImage.enabled=true;});
                }
            }
            if(current.actionCard!=0 && current.actionCard!=old.players[player].actionCard &&
                cardRects.TryGetValue(10+player,out var target))
            {
                int room=Array.IndexOf(old.rooms,current.actionCard);
                if(room>=0 && cardRects.TryGetValue(room,out var source))
                {
                    int previous=old.players[player].actionCard;
                    if(previous!=0 && current.lanternCards.Count>old.players[player].lanternCards.Count &&
                        lanternCardRects.TryGetValue(player,out var lanterns))
                    {
                        var oldCard=Catalog.Cards[previous];
                        int lanternIndex=(HasStartingLantern(current.startingResource)?1:0)+(StartingDecreeAsset(current.startingResource)!=null?1:0)+current.lanternCards.Count-1;
                        if(lanternIndex<lanterns.Count)
                        {
                            var lantern=lanterns[lanternIndex];var lanternImage=lantern.GetComponent<Image>();lanternImage.enabled=false;
                            motion.Fly(Sprite(LanternCardAsset(previous)),target,lantern,lantern.sizeDelta,flip:true,
                                back:Sprite(oldCard.Asset),landed:()=>{if(lanternImage!=null)lanternImage.enabled=true;});
                        }
                    }
                    var taken=target.GetComponent<Image>();
                    taken.enabled=false;
                    motion.Fly(taken.sprite,source,target,target.sizeDelta,landed:()=>{if(taken!=null)taken.enabled=true;});
                }
            }
            for(int room=0;room<old.rooms.Length;room++)
            {
                int cardId=Game.State.rooms[room];
                if(old.rooms[room]!=0 || cardId==0) continue;
                var destination=cardRects[room];
                var replacement=destination.GetComponent<Image>();
                replacement.enabled=false;
                var deck=(RectTransform)board.Find(room<3?"StewardDeck":"DiplomatDeck");
                motion.Fly(replacement.sprite,deck,destination,destination.sizeDelta,flip:true,
                    back:deck.GetComponent<Image>().sprite,
                    landed:()=>{if(replacement!=null) replacement.enabled=true;});
            }
        }
        public void Undo()
        {
            if(!CanUndoStep) return;
            RestoreHistory(UndoPolicy.StepTarget(Recording.frames.Select(f=>f.state).ToArray()));
        }
        bool CanUndoStep {get {return !IsReplay && Recording!=null && UndoPolicy.StepTarget(Recording.frames.Select(f=>f.state).ToArray())>=0;}}
        bool CanUndoTurn {get {return !IsReplay && Recording!=null && UndoPolicy.TurnTarget(Recording.frames.Select(f=>f.state).ToArray())>=0;}}
        public void UndoTurn()
        {
            if(!CanUndoTurn) return;
            RestoreHistory(UndoPolicy.TurnTarget(Recording.frames.Select(f=>f.state).ToArray()));
        }
        void RestoreHistory(int target)
        {
            if(target<0 || target>=Recording.frames.Count-1) return;
            CancelAi();
            sounds.StopAll();
            bool wasComplete=Recording.complete;
            motion.DiscardImmediately();Recording.frames.RemoveRange(target+1,Recording.frames.Count-target-1);
            Game=new Rules(Recording.frames.Last().state);Recording.complete=false;selectedDie=selectedCourtier=-1;
            freeActionsShown=false;finishedSaved=false;notice="";Refresh();SaveProgress();
            if(wasComplete) History.Save(Recording,false);
        }
    }
}

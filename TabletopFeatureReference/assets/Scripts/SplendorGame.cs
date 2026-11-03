using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

/// <summary>
/// A self-contained first playable of Splendor using the current BGA asset package.
/// The rule model lives in this component and the UGUI is only a projection of it.
/// </summary>
public partial class SplendorGame : MonoBehaviour
{
    private const float PublicBoardScale = 0.68f;
    private static readonly Vector2 PlayerCardSize = new Vector2(124f, 164f) * PublicBoardScale;
    private enum Gem { White = 0, Blue = 1, Green = 2, Red = 3, Black = 4, Gold = 5 }
    private enum PendingAction { None, Take, Buy, Reserve }

    [Serializable] private class CardRecord
    {
        public int id;
        public int lvl;
        public int type;
        public int img;
        public int points;
        public string cost;
    }

    [Serializable] private class NobleRecord
    {
        public int id;
        public string cost;
        public bool promo;
        public int points;
        public string name;
    }

    [Serializable] private class PlayerState
    {
        public string name;
        public int points;
        public int[] tokens = new int[6];
        public int[] bonuses = new int[5];
        public List<int> reserved = new List<int>();
        public List<int> purchased = new List<int>();
        public List<int> nobles = new List<int>();
    }

    private sealed class GameSnapshot
    {
        public int[] bank;
        public int currentPlayer, startingPlayer, playerCount, selectedCardId, selectedMarketLevel;
        public int[] pendingTake;
        public PendingAction pendingAction;
        public bool gameOver, roundEnding;
        public int lastRoundPlayer;
        public int confirmedTurns;
        public string winnerText;
        public List<PlayerState> players;
        public List<int> visibleNobles;
        public List<string> eventLog;
        public List<int>[] decks, market;
    }

    private static readonly string[] TokenAssetNames = { "white", "blue", "green", "red", "black", "gold" };
    private static readonly string[] GemKeys = { "C", "S", "E", "R", "O" };
    private static readonly Color[] GemColors =
    {
        new Color(0.92f, 0.94f, 0.95f), new Color(0.30f, 0.55f, 0.94f),
        new Color(0.30f, 0.76f, 0.45f), new Color(0.91f, 0.26f, 0.24f),
        new Color(0.15f, 0.15f, 0.18f), new Color(0.95f, 0.72f, 0.22f)
    };
    private static readonly Vector4[] SeatRects =
    {
        // Top and bottom rows retain the original board/card sizes.
        // Active boards are horizontally centered within each row at game/replay start.
        new Vector4(0.10f, 0.74f, 0.40f, 0.99f),
        new Vector4(0.60f, 0.74f, 0.90f, 0.99f),
        new Vector4(0.60f, 0.01f, 0.90f, 0.26f),
        new Vector4(0.10f, 0.01f, 0.40f, 0.26f)
    };
    private static readonly float[] SeatAngles = { 180f, 180f, 0f, 0f };

    private readonly Dictionary<int, CardRecord> cards = new Dictionary<int, CardRecord>();
    private readonly Dictionary<int, NobleRecord> nobles = new Dictionary<int, NobleRecord>();
    private readonly List<int>[] decks = { new List<int>(), new List<int>(), new List<int>() };
    private readonly List<int>[] market = { new List<int>(), new List<int>(), new List<int>() };
    private readonly List<PlayerState> players = new List<PlayerState>();
    private readonly List<int> visibleNobles = new List<int>();
    private readonly List<string> eventLog = new List<string>();
    private readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();

    private int[] bank = new int[6];
    private int currentPlayer;
    private int startingPlayer = -1;
    private int playerCount;
    private int configuredPlayerCount = 2;
    private int selectedCardId = -1;
    private int selectedMarketLevel = -1;
    private int[] pendingTake = new int[5];
    private PendingAction pendingAction;
    private bool blindLocked;
    private readonly int[] blindReturnedTokens = new int[6];
    private int blindLevel = -1;
    private bool gameOver;
    private bool gameStarted;
    private bool roundEnding;
    private int lastRoundPlayer = -1;
    private string winnerText = "";
    private int confirmedTurns;
    private GameSnapshot undoSnapshot;
    private GameSnapshot previewSnapshot;
    private bool previewApplied;
    private int previewRefillLevel = -1;
    private int previewRefillIndex = -1;

    private Font uiFont;
    private Material uiMaterial;
    private Canvas canvas;
    private RectTransform root;
    private Transform bankContent;
    private Transform nobleContent;
    private readonly Transform[] marketContent = new Transform[3];
    private RectTransform centralBoardRoot;
    private RectTransform chipsBoardRoot;
    private readonly List<TabletopBoardGesture> tableBoards = new List<TabletopBoardGesture>();
    private readonly Text[] deckCounts = new Text[3];
    private readonly Button[] bankButtons = new Button[6];
    private readonly Image[] bankCoins = new Image[6];
    private readonly TabletopTokenPulse[] bankPulses = new TabletopTokenPulse[6];
    private readonly Text[] bankAmounts = new Text[6];
    private readonly List<Image>[] bankStackLayers = new List<Image>[6];
    private readonly int[] bankDisplayCounts = new int[6];
    private readonly Text[,] playerTokenCounts = new Text[4, 6];
    private readonly Button[,] playerTokenButtons = new Button[4, 6];
    private readonly Image[,] playerCoins = new Image[4, 6];
    private readonly TabletopTokenPulse[,] playerPulses = new TabletopTokenPulse[4, 6];
    private readonly List<Image>[,] playerStackLayers = new List<Image>[4, 6];
    private readonly int[,] playerDisplayCounts = new int[4, 6];
    private readonly int[] playerDisplayTotals = new int[4];
    private readonly Text[] playerGemTotals = new Text[4];
    private readonly Text[,] playerBonusCounts = new Text[4, 5];
    private readonly Image[,] playerPurchasedCards = new Image[4, 5];
    private readonly TabletopLongPress[,] playerCardHolds = new TabletopLongPress[4, 5];
    private readonly Text[] playerScores = new Text[4];
    private readonly Image[] playerStartingMarkers = new Image[4];
    private readonly Transform[] playerReservedContent = new Transform[4];
    private readonly Button[] reservedVisibilityButtons = new Button[4];
    private readonly bool[] reservedVisible = new bool[4];
    private readonly Button[] playerUndo = new Button[4];
    private readonly Button[] playerConfirm = new Button[4];
    private TabletopMotion motions;
    private GameObject cardContext;
    private int[] paymentPreview;
    private int paymentShortfall;
    private bool paymentApplied;
    private bool AnimationBusy { get { return motions != null && motions.IsBusy; } }
    private readonly GameObject[] playerSeatPanels = new GameObject[4];
    private readonly Image[] playerSeatBackgrounds = new Image[4];
    private readonly TabletopBoardPulse[] playerSeatPulses = new TabletopBoardPulse[4];
    private readonly Text[] playerSeatHeaders = new Text[4];
    private readonly Transform[] playerNobleContent = new Transform[4];
    private GameObject startScreen;
    private Text startPrompt;
    private Button startGameButton;
    private Button settingsButton;
    private GameObject settingsPopup;
    private Button settingsUndoButton;
    private bool SettingsOpen { get { return settingsPopup != null && settingsPopup.activeSelf; } }
    private GameObject purchasedDetailsPopup;
    private RectTransform purchasedDetailsDialog;
    private Text purchasedDetailsTitle;
    private Transform purchasedDetailsContent;
    private readonly List<TabletopFloatingCard> purchasedDetailCards = new List<TabletopFloatingCard>();
    private Vector2 purchasedDetailsSource;
    private bool purchasedDetailsClosing;
    private bool PurchasedDetailsOpen { get { return purchasedDetailsPopup != null && purchasedDetailsPopup.activeSelf; } }
    // Floating card inspection leaves the table interactive. Settings, history
    // overlays and read-only replay suspend live game input.
    private bool ModalOpen { get { return SettingsOpen || HistoryModalOpen || isReplaying; } }

    private void Awake()
    {
        Application.targetFrameRate = 60;
        Input.multiTouchEnabled = true;
        Input.simulateMouseWithTouches = false;
        if (Application.platform == RuntimePlatform.WindowsPlayer)
            Screen.SetResolution(3840, 2160, FullScreenMode.FullScreenWindow, Screen.currentResolution.refreshRateRatio);
        else if (Application.platform == RuntimePlatform.Android)
        {
            Screen.orientation = ScreenOrientation.LandscapeLeft;
            Screen.fullScreen = true;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
        }
        LoadCatalogues();
        BuildInterface();
    }

    private void LoadCatalogues()
    {
        var cardText = Resources.Load<TextAsset>("Splendor/data/carddb");
        var nobleText = Resources.Load<TextAsset>("Splendor/data/nobledb");
        if (cardText == null || nobleText == null)
        {
            Debug.LogError("Splendor data files were not found under Assets/Resources/Splendor.");
            return;
        }

        foreach (var entry in ReadCatalogue<CardRecord>(cardText))
        {
            var card = entry.Value;
            card.id = entry.Key;
            cards[card.id] = card;
            decks[Mathf.Clamp(card.lvl - 1, 0, 2)].Add(card.id);
        }
        foreach (var entry in ReadCatalogue<NobleRecord>(nobleText))
        {
            entry.Value.id = entry.Key;
            nobles[entry.Key] = entry.Value;
        }
    }

    // BGA catalogues contain numeric keys with flat JSON objects. Deserialize each
    // original record directly, keeping one data source for the game and gallery.
    private static IEnumerable<KeyValuePair<int, T>> ReadCatalogue<T>(TextAsset asset)
    {
        var entries = Regex.Matches(asset.text, "\"([0-9]+)\"\\s*:\\s*(\\{[^{}]*\\})");
        if (entries.Count == 0) throw new InvalidOperationException("Empty catalogue: " + asset.name);
        foreach (Match entry in entries)
            yield return new KeyValuePair<int, T>(int.Parse(entry.Groups[1].Value),
                JsonUtility.FromJson<T>(entry.Groups[2].Value));
    }

    private void BuildInterface()
    {
        if (FindObjectOfType<EventSystem>() == null)
        {
            var eventSystem = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            DontDestroyOnLoad(eventSystem);
        }
        uiFont = Resources.Load<Font>("Splendor/fonts/ChineseUI");
        if (uiFont == null) uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var uiShader = Shader.Find("Splendor/UI");
        if (uiShader == null) uiShader = Shader.Find("UI/Default");
        uiMaterial = Resources.Load<Material>("Splendor/SplendorUI");
        if (uiMaterial == null) uiMaterial = new Material(uiShader) { name = "Splendor UI Material" };
        var canvasObject = new GameObject("SplendorCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        // Keep TableSurface at 1920x1080 logical units even when the editor or
        // an Android device has a different aspect ratio; font sizes stay valid.
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        var canvasRoot = canvasObject.GetComponent<RectTransform>();
        var background = CreateAssetImage("Background", canvasRoot, "Splendor/original/img/bg2");
        var backdropFit = background.gameObject.AddComponent<AspectRatioFitter>();
        backdropFit.aspectRatio = (float)background.sprite.texture.width / background.sprite.texture.height;
        backdropFit.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
        var scrim = CreateImage("TableScrim", canvasRoot, new Color(0.04f, 0.03f, 0.05f, 0.16f));
        Stretch(scrim.rectTransform);
        root = (RectTransform)CreateContainer("TableSurface", canvasRoot);
        var tableFit = root.gameObject.AddComponent<AspectRatioFitter>();
        tableFit.aspectRatio = 16f / 9f;
        tableFit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        Canvas.ForceUpdateCanvases();

        centralBoardRoot = CreateTableBoard("CentralBoard", new Vector4(0.348f, 0.165f, 0.725f, 0.835f), false, 0f, PublicBoardScale);
        nobleContent = CreateContainer("NobleContent", centralBoardRoot);
        SetRect((RectTransform)nobleContent, 0.02f, 0.835f, 0.98f, 0.965f);
        var nobleGrid = nobleContent.gameObject.AddComponent<GridLayoutGroup>();
        nobleGrid.cellSize = new Vector2(84, 84);
        nobleGrid.spacing = new Vector2(16, 0);
        nobleGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        nobleGrid.constraintCount = 5;
        nobleGrid.childAlignment = TextAnchor.MiddleCenter;
        for (var level = 0; level < 3; level++)
        {
            // Level III above II above I, with a deck on the left, as on BGA.
            var yBottom = 0.02f + level * 0.272f;
            var row = CreateContainer("MarketLevel" + (level + 1), centralBoardRoot);
            SetRect((RectTransform)row, 0.018f, yBottom, 0.982f, yBottom + 0.258f);
            var capturedLevel = level;
            var deckButton = CreateButton("DeckButton" + level, row, "", 14, new Color(0.14f, 0.13f, 0.15f), () => DrawBlind(capturedLevel));
            SetRect(deckButton.GetComponent<RectTransform>(), 0f, 0.08f, 0.174f, 0.94f);
            deckButton.gameObject.AddComponent<TabletopBoardGesture>().ConfigureRelay(centralBoardRoot.GetComponent<TabletopBoardGesture>());
            var back = CreateAssetImage("Deck" + level, deckButton.transform, "Splendor/card_backs/base_" + (level + 1));
            back.preserveAspect = true;
            deckCounts[level] = CreateCountBadge("DeckCount" + level, deckButton.transform, 32f);
            marketContent[level] = CreateContainer("MarketContent" + level, row);
            SetRect((RectTransform)marketContent[level], 0.208f, 0.01f, 1f, 0.99f);
            var grid = marketContent[level].gameObject.AddComponent<GridLayoutGroup>();
            // BGA uses a 120x160 face; PNG includes its two-pixel border (124x164).
            grid.cellSize = new Vector2(124, 164);
            grid.spacing = new Vector2(14, 0);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 4;
            grid.childAlignment = TextAnchor.MiddleCenter;
        }

        chipsBoardRoot = CreateTableBoard("ChipsBoard", new Vector4(0.333f, 0.24f, 0.408f, 0.76f), false, 0f, PublicBoardScale);
        bankContent = CreateContainer("BankContent", chipsBoardRoot);
        SetRect((RectTransform)bankContent, 0.03f, 0.02f, 0.97f, 0.98f);
        BuildPlayerSeats();
        ConfigureBoardCollisions();
        var motionLayer = (RectTransform)CreateContainer("MotionLayer", root);
        Stretch(motionLayer);
        motions = motionLayer.gameObject.AddComponent<TabletopMotion>();
        motions.Configure(uiMaterial);
        motions.Settled += () =>
        {
            foreach (var board in tableBoards) board.SetInputSuspended(ModalOpen);
            RefreshActionText();
        };
        BuildStartScreen(root);
        BuildSettings(root);
        BuildPurchasedDetails(root);
        BuildHistoryUi(root);
        BuildFinalScoreUi(root);
    }

    private RectTransform CreateTableBoard(string name, Vector4 bounds, bool rotate, float angle, float scale = 1f)
    {
        var panel = CreatePanel(name, root, new Color(0.23f, 0.22f, 0.24f, 0.90f));
        SetRect(panel, bounds.x, bounds.y, bounds.z, bounds.w);
        panel.transform.localScale = Vector3.one * scale;
        panel.GetComponent<Image>().raycastTarget = true;
        var outline = panel.AddComponent<Outline>();
        outline.effectColor = new Color(0.77f, 0.63f, 0.33f, 0.8f);
        outline.effectDistance = new Vector2(1.5f, -1.5f);
        var gesture = panel.AddComponent<TabletopBoardGesture>();
        gesture.Configure(rotate, angle);
        tableBoards.Add(gesture);
        return panel.GetComponent<RectTransform>();
    }

    private Image CreateAssetImage(string name, Transform parent, string path)
    {
        var image = CreateImage(name, parent, Color.white);
        var texture = LoadTexture(path);
        if (texture != null) image.sprite = MakeSprite(path, texture);
        Stretch(image.rectTransform);
        image.preserveAspect = true;
        return image;
    }

    private void BuildPlayerSeats()
    {
        for (var seat = 0; seat < playerSeatPanels.Length; seat++)
        {
            var capturedSeat = seat;
            var rect = CreateTableBoard("PlayerSeat" + seat, SeatRects[seat], true, SeatAngles[seat]);
            var panel = rect.gameObject;
            var gesture = panel.GetComponent<TabletopBoardGesture>();
            playerSeatPanels[seat] = panel;
            playerSeatBackgrounds[seat] = panel.GetComponent<Image>();
            var boardOutline = panel.GetComponent<Outline>();
            playerSeatPulses[seat] = panel.AddComponent<TabletopBoardPulse>();
            playerSeatPulses[seat].Configure(boardOutline);
            playerSeatHeaders[seat] = CreateText("PlayerSeatHeader" + seat, rect, "", 21, Color.white, TextAnchor.MiddleLeft);
            SetRect(playerSeatHeaders[seat].rectTransform, 0.11f, 0.875f, 0.44f, 0.995f);
            playerSeatHeaders[seat].fontSize = 18;
            playerStartingMarkers[seat] = CreateAssetImage("StartingPlayerDiamond" + seat, rect, "Splendor/original/img/fp_token");
            SetRect(playerStartingMarkers[seat].rectTransform, 0.025f, 0.875f, 0.10f, 0.995f);
            playerStartingMarkers[seat].raycastTarget = false;
            playerStartingMarkers[seat].gameObject.SetActive(false);
            playerUndo[seat] = CreateButton("PlayerUndo" + seat, rect, "\u64a4\u9500", 15,
                new Color(0.36f, 0.29f, 0.20f), () => { if (GetPlayerAtSeat(capturedSeat) == currentPlayer) CancelCurrentAction(); });
            SetRect(playerUndo[seat].GetComponent<RectTransform>(), 0.45f, 0.875f, 0.62f, 0.995f);
            playerUndo[seat].gameObject.AddComponent<TabletopBoardGesture>().ConfigureRelay(gesture);
            playerConfirm[seat] = CreateButton("PlayerConfirm" + seat, rect, "\u786e\u8ba4", 15,
                new Color(0.19f, 0.42f, 0.31f), () => { if (GetPlayerAtSeat(capturedSeat) == currentPlayer) ConfirmPending(); });
            SetRect(playerConfirm[seat].GetComponent<RectTransform>(), 0.64f, 0.875f, 0.81f, 0.995f);
            playerConfirm[seat].gameObject.AddComponent<TabletopBoardGesture>().ConfigureRelay(gesture);
            playerScores[seat] = CreateText("PlayerScore" + seat, rect, "", 21, new Color(1f, 0.85f, 0.40f), TextAnchor.MiddleRight);
            SetRect(playerScores[seat].rectTransform, 0.82f, 0.875f, 0.98f, 0.995f);
            for (var color = 0; color < 6; color++)
            {
                var capturedColor = color;
                var x = 0.025f + color * 0.137f;
                var column = CreatePanel("Resource" + color, rect, new Color(0f, 0f, 0f, 0.18f));
                SetRect(column, x, 0.50f, x + 0.13f, 0.87f);
                if (color < 5)
                {
                    var miniCard = CreatePanel("DiscountCard", column.transform, new Color(GemColors[color].r, GemColors[color].g, GemColors[color].b, 0.55f));
                    SetRect(miniCard, 0.28f, 0.50f, 0.72f, 0.97f);
                    var gem = CreateAssetImage("Gem", miniCard.transform, "Splendor/sprites/gems/" + TokenAssetNames[color]);
                    SetRect(gem.rectTransform, 0.04f, 0.38f, 0.60f, 0.96f);
                    playerPurchasedCards[seat, color] = miniCard.GetComponent<Image>();
                    playerPurchasedCards[seat, color].raycastTarget = true;
                    playerBonusCounts[seat, color] = CreateText("BonusCount" + color, miniCard.transform, "0", 20, Color.white, TextAnchor.LowerRight);
                    SetRect(playerBonusCounts[seat, color].rectTransform, 0.30f, 0f, 0.96f, 1f);
                    playerCardHolds[seat, color] = miniCard.AddComponent<TabletopLongPress>();
                    playerCardHolds[seat, color].Configure(() => ShowPurchasedDetails(capturedSeat, capturedColor), ClosePurchasedDetails);
                    miniCard.AddComponent<TabletopBoardGesture>().ConfigureRelay(gesture);
                }
                else
                {
                    var goldLabel = CreateText("GoldLabel", column.transform, "黄金", 14, new Color(1f, 0.85f, 0.40f), TextAnchor.MiddleCenter);
                    SetRect(goldLabel.rectTransform, 0f, 0.52f, 1f, 0.94f);
                }
                var pile = CreateContainer("PlayerTokenPile" + color, column.transform);
                SetRect((RectTransform)pile, 0f, 0.015f, 1f, 0.50f);
                var coin = CreateAssetImage("PlayerCoin" + color, pile, "Splendor/sprites/tokens/" + TokenAssetNames[color]);
                SetRect(coin.rectTransform, 0.14f, 0.28f, 0.96f, 0.96f);
                playerCoins[seat, color] = coin;
                playerPulses[seat, color] = CreateTokenGlow(coin, 0.68f);
                playerStackLayers[seat, color] = new List<Image>();
                coin.raycastTarget = true;
                var tokenButton = coin.gameObject.AddComponent<Button>();
                tokenButton.targetGraphic = coin;
                tokenButton.transition = Selectable.Transition.None;
                tokenButton.onClick.AddListener(() => ReturnPlayerGem(capturedSeat, capturedColor));
                tokenButton.gameObject.AddComponent<TabletopBoardGesture>().ConfigureRelay(gesture);
                playerTokenButtons[seat, color] = tokenButton;
                playerTokenCounts[seat, color] = CreateCountBadge("TokenCount" + color, pile, 20f, 15, 2f);
            }
            var gemTotalPlate = new GameObject("PlayerGemTotalBadge" + seat, typeof(RectTransform), typeof(TabletopRoundedRectGraphic));
            gemTotalPlate.transform.SetParent(rect, false);
            SetRect(gemTotalPlate, 0.855f, 0.50f, 0.985f, 0.87f);
            var roundedPlate = gemTotalPlate.GetComponent<TabletopRoundedRectGraphic>();
            roundedPlate.material = uiMaterial;
            roundedPlate.color = new Color(0.20f, 0.19f, 0.17f, 0.98f);
            roundedPlate.cornerRadius = 14f;
            roundedPlate.raycastTarget = false;
            var gemTotalOutline = gemTotalPlate.AddComponent<Outline>();
            gemTotalOutline.effectColor = new Color(0.91f, 0.73f, 0.36f, 0.98f);
            gemTotalOutline.effectDistance = new Vector2(2f, -2f);
            var gemTotalShadow = gemTotalPlate.AddComponent<Shadow>();
            gemTotalShadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
            gemTotalShadow.effectDistance = new Vector2(3f, -3f);
            playerGemTotals[seat] = CreateText("PlayerGemTotal" + seat, gemTotalPlate.transform, "0\n/10", 27, new Color(1f, 0.91f, 0.68f), TextAnchor.MiddleCenter);
            Stretch(playerGemTotals[seat].rectTransform);
            playerGemTotals[seat].fontStyle = FontStyle.Bold;
            playerReservedContent[seat] = BuildCardTray("PlayerReservedViewport" + seat, rect, gesture, new Vector4(0.095f, 0.04f, 0.69f, 0.48f), false);
            var reservedRect = (RectTransform)playerReservedContent[seat].parent;
            reservedRect.anchorMax = reservedRect.anchorMin;
            reservedRect.pivot = Vector2.zero;
            reservedRect.anchoredPosition = Vector2.zero;
            // Three public-sized cards, two five-pixel gaps, and the tray's padding.
            reservedRect.sizeDelta = new Vector2(PlayerCardSize.x * 3f + 18f, PlayerCardSize.y + 4f);
            playerNobleContent[seat] = BuildCardTray("PlayerNoblesViewport" + seat, rect, gesture, new Vector4(0.095f, 0.04f, 0.975f, 0.04f));
            var nobleRect = (RectTransform)playerNobleContent[seat].parent;
            nobleRect.offsetMin = new Vector2(reservedRect.sizeDelta.x + 8f, 0f);
            nobleRect.offsetMax = new Vector2(0f, reservedRect.sizeDelta.y);
            reservedVisibilityButtons[seat] = CreateButton("ReservedVisibility" + seat, rect, "显\n示", 16,
                new Color(0.20f, 0.36f, 0.34f), () => ToggleReservedVisibility(capturedSeat));
            SetRect(reservedVisibilityButtons[seat].GetComponent<RectTransform>(), 0.025f, 0.14f, 0.085f, 0.38f);
            reservedVisibilityButtons[seat].gameObject.AddComponent<TabletopBoardGesture>().ConfigureRelay(gesture);
            panel.SetActive(false);
        }
    }

    private Transform BuildCardTray(string name, Transform parent, TabletopBoardGesture gesture, Vector4 bounds, bool horizontal = true)
    {
        // Stencil masks follow arbitrary seat rotations; RectMask2D assumes
        // unrotated canvas corners and clips the 180-degree player's cards away.
        var viewport = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Mask), typeof(ScrollRect));
        viewport.transform.SetParent(parent, false);
        var rect = viewport.GetComponent<RectTransform>();
        SetRect(rect, bounds.x, bounds.y, bounds.z, bounds.w);
        var image = viewport.GetComponent<Image>();
        image.material = uiMaterial;
        image.color = new Color(0f, 0f, 0f, 0.20f);
        var content = (RectTransform)CreateContainer(name + "Content", rect);
        content.anchorMin = Vector2.zero; content.anchorMax = horizontal ? new Vector2(0f, 1f) : Vector2.one;
        content.pivot = new Vector2(0f, 0.5f); content.sizeDelta = Vector2.zero;
        if (horizontal)
        {
            var layout = content.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 5f; layout.padding = new RectOffset(4, 4, 2, 2);
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = false; layout.childControlHeight = false;
            layout.childForceExpandWidth = false; layout.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        }
        var scroll = viewport.GetComponent<ScrollRect>();
        scroll.content = content; scroll.viewport = rect;
        scroll.horizontal = horizontal; scroll.vertical = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 35f;
        viewport.AddComponent<TabletopBoardGesture>().ConfigureRelay(gesture);
        return content;
    }

    private void ConfigureBoardCollisions()
    {
        var regions = tableBoards.Select(b => b.GetComponent<RectTransform>()).ToList();
        foreach (var board in tableBoards) board.SetBlockers(regions);
    }

    private void ResetTableLayout()
    {
        LayoutPlayerRows();
        foreach (var board in tableBoards) board.ResetLayout();
    }

    private void LayoutPlayerRows()
    {
        // Keep player and reserved-visibility indices stable across existing replays.
        // In a three-player game the clockwise order is top, bottom-right, bottom-left.
        var rows = new[] { playerCount == 4 ? new[] { 0, 1 } : new[] { 0 },
            playerCount == 3 ? new[] { 2, 1 } : new[] { 3, 2 } };
        for (var row = 0; row < rows.Length; row++)
        {
            var seats = rows[row].Where(seat => GetPlayerAtSeat(seat) >= 0).ToArray();
            var bounds = SeatRects[row == 0 ? 0 : 2];
            var halfWidth = (bounds.z - bounds.x) * 0.5f;
            for (var column = 0; column < seats.Length; column++)
            {
                var seat = seats[column];
                var panel = playerSeatPanels[seat];
                var centerX = (column + 0.5f) / seats.Length;
                SetRect(panel.GetComponent<RectTransform>(), centerX - halfWidth, bounds.y, centerX + halfWidth, bounds.w);
                panel.GetComponent<TabletopBoardGesture>().SetDefaultRotation(row == 0 ? 180f : 0f);
            }
        }
    }

    private void BuildSettings(Transform parent)
    {
        settingsButton = CreateButton("SettingsButton", parent, "", 27,
            new Color(0.20f, 0.18f, 0.16f), ToggleSettings);
        var buttonRect = settingsButton.GetComponent<RectTransform>();
        buttonRect.anchorMin = buttonRect.anchorMax = buttonRect.pivot = Vector2.zero;
        buttonRect.anchoredPosition = new Vector2(22f, 18f);
        buttonRect.sizeDelta = new Vector2(76f, 76f);
        var iconObject = new GameObject("SettingsGearIcon", typeof(RectTransform), typeof(TabletopGearIcon));
        iconObject.transform.SetParent(settingsButton.transform, false);
        var icon = iconObject.GetComponent<TabletopGearIcon>();
        icon.material = uiMaterial;
        icon.color = new Color(1f, 0.86f, 0.50f);
        icon.raycastTarget = false;
        icon.rectTransform.anchorMin = icon.rectTransform.anchorMax = icon.rectTransform.pivot = new Vector2(0.5f, 0.5f);
        icon.rectTransform.anchoredPosition = Vector2.zero;
        icon.rectTransform.sizeDelta = new Vector2(46f, 46f);
        settingsButton.gameObject.SetActive(false);

        settingsPopup = CreatePanel("SettingsPopup", parent, new Color(0f, 0f, 0f, 0.58f));
        Stretch(settingsPopup.GetComponent<RectTransform>());
        settingsPopup.GetComponent<Image>().raycastTarget = true;
        var dialog = CreatePanel("SettingsDialog", settingsPopup.transform, new Color(0.08f, 0.075f, 0.07f, 0.98f));
        SetRect(dialog, 0.36f, 0.30f, 0.64f, 0.70f);
        dialog.GetComponent<Image>().raycastTarget = true;
        var outline = dialog.AddComponent<Outline>();
        outline.effectColor = new Color(0.87f, 0.69f, 0.30f, 0.95f);
        outline.effectDistance = new Vector2(3f, -3f);
        var title = CreateText("SettingsTitle", dialog.transform, "游戏设置", 25,
            new Color(1f, 0.86f, 0.50f), TextAnchor.MiddleCenter);
        SetRect(title.rectTransform, 0.08f, 0.78f, 0.92f, 0.96f);
        var returnButton = CreateButton("SettingsReturn", dialog.transform, "返回", 19,
            new Color(0.22f, 0.40f, 0.34f), CloseSettings);
        SetRect(returnButton.GetComponent<RectTransform>(), 0.14f, 0.54f, 0.86f, 0.70f);
        settingsUndoButton = CreateButton("SettingsUndo", dialog.transform, "撤销上一步", 19,
            new Color(0.38f, 0.30f, 0.18f), CancelOrUndo);
        SetRect(settingsUndoButton.GetComponent<RectTransform>(), 0.14f, 0.35f, 0.86f, 0.51f);
        var quit = CreateButton("SettingsQuit", dialog.transform, "返回主页", 19,
            new Color(0.42f, 0.18f, 0.18f), ShowStartScreen);
        SetRect(quit.GetComponent<RectTransform>(), 0.14f, 0.16f, 0.86f, 0.32f);
        var close = CreateButton("SettingsClose", dialog.transform, "X", 18, new Color(0.30f, 0.27f, 0.22f), CloseSettings);
        SetRect(close.GetComponent<RectTransform>(), 0.87f, 0.82f, 0.98f, 0.97f);
        settingsPopup.SetActive(false);
    }

    private void ToggleSettings()
    {
        if (!gameStarted || PurchasedDetailsOpen || isReplaying || HistoryModalOpen) return;
        motions.CompleteImmediately();
        ClearCardContext();
        if (SettingsOpen) { CloseSettings(); return; }
        foreach (var board in tableBoards) board.SetInputSuspended(true);
        settingsPopup.SetActive(true);
        settingsUndoButton.interactable = CanUndoCurrentAction || (!blindLocked && undoSnapshot != null);
        RefreshActionText();
    }

    private void CloseSettings()
    {
        if (settingsPopup != null) settingsPopup.SetActive(false);
        foreach (var board in tableBoards) board.SetInputSuspended(ModalOpen);
        if (gameStarted && !ModalOpen && !previewApplied && !blindLocked && (selectedCardId >= 0 || blindLevel >= 0)) ShowCardContext();
        RefreshActionText();
    }

    private void BuildPurchasedDetails(Transform parent)
    {
        purchasedDetailsPopup = new GameObject("PurchasedDetailsPopup", typeof(RectTransform));
        purchasedDetailsPopup.transform.SetParent(parent, false);
        purchasedDetailsDialog = CreateContainer("PurchasedDetailsDialog", purchasedDetailsPopup.transform) as RectTransform;
        Stretch(purchasedDetailsDialog);
        purchasedDetailsTitle = CreateText("PurchasedDetailsTitle", purchasedDetailsDialog, "", 1, Color.clear, TextAnchor.MiddleCenter);
        purchasedDetailsTitle.gameObject.SetActive(false);
        var content = (RectTransform)CreateContainer("PurchasedDetailsContent", purchasedDetailsDialog);
        Stretch(content);
        purchasedDetailsContent = content;
        purchasedDetailsPopup.SetActive(false);
    }

    private void ShowPurchasedDetails(int seat, int color)
    {
        if (!gameStarted || ModalOpen || AnimationBusy || PurchasedDetailsOpen || purchasedDetailsClosing) return;
        var playerIndex = GetPlayerAtSeat(seat);
        if (playerIndex < 0 || color < 0 || color >= 5) return;
        var player = players[playerIndex];
        var owned = player.purchased.Where(id => cards.TryGetValue(id, out var card) && card.type == color).ToArray();
        if (owned.Length == 0) return;
        ClearCardContext();
        Clear(purchasedDetailsContent);
        purchasedDetailCards.Clear();
        purchasedDetailsPopup.transform.SetParent(root, false);
        var popupRect = purchasedDetailsPopup.GetComponent<RectTransform>();
        Stretch(popupRect);
        purchasedDetailsDialog.localRotation = Quaternion.identity;
        purchasedDetailsPopup.SetActive(true);
        Canvas.ForceUpdateCanvases();
        var source = playerPurchasedCards[seat, color].rectTransform;
        var sourceScreen = RectTransformUtility.WorldToScreenPoint(null, source.TransformPoint(source.rect.center));
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, sourceScreen, null, out purchasedDetailsSource);
        var columns = owned.Length;
        var rows = 1;
        var stripWidth = columns * PlayerCardSize.x + (columns - 1) * 10f;
        var stripHeight = rows * PlayerCardSize.y + (rows - 1) * 10f;
        var rootBounds = root.rect;
        var boardTransform = playerSeatPanels[seat].GetComponent<RectTransform>();
        var rowAxis = (Vector2)root.InverseTransformVector(boardTransform.TransformVector(Vector3.right)).normalized;
        var aboveAxis = (Vector2)root.InverseTransformVector(boardTransform.TransformVector(Vector3.up)).normalized;
        var center = purchasedDetailsSource + aboveAxis * (source.rect.height * 0.5f + stripHeight * 0.5f + 18f);
        center.x = Mathf.Clamp(center.x, rootBounds.xMin + stripWidth * 0.5f, rootBounds.xMax - stripWidth * 0.5f);
        center.y = Mathf.Clamp(center.y, rootBounds.yMin + stripHeight * 0.5f, rootBounds.yMax - stripHeight * 0.5f);
        for (var index = 0; index < owned.Length; index++)
        {
            var row = index / columns;
            var column = index % columns;
            var destination = center + rowAxis * ((column - (columns - 1) * 0.5f) * (PlayerCardSize.x + 10f))
                + aboveAxis * (((rows - 1) * 0.5f - row) * (PlayerCardSize.y + 10f));
            var image = CreateAssetImage("PurchasedDetailsCard" + owned[index], purchasedDetailsContent,
                "Splendor/cards/" + owned[index].ToString("000"));
            image.rectTransform.anchorMin = image.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            image.rectTransform.pivot = new Vector2(0.5f, 0.5f);
            image.rectTransform.sizeDelta = PlayerCardSize;
            var motion = image.gameObject.AddComponent<TabletopFloatingCard>();
            motion.Configure(purchasedDetailsSource, destination, PlayerCardSize, index * 0.035f);
            image.rectTransform.localRotation = playerSeatPanels[seat].transform.localRotation;
            purchasedDetailCards.Add(motion);
        }
        RefreshActionText();
    }

    private void ClosePurchasedDetails()
    {
        if (!PurchasedDetailsOpen || purchasedDetailsClosing) return;
        purchasedDetailsClosing = true;
        var remaining = purchasedDetailCards.Count;
        if (remaining == 0) { FinishPurchasedDetailsClose(); return; }
        Action done = () =>
        {
            remaining--;
            if (remaining == 0) FinishPurchasedDetailsClose();
        };
        foreach (var card in purchasedDetailCards)
            if (card != null) card.RetractTo(purchasedDetailsSource, done);
            else done();
    }

    private void FinishPurchasedDetailsClose()
    {
        purchasedDetailsClosing = false;
        purchasedDetailCards.Clear();
        purchasedDetailsPopup.SetActive(false);
        Clear(purchasedDetailsContent);
        purchasedDetailsPopup.transform.SetParent(root, false);
        foreach (var board in tableBoards) board.SetInputSuspended(ModalOpen || AnimationBusy);
        if (gameStarted && !ModalOpen && !previewApplied && !blindLocked && (selectedCardId >= 0 || blindLevel >= 0)) ShowCardContext();
        RefreshActionText();
    }

    private void OnApplicationFocus(bool focused) { if (!focused) ClosePurchasedDetails(); }
    private void OnApplicationPause(bool paused) { if (paused) ClosePurchasedDetails(); }

    private void QuitGame()
    {
        CloseSettings();
        Application.Quit();
    }

    private void SaveUndoState()
    {
        undoSnapshot = CaptureState();
    }

    private GameSnapshot CaptureState()
    {
        return new GameSnapshot
        {
            bank = (int[])bank.Clone(), currentPlayer = currentPlayer, startingPlayer = startingPlayer, playerCount = playerCount,
            selectedCardId = selectedCardId, selectedMarketLevel = selectedMarketLevel,
            pendingTake = (int[])pendingTake.Clone(), pendingAction = pendingAction, gameOver = gameOver, roundEnding = roundEnding,
            lastRoundPlayer = lastRoundPlayer, confirmedTurns = confirmedTurns, winnerText = winnerText,
            players = players.Select(ClonePlayer).ToList(), visibleNobles = new List<int>(visibleNobles),
            eventLog = new List<string>(eventLog), decks = CloneLists(decks), market = CloneLists(market)
        };
    }

    private void UndoLastAction()
    {
        motions.CompleteImmediately();
        if (blindLocked || undoSnapshot == null || !gameStarted) { CloseSettings(); return; }
        var state = undoSnapshot;
        RestoreState(state);
        undoSnapshot = null;
        CloseSettings();
        RefreshAll();
        RecordReplayFrame("撤销已确认回合");
    }

    private void RestoreState(GameSnapshot state)
    {
        ClosePurchasedDetails();
        ClearCardContext();
        blindLocked = false; blindLevel = -1;
        ClearPreviewState();
        bank = (int[])state.bank.Clone(); currentPlayer = state.currentPlayer; startingPlayer = state.startingPlayer; playerCount = state.playerCount;
        selectedCardId = state.selectedCardId; selectedMarketLevel = state.selectedMarketLevel;
        pendingTake = (int[])state.pendingTake.Clone(); pendingAction = state.pendingAction; gameOver = state.gameOver; roundEnding = state.roundEnding;
        lastRoundPlayer = state.lastRoundPlayer; confirmedTurns = state.confirmedTurns; winnerText = state.winnerText;
        ResetFinalScoreUi();
        players.Clear(); players.AddRange(state.players.Select(ClonePlayer));
        visibleNobles.Clear(); visibleNobles.AddRange(state.visibleNobles);
        eventLog.Clear(); eventLog.AddRange(state.eventLog);
        CopyLists(decks, state.decks); CopyLists(market, state.market);
    }

    private void BeginPreview()
    {
        if (previewSnapshot != null || blindLocked) return;
        previewSnapshot = CaptureState();
        // The rollback boundary is the start of this turn's action, before a
        // card was highlighted or any chips were moved into the live preview.
        previewSnapshot.selectedCardId = -1; previewSnapshot.selectedMarketLevel = -1;
        previewSnapshot.pendingAction = PendingAction.None;
        previewSnapshot.pendingTake = new int[5];
    }

    private void ClearPreviewState()
    {
        ClearPaymentPreview();
        Array.Clear(blindReturnedTokens, 0, blindReturnedTokens.Length);
        previewSnapshot = null; previewApplied = false;
        previewRefillLevel = -1; previewRefillIndex = -1;
    }

    private static PlayerState ClonePlayer(PlayerState source)
    {
        return new PlayerState { name = source.name, points = source.points, tokens = (int[])source.tokens.Clone(),
            bonuses = (int[])source.bonuses.Clone(), reserved = new List<int>(source.reserved),
            purchased = new List<int>(source.purchased), nobles = new List<int>(source.nobles) };
    }

    private static List<int>[] CloneLists(List<int>[] source)
    {
        return source.Select(list => new List<int>(list)).ToArray();
    }

    private static void CopyLists(List<int>[] target, List<int>[] source)
    {
        for (var i = 0; i < target.Length; i++) { target[i].Clear(); target[i].AddRange(source[i]); }
    }

    private void BuildStartScreen(Transform parent)
    {
        var overlay = CreatePanel("StartScreen", parent, Color.white);
        Stretch(overlay.GetComponent<RectTransform>());
        overlay.GetComponent<Image>().raycastTarget = true;
        overlay.GetComponent<Image>().color = Color.clear;
        var background = CreateAssetImage("StartBackground", overlay.transform, "Splendor/original/img/bg2");
        var fit = background.gameObject.AddComponent<AspectRatioFitter>();
        fit.aspectRatio = (float)background.sprite.texture.width / background.sprite.texture.height;
        fit.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
        startScreen = overlay;
        var scrim = CreateImage("StartScrim", overlay.transform, new Color(0.015f, 0.035f, 0.04f, 0.62f));
        Stretch(scrim.rectTransform);
        scrim.raycastTarget = true;

        var title = CreateText("StartTitle", overlay.transform, "SPLENDOR", 48, Color.white, TextAnchor.MiddleCenter);
        title.fontStyle = FontStyle.Bold;
        SetRect(title.rectTransform, 0.25f, 0.60f, 0.75f, 0.73f);
        var subtitle = CreateText("StartSubtitle", overlay.transform, "璀璨宝石", 26, new Color(0.96f, 0.80f, 0.47f), TextAnchor.MiddleCenter);
        SetRect(subtitle.rectTransform, 0.35f, 0.54f, 0.65f, 0.61f);
        startPrompt = CreateText("StartPrompt", overlay.transform, "选择玩家人数：2 人", 18, new Color(0.77f, 0.86f, 0.83f), TextAnchor.MiddleCenter);
        SetRect(startPrompt.rectTransform, 0.35f, 0.45f, 0.65f, 0.52f);

        for (var count = 2; count <= 4; count++)
        {
            var captured = count;
            var button = CreateButton("StartPlayers" + count, overlay.transform, count + " 人", 26,
                new Color(0.19f, 0.39f, 0.31f), () => ConfigurePlayerCount(captured));
            var x = 0.27f + (count - 2) * 0.16f;
            SetRect(button.GetComponent<RectTransform>(), x, 0.31f, x + 0.14f, 0.43f);
        }

        startGameButton = CreateButton("StartGame", overlay.transform, "开始游戏", 22,
            new Color(0.19f, 0.39f, 0.31f), () => NewGame(configuredPlayerCount));
        SetRect(startGameButton.GetComponent<RectTransform>(), 0.39f, 0.20f, 0.61f, 0.28f);
        var rankings = CreateButton("OpenRankings", overlay.transform, "排行榜 / 复盘", 18,
            new Color(0.21f, 0.33f, 0.43f), OpenRankings);
        SetRect(rankings.GetComponent<RectTransform>(), 0.64f, 0.20f, 0.80f, 0.28f);
        var quit = CreateButton("StartQuit", overlay.transform, "关闭游戏", 17,
            new Color(0.42f, 0.18f, 0.18f), QuitGame);
        SetRect(quit.GetComponent<RectTransform>(), 0.42f, 0.12f, 0.58f, 0.18f);
        ConfigurePlayerCount(configuredPlayerCount);
    }

    private void ConfigurePlayerCount(int count)
    {
        configuredPlayerCount = Mathf.Clamp(count, 2, 4);
        if (startPrompt != null) startPrompt.text = "选择玩家人数：" + configuredPlayerCount + " 人，点击开始游戏";
        for (var i = 2; i <= 4; i++)
        {
            var button = GameObject.Find("StartPlayers" + i);
            if (button == null) continue;
            var image = button.GetComponent<Image>();
            image.color = i == configuredPlayerCount
                ? new Color(0.36f, 0.58f, 0.37f, 0.98f)
                : new Color(0.19f, 0.39f, 0.31f, 0.92f);
        }
    }

    private void ShowStartScreen()
    {
        ResetHistoryViews();
        currentMatch = null;
        motions.CompleteImmediately();
        gameStarted = false;
        ClosePurchasedDetails();
        Array.Clear(reservedVisible, 0, reservedVisible.Length);
        startingPlayer = -1;
        players.Clear();
        ClearPreviewState();
        pendingAction = PendingAction.None;
        blindLocked = false; blindLevel = -1; ClearCardContext();
        selectedCardId = -1;
        selectedMarketLevel = -1;
        pendingTake = new int[5];
        foreach (var panel in playerSeatPanels) panel.SetActive(false);
        if (settingsButton != null) settingsButton.gameObject.SetActive(false);
        CloseSettings();
        startScreen.SetActive(true);
    }

    private void NewGame(int count)
    {
        if (cards.Count == 0) return;
        ResetHistoryViews();
        motions.CompleteImmediately();
        gameStarted = false;
        ClosePurchasedDetails();
        ClearPreviewState();
        pendingAction = PendingAction.None;
        blindLocked = false; blindLevel = -1; ClearCardContext();
        playerCount = Mathf.Clamp(count, 2, 4);
        startScreen.SetActive(false);
        settingsButton.gameObject.SetActive(true);
        CloseSettings();
        undoSnapshot = null;
        Array.Clear(reservedVisible, 0, reservedVisible.Length);
        players.Clear();
        for (var i = 0; i < playerCount; i++) players.Add(new PlayerState { name = "玩家 " + (i + 1) });
        for (var i = 0; i < 3; i++)
        {
            decks[i].Clear();
            foreach (var card in cards.Values.Where(c => c.lvl == i + 1)) decks[i].Add(card.id);
            Shuffle(decks[i]);
            market[i].Clear();
            for (var j = 0; j < 4; j++) market[i].Add(DrawCard(i));
        }
        visibleNobles.Clear();
        var nobleIds = nobles.Keys.ToList();
        Shuffle(nobleIds);
        for (var i = 0; i < playerCount + 1 && i < nobleIds.Count; i++) visibleNobles.Add(nobleIds[i]);
        bank = new[] { playerCount == 2 ? 4 : 5, playerCount == 2 ? 4 : 5, playerCount == 2 ? 4 : 5, playerCount == 2 ? 4 : 5, playerCount == 2 ? 4 : 5, 5 };
        startingPlayer = UnityEngine.Random.Range(0, playerCount);
        currentPlayer = startingPlayer;
        selectedCardId = -1;
        selectedMarketLevel = -1;
        pendingTake = new int[5];
        gameOver = false;
        confirmedTurns = 0;
        roundEnding = false;
        lastRoundPlayer = -1;
        winnerText = "";
        eventLog.Clear();
        gameStarted = true;
        AddLog("新游戏开始，" + playerCount + " 位玩家加入。" + players[startingPlayer].name + " 先手。");
        RefreshAll();
        Canvas.ForceUpdateCanvases();
        ResetTableLayout();
        BeginMatchRecording();
    }

    private void ToggleReservedVisibility(int seat)
    {
        if (!gameStarted || ModalOpen || AnimationBusy || seat < 0 || seat >= reservedVisible.Length) return;
        var player = GetPlayerAtSeat(seat);
        if (player < 0 || players[player].reserved.Count == 0) return;
        ClearCardContext();
        reservedVisible[seat] = !reservedVisible[seat];
        if (!reservedVisible[seat] && seat == CurrentSeat() && !previewApplied
            && selectedCardId >= 0 && selectedMarketLevel < 0)
        {
            selectedCardId = -1;
            pendingAction = PendingAction.None;
            ClearPaymentPreview();
        }
        RefreshAll();
        if (!previewApplied && !blindLocked && (selectedCardId >= 0 || blindLevel >= 0)) ShowCardContext();
        RecordReplayFrame(reservedVisible[seat] ? "展示预留牌" : "隐藏预留牌");
    }

    private int DrawCard(int level)
    {
        if (decks[level].Count == 0) return -1;
        var id = decks[level][decks[level].Count - 1];
        decks[level].RemoveAt(decks[level].Count - 1);
        deckCounts[level].text = decks[level].Count.ToString();
        return id;
    }

    private bool CanTakeGem(int color)
    {
        if (color < 0 || color >= 5 || !gameStarted || gameOver || ModalOpen
            || (AnimationBusy && pendingAction != PendingAction.Take) || blindLocked) return false;
        if (previewApplied && pendingAction != PendingAction.Take) return false;
        var total = pendingTake.Sum();
        if (total >= 3 || bank[color] <= 0) return false;
        // Accept only prefixes of a legal three-colour or double-colour action.
        if (pendingTake.Any(count => count >= 2)) return false;
        return pendingTake[color] == 0 || (total == 1 && previewSnapshot != null && previewSnapshot.bank[color] >= 4);
    }

    private void AddPendingGem(Gem gem)
    {
        var color = (int)gem;
        if (!CanTakeGem(color)) return;
        BeginPreview();
        ClearCardContext(); ClearPaymentPreview(); blindLevel = -1;
        selectedCardId = -1; selectedMarketLevel = -1;
        pendingAction = PendingAction.Take;
        FlyToken(color, BankCoin(color), PlayerCoin(CurrentSeat(), color), 0f);
        pendingTake[color]++; bank[color]--; players[currentPlayer].tokens[color]++;
        previewApplied = true;
        FinishPreviewAnimation();
    }

    private bool HasPendingSelection { get { return previewApplied || pendingTake.Sum() > 0 || selectedCardId >= 0 || blindLevel >= 0; } }

    private int CurrentSeat()
    {
        for (var seat = 0; seat < 4; seat++) if (GetPlayerAtSeat(seat) == currentPlayer) return seat;
        return 0;
    }

    private bool CanAfford(CardRecord card)
    {
        PaymentFor(card, out var shortfall);
        return shortfall == 0;
    }

    private bool CanHighlightMarketCard(CardRecord card)
    {
        return gameStarted && players.Count > 0 && !gameOver && !ModalOpen && !AnimationBusy
            && !blindLocked && !previewApplied && selectedCardId < 0 && blindLevel < 0 && CanAfford(card);
    }

    private int[] PaymentFor(CardRecord card, out int shortfall)
    {
        var result = new int[6];
        var player = players[currentPlayer];
        var cost = ParseCost(card.cost);
        for (var color = 0; color < 5; color++)
        {
            var need = Mathf.Max(0, cost[color] - player.bonuses[color]);
            result[color] = Mathf.Min(player.tokens[color], need);
            result[5] += need - result[color];
        }
        shortfall = Mathf.Max(0, result[5] - player.tokens[5]);
        return result;
    }

    private bool CanConfirm()
    {
        if (!gameStarted || gameOver || !previewApplied || players.Count == 0) return false;
        if (pendingAction == PendingAction.Buy) return true;
        if (pendingAction == PendingAction.Reserve) return players[currentPlayer].tokens.Sum() <= 10;
        if (pendingAction != PendingAction.Take) return false;
        var total = pendingTake.Sum(); var distinct = pendingTake.Count(v => v > 0);
        var standardTake = (total == 3 && distinct == 3) || (total == 2 && distinct == 1);
        var shortTake = total > 0 && total < 3 && !CanContinueTake();
        return players[currentPlayer].tokens.Sum() <= 10 && (standardTake || shortTake);
    }

    private bool CanContinueTake()
    {
        var supply = previewSnapshot == null ? bank : previewSnapshot.bank;
        var total = pendingTake.Sum();
        if (total == 0) return false;
        if (total == 1)
        {
            var first = Array.IndexOf(pendingTake, 1);
            // After the first chip, the action is still open if it can become
            // a same-colour pair (four were available initially) or if another
            // colour remains available for a three-colour take.
            if (supply[first] >= 4) return true;
            return Enumerable.Range(0, 5).Any(i => i != first && supply[i] > 0);
        }
        if (total != 2) return false;
        var colors = Enumerable.Range(0, 5).Where(i => pendingTake[i] > 0).ToArray();
        if (colors.Length == 1) return supply[colors[0]] >= 4;
        if (colors.Length != 2) return false;
        // The second chip can only be completed by a third, different color.
        return Enumerable.Range(0, 5).Any(i => i != colors[0] && i != colors[1] && supply[i] > 0);
    }

    private void ConfirmPending()
    {
        if (!gameStarted || gameOver || ModalOpen || AnimationBusy || !CanConfirm()) return;
        // Moving and spending already happened in the live preview. Confirm
        // commits exactly once, reveals any market replacement and ends the turn.
        undoSnapshot = blindLocked ? null : previewSnapshot;
        var level = previewRefillLevel;
        var slot = previewRefillIndex;
        var replacement = level >= 0 ? DrawCard(level) : -1;
        if (level >= 0) market[level][slot] = replacement;
        var actionPlayer = currentPlayer;
        confirmedTurns++;
        ClearPreviewState();
        EndTurn();
        if (replacement > 0) AnimateMarketRefill(level, replacement);
        RecordReplayFrame(players[actionPlayer].name + " 确认回合");
        if (gameOver) ShowFinalScores();
    }

    private void CancelCurrentAction()
    {
        if (!gameStarted || gameOver || ModalOpen || AnimationBusy || !CanUndoCurrentAction) return;
        if (blindLocked)
        {
            // Hidden information stays committed. Only reverse the chips
            // returned after that irreversible reservation, never its snapshot.
            for (var color = 0; color < 6; color++)
            {
                players[currentPlayer].tokens[color] += blindReturnedTokens[color];
                bank[color] -= blindReturnedTokens[color];
                blindReturnedTokens[color] = 0;
            }
            RefreshAll();
            RecordReplayFrame("撤销暗抽后的宝石归还");
            return;
        }
        if (previewSnapshot != null) RestoreState(previewSnapshot);
        else
        {
            pendingTake = new int[5]; pendingAction = PendingAction.None;
            selectedCardId = -1; selectedMarketLevel = -1; blindLevel = -1;
            ClearCardContext(); ClearPaymentPreview();
        }
        RefreshAll();
        RecordReplayFrame("撤销当前动作");
    }

    private bool CanUndoCurrentAction
    {
        get { return blindLocked ? blindReturnedTokens.Any(count => count > 0) : HasPendingSelection; }
    }

    private bool CanReturnGem(int seat, int color)
    {
        if (!gameStarted || gameOver || ModalOpen || AnimationBusy || !previewApplied
            || (pendingAction != PendingAction.Take && pendingAction != PendingAction.Reserve)) return false;
        if (GetPlayerAtSeat(seat) != currentPlayer) return false;
        var player = players[currentPlayer];
        return player.tokens.Sum() > 10 && player.tokens[color] > 0;
    }

    private void ReturnPlayerGem(int seat, int color)
    {
        if (!CanReturnGem(seat, color)) return;
        var player = players[currentPlayer];
        if (blindLocked) blindReturnedTokens[color]++;
        player.tokens[color]--;
        bank[color]++;
        // Returning a chip adjusts the live hand only. The original legal take
        // remains recorded, so returning over-limit chips cannot reopen taking
        // another chip or make Confirm invalid.
        FlyToken(color, PlayerCoin(seat, color), BankCoin(color), 0f);
        motions.WhenFinished(RefreshAll);
        RefreshActionText();
        RecordReplayFrame(players[currentPlayer].name + " 归还宝石");
    }

    private void CancelOrUndo()
    {
        CloseSettings();
        if (CanUndoCurrentAction) CancelCurrentAction();
        else if (!blindLocked) UndoLastAction();
    }

    private void ClearCardContext()
    {
        if (cardContext == null) return;
        var preview = cardContext.transform.Find("PaymentPreviewMotion");
        if (preview != null)
        {
            var previewMotion = preview.GetComponent<TabletopMotion>();
            if (previewMotion != null) previewMotion.DiscardImmediately();
        }
        cardContext.SetActive(false); Destroy(cardContext); cardContext = null;
        if (!previewApplied) ResetPlayerDisplayToModel();
    }

    private void ResetPlayerDisplayToModel()
    {
        for (var seat = 0; seat < playerSeatPanels.Length; seat++)
        {
            var playerIndex = GetPlayerAtSeat(seat);
            if (playerIndex < 0 || playerIndex >= players.Count) continue;
            for (var color = 0; color < 6; color++)
                SetPlayerDisplayCount(seat, color, players[playerIndex].tokens[color]);
        }
    }

    private RectTransform DeckRect(int level)
    {
        return centralBoardRoot.Find("MarketLevel" + (level + 1) + "/DeckButton" + level).GetComponent<RectTransform>();
    }

    private void ShowCardContext()
    {
        ClearCardContext();
        if (blindLocked || previewApplied) return;
        var deckSelected = blindLevel >= 0 && selectedCardId < 0;
        var card = deckSelected ? DeckRect(blindLevel) : selectedMarketLevel >= 0
            ? marketContent[selectedMarketLevel].Find("Card" + selectedCardId)
            : playerReservedContent[CurrentSeat()].Find("Reserved" + selectedCardId);
        if (card == null) return;
        // Leave the layout slot in place; raise only the context via a separate canvas.
        cardContext = CreateContainer("CardContextActions", card).gameObject;
        Stretch(cardContext.GetComponent<RectTransform>());
        var popupCanvas = cardContext.AddComponent<Canvas>();
        popupCanvas.overrideSorting = true; popupCanvas.sortingOrder = 10;
        cardContext.AddComponent<GraphicRaycaster>();
        var ring = new Image[4];
        for (var edge = 0; edge < ring.Length; edge++)
        {
            ring[edge] = CreateImage("SelectionEdge" + edge, cardContext.transform, new Color(1f, 0.81f, 0.24f));
            var rect = ring[edge].rectTransform;
            if (edge < 2)
            {
                rect.anchorMin = new Vector2(0f, edge); rect.anchorMax = new Vector2(1f, edge);
                rect.offsetMin = new Vector2(-3f, edge == 0 ? -3f : 0f);
                rect.offsetMax = new Vector2(3f, edge == 0 ? 0f : 3f);
            }
            else
            {
                rect.anchorMin = new Vector2(edge - 2, 0f); rect.anchorMax = new Vector2(edge - 2, 1f);
                rect.offsetMin = new Vector2(edge == 2 ? -3f : 0f, 0f);
                rect.offsetMax = new Vector2(edge == 2 ? 0f : 3f, 0f);
            }
        }
        var cancel = CreateRoundButton("CardCancel", cardContext.transform, "×", 24, new Color(0.72f, 0.12f, 0.12f), CancelCardSelection);
        var handSelected = !deckSelected && selectedMarketLevel < 0;
        PlaceRoundButton(cancel, handSelected ? new Vector2(0.1f, 0.75f) : new Vector2(0f, 1f),
            deckSelected ? new Vector2(-12f, 12f) : Vector2.zero, handSelected ? 24f : 34f);
        if (!deckSelected)
        {
            var buy = CreateRoundButton("CardBuy", cardContext.transform, "购买", 15, new Color(0.12f, 0.48f, 0.30f), () => StageCardAction(false));
            PlaceRoundButton(buy, new Vector2(1f, handSelected ? 0.40f : 0.80f), new Vector2(2f, 0f), 66f);
            buy.interactable = CanAfford(cards[selectedCardId]);
            ApplyActionButtonState(buy, buy.interactable);
            ShowPaymentPreview(cards[selectedCardId]);
            PopulateBuyPayment(buy);
        }
        if (deckSelected || selectedMarketLevel >= 0)
        {
            var reserve = CreateRoundButton("CardReserve", cardContext.transform, "保留", 16, new Color(0.45f, 0.29f, 0.12f), () => StageCardAction(true));
            PlaceRoundButton(reserve, new Vector2(1f, deckSelected ? 0.50f : 0.28f), new Vector2(2f, 0f), 58f);
            reserve.interactable = CanReserve();
            ApplyActionButtonState(reserve, reserve.interactable);
            if (!reserve.interactable) AddUnavailableCross(reserve, "CannotReserveCross");
        }
        var outline = card.GetComponent<Outline>();
        if (outline == null) outline = card.gameObject.AddComponent<Outline>();
        outline.effectDistance = new Vector2(3f, -3f); outline.enabled = true;
        cardContext.AddComponent<TabletopCardMenuMotion>().Configure(outline, ring);
    }

    private void CancelCardSelection()
    {
        if (blindLocked || AnimationBusy || previewApplied || ModalOpen) return;
        selectedCardId = -1; selectedMarketLevel = -1; blindLevel = -1; pendingAction = PendingAction.None;
        ClearCardContext(); ClearPaymentPreview(); RefreshActionText();
    }

    private void StageCardAction(bool reserve)
    {
        if (!gameStarted || gameOver || AnimationBusy || ModalOpen || blindLocked || previewApplied) return;
        if (reserve && blindLevel >= 0 && selectedCardId < 0) { ReserveBlind(); return; }
        if (selectedCardId < 0) return;
        if (reserve)
        {
            if (!CanReserve()) return;
            pendingAction = PendingAction.Reserve;
            ReserveSelected();
        }
        else
        {
            if (!CanAfford(cards[selectedCardId])) return;
            pendingAction = PendingAction.Buy;
            BuySelected();
        }
    }

    private bool CanReserve()
    {
        var player = players[currentPlayer];
        return player.reserved.Count < 3;
    }

    private static void PlaceRoundButton(Button button, Vector2 anchor, Vector2 offset, float diameter)
    {
        var rect = button.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = anchor; rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = offset; rect.sizeDelta = Vector2.one * diameter;
    }

    private void ShowPaymentPreview(CardRecord card)
    {
        paymentPreview = PaymentFor(card, out paymentShortfall);
        paymentApplied = false;
    }

    private void ClearPaymentPreview()
    {
        paymentPreview = null; paymentShortfall = 0; paymentApplied = false;
    }

    private void PopulateBuyPayment(Button buy)
    {
        var label = buy.transform.Find("Label").GetComponent<Text>();
        if (paymentShortfall > 0)
        {
            label.text = "\u8d2d\u4e70";
            SetRect(label.rectTransform, 0.1f, 0.52f, 0.90f, 0.96f);
            AddUnavailableCross(buy, "CannotBuyCross");
            return;
        }

        var colors = Enumerable.Range(0, 6).Where(i => paymentPreview[i] > 0).ToArray();
        if (colors.Length == 0)
        {
            label.text = "\u8d2d\u4e70\u5361";
            label.fontSize = 14;
            Stretch(label.rectTransform);
            return;
        }

        label.text = "\u82b1\u8d39";
        SetRect(label.rectTransform, 0.1f, 0.60f, 0.90f, 0.96f);
        var previewLayer = (RectTransform)CreateContainer("PaymentPreviewMotion", cardContext.transform);
        Stretch(previewLayer);
        var previewMotion = previewLayer.gameObject.AddComponent<TabletopMotion>();
        previewMotion.Configure(uiMaterial);
        Canvas.ForceUpdateCanvases();
        var seat = CurrentSeat();
        var order = 0;
        for (var groupIndex = 0; groupIndex < colors.Length; groupIndex++)
        {
            var color = colors[groupIndex];
            var columns = Mathf.Min(3, colors.Length);
            var groupPosition = new Vector2(
                (groupIndex % 3 - (columns - 1) * 0.5f) * 18f,
                -10f - groupIndex / 3 * 17f);
            for (var chip = 0; chip < paymentPreview[color]; chip++)
            {
                var coin = CreateAssetImage("BuyPaymentGem" + color + "_" + chip, buy.transform,
                    "Splendor/sprites/tokens/" + TokenAssetNames[color]);
                var rect = coin.rectTransform;
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.sizeDelta = new Vector2(16f, 16f);
                rect.anchoredPosition = groupPosition + new Vector2((chip % 3 - 1) * 2.5f, -(chip / 3) * 2.5f);
                var group = coin.gameObject.AddComponent<CanvasGroup>();
                group.alpha = 0f;
                var capturedColor = color;
                previewMotion.Fly(coin.sprite, PlayerCoin(seat, capturedColor), rect, rect.sizeDelta,
                    0.10f + order++ * 0.075f, 0.50f,
                    landed: () => { group.alpha = 1f; },
                    departed: () =>
                    {
                        SetPlayerDisplayCount(seat, capturedColor,
                            playerDisplayCounts[seat, capturedColor] - 1);
                    });
            }
        }
        previewLayer.SetAsLastSibling();
    }

    private RectTransform BankCoin(int color) { return bankCoins[color].rectTransform; }
    private RectTransform PlayerCoin(int seat, int color)
    {
        return playerCoins[seat, color].rectTransform;
    }

    private void FlyToken(int color, RectTransform source, RectTransform target, float delay)
    {
        var sprite = MakeSprite("Splendor/sprites/tokens/" + TokenAssetNames[color], LoadTexture("Splendor/sprites/tokens/" + TokenAssetNames[color]));
        var seat = CurrentSeat();
        Action departure = () =>
        {
            if (source == BankCoin(color)) SetBankDisplayCount(color, bankDisplayCounts[color] - 1);
            if (source == PlayerCoin(seat, color)) SetPlayerDisplayCount(seat, color, playerDisplayCounts[seat, color] - 1);
        };
        Action arrival = () =>
        {
            if (target == BankCoin(color)) SetBankDisplayCount(color, bankDisplayCounts[color] + 1);
            if (target == PlayerCoin(seat, color)) SetPlayerDisplayCount(seat, color, playerDisplayCounts[seat, color] + 1);
        };
        motions.Fly(sprite, source, target, new Vector2(target.rect.width, target.rect.height), delay, departed: departure, landed: arrival);
    }

    private void FlyCardToPlayer(int id, int seat, bool reserve)
    {
        var source = selectedMarketLevel >= 0
            ? marketContent[selectedMarketLevel].Find("Card" + id) : playerReservedContent[seat].Find("Reserved" + id);
        var destination = reserve ? (RectTransform)playerReservedContent[seat].parent
            : playerPurchasedCards[seat, cards[id].type].rectTransform;
        var width = reserve ? PlayerCardSize.x : destination.rect.width;
        var count = players[currentPlayer].reserved.Count;
        var offset = reserve ? new Vector2(Mathf.Min(destination.rect.xMin + 4f + width * 0.5f + count * (width + 5f), destination.rect.xMax - width * 0.5f), 0)
            : Vector2.zero;
        motions.Fly(MakeSprite("Splendor/cards/" + id.ToString("000"), LoadTexture("Splendor/cards/" + id.ToString("000"))),
            (RectTransform)source, destination, new Vector2(width, width * 492f / 372f), 0.10f, 0.55f, offset);
        var hidden = source.GetComponent<CanvasGroup>();
        if (hidden == null) hidden = source.gameObject.AddComponent<CanvasGroup>();
        hidden.alpha = 0f; hidden.blocksRaycasts = false;
    }

    private void VacateMarketCard(int level, int id)
    {
        previewRefillLevel = level;
        previewRefillIndex = market[level].IndexOf(id);
        market[level][previewRefillIndex] = -1;
    }

    private void FinishPreviewAnimation()
    {
        previewApplied = true;
        var actionSeat = CurrentSeat();
        foreach (var board in tableBoards)
            board.SetInputSuspended((pendingAction != PendingAction.Take && pendingAction != PendingAction.Reserve)
                || (board.transform != chipsBoardRoot && board.transform != playerSeatPanels[actionSeat].transform));
        ClearCardContext();
        motions.WhenFinished(() =>
        {
            RefreshAll();
        });
        RefreshActionText();
        RecordReplayFrame(players[currentPlayer].name + (pendingAction == PendingAction.Take ? " 取宝石"
            : pendingAction == PendingAction.Buy ? " 购买发展牌" : " 保留发展牌"));
    }

    private void AnimateMarketRefill(int level, int replacement)
    {
        Canvas.ForceUpdateCanvases();
        var target = marketContent[level].Find("Card" + replacement).GetComponent<RectTransform>();
        var hidden = target.gameObject.AddComponent<CanvasGroup>(); hidden.alpha = 0f; hidden.blocksRaycasts = false;
        var source = centralBoardRoot.Find("MarketLevel" + (level + 1) + "/DeckButton" + level + "/Deck" + level).GetComponent<RectTransform>();
        motions.Fly(MakeSprite("Splendor/cards/" + replacement.ToString("000"), LoadTexture("Splendor/cards/" + replacement.ToString("000"))),
            source, target, target.rect.size, 0f, 0.42f, flip: true,
            landed: () => { if (hidden != null) { hidden.alpha = 1f; hidden.blocksRaycasts = true; } }, back: source.GetComponent<Image>().sprite);
        foreach (var board in tableBoards) board.SetInputSuspended(true);
        RefreshActionText();
    }

    // Selecting a hidden deck must not read, draw or reveal its top card.
    private void DrawBlind(int level)
    {
        if (!gameStarted || gameOver || AnimationBusy || ModalOpen || blindLocked || previewApplied || decks[level].Count == 0) return;
        if (!CanReserve()) return;
        ClearCardContext(); ClearPaymentPreview(); pendingTake = new int[5];
        pendingAction = PendingAction.Reserve; selectedMarketLevel = -1;
        selectedCardId = -1; blindLevel = level;
        ShowCardContext();
        RefreshActionText();
    }

    private void ReserveBlind()
    {
        if (!gameStarted || gameOver || AnimationBusy || ModalOpen || previewApplied || blindLocked
            || blindLevel < 0 || decks[blindLevel].Count == 0 || !CanReserve()) return;
        var player = players[currentPlayer];
        var seat = CurrentSeat();
        var id = DrawCard(blindLevel);
        blindLocked = true; undoSnapshot = null;
        pendingAction = PendingAction.Reserve;
        ClearCardContext();
        var viewport = (RectTransform)playerReservedContent[seat].parent;
        var offset = new Vector2(viewport.rect.xMin + 4f + PlayerCardSize.x * 0.5f
            + player.reserved.Count * (PlayerCardSize.x + 5f), 0f);
        var source = DeckRect(blindLevel).Find("Deck" + blindLevel).GetComponent<RectTransform>();
        // Keep the travelling card face down; the hand shows its face only once
        // the card actually arrives. No candidate is created in the hand early.
        motions.Fly(source.GetComponent<Image>().sprite, source, viewport, PlayerCardSize, offset: offset);
        player.reserved.Add(id);
        if (bank[5] > 0)
        {
            FlyToken(5, BankCoin(5), PlayerCoin(seat, 5), 0.18f);
            bank[5]--; player.tokens[5]++;
        }
        selectedCardId = -1; selectedMarketLevel = -1;
        FinishPreviewAnimation();
    }

    private void BuySelected()
    {
        if (!gameStarted || gameOver || ModalOpen || AnimationBusy || previewApplied || selectedCardId < 0) return;
        var player = players[currentPlayer];
        if (!cards.TryGetValue(selectedCardId, out var card)) return;
        var payment = PaymentFor(card, out var shortfall);
        if (shortfall > 0) { AddLog("宝石不足，还需要 " + shortfall + " 枚黄金。"); return; }
        // The button preview may have reduced only the rendered stacks.
        // Restore them before the real payment flights start.
        ResetPlayerDisplayToModel();
        BeginPreview();
        paymentPreview = payment; paymentShortfall = 0; paymentApplied = true;
        var seat = CurrentSeat();
        var level = selectedMarketLevel;
        var id = selectedCardId;
        FlyCardToPlayer(id, seat, false);
        var order = 0;
        for (var color = 0; color < 6; color++)
            for (var count = 0; count < payment[color]; count++)
                FlyToken(color, PlayerCoin(seat, color), BankCoin(color), order++ * 0.045f);
        for (var i = 0; i < 6; i++)
        {
            player.tokens[i] -= payment[i]; bank[i] += payment[i];
        }
        player.points += card.points;
        player.bonuses[card.type]++;
        player.purchased.Add(card.id);
        if (selectedMarketLevel >= 0)
        {
            VacateMarketCard(selectedMarketLevel, selectedCardId);
        }
        else player.reserved.Remove(selectedCardId);
        AddLog(player.name + " 购买了等级 " + card.lvl + " 的牌，获得 " + card.points + " 分。");
        selectedCardId = -1;
        selectedMarketLevel = -1;
        var previousNobles = player.nobles.Count;
        ClaimNobleIfEligible(player);
        if (player.nobles.Count > previousNobles)
        {
            var nobleId = player.nobles.Last();
            var source = nobleContent.Find("Noble" + nobleId).GetComponent<RectTransform>();
            motions.Fly(MakeSprite("Splendor/nobles/" + nobleId.ToString("00"), LoadTexture("Splendor/nobles/" + nobleId.ToString("00"))), source,
                (RectTransform)playerNobleContent[seat].parent, new Vector2(72, 72), 0.30f);
        }
        FinishPreviewAnimation();
    }

    private void ReserveSelected()
    {
        if (!gameStarted || gameOver || ModalOpen || AnimationBusy || previewApplied || selectedCardId < 0 || selectedMarketLevel < 0) return;
        var player = players[currentPlayer];
        if (!CanReserve()) { AddLog("最多只能预留 3 张牌。"); return; }
        BeginPreview();
        ClearPaymentPreview();
        var level = selectedMarketLevel;
        var id = selectedCardId;
        var seat = CurrentSeat();
        FlyCardToPlayer(id, seat, true);
        if (!blindLocked) VacateMarketCard(level, id);
        player.reserved.Add(selectedCardId);
        var gainedGold = bank[5] > 0;
        if (gainedGold)
        {
            FlyToken(5, BankCoin(5), PlayerCoin(seat, 5), 0.18f);
            bank[5]--; player.tokens[5]++;
        }
        AddLog(player.name + " 预留了一张牌" + (gainedGold ? "，获得 1 枚黄金。" : "。"));
        selectedCardId = -1;
        selectedMarketLevel = -1;
        FinishPreviewAnimation();
    }

    private void ClaimNobleIfEligible(PlayerState player)
    {
        foreach (var id in visibleNobles.ToList())
        {
            var noble = nobles[id];
            var cost = ParseCost(noble.cost);
            if (Enumerable.Range(0, 5).All(i => player.bonuses[i] >= cost[i]))
            {
                player.points += noble.points;
                player.nobles.Add(id);
                visibleNobles.Remove(id);
                AddLog(player.name + " 获得贵族 " + noble.name + "，+" + noble.points + " 分。");
                break;
            }
        }
    }

    private void EndTurn()
    {
        blindLocked = false; blindLevel = -1;
        pendingAction = PendingAction.None;
        selectedCardId = -1; selectedMarketLevel = -1;
        pendingTake = new int[5];
        ClearCardContext();
        var nextPlayer = (currentPlayer + 1) % playerCount;
        if (players.Any(p => p.points >= 15) && !roundEnding)
        {
            roundEnding = true;
            lastRoundPlayer = currentPlayer;
            AddLog("有人达到 15 分，完成本轮后结束游戏。");
        }
        // A round always starts at the randomly assigned starting player and
        // gives every player one turn. Once someone reaches 15, stop when the
        // turn would return to that round boundary.
        if (roundEnding && nextPlayer == startingPlayer)
        {
            gameOver = true;
            var winners = GetWinnerIndices();
            winnerText = string.Join("、", winners.Select(index => players[index].name))
                + (winners.Length > 1 ? " 并列获胜 · " : " 获胜 · ") + players[winners[0]].points + " 分";
            AddLog("游戏结束：" + winnerText);
        }
        else currentPlayer = nextPlayer;
        RefreshAll();
    }

    private void SelectCard(int id, int level)
    {
        if (!gameStarted || gameOver || ModalOpen || AnimationBusy || blindLocked || previewApplied || id < 0) return;
        blindLevel = -1;
        pendingTake = new int[5];
        pendingAction = PendingAction.Buy;
        selectedCardId = id;
        selectedMarketLevel = level;
        ShowCardContext();
        RefreshActionText();
    }

    private void SelectReserved(int id)
    {
        if (!gameStarted || gameOver || ModalOpen || AnimationBusy || blindLocked || previewApplied) return;
        if (!reservedVisible[CurrentSeat()]) return;
        ClearCardContext(); blindLevel = -1; pendingTake = new int[5]; pendingAction = PendingAction.Buy;
        selectedCardId = id;
        selectedMarketLevel = -1;
        ShowCardContext();
        RefreshActionText();
    }

    private void RefreshAll()
    {
        if (!gameStarted) return;
        RefreshBank();
        RefreshNobles();
        RefreshMarket();
        RefreshPlayerSeats();
        RefreshActionText();
        RefreshHistoryReadOnlyState();
    }

    private void RefreshBank()
    {
        for (var i = 0; i < 6; i++)
        {
            if (bankButtons[i] == null)
            {
                var color = i;
                var row = CreateButton("BankGem" + i, bankContent, "", 15, new Color(0.14f, 0.13f, 0.15f), () => { if (color < 5) AddPendingGem((Gem)color); });
                SetRect(row.GetComponent<RectTransform>(), 0.02f, 0.84f - i * 0.166f, 0.98f, 0.998f - i * 0.166f);
                bankButtons[i] = row;
                row.gameObject.AddComponent<TabletopBoardGesture>().ConfigureRelay(chipsBoardRoot.GetComponent<TabletopBoardGesture>());
                var coin = CreateAssetImage("Coin", row.transform, "Splendor/sprites/tokens/" + TokenAssetNames[i]);
                SetRect(coin.rectTransform, 0.14f, 0.20f, 0.96f, 0.96f);
                bankCoins[i] = coin;
                bankPulses[i] = CreateTokenGlow(coin);
                bankStackLayers[i] = new List<Image>();
                bankAmounts[i] = CreateCountBadge("Amount", row.transform, 28f);
            }
            SetBankDisplayCount(i, bank[i]);
        }
    }

    private void SetBankDisplayCount(int color, int count)
    {
        count = Mathf.Max(0, count);
        bankDisplayCounts[color] = count;
        UpdateTokenPile(bankCoins[color], bankAmounts[color], bankStackLayers[color], count, 3f);
        bankPulses[color].SetAvailable(count > 0 && CanTakeGem(color));
        bankButtons[color].interactable = count > 0 && CanTakeGem(color);
    }

    private void SetPlayerDisplayCount(int seat, int color, int count)
    {
        count = Mathf.Max(0, count);
        playerDisplayTotals[seat] += count - playerDisplayCounts[seat, color];
        playerDisplayCounts[seat, color] = count;
        UpdateTokenPile(playerCoins[seat, color], playerTokenCounts[seat, color], playerStackLayers[seat, color], count, 1.3f);
        playerGemTotals[seat].text = playerDisplayTotals[seat] + "\n/10";
        playerGemTotals[seat].color = playerDisplayTotals[seat] > 10
            ? new Color(1f, 0.48f, 0.36f) : new Color(1f, 0.91f, 0.68f);
    }

    private TabletopTokenPulse CreateTokenGlow(Image coin, float scale = 1f)
    {
        var glow = CreateImage("AvailableGlow", coin.transform.parent, Color.white);
        glow.sprite = coin.sprite; glow.preserveAspect = true;
        glow.rectTransform.anchorMin = coin.rectTransform.anchorMin; glow.rectTransform.anchorMax = coin.rectTransform.anchorMax;
        glow.rectTransform.offsetMin = coin.rectTransform.offsetMin; glow.rectTransform.offsetMax = coin.rectTransform.offsetMax;
        glow.transform.SetSiblingIndex(coin.transform.GetSiblingIndex());
        var halo = glow.gameObject.AddComponent<Outline>();
        halo.effectColor = new Color(0.05f, 0.94f, 1f, 0.85f); halo.effectDistance = new Vector2(2.5f, -2.5f) * scale;
        var pulse = glow.gameObject.AddComponent<TabletopTokenPulse>();
        pulse.Configure(glow);
        return pulse;
    }

    private void UpdateTokenPile(Image coin, Text amount, List<Image> layers, int count, float spacing)
    {
        // Persistent sources keep in-flight pieces attached to the same pile.
        // Extra faces sit below the top chip, as in BGA's underpile layers.
        while (layers.Count < count - 1)
        {
            var layer = CreateImage("UnderCoin" + layers.Count, coin.transform.parent, Color.white);
            layer.sprite = coin.sprite; layer.preserveAspect = true;
            layer.rectTransform.anchorMin = coin.rectTransform.anchorMin;
            layer.rectTransform.anchorMax = coin.rectTransform.anchorMax;
            var offset = new Vector2(0f, -spacing * (layers.Count + 1));
            layer.rectTransform.offsetMin = coin.rectTransform.offsetMin + offset;
            layer.rectTransform.offsetMax = coin.rectTransform.offsetMax + offset;
            layer.color = new Color(0.78f, 0.78f, 0.78f, 1f);
            layer.transform.SetAsFirstSibling();
            layers.Add(layer);
        }
        for (var i = 0; i < layers.Count; i++) layers[i].enabled = i < count - 1;
        coin.enabled = true;
        coin.color = new Color(1f, 1f, 1f, count > 0 ? 1f : 0.30f);
        amount.text = count.ToString();
    }

    private void RefreshBankAvailability()
    {
        for (var color = 0; color < 6; color++)
        {
            if (bankButtons[color] == null) continue;
            var available = bankDisplayCounts[color] > 0 && CanTakeGem(color);
            bankButtons[color].interactable = available;
            bankPulses[color].SetAvailable(available);
        }
    }

    private Text CreateCountBadge(string name, Transform parent, float diameter, int fontSize = 21, float inset = 5f)
    {
        var go = new GameObject(name + "Badge", typeof(RectTransform), typeof(TabletopCircleGraphic));
        go.transform.SetParent(parent, false);
        var circle = go.GetComponent<TabletopCircleGraphic>();
        circle.material = uiMaterial; circle.color = new Color(0.98f, 0.97f, 0.91f); circle.raycastTarget = false;
        var rect = go.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.sizeDelta = Vector2.one * diameter; rect.anchoredPosition = new Vector2(inset, -inset);
        var shadow = go.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.85f); shadow.effectDistance = new Vector2(1.5f, -1.5f);
        var amount = CreateText(name, go.transform, "0", fontSize, new Color(0.10f, 0.09f, 0.08f), TextAnchor.MiddleCenter);
        Stretch(amount.rectTransform); amount.fontStyle = FontStyle.Bold;
        amount.horizontalOverflow = HorizontalWrapMode.Overflow; amount.verticalOverflow = VerticalWrapMode.Overflow;
        return amount;
    }

    private void RefreshNobles()
    {
        Clear(nobleContent);
        foreach (var id in visibleNobles)
        {
            var noble = nobles[id];
            var button = CreateButton("Noble" + id, nobleContent, "", 12, new Color(0.21f, 0.20f, 0.14f), () => { });
            var image = CreateImage("NobleImage", button.transform, Color.white);
            Stretch(image.rectTransform); image.preserveAspect = true;
            var texture = LoadTexture("Splendor/nobles/" + id.ToString("00"));
            if (texture != null) image.sprite = MakeSprite("Splendor/nobles/" + id.ToString("00"), texture);
            var caption = CreateText("Caption", button.transform, "+" + noble.points, 12, Color.white, TextAnchor.LowerRight);
            caption.rectTransform.anchorMin = new Vector2(0, 0); caption.rectTransform.anchorMax = new Vector2(1, 1); caption.rectTransform.offsetMin = new Vector2(2, 2); caption.rectTransform.offsetMax = new Vector2(-3, -2);
            caption.color = new Color(1, 0.87f, 0.55f);
        }
    }

    private void RefreshMarket()
    {
        for (var level = 0; level < 3; level++)
        {
            var capturedLevel = level;
            deckCounts[level].text = decks[level].Count.ToString();
            Clear(marketContent[level]);
            for (var slot = 0; slot < market[level].Count; slot++)
            {
                var id = market[level][slot];
                if (id < 0)
                {
                    CreateContainer("EmptyCard" + slot, marketContent[level]);
                    continue;
                }
                var card = cards[id];
                var cardButton = CreateButton("Card" + id, marketContent[level], "", 12, new Color(0.11f, 0.15f, 0.15f), () => SelectCard(id, capturedLevel));
                var image = CreateImage("CardImage", cardButton.transform, Color.white);
                Stretch(image.rectTransform); image.preserveAspect = true;
                var texture = LoadTexture("Splendor/cards/" + id.ToString("000"));
                if (texture != null) image.sprite = MakeSprite("Splendor/cards/" + id.ToString("000"), texture);
                var glow = CreateImage("PurchaseGlow", cardButton.transform, Color.white);
                glow.sprite = image.sprite; glow.preserveAspect = true; glow.raycastTarget = false;
                Stretch(glow.rectTransform);
                glow.transform.SetSiblingIndex(image.transform.GetSiblingIndex());
                var glowOutline = glow.gameObject.AddComponent<Outline>();
                glowOutline.effectColor = new Color(0.05f, 0.94f, 1f, 0.92f);
                glowOutline.effectDistance = new Vector2(4f, -4f);
                var glowPulse = glow.gameObject.AddComponent<TabletopTokenPulse>();
                glowPulse.Configure(glow);
                glowPulse.SetAvailable(CanHighlightMarketCard(card));
                var outline = cardButton.gameObject.AddComponent<Outline>();
                outline.effectColor = new Color(1f, 0.83f, 0.24f);
                outline.effectDistance = new Vector2(3f, -3f);
                outline.enabled = selectedCardId == id;
                cardButton.gameObject.AddComponent<TabletopBoardGesture>().ConfigureRelay(centralBoardRoot.GetComponent<TabletopBoardGesture>());
            }
        }
    }

    private void RefreshPlayerSeats()
    {
        for (var seat = 0; seat < playerSeatPanels.Length; seat++)
        {
            var playerIndex = GetPlayerAtSeat(seat);
            var visible = playerIndex >= 0;
            playerSeatPanels[seat].SetActive(visible);
            if (!visible)
            {
                playerStartingMarkers[seat].gameObject.SetActive(false);
                playerSeatPulses[seat].SetActive(false);
                for (var color = 0; color < 6; color++)
                {
                    playerPulses[seat, color].SetAvailable(false);
                    playerTokenButtons[seat, color].interactable = false;
                }
                continue;
            }
            var player = players[playerIndex];
            var showReserved = isReplaying || reservedVisible[seat];
            reservedVisibilityButtons[seat].transform.Find("Label").GetComponent<Text>().text = showReserved ? "隐\n藏" : "显\n示";
            playerStartingMarkers[seat].gameObject.SetActive(playerIndex == startingPlayer);
            var active = playerIndex == currentPlayer && !gameOver;
            playerSeatPulses[seat].SetActive(active && !ModalOpen);
            playerSeatBackgrounds[seat].color = active
                ? new Color(0.30f, 0.29f, 0.23f, 0.97f)
                : new Color(0.23f, 0.22f, 0.24f, 0.90f);
            playerSeatHeaders[seat].text = player.name;
            playerScores[seat].text = player.points + " 分";
            for (var color = 0; color < 6; color++)
            {
                SetPlayerDisplayCount(seat, color, player.tokens[color]);
                if (color < 5)
                {
                    playerBonusCounts[seat, color].text = player.bonuses[color].ToString();
                    var miniCard = playerPurchasedCards[seat, color];
                    miniCard.sprite = null;
                    miniCard.color = new Color(GemColors[color].r, GemColors[color].g, GemColors[color].b, 0.55f);
                    miniCard.transform.Find("Gem").gameObject.SetActive(true);
                }
            }
            Clear(playerReservedContent[seat]);
            // The reserved tray has three fixed slots. A replay must not carry
            // a stale scroll offset or wait for a disabled ScrollRect to lay it out.
            var reservedContent = (RectTransform)playerReservedContent[seat];
            reservedContent.anchorMin = Vector2.zero; reservedContent.anchorMax = Vector2.one;
            reservedContent.offsetMin = Vector2.zero; reservedContent.offsetMax = Vector2.zero;
            Clear(playerNobleContent[seat]);
            foreach (var id in player.reserved)
                if (cards.TryGetValue(id, out var card)) AddSeatCard(playerReservedContent[seat], card, true, active, showReserved);
            if (isReplaying && player.reserved.Count == 0)
            {
                var empty = CreateText("ReplayReservedEmpty", reservedContent, "本步无预留牌", 14,
                    new Color(0.77f, 0.82f, 0.82f), TextAnchor.MiddleCenter);
                Stretch(empty.rectTransform);
            }
            foreach (var id in player.nobles)
            {
                var noble = CreateAssetImage("PlayerNoble" + id, playerNobleContent[seat], "Splendor/nobles/" + id.ToString("00"));
                noble.rectTransform.anchorMin = noble.rectTransform.anchorMax = new Vector2(0f, 0.5f);
                noble.rectTransform.sizeDelta = new Vector2(72f, 72f);
            }
        }
    }

    private void AddSeatCard(Transform parent, CardRecord card, bool reserved, bool canSelect, bool showFace = true)
    {
        var cardWidth = PlayerCardSize.x;
        var cardHeight = PlayerCardSize.y;
        if (reserved)
        {
            var cardObject = new GameObject("Reserved" + card.id, typeof(RectTransform), typeof(Image));
            cardObject.transform.SetParent(parent, false);
            var cardRect = cardObject.GetComponent<RectTransform>();
            cardRect.anchorMin = cardRect.anchorMax = new Vector2(0f, 0.5f);
            cardRect.sizeDelta = new Vector2(cardWidth, cardHeight);
            cardRect.anchoredPosition = new Vector2(4f + cardWidth * 0.5f + (parent.childCount - 1) * (cardWidth + 5f), 0f);
            var image = cardObject.GetComponent<Image>();
            image.material = uiMaterial; image.raycastTarget = canSelect && showFace;
            // This image is the layout item itself; stretching it would zero
            // sizeDelta and collapse the card in the horizontal layout group.
            image.preserveAspect = true;
            var texturePath = showFace
                ? "Splendor/cards/" + card.id.ToString("000")
                : "Splendor/card_backs/base_" + Mathf.Clamp(card.lvl, 1, 3);
            var texture = LoadTexture(texturePath);
            if (texture != null) image.sprite = MakeSprite(texturePath, texture);
            if (canSelect)
            {
                var button = cardObject.AddComponent<Button>();
                button.targetGraphic = image;
                button.transition = Selectable.Transition.None;
                button.interactable = showFace;
                button.onClick.AddListener(() => SelectReserved(card.id));
                cardObject.AddComponent<TabletopBoardGesture>().ConfigureRelay(parent.GetComponentInParent<ScrollRect>().transform.parent.GetComponent<TabletopBoardGesture>());
            }
            return;
        }

        var owned = CreateImage("OwnedCard" + card.id, parent, Color.white);
        owned.rectTransform.sizeDelta = new Vector2(cardWidth, cardHeight);
        owned.preserveAspect = true;
        var cardTexture = LoadTexture("Splendor/cards/" + card.id.ToString("000"));
        if (cardTexture != null) owned.sprite = MakeSprite("Splendor/cards/" + card.id.ToString("000"), cardTexture);
    }

    private int GetPlayerAtSeat(int seat)
    {
        if (playerCount == 2)
        {
            if (seat == 0) return 0;
            if (seat == 2) return 1;
            return -1;
        }
        return seat < playerCount ? seat : -1;
    }

    private void RefreshActionText()
    {
        RefreshBankAvailability();
        RefreshMarketPurchaseGlow();
        if (!gameStarted || players.Count == 0) return;
        for (var seat = 0; seat < playerSeatPanels.Length; seat++)
        {
            var player = GetPlayerAtSeat(seat);
            var isCurrent = player >= 0 && player == currentPlayer;
            reservedVisibilityButtons[seat].interactable = player >= 0 && players[player].reserved.Count > 0
                && !AnimationBusy && !ModalOpen;
            for (var color = 0; color < 5; color++)
            {
                var hasCards = player >= 0 && players[player].purchased.Any(id => cards.TryGetValue(id, out var card) && card.type == color);
                playerCardHolds[seat, color].IsAvailable = hasCards && !AnimationBusy && !ModalOpen;
            }
            playerSeatPulses[seat].SetActive(isCurrent && !gameOver && !ModalOpen);
            playerUndo[seat].interactable = isCurrent && !gameOver && !AnimationBusy && !ModalOpen && CanUndoCurrentAction;
            playerConfirm[seat].interactable = isCurrent && !gameOver && !AnimationBusy && !ModalOpen && CanConfirm();
            for (var color = 0; color < 6; color++)
            {
                var canReturn = player >= 0 && playerDisplayCounts[seat, color] > 0 && CanReturnGem(seat, color);
                playerTokenButtons[seat, color].interactable = canReturn;
                playerPulses[seat, color].SetAvailable(canReturn);
            }
        }
        foreach (var content in marketContent)
            foreach (var button in content.GetComponentsInChildren<Button>())
            {
                var outline = button.GetComponent<Outline>();
                if (outline != null) outline.enabled = button.name == "Card" + selectedCardId;
            }
        RefreshHistoryReadOnlyState();
    }

    private void RefreshMarketPurchaseGlow()
    {
        if (marketContent[0] == null) return;
        foreach (var content in marketContent)
            foreach (var pulse in content.GetComponentsInChildren<TabletopTokenPulse>(true))
            {
                var button = pulse.transform.parent.GetComponent<Button>();
                if (button == null || !button.name.StartsWith("Card")) { pulse.SetAvailable(false); continue; }
                if (!int.TryParse(button.name.Substring(4), out var id) || !cards.TryGetValue(id, out var card))
                {
                    pulse.SetAvailable(false);
                    continue;
                }
                pulse.SetAvailable(CanHighlightMarketCard(card));
            }
    }

    private void AddLog(string message)
    {
        eventLog.Insert(0, message);
        if (eventLog.Count > 12) eventLog.RemoveAt(eventLog.Count - 1);
        RefreshActionText();
    }

    private int[] ParseCost(string cost)
    {
        var result = new int[5];
        if (string.IsNullOrEmpty(cost)) return result;
        foreach (var ch in cost)
        {
            var index = Array.IndexOf(GemKeys, ch.ToString());
            if (index >= 0) result[index]++;
        }
        return result;
    }

    private void Shuffle<T>(IList<T> list)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = UnityEngine.Random.Range(0, i + 1);
            var value = list[i]; list[i] = list[j]; list[j] = value;
        }
    }

    private void Clear(Transform parent)
    {
        for (var i = parent.childCount - 1; i >= 0; i--)
        {
            var child = parent.GetChild(i);
            child.gameObject.SetActive(false);
            child.SetParent(null, false);
            Destroy(child.gameObject);
        }
    }

    private Texture2D LoadTexture(string path) { return Resources.Load<Texture2D>(path); }

    private Sprite MakeSprite(string key, Texture2D texture)
    {
        if (spriteCache.TryGetValue(key, out var cached)) return cached;
        var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);
        sprite.name = key;
        spriteCache[key] = sprite;
        return sprite;
    }

    private GameObject CreatePanel(string name, Transform parent, Color color)
    {
        var image = CreateImage(name, parent, color);
        return image.gameObject;
    }

    private Image CreateImage(string name, Transform parent, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var image = go.GetComponent<Image>(); image.color = color; image.raycastTarget = false;
        image.material = uiMaterial;
        return image;
    }

    private Transform CreateContainer(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform)); go.transform.SetParent(parent, false); return go.transform;
    }

    private Text CreateText(string name, Transform parent, string text, int size, Color color, TextAnchor alignment)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Text)); go.transform.SetParent(parent, false);
        var t = go.GetComponent<Text>(); t.text = text; t.font = uiFont; t.fontSize = size; t.color = color; t.alignment = alignment; t.horizontalOverflow = HorizontalWrapMode.Wrap; t.verticalOverflow = VerticalWrapMode.Truncate; t.raycastTarget = false; t.material = uiMaterial;
        return t;
    }

    private Button CreateButton(string name, Transform parent, string text, int size, Color color, UnityEngine.Events.UnityAction action)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button)); go.transform.SetParent(parent, false);
        var image = go.GetComponent<Image>(); image.color = new Color(color.r, color.g, color.b, 0.92f);
        image.material = uiMaterial;
        var button = go.GetComponent<Button>(); button.targetGraphic = image; button.onClick.AddListener(action);
        var colors = button.colors; colors.normalColor = image.color; colors.highlightedColor = new Color(Mathf.Min(color.r + 0.12f, 1), Mathf.Min(color.g + 0.12f, 1), Mathf.Min(color.b + 0.12f, 1), 1); colors.pressedColor = new Color(color.r * 0.75f, color.g * 0.75f, color.b * 0.75f, 1); button.colors = colors;
        if (!string.IsNullOrEmpty(text))
        {
            var label = CreateText("Label", go.transform, text, size, Color.white, TextAnchor.MiddleCenter); Stretch(label.rectTransform); label.raycastTarget = false;
        }
        return button;
    }

    private Button CreateRoundButton(string name, Transform parent, string text, int size, Color color, UnityEngine.Events.UnityAction action)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(TabletopCircleGraphic), typeof(Button));
        go.transform.SetParent(parent, false);
        var graphic = go.GetComponent<TabletopCircleGraphic>();
        graphic.material = uiMaterial; graphic.color = new Color(color.r, color.g, color.b, 0.96f); graphic.raycastTarget = true;
        var button = go.GetComponent<Button>(); button.targetGraphic = graphic; button.onClick.AddListener(action);
        button.transition = Selectable.Transition.None;
        var label = CreateText("Label", go.transform, text, size, Color.white, TextAnchor.MiddleCenter);
        Stretch(label.rectTransform); label.raycastTarget = false;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        return button;
    }

    private void ApplyActionButtonState(Button button, bool available)
    {
        var graphic = button.GetComponent<TabletopCircleGraphic>();
        if (graphic == null) return;
        var fill = available
            ? new Color(0.98f, 0.98f, 0.94f, 1f)
            : new Color(0.43f, 0.44f, 0.46f, 1f);
        graphic.color = fill;
        graphic.raycastTarget = true;
        button.transition = Selectable.Transition.None;
        var label = button.transform.Find("Label")?.GetComponent<Text>();
        if (label != null) label.color = available
            ? new Color(0.10f, 0.10f, 0.10f, 1f)
            : new Color(0.94f, 0.94f, 0.94f, 1f);
        var colors = button.colors;
        colors.normalColor = fill;
        colors.highlightedColor = fill;
        colors.pressedColor = fill;
        colors.selectedColor = fill;
        colors.disabledColor = fill;
        button.colors = colors;
    }

    private void AddUnavailableCross(Button button, string name)
    {
        var existing = button.transform.Find(name);
        if (existing != null) Destroy(existing.gameObject);
        var unavailable = new GameObject(name, typeof(RectTransform), typeof(TabletopCrossGraphic));
        unavailable.transform.SetParent(button.transform, false);
        var cross = unavailable.GetComponent<TabletopCrossGraphic>();
        cross.material = uiMaterial;
        cross.color = new Color(1f, 0.12f, 0.10f, 1f);
        cross.raycastTarget = false;
        cross.rectTransform.anchorMin = cross.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
        cross.rectTransform.sizeDelta = new Vector2(24f, 24f);
        cross.rectTransform.anchoredPosition = new Vector2(0f, -13f);
    }

    private static void Stretch(RectTransform rt) { rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero; }
    private static void StretchHorizontal(RectTransform rt, float left, float right) { rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(1, 1); rt.offsetMin = new Vector2(left, 0); rt.offsetMax = new Vector2(-right, 0); }
    private static void SetRect(RectTransform rt, float xMin, float yMin, float xMax, float yMax) { rt.anchorMin = new Vector2(xMin, yMin); rt.anchorMax = new Vector2(xMax, yMax); rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero; }
    private static void SetRect(GameObject go, float xMin, float yMin, float xMax, float yMax) { SetRect(go.GetComponent<RectTransform>(), xMin, yMin, xMax, yMax); }
}

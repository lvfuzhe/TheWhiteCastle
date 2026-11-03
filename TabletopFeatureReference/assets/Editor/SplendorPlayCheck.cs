using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Splendor.EditorTools
{
    [InitializeOnLoad]
    public static class SplendorPlayCheck
    {
        private const string Pending = "Splendor.PlayCheck.Pending";
        private static double readyAt;
        private static int stage;
        private static bool failed;
        private static string failure = "";
        private static string beforeTake, beforeReserve;
        private static int reservedId;
        private static IEnumerator replayRenderCheck;

        static SplendorPlayCheck() { EditorApplication.playModeStateChanged += StateChanged; }

        public static void Run()
        {
            stage = 0;
            failed = false;
            failure = "";
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/play-check-result.txt", "RUNNING");
            SessionState.SetBool(Pending + ".Failed", false);
            SessionState.SetString(Pending + ".Failure", "");
            SplendorBuild.ConfigureForProject();
            SplendorBuild.ValidateProject();
            SessionState.SetBool(Pending, true);
            EditorApplication.isPlaying = true;
        }

        private static void StateChanged(PlayModeStateChange state)
        {
            if (!SessionState.GetBool(Pending, false)) return;
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                readyAt = EditorApplication.timeSinceStartup + 2;
                Application.logMessageReceived += OnLog;
                EditorApplication.update += Check;
            }
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                SessionState.SetBool(Pending, false);
                failed = SessionState.GetBool(Pending + ".Failed", false);
                failure = SessionState.GetString(Pending + ".Failure", "");
                Directory.CreateDirectory("Logs");
                File.WriteAllText("Logs/play-check-result.txt", failed ? "FAIL: " + failure : "PASS: horizontally centered top/bottom player rows (1+1, 1+2, 2+2) for 2/3/4 players, top boards at 180 degrees and the bottom-left settings gear, collision checks and a full round of live turns per player count; Azul-ported final scores, 2/3/4-player saved rankings, backup recovery, repeated saves, same-name entries, read-only replay seeking and live input restoration; three reserved cards render unclipped at every seat, narrow vertical visibility toggle with state-dependent labels, hidden-card purchase guards; original deduction counters and noble-only tray, card extraction/retraction, purchase flights, long-press release/drag/multi-touch/focus handling; random starting player, 15-point closing round, previews and undo, blind reservation returns, stacks/glows, table gestures and rules regressions.");
                Debug.Log(failed ? "SPLENDOR_PLAY_CHECK_FAILED: " + failure : "SPLENDOR_PLAY_CHECK_OK");
                EditorApplication.Exit(failed ? 1 : 0);
            }
        }

        private static void OnLog(string text, string trace, LogType type)
        {
            if (type == LogType.Exception || type == LogType.Error) { failed = true; failure = text; }
        }

        private static object Field(object instance, string name)
        {
            return instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(instance);
        }

        private static void SetField(object instance, string name, object value)
        {
            instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(instance, value);
        }

        private static void Invoke(object instance, string method)
        {
            instance.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(instance, null);
        }

        private static object InvokeArgs(object instance, string method, params object[] args)
        {
            return instance.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(instance, args);
        }

        private static string RulesFingerprint(SplendorGame game)
        {
            var values = new System.Collections.Generic.List<string>();
            foreach (var name in new[] { "currentPlayer", "startingPlayer", "playerCount", "selectedCardId", "selectedMarketLevel", "gameOver", "roundEnding", "lastRoundPlayer", "winnerText", "pendingAction", "blindLocked", "blindLevel", "previewApplied", "previewRefillLevel", "previewRefillIndex" })
                values.Add(name + ":" + Field(game, name));
            foreach (var name in new[] { "bank", "pendingTake", "blindReturnedTokens", "visibleNobles", "eventLog" })
                values.Add(name + ":" + string.Join(",", ((IEnumerable)Field(game, name)).Cast<object>()));
            foreach (var name in new[] { "decks", "market" })
                foreach (IEnumerable row in (IEnumerable)Field(game, name)) values.Add(name + ":" + string.Join(",", row.Cast<object>()));
            foreach (var player in (IEnumerable)Field(game, "players")) values.Add(JsonUtility.ToJson(player));
            return string.Join("\n", values);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void Click(string name) { GameObject.Find(name).GetComponent<Button>().onClick.Invoke(); }
        private static GameObject Seat(int index) { return GameObject.Find("TableSurface").transform.Find("PlayerSeat" + index).gameObject; }
        private static int PlayerAtSeat(SplendorGame game, int seat)
        {
            return (int)game.GetType().GetMethod("GetPlayerAtSeat", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(game, new object[] { seat });
        }

        private static void CheckStartingPlayer(SplendorGame game)
        {
            var count = (int)Field(game, "playerCount");
            var starting = (int)Field(game, "startingPlayer");
            var current = (int)Field(game, "currentPlayer");
            Assert(starting >= 0 && starting < count && current == starting, "New game did not assign a valid random starting player");
            var diamondTexture = Resources.Load<Texture2D>("Splendor/original/img/fp_token");
            var markerCount = 0;
            for (var seat = 0; seat < 4; seat++)
            {
                var marker = Seat(seat).transform.Find("StartingPlayerDiamond" + seat);
                Assert(marker != null, "Starting-player diamond is missing from seat " + seat);
                var player = PlayerAtSeat(game, seat);
                var expected = player == starting;
                var image = marker.GetComponent<Image>();
                Assert(marker.gameObject.activeSelf == expected && (!expected || image.sprite != null && image.sprite.texture == diamondTexture),
                    "Starting-player diamond visibility does not match the assigned player");
                if (expected) markerCount++;
            }
            Assert(markerCount == 1, "A game must display exactly one starting-player diamond");
        }

        private static void GoHome() { Click("SettingsButton"); Click("SettingsQuit"); }
        private static void Settle(SplendorGame game)
        {
            ((TabletopMotion)Field(game, "motions")).CompleteImmediately();
            Canvas.ForceUpdateCanvases();
        }

        private static void Check()
        {
            if (EditorApplication.timeSinceStartup < readyAt) return;
            try
            {
                var game = UnityEngine.Object.FindObjectOfType<SplendorGame>();
                Assert(game != null, "Game did not start");
                var players = (IList)Field(game, "players");
                var motion = (TabletopMotion)Field(game, "motions");
                if (stage == 6)
                {
                    if (replayRenderCheck.MoveNext()) readyAt = EditorApplication.timeSinceStartup + 0.15;
                    else { replayRenderCheck = null; Finish(); }
                    return;
                }
                if (stage == 0)
                {
                    Assert(((IDictionary)Field(game, "cards")).Count == 90 && players.Count == 0, "Startup catalogues/player state");
                    Assert(GameObject.Find("StartQuit") != null, "Start close control missing");
                    Assert(GameObject.Find("StartGame") != null, "Start game control missing");
                    Assert(GameObject.Find("StartSubtitle").GetComponent<Text>().text == "\u7480\u74a8\u5b9d\u77f3", "Chinese title was not renamed");
                    Capture("play-check-start.png");
                    Click("StartPlayers3");
                    Assert(players.Count == 0 && GameObject.Find("StartScreen").activeSelf, "Choosing a player count started the game prematurely");
                    Click("StartGame");
                    Assert(players.Count == 3 && PlayerAtSeat(game, 2) == 2 && PlayerAtSeat(game, 3) == -1, "Three-player clockwise seats");
                    CheckStartingPlayer(game);
                    CheckPlayerRowLayout(game); CheckClockwiseTurns(game);
                    Capture("play-check-three-players.png", 3840, 2160);
                    GoHome(); Click("StartPlayers4"); Assert(players.Count == 0 && GameObject.Find("StartScreen").activeSelf, "Four-player selection started before confirmation"); Click("StartGame");
                    CheckStartingPlayer(game);
                    CheckReservedTrayVisibility(game);
                    CheckLayout(game);
                    CheckClockwiseTurns(game);
                    for (var seat = 0; seat < 4; seat++) SetField(players[seat], "tokens", new[] { seat + 1, 2, 0, 1, 0, 1 });
                    Invoke(game, "RefreshAll");
                    Capture("play-check-four-players.png", 3840, 2160);
                    for (var seat = 0; seat < 4; seat++)
                    {
                        CheckPlayerTotal(game, seat, ((int[])Field(players[seat], "tokens")).Sum(), true);
                        for (var color = 0; color < 6; color++) CheckPlayerPile(seat, color, ((int[])Field(players[seat], "tokens"))[color], true);
                    }
                    GoHome(); Click("StartPlayers2"); Assert(players.Count == 0 && GameObject.Find("StartScreen").activeSelf, "Two-player selection started before confirmation"); Click("StartGame");
                    Assert(players.Count == 2 && PlayerAtSeat(game, 0) == 0 && PlayerAtSeat(game, 2) == 1, "Two-player opposite seats");
                    CheckStartingPlayer(game);
                    CheckPlayerRowLayout(game); CheckClockwiseTurns(game);
                    Capture("play-check-two-players.png", 3840, 2160);
                    // Keep the remaining rule checks deterministic after verifying the random assignment.
                    SetField(game, "startingPlayer", 0);
                    SetField(game, "currentPlayer", 0);
                    Invoke(game, "RefreshAll");
                    var allControls = GameObject.Find("TableSurface").GetComponentsInChildren<Button>(true);
                    Assert(!allControls.Any(button => button.name.StartsWith("PlayerHome") || button.name.StartsWith("PlayerReset") || button.name.StartsWith("PlayerAction")), "Removed personal controls remain");
                    Assert(!GameObject.Find("PlayerUndo0").GetComponent<Button>().interactable, "Personal undo enabled without a current action");
                    var overLimitPlayer = players[0];
                    SetField(overLimitPlayer, "tokens", new[] { 2, 2, 2, 2, 1, 0 });
                    Invoke(game, "RefreshAll");
                    var overLimitStart = RulesFingerprint(game);
                    Click("BankGem0"); Click("BankGem1"); Click("BankGem2");
                    Settle(game);
                    Assert(((int[])Field(overLimitPlayer, "tokens")).Sum() == 12, "Over-limit preview was blocked before confirmation");
                    Assert(!GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "Over-limit preview can confirm before returning gems");
                    Assert(GameObject.Find("PlayerCoin3").GetComponent<Button>().interactable, "Player token return control is not enabled over the limit");
                    Click("PlayerCoin3"); Settle(game);
                    Click("PlayerCoin3"); Settle(game);
                    Assert(((int[])Field(overLimitPlayer, "tokens")).Sum() == 10, "Returning gems did not reduce the live preview to ten");
                    Assert(GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "A legal ten-token preview cannot confirm");
                    var pendingAfterReturn = (int[])Field(game, "pendingTake");
                    Assert(pendingAfterReturn.Sum() == 3, "Returning gems reopened the take action");
                    var beforeExtraGem = RulesFingerprint(game);
                    Click("BankGem3");
                    Assert(RulesFingerprint(game) == beforeExtraGem, "A new gem could be taken after returning over-limit gems");
                    Click("PlayerConfirm0");
                    Assert((int)Field(game, "currentPlayer") == 1, "Confirm could not commit after returning over-limit gems");
                    Click("SettingsButton"); Click("SettingsUndo");
                    Assert(RulesFingerprint(game) == overLimitStart, "Undo after confirmed over-limit handling did not restore the original state");
                    Click("PlayerUndo0");
                    Assert(RulesFingerprint(game) == overLimitStart, "Undo after returning gems did not restore the pre-preview token state");
                    overLimitPlayer = players[0];
                    SetField(overLimitPlayer, "tokens", new int[6]);
                    SetField(game, "bank", new[] { 4, 4, 4, 4, 4, 5 });
                    Invoke(game, "RefreshAll");
                    Click("BankGem0"); Settle(game);
                    Assert(!GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "A first chip with a same-colour pair available was treated as complete");
                    Click("BankGem0"); Settle(game);
                    Assert(GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "A same-colour pair could not confirm");
                    Click("PlayerUndo0");
                    SetField(game, "bank", new[] { 1, 1, 0, 0, 0, 5 });
                    Invoke(game, "RefreshAll");
                    Click("BankGem0"); Settle(game);
                    Assert(!GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "A first chip with another colour available was treated as complete");
                    Click("BankGem1"); Settle(game);
                    Assert(GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "Two colours with no third colour could not confirm as a short take");
                    Click("PlayerUndo0");
                    overLimitPlayer = players[0];
                    SetField(overLimitPlayer, "tokens", new int[6]);
                    SetField(game, "bank", new[] { 0, 0, 1, 0, 0, 5 });
                    Invoke(game, "RefreshAll");
                    var shortTakeStart = RulesFingerprint(game);
                    Click("BankGem2"); Settle(game);
                    Assert(((int[])Field(overLimitPlayer, "tokens"))[2] == 1, "The last available gem could not be previewed");
                    Assert(GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "A short take was not allowed when no full take remained");
                    Click("PlayerConfirm0");
                    Assert((int)Field(game, "currentPlayer") == 1, "A one-gem depleted-bank action did not confirm");
                    Click("SettingsButton"); Click("SettingsUndo");
                    Assert(RulesFingerprint(game) == shortTakeStart, "Undo did not restore a short depleted-bank action");
                    SetField(overLimitPlayer, "tokens", new int[6]);
                    SetField(game, "bank", new[] { 4, 4, 4, 4, 4, 5 });
                    Invoke(game, "RefreshAll");
                    var initial = RulesFingerprint(game);
                    Click("BankGem0");
                    Assert(motion.IsBusy && motion.FlightCount == 1, "First legal chip did not move immediately");
                    var firstTokens = (int[])Field(players[0], "tokens");
                    var firstBank = (int[])Field(game, "bank");
                    Assert(firstTokens[0] == 1 && firstBank[0] == 3, "First chip is not in the live preview: t0=" + firstTokens[0] + ", bank0=" + firstBank[0] + ", action=" + Field(game, "pendingAction") + ", preview=" + Field(game, "previewApplied"));
                    CheckPlayerPile(0, 0, 0);
                    CheckPlayerTotal(game, 0, 0);
                    Assert((int)Field(game, "currentPlayer") == 0, "A preview advanced the player");
                    Assert(!GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "Incomplete token prefix can confirm");
                    Settle(game);
                    Assert(GameObject.Find("TokenCount0").GetComponent<Text>().text == "1", "Landed token preview did not refresh player counters");
                    CheckPlayerPile(0, 0, 1);
                    CheckPlayerTotal(game, 0, 1);
                    Click("PlayerUndo0");
                    Assert(RulesFingerprint(game) == initial, "Undo did not restore the state before the token preview");
                    Click("BankGem0"); Click("BankGem0");
                    var doublePreview = RulesFingerprint(game);
                    Click("BankGem1");
                    Assert(RulesFingerprint(game) == doublePreview && motion.FlightCount == 2, "Illegal extra colour modified a double-colour preview");
                    Settle(game); Click("PlayerUndo0");
                    Assert(RulesFingerprint(game) == initial, "Double-chip preview did not roll back completely");
                    beforeTake = RulesFingerprint(game);
                    Click("BankGem0"); Click("BankGem1");
                    var twoColours = RulesFingerprint(game);
                    Click("BankGem0");
                    Assert(RulesFingerprint(game) == twoColours, "Illegal duplicate after two colours was accepted");
                    Click("BankGem2");
                    Assert(motion.IsBusy && motion.FlightCount == 3, "Each legal pickup did not animate immediately");
                    Click("PlayerConfirm0");
                    Assert((int)Field(game, "currentPlayer") == 0 && ((int[])Field(players[0], "tokens"))[0] == 1, "Busy confirmation advanced or duplicated the preview");
                    stage = 1; readyAt = EditorApplication.timeSinceStartup + 0.18; return;
                }
                if (stage == 1)
                {
                    Capture("play-check-token-motion.png");
                    stage = 2; readyAt = EditorApplication.timeSinceStartup + 0.7; return;
                }
                if (stage == 2)
                {
                    if (motion.IsBusy) return;
                    Assert((int)Field(game, "currentPlayer") == 0, "Animation landing committed the token preview automatically");
                    Assert(GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "A complete token preview cannot confirm");
                    Capture("play-check-token-preview.png", 3840, 2160);
                    Click("PlayerConfirm0");
                    Assert((int)Field(game, "currentPlayer") == 1 && !motion.IsBusy, "Final confirm replayed token motion or failed to end the turn");
                    Assert(!GameObject.Find("PlayerUndo2").GetComponent<Button>().interactable, "Personal undo can undo the previous turn");
                    var afterTake = RulesFingerprint(game);
                    Click("PlayerUndo2"); Click("PlayerConfirm2");
                    Assert(RulesFingerprint(game) == afterTake, "An empty current action rolled back or confirmed the previous player's turn");
                    Click("SettingsButton"); Click("SettingsUndo");
                    Assert(RulesFingerprint(game) == beforeTake, "Settings undo did not restore the original pre-preview state");
                    Click("BankGem0"); Click("BankGem1"); Click("BankGem2"); Settle(game); Click("PlayerConfirm0");
                    beforeReserve = RulesFingerprint(game);
                    var card = GameObject.Find("MarketContent1").GetComponentInChildren<Button>();
                    card.onClick.Invoke(); reservedId = (int)Field(game, "selectedCardId");
                    Assert(GameObject.Find("CardReserve") != null, "Selected card has no contextual reserve option");
                    var selectedOnly = RulesFingerprint(game);
                    Click("CardBuy"); Click("PlayerConfirm2");
                    Assert(!motion.IsBusy && RulesFingerprint(game) == selectedOnly, "Illegal purchase or mere card selection executed an action");
                    Capture("play-check-card-options.png");
                    var deckCount = ((IList)((IList)Field(game, "decks"))[1]).Count;
                    Click("CardReserve");
                    Assert(motion.IsBusy && motion.FlightCount >= 2, "Clicking Reserve did not immediately move card and gold");
                    Assert((int)Field(game, "currentPlayer") == 1 && ((IList)Field(players[1], "reserved")).Contains(reservedId), "Reservation preview is missing or already committed");
                    Assert(((IList)((IList)Field(game, "decks"))[1]).Count == deckCount, "A reversible reservation revealed the next deck card");
                    Click("PlayerConfirm2");
                    Assert((int)Field(game, "currentPlayer") == 1, "Busy confirmation committed the reservation");
                    stage = 3; readyAt = EditorApplication.timeSinceStartup + 0.18; return;
                }
                if (stage == 3)
                {
                    Capture("play-check-reserve-motion.png");
                    stage = 4; readyAt = EditorApplication.timeSinceStartup + 1.2; return;
                }
                if (stage == 4)
                {
                    if (motion.IsBusy) return;
                    Assert(((IList)Field(players[1], "reserved")).Contains(reservedId), "Reserved card missing after animation");
                    Assert(((int[])Field(players[1], "tokens"))[5] == 1 && (int)Field(game, "currentPlayer") == 1, "Reservation preview gold/turn");
                    Capture("play-check-reserve-preview.png", 3840, 2160);
                    Click("PlayerUndo2");
                    Assert(RulesFingerprint(game) == beforeReserve, "Personal undo failed to restore card, gold, market or deck");
                    GameObject.Find("MarketContent1").GetComponentInChildren<Button>().onClick.Invoke();
                    Click("CardReserve"); Settle(game);
                    var slot = (int)Field(game, "previewRefillIndex");
                    var deckCount = ((IList)((IList)Field(game, "decks"))[1]).Count;
                    Click("PlayerConfirm2");
                    Assert((int)Field(game, "currentPlayer") == 0 && motion.IsBusy, "Final reservation confirm did not advance and refill");
                    Settle(game);
                    Assert(((IList)((IList)Field(game, "decks"))[1]).Count == deckCount - 1 && (int)((IList)((IList)Field(game, "market"))[1])[slot] > 0, "Confirmation did not refill the original market slot exactly once");
                    Click("SettingsButton"); Click("SettingsUndo");
                    Assert(RulesFingerprint(game) == beforeReserve, "Management undo did not restore a confirmed preview");
                    GameObject.Find("MarketContent1").GetComponentInChildren<Button>().onClick.Invoke();
                    Click("CardReserve"); Settle(game); Click("PlayerConfirm2"); Settle(game);
                    CheckBoardGestures();
                    CheckBankAnimation(game);
                    CheckPurchaseUndo(game);
                    CheckPublicPayment(game);
                    CheckPaidReservePurchase(game);
                    CheckBlindDraw(game);
                    CheckReserveOverLimit(game);
                    CheckPurchasedDetails(game);
                    CheckLayout(game);
                    Capture("play-check-game.png");
                    Click("SettingsButton");
                    Capture("play-check-settings.png", 3840, 2160);
                    stage = 5; readyAt = EditorApplication.timeSinceStartup + 0.4; return;
                }
                CheckModalInput(game);
                Click("SettingsClose");
                Assert(!((GameObject)Field(game, "settingsPopup")).activeSelf, "Popup close failed");
                Assert(motion.FlightCount == 0, "Temporary motion objects remain active");
                SplendorHistoryValidation.Check(game);
                replayRenderCheck = SplendorHistoryValidation.CheckDeferredRendering(game);
                stage = 6; readyAt = EditorApplication.timeSinceStartup + 0.15;
            }
            catch (Exception error) { failed = true; failure = error.ToString(); Finish(); }
        }

        private static void CheckModalInput(SplendorGame game)
        {
            Canvas.ForceUpdateCanvases();
            var before = RulesFingerprint(game);
            Click("BankGem0"); Click("PlayerConfirm0");
            Assert(RulesFingerprint(game) == before, "Settings allowed an underlying game action");
            var board = GameObject.Find("CentralBoard").GetComponent<TabletopBoardGesture>();
            var rect = (RectTransform)board.transform;
            var position = rect.anchoredPosition;
            var pointer = new PointerEventData(EventSystem.current) { pointerId = 790, position = new Vector2(500, 500) };
            board.OnPointerDown(pointer); pointer.position += new Vector2(30, 0); board.OnDrag(pointer); board.OnPointerUp(pointer);
            Assert(rect.anchoredPosition == position, "Settings allowed a captured board drag");
            var hits = new System.Collections.Generic.List<RaycastResult>();
            var coin = GameObject.Find("BankGem0").GetComponent<RectTransform>();
            pointer.position = RectTransformUtility.WorldToScreenPoint(null, coin.position);
            EventSystem.current.RaycastAll(pointer, hits);
            Assert(hits.Count > 0 && hits[0].gameObject.transform.IsChildOf(GameObject.Find("SettingsPopup").transform), "Settings backdrop did not block the board raycast: " + string.Join(",", hits.Select(hit => hit.gameObject.name)));
            Assert(GameObject.Find("SettingsGearIcon").GetComponent<TabletopGearIcon>() != null, "The settings button lacks a drawn gear icon");
            var gear = GameObject.Find("SettingsGearIcon").GetComponent<TabletopGearIcon>();
            var mesh = gear.canvasRenderer.GetMesh();
            Debug.Log("GEAR_RENDER_CHECK: " + gear.rectTransform.rect + ", pos=" + gear.rectTransform.position + ", depth=" + gear.depth + ", vertices=" + mesh.vertexCount + ", color=" + gear.color + ", culled=" + gear.canvasRenderer.cull);
            Assert(mesh.vertexCount > 0 && !gear.canvasRenderer.cull, "The settings gear generated no visible geometry");
        }

        private static void CheckPurchaseUndo(SplendorGame game)
        {
            var originalUndo = Field(game, "undoSnapshot");
            Invoke(game, "SaveUndoState");
            var originalPosition = Field(game, "undoSnapshot");
            var players = (IList)Field(game, "players");
            SetField(players[0], "points", 14);
            var bonuses = (int[])Field(players[0], "bonuses");
            for (var i = 0; i < bonuses.Length; i++) bonuses[i] = 8;
            Invoke(game, "RefreshAll");
            var before = RulesFingerprint(game);
            GameObject.Find("MarketContent2").GetComponentInChildren<Button>().onClick.Invoke();
            CheckPaymentViews(game, 0, new int[6], false);
            Assert(GameObject.Find("CardBuy").transform.Find("Label").GetComponent<Text>().text == "购买卡"
                && GameObject.Find("CardBuy").GetComponent<Button>().interactable
                && GameObject.Find("CannotBuyCross") == null && GameObject.Find("PaymentPreviewMotion") == null,
                "Free purchase does not show its dedicated Buy Card state");
            Capture("play-check-free-purchase.png", 3840, 2160);
            Click("CardBuy");
            Assert(((TabletopMotion)Field(game, "motions")).IsBusy, "Clicking Buy did not animate immediately");
            var purchasedTargets = (Image[,])Field(game, "playerPurchasedCards");
            Assert(((IList)Field(Field(game, "motions"), "flights")).Cast<object>()
                .Any(flight => Enumerable.Range(0, 5).Any(color => (RectTransform)Field(flight, "target") == purchasedTargets[0, color].rectTransform)),
                "Purchased card still flies to the noble tray instead of its color above the gems");
            Settle(game);
            CheckPaymentViews(game, 0, new int[6], true);
            Assert(((IList)Field(players[0], "purchased")).Count == 1 && ((IList)Field(players[0], "nobles")).Count == 1, "Purchase preview did not include card and noble");
            Assert(!(bool)Field(game, "gameOver") && (int)Field(game, "currentPlayer") == 0, "Purchase preview ended the turn or game before final confirmation");
            Capture("play-check-purchase-preview.png", 3840, 2160);
            Click("PlayerUndo0");
            Assert(GameObject.Find("PublicPaymentPreview") == null && GameObject.Find("PlayerPaymentPreview0") == null, "Undo left payment previews visible");
            Assert(RulesFingerprint(game) == before, "Cancelling purchase preview did not restore score, card, noble and payments");
            GameObject.Find("MarketContent2").GetComponentInChildren<Button>().onClick.Invoke(); Click("CardBuy"); Settle(game);
            Click("PlayerConfirm0"); Settle(game);
            Assert(!(bool)Field(game, "gameOver") && (bool)Field(game, "roundEnding")
                && (int)Field(game, "currentPlayer") == 1 && (int)Field(game, "lastRoundPlayer") == 0
                && (int)Field(game, "startingPlayer") == 0,
                "Reaching 15 points ended the game before the remaining player completed the round");
            Invoke(game, "EndTurn");
            Assert((bool)Field(game, "gameOver") && ((string)Field(game, "winnerText")).Contains("玩家 1"),
                "The game did not end when the turn returned to the starting player");
            Click("SettingsButton"); Click("SettingsUndo");
            Assert(RulesFingerprint(game) == before, "Confirmed purchase undo did not restore the pre-preview state");
            SetField(game, "undoSnapshot", originalPosition); Invoke(game, "UndoLastAction");
            SetField(game, "undoSnapshot", originalUndo);
        }

        private static void CheckPaymentViews(SplendorGame game, int seat, int[] expected, bool applied)
        {
            Assert(GameObject.Find("PublicPaymentPreview") == null && GameObject.Find("PlayerPaymentPreview" + seat) == null,
                "A personal or public payment/status bar remains visible");
            var preview = (int[])Field(game, "paymentPreview");
            Assert(preview != null && preview.SequenceEqual(expected), "Payment plan differs from the calculated plan");
            Assert((bool)Field(game, "paymentApplied") == applied, "Payment preview phase flag is stale");
        }

        private static void CheckActionButtonAppearance(string name, bool available, string message)
        {
            var button = GameObject.Find(name).GetComponent<Button>();
            var circle = button.GetComponent<TabletopCircleGraphic>();
            var color = circle.color;
            var opaque = Mathf.Abs(color.a - 1f) < 0.001f;
            var expectedFill = available ? color.r > 0.90f && color.g > 0.90f && color.b > 0.86f
                : color.r > 0.25f && color.r < 0.65f && Mathf.Abs(color.r - color.g) < 0.05f && Mathf.Abs(color.g - color.b) < 0.05f;
            Assert(opaque && expectedFill, message);
        }

        private static void CheckMarketPurchaseGlow(int cardId, bool expected)
        {
            var card = GameObject.Find("Card" + cardId);
            var glowObject = card == null ? null : card.transform.Find("PurchaseGlow");
            var glow = glowObject == null ? null : glowObject.GetComponent<Image>();
            var pulse = glowObject == null ? null : glowObject.GetComponent<TabletopTokenPulse>();
            Assert(glow != null && pulse != null && pulse.IsAvailable == expected && glow.enabled == expected
                && !glow.raycastTarget, "Public card purchase glow does not match affordability");
            if (expected)
            {
                InvokeArgs(pulse, "RenderPulse", 0f);
                var bright = glow.color.a;
                InvokeArgs(pulse, "RenderPulse", 1f);
                Assert(bright - glow.color.a > 0.5f, "Affordable public card glow does not blink brightly");
            }
        }

        private static void AssertTextRendered(Text text)
        {
            var mesh = text.canvasRenderer.GetMesh();
            Assert(mesh != null && mesh.vertexCount > 0, text.name + " is clipped and has no visible text mesh");
        }

        private static void CheckBankPile(int color, int expected)
        {
            var row = GameObject.Find("BankGem" + color).transform;
            Assert(row.Find("AmountBadge/Amount").GetComponent<Text>().text == expected.ToString(), "Token count does not match its animation: color=" + color + ", expected=" + expected);
            var chips = row.GetComponentsInChildren<Image>().Count(image => image.enabled && image.color.a > 0.9f && (image.name == "Coin" || image.name.StartsWith("UnderCoin")));
            Assert(chips == expected, "Chip stack does not match its displayed quantity");
            var coin = row.Find("Coin").GetComponent<Image>();
            Assert(coin.enabled && (expected > 0 ? coin.color.a == 1f : coin.color.a > 0f && coin.color.a < 0.5f), "Empty pile does not retain a translucent gem");
        }

        private static void CheckAvailableGems(params int[] colors)
        {
            for (var color = 0; color < 6; color++)
            {
                var row = GameObject.Find("BankGem" + color);
                var glow = row.transform.Find("AvailableGlow").GetComponent<Image>();
                var expected = colors.Contains(color);
                Assert(glow.GetComponent<TabletopTokenPulse>().IsAvailable == expected && glow.enabled == expected
                    && row.GetComponent<Button>().interactable == expected, "Gem glow and legal choices disagree: color=" + color);
                Assert(!glow.raycastTarget && !row.GetComponentsInChildren<Text>().Any(text => text.name.StartsWith("Pending")), "Glow intercepts input or a pickup quantity remains");
            }
        }

        private static Transform PlayerPile(int seat, int color)
        {
            return Seat(seat).transform.Find("Resource" + color + "/PlayerTokenPile" + color);
        }

        private static void CheckPlayerPile(int seat, int color, int expected, bool rendered = false)
        {
            var pile = PlayerPile(seat, color);
            var count = pile.Find("TokenCount" + color + "Badge/TokenCount" + color).GetComponent<Text>();
            Assert(count.text == expected.ToString(), "Personal count disagrees with its animation");
            var chips = pile.GetComponentsInChildren<Image>().Count(image => image.enabled && image.color.a > 0.9f && (image.name.StartsWith("PlayerCoin") || image.name.StartsWith("UnderCoin")));
            Assert(chips == expected, "Personal chip layers do not match the count");
            var coin = pile.Find("PlayerCoin" + color).GetComponent<Image>();
            Assert(coin.enabled && (expected > 0 ? coin.color.a == 1f : coin.color.a > 0f && coin.color.a < 0.5f), "Personal empty gem is not translucent");
            var bankCount = GameObject.Find("BankGem" + color).transform.Find("AmountBadge/Amount").GetComponent<Text>();
            Assert(count.fontStyle == bankCount.fontStyle && count.color == bankCount.color
                && count.transform.parent.GetComponent<TabletopCircleGraphic>().color == bankCount.transform.parent.GetComponent<TabletopCircleGraphic>().color,
                "Personal and public number styles differ");
            if (rendered) CheckCounterCorner(count);
        }

        private static void CheckPlayerTotal(SplendorGame game, int seat, int expected, bool rendered = false)
        {
            var badge = Seat(seat).transform.Find("PlayerGemTotalBadge" + seat);
            var total = badge.Find("PlayerGemTotal" + seat).GetComponent<Text>();
            var displayTotals = (int[])Field(game, "playerDisplayTotals");
            Assert(displayTotals[seat] == expected && total.text == expected + "\n/10", "Personal gem total does not track its visible stacks");
            Assert(total.fontStyle == FontStyle.Bold && total.fontSize >= 24, "Personal gem total is not prominent");
            var rounded = badge.GetComponent<TabletopRoundedRectGraphic>();
            Assert(rounded != null && rounded.canvasRenderer.GetMesh().vertexCount >= 32 && !rounded.raycastTarget, "Personal gem total is not a rounded, non-blocking graphic");
            var resource = Seat(seat).transform.Find("Resource5").GetComponent<RectTransform>();
            var badgeRect = badge.GetComponent<RectTransform>();
            Assert(Mathf.Abs(badgeRect.anchorMax.x - badgeRect.anchorMin.x - (resource.anchorMax.x - resource.anchorMin.x)) < 0.001f
                && Mathf.Abs(badgeRect.anchorMax.y - badgeRect.anchorMin.y - (resource.anchorMax.y - resource.anchorMin.y)) < 0.001f,
                "Personal gem total frame does not match the gem frame size");
            if (rendered)
            {
                Assert(badgeRect.anchorMin.x > resource.anchorMax.x, "Personal gem total is not to the right of the gems");
            }
        }

        private static void CheckReturnGlow(int activeSeat, params int[] colors)
        {
            for (var seat = 0; seat < 4; seat++)
                for (var color = 0; color < 6; color++)
                {
                    var pile = PlayerPile(seat, color);
                    var glow = pile.Find("AvailableGlow").GetComponent<Image>();
                    var expected = seat == activeSeat && colors.Contains(color);
                    Assert(glow.enabled == expected && glow.GetComponent<TabletopTokenPulse>().IsAvailable == expected
                        && pile.Find("PlayerCoin" + color).GetComponent<Button>().interactable == expected,
                        "Personal return glow disagrees with legal return choices");
                }
        }

        private static void CheckCounterCorner(Text text)
        {
            var badge = text.transform.parent.GetComponent<RectTransform>();
            Assert(badge.anchorMin == new Vector2(0f, 1f) && badge.anchorMax == new Vector2(0f, 1f)
                && badge.anchoredPosition.x >= 0f && badge.anchoredPosition.y <= 0f, "Quantity badge is not in the top-left corner");
            AssertTextRendered(text);
        }

        private static void CheckBankAnimation(SplendorGame game)
        {
            var outerState = InvokeArgs(game, "CaptureState");
            var originalUndo = Field(game, "undoSnapshot");
            var player = ((IList)Field(game, "players"))[0];
            SetField(game, "currentPlayer", 0);
            SetField(player, "tokens", new int[6]);
            SetField(player, "reserved", new System.Collections.Generic.List<int>());
            var supply = new[] { 7, 5, 4, 3, 1, 5 };
            SetField(game, "bank", (int[])supply.Clone());
            Invoke(game, "RefreshAll");
            CheckAvailableGems(0, 1, 2, 3, 4);
            var pulse = GameObject.Find("BankGem0").transform.Find("AvailableGlow").GetComponent<TabletopTokenPulse>();
            InvokeArgs(pulse, "RenderPulse", 0f);
            var bright = pulse.GetComponent<Image>().color.a;
            InvokeArgs(pulse, "RenderPulse", 1f);
            Assert(bright - pulse.GetComponent<Image>().color.a > 0.5f, "Available gem glow does not blink");
            InvokeArgs(pulse, "RenderPulse", 0f);
            Capture("play-check-chip-stacks.png", 3840, 2160);
            for (var color = 0; color < 6; color++)
            {
                CheckBankPile(color, supply[color]);
                CheckCounterCorner(GameObject.Find("BankGem" + color).transform.Find("AmountBadge/Amount").GetComponent<Text>());
            }
            for (var level = 0; level < 3; level++) CheckCounterCorner(GameObject.Find("DeckCount" + level).GetComponent<Text>());
            var motion = (TabletopMotion)Field(game, "motions");
            var coin = GameObject.Find("BankGem0").transform.Find("Coin");
            Click("BankGem0");
            CheckBankPile(0, 6);
            CheckAvailableGems(0, 1, 2, 3, 4);
            Assert(motion.IsBusy, "Pickup counter only updated after landing");
            Click("BankGem0"); CheckBankPile(0, 5); CheckAvailableGems();
            Assert(GameObject.Find("BankGem0").transform.Find("Coin") == coin, "Updating a stack replaced an in-flight source");
            Click("BankGem1"); CheckBankPile(1, 5);
            InvokeArgs(motion, "Advance", 0.2f);
            Capture("play-check-chip-stack-pickup.png", 3840, 2160);
            CheckBankPile(0, 5);
            Settle(game); Click("PlayerUndo0"); CheckBankPile(0, 7);
            Click("BankGem4"); CheckBankPile(4, 0);
            CheckAvailableGems(0, 1, 2, 3);
            InvokeArgs(motion, "Advance", 0.25f);
            Capture("play-check-empty-gem.png", 3840, 2160);
            Assert(!GameObject.Find("BankGem4").GetComponent<Button>().interactable, "Empty pile remains selectable");
            Click("BankGem4"); CheckBankPile(4, 0);
            Settle(game); Click("PlayerUndo0"); CheckBankPile(4, 1);
            Click("BankGem3"); CheckAvailableGems(0, 1, 2, 4);
            Click("BankGem1"); CheckAvailableGems(0, 2, 4);
            Capture("play-check-available-gems.png", 3840, 2160);
            Click("BankGem4"); CheckAvailableGems();
            Settle(game); Click("PlayerUndo0"); CheckAvailableGems(0, 1, 2, 3, 4);
            Click("SettingsButton"); CheckAvailableGems();
            Click("SettingsReturn"); CheckAvailableGems(0, 1, 2, 3, 4);
            GameObject.Find("MarketContent0").GetComponentInChildren<Button>().onClick.Invoke();
            Click("CardReserve");
            CheckAvailableGems();
            Assert(((int[])Field(game, "bank"))[5] == 4, "Reservation rule preview did not award gold");
            CheckBankPile(5, 5);
            InvokeArgs(motion, "Advance", 0.10f); CheckBankPile(5, 5);
            InvokeArgs(motion, "Advance", 0.09f); CheckBankPile(5, 4);
            Assert(motion.IsBusy, "Delayed gold count only changed on landing");
            Settle(game); CheckBankPile(5, 4); Click("PlayerUndo0"); CheckBankPile(5, 5);
            GameObject.Find("MarketContent0").GetComponentInChildren<Button>().onClick.Invoke();
            Click("CardReserve"); CheckBankPile(5, 5);
            motion.SendMessage("OnApplicationFocus", false);
            CheckBankPile(5, 4);
            Assert(!motion.IsBusy, "Focus cleanup left delayed gold flying");
            Click("PlayerUndo0"); CheckBankPile(5, 5);
            InvokeArgs(game, "RestoreState", outerState); Invoke(game, "RefreshAll");
            SetField(game, "undoSnapshot", originalUndo);
        }

        private static void CheckPublicPayment(SplendorGame game)
        {
            var outerState = InvokeArgs(game, "CaptureState");
            var originalUndo = Field(game, "undoSnapshot");
            var players = (IList)Field(game, "players");
            SetField(players[0], "tokens", new[] { 0, 0, 1, 1, 0, 4 });
            SetField(players[0], "bonuses", new[] { 0, 0, 1, 0, 0 });
            var row = (IList)((IList)Field(game, "market"))[1];
            var oldPosition = row.IndexOf(41);
            if (oldPosition >= 0) { var previous = row[0]; row[0] = 41; row[oldPosition] = previous; }
            else row[0] = 41;
            Invoke(game, "RefreshAll");
            var before = RulesFingerprint(game);
            CheckMarketPurchaseGlow(41, true);
            var reservedBeforeLimitCheck = ((IList)Field(players[0], "reserved")).Cast<int>().ToArray();
            var fullHandAtStart = (IList)Field(players[0], "reserved");
            fullHandAtStart.Clear(); fullHandAtStart.Add(41); fullHandAtStart.Add(42); fullHandAtStart.Add(43);
            Invoke(game, "RefreshAll");
            Click("Card41");
            var unavailableReserve = GameObject.Find("CardReserve");
            var reserveButton = unavailableReserve == null ? null : unavailableReserve.GetComponent<Button>();
            var reserveCrossObject = unavailableReserve == null ? null : unavailableReserve.transform.Find("CannotReserveCross");
            var reserveCross = reserveCrossObject == null ? null : reserveCrossObject.GetComponent<TabletopCrossGraphic>();
            Canvas.ForceUpdateCanvases();
            var reserveMesh = reserveCross == null ? null : reserveCross.canvasRenderer.GetMesh();
            Assert(reserveButton != null && !reserveButton.interactable && reserveCross != null && reserveCross.transform.parent == unavailableReserve.transform
                && reserveCross.color.r > 0.9f && reserveCross.color.a == 1f
                && reserveMesh != null && reserveMesh.vertexCount > 0,
                "A full three-card hand did not show the disabled Reserve/red-cross state");
            CheckActionButtonAppearance("CardReserve", false, "Full-hand Reserve button is not an opaque gray action button");
            Click("CardCancel");
            fullHandAtStart.Clear(); foreach (var reservedId in reservedBeforeLimitCheck) fullHandAtStart.Add(reservedId);
            Invoke(game, "RefreshAll");
            Click("Card41");
            CheckMarketPurchaseGlow(41, false);
            var expected = new[] { 0, 0, 1, 1, 0, 4 };
            CheckPaymentViews(game, 0, expected, false);
            var previewMotion = GameObject.Find("PaymentPreviewMotion").GetComponent<TabletopMotion>();
            Assert(previewMotion.IsBusy && previewMotion.FlightCount == expected.Sum(), "Public card selection did not animate the held payment into the cost button");
            Assert(GameObject.Find("CardBuy").transform.Find("Label").GetComponent<Text>().text == "花费", "Cost button still says Buy");
            Assert(GameObject.Find("CannotBuyCross") == null, "Affordable card shows a red cross");
            CheckActionButtonAppearance("CardBuy", true, "Affordable Buy button is not an opaque white action button");
            var firstFlight = previewMotion.transform.GetChild(0).GetComponent<RectTransform>();
            var source = PlayerPile(0, 2).Find("PlayerCoin2").GetComponent<RectTransform>();
            var selectedState = RulesFingerprint(game);
            Assert(Vector3.Distance(firstFlight.position, source.TransformPoint(source.rect.center)) < 1f, "Payment preview does not start at the current player's actual gem pile");
            var paidTargets = GameObject.Find("CardBuy").GetComponentsInChildren<Image>()
                .Where(image => image.name.StartsWith("BuyPaymentGem")).ToArray();
            Assert(paidTargets.Length == expected.Sum() && paidTargets.All(image => image.GetComponentsInChildren<Text>().Length == 0),
                "Paid Cost does not show one stacked gem per required chip without number labels");
            Assert(paidTargets.Any(image => image.GetComponent<CanvasGroup>().alpha < 1f),
                "Cost tokens appeared before their preview flights landed");
            InvokeArgs(previewMotion, "Advance", 0.35f);
            Assert(Vector3.Distance(firstFlight.position, source.TransformPoint(source.rect.center)) > 5f, "Payment preview flight does not move");
            Capture("play-check-cost-preview-motion.png", 3840, 2160);
            previewMotion.CompleteImmediately();
            Assert(GameObject.Find("CardBuy").GetComponentsInChildren<Image>().Count(image => image.name.StartsWith("BuyPaymentGem5_")) == 4, "Round Cost button does not show four stacked gold gems after applying discounts");
            Assert(!((TabletopMotion)Field(game, "motions")).IsBusy && ((int[])Field(players[0], "tokens")).SequenceEqual(expected), "Viewing payment prematurely consumed tokens");
            Assert(RulesFingerprint(game) == selectedState, "Cost preview flight changed rule data");
            CheckPlayerTotal(game, 0, 0);
            for (var color = 0; color < 6; color++) CheckPlayerPile(0, color, 0);
            Capture("play-check-public-payment-options.png", 3840, 2160);
            Assert(GameObject.Find("CardBuy").GetComponent<TabletopCircleGraphic>().canvasRenderer.GetMesh().vertexCount > 0, "Round Buy button is not rendered");
            Click("CardCancel");
            Assert(RulesFingerprint(game) == before && GameObject.Find("PublicPaymentPreview") == null && GameObject.Find("PlayerPaymentPreview0") == null, "X cancellation did not clear both payment views");
            Click("Card41"); Click("CardBuy"); Settle(game);
            CheckPaymentViews(game, 0, expected, true);
            Assert(((int[])Field(players[0], "tokens")).Sum() == 0 && (int)Field(game, "currentPlayer") == 0, "Actual public-card payment did not match its preview");
            Capture("play-check-public-payment-spent.png", 3840, 2160);
            Click("SettingsButton"); Click("SettingsReturn");
            CheckPaymentViews(game, 0, expected, true);
            Click("PlayerUndo0");
            Assert(RulesFingerprint(game) == before && GameObject.Find("PublicPaymentPreview") == null, "Purchase rollback left a payment preview or changed rule data");
            SetField(players[0], "tokens", new[] { 0, 0, 1, 1, 0, 1 });
            Invoke(game, "RefreshAll");
            CheckMarketPurchaseGlow(41, false);
            Click("Card41");
            var unavailableState = RulesFingerprint(game);
            Assert(GameObject.Find("CardBuy").transform.Find("Label").GetComponent<Text>().text == "购买",
                "Unaffordable card does not show Buy with its red cross");
            var cross = GameObject.Find("CannotBuyCross").GetComponent<TabletopCrossGraphic>();
            Canvas.ForceUpdateCanvases();
            Assert(!GameObject.Find("CardBuy").GetComponent<Button>().interactable && cross.color.r > 0.9f
                && !cross.raycastTarget && cross.canvasRenderer.GetMesh().vertexCount > 0
                && cross.transform.parent == GameObject.Find("CardBuy").transform
                && Mathf.Abs(cross.rectTransform.anchoredPosition.y) + cross.rectTransform.sizeDelta.y * 0.5f < 33f,
                "Unaffordable card lacks a rendered red cross inside the disabled cost button");
            CheckActionButtonAppearance("CardBuy", false, "Unaffordable Buy button is not an opaque gray action button");
            Assert(GameObject.Find("PaymentPreviewMotion") == null
                && !GameObject.Find("CardBuy").GetComponentsInChildren<Image>().Any(image => image.name.StartsWith("BuyPaymentGem")),
                "Unaffordable card shows payment gems instead of the Buy/red cross state");
            Click("CardBuy");
            Assert(RulesFingerprint(game) == unavailableState, "Unaffordable cost button changed game state");
            Capture("play-check-unaffordable-cost.png", 3840, 2160);
            Click("CardCancel");
            SetField(players[0], "tokens", expected);
            Invoke(game, "RefreshAll");
            Click("Card41");
            previewMotion = GameObject.Find("PaymentPreviewMotion").GetComponent<TabletopMotion>();
            Click("CardCancel");
            Assert(!previewMotion.IsBusy && GameObject.Find("PaymentPreviewMotion") == null, "Cancelling left payment preview flights alive");
            Click("Card41");
            previewMotion = GameObject.Find("PaymentPreviewMotion").GetComponent<TabletopMotion>();
            var other = row.Cast<int>().First(id => id > 0 && id != 41);
            Click("Card" + other);
            Assert(!previewMotion.IsBusy && GameObject.Find("PaymentPreviewMotion") != previewMotion.gameObject, "Switching cards kept stale payment preview flights");
            Click("Card41");
            Click("SettingsButton");
            Assert(GameObject.Find("PaymentPreviewMotion") == null, "Opening settings left cost preview flights visible");
            Click("SettingsReturn");
            Assert(GameObject.Find("PaymentPreviewMotion") != null && GameObject.Find("CannotBuyCross") == null,
                "Closing settings did not restore the affordable cost state");
            Click("CardCancel");
            InvokeArgs(game, "RestoreState", outerState); Invoke(game, "RefreshAll");
            SetField(game, "undoSnapshot", originalUndo);
        }

        private static void CheckReservedTrayVisibility(SplendorGame game)
        {
            var originalState = InvokeArgs(game, "CaptureState");
            var originalUndo = Field(game, "undoSnapshot");
            var visibility = (bool[])Field(game, "reservedVisible");
            var originalVisibility = (bool[])visibility.Clone();
            var players = (IList)Field(game, "players");
            for (var player = 0; player < players.Count; player++)
            {
                SetField(players[player], "reserved", new System.Collections.Generic.List<int> { 1 + player, 41 + player, 71 + player });
                SetField(players[player], "bonuses", new[] { 8, 8, 8, 8, 8 });
            }
            Array.Clear(visibility, 0, visibility.Length);
            Invoke(game, "RefreshAll");
            Capture("play-check-reserved-trays-hidden.png", 3840, 2160);
            for (var seat = 0; seat < 4; seat++)
            {
                CheckReservedTrayRendering(game, seat, false);
                SetField(game, "currentPlayer", PlayerAtSeat(game, seat));
                Invoke(game, "RefreshAll");
                var before = RulesFingerprint(game);
                var reserved = ((IList)Field(players[PlayerAtSeat(game, seat)], "reserved")).Cast<int>().ToArray();
                // Event callbacks and direct selection must both respect hidden hands.
                GameObject.Find("Reserved" + reserved[0]).GetComponent<Button>().onClick.Invoke();
                InvokeArgs(game, "SelectReserved", reserved[0]);
                Assert(RulesFingerprint(game) == before && GameObject.Find("CardBuy") == null,
                    "A hidden reserved card exposed its purchase menu");
                Click("ReservedVisibility" + seat);
                CheckReservedTrayRendering(game, seat, true);
                Assert(RulesFingerprint(game) == before, "Showing reserved cards changed rule data");
            }
            Capture("play-check-reserved-trays-shown.png", 3840, 2160);
            SetField(game, "currentPlayer", 0);
            Invoke(game, "RefreshAll");
            Click("Reserved1");
            var stalePurchase = GameObject.Find("CardBuy").GetComponent<Button>().onClick;
            Click("ReservedVisibility0");
            var hiddenState = RulesFingerprint(game);
            stalePurchase.Invoke();
            Assert(GameObject.Find("CardBuy") == null && (int)Field(game, "selectedCardId") == -1
                && RulesFingerprint(game) == hiddenState, "Hiding a selected reserved card left a stale purchase action");
            CheckReservedTrayRendering(game, 0, false);
            InvokeArgs(game, "RestoreState", originalState);
            Array.Copy(originalVisibility, visibility, visibility.Length);
            SetField(game, "undoSnapshot", originalUndo);
            Invoke(game, "RefreshAll");
        }

        private static void CheckReservedTrayRendering(SplendorGame game, int seat, bool shown)
        {
            Canvas.ForceUpdateCanvases();
            var board = Seat(seat).GetComponent<RectTransform>();
            var viewport = board.Find("PlayerReservedViewport" + seat).GetComponent<RectTransform>();
            var content = viewport.GetComponent<ScrollRect>().content;
            var size = GameObject.Find("MarketContent0").GetComponent<GridLayoutGroup>().cellSize
                * GameObject.Find("CentralBoard").transform.localScale.x;
            Assert(content.childCount == 3 && Mathf.Abs(viewport.rect.width - (size.x * 3f + 18f)) < 0.1f
                && Mathf.Abs(viewport.rect.height - (size.y + 4f)) < 0.1f,
                "The reserved tray does not fit three public-sized cards with padding");
            Assert(!viewport.GetComponent<ScrollRect>().horizontal && !viewport.GetComponent<ScrollRect>().vertical,
                "The reserved tray unexpectedly scrolls");
            var toggle = board.Find("ReservedVisibility" + seat).GetComponent<Button>();
            var toggleRect = toggle.GetComponent<RectTransform>();
            var label = toggle.transform.Find("Label").GetComponent<Text>();
            Assert(label.text == (shown ? "隐\n藏" : "显\n示") && label.fontSize >= 16
                && toggleRect.rect.width >= 32f && toggleRect.rect.width <= 40f && toggleRect.rect.height >= 60f
                && label.preferredHeight <= label.rectTransform.rect.height + 0.5f,
                "The narrow vertical Show/Hide toggle clips its label or disagrees with the card visibility");
            AssertTextRendered(label);
            var corners = new Vector3[4];
            toggleRect.GetWorldCorners(corners);
            Assert(Mathf.Abs(corners.Select(p => board.InverseTransformPoint(p)).Min(p => p.x)
                - (board.rect.xMin + board.rect.width * 0.025f)) < 0.1f,
                "The Show/Hide toggle does not align with the player board's left content margin");
            Assert(corners.Select(p => viewport.InverseTransformPoint(p)).Max(p => p.x) < viewport.rect.xMin,
                "The Show/Hide toggle overlaps the reserved cards");
            var nobles = board.Find("PlayerNoblesViewport" + seat).GetComponent<RectTransform>();
            nobles.GetWorldCorners(corners);
            var nobleCorners = corners.Select(p => viewport.InverseTransformPoint(p)).ToArray();
            Assert(Mathf.Abs(nobleCorners.Min(p => p.x) - viewport.rect.xMax - 8f) < 0.1f
                && nobles.rect.width > 200f,
                "The widened noble tray does not follow the reserved tray with an eight-pixel gap");
            Assert(Mathf.Abs(nobles.rect.height - viewport.rect.height) < 0.1f
                && Mathf.Abs(nobleCorners.Min(p => p.y) - viewport.rect.yMin) < 0.1f
                && Mathf.Abs(nobleCorners.Max(p => p.y) - viewport.rect.yMax) < 0.1f,
                "The noble and reserved trays differ in height or vertical alignment");
            foreach (RectTransform card in content)
            {
                var image = card.GetComponent<Image>();
                Assert(Mathf.Abs(card.rect.width - size.x) < 0.1f && Mathf.Abs(card.rect.height - size.y) < 0.1f,
                    "A reserved card collapsed or differs from the public card size");
                var id = int.Parse(card.name.Substring("Reserved".Length));
                var record = ((IDictionary)Field(game, "cards"))[id];
                var path = shown ? "Splendor/cards/" + id.ToString("000")
                    : "Splendor/card_backs/base_" + (int)Field(record, "lvl");
                Assert(image.sprite != null && image.sprite.texture == Resources.Load<Texture2D>(path)
                    && image.canvasRenderer.GetMesh().vertexCount > 0 && !image.canvasRenderer.cull,
                    "A reserved card face/back is missing or not rendered at seat " + seat);
                card.GetWorldCorners(corners);
                foreach (var corner in corners)
                {
                    var point = viewport.InverseTransformPoint(corner);
                    Assert(point.x >= viewport.rect.xMin - 0.1f && point.x <= viewport.rect.xMax + 0.1f
                        && point.y >= viewport.rect.yMin - 0.1f && point.y <= viewport.rect.yMax + 0.1f,
                        "The reserved tray clips a card at seat " + seat);
                }
            }
        }

        private static void CheckPaidReservePurchase(SplendorGame game)
        {
            var originalUndo = Field(game, "undoSnapshot");
            Invoke(game, "SaveUndoState");
            var originalPosition = Field(game, "undoSnapshot");
            SetField(game, "currentPlayer", 1);
            var players = (IList)Field(game, "players");
            var player = players[1];
            SetField(player, "reserved", new System.Collections.Generic.List<int> { 41 });
            SetField(player, "tokens", new[] { 0, 0, 1, 1, 0, 4 });
            SetField(player, "bonuses", new[] { 0, 0, 1, 0, 0 });
            ((bool[])Field(game, "reservedVisible"))[2] = true;
            Invoke(game, "RefreshAll");
            var id = (int)((IList)Field(player, "reserved"))[0];
            var before = RulesFingerprint(game);
            Click("Reserved" + id);
            var expectedPayment = new[] { 0, 0, 1, 1, 0, 4 };
            Assert(((TabletopMotion)Field(game, "motions")).FlightCount == 0, "Selecting a hand card immediately spent tokens");
            CheckPaymentViews(game, 2, expectedPayment, false);
            var costMotion = GameObject.Find("PaymentPreviewMotion").GetComponent<TabletopMotion>();
            var source = PlayerPile(2, 2).Find("PlayerCoin2").GetComponent<RectTransform>();
            Assert(Vector3.Distance(costMotion.transform.GetChild(0).position, source.TransformPoint(source.rect.center)) < 1f,
                "Bottom player's hand payment animation starts at the wrong seat");
            costMotion.CompleteImmediately();
            Assert(GameObject.Find("CardBuy").transform.Find("Label").GetComponent<Text>().text == "花费"
                && GameObject.Find("CardBuy").GetComponentsInChildren<Image>().Count(image => image.name.StartsWith("BuyPaymentGem5_")) == 4,
                "Hand card does not show its paid Cost state with stacked gems after the animation");
            Capture("play-check-hand-payment-options.png", 3840, 2160);
            var bankBeforePayment = (int[])((int[])Field(game, "bankDisplayCounts")).Clone();
            Click("CardBuy");
            Assert(((TabletopMotion)Field(game, "motions")).FlightCount > 1, "Reserved-card purchase did not immediately animate payments");
            CheckAvailableGems();
            CheckPlayerPile(2, 2, 0); CheckPlayerPile(2, 3, 1); CheckPlayerPile(2, 5, 4);
            var motion = (TabletopMotion)Field(game, "motions");
            for (var color = 0; color < 6; color++) CheckBankPile(color, bankBeforePayment[color]);
            InvokeArgs(motion, "Advance", 0.50f);
            CheckPlayerPile(2, 3, 0); CheckPlayerPile(2, 5, 0);
            CheckBankPile(2, bankBeforePayment[2] + 1);
            CheckBankPile(3, bankBeforePayment[3]); CheckBankPile(5, bankBeforePayment[5]);
            InvokeArgs(motion, "Advance", 0.04f);
            CheckBankPile(3, bankBeforePayment[3] + 1); CheckBankPile(5, bankBeforePayment[5]);
            motion.SendMessage("OnApplicationPause", true);
            CheckBankPile(5, bankBeforePayment[5] + 4);
            Assert(!motion.IsBusy && (int)Field(game, "currentPlayer") == 1, "Pausing committed the preview or left its animation active");
            Assert(((IList)Field(player, "reserved")).Count == 0 && ((IList)Field(player, "purchased")).Contains(id), "Reserved-card preview did not transfer the card");
            CheckPaymentViews(game, 2, expectedPayment, true);
            Assert(((int[])Field(player, "tokens")).Sum() == 0, "Actual hand-card payment differed from the displayed plan");
            CheckPlayerTotal(game, 2, 0);
            Capture("play-check-dual-payment-spent.png", 3840, 2160);
            Click("PlayerUndo2");
            Assert(RulesFingerprint(game) == before, "Paid preview undo did not restore tokens and reserved card");
            Click("Reserved" + id); Click("CardBuy"); Settle(game); Click("PlayerConfirm2");
            Assert(GameObject.Find("PublicPaymentPreview") == null && GameObject.Find("PlayerPaymentPreview2") == null, "Final confirmation left payment previews visible");
            Assert((int)Field(game, "currentPlayer") == 0 && !motion.IsBusy, "Final reserved-card confirmation repeated the payment animation");
            Click("SettingsButton"); Click("SettingsUndo");
            Assert(RulesFingerprint(game) == before, "Management undo of a paid purchase failed");
            SetField(game, "undoSnapshot", originalPosition); Invoke(game, "UndoLastAction");
            SetField(game, "undoSnapshot", originalUndo);
        }

        private static void CheckBlindDraw(SplendorGame game)
        {
            var outerState = InvokeArgs(game, "CaptureState");
            var originalUndo = Field(game, "undoSnapshot");
            var players = (IList)Field(game, "players");
            SetField(players[0], "tokens", new[] { 2, 2, 2, 2, 2, 0 });
            ((int[])Field(game, "bank"))[5] = 5;
            Invoke(game, "RefreshAll");
            var initial = RulesFingerprint(game);
            var oldDeck = ((IList)((IList)Field(game, "decks"))[0]).Cast<int>().ToArray();
            Assert(GameObject.Find("DeckCount0").GetComponent<Text>().text == oldDeck.Length.ToString(), "Initial deck badge is stale");
            var oldReserveCount = ((IList)Field(players[0], "reserved")).Count;
            var motion = (TabletopMotion)Field(game, "motions");
            Click("DeckButton0");
            Assert(!motion.IsBusy && !(bool)Field(game, "blindLocked") && !(bool)Field(game, "previewApplied"), "Selecting a hidden deck drew or reserved a card");
            Assert((int)Field(game, "selectedCardId") == -1 && GameObject.Find("BlindCandidate") == null, "Hidden deck selection exposed the top card");
            Assert(((IList)((IList)Field(game, "decks"))[0]).Cast<int>().SequenceEqual(oldDeck), "Hidden deck selection changed deck order");
            Assert(GameObject.Find("DeckCount0").GetComponent<Text>().text == oldDeck.Length.ToString(), "Selecting a deck reduced its displayed count");
            Assert(((IList)Field(players[0], "reserved")).Count == oldReserveCount && ((int[])Field(players[0], "tokens"))[5] == 0, "Hidden deck selection moved a card or gold into the hand");
            var menu = GameObject.Find("CardContextActions");
            Assert(menu.GetComponentsInChildren<Button>().Length == 2 && GameObject.Find("CardCancel") != null && GameObject.Find("CardReserve") != null && GameObject.Find("CardBuy") == null, "Hidden deck must offer exactly X and Reserve");
            Assert(GameObject.Find("DeckButton0").GetComponent<Outline>().enabled, "Selected deck is not highlighted");
            Click("PlayerConfirm0");
            Assert(!motion.IsBusy && (int)Field(game, "currentPlayer") == 0, "Final confirmation bypassed the deck Reserve button");
            Capture("play-check-deck-selection.png", 3840, 2160);
            AssertTextRendered(GameObject.Find("CardCancel").transform.Find("Label").GetComponent<Text>());
            foreach (var edge in menu.GetComponentsInChildren<Image>().Where(image => image.name.StartsWith("SelectionEdge")))
                Assert(edge.canvasRenderer.GetMesh().vertexCount > 0 && edge.color.r > 0.9f, "Selected deck highlight is not rendered");
            Click("CardCancel");
            Assert(RulesFingerprint(game) == initial, "Cancelling a hidden deck selection changed the position");
            Click("DeckButton0");
            var deckSelection = RulesFingerprint(game);
            Click("SettingsButton"); Click("SettingsReturn");
            Assert(GameObject.Find("CardReserve") != null && RulesFingerprint(game) == deckSelection, "Closing settings lost the selected deck menu");
            Click("CardReserve");
            Assert((bool)Field(game, "blindLocked") && motion.IsBusy, "Deck Reserve did not lock and move a card");
            Assert(motion.GetComponentsInChildren<Image>().All(image => image.sprite == GameObject.Find("Deck0").GetComponent<Image>().sprite || image.sprite.texture == Resources.Load<Texture2D>("Splendor/sprites/tokens/gold")), "Hidden card face was exposed before it reached the hand");
            Assert(GameObject.Find("CardReserve") == null && GameObject.Find("BlindCandidate") == null, "A stale Reserve menu or early hand candidate remains");
            Assert(((IList)((IList)Field(game, "decks"))[0]).Count == oldDeck.Length - 1, "Reserve did not draw exactly one card");
            Assert(GameObject.Find("DeckCount0").GetComponent<Text>().text == (oldDeck.Length - 1).ToString(), "Deck count did not decrease when the card flew out");
            var id = (int)((IList)Field(players[0], "reserved"))[oldReserveCount];
            Assert(id == oldDeck.Last() && ((int[])Field(players[0], "tokens")).Sum() == 11, "Blind Reserve did not draw the top card and award gold");
            Settle(game);
            var lockedState = RulesFingerprint(game);
            var hiddenCandidate = GameObject.Find("Reserved" + id).GetComponent<Image>();
            Assert(hiddenCandidate.sprite != null && hiddenCandidate.sprite.texture == Resources.Load<Texture2D>("Splendor/card_backs/base_1"), "Reserved hand is not hidden by default: "
                + (hiddenCandidate.sprite == null ? "null" : hiddenCandidate.sprite.name) + ", visible=" + ((bool[])Field(game, "reservedVisible"))[0]);
            Assert(!GameObject.Find("Reserved" + id).GetComponent<Button>().interactable, "Hidden reserved card remains clickable");
            Click("ReservedVisibility0");
            var shownCandidate = GameObject.Find("Reserved" + id).GetComponent<Image>();
            Assert(shownCandidate.sprite.texture == Resources.Load<Texture2D>("Splendor/cards/" + id.ToString("000"))
                && GameObject.Find("Reserved" + id).GetComponent<Button>().interactable, "Reserved visibility toggle did not reveal or enable the card");
            Assert(!GameObject.Find("PlayerUndo0").GetComponent<Button>().interactable && !GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "Blind reserve bypasses lock or over-limit confirmation");
            Click("PlayerUndo0"); Click("BankGem0");
            GameObject.Find("MarketContent0").GetComponentInChildren<Button>().onClick.Invoke();
            Click("DeckButton1");
            Assert(RulesFingerprint(game) == lockedState, "Blind reserve could be rerolled or exchanged");
            Click("SettingsButton");
            Assert(!GameObject.Find("SettingsUndo").GetComponent<Button>().interactable, "Settings can undo a blind reserve");
            Click("SettingsUndo");
            Assert(RulesFingerprint(game) == lockedState && GameObject.Find("CardReserve") == null, "A closed menu restored a consumed blind Reserve action");
            Capture("play-check-blind-locked.png", 3840, 2160);
            var candidate = GameObject.Find("Reserved" + id).GetComponent<Image>();
            Assert(!candidate.canvasRenderer.cull && candidate.GetComponentInParent<Mask>() != null, "Top player's rotated mask hid the reserved card");
            var bankBeforeReturn = ((int[])Field(game, "bank"))[0];
            Click("PlayerCoin0"); CheckBankPile(0, bankBeforeReturn);
            var returningState = RulesFingerprint(game);
            Click("PlayerUndo0");
            Assert(RulesFingerprint(game) == returningState, "Undo modified a chip return before its animation landed");
            InvokeArgs(Field(game, "motions"), "Advance", 0.20f); CheckBankPile(0, bankBeforeReturn);
            Settle(game); CheckBankPile(0, bankBeforeReturn + 1);
            Assert(GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "Blind reserve could not return an excess gem");
            Assert(GameObject.Find("PlayerUndo0").GetComponent<Button>().interactable, "Personal Undo cannot undo a chip return after blind reserve");
            Capture("play-check-blind-return-undo-ready.png", 3840, 2160);
            Click("PlayerUndo0");
            Assert(RulesFingerprint(game) == lockedState && !motion.IsBusy, "Undo did not restore only the returned gem while keeping the blind reservation");
            CheckBankPile(0, bankBeforeReturn); CheckPlayerPile(0, 0, 2);
            Assert(!GameObject.Find("PlayerUndo0").GetComponent<Button>().interactable && !GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "Undo crossed the blind boundary or left over-limit confirmation enabled");
            CheckReturnGlow(0, 0, 1, 2, 3, 4, 5);
            Click("PlayerUndo0"); Click("BankGem1"); Click("DeckButton1");
            Assert(RulesFingerprint(game) == lockedState, "A second undo or new action changed the reserved hidden card");
            Capture("play-check-blind-return-undone.png", 3840, 2160);
            Click("PlayerCoin5"); Settle(game);
            CheckPlayerPile(0, 5, 0);
            Assert(GameObject.Find("PlayerUndo0").GetComponent<Button>().interactable, "Returning gold cannot be undone after blind reserve");
            Click("PlayerUndo0");
            Assert(RulesFingerprint(game) == lockedState, "Undo of returned gold changed the blind card or original gold award");
            CheckPlayerPile(0, 5, 1); CheckBankPile(5, 4);
            Click("PlayerCoin1");
            motion.SendMessage("OnApplicationFocus", false);
            Assert(!motion.IsBusy && GameObject.Find("PlayerUndo0").GetComponent<Button>().interactable, "Focus completion lost partial undo");
            Click("SettingsButton");
            Assert(GameObject.Find("SettingsUndo").GetComponent<Button>().interactable, "Settings Undo cannot undo only the returned chip");
            Click("SettingsUndo");
            Assert(RulesFingerprint(game) == lockedState && !((GameObject)Field(game, "settingsPopup")).activeSelf, "Settings Undo crossed the blind boundary");
            Click("PlayerCoin0"); Settle(game);
            Click("PlayerConfirm0");
            Assert(!motion.IsBusy && (int)Field(game, "currentPlayer") == 1, "Final blind confirmation replayed an animation or did not end the turn");
            Assert(((IList)Field(players[0], "reserved")).Count == oldReserveCount + 1 && Field(game, "undoSnapshot") == null, "Blind reserve duplicated its card or created an undo snapshot");
            Assert(((int[])Field(game, "blindReturnedTokens")).Sum() == 0, "Confirmed turn retained reversible chip returns");
            var committed = RulesFingerprint(game);
            Click("PlayerUndo2"); Click("SettingsButton"); Click("SettingsUndo");
            Assert(RulesFingerprint(game) == committed, "A later turn can undo the blind reservation or its returns");
            InvokeArgs(game, "RestoreState", outerState); Invoke(game, "RefreshAll");
            SetField(game, "undoSnapshot", originalUndo);
        }

        private static void CheckReserveOverLimit(SplendorGame game)
        {
            var outerState = InvokeArgs(game, "CaptureState");
            var originalUndo = Field(game, "undoSnapshot");
            var players = (IList)Field(game, "players");
            SetField(game, "currentPlayer", 0);
            SetField(players[0], "tokens", new[] { 4, 3, 2, 1, 0, 0 });
            SetField(game, "bank", new[] { 4, 4, 4, 4, 4, 5 });
            Invoke(game, "RefreshAll");
            var before = RulesFingerprint(game);
            CheckReturnGlow(-1);
            GameObject.Find("MarketContent0").GetComponentInChildren<Button>().onClick.Invoke();
            Click("CardReserve");
            CheckReturnGlow(-1); CheckPlayerPile(0, 5, 0);
            Settle(game);
            CheckPlayerPile(0, 5, 1); CheckReturnGlow(0, 0, 1, 2, 3, 5);
            Capture("play-check-personal-return-glow.png", 3840, 2160);
            Assert(((int[])Field(players[0], "tokens")).Sum() == 11, "Reserve with ten gems did not preview the gold token");
            Assert(!GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "Reserve over ten was confirmable before returning a gem");
            Assert(GameObject.Find("PlayerCoin0").GetComponent<Button>().interactable, "Reserve over ten did not enable player gem return");
            Click("SettingsButton"); CheckReturnGlow(-1);
            Click("SettingsReturn"); CheckReturnGlow(0, 0, 1, 2, 3, 5);
            Click("PlayerCoin5"); CheckPlayerPile(0, 5, 0); CheckReturnGlow(-1);
            Settle(game); CheckPlayerPile(0, 5, 0); CheckReturnGlow(-1);
            Capture("play-check-personal-after-return.png", 3840, 2160);
            Click("PlayerUndo0");
            Assert(RulesFingerprint(game) == before, "Undo after returning gold did not restore the action");
            CheckPlayerPile(0, 0, 4); CheckPlayerPile(0, 5, 0); CheckReturnGlow(-1);
            GameObject.Find("MarketContent0").GetComponentInChildren<Button>().onClick.Invoke();
            Click("CardReserve"); Settle(game); CheckReturnGlow(0, 0, 1, 2, 3, 5);
            Click("PlayerCoin0"); CheckPlayerPile(0, 0, 3); CheckReturnGlow(-1);
            Settle(game); CheckReturnGlow(-1);
            Assert(((int[])Field(players[0], "tokens")).Sum() == 10 && GameObject.Find("PlayerConfirm0").GetComponent<Button>().interactable, "Returning a gem did not enable reserve confirmation");
            Click("PlayerConfirm0");
            Assert((int)Field(game, "currentPlayer") == 1, "Reserve confirmation did not end the turn");
            InvokeArgs(game, "RestoreState", outerState);
            SetField(game, "undoSnapshot", originalUndo);
            Invoke(game, "RefreshAll");
        }

        private static void CheckPurchasedDetails(SplendorGame game)
        {
            Settle(game);
            var originalState = InvokeArgs(game, "CaptureState");
            var originalUndo = Field(game, "undoSnapshot");
            var players = (IList)Field(game, "players");
            var catalogue = (IDictionary)Field(game, "cards");
            var owned = catalogue.Values.Cast<object>().Where(card => (int)Field(card, "type") == 0)
                .Select(card => (int)Field(card, "id")).OrderBy(id => id).ToList();
            foreach (var player in players)
            {
                SetField(player, "purchased", new System.Collections.Generic.List<int>(owned));
                SetField(player, "bonuses", new[] { owned.Count, 0, 0, 0, 0 });
                SetField(player, "nobles", new System.Collections.Generic.List<int> { 1 });
            }
            Invoke(game, "RefreshAll");
            var before = RulesFingerprint(game);
            var mini = ((Image[,])Field(game, "playerPurchasedCards"))[0, 0];
            Assert(mini.sprite == null && mini.transform.Find("Gem").gameObject.activeSelf
                && mini.GetComponentsInChildren<Text>().Single().text == owned.Count.ToString(),
                "The discount area did not retain its original gem and deduction-count style");
            var nobles = ((Transform[])Field(game, "playerNobleContent"))[0];
            Assert(nobles.childCount == 1 && nobles.GetChild(0).name == "PlayerNoble1"
                && Seat(0).transform.Find("PlayerSeatCardsViewport0") == null,
                "The lower-right tray still contains development cards");
            var hold = mini.GetComponent<TabletopLongPress>();
            var popup = (GameObject)Field(game, "purchasedDetailsPopup");
            Assert(hold.IsAvailable, "A populated purchased-card counter cannot be long-pressed");
            var data = new PointerEventData(EventSystem.current) { pointerId = 875, position = new Vector2(500f, 500f), eligibleForClick = true };
            ExecuteEvents.Execute(mini.gameObject, data, ExecuteEvents.pointerDownHandler);
            InvokeArgs(hold, "Advance", 0.54f);
            Assert(!popup.activeSelf, "A short press opened card details");
            ExecuteEvents.Execute(mini.gameObject, data, ExecuteEvents.pointerUpHandler);
            InvokeArgs(hold, "Advance", 0.8f);
            Assert(!popup.activeSelf, "Releasing a short press did not cancel the hold");
            data.eligibleForClick = true;
            ExecuteEvents.Execute(mini.gameObject, data, ExecuteEvents.pointerDownHandler);
            InvokeArgs(hold, "Advance", 0.56f);
            Assert(popup.activeSelf, "A long press failed to open a card popup: eligible=" + data.eligibleForClick + ", available=" + hold.IsAvailable);
            Assert(RulesFingerprint(game) == before, "Opening card details changed rule data");
            Assert(GameObject.Find("PurchasedDetailsContent").transform.childCount == owned.Count
                && GameObject.Find("PurchasedDetailsContent").GetComponentsInChildren<TabletopFloatingCard>().Length == owned.Count,
                "Details do not extract all purchased cards in this color");
            var detailCard = GameObject.Find("PurchasedDetailsContent").transform.GetChild(0).GetComponent<Image>().rectTransform;
            var publicSize = GameObject.Find("MarketContent0").GetComponent<GridLayoutGroup>().cellSize * GameObject.Find("CentralBoard").transform.localScale.x;
            Assert(Mathf.Abs(detailCard.rect.width - publicSize.x) < 0.1f && Mathf.Abs(detailCard.rect.height - publicSize.y) < 0.1f,
                "Expanded cards were scaled away from the original card size");
            Assert(Mathf.Abs(Mathf.DeltaAngle(detailCard.localEulerAngles.z, Seat(0).transform.localEulerAngles.z)) < 0.1f,
                "Expanded cards do not keep the requesting player's board direction");
            var detailY = detailCard.anchoredPosition.y;
            Assert(GameObject.Find("PurchasedDetailsContent").transform.Cast<Transform>().All(child => Mathf.Abs(child.GetComponent<RectTransform>().anchoredPosition.y - detailY) < 0.1f),
                "Expanded cards are wrapped instead of aligned in one horizontal row");
            var dialog = (RectTransform)Field(game, "purchasedDetailsDialog");
            Assert(popup.transform.parent == GameObject.Find("TableSurface").transform && Mathf.Abs(dialog.localEulerAngles.z) < 0.1f,
                "Card details are not floating on the table above the requesting area");
            Capture("play-check-purchased-details-top.png", 3840, 2160);
            ExecuteEvents.Execute(mini.gameObject, data, ExecuteEvents.pointerUpHandler);
            CompleteDetailsClose(game);
            Assert(!popup.activeSelf && hold.IsAvailable && RulesFingerprint(game) == before, "Closing details did not restore inspection and game controls");

            data.eligibleForClick = true;
            ExecuteEvents.Execute(mini.gameObject, data, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(mini.gameObject, data, ExecuteEvents.beginDragHandler);
            InvokeArgs(hold, "Advance", 1f);
            ExecuteEvents.Execute(mini.gameObject, data, ExecuteEvents.pointerUpHandler);
            Assert(!popup.activeSelf, "Dragging a card counter triggered a long press");
            data.eligibleForClick = true;
            ExecuteEvents.Execute(mini.gameObject, data, ExecuteEvents.pointerDownHandler);
            var second = new PointerEventData(EventSystem.current) { pointerId = 876, position = new Vector2(600f, 500f), eligibleForClick = true };
            Seat(0).GetComponent<TabletopBoardGesture>().OnPointerDown(second);
            InvokeArgs(hold, "Advance", 1f);
            ExecuteEvents.Execute(mini.gameObject, data, ExecuteEvents.pointerUpHandler);
            Seat(0).GetComponent<TabletopBoardGesture>().OnPointerUp(second);
            Assert(!popup.activeSelf, "Two-finger rotation triggered a long press");
            data.eligibleForClick = true;
            hold.OnPointerDown(data); hold.SendMessage("OnApplicationFocus", false);
            InvokeArgs(hold, "Advance", 1f);
            Assert(!popup.activeSelf, "Focus loss retained a pending hold");
            InvokeArgs(game, "ShowPurchasedDetails", 2, 0);
            Assert(popup.activeSelf && popup.transform.parent == GameObject.Find("TableSurface").transform && Mathf.Abs(dialog.localEulerAngles.z) < 0.1f,
                "The other player's purchased cards cannot float above their area");
            Capture("play-check-purchased-details-bottom.png", 3840, 2160);
            Invoke(game, "ClosePurchasedDetails");
            CompleteDetailsClose(game);
            Assert(!popup.activeSelf, "Closing the local card expansion did not restore the board");
            InvokeArgs(game, "RestoreState", originalState); Invoke(game, "RefreshAll");
            SetField(game, "undoSnapshot", originalUndo);
        }

        private static void CompleteDetailsClose(SplendorGame game)
        {
            var cards = ((IList)Field(game, "purchasedDetailCards")).Cast<object>().ToArray();
            foreach (var card in cards) Invoke(card, "CompleteImmediately");
        }

        private static void CheckBoardGestures()
        {
            Assert(UnityEngine.Object.FindObjectOfType<EventSystem>() != null, "EventSystem is missing");
            CheckDefaultLayoutOnInitialization();
            CheckDrag(GameObject.Find("CentralBoard").GetComponent<TabletopBoardGesture>(), new Vector2(24, 0));
            CheckDrag(GameObject.Find("ChipsBoard").GetComponent<TabletopBoardGesture>(), new Vector2(0, 24));
            CheckBlockedDrag(GameObject.Find("CentralBoard").GetComponent<TabletopBoardGesture>(), new Vector2(-2400, 0));
            CheckBlockedDrag(GameObject.Find("CentralBoard").GetComponent<TabletopBoardGesture>(), new Vector2(0, -1400));
            CheckBlockedDrag(Seat(0).GetComponent<TabletopBoardGesture>(), new Vector2(1400, -600));
            var seat = Seat(0);
            var cardTrayGesture = seat.transform.Find("PlayerNoblesViewport0").GetComponent<TabletopBoardGesture>();
            // Isolate rotation from placement; collision during rotation is checked below.
            var blockers = ((IList)Field(UnityEngine.Object.FindObjectOfType<SplendorGame>(), "tableBoards")).Cast<TabletopBoardGesture>().Select(b => (RectTransform)b.transform).ToArray();
            var seatGesture = seat.GetComponent<TabletopBoardGesture>();
            seatGesture.SetBlockers(new RectTransform[0]);
            CheckRotation(cardTrayGesture, seat.GetComponent<RectTransform>());
            seatGesture.SetBlockers(blockers);
            CheckBlockedRotation(cardTrayGesture, seat.GetComponent<RectTransform>(), seatGesture);
            CheckPointerCleanup(seatGesture);
            var cardGesture = GameObject.Find("MarketContent0").GetComponentInChildren<TabletopBoardGesture>();
            var drag = new PointerEventData(EventSystem.current) { pointerId = 799, position = new Vector2(600, 500), eligibleForClick = true };
            cardGesture.OnPointerDown(drag);
            cardGesture.OnBeginDrag(drag);
            Assert(!drag.eligibleForClick, "Dragging a market card can still produce a click");
            cardGesture.OnPointerUp(drag);
        }

        private static void CheckLayout(SplendorGame game)
        {
            Canvas.ForceUpdateCanvases();
            var boards = ((IList)Field(game, "tableBoards")).Cast<TabletopBoardGesture>().ToArray();
            Assert(boards.Length == 6 && boards.All(b => b.IsPlacementValid()), "A table region overlaps another region or the screen boundary");
            Assert(GameObject.Find("SystemPanel") == null && GameObject.Find("ActionPanel") == null, "The removed shared status or action region was rebuilt");
            Assert(GameObject.Find("CardBoardTitle") == null && GameObject.Find("ChipBoardTitle") == null, "A public board status title remains visible");
            Assert(GameObject.Find("PlayerSeatDetails0") == null && GameObject.Find("PlayerFeedback0") == null, "A personal status bar remains visible");
            Assert(boards.All(b => ((IList)Field(b, "blockers")).Count == 5), "Removed controls still occupy a collision region");
            CheckPlayerRowLayout(game);
            foreach (var i in Enumerable.Range(0, 3))
            {
                var grid = GameObject.Find("MarketContent" + i).GetComponent<GridLayoutGroup>();
                Assert(Mathf.Abs(grid.cellSize.x / grid.cellSize.y - 372f / 492f) < 0.001f, "Market card aspect ratio differs from the original PNG");
                Assert(GameObject.Find("DeckCount" + i).GetComponent<Text>().text.Length > 0, "Deck count missing");
            }
            Assert(GameObject.Find("MarketContent2").transform.position.y > GameObject.Find("MarketContent0").transform.position.y, "BGA market levels are upside down");
            Assert(Seat(0).GetComponentsInChildren<Text>().Count(t => t.name.StartsWith("TokenCount")) == 6, "Player resource columns are missing");
            Assert(Seat(0).GetComponentsInChildren<Text>().Count(t => t.name.StartsWith("BonusCount")) == 5, "Permanent discount columns are missing");
            var reservedViewport = Seat(0).transform.Find("PlayerReservedViewport0").GetComponent<RectTransform>();
            var reservedScroll = reservedViewport.GetComponent<ScrollRect>();
            var cardSize = GameObject.Find("MarketContent0").GetComponent<GridLayoutGroup>().cellSize * GameObject.Find("CentralBoard").transform.localScale.x;
            Assert(!reservedScroll.horizontal && Mathf.Abs(reservedViewport.rect.width - (cardSize.x * 3f + 18f)) < 0.1f
                && Mathf.Abs(reservedViewport.rect.height - (cardSize.y + 4f)) < 0.1f,
                "Reserve tray does not fit exactly three public-sized cards without scrolling");
            CheckPlayerTotal(game, 0, ((int[])Field(((IList)Field(game, "players"))[0], "tokens")).Sum());
            var currentPlayer = (int)Field(game, "currentPlayer");
            for (var seat = 0; seat < 4; seat++)
            {
                var pulse = Seat(seat).GetComponent<TabletopBoardPulse>();
                Assert(pulse != null && pulse.IsActive == (PlayerAtSeat(game, seat) == currentPlayer), "Current player's personal board glow is out of sync");
            }
            foreach (var text in Seat(0).GetComponentsInChildren<Text>().Where(t => t.name.StartsWith("BonusCount") || t.name.StartsWith("PlayerScore")))
                Assert(text.preferredHeight <= text.rectTransform.rect.height + 0.5f, "The compact board clips " + text.name + ": requires " + text.preferredHeight + ", available " + text.rectTransform.rect.height);
            for (var seat = 0; seat < 4; seat++)
                if (PlayerAtSeat(game, seat) != currentPlayer)
                    Assert(!Seat(seat).GetComponentsInChildren<Button>().Any(b => (b.name.StartsWith("PlayerConfirm") || b.name.StartsWith("PlayerUndo")) && b.interactable), "Inactive player action buttons are enabled");
            var background = GameObject.Find("Background").GetComponent<Image>();
            Assert(background.sprite.texture == Resources.Load<Texture2D>("Splendor/original/img/bg2") && background.color == Color.white, "BGA background was replaced or tinted");
        }

        internal static void CheckPlayerRowLayout(SplendorGame game)
        {
            Canvas.ForceUpdateCanvases();
            var count = (int)Field(game, "playerCount");
            var panels = (GameObject[])Field(game, "playerSeatPanels");
            var root = (RectTransform)panels[0].transform.parent;
            var corners = new Vector3[4];
            var centers = count == 2
                ? new[] { new Vector2(0.5f, 0.865f), Vector2.zero, new Vector2(0.5f, 0.135f), Vector2.zero }
                : count == 3
                    ? new[] { new Vector2(0.5f, 0.865f), new Vector2(0.75f, 0.135f), new Vector2(0.25f, 0.135f), Vector2.zero }
                    : new[] { new Vector2(0.25f, 0.865f), new Vector2(0.75f, 0.865f), new Vector2(0.75f, 0.135f), new Vector2(0.25f, 0.135f) };
            for (var seat = 0; seat < 4; seat++)
            {
                var player = count == 2 ? (seat == 0 ? 0 : seat == 2 ? 1 : -1) : seat < count ? seat : -1;
                var board = panels[seat].GetComponent<RectTransform>();
                Assert(PlayerAtSeat(game, seat) == player && board.gameObject.activeSelf == (player >= 0),
                    "Row visibility or player mapping differs for " + count + " players at seat " + seat);
                if (player < 0) continue;
                var position = root.InverseTransformPoint(board.TransformPoint(board.rect.center));
                var expected = root.rect.min + Vector2.Scale(root.rect.size, centers[seat]);
                Assert(Vector2.Distance(position, expected) < 0.1f,
                    "Player board is not horizontally centered in its top/bottom row: count=" + count + ", seat=" + seat + ", position=" + position);
                Assert(Mathf.Abs(Mathf.DeltaAngle(centers[seat].y > 0.5f ? 180f : 0f, board.localEulerAngles.z)) < 0.1f,
                    "Player board lost its top or bottom orientation: " + seat);
            }
            var boards = ((IList)Field(game, "tableBoards")).Cast<TabletopBoardGesture>().ToArray();
            Assert(boards.All(board => board.IsPlacementValid()), "A row layout overlaps another board or leaves the screen");
            var settingsRect = ((Button)Field(game, "settingsButton")).GetComponent<RectTransform>();
            Assert(Vector2.Distance(settingsRect.anchoredPosition, new Vector2(22f, 18f)) < 0.1f,
                "The settings gear was not restored to the bottom-left corner");
            if (!settingsRect.gameObject.activeInHierarchy) return;
            settingsRect.GetWorldCorners(corners);
            var settingsBounds = Rect.MinMaxRect(corners.Min(p => p.x), corners.Min(p => p.y), corners.Max(p => p.x), corners.Max(p => p.y));
            foreach (var board in boards.Where(board => board.gameObject.activeInHierarchy))
            {
                board.GetComponent<RectTransform>().GetWorldCorners(corners);
                var bounds = Rect.MinMaxRect(corners.Min(p => p.x), corners.Min(p => p.y), corners.Max(p => p.x), corners.Max(p => p.y));
                Assert(!settingsBounds.Overlaps(bounds), "The settings gear covers the default " + board.name);
            }
        }

        private static void CheckClockwiseTurns(SplendorGame game)
        {
            var snapshot = InvokeArgs(game, "CaptureState");
            var undo = Field(game, "undoSnapshot");
            var match = Field(game, "currentMatch");
            SetField(game, "currentMatch", null);
            try
            {
                var count = (int)Field(game, "playerCount");
                var first = (int)Field(game, "currentPlayer");
                var turns = (int)Field(game, "confirmedTurns");
                for (var step = 0; step < count; step++)
                {
                    var expectedPlayer = (first + step) % count;
                    var seat = count == 2 ? expectedPlayer * 2 : expectedPlayer;
                    Assert((int)Field(game, "currentPlayer") == expectedPlayer && (int)InvokeArgs(game, "CurrentSeat") == seat,
                        "A turn skipped or reversed the clockwise corner order");
                    Click("BankGem0"); Click("BankGem1"); Click("BankGem2"); Settle(game);
                    Assert(GameObject.Find("PlayerConfirm" + seat).GetComponent<Button>().interactable,
                        "The current corner cannot confirm a legal take");
                    Click("PlayerConfirm" + seat); Settle(game);
                    Assert((int)Field(game, "currentPlayer") == (expectedPlayer + 1) % count
                        && (int)Field(game, "confirmedTurns") == turns + step + 1,
                        "Confirm did not advance exactly one clockwise turn");
                }
                Assert((int)Field(game, "currentPlayer") == first, "A full clockwise round did not return to the first player");
            }
            finally
            {
                InvokeArgs(game, "RestoreState", snapshot);
                SetField(game, "undoSnapshot", undo);
                SetField(game, "currentMatch", match);
                Invoke(game, "RefreshAll");
            }
        }

        private static void CheckBlockedDrag(TabletopBoardGesture gesture, Vector2 delta)
        {
            var rect = (RectTransform)gesture.transform;
            var position = rect.anchoredPosition;
            var pointer = new PointerEventData(EventSystem.current) { pointerId = 751, position = RectTransformUtility.WorldToScreenPoint(null, rect.position) };
            gesture.OnPointerDown(pointer);
            pointer.position += delta;
            gesture.OnDrag(pointer);
            Assert(gesture.IsPlacementValid(), "Dragging placed a board across an occupied region");
            Assert(Vector2.Distance(position, rect.anchoredPosition) < 400f, "A fast swipe crossed a collision volume");
            gesture.OnPointerUp(pointer);
            rect.anchoredPosition = position;
        }

        private static void CheckPointerCleanup(TabletopBoardGesture gesture)
        {
            for (var i = 0; i < 10; i++) gesture.OnPointerDown(new PointerEventData(EventSystem.current) { pointerId = 800 + i, position = new Vector2(i * 10, 300), eligibleForClick = true });
            Assert(((IDictionary)Field(gesture, "pointers")).Count == 10, "Ten independent pointers were not captured");
            gesture.SendMessage("OnApplicationFocus", false);
            Assert(((IDictionary)Field(gesture, "pointers")).Count == 0, "Losing focus retained touch capture");
            var trays = gesture.GetComponentsInChildren<ScrollRect>();
            Assert(trays.All(s => s.transform.name.StartsWith("PlayerReservedViewport") || s.horizontal), "Focus cleanup left a card tray locked");
        }

        private static void CheckBlockedRotation(TabletopBoardGesture relay, RectTransform rect, TabletopBoardGesture board)
        {
            var position = rect.anchoredPosition;
            var rotation = rect.localRotation;
            var originalBlockers = ((IList)Field(board, "blockers")).Cast<RectTransform>().ToArray();
            // The corner has room to rotate. Place a neighbor below it so this
            // regression checks a real blocked path rather than the former layout.
            var obstacle = new GameObject("RotationBlocker", typeof(RectTransform));
            var obstacleRect = obstacle.GetComponent<RectTransform>();
            obstacleRect.SetParent(rect.parent, false);
            obstacleRect.anchorMin = obstacleRect.anchorMax = obstacleRect.pivot = Vector2.one * 0.5f;
            obstacleRect.sizeDelta = new Vector2(rect.rect.width + 40f, 40f);
            obstacleRect.localPosition = rect.localPosition + Vector3.down * (rect.rect.height * 0.5f + 30f);
            board.SetBlockers(originalBlockers.Concat(new[] { obstacleRect }));
            var first = new PointerEventData(EventSystem.current) { pointerId = 761, position = new Vector2(500, 400), eligibleForClick = true };
            var second = new PointerEventData(EventSystem.current) { pointerId = 762, position = new Vector2(700, 400), eligibleForClick = true };
            try
            {
                Assert(board.IsPlacementValid(), "The blocked-rotation scenario starts with an overlap");
                relay.OnPointerDown(first); relay.OnPointerDown(second);
                Assert(!first.eligibleForClick && !second.eligibleForClick, "Two-finger rotation retained button clicks");
                second.position = new Vector2(500, 600);
                relay.OnDrag(second);
                Assert(board.IsPlacementValid(), "Rotation overlapped another region");
                Assert(Mathf.Abs(Mathf.DeltaAngle(rotation.eulerAngles.z, rect.localEulerAngles.z)) < 85f, "Rotation crossed a neighboring collision region");
            }
            finally
            {
                relay.OnPointerUp(first); relay.OnPointerUp(second);
                board.SetBlockers(originalBlockers);
                rect.anchoredPosition = position; rect.localRotation = rotation;
                UnityEngine.Object.DestroyImmediate(obstacle);
            }
        }

        private static void CheckDrag(TabletopBoardGesture gesture, Vector2 delta)
        {
            var rect = (RectTransform)gesture.transform;
            var position = rect.anchoredPosition;
            var rotation = rect.localRotation;
            var pointer = new PointerEventData(EventSystem.current) { pointerId = 731, position = new Vector2(400, 400) };
            gesture.OnBeginDrag(pointer);
            pointer.position += delta;
            gesture.OnDrag(pointer);
            gesture.OnEndDrag(pointer);
            Assert(Vector2.Distance(position, rect.anchoredPosition) > 3f, "A board could not move into free space");
            rect.anchoredPosition = position;
            rect.localRotation = rotation;
        }

        private static void CheckDefaultLayoutOnInitialization()
        {
            // Recreate a board to simulate a fresh launch after moving/rotating it.
            var parent = GameObject.Find("TableSurface").transform;
            for (var pass = 0; pass < 2; pass++)
            {
                var boardObject = new GameObject("DefaultLayoutProbe", typeof(RectTransform), typeof(TabletopBoardGesture));
                boardObject.transform.SetParent(parent, false);
                var rect = boardObject.GetComponent<RectTransform>();
                var expectedPosition = new Vector2(90f, 60f);
                rect.anchoredPosition = expectedPosition;
                var gesture = boardObject.GetComponent<TabletopBoardGesture>();
                gesture.Configure(true, 180f);
                Assert(rect.anchoredPosition == expectedPosition && Mathf.Abs(Mathf.DeltaAngle(rect.localEulerAngles.z, 180f)) < 0.1f,
                    "A freshly created board did not use its default position and rotation");
                rect.anchoredPosition += new Vector2(75f, -30f);
                rect.localRotation = Quaternion.Euler(0f, 0f, 270f);
                gesture.ResetLayout();
                Assert(rect.anchoredPosition == expectedPosition && Mathf.Abs(Mathf.DeltaAngle(rect.localEulerAngles.z, 180f)) < 0.1f,
                    "Resetting a board did not restore the default layout");
                UnityEngine.Object.DestroyImmediate(boardObject);
            }
        }

        private static void CheckRotation(TabletopBoardGesture gesture, RectTransform rect)
        {
            var position = rect.anchoredPosition;
            var rotation = rect.localRotation;
            var angle = rect.localEulerAngles.z;
            var first = new PointerEventData(EventSystem.current) { pointerId = 741, position = new Vector2(500, 400) };
            var second = new PointerEventData(EventSystem.current) { pointerId = 742, position = new Vector2(700, 400) };
            gesture.OnBeginDrag(first);
            gesture.OnBeginDrag(second);
            Assert(!gesture.GetComponent<ScrollRect>().horizontal, "Two-finger rotation did not suspend card scrolling");
            second.position = new Vector2(500, 600);
            gesture.OnDrag(second);
            gesture.OnEndDrag(first);
            gesture.OnEndDrag(second);
            Assert(gesture.GetComponent<ScrollRect>().horizontal, "Ending rotation left card scrolling disabled");
            Assert(Mathf.Abs(Mathf.DeltaAngle(angle, rect.localEulerAngles.z)) > 45f, "Two-finger rotation did not rotate the player board");
            rect.anchoredPosition = position;
            rect.localRotation = rotation;
        }

        private static void Capture(string fileName, int width = 1920, int height = 1080)
        {
            var canvas = GameObject.Find("SplendorCanvas").GetComponent<Canvas>();
            var cameraObject = new GameObject("ValidationCamera");
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.04f, 0.08f, 0.09f);
            var target = new RenderTexture(width, height, 24);
            camera.targetTexture = target;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            canvas.planeDistance = 100;
            Canvas.ForceUpdateCanvases();
            camera.Render();
            RenderTexture.active = target;
            var screenshot = new Texture2D(width, height, TextureFormat.RGB24, false);
            screenshot.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            screenshot.Apply();
            File.WriteAllBytes(Path.Combine("Logs", fileName), screenshot.EncodeToPNG());
            RenderTexture.active = null;
            camera.targetTexture = null;
            target.Release();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.worldCamera = null;
            UnityEngine.Object.Destroy(cameraObject);
            UnityEngine.Object.Destroy(target);
            UnityEngine.Object.Destroy(screenshot);
        }

        private static void Finish()
        {
            (replayRenderCheck as IDisposable)?.Dispose();
            replayRenderCheck = null;
            SessionState.SetBool(Pending + ".Failed", failed);
            SessionState.SetString(Pending + ".Failure", failure);
            EditorApplication.update -= Check;
            Application.logMessageReceived -= OnLog;
            EditorApplication.isPlaying = false;
        }
    }
}

using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Splendor.History;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Splendor.EditorTools
{
    // Runtime coverage adapted from AzulHistoryValidation/AzulHistoryUiValidation.
    public static class SplendorHistoryValidation
    {
        private static SplendorHistoryStore renderStore;
        private static SplendorMatchRecord[] renderMatches;
        private static object Field(object target, string name) { return target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(target); }
        private static void Set(object target, string name, object value) { target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(target, value); }
        private static object Call(object target, string name, params object[] args) { return target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, args); }
        private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        private static void Click(string name) { GameObject.Find(name).GetComponent<Button>().onClick.Invoke(); }
        private static void Settle(SplendorGame game) { ((TabletopMotion)Field(game, "motions")).CompleteImmediately(); Canvas.ForceUpdateCanvases(); }

        public static void Check(SplendorGame game)
        {
            var directory = Path.GetFullPath(Path.Combine("Logs", "HistoryValidation", Guid.NewGuid().ToString("N")));
            var store = new SplendorHistoryStore(directory);
            var originalStore = Field(game, "historyStore");
            Set(game, "historyStore", store);
            try
            {
                Call(game, "NewGame", 2);
                Set(game, "startingPlayer", 0); Set(game, "currentPlayer", 0);
                Call(game, "RefreshAll"); Call(game, "BeginMatchRecording");
                var match = (SplendorMatchRecord)Field(game, "currentMatch");
                Check(match.Frames.Count == 1, "Recording does not start with a full initial frame");
                Click("BankGem0"); Click("BankGem1"); Click("BankGem2"); Settle(game);
                Click("PlayerConfirm0"); Settle(game);
                Check(match.Frames.Count >= 5 && match.Frames.Last().State.ConfirmedTurns == 1,
                    "Taking chips and confirming did not create independent replay frames");
                Click("DeckButton0"); Click("CardReserve"); Settle(game); Click("ReservedVisibility2");
                Check(match.Frames.Last().ReservedVisible[2], "Replay frames lose hand visibility");
                Click("PlayerConfirm2"); Settle(game);
                Click("DeckButton1"); Click("CardReserve"); Settle(game);
                Click("PlayerConfirm0"); Settle(game);
                var layout = GameObject.Find("PlayerSeat2").GetComponent<RectTransform>();
                var savedPosition = layout.anchoredPosition;
                var savedRotation = layout.localRotation;
                layout.anchoredPosition += new Vector2(8f, 0f); layout.localRotation = Quaternion.Euler(0f, 0f, 7f);
                Call(game, "RecordReplayFrame", "测试局面与布局分离");
                var frameJson = JsonUtility.ToJson(match.Frames.Last());
                Check(!frameJson.Contains("BoardPositions") && !frameJson.Contains("BoardRotations"),
                    "Replay frames still record board positions or rotations");
                var legacyFrameJson = frameJson.Insert(1, "\"BoardPositions\":[{\"x\":99,\"y\":88}],\"BoardRotations\":[270],");
                var legacyFrame = JsonUtility.FromJson<SplendorReplayFrame>(legacyFrameJson);
                legacyFrame.Validate();
                Check(JsonUtility.ToJson(legacyFrame) == frameJson, "Legacy layout fields prevent old replay frames from loading");
                layout.anchoredPosition = savedPosition; layout.localRotation = savedRotation;
                // Build a deterministic final result while exercising the real final-score and save UI.
                var players = (IList)Field(game, "players");
                var cards = (IDictionary)Field(game, "cards");
                var scoringCards = cards.Values.Cast<object>().Where(card => (int)Field(card, "points") == 5)
                    .Select(card => (int)Field(card, "id")).Take(3).ToList();
                Check(scoringCards.Count == 3, "The catalogue lacks the scoring cards required for this validation");
                Set(players[0], "purchased", scoringCards); Set(players[0], "points", 15);
                Set(game, "currentPlayer", 1); Set(game, "roundEnding", false);
                Call(game, "RefreshAll");
                Click("BankGem0"); Click("BankGem1"); Click("BankGem2"); Settle(game);
                Click("PlayerConfirm2"); Settle(game);
                Check((bool)Field(game, "gameOver") && GameObject.Find("FinalScores") != null,
                    "The final-score panel is missing");
                Check(GameObject.Find("FinalScoreRow0").transform.Find("ScoreValue0").GetComponent<Text>().text == "15"
                    && GameObject.Find("FinalScoreRow2").transform.Find("ScoreValue0").GetComponent<Text>().text == "15",
                    "Final-score card points or totals are wrong");
                Click("MinimizeScores");
                Check(GameObject.Find("FinalScores") == null && GameObject.Find("RestoreFinalScores") != null,
                    "Minimizing final scores did not preserve a restore control");
                Click("RestoreFinalScores");
                var names = ((IList)Field(game, "finalScoreNameInputs")).Cast<InputField>().ToArray();
                foreach (var name in names) name.text = "同名玩家";
                Click("SaveMatch");
                Check(match.SavedUtc != null && File.Exists(Path.Combine(directory, match.Id + ".json")),
                    "Saving a finished match did not write the match record");
                Check(match.Names.All(name => name == "同名玩家") && match.Winners.SequenceEqual(new[] { 0 }),
                    "Saved names or winner indices differ from final scores");
                var count = match.Frames.Count;
                Click("SaveMatch");
                Check(match.Frames.Count == count && Directory.GetFiles(directory, "*.json").Length == 1,
                    "Updating a saved match duplicated its result frame or ranking entry");
                Check(File.Exists(Path.Combine(directory, match.Id + ".json.bak")), "Updating a match lost the previous backup");
                int skipped;
                var loaded = store.Load(out skipped);
                Check(loaded.Count == 1 && skipped == 0, "Saved match cannot be read back");
                Check(JsonUtility.ToJson(loaded[0].Frames[0]) == JsonUtility.ToJson(match.Frames[0]),
                    "IL2CPP-compatible replay serialization loses initial state fields");
                File.WriteAllText(Path.Combine(directory, "broken.json"), "{}");
                File.WriteAllText(Path.Combine(directory, match.Id + ".json"), "{}");
                loaded = store.Load(out skipped);
                Check(loaded.Count == 1 && skipped == 1, "Backup recovery or corrupt-record isolation failed");
                store.Save(match);
                var duplicate = JsonUtility.FromJson<SplendorMatchRecord>(JsonUtility.ToJson(match));
                duplicate.Id = Guid.NewGuid().ToString("N"); store.Save(duplicate);
                loaded = store.Load(out skipped);
                Check(SplendorHistoryStore.Rank(loaded, 2).Count == 4 && SplendorHistoryStore.Rank(loaded, 3).Count == 0,
                    "Rankings merged identical names or mixed player-count categories");
                var tied = JsonUtility.FromJson<SplendorMatchRecord>(JsonUtility.ToJson(match));
                var final = tied.Frames.Last().State;
                final.Players[1].Points = 15; final.Players[1].Purchased = scoringCards.Concat(new[] { 1 }).ToArray();
                Check(final.GetWinners().SequenceEqual(new[] { 0 }), "Equal-score winners ignore fewer development cards");
                final.Players[1].Purchased = scoringCards.ToArray();
                Check(final.GetWinners().SequenceEqual(new[] { 0, 1 }), "An exact tie does not keep both winners");

                Capture("play-check-final-scores.png");
                Click("FinalScoresRankings");
                Check(GameObject.Find("RankingEntry0") != null, "Saved matches do not appear in the ranking UI");
                Click("RankingCount3");
                Check(GameObject.Find("RankingEntry0") == null, "Ranking category filtering did not refresh entries");
                Click("RankingCount2"); Capture("play-check-rankings.png");
                var liveBoards = ((IEnumerable)Field(game, "tableBoards")).Cast<TabletopBoardGesture>()
                    .Select(board => (RectTransform)board.transform).ToArray();
                var liveBoardLayers = liveBoards.Select(board => board.GetSiblingIndex()).ToArray();
                Click("RankingEntry0");
                Check((bool)Field(game, "isReplaying") && GameObject.Find("ReplayControls") != null,
                    "A ranking entry cannot open its replay");
                SplendorPlayCheck.CheckPlayerRowLayout(game);
                var record = (SplendorMatchRecord)Field(game, "replayMatch");
                var recordedJson = JsonUtility.ToJson(record);
                var first = (SplendorHistoryState)Call(game, "ExportHistoryState");
                Check(first.Bank.SequenceEqual(record.Frames[0].State.Bank) && first.ConfirmedTurns == 0,
                    "Replay does not restore the initial frame");
                var readonlyState = JsonUtility.ToJson(first);
                Click("BankGem0"); Click("DeckButton0"); Click("PlayerConfirm0");
                Call(game, "UndoLastAction"); Call(game, "SaveFinishedMatch");
                Check(JsonUtility.ToJson(Call(game, "ExportHistoryState")) == readonlyState,
                    "Replay allowed a rule action, undo or save");
                var board = GameObject.Find("CentralBoard").GetComponent<TabletopBoardGesture>();
                var rect = board.GetComponent<RectTransform>(); var position = rect.anchoredPosition;
                var pointer = new PointerEventData(EventSystem.current) { pointerId = 920, position = new Vector2(500, 500), eligibleForClick = true };
                board.OnPointerDown(pointer); pointer.position += new Vector2(60f, 30f); board.OnDrag(pointer); board.OnPointerUp(pointer);
                Check(rect.anchoredPosition == position, "Replay allowed board dragging");
                Click("ReplayNext"); Check((int)Field(game, "replayIndex") == 1, "Replay Next failed");
                Click("ReplayPrevious"); Check((int)Field(game, "replayIndex") == 0, "Replay Previous failed");
                var hiddenHandFrame = record.Frames.FindIndex(frame => frame.State.Players.Any(player => player.Reserved.Length > 0)
                    && frame.ReservedVisible.All(visible => !visible));
                Check(hiddenHandFrame >= 0, "The replay fixture lacks a face-down reserved hand");
                GameObject.Find("ReplayProgress").GetComponent<Slider>().value = hiddenHandFrame;
                Check(CheckReplayReservedFaces(game) > 0, "A hidden reserved hand is missing from replay");
                Click("ReservedVisibility2"); Call(game, "RefreshAll");
                Check(CheckReplayReservedFaces(game) > 0
                    && ((bool[])Field(game, "reservedVisible")).SequenceEqual(record.Frames[hiddenHandFrame].ReservedVisible),
                    "Replay changed recorded visibility flags or hid the reserved card");
                Capture("play-check-replay-reserved-faceup.png");
                Click("ReplayPrevious"); CheckReplayReservedFaces(game);
                Click("ReplayNext"); Check(CheckReplayReservedFaces(game) > 0, "Replay navigation restored a reserved card back");
                var layoutFrame = record.Frames.FindIndex(frame => frame.Action == "测试局面与布局分离");
                GameObject.Find("ReplayProgress").GetComponent<Slider>().value = layoutFrame;
                Check((int)Field(game, "replayIndex") == layoutFrame
                    && Vector2.Distance(layout.anchoredPosition, savedPosition) < 0.1f
                    && Quaternion.Angle(layout.localRotation, savedRotation) < 0.1f,
                    "Replay seeking did not retain the default layout");
                Check(CheckReplayReservedFaces(game) >= 2, "Replay does not reveal every player's reserved hand");
                Click("ReplayResult");
                Check((bool)Field(game, "gameOver") && (int)Field(game, "replayIndex") == record.Frames.Count - 1,
                    "Replay Result does not restore the final frame");
                Check(!GameObject.Find("FinalScores") && GameObject.Find("ReplayControls").GetComponentsInChildren<Button>().Length == 4,
                    "Replay results opened live scoring controls");
                Check(CheckReplayReservedFaces(game) >= 2 && JsonUtility.ToJson(record) == recordedJson,
                    "Showing reserved card faces changed the saved match or lost a player's hand");
                var replaySurface = Field(game, "replayTable");
                Call(game, "OpenReplay", record);
                Check(Field(game, "replayTable") == replaySurface, "Reopening an active replay replaced its surface");
                Capture("play-check-replay-result.png");
                Click("ReplayBack");
                Check(!(bool)Field(game, "isReplaying") && GameObject.Find("Rankings") != null
                    && layout.parent == GameObject.Find("TableSurface").transform
                    && Vector2.Distance(layout.anchoredPosition, savedPosition) < 0.1f
                    && Quaternion.Angle(layout.localRotation, savedRotation) < 0.1f,
                    "Leaving replay did not reset the default board layout");
                Click("RankingBack");
                CheckRestoredBoardLayers(game, liveBoards, liveBoardLayers);
                CheckOverlayCoversBoards(((GameObject)Field(game, "startScreen")).transform, liveBoards);
                for (var repeat = 0; repeat < 2; repeat++)
                {
                    Click("OpenRankings"); Click("RankingEntry0"); Click("ReplayResult"); Click("ReplayBack");
                    CheckOverlayCoversBoards(((GameObject)Field(game, "rankingOverlay")).transform, liveBoards);
                    Click("RankingBack");
                    CheckOverlayCoversBoards(((GameObject)Field(game, "startScreen")).transform, liveBoards);
                    CheckRestoredBoardLayers(game, liveBoards, liveBoardLayers);
                }
                Click("OpenRankings"); Click("RankingEntry0");
                Call(game, "ShowStartScreen");
                CheckOverlayCoversBoards(((GameObject)Field(game, "startScreen")).transform, liveBoards);
                CheckRestoredBoardLayers(game, liveBoards, liveBoardLayers);
                Click("OpenRankings"); Click("RankingEntry0");
                Call(game, "NewGame", 2);
                CheckRestoredBoardLayers(game, liveBoards, liveBoardLayers);
                Click("SettingsButton");
                CheckOverlayCoversBoards(((GameObject)Field(game, "settingsPopup")).transform, liveBoards);
                Click("SettingsQuit");
                layout.anchoredPosition += new Vector2(20f, 0f);
                layout.localRotation = Quaternion.Euler(0f, 0f, 17f);
                Click("StartGame");
                Check(!(bool)Field(game, "gameOver") && !(bool)Field(game, "isReplaying")
                    && GameObject.Find("BankGem0").GetComponent<Button>().interactable
                    && Vector2.Distance(layout.anchoredPosition, savedPosition) < 0.1f
                    && Quaternion.Angle(layout.localRotation, savedRotation) < 0.1f,
                    "Starting a live game after replay did not restore input");
                foreach (var countPlayers in new[] { 3, 4 })
                {
                    Call(game, "NewGame", countPlayers);
                    for (var turn = 0; turn < countPlayers * 3; turn++)
                    {
                        var reserveSeat = (int)Call(game, "CurrentSeat");
                        Click("DeckButton0"); Click("CardReserve"); Settle(game);
                        Click("PlayerConfirm" + reserveSeat); Settle(game);
                    }
                    players = (IList)Field(game, "players");
                    Set(players[0], "purchased", scoringCards.ToList()); Set(players[0], "points", 15);
                    Set(game, "currentPlayer", ((int)Field(game, "startingPlayer") + countPlayers - 1) % countPlayers);
                    Call(game, "RefreshAll");
                    var currentSeat = (int)Call(game, "CurrentSeat");
                    Click("BankGem0"); Click("BankGem1"); Click("BankGem2"); Settle(game);
                    Click("PlayerConfirm" + currentSeat); Settle(game);
                    Check(GameObject.Find("FinalScores") != null && ((IList)Field(game, "finalScoreNameInputs")).Count == countPlayers,
                        "The final-score table does not support " + countPlayers + " players");
                    Click("SaveMatch");
                    loaded = store.Load(out skipped);
                    Check(SplendorHistoryStore.Rank(loaded, countPlayers).Count == countPlayers,
                        "Saved results did not enter the " + countPlayers + "-player ranking category");
                    if (countPlayers == 4) Capture("play-check-final-scores-four-players.png");
                }
                Click("FinalScoresRankings"); Click("RankingCount3"); Click("RankingEntry0");
                Check(((SplendorMatchRecord)Field(game, "replayMatch")).PlayerCount == 3,
                    "The selected three-player category opened a different match");
                SplendorPlayCheck.CheckPlayerRowLayout(game);
                Click("ReplayBack");
                Check((int)Field(game, "rankingPlayerCount") == 3 && GameObject.Find("RankingEntry0") != null,
                    "Leaving replay lost the selected player-count ranking category");
                Call(game, "ShowStartScreen");
                renderStore = store;
                renderMatches = store.Load(out skipped).GroupBy(record => record.PlayerCount)
                    .OrderBy(group => group.Key).Select(group => group.First()).ToArray();
                Debug.Log("SPLENDOR_HISTORY_CHECK_OK");
            }
            finally { Set(game, "historyStore", originalStore); }
        }

        public static IEnumerator CheckDeferredRendering(SplendorGame game)
        {
            var originalStore = Field(game, "historyStore");
            Set(game, "historyStore", renderStore);
            try
            {
                foreach (var record in renderMatches)
                {
                    var originalJson = JsonUtility.ToJson(record);
                    Call(game, "OpenReplay", record);
                    yield return null;
                    var firstHand = record.Frames.FindIndex(frame => frame.State.Players.Any(player => player.Reserved.Length > 0));
                    foreach (var index in new[] { record.Frames.Count - 1, firstHand, record.Frames.Count - 1 })
                    {
                        // A replay seek must discard a retained off-screen scroll position.
                        foreach (var content in (Transform[])Field(game, "playerReservedContent"))
                            ((RectTransform)content).anchoredPosition = new Vector2(900f, 0f);
                        Call(game, "SeekReplay", index);
                        yield return null;
                        Check(CheckReplayReservedFaces(game) > 0, "Replay lost a recorded reserved hand after a rendered frame");
                        Call(game, "RefreshAll");
                        yield return null;
                        Check(CheckReplayReservedFaces(game) > 0, "Refreshing replay lost a rendered reserved hand");
                    }
                    Check(JsonUtility.ToJson(record) == originalJson, "Render checks changed the saved replay");
                    Capture("play-check-replay-render-" + record.PlayerCount + "-players.png");
                    Call(game, "CloseReplay"); Call(game, "CloseRankings");
                    yield return null;
                }
                Debug.Log("SPLENDOR_REPLAY_RENDER_CHECK_OK");
            }
            finally
            {
                Set(game, "historyStore", originalStore);
                Call(game, "ShowStartScreen");
                renderStore = null; renderMatches = null;
            }
        }

        private static int CheckReplayReservedFaces(SplendorGame game)
        {
            Capture("play-check-replay-reserved-visibility.png");
            var players = (IList)Field(game, "players");
            var contents = (Transform[])Field(game, "playerReservedContent");
            var toggles = (Button[])Field(game, "reservedVisibilityButtons");
            var total = 0;
            for (var seat = 0; seat < contents.Length; seat++)
            {
                var player = (int)Call(game, "GetPlayerAtSeat", seat);
                if (player < 0) continue;
                var reserved = ((IList)Field(players[player], "reserved")).Cast<int>().ToArray();
                Check(contents[seat].Cast<Transform>().Count(child => child.name.StartsWith("Reserved", StringComparison.Ordinal)) == reserved.Length,
                    "Replay reserved tray count differs from the recorded hand");
                Check((contents[seat].Find("ReplayReservedEmpty") != null) == (reserved.Length == 0),
                    "Replay empty-hand message differs from the recorded step");
                var viewport = (RectTransform)contents[seat].parent;
                foreach (var id in reserved)
                {
                    var card = contents[seat].Find("Reserved" + id);
                    var image = card == null ? null : card.GetComponent<Image>();
                    Check(image != null && image.sprite != null
                        && image.sprite.texture == Resources.Load<Texture2D>("Splendor/cards/" + id.ToString("000")),
                        "Replay shows a reserved card back instead of its face: player=" + player + ", card=" + id);
                    var cardCorners = new Vector3[4];
                    image.rectTransform.GetWorldCorners(cardCorners);
                    Check(image.rectTransform.rect.width > 70f && image.rectTransform.rect.height > 100f
                        && image.canvasRenderer.GetMesh().vertexCount > 0 && !image.canvasRenderer.cull,
                        "Replay reserved card has no visible rendered geometry: player=" + player + ", card=" + id);
                    Check(cardCorners.All(corner => viewport.rect.Contains(viewport.InverseTransformPoint(corner), true)),
                        "Replay reserved card is clipped outside its viewport: player=" + player + ", card=" + id
                        + ", viewport=" + viewport.rect + ", content=" + contents[seat].GetComponent<RectTransform>().rect);
                    var button = card.GetComponent<Button>();
                    Check(button == null || !button.interactable, "A face-up replay hand allows purchases");
                    total++;
                }
                Check(!toggles[seat].interactable && toggles[seat].transform.Find("Label").GetComponent<Text>().text == "隐\n藏",
                    "Replay visibility toggle is enabled or disagrees with the face-up hand");
            }
            return total;
        }

        private static void CheckRestoredBoardLayers(SplendorGame game, RectTransform[] boards, int[] layers)
        {
            Check(!(bool)Field(game, "isReplaying") && Field(game, "replayTable") == null
                && !((GameObject)Field(game, "replayControls")).activeSelf && GameObject.Find("ReplayTable") == null,
                "Leaving replay retained an active replay surface or controls");
            var root = (Transform)Field(game, "root");
            for (var i = 0; i < boards.Length; i++)
                Check(boards[i].parent == root && boards[i].GetSiblingIndex() == layers[i],
                    "Leaving replay changed the render/input layer of " + boards[i].name);
        }

        private static void CheckOverlayCoversBoards(Transform overlay, RectTransform[] boards)
        {
            // Native UGUI depths remain -1 for newly enabled graphics until a real render in batch mode.
            Capture("play-check-replay-exit-" + overlay.name.ToLowerInvariant() + ".png");
            Canvas.ForceUpdateCanvases();
            foreach (var board in boards.Where(board => board.gameObject.activeInHierarchy))
            {
                var point = RectTransformUtility.WorldToScreenPoint(null, board.TransformPoint(board.rect.center));
                var hits = new System.Collections.Generic.List<RaycastResult>();
                EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
                Check(hits.Count > 0 && hits[0].gameObject.transform.IsChildOf(overlay),
                    overlay.name + " is covered by " + board.name + ": " + string.Join(",", hits.Select(hit => hit.gameObject.name)));
            }
        }

        private static void Capture(string name)
        {
            typeof(SplendorPlayCheck).GetMethod("Capture", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { name, 3840, 2160 });
        }
    }
}

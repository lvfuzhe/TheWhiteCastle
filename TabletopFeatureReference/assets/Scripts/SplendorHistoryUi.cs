// Adapted from AzulHistoryUi.cs: match recording, saved-match rankings and state-based read-only replay.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Splendor.History;
using UnityEngine;
using UnityEngine.UI;

public partial class SplendorGame
{
    private SplendorMatchRecord currentMatch, replayMatch;
    private SplendorHistoryStore historyStore;
    private GameObject rankingOverlay, replayControls;
    private RectTransform rankingRows, replayTable;
    private Text rankingTitle, rankingMessage, replayStatus;
    private Button replayPrevious, replayNext;
    private Slider replayProgress;
    private readonly Button[] rankingCounts = new Button[3];
    private int[] replayBoardSiblingIndices;
    private int rankingPlayerCount = 2, replayIndex;
    private bool isReplaying;
    private bool HistoryModalOpen { get { return (rankingOverlay != null && rankingOverlay.activeSelf)
        || (finalScoreOverlay != null && finalScoreOverlay.activeSelf); } }
    private SplendorHistoryStore HistoryStore
    {
        get { return historyStore ?? (historyStore = new SplendorHistoryStore(Path.Combine(Application.persistentDataPath, "Matches"))); }
    }

    private void BeginMatchRecording()
    {
        currentMatch = new SplendorMatchRecord { Id = Guid.NewGuid().ToString("N"), StartedUtc = DateTime.UtcNow.ToString("o"), PlayerCount = playerCount };
        RecordReplayFrame("开始游戏");
    }

    private SplendorHistoryState ExportHistoryState()
    {
        return new SplendorHistoryState
        {
            CurrentPlayer = currentPlayer, StartingPlayer = startingPlayer, ConfirmedTurns = confirmedTurns,
            GameOver = gameOver, RoundEnding = roundEnding, LastRoundPlayer = lastRoundPlayer, WinnerText = winnerText,
            Bank = (int[])bank.Clone(), PendingTake = (int[])pendingTake.Clone(),
            Players = players.Select(p => new SplendorHistoryPlayer { Name = p.name, Points = p.points,
                Tokens = (int[])p.tokens.Clone(), Bonuses = (int[])p.bonuses.Clone(), Reserved = p.reserved.ToArray(),
                Purchased = p.purchased.ToArray(), Nobles = p.nobles.ToArray() }).ToArray(),
            Decks = decks.Select(row => new SplendorCardRow { Cards = row.ToArray() }).ToArray(),
            Market = market.Select(row => new SplendorCardRow { Cards = row.ToArray() }).ToArray(),
            VisibleNobles = visibleNobles.ToArray(), EventLog = eventLog.ToArray()
        };
    }

    private void RecordReplayFrame(string action)
    {
        if (isReplaying || !gameStarted || currentMatch == null) return;
        currentMatch.Frames.Add(new SplendorReplayFrame
        {
            Action = action, State = ExportHistoryState(),
            ReservedVisible = (bool[])reservedVisible.Clone()
        });
    }

    private void ImportHistoryState(SplendorHistoryState state)
    {
        state.Validate();
        var snapshot = new GameSnapshot
        {
            bank = (int[])state.Bank.Clone(), currentPlayer = state.CurrentPlayer, startingPlayer = state.StartingPlayer,
            playerCount = state.Players.Length, confirmedTurns = state.ConfirmedTurns, selectedCardId = -1, selectedMarketLevel = -1,
            pendingTake = (int[])state.PendingTake.Clone(), pendingAction = PendingAction.None,
            gameOver = state.GameOver, roundEnding = state.RoundEnding, lastRoundPlayer = state.LastRoundPlayer, winnerText = state.WinnerText,
            players = state.Players.Select(p => new PlayerState { name = p.Name, points = p.Points,
                tokens = (int[])p.Tokens.Clone(), bonuses = (int[])p.Bonuses.Clone(), reserved = p.Reserved.ToList(),
                purchased = p.Purchased.ToList(), nobles = p.Nobles.ToList() }).ToList(),
            visibleNobles = state.VisibleNobles.ToList(), eventLog = state.EventLog.ToList(),
            decks = state.Decks.Select(row => row.Cards.ToList()).ToArray(),
            market = state.Market.Select(row => row.Cards.ToList()).ToArray()
        };
        RestoreState(snapshot);
    }

    private int[] GetWinnerIndices()
    {
        var score = players.Max(p => p.points);
        var fewestCards = players.Where(p => p.points == score).Min(p => p.purchased.Count);
        return Enumerable.Range(0, players.Count).Where(i => players[i].points == score && players[i].purchased.Count == fewestCards).ToArray();
    }

    private void SaveFinishedMatch()
    {
        if (isReplaying || !gameStarted || !gameOver || AnimationBusy || currentMatch == null) return;
        CommitFinalPlayerNames();
        var oldSavedUtc = currentMatch.SavedUtc;
        var oldFrameCount = currentMatch.Frames.Count;
        var replacedResult = oldFrameCount > 0 && currentMatch.Frames[oldFrameCount - 1].Action == "终局结果"
            ? currentMatch.Frames[oldFrameCount - 1] : null;
        try
        {
            if (replacedResult != null) currentMatch.Frames.RemoveAt(oldFrameCount - 1);
            RecordReplayFrame("终局结果");
            currentMatch.Names = players.Select(p => p.name).ToArray();
            currentMatch.Scores = players.Select(p => p.points).ToArray();
            currentMatch.CardCounts = players.Select(p => p.purchased.Count).ToArray();
            currentMatch.Winners = GetWinnerIndices();
            currentMatch.SavedUtc = DateTime.UtcNow.ToString("o");
            HistoryStore.Save(currentMatch);
            finalSaveMessage.text = "已保存本局结果与 " + currentMatch.Frames.Count + " 步复盘";
            saveMatchButton.transform.Find("Label").GetComponent<Text>().text = "更新保存";
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is FormatException || error is ArgumentException)
        {
            currentMatch.SavedUtc = oldSavedUtc;
            var retainedCount = oldFrameCount - (replacedResult == null ? 0 : 1);
            if (currentMatch.Frames.Count > retainedCount) currentMatch.Frames.RemoveRange(retainedCount, currentMatch.Frames.Count - retainedCount);
            if (replacedResult != null) currentMatch.Frames.Add(replacedResult);
            finalSaveMessage.text = "保存失败，请检查本地存储后重试";
        }
    }

    private void BuildHistoryUi(Transform parent)
    {
        rankingOverlay = CreatePanel("Rankings", parent, new Color(0.025f, 0.07f, 0.09f, 1f));
        Stretch(rankingOverlay.GetComponent<RectTransform>());
        rankingOverlay.GetComponent<Image>().raycastTarget = true;
        HistoryLabel("RankingHeading", rankingOverlay.transform, "排行榜 · 本地已保存对局", new Vector4(0.04f, 0.89f, 0.73f, 0.97f), 30);
        HistoryButton("RankingBack", rankingOverlay.transform, "返回", new Vector4(0.82f, 0.89f, 0.96f, 0.96f), CloseRankings);
        for (var i = 0; i < 3; i++)
        {
            var count = i + 2;
            rankingCounts[i] = HistoryButton("RankingCount" + count, rankingOverlay.transform, count + " 人局",
                new Vector4(0.04f + i * 0.11f, 0.79f, 0.14f + i * 0.11f, 0.86f), () => SelectRankingCategory(count));
        }
        rankingTitle = HistoryLabel("RankingTitle", rankingOverlay.transform, "", new Vector4(0.40f, 0.79f, 0.95f, 0.86f), 23);
        rankingMessage = HistoryLabel("RankingMessage", rankingOverlay.transform, "", new Vector4(0.04f, 0.71f, 0.96f, 0.78f), 18);
        rankingRows = HistoryScroll("RankingList", rankingOverlay.transform, new Vector4(0.04f, 0.055f, 0.96f, 0.70f));
        rankingOverlay.SetActive(false);

        replayControls = CreatePanel("ReplayControls", parent, new Color(0.025f, 0.07f, 0.09f, 0.99f));
        SetRect(replayControls, 0.02f, 0.005f, 0.98f, 0.115f);
        replayControls.GetComponent<Image>().raycastTarget = true;
        replayStatus = HistoryLabel("ReplayStatus", replayControls.transform, "", new Vector4(0.015f, 0.59f, 0.84f, 0.97f), 16);
        HistoryButton("ReplayBack", replayControls.transform, "返回排行榜", new Vector4(0.85f, 0.56f, 0.99f, 0.96f), CloseReplay, 16);
        replayPrevious = HistoryButton("ReplayPrevious", replayControls.transform, "后退", new Vector4(0.015f, 0.08f, 0.09f, 0.50f), () => SeekReplay(replayIndex - 1), 16);
        replayNext = HistoryButton("ReplayNext", replayControls.transform, "前进", new Vector4(0.10f, 0.08f, 0.175f, 0.50f), () => SeekReplay(replayIndex + 1), 16);
        HistoryButton("ReplayResult", replayControls.transform, "结果", new Vector4(0.91f, 0.08f, 0.99f, 0.50f), () => SeekReplay(replayMatch.Frames.Count - 1), 16);
        var sliderPanel = CreatePanel("ReplayProgress", replayControls.transform, new Color(0.14f, 0.25f, 0.28f));
        SetRect(sliderPanel, 0.20f, 0.16f, 0.88f, 0.43f);
        sliderPanel.GetComponent<Image>().raycastTarget = true;
        replayProgress = sliderPanel.AddComponent<Slider>();
        var handle = CreateImage("Handle", sliderPanel.transform, new Color(1f, 0.82f, 0.32f));
        handle.raycastTarget = true; handle.rectTransform.sizeDelta = new Vector2(24f, 0f);
        replayProgress.handleRect = handle.rectTransform; replayProgress.targetGraphic = handle;
        replayProgress.wholeNumbers = true;
        replayProgress.onValueChanged.AddListener(value => SeekReplay(Mathf.RoundToInt(value)));
        replayControls.SetActive(false);
    }

    private Text HistoryLabel(string name, Transform parent, string value, Vector4 bounds, int size)
    {
        var text = CreateText(name, parent, value, size, Color.white, TextAnchor.MiddleLeft);
        text.supportRichText = false; SetRect(text.rectTransform, bounds.x, bounds.y, bounds.z, bounds.w);
        return text;
    }

    private Button HistoryButton(string name, Transform parent, string value, Vector4 bounds, UnityEngine.Events.UnityAction action, int size = 20)
    {
        var button = CreateButton(name, parent, value, size, new Color(0.10f, 0.30f, 0.36f), action);
        SetRect(button.GetComponent<RectTransform>(), bounds.x, bounds.y, bounds.z, bounds.w);
        button.transform.Find("Label").GetComponent<Text>().supportRichText = false;
        return button;
    }

    private RectTransform HistoryScroll(string name, Transform parent, Vector4 bounds)
    {
        var viewport = CreatePanel(name, parent, new Color(0.035f, 0.11f, 0.14f));
        SetRect(viewport, bounds.x, bounds.y, bounds.z, bounds.w);
        viewport.GetComponent<Image>().raycastTarget = true;
        viewport.AddComponent<Mask>().showMaskGraphic = true;
        var scroll = viewport.AddComponent<ScrollRect>();
        var content = (RectTransform)CreateContainer(name + "Rows", viewport.transform);
        content.anchorMin = new Vector2(0f, 1f); content.anchorMax = Vector2.one;
        content.pivot = new Vector2(0.5f, 1f); content.sizeDelta = Vector2.zero;
        scroll.viewport = viewport.GetComponent<RectTransform>(); scroll.content = content;
        scroll.horizontal = false; scroll.vertical = true; scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 45f;
        return content;
    }

    private void OpenRankings()
    {
        if (isReplaying || gameStarted && !gameOver) return;
        rankingPlayerCount = gameStarted ? playerCount : configuredPlayerCount;
        rankingOverlay.SetActive(true); rankingOverlay.transform.SetAsLastSibling();
        RefreshRankings();
    }

    private void CloseRankings()
    {
        rankingOverlay.SetActive(false);
        RefreshActionText();
    }

    private void SelectRankingCategory(int count) { rankingPlayerCount = Mathf.Clamp(count, 2, 4); RefreshRankings(); }

    private void RefreshRankings()
    {
        Clear(rankingRows);
        for (var i = 0; i < 3; i++) rankingCounts[i].GetComponent<Image>().color = i + 2 == rankingPlayerCount
            ? new Color(0.12f, 0.52f, 0.50f) : new Color(0.10f, 0.30f, 0.36f);
        rankingTitle.text = rankingPlayerCount + " 人局 · 单局总分排行";
        try
        {
            int skipped;
            var entries = SplendorHistoryStore.Rank(HistoryStore.Load(out skipped), rankingPlayerCount);
            rankingMessage.text = entries.Count == 0 ? "暂无已保存对局，请在终局计分板点击保存。"
                : "同名玩家各局独立排行 · 点击条目查看该局复盘";
            if (skipped > 0) rankingMessage.text += " · " + skipped + " 条记录无法读取";
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                DateTime saved;
                var date = DateTime.TryParse(entry.Match.SavedUtc, out saved) ? saved.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";
                var button = CreateButton("RankingEntry" + i, rankingRows,
                    (i + 1) + "    " + entry.Name + "    " + entry.Score + " 分    发展牌 " + entry.CardCount + " 张    " + date + "    查看复盘",
                    20, new Color(0.10f, 0.30f, 0.36f), () => OpenReplay(entry.Match));
                button.transform.Find("Label").GetComponent<Text>().supportRichText = false;
                var rect = button.GetComponent<RectTransform>();
                rect.anchorMin = new Vector2(0f, 1f); rect.anchorMax = Vector2.one; rect.pivot = new Vector2(0.5f, 1f);
                rect.sizeDelta = new Vector2(-16f, 64f); rect.anchoredPosition = new Vector2(0f, -i * 76f - 8f);
            }
            rankingRows.sizeDelta = new Vector2(0f, entries.Count * 76f + 16f);
            Canvas.ForceUpdateCanvases();
            rankingRows.GetComponentInParent<ScrollRect>().verticalNormalizedPosition = 1f;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        { rankingMessage.text = "无法读取本地对局，请检查存储后重试。"; }
    }

    private void OpenReplay(SplendorMatchRecord record)
    {
        if (isReplaying || gameStarted && !gameOver || AnimationBusy) return;
        record.Validate();
        ClosePurchasedDetails();
        foreach (var card in purchasedDetailCards.ToArray()) if (card != null) Destroy(card.gameObject);
        purchasedDetailCards.Clear(); purchasedDetailsClosing = false; purchasedDetailsPopup.SetActive(false);
        ClearCardContext(); CloseSettings(); ResetFinalScoreUi();
        currentMatch = null; replayMatch = record; isReplaying = true; gameStarted = true;
        undoSnapshot = null; ClearPreviewState();
        startScreen.SetActive(false); rankingOverlay.SetActive(false); settingsButton.gameObject.SetActive(false);
        replayBoardSiblingIndices = tableBoards.Select(board => board.transform.GetSiblingIndex()).ToArray();
        replayTable = (RectTransform)CreateContainer("ReplayTable", root);
        Stretch(replayTable); replayTable.localScale = Vector3.one * 0.86f;
        replayTable.anchoredPosition = new Vector2(0f, 60f);
        foreach (var board in tableBoards) board.transform.SetParent(replayTable, false);
        replayControls.SetActive(true); replayControls.transform.SetAsLastSibling();
        replayProgress.SetValueWithoutNotify(0); replayProgress.minValue = 0; replayProgress.maxValue = record.Frames.Count - 1;
        SeekReplay(0);
    }

    private void SeekReplay(int index)
    {
        if (!isReplaying || replayMatch == null) return;
        replayIndex = Mathf.Clamp(index, 0, replayMatch.Frames.Count - 1);
        var frame = replayMatch.Frames[replayIndex];
        motions.CompleteImmediately();
        ImportHistoryState(frame.State);
        LayoutPlayerRows();
        for (var i = 0; i < players.Count; i++) players[i].name = replayMatch.Names[i];
        Array.Copy(frame.ReservedVisible, reservedVisible, 4);
        RefreshAll();
        foreach (var board in tableBoards)
        {
            board.ResetLayout();
            board.SetInputSuspended(true);
        }
        replayProgress.SetValueWithoutNotify(replayIndex);
        replayPrevious.interactable = replayIndex > 0; replayNext.interactable = replayIndex + 1 < replayMatch.Frames.Count;
        var round = Mathf.Max(0, frame.State.ConfirmedTurns - (gameOver ? 1 : 0)) / playerCount + 1;
        replayStatus.text = "第 " + round + " 轮 · " + (replayIndex + 1)
            + " / " + replayMatch.Frames.Count + " · " + frame.Action;
        if (gameOver) replayStatus.text += " · " + string.Join("  ", players.Select(p => p.name + " " + p.points + " 分"));
    }

    private void RefreshHistoryReadOnlyState()
    {
        if (saveMatchButton != null) saveMatchButton.interactable = gameStarted && gameOver && !isReplaying
            && currentMatch != null && !AnimationBusy;
        foreach (var board in tableBoards)
            foreach (var scroll in board.GetComponentsInChildren<ScrollRect>(true)) scroll.enabled = !isReplaying;
        if (!isReplaying) return;
        foreach (var board in tableBoards)
        {
            board.SetInputSuspended(true);
            foreach (var button in board.GetComponentsInChildren<Button>(true))
            {
                button.transition = Selectable.Transition.None;
                button.interactable = false;
            }
        }
    }

    private void CloseReplay()
    {
        if (!isReplaying) return;
        var category = rankingPlayerCount;
        ResetHistoryViews();
        ShowStartScreen();
        OpenRankings();
        SelectRankingCategory(category);
    }

    private void ResetHistoryViews()
    {
        isReplaying = false; replayMatch = null;
        if (replayTable != null)
        {
            for (var i = 0; i < tableBoards.Count; i++)
            {
                var board = tableBoards[i];
                board.transform.SetParent(root, false);
                // SetParent appends above the menus; restore both drawing and raycast order.
                board.transform.SetSiblingIndex(replayBoardSiblingIndices[i]);
                board.ResetLayout();
                board.SetInputSuspended(false);
            }
            replayTable.gameObject.SetActive(false);
            Destroy(replayTable.gameObject); replayTable = null;
            replayBoardSiblingIndices = null;
        }
        if (rankingOverlay != null) rankingOverlay.SetActive(false);
        if (replayControls != null) replayControls.SetActive(false);
        ResetFinalScoreUi();
    }
}

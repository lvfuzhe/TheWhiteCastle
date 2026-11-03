// Adapted from AzulFinalScores.cs: editable names, final-score table, minimize/restore and per-match saving.
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public partial class SplendorGame
{
    private GameObject finalScoreOverlay;
    private RectTransform finalScoreRows, finalScoreNameRow;
    private Button finalScoreRestoreButton, saveMatchButton;
    private Text finalScoreWinner, finalSaveMessage;
    private readonly List<InputField> finalScoreNameInputs = new List<InputField>();

    private void BuildFinalScoreUi(Transform parent)
    {
        finalScoreOverlay = CreatePanel("FinalScores", parent, new Color(0f, 0f, 0f, 0.60f));
        Stretch(finalScoreOverlay.GetComponent<RectTransform>());
        finalScoreOverlay.GetComponent<Image>().raycastTarget = true;
        var dialog = CreatePanel("FinalScoresDialog", finalScoreOverlay.transform, new Color(0.025f, 0.07f, 0.09f, 1f));
        SetRect(dialog, 0.15f, 0.13f, 0.85f, 0.90f); dialog.GetComponent<Image>().raycastTarget = true;
        HistoryLabel("FinalScoresHeading", dialog.transform, "终局计分", new Vector4(0.04f, 0.87f, 0.46f, 0.98f), 29);
        saveMatchButton = HistoryButton("SaveMatch", dialog.transform, "保存", new Vector4(0.56f, 0.89f, 0.74f, 0.97f), SaveFinishedMatch);
        HistoryButton("MinimizeScores", dialog.transform, "最小化", new Vector4(0.77f, 0.89f, 0.96f, 0.97f), MinimizeFinalScores);
        finalScoreWinner = HistoryLabel("FinalScoreWinner", dialog.transform, "", new Vector4(0.04f, 0.79f, 0.96f, 0.88f), 23);
        finalScoreWinner.color = new Color(1f, 0.86f, 0.45f);
        HistoryLabel("FinalScoresHint", dialog.transform, "总分最高者获胜；同分时发展牌较少者优先。点击玩家名称可修改。",
            new Vector4(0.04f, 0.73f, 0.96f, 0.79f), 16);
        finalScoreNameRow = CreatePanel("FinalScoreNames", dialog.transform, new Color(0.06f, 0.20f, 0.25f)).GetComponent<RectTransform>();
        SetRect(finalScoreNameRow, 0.04f, 0.64f, 0.96f, 0.72f);
        finalScoreRows = HistoryScroll("FinalScoreTable", dialog.transform, new Vector4(0.04f, 0.19f, 0.96f, 0.64f));
        finalSaveMessage = HistoryLabel("FinalSaveMessage", dialog.transform, "", new Vector4(0.04f, 0.12f, 0.96f, 0.19f), 17);
        HistoryButton("FinalScoresRankings", dialog.transform, "排行榜 / 复盘", new Vector4(0.04f, 0.025f, 0.34f, 0.105f), OpenRankings);
        HistoryButton("FinalScoresHome", dialog.transform, "返回主页", new Vector4(0.66f, 0.025f, 0.96f, 0.105f), ShowStartScreen);
        finalScoreRestoreButton = HistoryButton("RestoreFinalScores", parent, "计分板", new Vector4(0.08f, 0.015f, 0.18f, 0.075f), ShowFinalScores);
        ResetFinalScoreUi();
    }

    private void ShowFinalScores()
    {
        if (!gameStarted || !gameOver || isReplaying) return;
        BuildFinalScoreTable();
        UpdateFinalWinner();
        finalScoreOverlay.SetActive(true); finalScoreOverlay.transform.SetAsLastSibling();
        finalScoreRestoreButton.gameObject.SetActive(false);
        saveMatchButton.interactable = currentMatch != null && !AnimationBusy;
        saveMatchButton.transform.Find("Label").GetComponent<Text>().text = currentMatch != null && currentMatch.SavedUtc != null ? "更新保存" : "保存";
        foreach (var board in tableBoards) board.SetInputSuspended(true);
        RefreshActionText();
    }

    private void MinimizeFinalScores()
    {
        CommitFinalPlayerNames();
        finalScoreOverlay.SetActive(false); finalScoreRestoreButton.gameObject.SetActive(true);
        finalScoreRestoreButton.transform.SetAsLastSibling();
        foreach (var board in tableBoards) board.SetInputSuspended(ModalOpen);
        RefreshActionText();
    }

    private void ResetFinalScoreUi()
    {
        if (finalScoreOverlay != null) finalScoreOverlay.SetActive(false);
        if (finalScoreRestoreButton != null) finalScoreRestoreButton.gameObject.SetActive(false);
        if (finalSaveMessage != null) finalSaveMessage.text = "";
        finalScoreNameInputs.Clear();
    }

    private void UpdateFinalWinner()
    {
        if (!gameOver || players.Count == 0) return;
        var winners = GetWinnerIndices();
        winnerText = string.Join("、", winners.Select(i => players[i].name))
            + (winners.Length > 1 ? " 并列获胜 · " : " 获胜 · ") + players[winners[0]].points + " 分";
        finalScoreWinner.text = winnerText;
    }

    private void CommitFinalPlayerNames()
    {
        for (var i = 0; i < finalScoreNameInputs.Count && i < players.Count; i++)
        {
            var name = finalScoreNameInputs[i].text.Trim();
            players[i].name = string.IsNullOrEmpty(name) ? "玩家 " + (i + 1) : name;
            finalScoreNameInputs[i].SetTextWithoutNotify(players[i].name);
        }
        UpdateFinalWinner();
        RefreshPlayerSeats();
    }

    private void BuildFinalScoreTable()
    {
        Clear(finalScoreNameRow); Clear(finalScoreRows); finalScoreNameInputs.Clear();
        HistoryLabel("ScoreItemHeading", finalScoreNameRow, "计分项目", new Vector4(0.02f, 0f, 0.26f, 1f), 20);
        var columnWidth = 0.72f / playerCount;
        for (var player = 0; player < playerCount; player++)
        {
            var panel = CreatePanel("FinalPlayerName" + player, finalScoreNameRow, new Color(0.10f, 0.29f, 0.34f));
            SetRect(panel, 0.27f + columnWidth * player, 0.08f, 0.27f + columnWidth * (player + 1) - 0.01f, 0.92f);
            var input = panel.AddComponent<InputField>(); input.targetGraphic = panel.GetComponent<Image>();
            var text = CreateText("NameText", panel.transform, "", 20, Color.white, TextAnchor.MiddleCenter);
            Stretch(text.rectTransform); text.supportRichText = false;
            input.textComponent = text; input.characterLimit = 12; input.lineType = InputField.LineType.SingleLine;
            input.text = players[player].name;
            input.onEndEdit.AddListener(_ => CommitFinalPlayerNames());
            finalScoreNameInputs.Add(input);
        }
        var row = 0;
        AddFinalScoreRow(ref row, "发展牌得分", p => players[p].purchased.Sum(id => cards[id].points).ToString());
        AddFinalScoreRow(ref row, "贵族得分", p => players[p].nobles.Sum(id => nobles[id].points).ToString());
        AddFinalScoreRow(ref row, "最终总分", p => players[p].points.ToString(), true);
        AddFinalScoreRow(ref row, "发展牌数量（同分判定）", p => players[p].purchased.Count.ToString());
        AddFinalScoreRow(ref row, "贵族数量", p => players[p].nobles.Count.ToString());
        AddFinalScoreRow(ref row, "持有宝石 / 预留牌", p => players[p].tokens.Sum() + " / " + players[p].reserved.Count);
        AddFinalScoreRow(ref row, "本局名次", p => (1 + players.Count(other => other.points > players[p].points
            || other.points == players[p].points && other.purchased.Count < players[p].purchased.Count)).ToString(), true);
        finalScoreRows.sizeDelta = new Vector2(0f, row * 52f);
        Canvas.ForceUpdateCanvases();
        finalScoreRows.GetComponentInParent<ScrollRect>(true).verticalNormalizedPosition = 1f;
    }

    private void AddFinalScoreRow(ref int index, string label, System.Func<int, string> value, bool emphasis = false)
    {
        var panel = CreatePanel("FinalScoreRow" + index, finalScoreRows, emphasis
            ? new Color(0.12f, 0.30f, 0.29f) : new Color(0.045f, 0.14f, 0.17f));
        var rect = panel.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0f, 1f); rect.anchorMax = Vector2.one; rect.pivot = new Vector2(0.5f, 1f);
        rect.sizeDelta = new Vector2(0f, 50f); rect.anchoredPosition = new Vector2(0f, -index++ * 52f);
        HistoryLabel("ScoreLabel", panel.transform, label, new Vector4(0.02f, 0f, 0.26f, 1f), 17);
        var width = 0.72f / playerCount;
        for (var p = 0; p < playerCount; p++)
        {
            var text = HistoryLabel("ScoreValue" + p, panel.transform, value(p), new Vector4(0.27f + p * width, 0f, 0.27f + (p + 1) * width - 0.01f, 1f), 20);
            text.alignment = TextAnchor.MiddleCenter;
            if (emphasis) { text.fontStyle = FontStyle.Bold; text.color = new Color(1f, 0.86f, 0.45f); }
        }
    }
}

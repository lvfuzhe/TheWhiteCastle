using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        static readonly string[] MemberFamilies = { "courtier", "gardener", "warrior" };
        const float ReserveSlotPitch = 88f;
        const int ReserveSlots = 5;
        readonly bool[,] reserveRowsRaised = new bool[4, MemberFamilies.Length];

        static string MemberAsset(int player, int family)
        {
            return "Bga/components/base/pieces/" + MemberFamilies[family] + "-" + Catalog.PlayerColors[player];
        }

        Image MemberPiece(Transform parent, string name, int player, int family, Vector2 point, Vector2 size)
        {
            var image = Image(parent, name, MemberAsset(player, family), point, size);
            image.gameObject.AddComponent<TabletopPieceDepth>();
            return image;
        }

        static float ReservePieceX(int piece) { return 905f + ReserveSlotPitch * piece; }

        Vector2 ReservePiecePoint(int player, int family, int piece)
        {
            return PlayerPoint(ReservePieceX(piece), 285f + 190f * family) + ReserveRowOffset(player, family);
        }

        Vector2 ReserveRowOffset(int player, int family)
        {
            // Use seat-local coordinates so "up" always follows the player's board.
            return reserveRowsRaised[player, family] ? Vector2.up * ReserveSlotPitch : Vector2.zero;
        }

        void RenderReserveRow(int player, int family, int deployed)
        {
            if (deployed >= ReserveSlots) return;

            var center = (ReservePiecePoint(player, family, deployed) +
                ReservePiecePoint(player, family, ReserveSlots - 1)) * .5f;
            var restingCenter = center - ReserveRowOffset(player, family);
            var rowRect = Rect(seats[player], "ReserveRow_" + MemberFamilies[family], center, Vector2.zero);
            var row = rowRect.gameObject.AddComponent<Button>();
            row.interactable = !IsReplay;
            row.transition = Selectable.Transition.None;
            row.navigation = new Navigation { mode = Navigation.Mode.None };

            for (int piece = deployed; piece < ReserveSlots; piece++)
            {
                var image = MemberPiece(rowRect, "Reserve_" + MemberFamilies[family] + "_" + piece, player, family,
                    ReservePiecePoint(player, family, piece) - center, PlayerSizeMm(11, 13));
                image.raycastTarget = !IsReplay;
                if (piece == deployed) row.targetGraphic = image;
            }

            row.onClick.AddListener(() =>
            {
                if (!row.interactable || motion.IsBusy) return;
                reserveRowsRaised[player, family] = !reserveRowsRaised[player, family];
                rowRect.anchoredPosition = restingCenter + ReserveRowOffset(player, family);
            });
        }

        IEnumerator SmokeReserveRows(string output)
        {
            StartGame(2, 2026);
            yield return new WaitForEndOfFrame();
            string state = JsonUtility.ToJson(Game.State);
            int frames = Recording.frames.Count;
            for (int player = 0; player < 2; player++)
            {
                for (int family = 0; family < MemberFamilies.Length; family++)
                {
                    string name = "ReserveRow_" + MemberFamilies[family];
                    var row = (RectTransform)seats[player].Find(name);
                    var before = row.anchoredPosition;
                    var piece = (RectTransform)row.Find("Reserve_" + MemberFamilies[family] + "_0");
                    var button = row.GetComponent<Button>();
                    ValidateButtonRaycast(button, piece);
                    var pointer = TestFinger(103, RectTransformUtility.WorldToScreenPoint(UiEventCamera, piece.position));
                    ExecuteEvents.Execute(row.gameObject, pointer, ExecuteEvents.pointerDownHandler);
                    ExecuteEvents.Execute(row.gameObject, pointer, ExecuteEvents.pointerUpHandler);
                    if (!pointer.eligibleForClick) throw new Exception("Smoke: reserve row rejected a tap");
                    ExecuteEvents.Execute(row.gameObject, pointer, ExecuteEvents.pointerClickHandler);
                    if (row.anchoredPosition != before + Vector2.up * ReserveSlotPitch)
                        throw new Exception("Smoke: reserve row did not lift by one slot");

                    Refresh();
                    yield return new WaitForEndOfFrame();
                    row = (RectTransform)seats[player].Find(name);
                    piece = (RectTransform)row.Find("Reserve_" + MemberFamilies[family] + "_4");
                    button = row.GetComponent<Button>();
                    ValidateButtonRaycast(button, piece);
                    if (row.anchoredPosition != before + Vector2.up * ReserveSlotPitch)
                        throw new Exception("Smoke: refreshing the table reset a raised row");
                    var drag = row.GetComponent<TabletopBoardGesture>();
                    drag.OnPointerDown(pointer); drag.OnBeginDrag(pointer); drag.OnEndDrag(pointer);
                    if (pointer.eligibleForClick) throw new Exception("Smoke: dragging a reserve row would trigger a tap");
                    if (player == 0 && family == MemberFamilies.Length - 1)
                        CaptureValidation(Path.Combine(output, "reserve-row-raised.png"));
                    button.onClick.Invoke();
                    if (row.anchoredPosition != before)
                        throw new Exception("Smoke: reserve row did not return to its original slots");
                }
            }
            if (JsonUtility.ToJson(Game.State) != state || Recording.frames.Count != frames)
                throw new Exception("Smoke: inspecting reserve rows changed the match");
            Debug.Log("WHITE_CASTLE_RESERVE_ROWS_OK: both seat orientations, all three rows, tap, drag, refresh and collapse.");
        }
    }
}

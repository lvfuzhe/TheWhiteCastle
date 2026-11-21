using System;
using System.Collections;
using System.IO;
using System.Linq;
using TMPro;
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

        static string BoardMemberName(int player, int family, int location)
        {
            return $"Member_{MemberFamilies[family]}_{player}_{location}";
        }

        Vector2 BoardMemberPoint(int player, int family, int location)
        {
            if (family == 0)
            {
                var point = CourtierPiecePoint(location, player);
                return BoardPoint(point.x, point.y);
            }
            if (family == 1)
                return BoardPoint(80 + (location % 2) * 164, 297 + (location / 2) * 213) + new Vector2(5 + player * 15, -19);
            return WarriorPiecePoint(location, player);
        }

        void RenderBoardMember(int player, int family, int location, int count)
        {
            var size = family == 0 ? new Vector2(19, 27) : family == 1 ? new Vector2(22, 30) : WarriorPieceSize;
            var image = MemberPiece(board, BoardMemberName(player, family, location), player, family,
                BoardMemberPoint(player, family, location), size);
            if (family == 1) return;

            var offset = family == 0 ? BoardPoint(0, 25) - BoardPoint(0, 0) : new Vector2(0, -20);
            var labelSize = family == 0 ? new Vector2(25, 18) : new Vector2(22, 20);
            Label(image.transform, count.ToString(), offset, labelSize, 13, ink);
        }

        static void SetBoardMemberCount(Image image, int count)
        {
            image.enabled = count > 0;
            var label = image.GetComponentInChildren<TMP_Text>(true);
            if (label == null) return;
            label.text = count.ToString();
            label.gameObject.SetActive(count > 0);
        }

        void AnimateMembers(State old)
        {
            int player = old.active;
            var before = old.players[player];
            var after = Game.State.players[player];
            int[][] oldPieces = { before.courtiers, before.gardeners, before.warriors };
            int[][] newPieces = { after.courtiers, after.gardeners, after.warriors };
            for (int family = 0; family < MemberFamilies.Length; family++)
            {
                int reserveSlot = oldPieces[family].Count(location => location >= 0);
                for (int piece = 0; piece < ReserveSlots; piece++)
                {
                    int previous = oldPieces[family][piece];
                    int location = newPieces[family][piece];
                    if (location < 0 || location == previous) continue;

                    var destination = board.Find(BoardMemberName(player, family, location)).GetComponent<Image>();
                    int previousCount = oldPieces[family].Count(value => value == location);
                    int landedCount = newPieces[family].Count(value => value == location);
                    SetBoardMemberCount(destination, previousCount);
                    var target = destination.rectTransform;
                    var source = previous < 0
                        ? Rect(seats[player], "MemberFlightSource", ReservePiecePoint(player, family, reserveSlot++), PlayerSizeMm(11, 13))
                        : Rect(board, "MemberFlightSource", BoardMemberPoint(player, family, previous), target.sizeDelta);
                    motion.Fly(destination.sprite, source, target, target.sizeDelta,
                        landed: () => { if (destination != null) SetBoardMemberCount(destination, landedCount); });
                    Destroy(source.gameObject);
                }
            }
        }

        IEnumerator SmokeMemberLandings(State ready)
        {
            var cases = new[]
            {
                (task: "warrior", command: "yard:0", family: 2, location: 0, existing: 0),
                (task: "warrior", command: "yard:1", family: 2, location: 1, existing: 1),
                (task: "gardener", command: "garden:0", family: 1, location: 0, existing: 0),
                (task: "audience", command: "audience", family: 0, location: 0, existing: 1),
                (task: "climb", command: "climb:0:1", family: 0, location: 1, existing: 0)
            };
            foreach (var scenario in cases)
            {
                var setup = ready.Copy();
                setup.tasks.Clear();
                setup.tasks.Add(Catalog.Do(scenario.task));
                int player = setup.active;
                if (scenario.family == 2 && scenario.existing > 0)
                    setup.players[player].warriors[0] = scenario.location;
                Game = new Rules(setup);
                Recording = new Match();
                History.Append(Recording, Game.State, "Member landing validation");
                selectedDie = selectedCourtier = -1;
                BuildTable();
                Refresh();

                InvokeTableChoice(Game.Choices().Single(choice => choice.id == scenario.command));
                string name = BoardMemberName(player, scenario.family, scenario.location);
                var destination = board.Find(name).GetComponent<Image>();
                var flying = flightLayer.GetComponentsInChildren<Image>()
                    .Single(image => image.sprite == destination.sprite);
                if (flying.rectTransform.position == destination.rectTransform.position)
                    throw new Exception("Smoke: the moving member started at its destination");
                CheckLandingView(destination, scenario.existing);
                if (scenario.command == "yard:0")
                {
                    ShowSettings();
                    CloseOverlay();
                }
                yield return new WaitForEndOfFrame();
                CheckLandingView(board.Find(name).GetComponent<Image>(), scenario.existing);
                while (motion.IsBusy) yield return null;
                CheckLandingView(board.Find(name).GetComponent<Image>(), scenario.existing + 1);
            }
            Debug.Log("WHITE_CASTLE_MEMBER_LANDINGS_OK: warrior, gardener, audience and climb, including occupied destinations.");

            void CheckLandingView(Image image, int count)
            {
                var label = image.GetComponentInChildren<TMP_Text>(true);
                if (image.enabled != (count > 0) ||
                    (label != null && (label.gameObject.activeSelf != (count > 0) || label.text != count.ToString())))
                    throw new Exception("Smoke: the destination does not match the number of members that have landed");
            }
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

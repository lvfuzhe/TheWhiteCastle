using System;
using System.Collections;
using System.Collections.Generic;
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
        const float WarriorStackStep = 4.25f;
        const float WarriorBadgeOffset = 18f;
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

        // Garden IDs are saved in pairs by bridge, with the coin reward cost on the even ID.
        static bool IsPaidGardenSlot(int location) => location % 2 == 0;

        Vector2 GardenCardPoint(int location)
        {
            // Center each card between its slot's side lines and align its top to the printed edge.
            var top = BoardArtworkPoint(IsPaidGardenSlot(location) ? 370 : 124, 333 + location / 2 * 322);
            return top - new Vector2(0, BoardCardSize.x * .5f);
        }

        Vector2 BoardMemberPoint(int player, int family, int location)
        {
            if (family == 1)
            {
                var owners = Enumerable.Range(0, Game.State.players.Length)
                    .Where(p => Game.State.players[p].gardeners.Contains(location)).ToArray();
                float ownerOffset = (Array.IndexOf(owners, player) - (owners.Length - 1) * .5f) * .09f;
                float printedOffset = IsPaidGardenSlot(location) ? .24f : -.25f;
                return GardenCardPoint(location) + new Vector2(BoardCardSize.y * (printedOffset + ownerOffset), -BoardCardSize.x * .045f);
            }
            return WarriorPiecePoint(location, player);
        }

        // Room edges in the archived BGA layout's 900 x 460 coordinate system.
        static readonly int[] CourtierAreaRight = { 686, 485, 681, 879, 523, 719 };
        static readonly int[] CourtierAreaBottom = { 460, 385, 385, 385, 286, 286 };
        static string CourtierName(int player, int piece) => $"Courtier_{player}_{piece}";

        Vector2 DaimyoCardPoint() => BoardPoint(765, 226);
        Vector2 DaimyoCardSize() => LandscapeBoardCardSize;
        Vector2 DaimyoFavorPoint(int slot) => DaimyoCardPoint() + Vector2.Scale(DaimyoCardSize(), new Vector2((slot - 1) / 3f, -.125f));

        IEnumerable<(int player, int piece, Vector2 point, Vector2 size)> DaimyoLayout(State state)
        {
            var claimed = state.DaimyoFavorCourtiers();
            int waiting = 0;
            // The printed silhouette takes up just under a third of the card's width.
            var favorSize = Vector2.one * (DaimyoCardSize().x * .265f);
            var waitingSize = new Vector2(19, 24);
            // Keep earlier arrivals in place as the queue grows upward behind the first row.
            var first = BoardArtworkPoint(1280, 391);
            foreach (int id in state.DaimyoCourtiers())
            {
                int slot = Array.IndexOf(claimed, id);
                if (slot >= 0) yield return (id / 5, id % 5, DaimyoFavorPoint(slot), favorSize);
                else
                {
                    int col = waiting % 6, row = waiting / 6;
                    yield return (id / 5, id % 5, first + new Vector2(col * 23, row * 27), waitingSize);
                    waiting++;
                }
            }
        }

        IEnumerable<(int player, int piece, Vector2 point, Vector2 size)> CourtierLayout(State state, int room)
        {
            if (room == 6)
            {
                foreach (var piece in DaimyoLayout(state)) yield return piece;
                yield break;
            }
            var pieces = state.players.SelectMany((player, index) => player.courtiers
                .Select((location, piece) => (player: index, piece, location))).Where(p => p.location == room).ToArray();
            if (pieces.Length == 0) yield break;

            float left = room == 0
                ? BoardArtworkPoint((CourtierAreaRight[room] - 100) * 2.5f, 0).x
                : CastleCardPoint(room - 1).x + BoardCardSize.x / 2;
            float right = BoardArtworkPoint(CourtierAreaRight[room] * 2.5f, 0).x;
            float bottom = BoardArtworkPoint(0, (CourtierAreaBottom[room] - (room == 0 ? 8 : 4)) * 2.5f).y;
            const float inset = 3f, gap = 2f;
            int columns = Math.Min(pieces.Length, room == 0 ? 5 : pieces.Length > 8 ? 3 : 2);
            int rows = (pieces.Length + columns - 1) / columns;
            float height = BoardArtworkSize(new Vector2(0, room == 0 ? 140f : 215f)).y;
            float scale = Mathf.Min(1f, (right - left - 2 * inset - (columns - 1) * gap) / (columns * 19f),
                (height - (rows - 1) * gap) / (rows * 27f));
            var size = new Vector2(19, 27) * scale;
            for (int i = 0; i < pieces.Length; i++)
            {
                int row = i / columns, col = i % columns;
                int inRow = Math.Min(columns, pieces.Length - row * columns);
                var point = new Vector2((left + right) * .5f + (col - (inRow - 1) * .5f) * (size.x + gap),
                    bottom + size.y * .5f + row * (size.y + gap));
                yield return (pieces[i].player, pieces[i].piece, point, size);
            }
        }

        void RenderCourtiers(State state)
        {
            for (int room = 0; room <= 6; room++)
                foreach (var piece in CourtierLayout(state, room))
                    MemberPiece(board, CourtierName(piece.player, piece.piece), piece.player, 0, piece.point, piece.size);
        }

        void AnimateCourtiers(State old)
        {
            int active = old.active;
            if (old.players[active].courtiers.SequenceEqual(Game.State.players[active].courtiers) &&
                old.favorOwners.SequenceEqual(Game.State.favorOwners)) return;
            var previous = Enumerable.Range(0, 7).SelectMany(room => CourtierLayout(old, room))
                .ToDictionary(piece => (piece.player, piece.piece));
            int reserve = old.players[active].courtiers.Count(room => room >= 0);
            foreach (var piece in Enumerable.Range(0, 7).SelectMany(room => CourtierLayout(Game.State, room)))
            {
                var target = (RectTransform)board.Find(CourtierName(piece.player, piece.piece));
                bool deployed = previous.TryGetValue((piece.player, piece.piece), out var origin);
                bool moved = piece.player == active && old.players[active].courtiers[piece.piece] != Game.State.players[active].courtiers[piece.piece];
                if (!moved)
                {
                    if (origin.point != piece.point || origin.size != piece.size)
                        motion.SlideTo(target, origin.point, piece.point, fromSize: origin.size);
                    continue;
                }
                var source = deployed ? Rect(board, "CourtierFlightSource", origin.point, origin.size)
                    : Rect(seats[active], "CourtierFlightSource", ReservePiecePoint(active, 0, reserve++), new Vector2(91.6667f, 108.3333f));
                var image = target.GetComponent<Image>();
                image.enabled = false;
                motion.Fly(image.sprite, source, target, piece.size, landed: () => { if (image != null) image.enabled = true; },
                    landingSound: () => sounds.Play(TableSound.Worker));
                Destroy(source.gameObject);
            }
        }

        void RenderBoardMember(int player, int family, int location, int count)
        {
            var size = family == 1 ? new Vector2(22, 30) : WarriorPieceSize;
            var image = MemberPiece(board, BoardMemberName(player, family, location), player, family,
                BoardMemberPoint(player, family, location), size);
            if (family == 1) return;

            // Draw each new warrior lower and in front so the earlier heads remain visible.
            for (int layer = 1; layer < ReserveSlots; layer++)
                MemberPiece(image.transform, "WarriorLayer_" + layer, player, family, new Vector2(0, -layer * WarriorStackStep), size);
            RenderCountBadge(image.transform, "WarriorCount", Vector2.zero, count);
            SetBoardMemberCount(image, count);
        }

        void RenderCountBadge(Transform parent, string name, Vector2 position, int count)
        {
            var badge = Box(parent, name, position, Vector2.one * 16f, Color.black);
            var face = Box(badge, "Face", Vector2.zero, Vector2.one * 13.5f, Color.white);
            badge.GetComponent<Graphic>().raycastTarget = false;
            face.GetComponent<Graphic>().raycastTarget = false;
            var label = Label(badge, count.ToString(), Vector2.zero, new Vector2(24f, 24f), 12, Color.black);
            label.fontStyle = FontStyles.Bold;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Overflow;
            if (count >= 10)
            {
                label.rectTransform.sizeDelta = new Vector2(12f, 24f);
                label.enableAutoSizing = true;
                label.fontSizeMin = 8f;
                label.fontSizeMax = 12f;
            }
        }

        static void SetBoardMemberCount(Image image, int count)
        {
            image.enabled = count > 0;
            var label = image.GetComponentInChildren<TMP_Text>(true);
            if (label == null) return;
            for (int layer = 1; layer < ReserveSlots; layer++)
                image.transform.Find("WarriorLayer_" + layer).gameObject.SetActive(count > layer);
            label.text = count.ToString();
            var badge = (RectTransform)label.transform.parent;
            badge.anchoredPosition = new Vector2(0, -WarriorBadgeOffset - Mathf.Max(0, count - 1) * WarriorStackStep);
            badge.gameObject.SetActive(count > 1);
        }

        void AnimateMembers(State old)
        {
            AnimateCourtiers(old);
            int player = old.active;
            var before = old.players[player];
            var after = Game.State.players[player];
            int[][] oldPieces = { before.courtiers, before.gardeners, before.warriors };
            int[][] newPieces = { after.courtiers, after.gardeners, after.warriors };
            for (int family = 1; family < MemberFamilies.Length; family++)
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
                    var target = family == 2 && landedCount > 1
                        ? (RectTransform)destination.transform.Find("WarriorLayer_" + (landedCount - 1))
                        : destination.rectTransform;
                    var source = previous < 0
                        ? Rect(seats[player], "MemberFlightSource", ReservePiecePoint(player, family, reserveSlot++), new Vector2(91.6667f, 108.3333f))
                        : Rect(board, "MemberFlightSource", BoardMemberPoint(player, family, previous), target.sizeDelta);
                    motion.Fly(destination.sprite, source, target, target.sizeDelta,
                        landed: () => { if (destination != null) SetBoardMemberCount(destination, landedCount); },
                        landingSound: () => sounds.Play(TableSound.Worker));
                    Destroy(source.gameObject);
                }
            }
        }

        IEnumerator SmokeMemberLandings(State ready, string output)
        {
            var cases = new[]
            {
                (task: "warrior", command: "yard:0", family: 2, location: 0, existing: 0),
                (task: "warrior", command: "yard:1", family: 2, location: 1, existing: 4),
                (task: "gardener", command: "garden:0", family: 1, location: 0, existing: 0),
                (task: "gardener", command: "garden:1", family: 1, location: 1, existing: 0),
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
                {
                    // Exercise a full stack next to all three other colors.
                    for (int p = 0; p < setup.players.Length; p++)
                        for (int piece = 0; piece < (p == player ? scenario.existing : 2); piece++)
                            setup.players[p].warriors[piece] = scenario.location;
                }
                bool grantsSeals = scenario.command == "garden:1";
                if (grantsSeals)
                {
                    setup.gardens[1] = 8;
                    setup.players[player].resources[(int)Resource.Seal] = 1;
                    setup.spaces[7].dice.AddRange(setup.bridge.Where(die => die.color == 0));
                    setup.bridge.RemoveAll(die => die.color == 0);
                }
                Game = new Rules(setup);
                Recording = new Match();
                History.Append(Recording, Game.State, "Member landing validation");
                selectedDie = selectedCourtier = -1;
                BuildTable();
                Refresh();

                if (scenario.family == 1)
                {
                    yield return new WaitForEndOfFrame();
                    for (int bridge = 0; bridge < 3; bridge++)
                    {
                        int right = bridge * 2, left = right + 1;
                        var leftCard = (RectTransform)board.Find("Garden_" + left);
                        var rightCard = (RectTransform)board.Find("Garden_" + right);
                        if (Catalog.Garden(setup.gardens[left]).kind == "pay" || Catalog.Garden(setup.gardens[right]).kind != "pay" ||
                            leftCard.anchoredPosition.x >= rightCard.anchoredPosition.x)
                            throw new Exception("Smoke: garden cards with a coin cost belong on the right of each bridge");
                    }
                    var card = (RectTransform)board.Find("Garden_" + scenario.location);
                    var choice = (RectTransform)boardChoiceButtons[scenario.command].transform;
                    if (card.anchoredPosition != choice.anchoredPosition)
                        throw new Exception("Smoke: gardener selection does not match its displayed card");
                    ValidateButtonRaycast(boardChoiceButtons[scenario.command]);
                }

                int coins = Game.Current.Get(Resource.Coin);
                int seals = Game.Current.Get(Resource.Seal);
                InvokeTableChoice(Game.Choices().Single(choice => choice.id == scenario.command));
                if (grantsSeals && (Game.Current.Get(Resource.Seal) != seals + 2 || Game.Current.Get(Resource.Coin) != coins))
                    throw new Exception("Smoke: the two-seal garden grants its printed reward immediately, even with no bridge dice");
                string name = scenario.family == 0 ? CourtierName(player, scenario.command == "audience" ? 1 : 0)
                    : BoardMemberName(player, scenario.family, scenario.location);
                var destination = board.Find(name).GetComponent<Image>();
                var flying = flightLayer.GetComponentsInChildren<Image>()
                    .Single(image => image.sprite == destination.sprite);
                if (flying.rectTransform.position == destination.rectTransform.position)
                    throw new Exception("Smoke: the moving member started at its destination");
                int visibleBeforeLanding = scenario.family == 0 ? 0 : scenario.existing;
                CheckLandingView(destination, visibleBeforeLanding);
                if (scenario.command == "yard:0")
                {
                    ShowSettings();
                    CloseOverlay();
                }
                yield return new WaitForEndOfFrame();
                CheckLandingView(board.Find(name).GetComponent<Image>(), visibleBeforeLanding);
                while (motion.IsBusy) yield return null;
                CheckLandingView(board.Find(name).GetComponent<Image>(), visibleBeforeLanding + 1);
                if (scenario.family == 2 && scenario.existing > 0)
                {
                    float rightEdge = float.NegativeInfinity;
                    for (int p = 0; p < setup.players.Length; p++)
                    {
                        var stack = (RectTransform)board.Find(BoardMemberName(p, 2, scenario.location));
                        float leftEdge = stack.anchoredPosition.x + stack.rect.xMin;
                        if (leftEdge <= rightEdge) throw new Exception("Smoke: different warrior colors overlap");
                        rightEdge = stack.anchoredPosition.x + stack.rect.xMax + stack.rect.width * .11f;
                        var badge = (RectTransform)stack.Find("WarriorCount");
                        var face = (RectTransform)badge.Find("Face");
                        var label = badge.GetComponentInChildren<TMP_Text>();
                        label.ForceMeshUpdate();
                        if (badge.GetComponent<Graphic>().color != Color.black || face.GetComponent<Graphic>().color != Color.white ||
                            label.color != Color.black || face.rect.width >= badge.rect.width ||
                            label.textInfo.characterCount != 1 || !label.textInfo.characterInfo[0].isVisible)
                            throw new Exception("Smoke: warrior count needs a black rim, a white center and black text below the stack");
                        float previousY = 0f;
                        int previousSibling = -1;
                        for (int layer = 1; layer < Game.State.players[p].warriors.Count(yard => yard == scenario.location); layer++)
                        {
                            var piece = (RectTransform)stack.Find("WarriorLayer_" + layer);
                            if (!piece.gameObject.activeSelf || piece.anchoredPosition.x != 0f ||
                                piece.anchoredPosition.y >= previousY || piece.GetSiblingIndex() <= previousSibling)
                                throw new Exception("Smoke: each added warrior must cover the feet while leaving the earlier heads exposed");
                            previousY = piece.anchoredPosition.y;
                            previousSibling = piece.GetSiblingIndex();
                        }
                        if (badge.anchoredPosition.y >= previousY + stack.rect.yMin)
                            throw new Exception("Smoke: the warrior count must sit below the front warrior");
                    }
                    yield return new WaitForEndOfFrame();
                    CaptureValidation(Path.Combine(output, "warrior-stacks.png"));
                }
                if (grantsSeals && (Game.Current.Get(Resource.Seal) != seals + 2 || Game.Current.Get(Resource.Coin) != coins))
                    throw new Exception("Smoke: a new gardener must grant its placement reward only once");
                if (scenario.family == 1)
                {
                    var card = (RectTransform)board.Find("Garden_" + scenario.location);
                    float offset = destination.rectTransform.anchoredPosition.x - card.anchoredPosition.x;
                    float side = scenario.location == 0 ? 1f : -1f;
                    if (Mathf.Abs(offset / card.rect.width - side * .25f) > .02f)
                        throw new Exception("Smoke: the gardener must land over the printed silhouette on its card");
                }
            }
            Debug.Log("WHITE_CASTLE_MEMBER_LANDINGS_OK: warrior, gardener, audience and climb, including occupied destinations.");

            void CheckLandingView(Image image, int count)
            {
                var label = image.GetComponentInChildren<TMP_Text>(true);
                if (image.enabled != (count > 0) ||
                    (label != null && (label.transform.parent.gameObject.activeSelf != (count > 1) || label.text != count.ToString())))
                    throw new Exception("Smoke: the destination does not match the number of members that have landed");
            }
        }

        IEnumerator SmokeCourtierLayout(State ready)
        {
            var setup = ready.Copy();
            setup.tasks.Add(Catalog.Do("climb"));
            foreach (var player in setup.players)
                for (int piece = 0; piece < player.courtiers.Length; piece++)
                    player.courtiers[piece] = piece < 2 ? 1 : piece + 1;
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Courtier room layout validation");
            BuildTable(); Refresh();
            yield return new WaitForEndOfFrame();

            foreach (var (room, pieceIds) in new[] { (1, new[] { 0, 1 }), (3, new[] { 2 }), (4, new[] { 3 }), (5, new[] { 4 }) })
            {
                var card = cardRects[room - 1];
                var occupied = new List<Rect>();
                for (int player = 0; player < setup.players.Length; player++)
                foreach (int piece in pieceIds)
                {
                    var marker = (RectTransform)board.Find(CourtierName(player, piece));
                    var bounds = new Rect(marker.anchoredPosition + marker.rect.min, marker.rect.size);
                    if (bounds.xMin <= card.anchoredPosition.x + card.rect.xMax || occupied.Any(other => bounds.Overlaps(other)))
                        throw new Exception("Smoke: courtier pieces must stay separated and clear of the room card");
                    occupied.Add(bounds);
                }
                if (occupied.Where((bounds, index) => index > 0 && bounds.yMin + .01f < occupied[index - 1].yMin).Any())
                    throw new Exception("Smoke: courtier rows must group pieces in player color and reserve order");
            }
            for (int piece = 0; piece < 2; piece++)
            {
                var target = boardChoiceButtons["courtier:" + piece];
                if (target.transform.position != board.Find(CourtierName(setup.active, piece)).position)
                    throw new Exception("Smoke: courtier climb targets must follow each individual piece");
                ValidateButtonRaycast(target);
            }
            Debug.Log("WHITE_CASTLE_COURTIER_LAYOUT_OK: colored pieces are distinct, clear of the cards and individually selectable");
        }

        IEnumerator SmokeDaimyoClimb(State ready, string output)
        {
            var setup = ready.Copy();
            int player = setup.active, opponent = (player + 1) % setup.players.Length;
            setup.daimyo = 1;
            setup.players[player].courtiers = new[] { 4, 4, 4, -1, -1 };
            setup.players[player].resources[(int)Resource.Seal] = 0;
            setup.players[player].lantern.Clear();
            setup.players[opponent].courtiers[0] = 6;
            setup.favorOwners[1] = opponent;
            setup.tasks.AddRange(Enumerable.Repeat(Catalog.Do("climb"), 3));
            Game = new Rules(setup);
            Recording = new Match();
            History.Append(Recording, Game.State, "Daimyo climb validation");
            BuildTable(); Refresh();

            yield return SelectCourtier(0);
            var options = boardChoiceButtons.Keys.Where(id => id.StartsWith("climb:0:6")).ToArray();
            if (!options.SequenceEqual(new[] { "climb:0:6:0", "climb:0:6:2" }))
                throw new Exception("Smoke: only unoccupied Daimyo slots should be clickable when climbing");
            foreach (var option in options) ValidateButtonRaycast(boardChoiceButtons[option]);
            boardChoiceButtons["climb:0:6:2"].onClick.Invoke();
            var arrived = board.Find(CourtierName(player, 0)).GetComponent<Image>();
            if (arrived.enabled || !motion.IsBusy || Game.State.favorOwners[2] != player)
                throw new Exception("Smoke: the courtier must fly directly to the selected favor when no lantern decision is needed");
            while (motion.IsBusy) yield return null;
            if (!arrived.enabled || arrived.rectTransform.anchoredPosition != DaimyoFavorPoint(2) ||
                Game.Choices().Any(choice => choice.id.StartsWith("favor:")))
                throw new Exception("Smoke: the courtier must land at the selected favor's center");

            yield return SelectCourtier(1);
            boardChoiceButtons["climb:1:6:0"].onClick.Invoke();
            while (motion.IsBusy) yield return null;
            yield return SelectCourtier(2);
            var full = boardChoiceButtons["climb:2:6"];
            if (((RectTransform)full.transform).sizeDelta != DaimyoCardSize() ||
                boardChoiceButtons.Keys.Any(id => id.StartsWith("climb:2:6:")))
                throw new Exception("Smoke: a full Daimyo card should highlight its whole surface");
            ValidateButtonRaycast(full);
            full.onClick.Invoke();
            while (motion.IsBusy) yield return null;
            var layout = DaimyoLayout(Game.State).ToArray();
            if (layout.Length != 4 || layout.Where(piece => piece.player == player && piece.piece == 2).Single().point.x <=
                DaimyoCardPoint().x + DaimyoCardSize().x * .5f)
                throw new Exception("Smoke: each top courtier is drawn once and overflow starts behind the card's occupied slots");
            yield return new WaitForEndOfFrame();
            CaptureValidation(Path.Combine(output, "daimyo-courtiers.png"));
            Debug.Log("WHITE_CASTLE_DAIMYO_CLIMB_OK: slot selection, centered landing and full-card overflow");

            IEnumerator SelectCourtier(int piece)
            {
                boardChoiceButtons["courtier:" + piece].onClick.Invoke();
                yield return new WaitForEndOfFrame();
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
                    ReservePiecePoint(player, family, piece) - center, new Vector2(91.6667f, 108.3333f));
                image.raycastTarget = !IsReplay;
                if (piece == deployed) row.targetGraphic = image;
            }

            row.onClick.AddListener(() =>
            {
                if (!row.interactable || motion.IsBusy) return;
                reserveRowsRaised[player, family] = !reserveRowsRaised[player, family];
                rowRect.anchoredPosition = restingCenter + ReserveRowOffset(player, family);
            });

            if (!IsReplay)
            {
                var point = PlayerPoint((ReservePieceX(0) + ReservePieceX(ReserveSlots - 1)) * .5f, 285f + 190f * family);
                var artwork = Rect(seats[player], "ReserveArtwork_" + MemberFamilies[family], point, new Vector2(ReserveSlots * ReserveSlotPitch, 170));
                artwork.SetSiblingIndex(1); // Above the board image and behind all of the pieces.
                var hitArea = artwork.gameObject.AddComponent<Image>();
                hitArea.color = Color.clear;
                var artworkButton = artwork.gameObject.AddComponent<Button>();
                artworkButton.targetGraphic = hitArea;
                artworkButton.transition = Selectable.Transition.None;
                artworkButton.navigation = new Navigation { mode = Navigation.Mode.None };
                artworkButton.onClick.AddListener(row.onClick.Invoke);
            }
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
                    if (Vector2.Distance(row.anchoredPosition, before + Vector2.up * ReserveSlotPitch) > .01f)
                        throw new Exception("Smoke: reserve row did not lift by one slot");

                    Refresh();
                    yield return new WaitForEndOfFrame();
                    row = (RectTransform)seats[player].Find(name);
                    piece = (RectTransform)row.Find("Reserve_" + MemberFamilies[family] + "_4");
                    button = row.GetComponent<Button>();
                    ValidateButtonRaycast(button, piece);
                    if (Vector2.Distance(row.anchoredPosition, before + Vector2.up * ReserveSlotPitch) > .01f)
                        throw new Exception("Smoke: refreshing the table reset a raised row");
                    var drag = row.GetComponent<TabletopBoardGesture>();
                    drag.OnPointerDown(pointer); drag.OnBeginDrag(pointer); drag.OnEndDrag(pointer);
                    if (pointer.eligibleForClick) throw new Exception("Smoke: dragging a reserve row would trigger a tap");
                    if (player == 0 && family == MemberFamilies.Length - 1)
                        CaptureValidation(Path.Combine(output, "reserve-row-raised.png"));
                    var artwork = (RectTransform)seats[player].Find("ReserveArtwork_" + MemberFamilies[family]);
                    TapArtwork(artwork, Vector2.zero);
                    if (Vector2.Distance(row.anchoredPosition, before) > .01f)
                        throw new Exception("Smoke: tapping the exposed artwork did not lower the reserve row");
                    TapArtwork(artwork, Vector2.down * 66f);
                    if (Vector2.Distance(row.anchoredPosition, before + Vector2.up * ReserveSlotPitch) > .01f)
                        throw new Exception("Smoke: tapping the artwork below the pieces did not lift the reserve row");
                    button.onClick.Invoke();
                    if (Vector2.Distance(row.anchoredPosition, before) > .01f)
                        throw new Exception("Smoke: tapping the pieces did not lower the reserve row");
                }
            }
            if (JsonUtility.ToJson(Game.State) != state || Recording.frames.Count != frames)
                throw new Exception("Smoke: inspecting reserve rows changed the match");
            Debug.Log("WHITE_CASTLE_RESERVE_ROWS_OK: both seat orientations, all three rows, tap, drag, refresh and collapse.");

            void TapArtwork(RectTransform artwork, Vector2 point)
            {
                Canvas.ForceUpdateCanvases();
                var position = RectTransformUtility.WorldToScreenPoint(UiEventCamera, artwork.TransformPoint(point));
                var pointer = TestFinger(104, position);
                var hits = new System.Collections.Generic.List<RaycastResult>();
                EventSystem.current.RaycastAll(pointer, hits);
                if (hits.Count == 0 || ExecuteEvents.GetEventHandler<IPointerClickHandler>(hits[0].gameObject) != artwork.gameObject)
                    throw new Exception("Smoke: the reserve artwork does not receive the tap");
                ExecuteEvents.Execute(artwork.gameObject, pointer, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.Execute(artwork.gameObject, pointer, ExecuteEvents.pointerUpHandler);
                ExecuteEvents.Execute(artwork.gameObject, pointer, ExecuteEvents.pointerClickHandler);
            }
        }
    }
}

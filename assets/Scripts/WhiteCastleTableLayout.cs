using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        const float MainBoardScale = 1.5449634f;
        const float PlayerBoardScale = .3202288f;
        const float RegionGap = 32.0229f;
        const float PlayerArtHeight = 1145f;
        static readonly Vector2 MainBoardSize = new Vector2(1140f, 1140f * 1150f / 2250f);
        static readonly Vector2 PlayerBoardSize = new Vector2(1850f, 1345f);
        static readonly Vector2 PlayerArtCenter = new Vector2(0, -66.6667f);
        static readonly Vector2 PlayerControlsCenter = new Vector2(0, 585f);
        static readonly Vector2 BoardCardSize = new Vector2(76f, 117.4545f);
        static readonly Vector2 LandscapeBoardCardSize = new Vector2(BoardCardSize.y, BoardCardSize.x);
        static readonly Vector2 PlayerCardSize = new Vector2(366.6667f, 566.6667f);

        static void PlacePlayerBoard(RectTransform seat, int player, int players)
        {
            int topCount = players / 2;
            bool top = player > 0 && player <= topCount;
            int count = top ? topCount : players - topCount;
            int column = top ? player - 1 : player == 0 ? 0 : player - topCount;
            float x = (column - (count - 1) * .5f) * (PlayerBoardSize.x * PlayerBoardScale + RegionGap);
            float y = (MainBoardSize.y * MainBoardScale + PlayerBoardSize.y * PlayerBoardScale) / 2 + RegionGap;
            seat.anchoredPosition = new Vector2(x, top ? y : -y);
            seat.localScale = Vector3.one * PlayerBoardScale;
            seat.localRotation = Quaternion.Euler(0, 0, top ? 180 : 0);
        }

        void ResetTableLayout()
        {
            foreach (var gesture in gestures) gesture.ResetLayout();
        }

        static Vector2 PlayerPoint(float x, float y)
        {
            return new Vector2(x - 875f, PlayerArtHeight / 2 - y) + PlayerArtCenter;
        }

        static Vector2 FitArtwork(Vector2 bounds, Vector2 original)
        {
            return original * Mathf.Min(bounds.x / original.x, bounds.y / original.y);
        }

        void ValidateTableGeometry()
        {
            var scaler = root.GetComponent<CanvasScaler>();
            if (scaler.referenceResolution != new Vector2(3840, 2160))
                throw new Exception("Table layout requires a native 4K canvas");
            if (gestures.Any(gesture => !gesture.IsPlacementValid()))
                throw new Exception("Table regions overlap or escape the canvas");
            foreach (var gesture in gestures)
            {
                var scale = gesture.transform.localScale;
                if (scale.x <= 0 || scale.x != scale.y || scale.x != scale.z)
                    throw new Exception("Region aspect ratio changed during resizing");
            }

            var corners = new Vector3[4];
            foreach (var card in cardRects)
            {
                bool onMainBoard = card.Key < 5;
                var region = onMainBoard ? board : seats[card.Key - 10];
                float expectedWidth = (onMainBoard ? BoardCardSize.x : PlayerCardSize.x) * region.localScale.x;
                card.Value.GetWorldCorners(corners);
                float width = Vector3.Distance(root.InverseTransformPoint(corners[0]), root.InverseTransformPoint(corners[3]));
                if (Math.Abs(width - expectedWidth) > .1f)
                    throw new Exception("Card width does not match its region scale");
            }
        }
    }
}

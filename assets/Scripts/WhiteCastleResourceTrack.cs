using System;
using UnityEngine;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        // Measured in the 1750 × 1145 player artwork. Each opening is about 104 px point to point.
        static readonly float[] ResourceTrackCenters = { 129f, 282f, 436f };
        static readonly Color[] ResourceMarkerColors =
        {
            new Color(.91f, .72f, .26f),
            new Color(.42f, .51f, .56f),
            new Color(.93f, .91f, .78f)
        };
        const float ResourceMarkerSide = 72f;
        const float ResourceSlotDiagonal = 104f;

        Vector2 ResourceSlotPoint(int resource, int value)
        {
            return PlayerPoint(ResourceTrackCenters[resource], 933.5f - 80.7f * value);
        }

        void RenderResourceTrack(RectTransform seat, Player player)
        {
            for (int resource = 0; resource < ResourceTrackCenters.Length; resource++)
            {
                var marker = Rect(seat, "ResourceCube_" + resource,
                    ResourceSlotPoint(resource, player.Get((Resource)resource)), Vector2.one * ResourceMarkerSide);
                marker.localRotation = Quaternion.Euler(0f, 0f, 45f);
                var graphic = marker.gameObject.AddComponent<TabletopResourceMarkerGraphic>();
                graphic.color = ResourceMarkerColors[resource];
                graphic.raycastTarget = false;
            }
        }

        void ValidateResourceTrack(int playerIndex)
        {
            var seat = seats[playerIndex];
            var player = Game.State.players[playerIndex];
            var corners = new Vector3[4];
            for (int resource = 0; resource < ResourceTrackCenters.Length; resource++)
            {
                var marker = (RectTransform)seat.Find("ResourceCube_" + resource);
                var center = ResourceSlotPoint(resource, player.Get((Resource)resource));
                if (marker == null || Vector2.Distance(marker.anchoredPosition, center) > .01f ||
                    Mathf.Abs(Mathf.DeltaAngle(marker.localEulerAngles.z, 45f)) > .01f ||
                    marker.GetComponent<TabletopResourceMarkerGraphic>() == null)
                    throw new Exception("Smoke: resource marker did not follow its track slot");
                marker.GetWorldCorners(corners);
                foreach (var corner in corners)
                {
                    Vector2 offset = (Vector2)seat.InverseTransformPoint(corner) - center;
                    float distanceToCenter = Mathf.Abs(offset.x) + Mathf.Abs(offset.y);
                    if (distanceToCenter < ResourceSlotDiagonal * .46f || distanceToCenter > ResourceSlotDiagonal * .5f)
                        throw new Exception("Smoke: resource marker does not fit the diamond opening");
                }
            }
        }
    }
}

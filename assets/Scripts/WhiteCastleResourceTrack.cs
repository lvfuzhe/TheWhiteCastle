using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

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

        void AnimateResourceGains(IReadOnlyList<(int player, Resource resource, int amount)> gains)
        {
            foreach (var group in gains.GroupBy(gain => (gain.player, gain.resource)))
            {
                var (player, resource) = group.Key;
                var seat = seats[player];
                int amount = group.Sum(gain => gain.amount);
                int total = Game.State.players[player].Get(resource);
                int beforeGain = total - amount;
                if (resource <= Resource.Pearl)
                {
                    var marker = (RectTransform)seat.Find("ResourceCube_" + (int)resource);
                    motion.SlideTo(marker, ResourceSlotPoint((int)resource, beforeGain), marker.anchoredPosition);
                    continue;
                }

                bool seals = resource == Resource.Seal;
                var stock = (RectTransform)seat.Find(seals ? "SealStock" : resource == Resource.Coin ? "CoinCounter" : "PointCounter");
                var counter = seals ? null : stock.GetComponentInChildren<TMP_Text>();
                int displayed = beforeGain;
                if (counter != null) counter.text = displayed.ToString();
                var sprite = Sprite("Bga/components/base/icons/" + ResourceIcon(resource));
                var source = Rect(board, "ResourceFlightSource", BoardPoint(385 + 35 * ((int)resource - (int)Resource.Coin), 757), BoardSizeMm(12, 12));
                float stagger = Mathf.Min(.08f, .44f / Mathf.Max(1, amount - 1));
                for (int unit = 0; unit < amount; unit++)
                {
                    var destination = seals ? (RectTransform)stock.Find("Seal_" + (beforeGain + unit)) : stock;
                    var seal = seals ? destination.GetComponent<Image>() : null;
                    if (seal != null) seal.enabled = false;
                    motion.Fly(sprite, source, destination, destination.sizeDelta, delay: unit * stagger, landed: () =>
                    {
                        if (seal != null) seal.enabled = true;
                        if (counter != null) counter.text = (++displayed).ToString();
                    });
                }
                Destroy(source.gameObject);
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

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

        Image RenderSeal(RectTransform stock, int index)
        {
            return Image(stock, "Seal_" + index, "Bga/components/base/icons/seal",
                new Vector2(-360 + index * 180, 0), new Vector2(170, 170));
        }

        void AnimateResourceChanges(IReadOnlyList<(int player, Resource resource, int amount)> changes)
        {
            foreach (var group in changes.GroupBy(change => (change.player, change.resource)))
            {
                var (player, resource) = group.Key;
                var seat = seats[player];
                int total = Game.State.players[player].Get(resource);
                int start = total - group.Sum(change => change.amount);
                var steps = new List<int>();
                foreach (var change in group)
                {
                    int last = steps.Count - 1;
                    if (last >= 0 && Math.Sign(steps[last]) == Math.Sign(change.amount)) steps[last] += change.amount;
                    else steps.Add(change.amount);
                }

                if (resource <= Resource.Pearl) AnimateTrackedResource(seat, resource, start, steps);
                else AnimateResourceTokens(seat, resource, start, total, steps);
            }
        }

        RectTransform CreateResourceBank(Resource resource)
        {
            return Rect(board, "ResourceBank", BoardPoint(385 + 35 * ((int)resource - (int)Resource.Coin), 757), new Vector2(20.7273f, 20.7273f));
        }

        static float ResourceFlightStagger(int count) => Mathf.Min(.08f, .44f / Mathf.Max(1, count - 1));

        void AnimateTrackedResource(RectTransform seat, Resource resource, int value, List<int> steps)
        {
            int track = (int)resource;
            var marker = (RectTransform)seat.Find("ResourceCube_" + track);
            var bank = CreateResourceBank(resource);
            var sprite = Sprite("Bga/components/base/icons/" + ResourceIcon(resource));
            float delay = 0f;
            for (int step = 0; step < steps.Count; step++)
            {
                int next = value + steps[step];
                var from = ResourceSlotPoint(track, value);
                var to = ResourceSlotPoint(track, next);
                motion.SlideTo(marker, from, to, delay: delay);

                // Keep the flight endpoint fixed while the marker moves between slots.
                bool arriving = steps[step] > 0;
                var slot = Rect(seat, "ResourceFlightSlot", arriving ? to : from, Vector2.one * ResourceSlotDiagonal);
                var source = arriving ? bank : slot;
                var destination = arriving ? slot : bank;
                int amount = Math.Abs(steps[step]);
                float stagger = ResourceFlightStagger(amount);
                bool lastStep = step == steps.Count - 1;
                for (int unit = 0; unit < amount; unit++)
                {
                    bool lastUnit = unit == amount - 1;
                    motion.Fly(sprite, source, destination, destination.sizeDelta, delay: delay + unit * stagger, landed: () =>
                    {
                        if (!lastUnit) return;
                        Destroy(slot.gameObject);
                        if (lastStep) Destroy(bank.gameObject);
                    });
                }
                value = next;
                delay += TabletopMotion.FlightDuration + (amount - 1) * stagger;
            }
        }

        void AnimateResourceTokens(RectTransform seat, Resource resource, int start, int total, List<int> steps)
        {
            bool isSeal = resource == Resource.Seal;
            var stock = (RectTransform)seat.Find(isSeal ? "SealStock" : resource == Resource.Coin ? "CoinCounter" : "PointCounter");
            var counter = isSeal ? null : stock.GetComponentInChildren<TMP_Text>();
            var seals = new List<Image>();
            if (isSeal)
            {
                int peak = start;
                int value = start;
                foreach (int step in steps)
                {
                    value += step;
                    peak = Math.Max(peak, value);
                }
                for (int slot = 0; slot < peak; slot++)
                {
                    var seal = slot < total ? stock.GetChild(slot).GetComponent<Image>() : RenderSeal(stock, slot);
                    seal.enabled = slot < start;
                    seals.Add(seal);
                }
            }

            int displayed = start;
            if (counter != null) counter.text = displayed.ToString();
            var sprite = Sprite("Bga/components/base/icons/" + ResourceIcon(resource));
            var bank = CreateResourceBank(resource);
            float delay = 0f;
            int balance = start;
            for (int step = 0; step < steps.Count; step++)
            {
                bool arriving = steps[step] > 0;
                int amount = Math.Abs(steps[step]);
                float stagger = ResourceFlightStagger(amount);
                for (int unit = 0; unit < amount; unit++)
                {
                    var seal = isSeal ? seals[arriving ? balance + unit : balance - unit - 1] : null;
                    var slot = seal == null ? stock : seal.rectTransform;
                    var source = arriving ? bank : slot;
                    var destination = arriving ? slot : bank;
                    bool last = step == steps.Count - 1 && unit == amount - 1;
                    motion.Fly(sprite, source, destination, destination.sizeDelta, delay: delay + unit * stagger, departed: () =>
                    {
                        if (arriving) return;
                        if (seal != null) seal.enabled = false;
                        if (counter != null) counter.text = (--displayed).ToString();
                    }, landed: () =>
                    {
                        if (arriving)
                        {
                            if (seal != null) seal.enabled = true;
                            if (counter != null) counter.text = (++displayed).ToString();
                        }
                        if (last)
                        {
                            Destroy(bank.gameObject);
                            for (int extra = total; extra < seals.Count; extra++)
                            {
                                seals[extra].gameObject.SetActive(false);
                                seals[extra].transform.SetParent(null);
                                Destroy(seals[extra].gameObject);
                            }
                        }
                    });
                }
                balance += steps[step];
                delay += TabletopMotion.FlightDuration + (amount - 1) * stagger;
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

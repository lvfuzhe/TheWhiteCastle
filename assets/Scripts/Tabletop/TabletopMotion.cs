using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// Transient UGUI copies animate between real table objects, including rotated seats.
public sealed class TabletopMotion : MonoBehaviour
{
    internal const float PlaybackSpeed = 0.5f;
    internal const float FlightDuration = 0.48f;

    private sealed class Flight
    {
        public Image image;
        public RectTransform target;
        public Vector2 start, startSize, endSize, offset;
        public float startAngle, delay, duration, elapsed;
        public bool flip;
        public bool slide;
        public Sprite face, back;
        public Action departed, landed, landingSound;
        public bool hasDeparted;
        public Action<float> move;
    }

    private readonly List<Flight> flights = new List<Flight>();
    private RectTransform layer;
    private Material material;
    private Action finished;
    public event Action Settled;
    public bool IsBusy { get { return flights.Count > 0 || finished != null; } }
    public int FlightCount { get { return flights.Count; } }

    public void Configure(Material uiMaterial) { layer = (RectTransform)transform; material = uiMaterial; }

    public void Fly(Sprite sprite, RectTransform source, RectTransform target, Vector2 size,
        float delay = 0f, float duration = FlightDuration, Vector2 offset = default(Vector2), bool flip = false, Action landed = null, Sprite back = null, Action departed = null,bool slide=false, bool pieceDepth=false,
        Action landingSound = null)
    {
        bool isCard = TabletopCardImage.IsCardAsset(sprite.name);
        var go = new GameObject("FlyingPiece", typeof(RectTransform), isCard ? typeof(TabletopCardImage) : typeof(Image));
        go.transform.SetParent(transform, false);
        var image = go.GetComponent<Image>();
        if (isCard) image.material = material;
        image.sprite = sprite; image.raycastTarget = false; image.preserveAspect = true;
        var destinationDepth = target.GetComponent<TabletopPieceDepth>();
        if (pieceDepth || destinationDepth != null)
            go.AddComponent<TabletopPieceDepth>().IsDie = destinationDepth != null && destinationDepth.IsDie;
        var rect = image.rectTransform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        var worldCorners = new Vector3[4];
        source.GetWorldCorners(worldCorners);
        var a = layer.InverseTransformPoint(worldCorners[0]);
        var b = layer.InverseTransformPoint(worldCorners[3]);
        var c = layer.InverseTransformPoint(worldCorners[1]);
        var start = (Vector2)layer.InverseTransformPoint(source.TransformPoint(source.rect.center));
        var flight = new Flight { image = image, target = target, start = start,
            startSize = new Vector2(Vector3.Distance(a, b), Vector3.Distance(a, c)),
            endSize = size, startAngle = Mathf.Atan2(b.y - a.y, b.x - a.x) * Mathf.Rad2Deg,
            delay = delay, duration = duration, offset = offset, flip = flip, slide=slide, departed = departed, landed = landed, landingSound = landingSound, face = sprite, back = back };
        flights.Add(flight);
        if (delay <= 0f) Depart(flight);
        Render(flight, 0f);
    }

    public void SlideTo(RectTransform marker, Vector2 start, Vector2 destination, float delay = 0f, Vector2? fromSize = null)
    {
        var destinationSize = marker.sizeDelta;
        void Move(float progress)
        {
            if (marker == null) return;
            marker.anchoredPosition = Vector2.Lerp(start, destination, progress);
            if (fromSize.HasValue) marker.sizeDelta = Vector2.Lerp(fromSize.Value, destinationSize, progress);
        }
        flights.Add(new Flight { delay = delay, duration = FlightDuration, move = Move, landed = () => Move(1f) });
        if (delay <= 0f) Move(0f);
    }

    public void RollDie(Image die, IReadOnlyList<Sprite> faces, int initialFace, Sprite result, float delay, Action landed, Action rollSound = null)
    {
        var rect = die.rectTransform;
        var rest = rect.anchoredPosition;
        const float duration = .45f;
        void Roll(float progress)
        {
            if (die == null) return;
            rollSound?.Invoke();
            rollSound = null;
            float bounce = Mathf.Abs(Mathf.Sin(progress * Mathf.PI * 2f)) * (1f - progress);
            rect.anchoredPosition = rest + Vector2.up * (rect.rect.height * .45f * bounce);
            rect.localRotation = Quaternion.Euler(0f, 0f, 360f * progress);
            int step = Mathf.FloorToInt(progress * faces.Count);
            die.sprite = progress >= .85f ? result : faces[(initialFace + step) % faces.Count];
        }
        flights.Add(new Flight { delay = delay, duration = duration, move = Roll, landed = landed });
    }

    public void WhenFinished(Action callback) { finished = callback; }

    private void Update()
    {
        Advance(Time.unscaledDeltaTime * PlaybackSpeed);
    }

    private static void Depart(Flight flight)
    {
        if (flight.hasDeparted) return;
        flight.hasDeparted = true;
        flight.departed?.Invoke();
    }

    private void Advance(float deltaTime)
    {
        if (!IsBusy) return;
        for (var i = 0; i < flights.Count;)
        {
            var flight = flights[i];
            flight.elapsed += deltaTime;
            if (flight.elapsed >= flight.delay) Depart(flight);
            var progress = Mathf.Clamp01((flight.elapsed - flight.delay) / flight.duration);
            Render(flight, progress);
            if (progress < 1f) { i++; continue; }
            flights.RemoveAt(i);
            if (flight.image != null)
            {
                flight.image.gameObject.SetActive(false);
                Destroy(flight.image.gameObject);
            }
            flight.landed?.Invoke();
            // Fast-forward and discarded flights must stay silent.
            flight.landingSound?.Invoke();
        }
        FinishIfReady();
    }

    private void Render(Flight flight, float progress)
    {
        var smooth = progress * progress * (3f - 2f * progress);
        if (flight.move != null)
        {
            if (flight.hasDeparted) flight.move(smooth);
            return;
        }
        if (flight.target == null || flight.image == null) return;
        var target = flight.target;
        var end = (Vector2)layer.InverseTransformPoint(target.TransformPoint(target.rect.center + flight.offset));
        var right = layer.InverseTransformVector(target.TransformVector(Vector3.right));
        var up = layer.InverseTransformVector(target.TransformVector(Vector3.up));
        var angle = Mathf.Atan2(right.y, right.x) * Mathf.Rad2Deg;
        var size = new Vector2(right.magnitude * flight.endSize.x, up.magnitude * flight.endSize.y);
        var rect = flight.image.rectTransform;
        flight.image.sprite = flight.flip && progress < 0.5f && flight.back != null ? flight.back : flight.face;
        rect.anchoredPosition = Vector2.Lerp(flight.start, end, smooth) + Vector2.up * (flight.slide?0:Mathf.Sin(progress * Mathf.PI) * 32f);
        rect.sizeDelta = Vector2.Lerp(flight.startSize, size, smooth) * (flight.slide?1f:1f + Mathf.Sin(progress * Mathf.PI) * 0.09f);
        rect.localRotation = Quaternion.Euler(0f, 0f, Mathf.LerpAngle(flight.startAngle, angle, smooth));
        rect.localScale = new Vector3(flight.flip ? Mathf.Max(0.05f, Mathf.Abs(Mathf.Cos(progress * Mathf.PI))) : 1f, 1f, 1f);
        // Delayed pieces wait at their real source without intercepting input.
        flight.image.enabled = flight.elapsed >= flight.delay;
    }

    private void FinishIfReady()
    {
        if (flights.Count > 0) return;
        var callback = finished;
        finished = null;
        callback?.Invoke();
        if (!IsBusy) Settled?.Invoke();
    }

    public void CompleteImmediately()
    {
        // The rule action has already committed. Finish its view and turn before
        // undo, settings, focus loss or teardown can replace the visible state.
        for (var pass = 0; pass < 4 && IsBusy; pass++)
        {
            var pending = flights.ToArray();
            flights.Clear();
            foreach (var flight in pending)
            {
                Depart(flight);
                if (flight.image != null)
                {
                    flight.image.gameObject.SetActive(false);
                    Destroy(flight.image.gameObject);
                }
                flight.landed?.Invoke();
            }
            FinishIfReady();
        }
    }

    // Discard a preview animation without firing departure or landing callbacks.
    // Used when a card selection is cancelled or replaced before the real action.
    public void DiscardImmediately()
    {
        foreach (var flight in flights)
        {
            if (flight.image == null) continue;
            flight.image.gameObject.SetActive(false);
            Destroy(flight.image.gameObject);
        }
        flights.Clear();
        finished = null;
    }

    private void OnApplicationFocus(bool focused) { if (!focused) CompleteImmediately(); }
    private void OnApplicationPause(bool paused) { if (paused) CompleteImmediately(); }
    private void OnDisable() { CompleteImmediately(); }
}

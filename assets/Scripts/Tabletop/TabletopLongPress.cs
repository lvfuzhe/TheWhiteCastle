using System;
using UnityEngine;
using UnityEngine.EventSystems;

public sealed class TabletopLongPress : MonoBehaviour, IPointerDownHandler, IPointerUpHandler,
    IPointerExitHandler, IBeginDragHandler
{
    private const float HoldSeconds = 0.55f;
    private const float MovementTolerance = 12f; // Canvas units, independent of board zoom.
    private Action action;
    private Action release;
    private PointerEventData pointer;
    private bool triggered;
    private Vector2 pressedPosition;
    private float pressedAt;
    private float movementLimit;
    public bool IsAvailable { get; set; }

    public void Configure(Action onHold, Action onRelease = null) { action = onHold; release = onRelease; }

    public void OnPointerDown(PointerEventData data)
    {
        if (pointer != null) { Cancel(); return; }
        if (!IsAvailable || data.button != PointerEventData.InputButton.Left) return;
        pointer = data;
        pressedPosition = data.position;
        pressedAt = Time.unscaledTime;
        var canvas = GetComponentInParent<Canvas>();
        movementLimit = MovementTolerance * (canvas == null ? 1f : canvas.scaleFactor);
    }

    internal bool Tracks(PointerEventData data) =>
        pointer == data && IsAvailable && (triggered || data.eligibleForClick);

    internal bool WithinTolerance(Vector2 position) =>
        (position - pressedPosition).sqrMagnitude <= movementLimit * movementLimit;

    // Evaluate after the event system has processed movement, release and multi-touch.
    private void LateUpdate() { Advance(Time.unscaledTime - pressedAt); }

    private void Advance(float elapsed)
    {
        if (pointer == null) return;
        if (!Tracks(pointer) || !pointer.useDragThreshold || pointer.dragging || !WithinTolerance(pointer.position))
        {
            Cancel();
            return;
        }
        if (triggered || elapsed < HoldSeconds) return;
        pointer.eligibleForClick = false;
        triggered = true;
        action?.Invoke();
    }

    private void Cancel()
    {
        pointer = null;
        if (!triggered) return;
        triggered = false;
        release?.Invoke();
    }

    public void OnPointerUp(PointerEventData data) { if (pointer == data) Cancel(); }
    public void OnPointerExit(PointerEventData data) { OnPointerUp(data); }
    public void OnBeginDrag(PointerEventData data) { OnPointerUp(data); }
    private void OnDisable() { Cancel(); }
    private void OnApplicationFocus(bool focused) { if (!focused) Cancel(); }
    private void OnApplicationPause(bool paused) { if (paused) Cancel(); }
}

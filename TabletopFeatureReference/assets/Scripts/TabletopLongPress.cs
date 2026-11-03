using System;
using UnityEngine;
using UnityEngine.EventSystems;

// Shares its pointer with the board relay: dragging or a second finger cancels the hold.
public sealed class TabletopLongPress : MonoBehaviour, IPointerDownHandler, IPointerUpHandler,
    IPointerExitHandler, IBeginDragHandler
{
    private const float HoldSeconds = 0.55f;
    private Action action;
    private Action release;
    private PointerEventData pointer;
    private int activePointerId = int.MinValue;
    private bool triggered;
    private Vector2 pressedPosition;
    private float pressedAt;
    private float movementLimit;
    public bool IsAvailable { get; set; }

    public void Configure(Action onHold, Action onRelease = null) { action = onHold; release = onRelease; }

    public void OnPointerDown(PointerEventData data)
    {
        if (pointer != null || triggered) { Cancel(); return; }
        if (!IsAvailable || data.button != PointerEventData.InputButton.Left) return;
        pointer = data;
        activePointerId = data.pointerId;
        pressedPosition = data.position;
        pressedAt = Time.unscaledTime;
        var canvas = GetComponentInParent<Canvas>();
        movementLimit = 12f * (canvas == null ? 1f : canvas.scaleFactor);
    }

    private void Update() { Advance(Time.unscaledTime - pressedAt); }

    private void Advance(float elapsed)
    {
        if (pointer == null) return;
        if (!IsAvailable || !pointer.eligibleForClick || pointer.dragging
            || Vector2.Distance(pointer.position, pressedPosition) > movementLimit)
        {
            Cancel();
            return;
        }
        if (elapsed < HoldSeconds) return;
        pointer.eligibleForClick = false;
        activePointerId = pointer.pointerId;
        triggered = true;
        Cancel();
        action?.Invoke();
    }

    private void Cancel() { pointer = null; }
    private void Release()
    {
        if (!triggered) return;
        triggered = false;
        activePointerId = int.MinValue;
        release?.Invoke();
    }
    public void OnPointerUp(PointerEventData data)
    {
        if (pointer != null && pointer.pointerId == data.pointerId) Cancel();
        if (triggered && activePointerId == data.pointerId) Release();
    }
    public void OnPointerExit(PointerEventData data) { OnPointerUp(data); }
    public void OnBeginDrag(PointerEventData data) { Cancel(); Release(); }
    private void OnDisable() { Cancel(); Release(); }
    private void OnApplicationFocus(bool focused) { if (!focused) { Cancel(); Release(); } }
    private void OnApplicationPause(bool paused) { if (paused) { Cancel(); Release(); } }
}

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

// Each board occupies an oriented rectangle in the common table canvas.
public sealed class TabletopBoardGesture : MonoBehaviour, IPointerDownHandler, IPointerUpHandler,
    IBeginDragHandler, IDragHandler, IEndDragHandler, IInitializePotentialDragHandler
{
    private const float Clearance = 6f;
    private const float MinimumScale = 0.5f;
    private readonly List<PointerEventData> pointers = new List<PointerEventData>();
    private readonly List<RectTransform> blockers = new List<RectTransform>();
    private readonly Vector3[] corners = new Vector3[4];
    private readonly Vector3[] otherCorners = new Vector3[4];
    private RectTransform board, parentRect;
    private Vector2 defaultPosition, lastDragPosition, lastPinchVector;
    private Quaternion defaultRotation;
    private Vector3 defaultScale;
    private bool pinching;
    private bool inputSuspended;
    private TabletopBoardGesture relay;
    private TabletopBoardGesture Receiver => relay != null ? relay : this;

    public void Configure()
    {
        board = (RectTransform)transform;
        parentRect = board.parent as RectTransform;
        defaultPosition = board.anchoredPosition;
        defaultRotation = board.localRotation;
        defaultScale = board.localScale;
    }

    public void SetBlockers(IEnumerable<RectTransform> regions)
    {
        blockers.Clear();
        foreach (var region in regions)
            if (region != null && region != board && !blockers.Contains(region)) blockers.Add(region);
    }

    public void SetInputSuspended(bool suspended)
    {
        inputSuspended = suspended;
        if (suspended) CancelPointers();
    }

    public void ConfigureRelay(TabletopBoardGesture receiver)
    {
        relay = receiver;
    }

    public void ResetLayout()
    {
        if (board == null) return;
        board.anchoredPosition = defaultPosition;
        board.localRotation = defaultRotation;
        board.localScale = defaultScale;
        CancelPointers();
    }

    public void OnInitializePotentialDrag(PointerEventData e) { e.useDragThreshold = true; }
    public void OnPointerDown(PointerEventData e) { Receiver.BeginPointer(e); }
    public void OnPointerUp(PointerEventData e) { Receiver.EndPointer(e); }
    public void OnBeginDrag(PointerEventData e)
    {
        // Buttons and their drag relay share the same object, so UGUI does not
        // cancel this click automatically when pointerPress == pointerDrag.
        e.eligibleForClick = false;
    }
    public void OnDrag(PointerEventData e) { Receiver.Drag(e); }
    public void OnEndDrag(PointerEventData e) { Receiver.EndPointer(e); }

    private void BeginPointer(PointerEventData e)
    {
        if (inputSuspended) { e.eligibleForClick = false; return; }
        if (e.button != PointerEventData.InputButton.Left || pointers.Contains(e)) return;
        pointers.Add(e);
        if (pointers.Count == 1)
        {
            lastDragPosition = e.position;
            return;
        }
        foreach (var pointer in pointers) pointer.eligibleForClick = false;
        pinching = true;
        if (pointers.Count == 2) lastPinchVector = GetPinchVector();
    }

    private void Drag(PointerEventData e)
    {
        if (inputSuspended || pinching || pointers.Count != 1 || pointers[0] != e) return;
        var previous = lastDragPosition;
        lastDragPosition = e.position;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, e.position, e.pressEventCamera, out var currentLocal)
            || !RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, previous, e.pressEventCamera, out var previousLocal))
            return;
        var delta = currentLocal - previousLocal;
        var steps = Mathf.Clamp(Mathf.CeilToInt(delta.magnitude / 8f), 1, 512);
        for (var i = 0; i < steps; i++)
        {
            var oldPosition = board.anchoredPosition;
            board.anchoredPosition += delta / steps;
            ClampToParent();
            if (IsPlacementValid()) continue;
            board.anchoredPosition = oldPosition;
            break;
        }
    }

    private void LateUpdate()
    {
        if (pointers.Count < 2) return;
        // Sample both positions after the EventSystem has processed the whole touch frame.
        var previous = lastPinchVector;
        var current = GetPinchVector();
        lastPinchVector = current;
        if (current == previous || current.sqrMagnitude < 64f || previous.sqrMagnitude < 64f) return;

        float scale = board.localScale.x / defaultScale.x;
        float requested = Mathf.Max(MinimumScale, scale * (current.magnitude / previous.magnitude));
        // Give a simultaneous inward pinch room to turn, then limit any outward pinch
        // against the geometry at the new orientation.
        if (requested < scale) board.localScale = defaultScale * requested;
        Rotate(Vector2.SignedAngle(previous, current));
        if (requested > scale) Grow(scale, requested);
    }

    private void Rotate(float angle)
    {
        if (Mathf.Abs(angle) < 0.001f) return;
        int steps = Mathf.CeilToInt(Mathf.Abs(angle) / 2f);
        for (int i = 0; i < steps; i++)
        {
            var rotation = board.localRotation;
            board.Rotate(0f, 0f, angle / steps, Space.Self);
            if (IsPlacementValid()) continue;
            board.localRotation = rotation;
            break;
        }
    }

    private void Grow(float current, float requested)
    {
        board.localScale = defaultScale * requested;
        if (IsPlacementValid()) return;

        // Increasing size at a fixed centre and orientation only adds occupied area.
        float low = current, high = requested;
        for (int i = 0; i < 16; i++)
        {
            float middle = (low + high) * .5f;
            board.localScale = defaultScale * middle;
            if (IsPlacementValid()) low = middle;
            else high = middle;
        }
        board.localScale = defaultScale * low;
    }

    private void EndPointer(PointerEventData e)
    {
        int index = pointers.IndexOf(e);
        if (index < 0) return;
        pointers.RemoveAt(index);
        if (pointers.Count == 0) pinching = false;
        if (index < 2 && pointers.Count >= 2) lastPinchVector = GetPinchVector();
    }

    private Vector2 GetPinchVector()
    {
        var first = pointers[0];
        var second = pointers[1];
        return RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, first.position, first.pressEventCamera, out var a)
            && RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, second.position, second.pressEventCamera, out var b)
            ? b - a : Vector2.zero;
    }
    public bool IsPlacementValid()
    {
        if (board == null || !board.gameObject.activeInHierarchy) return true;
        GetLocalCorners(board, corners);
        var bounds = parentRect.rect;
        foreach (var p in corners)
            if (p.x < bounds.xMin - 0.1f || p.x > bounds.xMax + 0.1f || p.y < bounds.yMin - 0.1f || p.y > bounds.yMax + 0.1f) return false;
        foreach (var blocker in blockers)
        {
            if (blocker == null || !blocker.gameObject.activeInHierarchy) continue;
            GetLocalCorners(blocker, otherCorners);
            if (OverlapOnAxes(corners, otherCorners) && OverlapOnAxes(otherCorners, corners)) return false;
        }
        return true;
    }
    private void GetLocalCorners(RectTransform rect, Vector3[] result)
    {
        rect.GetWorldCorners(result);
        for (var i = 0; i < 4; i++) result[i] = parentRect.InverseTransformPoint(result[i]);
    }
    private static bool OverlapOnAxes(Vector3[] a, Vector3[] b)
    {
        for (var edge = 0; edge < 2; edge++)
        {
            Vector2 direction = a[edge + 1] - a[edge];
            var axis = new Vector2(-direction.y, direction.x).normalized;
            var minA = float.PositiveInfinity; var maxA = float.NegativeInfinity;
            var minB = float.PositiveInfinity; var maxB = float.NegativeInfinity;
            for (var i = 0; i < 4; i++)
            {
                var pa = Vector2.Dot(a[i], axis); var pb = Vector2.Dot(b[i], axis);
                minA = Mathf.Min(minA, pa); maxA = Mathf.Max(maxA, pa);
                minB = Mathf.Min(minB, pb); maxB = Mathf.Max(maxB, pb);
            }
            if (maxA + Clearance <= minB || maxB + Clearance <= minA) return false;
        }
        return true;
    }
    private void ClampToParent()
    {
        GetLocalCorners(board, corners);
        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        foreach (Vector2 point in corners) { min = Vector2.Min(min, point); max = Vector2.Max(max, point); }
        var bounds = parentRect.rect;
        var correction = Vector2.zero;
        if (min.x < bounds.xMin) correction.x = bounds.xMin - min.x;
        else if (max.x > bounds.xMax) correction.x = bounds.xMax - max.x;
        if (min.y < bounds.yMin) correction.y = bounds.yMin - min.y;
        else if (max.y > bounds.yMax) correction.y = bounds.yMax - max.y;
        board.anchoredPosition += correction;
    }
    private void CancelPointers()
    {
        var receiver = Receiver;
        foreach (var pointer in receiver.pointers) pointer.eligibleForClick = false;
        receiver.pointers.Clear();
        receiver.pinching = false;
    }
    private void OnDisable() { CancelPointers(); }
    private void OnApplicationFocus(bool focused) { if (!focused) CancelPointers(); }
    private void OnApplicationPause(bool paused) { if (paused) CancelPointers(); }
}

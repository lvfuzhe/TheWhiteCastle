using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

// Each board occupies an oriented rectangle in the common table canvas.
public sealed class TabletopBoardGesture : MonoBehaviour, IPointerDownHandler, IPointerUpHandler,
    IBeginDragHandler, IDragHandler, IEndDragHandler, IInitializePotentialDragHandler
{
    private const float ContactBackoff = 0.002f;
    private const float Clearance = 6f;
    private const float MinimumScale = 0.15f;
    private readonly List<PointerEventData> pointers = new List<PointerEventData>();
    private readonly List<RectTransform> blockers = new List<RectTransform>();
    private readonly Vector3[] corners = new Vector3[4];
    private readonly Vector3[] startCorners = new Vector3[4];
    private readonly List<Vector3[]> blockerCorners = new List<Vector3[]>();
    private readonly List<float> blockerClearances = new List<float>();
    private int activeBlockers;
    private Vector2 placementPivot;
    private Rect placementBounds;
    private RectTransform board, parentRect;
    private Vector2 defaultPosition, lastMousePosition, lastMidpoint, lastPinchVector;
    private Quaternion defaultRotation;
    private Vector3 defaultScale;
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
        while (blockerCorners.Count < blockers.Count)
        {
            blockerCorners.Add(new Vector3[4]);
            blockerClearances.Add(Clearance);
        }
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

    public void OnInitializePotentialDrag(PointerEventData e) { e.useDragThreshold = Receiver.pointers.Count < 2; }
    public void OnPointerDown(PointerEventData e) { Receiver.BeginPointer(e); }
    public void OnPointerUp(PointerEventData e)
    {
        // A fast swipe can arrive as down + up without a UGUI drag frame.
        if (e.eligibleForClick && e.pointerPress != null && Receiver.pointers.Contains(e))
        {
            var threshold = EventSystem.current.pixelDragThreshold;
            if (TryGetComponent<TabletopLongPress>(out var hold) && hold.IsAvailable
                ? !hold.WithinTolerance(e.position)
                : (e.position - e.pressPosition).sqrMagnitude > threshold * threshold)
                e.eligibleForClick = false;
        }
        Receiver.EndPointer(e);
    }
    public void OnBeginDrag(PointerEventData e)
    {
        // A swipe on a button cancels the tap even when it cannot move the board.
        e.eligibleForClick = false;
    }
    public void OnDrag(PointerEventData e)
    {
        if (e.pointerId < 0) Receiver.DragMouse(e);
    }
    public void OnEndDrag(PointerEventData e) { Receiver.EndPointer(e); }

    private void BeginPointer(PointerEventData e)
    {
        if (inputSuspended) { e.eligibleForClick = false; return; }
        if (e.button != PointerEventData.InputButton.Left || pointers.Contains(e)) return;
        // Never pair a mouse with a touch, or let a third finger replace the active pair.
        if (pointers.Count != 0 && pointers[0].pointerId < 0 && e.pointerId >= 0) CancelPointers();
        if (pointers.Count >= 2 || (pointers.Count == 1 &&
            (e.pointerId < 0 || e.pointerId == pointers[0].pointerId)))
        {
            e.eligibleForClick = false;
            e.useDragThreshold = false;
            return;
        }
        pointers.Add(e);
        if (e.pointerId < 0) lastMousePosition = e.position;
        if (pointers.Count != 2) return;
        foreach (var pointer in pointers)
        {
            pointer.eligibleForClick = false;
            pointer.useDragThreshold = false;
        }
        ReadPair(out lastMidpoint, out lastPinchVector);
    }

    private void DragMouse(PointerEventData e)
    {
        if (inputSuspended || pointers.Count != 1 || pointers[0] != e) return;
        var previous = lastMousePosition;
        lastMousePosition = e.position;
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, e.position, e.pressEventCamera, out var currentLocal)
            && RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, previous, e.pressEventCamera, out var previousLocal))
            MoveBoard(currentLocal - previousLocal);
    }

    private void LateUpdate()
    {
        if (pointers.Count != 2) return;
        // Sample once after both UGUI events. Equal motion pans without twisting or zooming.
        var previous = lastPinchVector;
        var center = lastMidpoint;
        ReadPair(out lastMidpoint, out lastPinchVector);
        var current = lastPinchVector;
        if (current.sqrMagnitude < 64f || previous.sqrMagnitude < 64f) return;

        var delta = lastMidpoint - center;
        if (current == previous && delta == Vector2.zero) return;
        var requestedScale = Mathf.Max(defaultScale.x * MinimumScale, board.localScale.x * (current.magnitude / previous.magnitude));
        var angle = Mathf.Atan2(previous.x * current.y - previous.y * current.x, Vector2.Dot(previous, current)) * Mathf.Rad2Deg;
        if (requestedScale < board.localScale.x) TransformBoard(0f, requestedScale);
        MoveBoard(delta);
        TransformBoard(angle, requestedScale);
    }

    private void MoveBoard(Vector2 delta)
    {
        if (delta == Vector2.zero) return;
        PreparePlacement();

        var min = (Vector2)startCorners[0];
        var max = min;
        for (var i = 1; i < startCorners.Length; i++)
        {
            min = Vector2.Min(min, startCorners[i]);
            max = Vector2.Max(max, startCorners[i]);
        }
        var minOffset = Vector2.Min(placementBounds.min - min, Vector2.zero);
        var maxOffset = Vector2.Max(placementBounds.max - max, Vector2.zero);
        var offset = Vector2.zero;
        for (var pass = 0; pass <= activeBlockers; pass++)
        {
            delta.x = Mathf.Clamp(delta.x, minOffset.x - offset.x, maxOffset.x - offset.x);
            delta.y = Mathf.Clamp(delta.y, minOffset.y - offset.y, maxOffset.y - offset.y);
            var distance = delta.magnitude;
            if (distance <= 0.0001f) break;

            // Sweep the whole path so a fast swipe still hits the first blocker.
            var fraction = 1f;
            var contactNormal = Vector2.zero;
            for (var i = 0; i < activeBlockers; i++)
            {
                var obstacle = blockerCorners[i];
                var clearance = blockerClearances[i];
                var enter = float.NegativeInfinity;
                var exit = fraction;
                var normal = Vector2.zero;
                if (!ConstrainSweep(obstacle, startCorners, offset, delta, clearance, ref enter, ref exit, ref normal) ||
                    !ConstrainSweep(obstacle, obstacle, offset, delta, clearance, ref enter, ref exit, ref normal)) continue;
                fraction = Mathf.Max(0f, enter);
                contactNormal = normal;
            }
            if (contactNormal == Vector2.zero)
            {
                offset += delta;
                break;
            }

            var safeFraction = Mathf.Max(0f, fraction - ContactBackoff / distance);
            offset += safeFraction * delta;
            delta *= 1f - safeFraction;
            // Keep the part of the drag that runs along the contact edge.
            delta -= contactNormal * Vector2.Dot(delta, contactNormal);
        }
        board.anchoredPosition += offset;
    }

    private bool ConstrainSweep(Vector3[] obstacle, Vector3[] axesFrom, Vector2 offset, Vector2 delta,
        float clearance, ref float enter, ref float exit, ref Vector2 normal)
    {
        for (var edge = 0; edge < 2; edge++)
        {
            var axis = EdgeNormal(axesFrom, edge);
            Project(startCorners, axis, out var movingMin, out var movingMax);
            Project(obstacle, axis, out var obstacleMin, out var obstacleMax);
            var shift = Vector2.Dot(offset, axis);
            var low = obstacleMin - movingMax - clearance - shift;
            var high = clearance - (movingMin - obstacleMax) - shift;
            var speed = Vector2.Dot(delta, axis);
            if (Mathf.Abs(speed) <= 0.00001f)
            {
                if (low >= 0f || high <= 0f) return false;
                continue;
            }

            var first = low / speed;
            var last = high / speed;
            var axisEnter = Mathf.Min(first, last);
            if (axisEnter > enter)
            {
                enter = axisEnter;
                normal = axis;
            }
            exit = Mathf.Min(exit, Mathf.Max(first, last));
            if (exit <= 0f || enter >= exit) return false;
        }
        return true;
    }

    private void TransformBoard(float angle, float requestedScale)
    {
        var initialScale = board.localScale.x;
        if (Mathf.Abs(angle) < 0.001f) angle = 0f;
        if (Mathf.Abs(requestedScale - initialScale) < 0.00001f) requestedScale = initialScale;

        // At fixed orientation a rectangle only releases space when it shrinks.
        if (angle == 0f && requestedScale <= initialScale)
        {
            if (requestedScale < initialScale) board.localScale = defaultScale * (requestedScale / defaultScale.x);
            return;
        }

        PreparePlacement();
        var scale = Mathf.Min(initialScale, requestedScale);
        var acceptedAngle = LimitRotation(angle, scale / initialScale);

        if (requestedScale > scale)
        {
            ProjectCorners(acceptedAngle, 1f);
            var limit = GrowthLimit();
            if (requestedScale > initialScale * limit)
                requestedScale = initialScale * (limit - 0.000002f);
            scale = Mathf.Max(scale, requestedScale);
        }
        if (acceptedAngle != 0f) board.Rotate(0f, 0f, acceptedAngle, Space.Self);
        if (scale != initialScale) board.localScale = defaultScale * (scale / defaultScale.x);
    }

    private float LimitRotation(float angle, float scale)
    {
        var acceptedAngle = 0f;
        var steps = Mathf.CeilToInt(Mathf.Abs(angle) / 2f);
        for (var i = 1; i <= steps; i++)
        {
            var candidate = angle * i / steps;
            if (CanPlace(candidate, scale, true))
            {
                acceptedAngle = candidate;
                continue;
            }

            // A contact can occur partway through the first rotation step.
            for (var refinement = 0; refinement < 10; refinement++)
            {
                var middle = (acceptedAngle + candidate) * .5f;
                if (CanPlace(middle, scale, true)) acceptedAngle = middle;
                else candidate = middle;
            }
            break;
        }
        return acceptedAngle;
    }

    private float GrowthLimit()
    {
        var limit = float.PositiveInfinity;
        foreach (Vector2 corner in corners)
        {
            var offset = corner - placementPivot;
            if (offset.x > 0f) limit = Mathf.Min(limit, (placementBounds.xMax - placementPivot.x) / offset.x);
            if (offset.x < 0f) limit = Mathf.Min(limit, (placementBounds.xMin - placementPivot.x) / offset.x);
            if (offset.y > 0f) limit = Mathf.Min(limit, (placementBounds.yMax - placementPivot.y) / offset.y);
            if (offset.y < 0f) limit = Mathf.Min(limit, (placementBounds.yMin - placementPivot.y) / offset.y);
        }
        for (var i = 0; i < activeBlockers; i++)
        {
            var obstacle = blockerCorners[i];
            // Contact starts when the last separating axis closes. At a fixed
            // angle each projected edge travels linearly as the board grows.
            var contact = 0f;
            for (var edge = 0; edge < 2; edge++)
            {
                contact = Mathf.Max(contact, GrowthOnAxis(obstacle, EdgeNormal(corners, edge)));
                contact = Mathf.Max(contact, GrowthOnAxis(obstacle, EdgeNormal(obstacle, edge)));
            }
            limit = Mathf.Min(limit, contact);
        }
        return limit;
    }

    private float GrowthOnAxis(Vector3[] obstacle, Vector2 axis)
    {
        var pivot = Vector2.Dot(placementPivot, axis);
        Project(corners, axis, out var min, out var max);
        Project(obstacle, axis, out var obstacleMin, out var obstacleMax);
        if (obstacleMin - Clearance > pivot) return (obstacleMin - Clearance - pivot) / (max - pivot);
        if (obstacleMax + Clearance < pivot) return (pivot - obstacleMax - Clearance) / (pivot - min);
        return 0f;
    }
    private void EndPointer(PointerEventData e)
    {
        // The remaining contact stays consumed. A new down samples both positions afresh.
        pointers.Remove(e);
    }

    private void ReadPair(out Vector2 midpoint, out Vector2 vector)
    {
        var first = pointers[0];
        var second = pointers[1];
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, first.position, first.pressEventCamera, out var a)
            && RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, second.position, second.pressEventCamera, out var b))
        {
            midpoint = (a + b) * .5f;
            vector = b - a;
        }
        else midpoint = vector = Vector2.zero;
    }

    public bool IsPlacementValid()
    {
        if (board == null || !board.gameObject.activeInHierarchy) return true;
        PreparePlacement();
        return CanPlace(0f, 1f, false);
    }

    private void PreparePlacement()
    {
        GetLocalCorners(board, startCorners);
        placementPivot = parentRect.InverseTransformPoint(board.position);
        placementBounds = parentRect.rect;
        activeBlockers = 0;
        foreach (var blocker in blockers)
        {
            if (blocker == null || !blocker.gameObject.activeInHierarchy) continue;
            var obstacle = blockerCorners[activeBlockers];
            GetLocalCorners(blocker, obstacle);
            // Recover from an existing contact without making its separation worse.
            blockerClearances[activeBlockers++] = Mathf.Min(Clearance, Separation(startCorners, obstacle));
        }
    }

    private bool CanPlace(float angle, float scale, bool keepExistingClearance)
    {
        ProjectCorners(angle, scale);
        var bounds = placementBounds;
        foreach (var p in corners)
            if (p.x < bounds.xMin - 0.1f || p.x > bounds.xMax + 0.1f || p.y < bounds.yMin - 0.1f || p.y > bounds.yMax + 0.1f) return false;
        for (var i = 0; i < activeBlockers; i++)
        {
            var clearance = Clearance - ContactBackoff;
            if (keepExistingClearance) clearance = Mathf.Min(clearance, blockerClearances[i]);
            if (Separation(corners, blockerCorners[i]) < clearance) return false;
        }
        return true;
    }

    private void ProjectCorners(float angle, float scale)
    {
        var radians = angle * Mathf.Deg2Rad;
        var right = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
        var up = new Vector2(-right.y, right.x);
        for (var i = 0; i < corners.Length; i++)
        {
            var point = ((Vector2)startCorners[i] - placementPivot) * scale;
            corners[i] = placementPivot + right * point.x + up * point.y;
        }
    }

    private void GetLocalCorners(RectTransform rect, Vector3[] result)
    {
        rect.GetWorldCorners(result);
        for (var i = 0; i < 4; i++) result[i] = parentRect.InverseTransformPoint(result[i]);
    }
    private static float Separation(Vector3[] a, Vector3[] b)
    {
        return Mathf.Max(SeparationOnAxes(a, b), SeparationOnAxes(b, a));
    }

    private static float SeparationOnAxes(Vector3[] a, Vector3[] b)
    {
        var gap = float.NegativeInfinity;
        for (var edge = 0; edge < 2; edge++)
        {
            var axis = EdgeNormal(a, edge);
            Project(a, axis, out var minA, out var maxA);
            Project(b, axis, out var minB, out var maxB);
            gap = Mathf.Max(gap, Mathf.Max(minB - maxA, minA - maxB));
        }
        return gap;
    }

    private static Vector2 EdgeNormal(Vector3[] points, int edge)
    {
        Vector2 direction = points[edge + 1] - points[edge];
        return new Vector2(-direction.y, direction.x).normalized;
    }

    private static void Project(Vector3[] points, Vector2 axis, out float min, out float max)
    {
        min = max = Vector2.Dot(points[0], axis);
        for (var i = 1; i < points.Length; i++)
        {
            var value = Vector2.Dot(points[i], axis);
            min = Mathf.Min(min, value);
            max = Mathf.Max(max, value);
        }
    }
    private void CancelPointers()
    {
        var receiver = Receiver;
        foreach (var pointer in receiver.pointers) pointer.eligibleForClick = false;
        receiver.pointers.Clear();
    }
    private void OnDisable() { CancelPointers(); }
    private void OnApplicationFocus(bool focused) { if (!focused) CancelPointers(); }
    private void OnApplicationPause(bool paused) { if (paused) CancelPointers(); }
}

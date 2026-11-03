using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Each board occupies an oriented rectangle in the common table canvas.
public sealed class TabletopBoardGesture : MonoBehaviour, IPointerDownHandler, IPointerUpHandler,
    IBeginDragHandler, IDragHandler, IEndDragHandler, IInitializePotentialDragHandler
{
    private const float Clearance = 6f;
    private readonly Dictionary<int, PointerEventData> pointers = new Dictionary<int, PointerEventData>();
    private readonly Dictionary<int, Vector2> positions = new Dictionary<int, Vector2>();
    private readonly List<RectTransform> blockers = new List<RectTransform>();
    private readonly List<TabletopBoardGesture> relays = new List<TabletopBoardGesture>();
    private readonly Vector3[] corners = new Vector3[4];
    private readonly Vector3[] otherCorners = new Vector3[4];
    private RectTransform board, parentRect;
    private Vector2 defaultPosition, lastPinchVector;
    private float baseAngle;
    private bool canRotate;
    // Keep continuous rotation and also support the reference requirement's two-finger tap.
    private float twoFingerStarted, twoFingerTravel;
    private bool twoFingerTap;
    private bool inputSuspended;
    private TabletopBoardGesture relay;
    private ScrollRect relayScroll;
    private bool relayScrollHorizontal, relayScrollVertical;

    public void Configure(bool allowRotation, float initialAngle = 0f)
    {
        board = (RectTransform)transform;
        parentRect = board.parent as RectTransform;
        defaultPosition = board.anchoredPosition;
        canRotate = allowRotation;
        baseAngle = initialAngle;
        ResetLayout();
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
        if (!suspended) return;
        CancelPointers();
        foreach (var scroll in GetComponentsInChildren<ScrollRect>()) scroll.StopMovement();
    }

    public void ConfigureRelay(TabletopBoardGesture receiver)
    {
        relay = receiver;
        receiver.relays.Add(this);
        relayScroll = GetComponentInParent<ScrollRect>();
        if (relayScroll == null) return;
        relayScrollHorizontal = relayScroll.horizontal;
        relayScrollVertical = relayScroll.vertical;
    }

    public void SetDefaultRotation(float angle)
    {
        baseAngle = angle;
    }

    public void ResetLayout()
    {
        if (board == null) return;
        board.anchoredPosition = defaultPosition;
        board.localRotation = Quaternion.Euler(0f, 0f, baseAngle);
        CancelPointers();
    }

    public void OnInitializePotentialDrag(PointerEventData e)
    {
        e.useDragThreshold = true;
        if (relayScroll != null && relayScroll.gameObject != gameObject) relayScroll.OnInitializePotentialDrag(e);
    }
    public void OnPointerDown(PointerEventData e) { (relay != null ? relay : this).BeginPointer(e); UpdateRelayScroll(); }
    public void OnPointerUp(PointerEventData e) { (relay != null ? relay : this).EndPointer(e); UpdateRelayScroll(); }
    public void OnBeginDrag(PointerEventData e)
    {
        // Buttons and their drag relay share the same object, so UGUI does not
        // cancel this click automatically when pointerPress == pointerDrag.
        e.eligibleForClick = false;
        if ((relay != null ? relay : this).inputSuspended) return;
        (relay != null ? relay : this).BeginPointer(e);
        UpdateRelayScroll();
        if (relayScroll != null && relayScroll.gameObject != gameObject && relay.pointers.Count == 1) relayScroll.OnBeginDrag(e);
    }
    public void OnDrag(PointerEventData e)
    {
        if ((relay != null ? relay : this).inputSuspended) return;
        if (relay == null) MovePointer(e);
        else if (relayScroll != null && relay.pointers.Count == 1)
        {
            if (relayScroll.gameObject != gameObject) relayScroll.OnDrag(e);
            relay.positions[e.pointerId] = e.position;
        }
        else relay.MovePointer(e);
        UpdateRelayScroll();
    }
    public void OnEndDrag(PointerEventData e)
    {
        if (relayScroll != null && relayScroll.gameObject != gameObject) relayScroll.OnEndDrag(e);
        (relay != null ? relay : this).EndPointer(e);
        UpdateRelayScroll();
    }
    private void BeginPointer(PointerEventData e)
    {
        if (inputSuspended) { e.eligibleForClick = false; return; }
        if (pointers.ContainsKey(e.pointerId)) return;
        pointers[e.pointerId] = e;
        positions[e.pointerId] = e.position;
        UpdateRelatedScrolls();
        if (pointers.Count < 2 || !canRotate) return;
        foreach (var pointer in pointers.Values) pointer.eligibleForClick = false;
        lastPinchVector = GetPinchVector();
        if (pointers.Count == 2) { twoFingerTap = true; twoFingerStarted = Time.unscaledTime; twoFingerTravel = 0f; }
    }
    private void MovePointer(PointerEventData e)
    {
        if (board == null || inputSuspended) return;
        if (!positions.ContainsKey(e.pointerId)) BeginPointer(e);
        var previous = positions[e.pointerId];
        positions[e.pointerId] = e.position;
        var delta = Vector2.zero;
        var angle = 0f;
        if (pointers.Count >= 2)
        {
            twoFingerTravel += Vector2.Distance(previous, e.position);
            if (twoFingerTravel > 12f) twoFingerTap = false;
            var vector = GetPinchVector();
            if (canRotate && lastPinchVector.sqrMagnitude > 1f && vector.sqrMagnitude > 1f)
                angle = Vector2.SignedAngle(lastPinchVector, vector);
            lastPinchVector = vector;
        }
        else if (RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, e.position, e.pressEventCamera, out var currentLocal)
                 && RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, previous, e.pressEventCamera, out var previousLocal))
            delta = currentLocal - previousLocal;

        // Substeps stop fast swipes and rotations at the first obstruction.
        var steps = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(delta.magnitude / 8f, Mathf.Abs(angle) / 2f)), 1, 512);
        for (var i = 0; i < steps; i++)
        {
            var oldPosition = board.anchoredPosition;
            var oldRotation = board.localRotation;
            board.anchoredPosition += delta / steps;
            board.Rotate(0f, 0f, angle / steps, Space.Self);
            ClampToParent();
            if (IsPlacementValid()) continue;
            board.anchoredPosition = oldPosition;
            board.localRotation = oldRotation;
            break;
        }
    }
    private void EndPointer(PointerEventData e)
    {
        if (twoFingerTap && pointers.Count == 2 && canRotate && Time.unscaledTime - twoFingerStarted < 0.35f)
        {
            var rotation = board.localRotation;
            board.Rotate(0f, 0f, 180f, Space.Self);
            if (!IsPlacementValid()) board.localRotation = rotation;
        }
        twoFingerTap = false;
        if (!pointers.Remove(e.pointerId)) return;
        positions.Remove(e.pointerId);
        UpdateRelatedScrolls();
        lastPinchVector = pointers.Count >= 2 ? GetPinchVector() : Vector2.zero;
    }
    private void UpdateRelayScroll()
    {
        if (relayScroll == null || relay == null) return;
        var rotating = relay.pointers.Count >= 2;
        if (rotating) relayScroll.StopMovement();
        relayScroll.horizontal = rotating ? false : relayScrollHorizontal;
        relayScroll.vertical = rotating ? false : relayScrollVertical;
    }
    private void UpdateRelatedScrolls()
    {
        foreach (var target in relays) if (target != null) target.UpdateRelayScroll();
    }
    private Vector2 GetPinchVector()
    {
        var first = int.MaxValue; var second = int.MaxValue;
        foreach (var id in positions.Keys)
            if (id < first) { second = first; first = id; }
            else if (id < second) second = id;
        return second == int.MaxValue ? Vector2.zero : positions[second] - positions[first];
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
        var receiver = relay != null ? relay : this;
        foreach (var pointer in receiver.pointers.Values) pointer.eligibleForClick = false;
        receiver.pointers.Clear(); receiver.positions.Clear(); receiver.lastPinchVector = Vector2.zero;
        receiver.twoFingerTap = false;
        receiver.UpdateRelatedScrolls();
    }
    private void OnDestroy() { if (relay != null) relay.relays.Remove(this); }
    private void OnDisable() { CancelPointers(); }
    private void OnApplicationFocus(bool focused) { if (!focused) CancelPointers(); }
    private void OnApplicationPause(bool paused) { if (paused) CancelPointers(); }
}

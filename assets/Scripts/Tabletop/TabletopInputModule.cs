using UnityEngine.EventSystems;

// A hold and a board drag share one target. Only that contact gets the
// canvas-scaled hold radius. Other fingers keep UGUI's normal drag behavior.
public sealed class TabletopInputModule : StandaloneInputModule
{
    protected override void ProcessDrag(PointerEventData data)
    {
        if (!data.dragging && data.useDragThreshold && data.pointerDrag != null && data.IsPointerMoving()
            && data.pointerDrag.TryGetComponent<TabletopLongPress>(out var hold) && hold.Tracks(data))
        {
            if (hold.WithinTolerance(data.position)) return;
            // At small canvas scales the hold radius can be below UGUI's pixel threshold.
            data.useDragThreshold = false;
        }
        base.ProcessDrag(data);
    }
}

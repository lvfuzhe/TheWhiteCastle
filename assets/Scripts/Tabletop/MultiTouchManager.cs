using System;
using UnityEngine;
using UnityEngine.EventSystems;

// Feed the same ten physical contacts to every board, button and modal on this table.
// A released contact and its replacement can both have events in one rendered frame.
public sealed class MultiTouchManager : BaseInput
{
    public const int MaxTouches = 10;
    private readonly Touch[] held = new Touch[MaxTouches];
    private readonly Touch[] events = new Touch[2 * MaxTouches];
    private static readonly Func<int, Touch> ReadTouch = Input.GetTouch;
    private int sampledFrame = -1, eventCount, cancellations;
    private bool unfocused, paused;
    public int ActiveCount { get; private set; }

    public static void Attach(EventSystem system)
    {
        Input.multiTouchEnabled = true;
        Input.simulateMouseWithTouches = false;
        if (!system.TryGetComponent<TabletopInputModule>(out var module))
        {
            if (system.TryGetComponent<StandaloneInputModule>(out var previous)) previous.enabled = false;
            module = system.gameObject.AddComponent<TabletopInputModule>();
        }
        if (!system.TryGetComponent<MultiTouchManager>(out var input))
            input = system.gameObject.AddComponent<MultiTouchManager>();
        module.inputOverride = input;
        Debug.Log($"Tabletop input attached. Max contacts {MaxTouches}, multitouch {Input.multiTouchEnabled}, mouse simulation {Input.simulateMouseWithTouches}, requested table 3840x2160, display {Screen.width}x{Screen.height} ({Screen.fullScreenMode})");
    }

    public override int touchCount { get { Sample(); return eventCount; } }
    public override Touch GetTouch(int index) { Sample(); return events[index]; }

    private void Sample()
    {
        if (sampledFrame == Time.frameCount) return;
        sampledFrame = Time.frameCount;
        CollectFrame(paused || unfocused ? 0 : Input.touchCount, ReadTouch);
    }

    private static bool Released(Touch t) => t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled;

    private void CollectFrame(int count, Func<int, Touch> read)
    {
        eventCount = cancellations;
        cancellations = 0;
        // Match by ID before admitting any new fingers. Driver order may change mid-pinch.
        int kept = 0;
        for (int i = 0; i < ActiveCount; i++)
        {
            var previous = held[i];
            var next = previous;
            next.phase = TouchPhase.Canceled;
            for (int j = 0; j < count; j++)
            {
                var touch = read(j);
                if (touch.fingerId != previous.fingerId || touch.type == TouchType.Indirect) continue;
                if (touch.phase != TouchPhase.Began) next = touch;
                break;
            }
            events[eventCount++] = next;
            if (!Released(next)) held[kept++] = next;
        }
        ActiveCount = kept;
        for (int i = 0; i < count && ActiveCount < MaxTouches; i++)
        {
            var touch = read(i);
            // Ignore overflow for its entire lifetime. A move must never become a fresh click.
            if (touch.type == TouchType.Indirect || touch.phase != TouchPhase.Began) continue;
            held[ActiveCount++] = touch;
            events[eventCount++] = touch;
        }
    }

    private void CancelContacts()
    {
        for (int i = 0; i < ActiveCount; i++)
        {
            var t = held[i];
            t.phase = TouchPhase.Canceled;
            events[cancellations++] = t;
        }
        ActiveCount = 0;
        sampledFrame = -1;
    }

    private void OnApplicationPause(bool value) { paused = value; if (paused) CancelContacts(); }
    private void OnApplicationFocus(bool focused) { unfocused = !focused; if (!focused) CancelContacts(); }
    protected override void OnDisable() { CancelContacts(); base.OnDisable(); }
}

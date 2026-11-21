using UnityEngine;
using UnityEngine.UI;

// Small menu entrance and a pulsing selection ring, without moving the deck
// itself or inspecting a hidden card.
public sealed class TabletopCardMenuMotion : MonoBehaviour
{
    private Button[] buttons;
    private Outline selection;
    private Image[] ring;
    private float openedAt;

    public void Configure(Outline outline, Image[] selectionRing)
    {
        selection = outline;
        ring = selectionRing;
        buttons = GetComponentsInChildren<Button>();
        openedAt = Time.unscaledTime;
        if (selection != null) selection.effectColor = new Color(1f, 0.81f, 0.24f, 0.90f);
    }

    private void Update()
    {
        var elapsed = Time.unscaledTime - openedAt;
        var t = Mathf.Clamp01(elapsed * TabletopMotion.PlaybackSpeed / 0.25f);
        var smooth = t * t * (3f - 2f * t);
        foreach (var button in buttons)
        {
            button.transform.localScale = Vector3.one * Mathf.Lerp(0.75f, 1f, smooth);
            button.transform.localRotation = Quaternion.Euler(0f, 0f, Mathf.Lerp(-35f, 0f, smooth));
        }
        if (selection != null)
            selection.effectColor = new Color(1f, 0.81f, 0.24f, 0.65f + Mathf.Sin(elapsed * 6f) * 0.25f);
        foreach (var edge in ring)
            edge.color = new Color(1f, 0.81f, 0.24f, 0.65f + Mathf.Sin(elapsed * 6f) * 0.25f);
    }

    private void OnDisable()
    {
        if (selection != null) selection.enabled = false;
    }
}

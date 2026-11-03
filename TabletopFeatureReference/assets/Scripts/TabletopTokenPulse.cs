using UnityEngine;
using UnityEngine.UI;

// BGA-style aqua glow. The animated copy leaves the real flight anchor still.
public sealed class TabletopTokenPulse : MonoBehaviour
{
    private Image glow;
    private float openedAt;
    public bool IsAvailable { get; private set; }

    public void Configure(Image halo)
    {
        glow = halo;
        SetAvailable(false);
    }

    public void SetAvailable(bool available)
    {
        if (IsAvailable == available && glow.enabled == available) return;
        IsAvailable = available;
        enabled = available;
        glow.enabled = available;
        if (available)
        {
            openedAt = Time.unscaledTime;
            RenderPulse(0f);
        }
    }

    private void Update() { RenderPulse(Time.unscaledTime - openedAt); }

    private void RenderPulse(float elapsed)
    {
        // One second brightening, one second fading, independent of time scale.
        var brightness = 0.5f + 0.5f * Mathf.Cos(elapsed * Mathf.PI);
        glow.color = new Color(0.05f, 0.94f, 1f, Mathf.Lerp(0.25f, 0.95f, brightness));
        glow.rectTransform.localScale = Vector3.one * Mathf.Lerp(1.04f, 1.13f, brightness);
    }

    private void OnDisable() { if (glow != null) glow.enabled = false; }
}

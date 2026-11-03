using UnityEngine;
using UnityEngine.UI;

// Bright BGA-style pulse around the board belonging to the player whose turn it is.
public sealed class TabletopBoardPulse : MonoBehaviour
{
    private Outline outline;
    private Color restingColor;
    private Vector2 restingDistance;
    private float openedAt;
    public bool IsActive { get; private set; }

    public void Configure(Outline boardOutline)
    {
        outline = boardOutline;
        restingColor = outline.effectColor;
        restingDistance = outline.effectDistance;
        SetActive(false);
    }

    public void SetActive(bool active)
    {
        if (IsActive == active && outline != null && outline.enabled == active) return;
        IsActive = active;
        if (outline == null) return;
        outline.enabled = active;
        if (active)
        {
            openedAt = Time.unscaledTime;
            RenderPulse(0f);
        }
        else
        {
            outline.effectColor = restingColor;
            outline.effectDistance = restingDistance;
        }
    }

    private void Update()
    {
        if (IsActive) RenderPulse(Time.unscaledTime - openedAt);
    }

    private void RenderPulse(float elapsed)
    {
        var brightness = 0.5f + 0.5f * Mathf.Cos(elapsed * Mathf.PI);
        outline.effectColor = Color.Lerp(new Color(0.18f, 0.72f, 1f, 0.78f), new Color(1f, 0.90f, 0.34f, 1f), brightness);
        var width = Mathf.Lerp(2.5f, 6f, brightness);
        outline.effectDistance = new Vector2(width, -width);
    }

    private void OnDisable()
    {
        if (outline != null) outline.enabled = false;
    }
}

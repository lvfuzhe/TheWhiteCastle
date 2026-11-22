using UnityEngine;

// Bright BGA-style pulse around the board belonging to the player whose turn it is.
public sealed class TabletopBoardPulse : MonoBehaviour
{
    private static readonly int StrokeColor = Shader.PropertyToID("_StrokeColor");
    private static readonly int StrokeWidth = Shader.PropertyToID("_StrokeWidth");
    private Material pulseMaterial;
    private float openedAt;
    public bool IsActive { get; private set; }

    public void Configure(TabletopBoardSurface surface)
    {
        pulseMaterial = new Material(surface.material);
        surface.material = pulseMaterial;
    }

    public void SetActive(bool active)
    {
        if (IsActive == active) return;
        IsActive = active;
        if (active)
        {
            openedAt = Time.unscaledTime;
            RenderPulse(0f);
        }
        else pulseMaterial.SetFloat(StrokeWidth, 0f);
    }

    private void Update()
    {
        if (IsActive) RenderPulse(Time.unscaledTime - openedAt);
    }

    private void RenderPulse(float elapsed)
    {
        var brightness = 0.5f + 0.5f * Mathf.Cos(elapsed * Mathf.PI);
        pulseMaterial.SetColor(StrokeColor,
            Color.Lerp(new Color(0.18f, 0.72f, 1f, 0.78f), new Color(1f, 0.90f, 0.34f, 1f), brightness));
        pulseMaterial.SetFloat(StrokeWidth, Mathf.Lerp(2.5f, 6f, brightness));
    }

    private void OnDisable()
    {
        SetActive(false);
    }

    private void OnDestroy()
    {
        if (pulseMaterial != null) Destroy(pulseMaterial);
    }
}

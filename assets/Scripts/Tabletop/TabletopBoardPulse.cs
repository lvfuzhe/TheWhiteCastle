using UnityEngine;

// Shared gold-to-white pulse around the active seat, independent of game speed.
public sealed class TabletopBoardPulse : MonoBehaviour
{
    private static readonly int StrokeColor = Shader.PropertyToID("_StrokeColor");
    private static readonly int StrokeWidth = Shader.PropertyToID("_StrokeWidth");
    private Material pulseMaterial;
    private static readonly int GlowStrength = Shader.PropertyToID("_GlowStrength");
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
        if (active) RenderPulse(Time.unscaledTime);
        else
        {
            pulseMaterial.SetFloat(StrokeWidth, 0f);
            pulseMaterial.SetFloat(GlowStrength, 0f);
        }
    }

    private void Update()
    {
        if (IsActive) RenderPulse(Time.unscaledTime);
    }

    internal void RenderPulse(float time)
    {
        var phase = 0.5f + 0.5f * Mathf.Cos(time * (Mathf.PI * 2f / 1.1f));
        var pulse = Mathf.SmoothStep(0f, 1f, phase);
        var color = Color.Lerp(new Color(1f, 0.87f, 0.24f), new Color(1f, 1f, 0.90f), pulse);
        color.a = Mathf.Lerp(0.20f, 1f, pulse);
        pulseMaterial.SetColor(StrokeColor, color);
        pulseMaterial.SetFloat(StrokeWidth, Mathf.Lerp(3f, 5f, pulse));
        pulseMaterial.SetFloat(GlowStrength, Mathf.Max(0.001f, pulse));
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

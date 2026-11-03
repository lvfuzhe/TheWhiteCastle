using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(CanvasRenderer))]
public sealed class TabletopCircleGraphic : MaskableGraphic
{
    public TabletopCircleGraphic() { useLegacyMeshGeneration = false; }
    public override Texture mainTexture { get { return Texture2D.whiteTexture; } }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var rect = GetPixelAdjustedRect();
        var center = rect.center;
        var radius = Mathf.Min(rect.width, rect.height) * 0.5f;
        const int segments = 48;
        mesh.AddVert(center, color, Vector2.zero);
        for (var i = 0; i <= segments; i++)
        {
            var angle = i * Mathf.PI * 2f / segments;
            mesh.AddVert(center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius, color, Vector2.zero);
        }
        for (var i = 0; i < segments; i++) mesh.AddTriangle(0, i + 1, i + 2);
    }
}

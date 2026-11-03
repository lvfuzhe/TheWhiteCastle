using UnityEngine;
using UnityEngine.UI;

// Draw the icon as UI geometry so it does not depend on a font's symbol coverage.
[RequireComponent(typeof(CanvasRenderer))]
public sealed class TabletopGearIcon : MaskableGraphic
{
    public TabletopGearIcon() { useLegacyMeshGeneration = false; }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        const int segments = 48;
        var rect = GetPixelAdjustedRect();
        var radius = Mathf.Min(rect.width, rect.height) * 0.5f;
        for (var i = 0; i < segments; i++)
        {
            var angle = i * Mathf.PI * 2f / segments;
            var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            var outer = i % 4 == 1 || i % 4 == 2 ? 1f : 0.80f;
            mesh.AddVert(rect.center + direction * radius * outer, color, Vector2.zero);
            mesh.AddVert(rect.center + direction * radius * 0.36f, color, Vector2.zero);
        }
        for (var i = 0; i < segments; i++)
        {
            var next = (i + 1) % segments;
            mesh.AddTriangle(i * 2, next * 2, i * 2 + 1);
            mesh.AddTriangle(next * 2, next * 2 + 1, i * 2 + 1);
        }
    }
}

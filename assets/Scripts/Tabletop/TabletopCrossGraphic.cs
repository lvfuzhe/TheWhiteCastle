using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(CanvasRenderer))]
public sealed class TabletopCrossGraphic : MaskableGraphic
{
    public TabletopCrossGraphic() { useLegacyMeshGeneration = false; }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var rect = GetPixelAdjustedRect();
        var length = Mathf.Min(rect.width, rect.height) * 0.42f;
        var thickness = length * 0.26f;
        AddBar(mesh, rect.center, new Vector2(1f, 1f).normalized * length, thickness);
        AddBar(mesh, rect.center, new Vector2(1f, -1f).normalized * length, thickness);
    }

    private void AddBar(VertexHelper mesh, Vector2 center, Vector2 halfLength, float thickness)
    {
        var side = new Vector2(-halfLength.y, halfLength.x).normalized * thickness;
        var first = mesh.currentVertCount;
        mesh.AddVert(center - halfLength - side, color, Vector2.zero);
        mesh.AddVert(center - halfLength + side, color, Vector2.zero);
        mesh.AddVert(center + halfLength + side, color, Vector2.zero);
        mesh.AddVert(center + halfLength - side, color, Vector2.zero);
        mesh.AddTriangle(first, first + 1, first + 2);
        mesh.AddTriangle(first, first + 2, first + 3);
    }
}

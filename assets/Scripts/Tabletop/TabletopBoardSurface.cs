using UnityEngine;
using UnityEngine.UI;

// A padded quad lets the shader cover pixels on both sides of the visible edge.
// The original RectTransform still defines the hit area and gesture bounds.
[RequireComponent(typeof(CanvasRenderer))]
public sealed class TabletopBoardSurface : MaskableGraphic
{
    private Texture artwork;
    private float cornerRadius;

    public override Texture mainTexture => artwork != null ? artwork : Texture2D.whiteTexture;

    public void Configure(Material surfaceMaterial, float radius, Texture texture = null)
    {
        cornerRadius = radius;
        artwork = texture;
        material = surfaceMaterial;
        SetAllDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var rect = rectTransform.rect;
        if (rect.width <= 0 || rect.height <= 0) return;

        var halfSize = rect.size * .5f;
        float radius = Mathf.Min(cornerRadius, halfSize.x, halfSize.y);
        // Includes the pulse's maximum stroke width and room for small, zoomed-out boards.
        const float padding = 24f;
        var low = rect.min - Vector2.one * padding;
        var high = rect.max + Vector2.one * padding;
        var uv = new Vector2(padding / rect.width, padding / rect.height);
        var shape = new Vector4(halfSize.x, halfSize.y, radius, 0);

        AddVertex(mesh, low.x, low.y, -uv.x, -uv.y, shape);
        AddVertex(mesh, low.x, high.y, -uv.x, 1 + uv.y, shape);
        AddVertex(mesh, high.x, high.y, 1 + uv.x, 1 + uv.y, shape);
        AddVertex(mesh, high.x, low.y, 1 + uv.x, -uv.y, shape);
        mesh.AddTriangle(0, 1, 2);
        mesh.AddTriangle(0, 2, 3);
    }

    private void AddVertex(VertexHelper mesh, float x, float y, float u, float v, Vector4 shape)
    {
        var vertex = UIVertex.simpleVert;
        vertex.position = new Vector3(x, y);
        vertex.color = color;
        vertex.uv0 = new Vector2(u, v);
        vertex.uv1 = shape;
        mesh.AddVert(vertex);
    }
}

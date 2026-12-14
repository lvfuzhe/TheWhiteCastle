using UnityEngine;
using UnityEngine.UI;

// A padded quad lets the shader cover pixels on both sides of the visible edge.
// The original RectTransform still defines the hit area and gesture bounds.
[RequireComponent(typeof(CanvasRenderer))]
public sealed class TabletopBoardSurface : MaskableGraphic
{
    private Texture artwork;
    private float cornerRadius;
    private float borderWidth;

    public override Texture mainTexture => artwork != null ? artwork : Texture2D.whiteTexture;

    public void Configure(Material surfaceMaterial, float radius, Texture texture = null, float border = 0)
    {
        cornerRadius = radius;
        artwork = texture;
        borderWidth = border;
        material = surfaceMaterial;
        SetAllDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        PopulateRectangle(mesh, rectTransform.rect, color, cornerRadius, borderWidth,
            TryGetComponent<TabletopBoardPulse>(out _) ? 56f : 24f);
    }

    internal static void PopulateRectangle(VertexHelper mesh, Rect rect, Color color, float cornerRadius = 0, float borderWidth = 0, float padding = 24f)
    {
        mesh.Clear();
        if (rect.width <= 0 || rect.height <= 0) return;

        var halfSize = rect.size * .5f;
        float radius = Mathf.Min(cornerRadius, halfSize.x, halfSize.y);
        // Includes the pulse's maximum stroke width and room for small, zoomed-out boards.
        var low = rect.min - Vector2.one * padding;
        var high = rect.max + Vector2.one * padding;
        var uv = new Vector2(padding / rect.width, padding / rect.height);
        var shape = new Vector4(halfSize.x, halfSize.y, radius, borderWidth);

        AddVertex(mesh, low, -uv, shape, color);
        AddVertex(mesh, new Vector2(low.x, high.y), new Vector2(-uv.x, 1 + uv.y), shape, color);
        AddVertex(mesh, high, Vector2.one + uv, shape, color);
        AddVertex(mesh, new Vector2(high.x, low.y), new Vector2(1 + uv.x, -uv.y), shape, color);
        mesh.AddTriangle(0, 1, 2);
        mesh.AddTriangle(0, 2, 3);
    }

    internal static void AddVertex(VertexHelper mesh, Vector2 position, Vector2 uv, Vector4 shape, Color color)
    {
        var vertex = UIVertex.simpleVert;
        vertex.position = position;
        vertex.color = color;
        vertex.uv0 = uv;
        vertex.uv1 = shape;
        mesh.AddVert(vertex);
    }
}

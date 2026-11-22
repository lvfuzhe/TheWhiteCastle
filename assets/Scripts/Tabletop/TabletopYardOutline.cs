using UnityEngine;
using UnityEngine.UI;

public sealed class TabletopYardOutline : MaskableGraphic, ICanvasRaycastFilter
{
    // The 402 × 310 training tiles share the same arched silhouette.
    private static readonly Vector2[] Shape =
    {
        new Vector2(0, 1), new Vector2(402, 1),
        new Vector2(402, 185), new Vector2(397, 210), new Vector2(384, 235),
        new Vector2(371, 250), new Vector2(355, 265), new Vector2(331, 280),
        new Vector2(310, 290), new Vector2(280, 300), new Vector2(258, 305),
        new Vector2(213, 310), new Vector2(189, 310), new Vector2(144, 305),
        new Vector2(122, 300), new Vector2(92, 290), new Vector2(71, 280),
        new Vector2(47, 265), new Vector2(31, 250), new Vector2(18, 235),
        new Vector2(5, 210), new Vector2(0, 185)
    };
    private static readonly Vector2 ShapeSize = new Vector2(402, 310);

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var bounds = GetPixelAdjustedRect();
        // Extend the visible stroke beyond the arch while keeping the tile itself as the hit area.
        const float outerScale = 1.08f;
        var innerScale = new Vector2(.96f, .95f);
        // Signed distances are interpolated from a padded strip on each side of the stroke.
        for (int i = 0; i < Shape.Length; i++)
        {
            var point = Vector2.Scale(Shape[i], bounds.size / ShapeSize) + bounds.min;
            var offset = point - bounds.center;
            var inner = bounds.center + Vector2.Scale(offset, innerScale);
            var outer = bounds.center + offset * outerScale;
            var across = outer - inner;
            AddEdgeVertex(mesh, outer + across, 2f);
            AddEdgeVertex(mesh, (outer + inner) * .5f, -1f);
            AddEdgeVertex(mesh, inner - across, 2f);
        }
        for (int i = 0; i < Shape.Length; i++)
        {
            int start = i * 3, next = (i + 1) % Shape.Length * 3;
            for (int band = 0; band < 2; band++)
            {
                mesh.AddTriangle(start + band, next + band, next + band + 1);
                mesh.AddTriangle(start + band, next + band + 1, start + band + 1);
            }
        }
    }

    private void AddEdgeVertex(VertexHelper mesh, Vector2 position, float distance)
    {
        TabletopBoardSurface.AddVertex(mesh, position, Vector2.zero, new Vector4(distance, 0, 0, -1), color);
    }

    public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
    {
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, screenPoint, eventCamera, out var local))
            return false;
        var bounds = rectTransform.rect;
        var point = Vector2.Scale((local - bounds.min) / bounds.size, ShapeSize);
        bool inside = false;
        for (int i = 0; i < Shape.Length; i++)
        {
            var a = Shape[i];
            var b = Shape[(i + 1) % Shape.Length];
            if ((a.y > point.y) == (b.y > point.y)) continue;
            float crossing = a.x + (b.x - a.x) * (point.y - a.y) / (b.y - a.y);
            if (point.x < crossing) inside = !inside;
        }
        return inside;
    }
}

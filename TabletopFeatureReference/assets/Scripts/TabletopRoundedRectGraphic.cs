using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(CanvasRenderer))]
public sealed class TabletopRoundedRectGraphic : MaskableGraphic
{
    public float cornerRadius = 14f;
    public override Texture mainTexture { get { return Texture2D.whiteTexture; } }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var rect = GetPixelAdjustedRect();
        var radius = Mathf.Clamp(cornerRadius, 0f, Mathf.Min(rect.width, rect.height) * 0.5f);
        if (radius <= 0f)
        {
            mesh.AddVert(new Vector2(rect.xMin, rect.yMin), color, Vector2.zero);
            mesh.AddVert(new Vector2(rect.xMin, rect.yMax), color, Vector2.zero);
            mesh.AddVert(new Vector2(rect.xMax, rect.yMax), color, Vector2.zero);
            mesh.AddVert(new Vector2(rect.xMax, rect.yMin), color, Vector2.zero);
            mesh.AddTriangle(0, 1, 2);
            mesh.AddTriangle(0, 2, 3);
            return;
        }

        const int segmentsPerCorner = 8;
        var centers = new[]
        {
            new Vector2(rect.xMax - radius, rect.yMin + radius),
            new Vector2(rect.xMax - radius, rect.yMax - radius),
            new Vector2(rect.xMin + radius, rect.yMax - radius),
            new Vector2(rect.xMin + radius, rect.yMin + radius)
        };
        var startAngles = new[] { -90f, 0f, 90f, 180f };
        var vertexCount = segmentsPerCorner * 4;
        mesh.AddVert(rect.center, color, Vector2.zero);
        for (var corner = 0; corner < centers.Length; corner++)
        {
            for (var segment = 0; segment < segmentsPerCorner; segment++)
            {
                var angle = (startAngles[corner] + 90f * segment / (segmentsPerCorner - 1)) * Mathf.Deg2Rad;
                var point = centers[corner] + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                mesh.AddVert(point, color, Vector2.zero);
            }
        }
        for (var i = 0; i < vertexCount; i++)
            mesh.AddTriangle(0, i + 1, (i + 1) % vertexCount + 1);
    }
}

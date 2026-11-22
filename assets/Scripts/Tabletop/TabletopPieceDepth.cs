using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.Sprites;
using UnityEngine.UI;

public sealed class TabletopPieceDepth : Shadow
{
    // The base is translated from the top face along this vector, in face widths.
    static readonly Vector2 DieDepth = new Vector2(.112f, -.177f);
    const float DieEdge = .467f, DieCornerRadius = .148f;
    static readonly Vector2[] DieOutline = MakeDieOutline();

    public bool IsDie { get; set; }

    public static Vector2 DieBaseOffset(Vector2 size) => DieDepth * Mathf.Min(size.x, size.y);

    public override void ModifyMesh(VertexHelper vertices)
    {
        if (!IsActive() || vertices.currentVertCount == 0) return;

        var rect = graphic.GetPixelAdjustedRect();
        float size = Mathf.Min(rect.width, rect.height);
        var mesh = ListPool<UIVertex>.Get();
        vertices.GetUIVertexStream(mesh);
        int faceCount = mesh.Count;

        if (IsDie && graphic is Image image && image.overrideSprite != null)
        {
            vertices.Clear();
            AddDieBody(vertices, rect.center, size, image.overrideSprite);
            int faceStart = vertices.currentVertCount;
            foreach (var vertex in mesh) vertices.AddVert(vertex);
            for (int i = 0; i < faceCount; i += 3)
                vertices.AddTriangle(faceStart + i, faceStart + i + 1, faceStart + i + 2);
            ListPool<UIVertex>.Release(mesh);
            return;
        }

        // Each pass leaves the original face at the end of the mesh.
        const float width = .068f;
        const float height = .083f;
        Layer(new Color32(8, 13, 16, 34), width + .040f, -height - .065f);
        Layer(new Color32(8, 13, 16, 50), width + .022f, -height - .038f);
        Layer(new Color32(8, 13, 16, 75), width + .006f, -height - .009f);
        Layer(new Color32(108, 114, 122, 255), width, -height);
        Layer(new Color32(130, 136, 144, 255), width * .75f, -height * .75f);
        Layer(new Color32(158, 164, 172, 255), width * .5f, -height * .5f);
        Layer(new Color32(190, 196, 205, 255), width * .25f, -height * .25f);

        vertices.Clear();
        vertices.AddUIVertexTriangleStream(mesh);
        ListPool<UIVertex>.Release(mesh);

        void Layer(Color32 tint, float x, float y)
        {
            ApplyShadowZeroAlloc(mesh, tint, mesh.Count - faceCount, mesh.Count, x * size, y * size);
        }
    }

    static Vector2[] MakeDieOutline()
    {
        const int segments = 8;
        var outline = new Vector2[4 * (segments + 1)];
        var cornerCenters = new[] { Vector2.right + Vector2.down, Vector2.one, Vector2.up + Vector2.left, -Vector2.one };
        for (int corner = 0; corner < cornerCenters.Length; corner++)
            for (int step = 0; step <= segments; step++)
            {
                float angle = (corner - 1 + step / (float)segments) * Mathf.PI * .5f;
                outline[corner * (segments + 1) + step] =
                    cornerCenters[corner] * (DieEdge - DieCornerRadius)
                    + DieCornerRadius * new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }
        return outline;
    }

    static void AddDieBody(VertexHelper vertices, Vector2 center, float size, Sprite sprite)
    {
        var uv = DataUtility.GetOuterUV(sprite);
        // Sample a solid part of the top face between the pips, so each die keeps its own color.
        var bodyUV = new Vector2(Mathf.Lerp(uv.x, uv.z, .42f), Mathf.Lerp(uv.y, uv.w, .68f));
        var baseCenter = center + DieDepth * size;
        var shadowCenter = baseCenter + Vector2.down * (.022f * size);
        var shadow = new Color32(0, 0, 0, 68);
        var transparent = new Color32(0, 0, 0, 0);
        int count = DieOutline.Length;

        vertices.AddVert(shadowCenter, shadow, bodyUV);
        foreach (var point in DieOutline)
        {
            vertices.AddVert(shadowCenter + point * size, shadow, bodyUV);
            vertices.AddVert(shadowCenter + point * (size * 1.10f), transparent, bodyUV);
        }
        for (int i = 0; i < count; i++)
        {
            int a = 1 + 2 * i, b = 1 + 2 * ((i + 1) % count);
            vertices.AddTriangle(0, a, b);
            vertices.AddTriangle(a, a + 1, b + 1);
            vertices.AddTriangle(a, b + 1, b);
        }

        for (int i = 0; i < count; i++)
        {
            var a = DieOutline[i];
            var b = DieOutline[(i + 1) % count];
            var tangent = b - a;
            var normal = new Vector2(tangent.y, -tangent.x).normalized;
            if (Vector2.Dot(normal, DieDepth) <= 0f) continue;

            int first = vertices.currentVertCount;
            vertices.AddVert(center + size * a, DieSideShade(a, 0), bodyUV);
            vertices.AddVert(baseCenter + size * a, DieSideShade(a, 30), bodyUV);
            vertices.AddVert(baseCenter + size * b, DieSideShade(b, 30), bodyUV);
            vertices.AddVert(center + size * b, DieSideShade(b, 0), bodyUV);
            vertices.AddTriangle(first, first + 1, first + 2);
            vertices.AddTriangle(first, first + 2, first + 3);
        }
    }

    static Color32 DieSideShade(Vector2 point, int darken)
    {
        // Use the surface normal at each end of a segment to avoid seams in the lighting.
        const float inner = DieEdge - DieCornerRadius;
        float normalY = (point.y - Mathf.Clamp(point.y, -inner, inner)) / DieCornerRadius;
        byte light = (byte)Mathf.RoundToInt(218f + 26f * normalY - darken);
        return new Color32(light, light, light, 255);
    }
}

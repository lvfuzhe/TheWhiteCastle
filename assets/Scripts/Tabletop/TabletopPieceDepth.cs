using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.UI;

// Reuse the face's alpha silhouette for the solid edge and its contact shadow.
public sealed class TabletopPieceDepth : Shadow
{
    public bool IsDie { get; set; }

    public override void ModifyMesh(VertexHelper vertices)
    {
        if (!IsActive() || vertices.currentVertCount == 0) return;

        var rect = graphic.GetPixelAdjustedRect();
        float size = Mathf.Min(rect.width, rect.height);
        var mesh = ListPool<UIVertex>.Get();
        vertices.GetUIVertexStream(mesh);
        int faceCount = mesh.Count;

        // Each pass leaves the original face at the end of the mesh.
        float width = IsDie ? .112f : .068f;
        float height = IsDie ? .177f : .083f;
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
}

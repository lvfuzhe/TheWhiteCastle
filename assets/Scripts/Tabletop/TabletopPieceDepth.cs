using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.UI;

// Reuse the face's alpha silhouette for the wooden edge and its contact shadow.
public sealed class TabletopPieceDepth : Shadow
{
    public override void ModifyMesh(VertexHelper vertices)
    {
        if (!IsActive() || vertices.currentVertCount == 0) return;

        var rect = graphic.GetPixelAdjustedRect();
        float size = Mathf.Min(rect.width, rect.height);
        var mesh = ListPool<UIVertex>.Get();
        vertices.GetUIVertexStream(mesh);
        int faceCount = mesh.Count;

        // Each pass leaves the original face at the end of the mesh.
        Layer(new Color32(8, 13, 16, 34), .108f, -.148f);
        Layer(new Color32(8, 13, 16, 50), .090f, -.121f);
        Layer(new Color32(8, 13, 16, 75), .074f, -.092f);
        Layer(new Color32(108, 114, 122, 255), .068f, -.083f);
        Layer(new Color32(130, 136, 144, 255), .051f, -.062f);
        Layer(new Color32(158, 164, 172, 255), .034f, -.041f);
        Layer(new Color32(190, 196, 205, 255), .017f, -.021f);

        vertices.Clear();
        vertices.AddUIVertexTriangleStream(mesh);
        ListPool<UIVertex>.Release(mesh);

        void Layer(Color32 tint, float x, float y)
        {
            ApplyShadowZeroAlloc(mesh, tint, mesh.Count - faceCount, mesh.Count, x * size, y * size);
        }
    }
}

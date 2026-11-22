using System;
using UnityEngine;
using UnityEngine.UI;

// The board, paint repairs, and articulated figures share the original artwork coordinates.
// The GPU animates the three layers of one static mesh.
public sealed class TabletopBoardScenery : MaskableGraphic
{
    [Serializable]
    sealed class Layout { public Figure[] figures; }
    [Serializable]
    sealed class Figure
    {
        public string kind;
        public int x, y, w, h, ax, ay;
        public bool down;
    }

    const float ArtWidth = 2250f, ArtHeight = 1150f;
    static Figure[] figures;
    Texture2D atlas;
    Material poseMaterial;
    static readonly int PoseTime = Shader.PropertyToID("_PoseTime");
    public override Texture mainTexture => atlas;

    protected override void Awake()
    {
        base.Awake();
        raycastTarget = false;
        maskable = false;
        if (figures == null)
            figures = JsonUtility.FromJson<Layout>(Resources.Load<TextAsset>("BoardScenery/Layout").text).figures;
        atlas = Resources.Load<Texture2D>("BoardScenery/Figures");
        poseMaterial = new Material(Resources.Load<Shader>("BoardScenery/Pose"));
        material = poseMaterial;
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        Canvas.willRenderCanvases += UpdateBoardAxes;
    }
    protected override void OnDisable()
    {
        Canvas.willRenderCanvases -= UpdateBoardAxes;
        base.OnDisable();
    }
    protected override void OnDestroy()
    {
        if (poseMaterial != null) Destroy(poseMaterial);
        base.OnDestroy();
    }

    void Update()
    {
        // An overlay canvas can render without a camera updating the built-in shader clock.
        poseMaterial.SetFloat(PoseTime, Time.unscaledTime);
    }

    Matrix4x4 lastMatrix;
    Vector2 lastSize;
    void UpdateBoardAxes()
    {
        var matrix = rectTransform.localToWorldMatrix;
        var size = rectTransform.rect.size;
        if (matrix == lastMatrix && size == lastSize) return;
        lastMatrix = matrix;
        lastSize = size;
        // Canvas batching may put vertices in canvas space. These world vectors
        // keep a painted pixel's displacement attached to a rotated/scaled board.
        poseMaterial.SetVector("_ArtRight", matrix.MultiplyVector(Vector3.right * (size.x / ArtWidth)));
        poseMaterial.SetVector("_ArtDown", matrix.MultiplyVector(Vector3.down * (size.y / ArtHeight)));
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var bounds = rectTransform.rect;
        for (int layer = 0; layer < 3; layer++)
        foreach (var f in figures)
        {
            // Repair the printed silhouette, then draw shadow and articulated paint above it.
            int pose = f.kind == "person" ? 1 : f.kind == "horse" ? 2 : f.down ? 4 : 3;
            int code = layer == 0 ? 0 : layer == 1 ? pose + 4 : pose;
            int columns = layer == 0 ? 1 : 6, rows = layer == 0 ? 1 : 8;
            int first = mesh.currentVertCount;
            for (int row = 0; row <= rows; row++)
            for (int col = 0; col <= columns; col++)
            {
                float u = col / (float)columns, v = row / (float)rows;
                float x = u * f.w, y = v * f.h;
                var vertex = UIVertex.simpleVert;
                vertex.position = new Vector2(bounds.xMin + (f.x + x) * bounds.width / ArtWidth,
                    bounds.yMax - (f.y + y) * bounds.height / ArtHeight);
                vertex.uv0 = new Vector2((f.ax + (layer == 0 ? 0 : f.w + 4) + x) / atlas.width,
                    1f - (f.ay + y) / atlas.height);
                vertex.uv1 = new Vector4(2 * code + u, v, f.w, f.h);
                mesh.AddVert(vertex);
                if (col == 0 || row == 0) continue;
                int br = first + row * (columns + 1) + col;
                int tl = br - columns - 2;
                mesh.AddTriangle(tl, tl + 1, br);
                mesh.AddTriangle(tl, br, br - 1);
            }
        }
    }
}

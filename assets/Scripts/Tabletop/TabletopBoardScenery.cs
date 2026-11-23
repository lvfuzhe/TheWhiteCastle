using System;
using System.Collections.Generic;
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
    // Joint chains run from shoulder to elbow to hand (or hip to knee to foot).
    // Coordinates in Poses are percentages of the matching illustrated crop.
    [Serializable] sealed class PoseLibrary { public Pose[] people, birds; }
    [Serializable] sealed class Pose
    {
        public int x, y;
        public string motion;
        public int[] arm, other, leg, wing;
        public int root;
    }
    static Dictionary<Vector2Int, Pose> poses;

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
        {
            figures = JsonUtility.FromJson<Layout>(Resources.Load<TextAsset>("BoardScenery/Layout").text).figures;
            var library = JsonUtility.FromJson<PoseLibrary>(Resources.Load<TextAsset>("BoardScenery/Poses").text);
            poses = new Dictionary<Vector2Int, Pose>();
            foreach (var pose in library.people) poses.Add(new Vector2Int(pose.x, pose.y), pose);
            foreach (var pose in library.birds) poses.Add(new Vector2Int(pose.x, pose.y), pose);
        }
        atlas = Resources.Load<Texture2D>("BoardScenery/Figures");
        poseMaterial = new Material(Resources.Load<Shader>("BoardScenery/Pose"));
        material = poseMaterial;
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        canvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord2 | AdditionalCanvasShaderChannels.TexCoord3;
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

    static Vector2 Joint(int[] coordinates, int index, Vector2 size)
    {
        return new Vector2(coordinates[index] * size.x, coordinates[index + 1] * size.y) * .01f;
    }

    static float SegmentDistance(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 span = b - a;
        float along = Mathf.Clamp01(Vector2.Dot(point - a, span) / Mathf.Max(.001f, span.sqrMagnitude));
        return Vector2.Distance(point, a + along * span);
    }

    static Vector2 Rotated(Vector2 v, float degrees)
    {
        float angle = degrees * Mathf.Deg2Rad;
        float s = Mathf.Sin(angle), c = Mathf.Cos(angle);
        return new Vector2(c*v.x - s*v.y, s*v.x + c*v.y);
    }

    // Skin a sleeve (or trouser leg) to two linked bones. Moving the shoulder
    // carries the elbow, while the hand can bend independently around it.
    static Vector2 Bend(Vector2 p, Vector2 size, int[] chain, float lift, float flex, float radius)
    {
        if (chain == null || chain.Length == 0) return Vector2.zero;
        var shoulder = Joint(chain, 0, size);
        var elbow = Joint(chain, 2, size);
        var hand = Joint(chain, 4, size);
        float direction = hand.x < shoulder.x ? 1 : -1;
        float upperDistance = SegmentDistance(p, shoulder, elbow);
        float lowerDistance = SegmentDistance(p, elbow, hand);
        float distance = Mathf.Min(upperDistance, lowerDistance);
        float weight = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(radius*.45f, radius*1.65f, distance));
        float lowerWeight = Mathf.Clamp01(.5f + (upperDistance - lowerDistance) / radius);
        Vector2 bent = p + lowerWeight * (Rotated(p - elbow, direction*flex) - (p - elbow));
        return weight * (shoulder + Rotated(bent - shoulder, direction*lift) - p);
    }

    static Vector4 PersonOffsets(Pose pose, Vector2 point, Vector2 size)
    {
        float lift, flex, follow;
        switch (pose.motion)
        {
            case "offer":  lift = -12; flex = 34; follow = 12; break;
            case "fold":   lift = 15; flex = 30; follow = -14; break;
            case "reach":  lift = 22; flex = -34; follow = 20; break;
            case "staff":  lift = -6; flex = 14; follow = 10; break;
            case "strike": lift = -29; flex = 54; follow = -25; break;
            case "step":   lift = 19; flex = 11; follow = -12; break;
            case "sleeve": lift = 12; flex = 35; follow = 15; break;
            default: throw new InvalidOperationException("Unknown painted gesture: " + pose.motion);
        }
        float radius = Mathf.Min(size.x*.17f, size.y*.14f);
        var accent = Bend(point, size, pose.arm, lift, flex, radius);
        var recovery = Bend(point, size, pose.arm, -lift*.35f, follow, radius);
        recovery += Bend(point, size, pose.other, 13, 26, radius);
        recovery += Bend(point, size, pose.leg, -19, 38, radius);
        // Pin paint above the collar. The hand can still rise past the collar
        // when it is out to the side (staffs, archers and raised swords).
        Vector2 shoulder = Joint(pose.arm, 0, size);
        float belowCollar = Mathf.SmoothStep(0, 1,
            Mathf.InverseLerp(shoulder.y-size.y*.06f, shoulder.y+size.y*.07f, point.y));
        float besideHead = Mathf.SmoothStep(0, 1,
            Mathf.InverseLerp(size.x*.14f, size.x*.28f, Mathf.Abs(point.x-shoulder.x)));
        return new Vector4(accent.x, accent.y, recovery.x, recovery.y) * Mathf.Max(belowCollar, besideHead);
    }

    static float WingReach(Pose pose, Vector2 p, Vector2 size)
    {
        // Signed distance feathers the traced edge. Outside the wing the neck
        // and head have exactly zero displacement, even at full extension.
        var polygon = pose.wing;
        bool inside = false;
        float distance = float.PositiveInfinity;
        var a = Joint(polygon, polygon.Length - 2, size);
        for (int k = 0; k < polygon.Length; k += 2)
        {
            var b = Joint(polygon, k, size);
            if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x-a.x)*(p.y-a.y)/(b.y-a.y)+a.x)
                inside = !inside;
            distance = Mathf.Min(distance, SegmentDistance(p, a, b));
            a = b;
        }
        // Extend the influence a few pixels into transparent space to keep
        // silhouette vertices at the wingtips moving with the feathers.
        float weight = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-size.x*.055f, size.x*.015f, inside ? distance : -distance));
        return (p.y - size.y * pose.root * .01f) * weight;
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
            Pose joints = pose == 2 || layer == 0 ? null : poses[new Vector2Int(f.x, f.y)];
            var size = new Vector2(f.w, f.h);
            int columns = layer == 0 ? 1 : Mathf.Clamp((f.w + 3) / 4, 8, 32);
            int rows = layer == 0 ? 1 : Mathf.Clamp((f.h + 3) / 4, 10, 48);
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
                if (joints != null)
                {
                    Vector2 point = new Vector2(x, y);
                    if (pose == 1)
                    {
                        vertex.uv2 = PersonOffsets(joints, point, size);
                        // A step alternates regularly; gestures and quick strikes pause between repetitions.
                        vertex.uv3 = new Vector4(joints.motion == "step" ? 1 : joints.motion == "strike" ? 2 : 0, 0, 0, 0);
                    }
                    else vertex.uv2 = new Vector4(WingReach(joints, point, size), 0, 0, 0);
                }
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

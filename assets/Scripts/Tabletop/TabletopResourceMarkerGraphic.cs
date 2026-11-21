using UnityEngine;
using UnityEngine.UI;

public sealed class TabletopResourceMarkerGraphic : MaskableGraphic
{
    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var bounds = GetPixelAdjustedRect();
        var outerBL = new Vector2(bounds.xMin, bounds.yMin);
        var outerTL = new Vector2(bounds.xMin, bounds.yMax);
        var outerTR = new Vector2(bounds.xMax, bounds.yMax);
        var outerBR = new Vector2(bounds.xMax, bounds.yMin);

        // The top face sits towards the light. The lower two walls extend into the slot.
        var inset = new Vector2(bounds.width, bounds.height) * .13f;
        var lift = inset * .42f;
        var faceBL = outerBL + inset + lift;
        var faceTR = outerTR - inset + lift;
        var faceTL = new Vector2(faceBL.x, faceTR.y);
        var faceBR = new Vector2(faceTR.x, faceBL.y);

        var light = Color.Lerp(color, Color.white, .53f);
        var bright = Color.Lerp(color, Color.white, .26f);
        var mid = Color.Lerp(color, Color.black, .13f);
        var leftWall = Color.Lerp(color, Color.black, .48f);
        var lowerWall = Color.Lerp(color, Color.black, .64f);
        var edge = Color.Lerp(color, Color.black, .75f);
        Quad(outerBL, outerTL, faceTL, faceBL, edge, leftWall, mid, leftWall);
        Quad(outerTL, outerTR, faceTR, faceTL, mid, bright, light, bright);
        Quad(faceBR, faceTR, outerTR, outerBR, mid, light, bright, mid);
        Quad(outerBL, faceBL, faceBR, outerBR, edge, lowerWall, mid, leftWall);
        Quad(faceBL, faceTL, faceTR, faceBR, mid, bright, light, color);

        void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color ca, Color cb, Color cc, Color cd)
        {
            int index = mesh.currentVertCount;
            mesh.AddVert(a, ca, Vector2.zero);
            mesh.AddVert(b, cb, Vector2.zero);
            mesh.AddVert(c, cc, Vector2.zero);
            mesh.AddVert(d, cd, Vector2.zero);
            mesh.AddTriangle(index, index + 1, index + 2);
            mesh.AddTriangle(index, index + 2, index + 3);
        }
    }
}

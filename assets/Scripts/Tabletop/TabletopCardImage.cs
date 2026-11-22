using System;
using UnityEngine;
using UnityEngine.UI;

// Card sprites are created from the full source texture without an atlas.
public sealed class TabletopCardImage : Image
{
    public static bool IsCardAsset(string path) => path != null && path.StartsWith("Bga/cards/", StringComparison.Ordinal);

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        var bounds = rectTransform.rect;
        var displayedSprite = overrideSprite;
        if (preserveAspect && displayedSprite != null)
        {
            var source = displayedSprite.rect.size;
            var fitted = source * Mathf.Min(bounds.width / source.x, bounds.height / source.y);
            bounds.position += Vector2.Scale(bounds.size - fitted, rectTransform.pivot);
            bounds.size = fitted;
        }
        TabletopBoardSurface.PopulateRectangle(mesh, bounds, color);
    }
}

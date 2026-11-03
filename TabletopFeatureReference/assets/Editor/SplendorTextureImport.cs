using UnityEditor;
using UnityEngine;

namespace Splendor.EditorTools
{
    // Keep the aspect ratio of BGA's non-power-of-two card and token PNGs.
    public class SplendorTextureImport : AssetPostprocessor
    {
        public override uint GetVersion() { return 2; }

        private void OnPreprocessTexture()
        {
            if (assetPath.StartsWith("Assets/Branding/", System.StringComparison.OrdinalIgnoreCase))
            {
                var iconImporter = (TextureImporter)assetImporter;
                iconImporter.textureType = TextureImporterType.Default;
                iconImporter.npotScale = TextureImporterNPOTScale.None;
                iconImporter.maxTextureSize = 2048;
                iconImporter.mipmapEnabled = false;
                iconImporter.wrapMode = TextureWrapMode.Clamp;
                iconImporter.alphaIsTransparency = true;
                iconImporter.textureCompression = TextureImporterCompression.Uncompressed;
                return;
            }
            if (!assetPath.StartsWith("Assets/Resources/Splendor/", System.StringComparison.OrdinalIgnoreCase)) return;
            var importer = (TextureImporter)assetImporter;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.mipmapEnabled = false;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.alphaIsTransparency = assetPath.EndsWith(".png", System.StringComparison.OrdinalIgnoreCase);
        }
    }
}

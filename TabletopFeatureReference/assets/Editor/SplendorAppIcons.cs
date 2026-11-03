using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Splendor.EditorTools
{
    public static class SplendorAppIcons
    {
        private const string Directory = "Assets/Branding/";

        public static void Configure()
        {
            var icon = Load("AppIcon.png");
            var foreground = Load("AppIconForeground.png");
            var background = Load("AppIconBackground.png");
            foreach (var target in new[] { NamedBuildTarget.Unknown, NamedBuildTarget.Standalone })
            {
                var sizes = PlayerSettings.GetIconSizes(target, IconKind.Application);
                if (sizes.Length == 0) throw new Exception("No application icon slots for " + target.TargetName);
                PlayerSettings.SetIcons(target, sizes.Select(size => icon).ToArray(), IconKind.Application);
            }

            // Discover Android kinds through the shared API so the Windows-only
            // editor can still compile the project without Android extensions.
            foreach (var kind in PlayerSettings.GetSupportedIconKinds(NamedBuildTarget.Android))
            {
                var slots = PlayerSettings.GetPlatformIcons(NamedBuildTarget.Android, kind);
                foreach (var slot in slots)
                {
                    // Unity stores adaptive background first, foreground second.
                    if (slot.minLayerCount == 2) slot.SetTextures(new[] { background, foreground });
                    else slot.SetTexture(icon);
                }
                PlayerSettings.SetPlatformIcons(NamedBuildTarget.Android, kind, slots);
            }
        }

        public static void Validate()
        {
            var icon = Load("AppIcon.png");
            foreach (var target in new[] { NamedBuildTarget.Unknown, NamedBuildTarget.Standalone })
            {
                var textures = PlayerSettings.GetIcons(target, IconKind.Application);
                if (textures.Length == 0 || textures.Any(texture => texture != icon))
                    throw new Exception("Official Splendor icon is missing for " + target.TargetName);
            }

            var kinds = PlayerSettings.GetSupportedIconKinds(NamedBuildTarget.Android);
            if (EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android && kinds.Length < 3)
                throw new Exception("Android legacy, round and adaptive icon support is missing.");
            foreach (var kind in kinds)
                foreach (var slot in PlayerSettings.GetPlatformIcons(NamedBuildTarget.Android, kind))
                {
                    var expected = slot.minLayerCount == 2
                        ? new[] { Load("AppIconBackground.png"), Load("AppIconForeground.png") }
                        : new[] { icon };
                    if (!slot.GetTextures().SequenceEqual(expected))
                        throw new Exception("Official Splendor icon layers are missing: " + kind);
                }
            Debug.Log("SPLENDOR_APP_ICONS_OK: official logo, Windows/default icons and supported Android legacy/round/adaptive slots.");
        }

        private static Texture2D Load(string name)
        {
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(Directory + name);
            if (texture == null || texture.width != 1024 || texture.height != 1024)
                throw new Exception("Missing 1024x1024 app icon: " + Directory + name);
            return texture;
        }
    }
}

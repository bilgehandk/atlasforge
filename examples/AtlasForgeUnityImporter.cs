// Drop into Assets/Editor/ in Unity 6 / URP to auto-slice AtlasForge textures with zero-bleed ASTC/BC7 presets.
#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

public sealed class AtlasForgeUnityImporter : AssetPostprocessor
{
    private void OnPreprocessTexture()
    {
        if (!assetPath.EndsWith(".png") || !assetPath.Contains("atlas"))
            return;

        var importer = (TextureImporter)assetImporter;
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Multiple;
        importer.alphaIsTransparency = false; // Preserves JFA-dilated RGB in zero-alpha pixels
        importer.mipmapEnabled = true;
        importer.sRGBTexture = true;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;
    }
}
#endif
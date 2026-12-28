// Drop into Assets/Editor/ in Unity 6 / URP to auto-slice AtlasForge textures using sibling *.unity.atlas.json metadata.
#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEditor.U2D.Sprites;
using UnityEngine;

public sealed class AtlasForgeUnityImporter : AssetPostprocessor
{
    [Serializable] private sealed class AtlasMeta { public bool sRGBTexture = true; public SpriteEntry[] sprites; }
    [Serializable] private sealed class SpriteEntry { public string name; public RectData rect; public PivotData pivot; }
    [Serializable] private sealed class RectData { public float x, y, width, height; }
    [Serializable] private sealed class PivotData { public float x, y; }

    private void OnPreprocessTexture()
    {
        string jsonPath = Path.ChangeExtension(assetPath, ".unity.atlas.json");
        if (!File.Exists(jsonPath))
            return;

        var meta = JsonUtility.FromJson<AtlasMeta>(File.ReadAllText(jsonPath));

        var importer = (TextureImporter)assetImporter;
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Multiple;
        importer.alphaIsTransparency = false; // Preserves Voronoi-dilated RGB in A=0 pixels
        importer.mipmapEnabled = true;
        importer.sRGBTexture = meta != null ? meta.sRGBTexture : true;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;

        if (meta?.sprites == null || meta.sprites.Length == 0)
            return;

        var factory = new SpriteDataProviderFactories();
        factory.Init();
        var provider = factory.GetSpriteEditorDataProviderFromObject(importer);
        provider.InitSpriteEditorDataProvider();

        var existingByName = new System.Collections.Generic.Dictionary<string, GUID>();
        foreach (var existing in provider.GetSpriteRects())
            existingByName[existing.name] = existing.spriteID;

        var rects = new SpriteRect[meta.sprites.Length];
        for (int i = 0; i < meta.sprites.Length; i++)
        {
            var e = meta.sprites[i];
            rects[i] = new SpriteRect
            {
                name = e.name,
                rect = new Rect(e.rect.x, e.rect.y, e.rect.width, e.rect.height),
                alignment = SpriteAlignment.Custom,
                pivot = new Vector2(e.pivot.x, e.pivot.y),
                spriteID = existingByName.TryGetValue(e.name, out var prevId) ? prevId : GUID.Generate()
            };
        }

        provider.SetSpriteRects(rects);
        provider.Apply();
    }
}
#endif
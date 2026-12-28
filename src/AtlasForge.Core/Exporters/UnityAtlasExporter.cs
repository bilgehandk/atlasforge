using System.Text.Json;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;
using AtlasForge.Core.Processing;

namespace AtlasForge.Core.Exporters;

public sealed class UnityAtlasExporter : IAtlasExporter
{
    public string EngineName => "Unity";

    public IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result)
    {
        var files = new Dictionary<string, string>();

        foreach (var page in result.Pages)
        {
            var spriteEntries = new List<object>();

            foreach (var s in page.Sprites)
            {
                var mainBounds = s.CullingBounds ?? SpriteBoundsCalculator.CalculateForPackedSprite(s);
                spriteEntries.Add(BuildUnitySpriteEntry(s.Name, s.SpriteId, s, page.Height, s.AtlasPivotPixels, mainBounds));
                foreach (var alias in s.Aliases)
                {
                    var aliasBounds = alias.CullingBounds ?? SpriteBoundsCalculator.CalculateForAlias(alias);
                    spriteEntries.Add(BuildUnitySpriteEntry(
                        alias.Name, alias.SpriteId, s, page.Height, ExporterUtilities.ComputeAliasAtlasPivot(s, alias), aliasBounds));
                }
            }

            bool isSrgb = page.ColorSpace == AtlasColorSpace.Srgb && page.ResolvedChannelMode != AtlasChannelMode.LuminanceR8;
            var meta = new
            {
                texture = $"{result.AtlasName}_{page.PageIndex}.png",
                width = page.Width,
                height = page.Height,
                blockSize = result.Options.BlockSize,
                colorSpace = isSrgb ? "srgb" : "linear",
                sRGBTexture = isSrgb,
                channelMode = page.ResolvedChannelMode == AtlasChannelMode.LuminanceR8 ? "r8_luminance" : "rgba8",
                premultipliedAlpha = result.Options.PremultiplyAlpha,
                sprites = spriteEntries
            };

            files[$"{result.AtlasName}_{page.PageIndex}.unity.atlas.json"] =
                JsonSerializer.Serialize(meta, ExporterUtilities.JsonOptions);
        }

        files["AtlasForgeUnityImporter.cs"] = """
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
""";

        return files;
    }

    private static object BuildUnitySpriteEntry(
        string name, ulong spriteId, PackedSprite s, int pageHeight, Vec2 atlasPivot, SpriteCullingBounds bounds) =>
        new
        {
            spriteId,
            name,
            // Unity SpriteRect uses bottom-left Y origin; atlasPivot already accounts for IsRotated
            rect = new
            {
                x = s.AtlasRect.X,
                y = pageHeight - s.AtlasRect.Bottom,
                width = s.AtlasRect.Width,
                height = s.AtlasRect.Height
            },
            pivot = new
            {
                x = Math.Round(atlasPivot.X / Math.Max(1, s.AtlasRect.Width), 6),
                y = Math.Round(1.0 - (atlasPivot.Y / Math.Max(1, s.AtlasRect.Height)), 6)
            },
            rotated = s.IsRotated,
            cullingBounds = new
            {
                centerOffsetX = Math.Round(bounds.CenterOffsetPixels.X, 4),
                centerOffsetY = Math.Round(bounds.CenterOffsetPixels.Y, 4),
                billboardRadius = Math.Round(bounds.BillboardRadiusPixels, 4)
            },
            polygonHull = s.PolygonHull?.Vertices.Select(v => new
            {
                x = Math.Round(v.X, 2),
                y = Math.Round(s.AtlasRect.Height - v.Y, 2)
            })
        };
}

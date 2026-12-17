using System.Globalization;
using System.Text;
using System.Text.Json;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Exporters;

public sealed class JsonAtlasExporter : IAtlasExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string EngineName => "UniversalJson";

    public IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result)
    {
        var manifest = new
        {
            schema = "atlasforge/v1",
            atlasName = result.AtlasName,
            blockSize = result.Options.BlockSize,
            effectiveAlignment = result.Options.EffectiveAlignment,
            padding = result.Options.Padding,
            premultipliedAlpha = result.Options.PremultiplyAlpha,
            jfaAlphaDilation = result.Options.EnableJfaDilation,
            isolatedLinearMipmaps = result.Options.IsolatedPerSpriteMipmaps,
            recommendedCompressionCommands = new
            {
                ktx2UastcZstd = $"toktx --t2 --encode uastc --uastc_quality 3 --zcmp 18 --assign_oetf srgb {result.AtlasName}_0.ktx2 {result.AtlasName}_0.png",
                astc4x4 = $"astcenc -cs {result.AtlasName}_0.png {result.AtlasName}_0.astc 4x4 -thorough",
                bc7 = $"bc7enc -g {result.AtlasName}_0.png {result.AtlasName}_0.dds"
            },
            pages = result.Pages.Select(p => new
            {
                pageIndex = p.PageIndex,
                image = $"{result.AtlasName}_{p.PageIndex}.png",
                width = p.Width,
                height = p.Height,
                mipLevels = p.MipChain.Count,
                winningHeuristic = p.WinningHeuristic,
                areaUtilizationPercent = Math.Round(p.AreaUtilizationPercent, 2),
                sprites = p.Sprites.Select(s => new
                {
                    name = s.Name,
                    x = s.AtlasRect.X,
                    y = s.AtlasRect.Y,
                    width = s.AtlasRect.Width,
                    height = s.AtlasRect.Height,
                    slotX = s.SlotRect.X,
                    slotY = s.SlotRect.Y,
                    slotWidth = s.SlotRect.Width,
                    slotHeight = s.SlotRect.Height,
                    rotated = s.IsRotated,
                    originalWidth = s.OriginalWidth,
                    originalHeight = s.OriginalHeight,
                    trimX = s.TrimRect.X,
                    trimY = s.TrimRect.Y,
                    pivotX = Math.Round(s.PreservedPivotPixels.X, 4),
                    pivotY = Math.Round(s.PreservedPivotPixels.Y, 4),
                    uvMinX = Math.Round((double)s.AtlasRect.X / p.Width, 6),
                    uvMinY = Math.Round((double)s.AtlasRect.Y / p.Height, 6),
                    uvMaxX = Math.Round((double)s.AtlasRect.Right / p.Width, 6),
                    uvMaxY = Math.Round((double)s.AtlasRect.Bottom / p.Height, 6)
                })
            })
        };

        return new Dictionary<string, string>
        {
            [$"{result.AtlasName}.atlasforge.json"] = JsonSerializer.Serialize(manifest, JsonOptions)
        };
    }
}

public sealed class StrideAtlasExporter : IAtlasExporter
{
    public string EngineName => "Stride";

    public IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result)
    {
        var files = new Dictionary<string, string>();
        var inv = CultureInfo.InvariantCulture;

        foreach (var page in result.Pages)
        {
            var sb = new StringBuilder();
            sb.AppendLine("!SpriteSheet");
            sb.AppendLine($"Id: {Guid.NewGuid()}");
            sb.AppendLine("SerializedVersion: {Stride: 2.0.0.0}");
            sb.AppendLine("Type: Sprite2D");
            sb.AppendLine($"PremultiplyAlpha: {(result.Options.PremultiplyAlpha ? "true" : "false")}");
            sb.AppendLine($"GenerateMipmaps: {(result.Options.MipLevels > 1 ? "true" : "false")}");
            sb.AppendLine("Packing:");
            sb.AppendLine("    Enabled: false");
            sb.AppendLine("Sprites:");

            foreach (var s in page.Sprites)
            {
                sb.AppendLine($"    -   Source: !file {result.AtlasName}_{page.PageIndex}.png");
                sb.AppendLine($"        Name: {s.Name}");
                sb.AppendLine($"        TextureRegion: {{X: {s.AtlasRect.X}, Y: {s.AtlasRect.Y}, Width: {s.AtlasRect.Width}, Height: {s.AtlasRect.Height}}}");
                sb.AppendLine($"        Orientation: {(s.IsRotated ? "Rotated90" : "AsIs")}");
                sb.AppendLine($"        CenterFromMiddle: false");
                sb.AppendLine(string.Format(inv, "        Center: {{X: {0:F4}, Y: {1:F4}}}", s.PreservedPivotPixels.X, s.PreservedPivotPixels.Y));
            }

            files[$"{result.AtlasName}_{page.PageIndex}.sdsheet"] = sb.ToString();
        }

        return files;
    }
}

public sealed class UnityAtlasExporter : IAtlasExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string EngineName => "Unity";

    public IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result)
    {
        var files = new Dictionary<string, string>();

        foreach (var page in result.Pages)
        {
            var meta = new
            {
                texture = $"{result.AtlasName}_{page.PageIndex}.png",
                width = page.Width,
                height = page.Height,
                premultipliedAlpha = result.Options.PremultiplyAlpha,
                sprites = page.Sprites.Select(s => new
                {
                    name = s.Name,
                    // Unity SpriteMetaData uses bottom-left Y origin
                    rect = new { x = s.AtlasRect.X, y = page.Height - s.AtlasRect.Bottom, width = s.AtlasRect.Width, height = s.AtlasRect.Height },
                    pivot = new
                    {
                        x = Math.Round(s.PreservedPivotPixels.X / Math.Max(1, s.AtlasRect.Width), 6),
                        y = Math.Round(1.0 - (s.PreservedPivotPixels.Y / Math.Max(1, s.AtlasRect.Height)), 6)
                    },
                    rotated = s.IsRotated
                })
            };

            files[$"{result.AtlasName}_{page.PageIndex}.unity.atlas.json"] = JsonSerializer.Serialize(meta, JsonOptions);
        }

        files["AtlasForgeUnityImporter.cs"] = """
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
""";

        return files;
    }
}

public sealed class GodotAtlasExporter : IAtlasExporter
{
    public string EngineName => "Godot4";

    public IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result)
    {
        var files = new Dictionary<string, string>();

        foreach (var page in result.Pages)
        {
            string texPath = $"res://atlases/{result.AtlasName}_{page.PageIndex}.png";
            foreach (var s in page.Sprites)
            {
                var sb = new StringBuilder();
                sb.AppendLine("[gd_resource type=\"AtlasTexture\" load_steps=2 format=3]");
                sb.AppendLine();
                sb.AppendLine($"[ext_resource type=\"Texture2D\" path=\"{texPath}\" id=\"1\"]");
                sb.AppendLine();
                sb.AppendLine("[resource]");
                sb.AppendLine("atlas = ExtResource(\"1\")");
                sb.AppendLine($"region = Rect2({s.AtlasRect.X}, {s.AtlasRect.Y}, {s.AtlasRect.Width}, {s.AtlasRect.Height})");
                sb.AppendLine($"margin = Rect2({s.TrimRect.X}, {s.TrimRect.Y}, {s.OriginalWidth - s.TrimRect.Width}, {s.OriginalHeight - s.TrimRect.Height})");
                sb.AppendLine("filter_clip = true");
                files[$"godot/{s.Name}.tres"] = sb.ToString();
            }
        }

        return files;
    }
}

public sealed class UnrealPaper2DExporter : IAtlasExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string EngineName => "UnrealPaper2D";

    public IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result)
    {
        var files = new Dictionary<string, string>();

        foreach (var page in result.Pages)
        {
            var frames = page.Sprites.ToDictionary(
                s => s.Name,
                s => new
                {
                    frame = new { x = s.AtlasRect.X, y = s.AtlasRect.Y, w = s.AtlasRect.Width, h = s.AtlasRect.Height },
                    rotated = s.IsRotated,
                    trimmed = s.TrimRect.Width != s.OriginalWidth || s.TrimRect.Height != s.OriginalHeight,
                    spriteSourceSize = new { x = s.TrimRect.X, y = s.TrimRect.Y, w = s.TrimRect.Width, h = s.TrimRect.Height },
                    sourceSize = new { w = s.OriginalWidth, h = s.OriginalHeight },
                    pivot = new
                    {
                        x = Math.Round(s.PreservedPivotPixels.X / Math.Max(1, s.AtlasRect.Width), 6),
                        y = Math.Round(s.PreservedPivotPixels.Y / Math.Max(1, s.AtlasRect.Height), 6)
                    }
                });

            var doc = new
            {
                frames,
                meta = new
                {
                    app = "AtlasForge",
                    version = "1.0",
                    image = $"{result.AtlasName}_{page.PageIndex}.png",
                    format = "RGBA8888",
                    size = new { w = page.Width, h = page.Height },
                    scale = "1"
                }
            };

            files[$"{result.AtlasName}_{page.PageIndex}.paper2dsprites"] = JsonSerializer.Serialize(doc, JsonOptions);
        }

        return files;
    }
}

using System.Text.Json;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Exporters;

public sealed class UnrealPaper2DExporter : IAtlasExporter
{
    public string EngineName => "UnrealPaper2D";

    public IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result)
    {
        var files = new Dictionary<string, string>();

        foreach (var page in result.Pages)
        {
            var frames = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var s in page.Sprites)
            {
                frames[s.Name] = BuildFrame(s, s.TrimRect, s.OriginalWidth, s.OriginalHeight, s.AtlasPivotPixels);
                foreach (var alias in s.Aliases)
                {
                    var aliasAtlasPivot = s.IsRotated
                        ? new Vec2(s.TrimRect.Height - alias.PreservedPivotPixels.Y, alias.PreservedPivotPixels.X)
                        : alias.PreservedPivotPixels;
                    frames[alias.Name] = BuildFrame(s, alias.TrimRect, alias.OriginalWidth, alias.OriginalHeight, aliasAtlasPivot);
                }
            }

            var doc = new
            {
                frames,
                meta = new
                {
                    app = "AtlasForge",
                    version = "2.0",
                    image = $"{result.AtlasName}_{page.PageIndex}.png",
                    format = "RGBA8888",
                    size = new { w = page.Width, h = page.Height },
                    scale = "1"
                }
            };

            files[$"{result.AtlasName}_{page.PageIndex}.paper2dsprites"] =
                JsonSerializer.Serialize(doc, ExporterUtilities.JsonOptions);
        }

        return files;
    }

    private static object BuildFrame(PackedSprite s, IntRect trimRect, int origW, int origH, Vec2 atlasPivot) =>
        new
        {
            frame = new { x = s.AtlasRect.X, y = s.AtlasRect.Y, w = s.AtlasRect.Width, h = s.AtlasRect.Height },
            rotated = s.IsRotated,
            trimmed = trimRect.Width != origW || trimRect.Height != origH,
            spriteSourceSize = new { x = trimRect.X, y = trimRect.Y, w = trimRect.Width, h = trimRect.Height },
            sourceSize = new { w = origW, h = origH },
            pivot = new
            {
                x = Math.Round(atlasPivot.X / Math.Max(1, s.AtlasRect.Width), 6),
                y = Math.Round(atlasPivot.Y / Math.Max(1, s.AtlasRect.Height), 6)
            }
        };
}

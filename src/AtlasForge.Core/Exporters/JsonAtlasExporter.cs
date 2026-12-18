using System.Text.Json;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Exporters;

public sealed class JsonAtlasExporter : IAtlasExporter
{
    public string EngineName => "UniversalJson";

    public IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result)
    {
        var manifest = new
        {
            schema = "atlasforge/v2",
            atlasName = result.AtlasName,
            blockSize = result.Options.BlockSize,
            effectiveAlignment = result.Options.EffectiveAlignment,
            padding = result.Options.Padding,
            premultipliedAlpha = result.Options.PremultiplyAlpha,
            voronoiAlphaDilation = result.Options.EnableAlphaDilation,
            isolatedLinearMipmaps = result.Options.IsolatedPerSpriteMipmaps,
            inputSpriteCount = result.InputSpriteCount,
            deduplicatedAliasCount = result.DeduplicatedAliasCount,
            pages = result.Pages.Select(p =>
            {
                string stem = $"{result.AtlasName}_{p.PageIndex}";
                int astcBlock = Math.Max(4, result.Options.BlockSize);
                string blockDim = $"{astcBlock}x{astcBlock}";
                return new
                {
                    pageIndex = p.PageIndex,
                    image = $"{stem}.png",
                    mipImages = Enumerable.Range(0, p.MipChain.Count).Select(m => m == 0 ? $"{stem}.png" : $"{stem}_mip{m}.png").ToArray(),
                    width = p.Width,
                    height = p.Height,
                    mipLevels = p.MipChain.Count,
                    winningStrategy = p.WinningStrategy,
                    spriteAreaUtilizationPercent = p.SpriteAreaUtilizationPercent,
                    slotAreaUtilizationPercent = p.SlotAreaUtilizationPercent,
                    compressionCommands = new
                    {
                        ktx2UastcZstd = $"toktx --t2 --encode uastc --uastc_quality 3 --zcmp 18 --assign_oetf srgb {stem}.ktx2 {stem}.png",
                        basisuUastc = $"basisu -uastc -uastc_level 3 -ktx2 -ktx2_zstd_level 18 -file {stem}.png -output_file {stem}.ktx2",
                        astc = $"astcenc -cs {stem}.png {stem}.astc {blockDim} -thorough",
                        bc7 = $"bc7enc -g {stem}.png {stem}.dds"
                    },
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
                        atlasPivotX = Math.Round(s.AtlasPivotPixels.X, 4),
                        atlasPivotY = Math.Round(s.AtlasPivotPixels.Y, 4),
                        overdrawReductionPercent = s.PolygonHull?.OverdrawReductionPercent ?? 0.0,
                        polygonHull = s.PolygonHull?.Vertices.Select(v => new { x = Math.Round(v.X, 2), y = Math.Round(v.Y, 2) }),
                        aliases = s.Aliases.Select(a => new
                        {
                            name = a.Name,
                            originalWidth = a.OriginalWidth,
                            originalHeight = a.OriginalHeight,
                            trimX = a.TrimRect.X,
                            trimY = a.TrimRect.Y,
                            pivotX = Math.Round(a.PreservedPivotPixels.X, 4),
                            pivotY = Math.Round(a.PreservedPivotPixels.Y, 4)
                        })
                    })
                };
            })
        };

        return new Dictionary<string, string>
        {
            [$"{result.AtlasName}.atlasforge.json"] = JsonSerializer.Serialize(manifest, ExporterUtilities.JsonOptions)
        };
    }
}

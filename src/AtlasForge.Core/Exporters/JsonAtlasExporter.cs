using System.Text.Json;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;
using AtlasForge.Core.Processing;

namespace AtlasForge.Core.Exporters;

public sealed class JsonAtlasExporter : IAtlasExporter
{
    public string EngineName => "UniversalJson";

    public IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result)
    {
        bool isLinear = result.Options.ColorSpace == AtlasColorSpace.Linear;
        string colorSpaceLabel = isLinear ? "linear" : "srgb";

        var manifest = new
        {
            schema = "atlasforge/v3",
            atlasName = result.AtlasName,
            colorSpace = colorSpaceLabel,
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
                bool isLuminanceR8 = p.ResolvedChannelMode == AtlasChannelMode.LuminanceR8;
                bool pageLinear = isLuminanceR8 || p.ColorSpace == AtlasColorSpace.Linear;

                string ktx2Cmd = isLuminanceR8
                    ? $"ktx create --format R8_UNORM --assign-tf linear --swizzle rrr1 --encode uastc --zstd 18 {stem}.png {stem}.ktx2"
                    : pageLinear
                        ? $"ktx create --format R8G8B8A8_UNORM --assign-tf linear --encode uastc --zstd 18 {stem}.png {stem}.ktx2"
                        : $"ktx create --format R8G8B8A8_SRGB --encode uastc --zstd 18 {stem}.png {stem}.ktx2";

                string basisuCmd = pageLinear
                    ? $"basisu -uastc -uastc_level 3 -linear -ktx2 -ktx2_zstd_level 18 -file {stem}.png -output_file {stem}.ktx2"
                    : $"basisu -uastc -uastc_level 3 -ktx2 -ktx2_zstd_level 18 -file {stem}.png -output_file {stem}.ktx2";

                string astcMode = pageLinear ? "-cl" : "-cs";
                string bc7Cmd = pageLinear
                    ? $"bc7enc {stem}.png {stem}.dds"
                    : $"bc7enc -g {stem}.png {stem}.dds";

                return new
                {
                    pageIndex = p.PageIndex,
                    image = $"{stem}.png",
                    ktx2 = $"{stem}.ktx2",
                    colorSpace = pageLinear ? "linear" : "srgb",
                    channelMode = isLuminanceR8 ? "r8_luminance" : "rgba8",
                    ktxSwizzle = isLuminanceR8 ? "rrr1" : null,
                    mipImages = Enumerable.Range(0, p.MipChain.Count).Select(m => m == 0 ? $"{stem}.png" : $"{stem}_mip{m}.png").ToArray(),
                    width = p.Width,
                    height = p.Height,
                    mipLevels = p.MipChain.Count,
                    winningStrategy = p.WinningStrategy,
                    spriteAreaUtilizationPercent = p.SpriteAreaUtilizationPercent,
                    slotAreaUtilizationPercent = p.SlotAreaUtilizationPercent,
                    compressionCommands = new
                    {
                        ktx2UastcZstd = ktx2Cmd,
                        basisuUastc = basisuCmd,
                        astc = $"astcenc {astcMode} {stem}.png {stem}.astc {blockDim} -thorough",
                        bc7 = bc7Cmd
                    },
                    sprites = p.Sprites.Select(s =>
                    {
                        var bounds = s.CullingBounds ?? SpriteBoundsCalculator.CalculateForPackedSprite(s);
                        return new
                        {
                            spriteId = s.SpriteId,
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
                            cullingBounds = FormatBounds(bounds),
                            overdrawReductionPercent = s.PolygonHull?.OverdrawReductionPercent ?? 0.0,
                            polygonHull = s.PolygonHull?.Vertices.Select(v => new { x = Math.Round(v.X, 2), y = Math.Round(v.Y, 2) }),
                            aliases = s.Aliases.Select(a =>
                            {
                                var aliasBounds = a.CullingBounds ?? SpriteBoundsCalculator.CalculateForAlias(a);
                                return new
                                {
                                    spriteId = a.SpriteId,
                                    name = a.Name,
                                    originalWidth = a.OriginalWidth,
                                    originalHeight = a.OriginalHeight,
                                    trimX = a.TrimRect.X,
                                    trimY = a.TrimRect.Y,
                                    pivotX = Math.Round(a.PreservedPivotPixels.X, 4),
                                    pivotY = Math.Round(a.PreservedPivotPixels.Y, 4),
                                    cullingBounds = FormatBounds(aliasBounds)
                                };
                            })
                        };
                    })
                };
            })
        };

        return new Dictionary<string, string>
        {
            [$"{result.AtlasName}.atlasforge.json"] = JsonSerializer.Serialize(manifest, ExporterUtilities.JsonOptions)
        };
    }

    private static object FormatBounds(SpriteCullingBounds b) => new
    {
        centerOffsetX = Math.Round(b.CenterOffsetPixels.X, 4),
        centerOffsetY = Math.Round(b.CenterOffsetPixels.Y, 4),
        centerOffsetNormX = Math.Round(b.CenterOffsetNormalized.X, 6),
        centerOffsetNormY = Math.Round(b.CenterOffsetNormalized.Y, 6),
        localMinX = Math.Round(b.LocalMinPixels.X, 4),
        localMinY = Math.Round(b.LocalMinPixels.Y, 4),
        localMaxX = Math.Round(b.LocalMaxPixels.X, 4),
        localMaxY = Math.Round(b.LocalMaxPixels.Y, 4),
        billboardRadius = Math.Round(b.BillboardRadiusPixels, 4)
    };
}

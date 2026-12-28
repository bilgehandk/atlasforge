using System.Globalization;
using System.Text;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;
using AtlasForge.Core.Processing;

namespace AtlasForge.Core.Exporters;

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
            var stableId = ExporterUtilities.CreateDeterministicGuid($"atlasforge:stride:{result.AtlasName}:{page.PageIndex}");
            bool isSrgb = page.ColorSpace == AtlasColorSpace.Srgb && page.ResolvedChannelMode != AtlasChannelMode.LuminanceR8;

            sb.AppendLine("!SpriteSheet");
            sb.AppendLine($"Id: {stableId}");
            sb.AppendLine("SerializedVersion: {Stride: 2.0.0.0}");
            sb.AppendLine("Type: Sprite2D");
            sb.AppendLine($"ColorSpace: {(isSrgb ? "sRGB" : "Linear")}");
            sb.AppendLine($"PremultiplyAlpha: {(result.Options.PremultiplyAlpha ? "true" : "false")}");
            sb.AppendLine($"GenerateMipmaps: {(result.Options.MipLevels > 1 ? "true" : "false")}");
            sb.AppendLine("Packing:");
            sb.AppendLine("    Enabled: false");
            sb.AppendLine("Sprites:");

            foreach (var s in page.Sprites)
            {
                var mainBounds = s.CullingBounds ?? SpriteBoundsCalculator.CalculateForPackedSprite(s);
                AppendSpriteYaml(sb, inv, $"{result.AtlasName}_{page.PageIndex}.png", s.Name, s, s.PreservedPivotPixels, mainBounds);
                foreach (var alias in s.Aliases)
                {
                    var aliasBounds = alias.CullingBounds ?? SpriteBoundsCalculator.CalculateForAlias(alias);
                    AppendSpriteYaml(sb, inv, $"{result.AtlasName}_{page.PageIndex}.png", alias.Name, s, alias.PreservedPivotPixels, aliasBounds);
                }
            }

            files[$"{result.AtlasName}_{page.PageIndex}.sdsheet"] = sb.ToString();
        }

        return files;
    }

    private static void AppendSpriteYaml(
        StringBuilder sb,
        CultureInfo inv,
        string imageFile,
        string name,
        PackedSprite s,
        Vec2 unrotatedPivot,
        SpriteCullingBounds bounds)
    {
        sb.AppendLine($"    -   Source: !file {imageFile}");
        sb.AppendLine($"        Name: {name}");
        sb.AppendLine($"        TextureRegion: {{X: {s.AtlasRect.X}, Y: {s.AtlasRect.Y}, Width: {s.AtlasRect.Width}, Height: {s.AtlasRect.Height}}}");
        sb.AppendLine($"        Orientation: {(s.IsRotated ? "Rotated90" : "AsIs")}");
        sb.AppendLine("        CenterFromMiddle: false");
        // Stride Sprite.Center is defined in unrotated source-region pixel space (see SpriteRenderFeature.cs & stride#4490)
        sb.AppendLine(string.Format(inv, "        Center: {{X: {0:F4}, Y: {1:F4}}}", unrotatedPivot.X, unrotatedPivot.Y));
        sb.AppendLine(string.Format(
            inv,
            "        # CullingBounds (Y-up px): CenterOffset=({0:F2}, {1:F2}), LocalAABB=[({2:F2},{3:F2})..({4:F2},{5:F2})], BillboardRadius={6:F2}",
            bounds.CenterOffsetPixels.X,
            bounds.CenterOffsetPixels.Y,
            bounds.LocalMinPixels.X,
            bounds.LocalMinPixels.Y,
            bounds.LocalMaxPixels.X,
            bounds.LocalMaxPixels.Y,
            bounds.BillboardRadiusPixels));
    }
}

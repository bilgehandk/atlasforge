using System.Globalization;
using System.Text;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;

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

            sb.AppendLine("!SpriteSheet");
            sb.AppendLine($"Id: {stableId}");
            sb.AppendLine("SerializedVersion: {Stride: 2.0.0.0}");
            sb.AppendLine("Type: Sprite2D");
            sb.AppendLine($"PremultiplyAlpha: {(result.Options.PremultiplyAlpha ? "true" : "false")}");
            sb.AppendLine($"GenerateMipmaps: {(result.Options.MipLevels > 1 ? "true" : "false")}");
            sb.AppendLine("Packing:");
            sb.AppendLine("    Enabled: false");
            sb.AppendLine("Sprites:");

            foreach (var s in page.Sprites)
            {
                AppendSpriteYaml(sb, inv, $"{result.AtlasName}_{page.PageIndex}.png", s.Name, s, s.PreservedPivotPixels);
                foreach (var alias in s.Aliases)
                    AppendSpriteYaml(sb, inv, $"{result.AtlasName}_{page.PageIndex}.png", alias.Name, s, alias.PreservedPivotPixels);
            }

            files[$"{result.AtlasName}_{page.PageIndex}.sdsheet"] = sb.ToString();
        }

        return files;
    }

    private static void AppendSpriteYaml(
        StringBuilder sb, CultureInfo inv, string imageFile, string name, PackedSprite s, Vec2 unrotatedPivot)
    {
        sb.AppendLine($"    -   Source: !file {imageFile}");
        sb.AppendLine($"        Name: {name}");
        sb.AppendLine($"        TextureRegion: {{X: {s.AtlasRect.X}, Y: {s.AtlasRect.Y}, Width: {s.AtlasRect.Width}, Height: {s.AtlasRect.Height}}}");
        sb.AppendLine($"        Orientation: {(s.IsRotated ? "Rotated90" : "AsIs")}");
        sb.AppendLine("        CenterFromMiddle: false");
        // Stride Sprite.Center is defined in unrotated source-region pixel space (see SpriteRenderFeature.cs)
        sb.AppendLine(string.Format(inv, "        Center: {{X: {0:F4}, Y: {1:F4}}}", unrotatedPivot.X, unrotatedPivot.Y));
    }
}

using System.Text;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Exporters;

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
                files[$"godot/{s.Name}.tres"] = BuildTres(texPath, s, s.TrimRect, s.OriginalWidth, s.OriginalHeight);
                foreach (var alias in s.Aliases)
                    files[$"godot/{alias.Name}.tres"] = BuildTres(texPath, s, alias.TrimRect, alias.OriginalWidth, alias.OriginalHeight);
            }
        }

        return files;
    }

    private static string BuildTres(string texPath, PackedSprite s, IntRect trimRect, int origW, int origH)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[gd_resource type=\"AtlasTexture\" load_steps=2 format=3]");
        sb.AppendLine();
        sb.AppendLine($"[ext_resource type=\"Texture2D\" path=\"{texPath}\" id=\"1\"]");
        sb.AppendLine();
        sb.AppendLine("[resource]");
        sb.AppendLine("atlas = ExtResource(\"1\")");
        sb.AppendLine($"region = Rect2({s.AtlasRect.X}, {s.AtlasRect.Y}, {s.AtlasRect.Width}, {s.AtlasRect.Height})");
        sb.AppendLine($"margin = Rect2({trimRect.X}, {trimRect.Y}, {origW - trimRect.Width}, {origH - trimRect.Height})");
        sb.AppendLine("filter_clip = true");
        // Note: Godot AtlasTexture does not support 90-degree UV rotation natively; export metadata comment for importers.
        if (s.IsRotated)
            sb.AppendLine("; atlasforge_rotated_90_cw = true (pack with AllowRotation=false for raw Godot AtlasTexture)");
        return sb.ToString();
    }
}

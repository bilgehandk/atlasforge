using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Exporters;

internal static class ExporterUtilities
{
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static Vec2 ComputeAliasAtlasPivot(PackedSprite sprite, SpriteAlias alias) =>
        sprite.IsRotated
            ? new Vec2(sprite.TrimRect.Height - alias.PreservedPivotPixels.Y, alias.PreservedPivotPixels.X)
            : alias.PreservedPivotPixels;

    /// <summary>
    /// Creates a deterministic RFC 4122 v5-style GUID from a stable key string so builds are 100% reproducible.
    /// </summary>
    public static Guid CreateDeterministicGuid(string key)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}

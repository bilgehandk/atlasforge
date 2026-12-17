using AtlasForge.Core.Imaging;

namespace AtlasForge.Core.Models;

public enum MipFilter
{
    Box,
    Lanczos2
}

public enum CompressionTarget
{
    Rgba8Uncompressed,
    Bc7,
    Astc4x4,
    Astc6x6,
    Astc8x8,
    BasisUastcZstd,
    BasisEtc1sZstd
}

public readonly record struct IntRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public int Area => Width * Height;
}

public readonly record struct Vec2(float X, float Y);

public sealed class AtlasOptions
{
    public string AtlasName { get; init; } = "atlas";
    public int MaxPageSize { get; init; } = 2048;
    public bool PowerOfTwo { get; init; } = true;
    public int Padding { get; init; } = 4;
    /// <summary>
    /// GPU compression block size (4 for BC7/ASTC4x4/ETC2/UASTC, 6 for ASTC6x6, 8 for ASTC8x8, 1 to disable).
    /// </summary>
    public int BlockSize { get; init; } = 4;
    public bool EnableTrimming { get; init; } = true;
    public byte TrimAlphaThreshold { get; init; } = 1;
    public bool AllowRotation { get; init; } = true;
    public bool EnableJfaDilation { get; init; } = true;
    public bool PremultiplyAlpha { get; init; } = true;
    public int MipLevels { get; init; } = 3;
    public MipFilter MipFilter { get; init; } = MipFilter.Lanczos2;
    public bool IsolatedPerSpriteMipmaps { get; init; } = true;
    public bool LinearSpaceMipmaps { get; init; } = true;
    public bool SimpleEdgeExtrudeFallback { get; init; } = false;

    /// <summary>
    /// Effective pixel-grid alignment combining GPU block footprint and isolated mipmap alignment.
    /// </summary>
    public int EffectiveAlignment
    {
        get
        {
            int block = Math.Max(1, BlockSize);
            if (!IsolatedPerSpriteMipmaps || MipLevels <= 1)
                return block;
            int mipAlign = 1 << Math.Min(MipLevels - 1, 4);
            return Lcm(block, mipAlign);
        }
    }

    private static int Lcm(int a, int b) => (a / Gcd(a, b)) * b;

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            int t = a % b;
            a = b;
            b = t;
        }
        return a;
    }
}

public sealed record SpriteInput(string Name, RgbaImage Image, Vec2 PivotNormalized)
{
    public SpriteInput(string name, RgbaImage image)
        : this(name, image, new Vec2(0.5f, 0.5f))
    {
    }
}

public sealed record TrimmedSprite(
    string Name,
    RgbaImage Image,
    int OriginalWidth,
    int OriginalHeight,
    IntRect TrimRect,
    Vec2 PreservedPivotPixels);

public sealed record PackedSprite(
    string Name,
    IntRect AtlasRect,
    IntRect SlotRect,
    bool IsRotated,
    int OriginalWidth,
    int OriginalHeight,
    IntRect TrimRect,
    Vec2 PreservedPivotPixels);

public sealed class AtlasPage
{
    public int PageIndex { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public required RgbaImage Image { get; init; }
    public required IReadOnlyList<RgbaImage> MipChain { get; init; }
    public required IReadOnlyList<PackedSprite> Sprites { get; init; }
    public string WinningHeuristic { get; init; } = "";
    public double AreaUtilizationPercent { get; init; }
}

public sealed record CompressionEstimate(
    CompressionTarget Target,
    string Label,
    double BitsPerPixel,
    double VramMegabytes,
    double EstimatedDiskKilobytes,
    double BandwidthMbPerSecAt60Fps);

public sealed record QualityReport(
    string PipelineName,
    int PageCount,
    int TotalAtlasPixels,
    double AreaUtilizationPercent,
    double BuildTimeMs,
    double BlockCompressedPsnrDb,
    double BlockCompressedSsim,
    double CrossSpriteBlockBleedMse,
    int CrossContaminatedBlocks,
    double AlphaFringeHaloMse,
    double Mip1BleedMse,
    double Mip2BleedMse,
    IReadOnlyList<CompressionEstimate> CompressionEstimates);

public sealed record AtlasBuildResult(
    string AtlasName,
    AtlasOptions Options,
    IReadOnlyList<AtlasPage> Pages,
    double BuildTimeMs);

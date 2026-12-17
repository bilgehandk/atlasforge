using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Abstractions;

public interface ISpriteTrimmer
{
    TrimmedSprite Trim(SpriteInput input, AtlasOptions options);
}

public interface IAlphaDilator
{
    RgbaImage Dilate(RgbaImage source, int maxRadius = int.MaxValue);
}

public interface IBinPacker
{
    IReadOnlyList<PackedPageLayout> Pack(IReadOnlyList<TrimmedSprite> sprites, AtlasOptions options);
}

public sealed record PackedPageLayout(
    int Width,
    int Height,
    string WinningHeuristic,
    double AreaUtilizationPercent,
    IReadOnlyList<PackedSprite> Sprites);

public interface IMipmapGenerator
{
    IReadOnlyList<RgbaImage> GenerateMipChain(
        AtlasPage basePage,
        IReadOnlyDictionary<string, TrimmedSprite> sourceLookup,
        AtlasOptions options);
}

public interface IQualityProfiler
{
    QualityReport Profile(
        string pipelineName,
        AtlasBuildResult buildResult,
        IReadOnlyDictionary<string, TrimmedSprite> sourceLookup,
        int simulatedBlockSize = 4);
}

public interface IAtlasExporter
{
    string EngineName { get; }
    IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result);
}

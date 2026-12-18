using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Abstractions;

public interface ISpriteTrimmer
{
    TrimmedSprite Trim(SpriteInput input, AtlasOptions options);
}

public interface ISpriteDeduplicator
{
    IReadOnlyList<TrimmedSprite> Deduplicate(IReadOnlyList<TrimmedSprite> sprites, AtlasOptions options, out int duplicateCount);
}

public interface IPolygonHullGenerator
{
    PolygonHullResult Generate(RgbaImage spriteImage, byte alphaThreshold = 1, int maxVertices = 8);
}

public interface IAlphaDilator
{
    RgbaImage Dilate(RgbaImage source);
}

public interface IBinPacker
{
    IReadOnlyList<PackedPageLayout> Pack(IReadOnlyList<TrimmedSprite> sprites, AtlasOptions options);
}

public interface IMipmapGenerator
{
    IReadOnlyList<RgbaImage> GenerateMipChain(AtlasPage basePage, AtlasOptions options);
}

public interface IQualityProfiler
{
    QualityReport Profile(string pipelineName, AtlasBuildResult buildResult, int simulatedBlockSize = 4);
}

public interface IAtlasExporter
{
    string EngineName { get; }
    IReadOnlyDictionary<string, string> ExportFiles(AtlasBuildResult result);
}

using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Processing;

namespace AtlasForge.Core.Pipeline;

/// <summary>
/// Composition root helpers for wiring <see cref="AtlasPipeline"/> without coupling the pipeline itself to concrete stages.
/// </summary>
public static class AtlasPipelineFactory
{
    /// <summary>
    /// Default production pipeline using Felzenszwalb-Huttenlocher O(N) Exact Voronoi EDT.
    /// </summary>
    public static AtlasPipeline CreateDefault()
    {
        IAlphaDilator dilator = new ExactVoronoiDilator(seedAlphaThreshold: 1);
        return CreateWithDilator(dilator);
    }

    /// <summary>
    /// Reference pipeline using GPU-style Jump Flooding Algorithm (JFA+1) for CPU speed comparison.
    /// </summary>
    public static AtlasPipeline CreateWithJfa()
    {
        IAlphaDilator dilator = new JumpFloodingDilator();
        return CreateWithDilator(dilator);
    }

    public static AtlasPipeline CreateWithDilator(IAlphaDilator dilator)
    {
        return new AtlasPipeline(
            new AlphaThresholdTrimmer(),
            new Sha256SpriteDeduplicator(),
            new AndrewMonotoneHullGenerator(),
            dilator,
            new MaxRectsBinPacker(),
            new LinearPmaMipmapGenerator(dilator));
    }
}

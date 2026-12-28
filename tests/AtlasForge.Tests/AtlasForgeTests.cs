using AtlasForge.Core.Exporters;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;
using AtlasForge.Core.Pipeline;
using AtlasForge.Core.Processing;
using AtlasForge.Core.Profiling;
using Xunit;

namespace AtlasForge.Tests;

public class AtlasForgeTests
{
    [Fact]
    public void AlphaThresholdTrimmer_StripsMarginsAndPreservesExactPivot()
    {
        var img = new RgbaImage(20, 20);
        for (int y = 6; y < 16; y++)
            for (int x = 4; x < 12; x++)
                img.SetPixel(x, y, 200, 100, 50, 255);

        var input = new SpriteInput("hero", img, new Vec2(0.5f, 1.0f));
        var trimmed = new AlphaThresholdTrimmer().Trim(input, new AtlasOptions { EnableTrimming = true });

        Assert.Equal(new IntRect(4, 6, 8, 10), trimmed.TrimRect);
        Assert.Equal(6f, trimmed.PreservedPivotPixels.X, 4);
        Assert.Equal(14f, trimmed.PreservedPivotPixels.Y, 4);
    }

    [Fact]
    public void ExactVoronoiDilator_MatchesExactEuclideanNearestSeedAndKeepsAlphaZero()
    {
        var img = new RgbaImage(16, 12);
        img.SetPixel(2, 2, 255, 0, 0, 255);
        img.SetPixel(13, 9, 0, 0, 255, 255);

        var dilated = new ExactVoronoiDilator(seedAlphaThreshold: 128).Dilate(img);

        Assert.Equal((255, 0, 0, 0), dilated.GetPixel(3, 2));
        Assert.Equal((0, 0, 255, 0), dilated.GetPixel(12, 9));
        Assert.Equal((255, 0, 0, 255), dilated.GetPixel(2, 2));
        Assert.Equal((0, 0, 255, 255), dilated.GetPixel(13, 9));
    }

    [Fact]
    public void ExactVoronoiDilator_IgnoresDarkenedLowAlphaEdgePixelsWhenOpaqueSeedsExist()
    {
        var img = new RgbaImage(8, 8);
        img.SetPixel(3, 3, 255, 100, 50, 255); // Opaque bright core
        img.SetPixel(4, 3, 10, 5, 2, 12);      // Dark faint antialiased fringe

        var dilated = new ExactVoronoiDilator(seedAlphaThreshold: 128).Dilate(img);

        // Transparent pixel at (5, 3) should inherit the opaque core RGB, NOT the darkened A=12 fringe
        Assert.Equal((255, 100, 50, 0), dilated.GetPixel(5, 3));
    }

    [Fact]
    public void Sha256SpriteDeduplicator_CollapsesIdenticalSpritesAndPreservesAliasesAndPivots()
    {
        var a = new RgbaImage(16, 16);
        var b = new RgbaImage(16, 16);
        for (int y = 2; y < 14; y++)
            for (int x = 2; x < 14; x++)
            {
                a.SetPixel(x, y, 220, 80, 120, 255);
                b.SetPixel(x, y, 220, 80, 120, 255);
            }

        var pipeline = AtlasPipelineFactory.CreateDefault();
        var result = pipeline.Build(
            [new SpriteInput("walk_0", a, new Vec2(0.5f, 1.0f)), new SpriteInput("walk_2", b, new Vec2(0.5f, 0.5f))],
            new AtlasOptions { EnableDeduplication = true });

        Assert.Equal(2, result.InputSpriteCount);
        Assert.Equal(1, result.DeduplicatedAliasCount);
        Assert.Single(result.Pages[0].Sprites);
        Assert.Single(result.Pages[0].Sprites[0].Aliases);
        Assert.Equal("walk_2", result.Pages[0].Sprites[0].Aliases[0].Name);
    }

    [Fact]
    public void AndrewMonotoneHullGenerator_ReducesOverdrawOnDiamondSilhouette()
    {
        var img = new RgbaImage(64, 64);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
                if (Math.Abs(x - 32) + Math.Abs(y - 32) <= 28)
                    img.SetPixel(x, y, 255, 255, 255, 255);

        var hull = new AndrewMonotoneHullGenerator().Generate(img, alphaThreshold: 1, maxVertices: 8);

        Assert.InRange(hull.Vertices.Count, 3, 8);
        // Diamond occupies ~50% of its bounding box -> expect significant overdraw savings (> 35%)
        Assert.True(hull.OverdrawReductionPercent > 35.0, $"Expected >35% overdraw savings, got {hull.OverdrawReductionPercent}%");
    }

    [Fact]
    public void MaxRectsBinPacker_SupportsAstc6x6WithoutExceedingMaxPageSize()
    {
        var sprites = new List<TrimmedSprite>();
        for (int i = 0; i < 20; i++)
        {
            int w = 31 + (i % 5) * 9;
            int h = 29 + (i % 4) * 11;
            sprites.Add(new TrimmedSprite($"sp_{i}", new RgbaImage(w, h), w, h, new IntRect(0, 0, w, h), new Vec2(w * 0.5f, h * 0.5f)));
        }

        var opts = new AtlasOptions
        {
            MaxPageSize = 512,
            PowerOfTwo = true, // Even with PowerOfTwo=true, BlockSize=6 must stay <= MaxPageSize and divisible by EffectiveAlignment
            Padding = 4,
            BlockSize = 6,
            MipLevels = 3,
            IsolatedPerSpriteMipmaps = true
        };

        var pages = new MaxRectsBinPacker().Pack(sprites, opts);
        Assert.NotEmpty(pages);
        int align = opts.EffectiveAlignment; // LCM(6, 4) = 12

        foreach (var page in pages)
        {
            Assert.True(page.Width <= opts.MaxPageSize, $"Page width {page.Width} exceeded MaxPageSize {opts.MaxPageSize}");
            Assert.True(page.Height <= opts.MaxPageSize, $"Page height {page.Height} exceeded MaxPageSize {opts.MaxPageSize}");
            Assert.Equal(0, page.Width % align);
            Assert.Equal(0, page.Height % align);
            foreach (var s in page.Sprites)
            {
                Assert.Equal(0, s.SlotRect.X % align);
                Assert.Equal(0, s.SlotRect.Y % align);
                Assert.Equal(0, s.SlotRect.Width % align);
                Assert.Equal(0, s.SlotRect.Height % align);
            }
        }
    }

    [Fact]
    public void MaxRectsBinPacker_RotatesPivotCorrectlyWhenSpriteIsRotated90()
    {
        // A 10x60 sprite packed into a 64x64 page alongside a 64x48 blocker leaves only a 64x16 strip,
        // forcing 90-degree CW rotation (10x60 -> 60x10).
        var blocker = new TrimmedSprite("blocker", new RgbaImage(64, 48), 64, 48, new IntRect(0, 0, 64, 48), new Vec2(32f, 24f));
        var tall = new TrimmedSprite("tall", new RgbaImage(10, 60), 10, 60, new IntRect(0, 0, 10, 60), new Vec2(2f, 10f));
        var opts = new AtlasOptions
        {
            MaxPageSize = 64,
            PowerOfTwo = true,
            Padding = 0,
            BlockSize = 1,
            MipLevels = 1,
            AllowRotation = true
        };

        var pages = new MaxRectsBinPacker().Pack([blocker, tall], opts);
        Assert.Single(pages);
        var packedTall = pages[0].Sprites.First(s => s.Name == "tall");

        Assert.True(packedTall.IsRotated, "Expected 10x60 sprite to rotate into remaining 64x16 strip.");
        // 90 deg CW: (x, y) -> (H - y, x) = (60 - 10, 2) = (50, 2)
        Assert.Equal(60, packedTall.AtlasRect.Width);
        Assert.Equal(10, packedTall.AtlasRect.Height);
        Assert.Equal(50f, packedTall.AtlasPivotPixels.X, 4);
        Assert.Equal(2f, packedTall.AtlasPivotPixels.Y, 4);
    }

    [Fact]
    public void RgbaImage_LinearToSrgbHandlesNaNAndBoundsSafely()
    {
        Assert.Equal((byte)0, RgbaImage.LinearToSrgb(float.NaN));
        Assert.Equal((byte)0, RgbaImage.LinearToSrgb(-1f));
        Assert.Equal((byte)255, RgbaImage.LinearToSrgb(2f));
    }

    [Fact]
    public void LinearPmaMipmapGenerator_PremultiplyOutputDiffersFromStraightAlphaOnSemiTransparentEdge()
    {
        // 4x4 sprite: left half opaque bright white (255,255,255,255), right half transparent black (0,0,0,0)
        var img = new RgbaImage(4, 4);
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 2; x++)
                img.SetPixel(x, y, 255, 255, 255, 255);

        var straightMip = LinearPmaMipmapGenerator.Downsample(img, 1, 1, MipFilter.Box, linearSpace: true, premultiplyOutput: false);
        var pmaMip = LinearPmaMipmapGenerator.Downsample(img, 1, 1, MipFilter.Box, linearSpace: true, premultiplyOutput: true);

        // Straight alpha un-premultiplies -> keeps pure white RGB (~255) with 50% alpha (~128) -> ZERO dark halo!
        var sp = straightMip.GetPixel(0, 0);
        Assert.InRange(sp.R, 250, 255);
        Assert.InRange(sp.A, 125, 130);

        // PMA keeps RGB premultiplied by 0.5 linear light -> sRGB(0.5) ~= 188, strictly lower than straight alpha!
        var pp = pmaMip.GetPixel(0, 0);
        Assert.InRange(pp.R, 180, 196);
        Assert.True(pp.R < sp.R - 50, $"PMA RGB ({pp.R}) should be premultiplied compared to straight RGB ({sp.R})");
    }

    [Fact]
    public void PngCodec_RoundTripsRgbaImageLosslessly()
    {
        var orig = new RgbaImage(37, 29);
        for (int y = 0; y < orig.Height; y++)
            for (int x = 0; x < orig.Width; x++)
                orig.SetPixel(x, y, (byte)((x * 7) & 255), (byte)((y * 9) & 255), (byte)((x + y) & 255), (byte)((x * y) & 255));

        byte[] encoded = PngCodec.Encode(orig);
        var decoded = PngCodec.Decode(encoded);

        Assert.Equal(orig.Width, decoded.Width);
        Assert.Equal(orig.Height, decoded.Height);
        Assert.Equal(orig.Pixels, decoded.Pixels);
    }

    [Fact]
    public void AtlasPipeline_RejectsDuplicateSpriteNames()
    {
        var img = new RgbaImage(8, 8);
        var pipeline = AtlasPipelineFactory.CreateDefault();
        Assert.Throws<ArgumentException>(() =>
            pipeline.Build([new SpriteInput("dup", img), new SpriteInput("dup", img)], new AtlasOptions()));
    }

    [Fact]
    public void StrideExporter_ProducesDeterministicGuidsAcrossRuns()
    {
        var img = new RgbaImage(16, 16);
        img.SetPixel(8, 8, 255, 0, 0, 255);
        var pipeline = AtlasPipelineFactory.CreateDefault();
        var res = pipeline.Build([new SpriteInput("dot", img)], new AtlasOptions { AtlasName = "det_test" });

        var exporter = new StrideAtlasExporter();
        string run1 = exporter.ExportFiles(res)["det_test_0.sdsheet"];
        string run2 = exporter.ExportFiles(res)["det_test_0.sdsheet"];

        Assert.Equal(run1, run2);
    }

    [Fact]
    public void AtlasForgeV2_EliminatesCrossBlockBleedOnBoth4x4And6x6AndCrushesMipBleed()
    {
        var inputs = new List<SpriteInput>();
        for (int i = 0; i < 12; i++)
        {
            var img = new RgbaImage(37, 37);
            byte r = (byte)(i % 2 == 0 ? 250 : 60);
            byte g = (byte)(i % 3 == 0 ? 230 : 90);
            byte b = (byte)(i % 2 == 0 ? 80 : 250);
            for (int y = 4; y < 33; y++)
                for (int x = 4; x < 33; x++)
                    img.SetPixel(x, y,
                        (byte)Math.Clamp(r - (x - 4) * 3, 20, 255),
                        (byte)Math.Clamp(g - (y - 4) * 2, 20, 255),
                        (byte)Math.Clamp(b + (x - y), 20, 255),
                        255);
            inputs.Add(new SpriteInput($"s_{i}", img));
        }

        var pipeline = AtlasPipelineFactory.CreateDefault();
        var profiler = new AtlasQualityProfiler();

        var naiveRes = pipeline.Build(inputs, new AtlasOptions
        {
            Padding = 0, BlockSize = 1, EnableTrimming = false, EnableDeduplication = false,
            EnableAlphaDilation = false, MipLevels = 4, IsolatedPerSpriteMipmaps = false, LinearSpaceMipmaps = false
        });

        var forge4Res = pipeline.Build(inputs, new AtlasOptions
        {
            Padding = 4, BlockSize = 4, EnableTrimming = true, EnableDeduplication = true,
            EnableAlphaDilation = true, MipLevels = 4, IsolatedPerSpriteMipmaps = true, LinearSpaceMipmaps = true
        });

        var forge6Res = pipeline.Build(inputs, new AtlasOptions
        {
            Padding = 4, BlockSize = 6, PowerOfTwo = false, EnableTrimming = true, EnableDeduplication = true,
            EnableAlphaDilation = true, MipLevels = 4, IsolatedPerSpriteMipmaps = true, LinearSpaceMipmaps = true
        });

        var naive4 = profiler.Profile("Naive-4x4", naiveRes, 4);
        var forge4 = profiler.Profile("Forge-4x4", forge4Res, 4);
        var forge6 = profiler.Profile("Forge-6x6", forge6Res, 6);

        Assert.Equal(0, forge4.CrossContaminatedBlocks);
        Assert.Equal(0, forge6.CrossContaminatedBlocks);
        Assert.True(naive4.CrossContaminatedBlocks > 0);
        Assert.True(forge4.AlphaFringeHaloMse < naive4.AlphaFringeHaloMse * 0.05);
        Assert.True(forge4.Mip1BleedMse == 0.0);
        Assert.True(forge4.Mip2BleedMse < 1.0);
        Assert.True(forge4.Mip3BleedMse < 1.0);
        Assert.True(forge4.BlockCompressedPsnrDb > naive4.BlockCompressedPsnrDb);
    }

    [Fact]
    public void AllEngineExporters_EmitValidV2OutputsIncludingBasisuAndUnitySlicer()
    {
        var img = new RgbaImage(32, 32);
        for (int y = 4; y < 28; y++)
            for (int x = 4; x < 28; x++)
                img.SetPixel(x, y, 120, 200, 255, 255);

        var res = AtlasPipelineFactory.CreateDefault().Build(
            [new SpriteInput("coin", img, new Vec2(0.5f, 1.0f)), new SpriteInput("coin_copy", img.Clone(), new Vec2(0.5f, 0.5f))],
            new AtlasOptions { AtlasName = "ui" });

        var json = new JsonAtlasExporter().ExportFiles(res)["ui.atlasforge.json"];
        Assert.Contains("atlasforge/v3", json);
        Assert.Contains("ktx create", json);
        Assert.Contains("basisu -uastc", json);
        Assert.Contains("coin_copy", json);
        Assert.Contains("polygonHull", json);

        var unityFiles = new UnityAtlasExporter().ExportFiles(res);
        Assert.Contains("SetSpriteRects", unityFiles["AtlasForgeUnityImporter.cs"]);
        Assert.Contains("coin_copy", unityFiles["ui_0.unity.atlas.json"]);

        var stride = new StrideAtlasExporter().ExportFiles(res)["ui_0.sdsheet"];
        Assert.Contains("coin_copy", stride);

        var godot = new GodotAtlasExporter().ExportFiles(res);
        Assert.Contains("godot/coin.tres", godot.Keys);
        Assert.Contains("godot/coin_copy.tres", godot.Keys);

        var unreal = new UnrealPaper2DExporter().ExportFiles(res)["ui_0.paper2dsprites"];
        Assert.Contains("coin_copy", unreal);
    }
}

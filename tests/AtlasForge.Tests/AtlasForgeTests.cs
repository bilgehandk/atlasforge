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
        // Opaque 8x10 block starting at (4, 6)
        for (int y = 6; y < 16; y++)
            for (int x = 4; x < 12; x++)
                img.SetPixel(x, y, 200, 100, 50, 255);

        // Bottom-middle pivot in original 20x20 image = (10, 20)
        var input = new SpriteInput("hero", img, new Vec2(0.5f, 1.0f));
        var trimmer = new AlphaThresholdTrimmer();
        var trimmed = trimmer.Trim(input, new AtlasOptions { EnableTrimming = true });

        Assert.Equal(new IntRect(4, 6, 8, 10), trimmed.TrimRect);
        Assert.Equal(8, trimmed.Image.Width);
        Assert.Equal(10, trimmed.Image.Height);
        // Relative to trimmed top-left (4, 6), original pivot (10, 20) is (6, 14)
        Assert.Equal(6f, trimmed.PreservedPivotPixels.X, 4);
        Assert.Equal(14f, trimmed.PreservedPivotPixels.Y, 4);
    }

    [Fact]
    public void JumpFloodingDilator_FillsTransparentPixelsWithNearestOpaqueRgbAndKeepsAlphaZero()
    {
        var img = new RgbaImage(12, 12);
        img.SetPixel(2, 2, 255, 0, 0, 255);   // Red seed on left
        img.SetPixel(10, 2, 0, 0, 255, 255);  // Blue seed on right

        var dilator = new JumpFloodingDilator();
        var dilated = dilator.Dilate(img);

        // Transparent pixel at (3, 2) is closer to red seed -> gets (255, 0, 0, 0)
        var nearRed = dilated.GetPixel(3, 2);
        Assert.Equal((255, 0, 0, 0), nearRed);

        // Transparent pixel at (9, 2) is closer to blue seed -> gets (0, 0, 255, 0)
        var nearBlue = dilated.GetPixel(9, 2);
        Assert.Equal((0, 0, 255, 0), nearBlue);

        // Opaque seeds remain untouched
        Assert.Equal((255, 0, 0, 255), dilated.GetPixel(2, 2));
        Assert.Equal((0, 0, 255, 255), dilated.GetPixel(10, 2));
    }

    [Fact]
    public void MaxRectsBinPacker_AlignsEverySlotToGpuBlockGridWithZeroOverlap()
    {
        var sprites = new List<TrimmedSprite>();
        for (int i = 0; i < 16; i++)
        {
            int w = 13 + i * 5;
            int h = 17 + (i % 4) * 9;
            var img = new RgbaImage(w, h);
            sprites.Add(new TrimmedSprite($"sp_{i}", img, w, h, new IntRect(0, 0, w, h), new Vec2(w * 0.5f, h * 0.5f)));
        }

        var options = new AtlasOptions
        {
            MaxPageSize = 1024,
            PowerOfTwo = true,
            Padding = 4,
            BlockSize = 4,
            MipLevels = 3,
            IsolatedPerSpriteMipmaps = true
        };

        var packer = new MaxRectsBinPacker();
        var pages = packer.Pack(sprites, options);

        Assert.Single(pages);
        var page = pages[0];
        Assert.Equal(16, page.Sprites.Count);

        int align = options.EffectiveAlignment; // LCM(4, 4) = 4
        foreach (var s in page.Sprites)
        {
            Assert.Equal(0, s.SlotRect.X % align);
            Assert.Equal(0, s.SlotRect.Y % align);
            Assert.Equal(0, s.SlotRect.Width % align);
            Assert.Equal(0, s.SlotRect.Height % align);
            Assert.True(s.SlotRect.Right <= page.Width);
            Assert.True(s.SlotRect.Bottom <= page.Height);
        }

        // Verify zero overlap between any pair of slots
        for (int i = 0; i < page.Sprites.Count; i++)
        {
            for (int j = i + 1; j < page.Sprites.Count; j++)
            {
                var a = page.Sprites[i].SlotRect;
                var b = page.Sprites[j].SlotRect;
                bool overlaps = a.X < b.Right && a.Right > b.X && a.Y < b.Bottom && a.Bottom > b.Y;
                Assert.False(overlaps, $"Slots {i} and {j} overlap.");
            }
        }
    }

    [Fact]
    public void AtlasForgePipeline_EliminatesCrossBlockBleedAndAlphaFringeComparedToNaive()
    {
        var inputs = new List<SpriteInput>();
        for (int i = 0; i < 12; i++)
        {
            var img = new RgbaImage(37, 37);
            byte r = (byte)(i % 2 == 0 ? 250 : 60);
            byte g = (byte)(i % 3 == 0 ? 230 : 90);
            byte b = (byte)(i % 2 == 0 ? 80 : 250);
            for (int y = 4; y < 33; y++)
            {
                for (int x = 4; x < 33; x++)
                {
                    byte pr = (byte)Math.Clamp(r - (x - 4) * 3, 20, 255);
                    byte pg = (byte)Math.Clamp(g - (y - 4) * 2, 20, 255);
                    byte pb = (byte)Math.Clamp(b + (x - y), 20, 255);
                    img.SetPixel(x, y, pr, pg, pb, 255);
                }
            }
            inputs.Add(new SpriteInput($"s_{i}", img));
        }

        var pipeline = AtlasPipeline.CreateDefault();
        var profiler = new AtlasQualityProfiler();

        var naiveOpts = new AtlasOptions
        {
            Padding = 0,
            BlockSize = 1,
            EnableTrimming = false,
            EnableJfaDilation = false,
            PremultiplyAlpha = false,
            MipLevels = 3,
            IsolatedPerSpriteMipmaps = false,
            LinearSpaceMipmaps = false
        };

        var forgeOpts = new AtlasOptions
        {
            Padding = 4,
            BlockSize = 4,
            EnableTrimming = true,
            EnableJfaDilation = true,
            PremultiplyAlpha = true,
            MipLevels = 3,
            IsolatedPerSpriteMipmaps = true,
            LinearSpaceMipmaps = true
        };

        var (naiveRes, naiveTrim) = pipeline.Build(inputs, naiveOpts);
        var (forgeRes, forgeTrim) = pipeline.Build(inputs, forgeOpts);

        var naiveReport = profiler.Profile("Naive", naiveRes, naiveTrim, 4);
        var forgeReport = profiler.Profile("AtlasForge", forgeRes, forgeTrim, 4);

        // AtlasForge mathematically guarantees zero cross-contaminated 4x4 blocks!
        Assert.Equal(0, forgeReport.CrossContaminatedBlocks);
        Assert.Equal(0.0, forgeReport.CrossSpriteBlockBleedMse);
        Assert.True(naiveReport.CrossContaminatedBlocks > 0);

        // JFA dilation crushes alpha-fringe halo error vs straight alpha (0,0,0,0)
        Assert.True(forgeReport.AlphaFringeHaloMse < naiveReport.AlphaFringeHaloMse * 0.1,
            $"Expected AtlasForge fringe MSE ({forgeReport.AlphaFringeHaloMse}) << Naive ({naiveReport.AlphaFringeHaloMse})");

        // Block-compressed PSNR improves substantially
        Assert.True(forgeReport.BlockCompressedPsnrDb > naiveReport.BlockCompressedPsnrDb,
            $"Expected AtlasForge PSNR ({forgeReport.BlockCompressedPsnrDb}) > Naive ({naiveReport.BlockCompressedPsnrDb})");
    }

    [Fact]
    public void AllEngineExporters_ProduceValidNativeMetadataAndPngCodecProducesValidPng()
    {
        var img = new RgbaImage(32, 32);
        for (int y = 2; y < 30; y++)
            for (int x = 2; x < 30; x++)
                img.SetPixel(x, y, 120, 200, 255, 255);

        var pipeline = AtlasPipeline.CreateDefault();
        var (res, _) = pipeline.Build([new SpriteInput("coin", img, new Vec2(0.5f, 1.0f))], new AtlasOptions { AtlasName = "ui" });

        // Validate PNG encoding header
        byte[] png = PngCodec.Encode(res.Pages[0].Image);
        Assert.True(png.Length > 64);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);

        // Validate all 5 engine exporters
        var jsonFiles = new JsonAtlasExporter().ExportFiles(res);
        Assert.Contains("ui.atlasforge.json", jsonFiles.Keys);
        Assert.Contains("toktx --t2 --encode uastc", jsonFiles["ui.atlasforge.json"]);

        var strideFiles = new StrideAtlasExporter().ExportFiles(res);
        Assert.Contains("ui_0.sdsheet", strideFiles.Keys);
        Assert.Contains("!SpriteSheet", strideFiles["ui_0.sdsheet"]);

        var unityFiles = new UnityAtlasExporter().ExportFiles(res);
        Assert.Contains("ui_0.unity.atlas.json", unityFiles.Keys);
        Assert.Contains("AtlasForgeUnityImporter.cs", unityFiles.Keys);

        var godotFiles = new GodotAtlasExporter().ExportFiles(res);
        Assert.Contains("godot/coin.tres", godotFiles.Keys);
        Assert.Contains("AtlasTexture", godotFiles["godot/coin.tres"]);

        var unrealFiles = new UnrealPaper2DExporter().ExportFiles(res);
        Assert.Contains("ui_0.paper2dsprites", unrealFiles.Keys);
        Assert.Contains("spriteSourceSize", unrealFiles["ui_0.paper2dsprites"]);
    }
}

using System.Buffers.Binary;
using AtlasForge.Core.Exporters;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;
using AtlasForge.Core.Pipeline;
using AtlasForge.Core.Processing;
using AtlasForge.Core.Profiling;
using Xunit;

namespace AtlasForge.Tests;

public class AtlasForgeV3RegressionTests
{
    [Fact]
    public void JsonAtlasExporter_UsesModernKtxCreateInsteadOfRemovedToktxAndAssignOetf()
    {
        var img = MakeSolidRect(16, 16, 2, 14, 180, 120, 240, 255);

        var srgbRes = AtlasPipelineFactory.CreateDefault().Build(
            [new SpriteInput("gem", img)],
            new AtlasOptions { AtlasName = "items", ColorSpace = AtlasColorSpace.Srgb, BlockSize = 5, PowerOfTwo = false });

        var srgbJson = new JsonAtlasExporter().ExportFiles(srgbRes)["items.atlasforge.json"];
        Assert.DoesNotContain("toktx", srgbJson);
        Assert.DoesNotContain("--assign_oetf", srgbJson);
        Assert.Contains("ktx create --format R8G8B8A8_SRGB", srgbJson);
        Assert.Contains("astcenc -cs items_0.png items_0.astc 5x5 -thorough", srgbJson);
        Assert.Contains("cullingBounds", srgbJson);
        Assert.Contains("\"spriteId\": 1", srgbJson);

        var linearRes = AtlasPipelineFactory.CreateDefault().Build(
            [new SpriteInput("norm", img)],
            new AtlasOptions { AtlasName = "normals", ColorSpace = AtlasColorSpace.Linear, BlockSize = 4 });

        var linearJson = new JsonAtlasExporter().ExportFiles(linearRes)["normals.atlasforge.json"];
        Assert.Contains("ktx create --format R8G8B8A8_UNORM --assign-tf linear", linearJson);
        Assert.Contains("astcenc -cl normals_0.png normals_0.astc 4x4 -thorough", linearJson);

        var greyRes = AtlasPipelineFactory.CreateDefault().Build(
            [new SpriteInput("mask", img, new Vec2(0.5f, 0.5f), IsGreyscale: true)],
            new AtlasOptions { AtlasName = "masks", ColorSpace = AtlasColorSpace.Linear, OutputChannels = AtlasChannelMode.Auto });

        var greyJson = new JsonAtlasExporter().ExportFiles(greyRes)["masks.atlasforge.json"];
        Assert.Contains("ktx create --format R8_UNORM --assign-tf linear --swizzle rrr1", greyJson);
        Assert.Contains("\"ktxSwizzle\": \"rrr1\"", greyJson);
    }

    [Fact]
    public void UnityAtlasExporter_ImporterReadsColorSpaceFromMetadataInsteadOfHardcodingSrgb()
    {
        var img = MakeSolidRect(16, 16, 2, 14, 128, 128, 255, 255);

        var linearRes = AtlasPipelineFactory.CreateDefault().Build(
            [new SpriteInput("normal_tile", img)],
            new AtlasOptions { AtlasName = "normals", ColorSpace = AtlasColorSpace.Linear });

        var unityFiles = new UnityAtlasExporter().ExportFiles(linearRes);
        string importerCs = unityFiles["AtlasForgeUnityImporter.cs"];
        string metaJson = unityFiles["normals_0.unity.atlas.json"];

        Assert.DoesNotContain("importer.sRGBTexture = true;", importerCs);
        Assert.Contains("importer.sRGBTexture = meta != null ? meta.sRGBTexture : true;", importerCs);
        Assert.Contains("\"sRGBTexture\": false", metaJson);
        Assert.Contains("\"colorSpace\": \"linear\"", metaJson);
    }

    [Fact]
    public void SpriteBoundsCalculator_MatchesOffCenterBottomMiddlePivotAndHandlesEmptySafely()
    {
        // Stride #3227 / #4490 canonical case: 1920x1080 sprite with bottom-middle pivot (960, 1080)
        var bounds = SpriteBoundsCalculator.Calculate(1920, 1080, new Vec2(960f, 1080f));

        Assert.Equal(0f, bounds.CenterOffsetPixels.X, 4);
        Assert.Equal(540f, bounds.CenterOffsetPixels.Y, 4);
        Assert.Equal(0f, bounds.CenterOffsetNormalized.X, 5);
        Assert.Equal(0.5f, bounds.CenterOffsetNormalized.Y, 5);
        Assert.Equal(-960f, bounds.LocalMinPixels.X, 4);
        Assert.Equal(0f, bounds.LocalMinPixels.Y, 4);
        Assert.Equal(960f, bounds.LocalMaxPixels.X, 4);
        Assert.Equal(1080f, bounds.LocalMaxPixels.Y, 4);
        Assert.Equal(MathF.Sqrt(960f * 960f + 1080f * 1080f), bounds.BillboardRadiusPixels, 3);

        // Degenerate/empty and NaN inputs must never produce NaN bounds
        var empty = SpriteBoundsCalculator.Calculate(0, 0, new Vec2(float.NaN, float.PositiveInfinity));
        Assert.False(float.IsNaN(empty.CenterOffsetPixels.X));
        Assert.False(float.IsNaN(empty.CenterOffsetPixels.Y));
        Assert.Equal(0f, empty.BillboardRadiusPixels);
    }

    [Fact]
    public void Ktx2Codec_RoundTripsSrgbLinearPmaAndZlibMipChainsAndPassesStrictValidator()
    {
        var img = MakeSolidRect(32, 32, 4, 28, 220, 90, 60, 255);
        var res = AtlasPipelineFactory.CreateDefault().Build(
            [new SpriteInput("hero", img)],
            new AtlasOptions { AtlasName = "ktx_test", MipLevels = 4, ColorSpace = AtlasColorSpace.Srgb, PremultiplyAlpha = true });
        var page = res.Pages[0];

        foreach (bool useZlib in new[] { false, true })
        {
            byte[] encoded = Ktx2Codec.EncodePage(page, premultipliedAlpha: true, useZlibSupercompression: useZlib);
            var validation = Ktx2Validator.Validate(encoded);
            Assert.True(validation.IsValid, string.Join("; ", validation.Errors));

            var decoded = Ktx2Codec.Decode(encoded);
            Assert.Equal(Ktx2VkFormat.R8G8B8A8Srgb, decoded.Header.VkFormat);
            Assert.Equal((uint)page.MipChain.Count, decoded.Header.LevelCount);
            Assert.Equal(useZlib ? Ktx2SupercompressionScheme.Zlib : Ktx2SupercompressionScheme.None, decoded.Header.SupercompressionScheme);
            Assert.True(decoded.PremultipliedAlpha);
            Assert.Equal("rd", decoded.KeyValueData["KTXorientation"]);
            Assert.Contains("AtlasForge", decoded.KeyValueData["KTXwriter"]);

            // Verify KTX 2.0 smallest-to-largest mip storage layout
            for (int lvl = 1; lvl < decoded.Levels.Count; lvl++)
                Assert.True(decoded.Levels[lvl].ByteOffset < decoded.Levels[lvl - 1].ByteOffset);

            // Pixel-exact lossless round trip across all 4 mip levels
            Assert.Equal(page.MipChain.Count, decoded.MipChain.Count);
            for (int m = 0; m < page.MipChain.Count; m++)
                Assert.Equal(page.MipChain[m].Pixels, decoded.MipChain[m].Pixels);
        }
    }

    [Fact]
    public void Ktx2Codec_EncodesSingleChannelGreyscaleAsR8UnormWithSwizzleRrr1()
    {
        var mask = new RgbaImage(16, 16);
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                byte v = (byte)((x * 16 + y) & 255);
                mask.SetPixel(x, y, v, v, v, 255);
            }

        var res = AtlasPipelineFactory.CreateDefault().Build(
            [new SpriteInput("sdf_mask", mask, new Vec2(0.5f, 0.5f), IsGreyscale: true)],
            new AtlasOptions { AtlasName = "sdf", ColorSpace = AtlasColorSpace.Linear, OutputChannels = AtlasChannelMode.Auto, MipLevels = 3 });

        var page = res.Pages[0];
        Assert.Equal(AtlasChannelMode.LuminanceR8, page.ResolvedChannelMode);

        byte[] r8Bytes = Ktx2Codec.EncodePage(page, premultipliedAlpha: false, useZlibSupercompression: false);
        var val = Ktx2Validator.Validate(r8Bytes);
        Assert.True(val.IsValid, string.Join("; ", val.Errors));

        var decoded = Ktx2Codec.Decode(r8Bytes);
        Assert.Equal(Ktx2VkFormat.R8Unorm, decoded.Header.VkFormat);
        Assert.Equal("rrr1", decoded.KeyValueData["KTXswizzle"]);
        Assert.Equal((ulong)(page.Width * page.Height), decoded.Levels[0].UncompressedByteLength);

        // Compare payload size against RGBA8: R8 must be ~4x smaller for mip 0
        byte[] rgbaBytes = Ktx2Codec.Encode(page.MipChain, new Ktx2EncodeOptions(AtlasColorSpace.Linear, AtlasChannelMode.Rgba));
        Assert.True(r8Bytes.Length < rgbaBytes.Length / 3);
    }

    [Fact]
    public void Ktx2Validator_DetectsCorruptedTransferMissingAlphaLinearFlagAndInvalidSwizzle()
    {
        var mip0 = MakeSolidRect(16, 16, 0, 16, 100, 150, 200, 255);
        byte[] validSrgb = Ktx2Codec.Encode([mip0], new Ktx2EncodeOptions(AtlasColorSpace.Srgb, AtlasChannelMode.Rgba));
        Assert.True(Ktx2Validator.Validate(validSrgb).IsValid);

        // 1. Corrupt DFD transfer from SRGB (2) to LINEAR (1) while vkFormat stays R8G8B8A8_SRGB
        byte[] badTransfer = (byte[])validSrgb.Clone();
        uint dfdOff = BinaryPrimitives.ReadUInt32LittleEndian(badTransfer.AsSpan(48, 4));
        badTransfer[dfdOff + 14] = 1;
        var resTransfer = Ktx2Validator.Validate(badTransfer);
        Assert.False(resTransfer.IsValid);
        Assert.Contains(resTransfer.Errors, e => e.Contains("KHR_DF_TRANSFER_SRGB", StringComparison.Ordinal));

        // 2. Clear KHR_DF_SAMPLE_DATATYPE_LINEAR (0x10) on alpha sample for sRGB format
        byte[] badAlphaFlag = (byte[])validSrgb.Clone();
        badAlphaFlag[dfdOff + 28 + 3 * 16 + 3] &= unchecked((byte)~0x10);
        var resAlpha = Ktx2Validator.Validate(badAlphaFlag);
        Assert.False(resAlpha.IsValid);
        Assert.Contains(resAlpha.Errors, e => e.Contains("KHR_DF_SAMPLE_DATATYPE_LINEAR", StringComparison.Ordinal));

        // 3. Reject invalid KTXswizzle at encode time
        Assert.Throws<ArgumentException>(() =>
            Ktx2Codec.Encode([mip0], new Ktx2EncodeOptions(AtlasColorSpace.Linear, AtlasChannelMode.LuminanceR8, Swizzle: "xyz1")));
    }

    [Fact]
    public void ExrCodec_DecodesRgbaZipHalfAndSingleChannelLuminanceYAndWarnsOnExtraAov()
    {
        int w = 8, h = 6;
        var r = new float[w * h];
        var g = new float[w * h];
        var b = new float[w * h];
        var a = new float[w * h];
        var z = new float[w * h];
        for (int i = 0; i < w * h; i++)
        {
            r[i] = 0.5f;
            g[i] = 0.25f;
            b[i] = 1.0f;
            a[i] = 1.0f;
            z[i] = 42.0f;
        }

        // ZIP-compressed HALF RGBA + extra Z depth AOV
        byte[] exrRgbaZ = ExrCodec.EncodeScanline(w, h,
            new Dictionary<string, float[]> { ["R"] = r, ["G"] = g, ["B"] = b, ["A"] = a, ["Z"] = z },
            ExrPixelType.Half, ExrCompression.Zip);

        var loadedRgba = ExrCodec.Decode(exrRgbaZ, decodeAsLinear: true);
        Assert.False(loadedRgba.IsGreyscale);
        Assert.Single(loadedRgba.Warnings);
        Assert.Contains("Z", loadedRgba.Warnings[0]);
        var px = loadedRgba.Image.GetPixel(3, 2);
        Assert.InRange(px.R, 127, 128);
        Assert.InRange(px.G, 63, 64);
        Assert.Equal(255, px.B);
        Assert.Equal(255, px.A);

        // Single-channel "Y" luminance EXR (FLOAT + ZIPS)
        var yPlane = new float[w * h];
        Array.Fill(yPlane, 0.75f);
        byte[] exrY = ExrCodec.EncodeScanline(w, h,
            new Dictionary<string, float[]> { ["Y"] = yPlane },
            ExrPixelType.Float, ExrCompression.Zips);

        var loadedY = ExrCodec.Decode(exrY, decodeAsLinear: true);
        Assert.True(loadedY.IsGreyscale);
        Assert.Empty(loadedY.Warnings);
        var yPx = loadedY.Image.GetPixel(0, 0);
        Assert.InRange(yPx.R, 190, 192);
        Assert.Equal(yPx.R, yPx.G);
        Assert.Equal(yPx.R, yPx.B);
        Assert.Equal(255, yPx.A);
    }

    [Fact]
    public void ExrCodec_RejectsUnrecognizedOnlyLuminanceChromaAndLuminanceAlphaChannels()
    {
        float[] plane = new float[16];
        Array.Fill(plane, 0.5f);

        // Unrecognized-only depth channel "Z"
        byte[] depthOnly = ExrCodec.EncodeScanline(4, 4, new Dictionary<string, float[]> { ["Z"] = plane });
        Assert.Throws<InvalidDataException>(() => ExrCodec.Decode(depthOnly));

        // Luminance/Chroma Y/RY/BY without RGB
        byte[] yChroma = ExrCodec.EncodeScanline(4, 4, new Dictionary<string, float[]> { ["Y"] = plane, ["RY"] = plane, ["BY"] = plane });
        var exChroma = Assert.Throws<InvalidDataException>(() => ExrCodec.Decode(yChroma));
        Assert.Contains("Y/RY/BY", exChroma.Message);

        // Luminance-Alpha Y/A without RGB
        byte[] yAlpha = ExrCodec.EncodeScanline(4, 4, new Dictionary<string, float[]> { ["Y"] = plane, ["A"] = plane });
        var exYa = Assert.Throws<InvalidDataException>(() => ExrCodec.Decode(yAlpha));
        Assert.Contains("Y/A", exYa.Message);
    }

    [Fact]
    public void LinearColorSpacePipeline_SkipsSrgbGammaCurveInMipmapsAndPremultiply()
    {
        // Half opaque 255, half opaque 0 -> linear average is 128; sRGB-decoded linear-light average is ~188!
        var img = new RgbaImage(8, 8);
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                byte v = x < 4 ? (byte)255 : (byte)0;
                img.SetPixel(x, y, v, v, v, 255);
            }

        var pipeline = AtlasPipelineFactory.CreateDefault();
        var linearRes = pipeline.Build(
            [new SpriteInput("roughness", img)],
            new AtlasOptions { ColorSpace = AtlasColorSpace.Linear, Padding = 0, BlockSize = 1, MipLevels = 4, EnableTrimming = false, EnableAlphaDilation = false });
        var srgbRes = pipeline.Build(
            [new SpriteInput("albedo", img.Clone())],
            new AtlasOptions { ColorSpace = AtlasColorSpace.Srgb, Padding = 0, BlockSize = 1, MipLevels = 4, EnableTrimming = false, EnableAlphaDilation = false });

        var spLin = linearRes.Pages[0].Sprites[0];
        var spSrgb = srgbRes.Pages[0].Sprites[0];
        var linMip3 = linearRes.Pages[0].MipChain[3].GetPixel(spLin.AtlasRect.X >> 3, spLin.AtlasRect.Y >> 3);
        var srgbMip3 = srgbRes.Pages[0].MipChain[3].GetPixel(spSrgb.AtlasRect.X >> 3, spSrgb.AtlasRect.Y >> 3);

        Assert.InRange(linMip3.R, 122, 134);
        Assert.InRange(srgbMip3.R, 175, 198);
        Assert.True(srgbMip3.R > linMip3.R + 40);
    }

    [Fact]
    public void Astc5x5AlignmentAndBlockDiagnostics_EliminateCrossBlocksAndDetectDualPlaneRisk()
    {
        // Build sprites with sharp uncorrelated RGB chroma + alpha steps to trigger dual-plane risk blocks
        var inputs = new List<SpriteInput>();
        for (int i = 0; i < 8; i++)
        {
            var img = new RgbaImage(30, 30);
            for (int y = 2; y < 28; y++)
            {
                for (int x = 2; x < 28; x++)
                {
                    bool left = x < 15;
                    bool top = y < 15;
                    byte r = left ? (byte)250 : (byte)20;
                    byte g = left ? (byte)30 : (byte)240;
                    byte b = top ? (byte)240 : (byte)40;
                    byte a = top ? (byte)255 : (byte)70;
                    img.SetPixel(x, y, r, g, b, a);
                }
            }
            inputs.Add(new SpriteInput($"dp_{i}", img));
        }

        var opts = new AtlasOptions
        {
            MaxPageSize = 512,
            PowerOfTwo = false,
            Padding = 4,
            BlockSize = 5,
            MipLevels = 3,
            EnableDeduplication = false
        };

        var res = AtlasPipelineFactory.CreateDefault().Build(inputs, opts);
        var report = new AtlasQualityProfiler().Profile("ASTC-5x5", res, simulatedBlockSize: 5);

        Assert.Equal(0, report.CrossContaminatedBlocks);
        Assert.Contains(report.CompressionEstimates, e => e.Target == CompressionTarget.Astc5x5 && Math.Abs(e.BitsPerPixel - 5.12) < 0.01);
        Assert.NotNull(report.BlockDiagnostics);
        Assert.True(report.BlockDiagnostics!.EvaluatedBlockCount > 0);
        Assert.True(report.BlockDiagnostics.DualPlaneRiskBlockCount > 0, "Expected uncorrelated RGB/Alpha checkerboard blocks to flag ASTC dual-plane risk.");
        Assert.True(report.BlockDiagnostics.WorstBlockPsnrDb <= report.BlockCompressedPsnrDb);

        foreach (var page in res.Pages)
        {
            Assert.True(page.Width <= opts.MaxPageSize);
            Assert.Equal(0, page.Width % opts.EffectiveAlignment);
            Assert.Equal(0, page.Height % opts.EffectiveAlignment);
        }
    }

    [Fact]
    public void AtlasPipeline_AssignsMonotonicUniqueSpriteIdsAndRejectsDuplicateIds()
    {
        var img = MakeSolidRect(12, 12, 1, 11, 200, 200, 200, 255);
        var pipeline = AtlasPipelineFactory.CreateDefault();

        var res = pipeline.Build(
            [new SpriteInput("a", img), new SpriteInput("b", img.Clone())],
            new AtlasOptions { EnableDeduplication = true });

        var main = res.Pages[0].Sprites[0];
        Assert.Equal(1ul, main.SpriteId);
        Assert.Single(main.Aliases);
        Assert.Equal(2ul, main.Aliases[0].SpriteId);
        Assert.NotNull(main.CullingBounds);
        Assert.NotNull(main.Aliases[0].CullingBounds);

        Assert.Throws<ArgumentException>(() =>
            pipeline.Build(
                [new SpriteInput("x", img, new Vec2(0.5f, 0.5f), SpriteId: 7), new SpriteInput("y", img.Clone(), new Vec2(0.5f, 0.5f), SpriteId: 7)],
                new AtlasOptions()));
    }

    [Fact]
    public void AtlasPipeline_AutoAssignedIdsNeverCollideWithLaterExplicitIds()
    {
        var a = MakeSolidRect(12, 12, 1, 11, 10, 20, 30, 255);
        var b = MakeSolidRect(12, 12, 1, 11, 200, 100, 50, 255);

        // First sprite has no explicit ID, second explicitly claims ID 1: auto-assignment must skip 1.
        var res = AtlasPipelineFactory.CreateDefault().Build(
            [new SpriteInput("auto", a), new SpriteInput("explicit", b, new Vec2(0.5f, 0.5f), SpriteId: 1)],
            new AtlasOptions { EnableDeduplication = false });

        var ids = res.Pages.SelectMany(p => p.Sprites).ToDictionary(s => s.Name, s => s.SpriteId);
        Assert.Equal(1ul, ids["explicit"]);
        Assert.NotEqual(0ul, ids["auto"]);
        Assert.NotEqual(1ul, ids["auto"]);
    }

    [Fact]
    public void ExrCodec_SingleChannelLuminanceIsAlwaysDecodedLinearForR8Unorm()
    {
        var yPlane = new float[16];
        Array.Fill(yPlane, 0.5f);
        byte[] exrY = ExrCodec.EncodeScanline(4, 4, new Dictionary<string, float[]> { ["Y"] = yPlane });

        // Even when the caller requests sRGB decoding, Y luminance is data and must stay linear (0.5 -> 128, not sRGB 188)
        var loaded = ExrCodec.Decode(exrY, decodeAsLinear: false);
        Assert.True(loaded.IsGreyscale);
        Assert.InRange(loaded.Image.GetPixel(1, 1).R, 127, 128);
    }

    private static RgbaImage MakeSolidRect(int w, int h, int start, int end, byte r, byte g, byte b, byte a)
    {
        var img = new RgbaImage(w, h);
        for (int y = start; y < end; y++)
            for (int x = start; x < end; x++)
                img.SetPixel(x, y, r, g, b, a);
        return img;
    }
}

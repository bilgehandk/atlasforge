using System.Globalization;
using System.Text;
using System.Text.Json;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Exporters;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;
using AtlasForge.Core.Pipeline;
using AtlasForge.Core.Profiling;

namespace AtlasForge.Cli;

public static class BenchmarkRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static void Run(string docsAssetsDir, string examplesDir)
    {
        Directory.CreateDirectory(docsAssetsDir);
        Directory.CreateDirectory(examplesDir);

        // 56-sprite realistic corpus: orbs, crystals, shields, UI badges, pixel-art tiles, glowing particles + 8 duplicate anim frames
        var corpus = GenerateSyntheticGameCorpus();
        var edtPipeline = AtlasPipelineFactory.CreateDefault();
        var jfaPipeline = AtlasPipelineFactory.CreateWithJfa();
        var profiler = new AtlasQualityProfiler();

        // Warmup JIT once so timings reflect steady-state Release throughput
        _ = edtPipeline.Build(corpus.Take(8).ToList(), new AtlasOptions { MipLevels = 2 });

        // === SUITE A: 4x4 Block Codec (BC7 / ASTC 4x4 / BasisU UASTC) ===
        var naiveOpts = new AtlasOptions
        {
            AtlasName = "naive_atlas",
            MaxPageSize = 2048,
            PowerOfTwo = true,
            Padding = 0,
            BlockSize = 1,
            EnableTrimming = false,
            EnableDeduplication = false,
            EnablePolygonHulls = false,
            AllowRotation = false,
            EnableAlphaDilation = false,
            PremultiplyAlpha = false,
            MipLevels = 4,
            MipFilter = MipFilter.Box,
            IsolatedPerSpriteMipmaps = false,
            LinearSpaceMipmaps = false
        };

        var engineTransparentOpts = new AtlasOptions
        {
            AtlasName = "engine_transparent",
            MaxPageSize = 2048,
            PowerOfTwo = true,
            Padding = 2,
            BlockSize = 1,
            EnableTrimming = true,
            EnableDeduplication = false,
            EnablePolygonHulls = false,
            AllowRotation = true,
            EnableAlphaDilation = false,
            SimpleEdgeExtrudeFallback = false,
            PremultiplyAlpha = false,
            MipLevels = 4,
            MipFilter = MipFilter.Box,
            IsolatedPerSpriteMipmaps = false,
            LinearSpaceMipmaps = false
        };

        var engineClampOpts = new AtlasOptions
        {
            AtlasName = "engine_clamp",
            MaxPageSize = 2048,
            PowerOfTwo = true,
            Padding = 2,
            BlockSize = 1,
            EnableTrimming = true,
            EnableDeduplication = false,
            EnablePolygonHulls = false,
            AllowRotation = true,
            EnableAlphaDilation = false,
            SimpleEdgeExtrudeFallback = true,
            PremultiplyAlpha = false,
            MipLevels = 4,
            MipFilter = MipFilter.Box,
            IsolatedPerSpriteMipmaps = false,
            LinearSpaceMipmaps = false
        };

        var forge4Opts = new AtlasOptions
        {
            AtlasName = "atlasforge",
            MaxPageSize = 2048,
            PowerOfTwo = true,
            Padding = 4,
            BlockSize = 4,
            EnableTrimming = true,
            EnableDeduplication = true,
            EnablePolygonHulls = true,
            AllowRotation = true,
            EnableAlphaDilation = true,
            PremultiplyAlpha = false,
            MipLevels = 4,
            MipFilter = MipFilter.Lanczos2,
            IsolatedPerSpriteMipmaps = true,
            LinearSpaceMipmaps = true
        };

        var naiveRes = edtPipeline.Build(corpus, naiveOpts);
        var engTransRes = edtPipeline.Build(corpus, engineTransparentOpts);
        var engClampRes = edtPipeline.Build(corpus, engineClampOpts);
        var forgeJfaRes = jfaPipeline.Build(corpus, forge4Opts);
        var forge4Res = edtPipeline.Build(corpus, forge4Opts);

        var suite4x4 = new[]
        {
            profiler.Profile("Naive Atlas (0px pad, Straight Alpha)", naiveRes, 4),
            profiler.Profile("Standard Engine (2px Transparent Pad)", engTransRes, 4),
            profiler.Profile("Standard Engine (2px Edge-Clamp)", engClampRes, 4),
            profiler.Profile("AtlasForge v1 (CPU JFA+1 Reference)", forgeJfaRes, 4),
            profiler.Profile("AtlasForge v3 (Exact O(N) EDT + Block-4x4)", forge4Res, 4)
        };

        // === SUITE B: Mobile ASTC 5x5 Sweet Spot (5.12 bpp) ===
        var forge5Opts = new AtlasOptions
        {
            AtlasName = "atlasforge_astc5",
            MaxPageSize = 2048,
            PowerOfTwo = false,
            Padding = 4,
            BlockSize = 5,
            EnableTrimming = true,
            EnableDeduplication = true,
            EnablePolygonHulls = true,
            AllowRotation = true,
            EnableAlphaDilation = true,
            PremultiplyAlpha = false,
            MipLevels = 4,
            MipFilter = MipFilter.Lanczos2,
            IsolatedPerSpriteMipmaps = true,
            LinearSpaceMipmaps = true
        };

        var forge5Res = edtPipeline.Build(corpus, forge5Opts);

        var suite5x5 = new[]
        {
            profiler.Profile("Naive Atlas (0px pad, ASTC 5x5)", naiveRes, 5),
            profiler.Profile("Standard Engine (2px Transparent, ASTC 5x5)", engTransRes, 5),
            profiler.Profile("Standard Engine (2px Edge-Clamp, ASTC 5x5)", engClampRes, 5),
            profiler.Profile("AtlasForge v3 (Exact EDT + Block-5x5)", forge5Res, 5)
        };

        // === SUITE C: Mobile ASTC 6x6 Block Codec (3.56 bpp) ===
        var forge6Opts = new AtlasOptions
        {
            AtlasName = "atlasforge_astc6",
            MaxPageSize = 2048,
            PowerOfTwo = false,
            Padding = 4,
            BlockSize = 6,
            EnableTrimming = true,
            EnableDeduplication = true,
            EnablePolygonHulls = true,
            AllowRotation = true,
            EnableAlphaDilation = true,
            PremultiplyAlpha = false,
            MipLevels = 4,
            MipFilter = MipFilter.Lanczos2,
            IsolatedPerSpriteMipmaps = true,
            LinearSpaceMipmaps = true
        };

        var forge6Res = edtPipeline.Build(corpus, forge6Opts);

        var suite6x6 = new[]
        {
            profiler.Profile("Naive Atlas (0px pad, ASTC 6x6)", naiveRes, 6),
            profiler.Profile("Standard Engine (2px Transparent, ASTC 6x6)", engTransRes, 6),
            profiler.Profile("Standard Engine (2px Edge-Clamp, ASTC 6x6)", engClampRes, 6),
            profiler.Profile("AtlasForge v3 (Exact EDT + Block-6x6)", forge6Res, 6)
        };

        double edtSpeedup = forge4Res.BuildTimeMs > 0 ? Math.Round(forgeJfaRes.BuildTimeMs / forge4Res.BuildTimeMs, 2) : 1.0;

        // Native KTX 2.0 container verification (uncompressed vs ZLIB supercompression)
        byte[] ktx2Raw = Ktx2Codec.EncodePage(forge4Res.Pages[0], forge4Opts.PremultiplyAlpha, useZlibSupercompression: false);
        byte[] ktx2Zlib = Ktx2Codec.EncodePage(forge4Res.Pages[0], forge4Opts.PremultiplyAlpha, useZlibSupercompression: true);
        var ktx2Validation = Ktx2Validator.Validate(ktx2Zlib);
        if (!ktx2Validation.IsValid)
            throw new InvalidOperationException($"Generated benchmark KTX2 failed validation: {string.Join("; ", ktx2Validation.Errors)}");

        // Export JSON + Markdown benchmark reports
        var summary = new
        {
            generatedUtc = DateTime.UtcNow.ToString("O"),
            schema = "atlasforge-benchmark/v3",
            corpusSpriteCount = corpus.Count,
            duplicateFramesInCorpus = 8,
            edtVsJfaSpeedupFactor = edtSpeedup,
            ktx2Container = new
            {
                valid = ktx2Validation.IsValid,
                mipLevels = forge4Res.Pages[0].MipChain.Count,
                uncompressedBytes = ktx2Raw.Length,
                zlibSupercompressedBytes = ktx2Zlib.Length,
                zlibSavingsPercent = Math.Round((1.0 - (double)ktx2Zlib.Length / ktx2Raw.Length) * 100.0, 1)
            },
            suite4x4,
            suite5x5,
            suite6x6
        };
        File.WriteAllText(Path.Combine(docsAssetsDir, "benchmark-results.json"), JsonSerializer.Serialize(summary, JsonOptions));
        File.WriteAllText(Path.Combine(docsAssetsDir, "benchmark-report.md"), BuildMarkdownReport(suite4x4, suite5x5, suite6x6, edtSpeedup, ktx2Raw.Length, ktx2Zlib.Length));

        // Save visual atlases (with GPU block grid + tight convex hull wireframe overlay on AtlasForge)
        PngCodec.Save(Path.Combine(docsAssetsDir, "atlas-naive.png"), RenderForDisplay(naiveRes.Pages[0], showBlockGrid: false, showHulls: false, gridStep: 16));
        PngCodec.Save(Path.Combine(docsAssetsDir, "atlas-forge.png"), RenderForDisplay(forge4Res.Pages[0], showBlockGrid: true, showHulls: true, gridStep: forge4Opts.EffectiveAlignment));

        // Save zoomed visual proofs (finding orb_00 safely across pages)
        const string targetSprite = "orb_00";
        var pNaive = FindPageWithSprite(naiveRes, targetSprite);
        var pEngTrans = FindPageWithSprite(engTransRes, targetSprite);
        var pForge = FindPageWithSprite(forge4Res, targetSprite);

        PngCodec.Save(Path.Combine(docsAssetsDir, "comparison-jfa-rgb.png"),
            BuildVisualComparisonStrip(pNaive, pEngTrans, pForge, targetSprite, mipLevel: 0, zoom: 5, ignoreAlpha: true));
        PngCodec.Save(Path.Combine(docsAssetsDir, "comparison-mipbleed.png"),
            BuildVisualComparisonStrip(pNaive, pEngTrans, pForge, targetSprite, mipLevel: 2, zoom: 10, ignoreAlpha: false));
        PngCodec.Save(Path.Combine(docsAssetsDir, "comparison-fringe.png"),
            BuildVisualComparisonStrip(pNaive, pEngTrans, pForge, targetSprite, mipLevel: 0, zoom: 5, ignoreAlpha: false));

        // Export sample metadata for all 5 engines into examples/
        IAtlasExporter[] exporters =
        [
            new JsonAtlasExporter(),
            new UnityAtlasExporter(),
            new StrideAtlasExporter(),
            new GodotAtlasExporter(),
            new UnrealPaper2DExporter()
        ];

        foreach (var exporter in exporters)
        {
            foreach (var (relPath, content) in exporter.ExportFiles(forge4Res))
            {
                if (exporter.EngineName == "Godot4" && !relPath.Contains("_00") && !relPath.Contains("_01") && !relPath.Contains("_02") && !relPath.Contains("_03"))
                    continue;
                var fullPath = Path.Combine(examplesDir, relPath);
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(fullPath, content);
            }
        }

        PrintConsoleTable("SUITE A — 4x4 Block Codec (BC7 / ASTC 4x4 / BasisU UASTC)", suite4x4);
        PrintConsoleTable("SUITE B — 5x5 Block Codec (Mobile ASTC 5x5 Sweet Spot @ 5.12 bpp)", suite5x5);
        PrintConsoleTable("SUITE C — 6x6 Block Codec (Mobile ASTC 6x6 @ 3.56 bpp)", suite6x6);
        Console.WriteLine($"Exact O(N) Voronoi EDT vs CPU JFA+1 Speedup: {edtSpeedup:F2}x ({forgeJfaRes.BuildTimeMs:F1} ms -> {forge4Res.BuildTimeMs:F1} ms)");
        Console.WriteLine($"Native KTX 2.0 (4 mips): {ktx2Raw.Length / 1024.0:F1} KB raw -> {ktx2Zlib.Length / 1024.0:F1} KB ZLIB (-{(1.0 - (double)ktx2Zlib.Length / ktx2Raw.Length) * 100.0:F1}%), Validator: PASS");
    }

    private static AtlasPage FindPageWithSprite(AtlasBuildResult res, string spriteName) =>
        res.Pages.First(p => p.Sprites.Any(s => s.Name == spriteName || s.Aliases.Any(a => a.Name == spriteName)));

    public static List<SpriteInput> GenerateSyntheticGameCorpus()
    {
        var sprites = new List<SpriteInput>(56);

        (byte R, byte G, byte B)[] palette =
        [
            (255, 82, 119),   // Neon coral
            (64, 224, 208),   // Cyan plasma
            (255, 206, 68),   // Gold emblem
            (138, 92, 246),   // Arcane violet
            (72, 232, 134),   // Emerald leaf
            (255, 134, 54),   // Ember orange
            (92, 174, 255),   // Sky crystal
            (248, 244, 255)   // Crisp UI white
        ];

        // 48 unique sprites across 6 game asset archetypes (orbs, crystals, shields, UI badges, pixel-art tiles, soft particles)
        for (int i = 0; i < 48; i++)
        {
            int kind = i % 6;
            int w = 44 + (i * 17) % 80;
            int h = 44 + (i * 23) % 80;
            int margin = 6 + (i % 5) * 3;
            int fullW = w + margin * 2;
            int fullH = h + margin * 2;
            var img = new RgbaImage(fullW, fullH);
            var baseCol = palette[i % palette.Length];
            var accentCol = palette[(i + 3) % palette.Length];

            string prefix = kind switch
            {
                0 => "orb",
                1 => "crystal",
                2 => "shield",
                3 => "ui_badge",
                4 => "pixel_tile",
                _ => "fx_spark"
            };

            float cx = fullW * 0.5f;
            float cy = fullH * 0.5f;
            float rx = w * 0.45f;
            float ry = h * 0.45f;

            for (int y = 0; y < fullH; y++)
            {
                for (int x = 0; x < fullW; x++)
                {
                    float nx = (x - cx) / rx;
                    float ny = (y - cy) / ry;

                    if (kind == 4)
                    {
                        // Crisp pixel-art stepped tile with hard alpha silhouette
                        int qx = (int)MathF.Floor(nx * 6f);
                        int qy = (int)MathF.Floor(ny * 6f);
                        if (Math.Abs(qx) > 5 || Math.Abs(qy) > 5 || (Math.Abs(qx) == 5 && Math.Abs(qy) == 5))
                            continue;
                        bool checker = ((qx + qy) & 1) == 0;
                        byte r = (byte)Math.Clamp(baseCol.R - (checker ? 0 : 35), 0, 255);
                        byte g = (byte)Math.Clamp(baseCol.G - (checker ? 0 : 35), 0, 255);
                        byte b = (byte)Math.Clamp(baseCol.B - (checker ? 0 : 35), 0, 255);
                        img.SetPixel(x, y, r, g, b, 255);
                        continue;
                    }

                    float dist = kind switch
                    {
                        0 => MathF.Sqrt(nx * nx + ny * ny),
                        1 => MathF.Abs(nx) + MathF.Abs(ny),
                        2 => MathF.Max(MathF.Abs(nx), ny * 0.9f + 0.1f * nx * nx),
                        3 => MathF.Pow(MathF.Pow(MathF.Abs(nx), 4) + MathF.Pow(MathF.Abs(ny), 4), 0.25f),
                        _ => MathF.Sqrt(nx * nx + ny * ny) * (0.75f + 0.25f * MathF.Cos(4f * MathF.Atan2(ny, nx))) // Star particle
                    };

                    if (dist > 1.08f) continue;

                    float alpha = kind == 5
                        ? Math.Clamp((1.05f - dist) * 2.2f, 0f, 1f) // Soft VFX falloff
                        : Math.Clamp((1.05f - dist) * 6.5f, 0f, 1f);
                    float grad = Math.Clamp(0.55f + 0.45f * (-ny * 0.7f - nx * 0.3f), 0f, 1f);
                    float rim = Math.Clamp(1f - MathF.Abs(dist - 0.85f) * 6f, 0f, 1f);

                    byte pr = (byte)Math.Clamp((int)(baseCol.R * grad + accentCol.R * rim * 0.55f), 0, 255);
                    byte pg = (byte)Math.Clamp((int)(baseCol.G * grad + accentCol.G * rim * 0.55f), 0, 255);
                    byte pb = (byte)Math.Clamp((int)(baseCol.B * grad + accentCol.B * rim * 0.55f), 0, 255);
                    byte pa = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
                    if (pa == 0) continue;

                    img.SetPixel(x, y, pr, pg, pb, pa);
                }
            }

            var pivot = kind == 2 ? new Vec2(0.5f, 1.0f) : new Vec2(0.5f, 0.5f);
            sprites.Add(new SpriteInput($"{prefix}_{i:D2}", img, pivot));
        }

        // Add 8 realistic duplicate animation frames (same trimmed content, different names/pivots)
        for (int d = 0; d < 8; d++)
        {
            var orig = sprites[d];
            sprites.Add(new SpriteInput($"{orig.Name}_anim_dup", orig.Image.Clone(), orig.PivotNormalized));
        }

        return sprites;
    }

    private static RgbaImage RenderForDisplay(AtlasPage page, bool showBlockGrid, bool showHulls, int gridStep)
    {
        var atlas = page.Image;
        var dst = new RgbaImage(atlas.Width, atlas.Height);
        for (int y = 0; y < atlas.Height; y++)
        {
            for (int x = 0; x < atlas.Width; x++)
            {
                bool checker = ((x >> 3) + (y >> 3)) % 2 == 0;
                byte bg = checker ? (byte)18 : (byte)25;

                var (r, g, b, a) = atlas.GetPixel(x, y);
                float af = a / 255f;
                byte outR = (byte)Math.Clamp((int)(r * af + bg * (1f - af)), 0, 255);
                byte outG = (byte)Math.Clamp((int)(g * af + bg * (1f - af)), 0, 255);
                byte outB = (byte)Math.Clamp((int)(b * af + bg * (1f - af)), 0, 255);

                if (showBlockGrid && gridStep > 1 && (x % gridStep == 0 || y % gridStep == 0))
                {
                    outR = (byte)Math.Min(255, outR + 10);
                    outG = (byte)Math.Min(255, outG + 24);
                    outB = (byte)Math.Min(255, outB + 32);
                }

                dst.SetPixel(x, y, outR, outG, outB, 255);
            }
        }

        // Draw crisp emerald tight convex hull outlines over each sprite
        if (showHulls)
        {
            foreach (var sp in page.Sprites)
            {
                if (sp.PolygonHull is null) continue;
                var verts = sp.PolygonHull.Vertices;
                for (int i = 0; i < verts.Count; i++)
                {
                    var a = verts[i];
                    var b = verts[(i + 1) % verts.Count];
                    DrawLine(dst,
                        (int)MathF.Round(sp.AtlasRect.X + a.X),
                        (int)MathF.Round(sp.AtlasRect.Y + a.Y),
                        (int)MathF.Round(sp.AtlasRect.X + b.X),
                        (int)MathF.Round(sp.AtlasRect.Y + b.Y),
                        52, 211, 153);
                }
            }
        }

        return dst;
    }

    private static void DrawLine(RgbaImage img, int x0, int y0, int x1, int y1, byte r, byte g, byte b)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;

        while (true)
        {
            if ((uint)x0 < (uint)img.Width && (uint)y0 < (uint)img.Height)
                img.SetPixel(x0, y0, r, g, b, 255);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    private static RgbaImage BuildVisualComparisonStrip(
        AtlasPage naive, AtlasPage engine, AtlasPage forge, string spriteName, int mipLevel, int zoom, bool ignoreAlpha)
    {
        var pNaive = CropZoomed(naive, spriteName, mipLevel, zoom, ignoreAlpha);
        var pEngine = CropZoomed(engine, spriteName, mipLevel, zoom, ignoreAlpha);
        var pForge = CropZoomed(forge, spriteName, mipLevel, zoom, ignoreAlpha);

        int panelW = Math.Max(pNaive.Width, Math.Max(pEngine.Width, pForge.Width));
        int panelH = Math.Max(pNaive.Height, Math.Max(pEngine.Height, pForge.Height));
        int gap = 16;
        int totalW = panelW * 3 + gap * 4;
        int totalH = panelH + gap * 2;

        var strip = new RgbaImage(totalW, totalH);
        for (int i = 0; i < strip.Pixels.Length; i += 4)
        {
            strip.Pixels[i] = 15;
            strip.Pixels[i + 1] = 23;
            strip.Pixels[i + 2] = 42;
            strip.Pixels[i + 3] = 255;
        }

        strip.Blit(pNaive, gap, gap);
        strip.Blit(pEngine, gap * 2 + panelW, gap);
        strip.Blit(pForge, gap * 3 + panelW * 2, gap);
        return strip;
    }

    private static RgbaImage CropZoomed(AtlasPage page, string spriteName, int mipLevel, int zoom, bool ignoreAlpha)
    {
        var sp = page.Sprites.First(s => s.Name == spriteName);
        var img = page.MipChain[Math.Min(mipLevel, page.MipChain.Count - 1)];
        int scale = 1 << mipLevel;

        int pad = 2;
        int sx = Math.Max(0, sp.AtlasRect.X / scale - pad);
        int sy = Math.Max(0, sp.AtlasRect.Y / scale - pad);
        int sw = Math.Min(img.Width - sx, Math.Max(4, sp.AtlasRect.Width / scale + pad * 2));
        int sh = Math.Min(img.Height - sy, Math.Max(4, sp.AtlasRect.Height / scale + pad * 2));

        var zoomed = new RgbaImage(sw * zoom, sh * zoom);
        for (int y = 0; y < sh; y++)
        {
            for (int x = 0; x < sw; x++)
            {
                var (r, g, b, a) = img.GetPixel(sx + x, sy + y);
                byte outR, outG, outB;
                if (ignoreAlpha)
                {
                    outR = r; outG = g; outB = b;
                }
                else
                {
                    float af = a / 255f;
                    outR = (byte)Math.Clamp((int)(r * af + 215 * (1f - af)), 0, 255);
                    outG = (byte)Math.Clamp((int)(g * af + 225 * (1f - af)), 0, 255);
                    outB = (byte)Math.Clamp((int)(b * af + 238 * (1f - af)), 0, 255);
                }

                for (int zy = 0; zy < zoom; zy++)
                    for (int zx = 0; zx < zoom; zx++)
                        zoomed.SetPixel(x * zoom + zx, y * zoom + zy, outR, outG, outB, 255);
            }
        }
        return zoomed;
    }

    private static string BuildMarkdownReport(
        QualityReport[] suite4, QualityReport[] suite5, QualityReport[] suite6, double speedup, int ktx2RawBytes, int ktx2ZlibBytes)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("# AtlasForge v3.0 Profiling Benchmark Report");
        sb.AppendLine();
        sb.AppendLine("- **Corpus:** 56 game sprites (48 unique across 6 archetypes + 8 duplicate animation frames)");
        sb.AppendLine(string.Format(inv, "- **CPU Exact O(N) Voronoi EDT vs JFA+1 Speedup:** **{0:F2}x**", speedup));
        double savings = (1.0 - (double)ktx2ZlibBytes / ktx2RawBytes) * 100.0;
        sb.AppendLine(string.Format(
            inv,
            "- **Native KTX 2.0 (4 isolated mip levels):** {0:F1} KB raw -> **{1:F1} KB** with ZLIB supercompression (**-{2:F1}%**)",
            ktx2RawBytes / 1024.0,
            ktx2ZlibBytes / 1024.0,
            savings));
        sb.AppendLine();
        AppendMdTable(sb, inv, "## Suite A: 4x4 Block Codec (BC7 / ASTC 4x4 / BasisU KTX2 UASTC)", suite4);
        sb.AppendLine();
        AppendMdTable(sb, inv, "## Suite B: 5x5 Block Codec (Mobile ASTC 5x5 Sweet Spot @ 5.12 bpp)", suite5);
        sb.AppendLine();
        AppendMdTable(sb, inv, "## Suite C: 6x6 Block Codec (Mobile ASTC 6x6 @ 3.56 bpp)", suite6);
        return sb.ToString();
    }

    private static void AppendMdTable(StringBuilder sb, CultureInfo inv, string heading, QualityReport[] reports)
    {
        sb.AppendLine(heading);
        sb.AppendLine();
        sb.AppendLine("| Pipeline | Unique / Dup | Sprite Util % | Overdraw Saved % | PSNR (dB) | Worst-Blk | SSIM | X-Blks | DP-Risk | Fringe MSE | Mip1 | Mip2 | Mip3 | Build (ms) |");
        sb.AppendLine("| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |");
        foreach (var r in reports)
        {
            double worstPsnr = r.BlockDiagnostics?.WorstBlockPsnrDb ?? 0.0;
            int dpRisk = r.BlockDiagnostics?.DualPlaneRiskBlockCount ?? 0;
            sb.AppendLine(string.Format(
                inv,
                "| {0} | {1} / {2} | {3:F1}% | {4:F1}% | {5:F2} | {6:F1} | {7:F4} | {8} | {9} | {10:F2} | {11:F2} | {12:F2} | {13:F2} | {14:F1} |",
                r.PipelineName,
                r.UniqueSpritesPacked,
                r.DeduplicatedAliasCount,
                r.SpriteAreaUtilizationPercent,
                r.AverageOverdrawReductionPercent,
                r.BlockCompressedPsnrDb,
                worstPsnr,
                r.BlockCompressedSsim,
                r.CrossContaminatedBlocks,
                dpRisk,
                r.AlphaFringeHaloMse,
                r.Mip1BleedMse,
                r.Mip2BleedMse,
                r.Mip3BleedMse,
                r.BuildTimeMs));
        }
    }

    private static void PrintConsoleTable(string title, QualityReport[] reports)
    {
        Console.WriteLine();
        Console.WriteLine($"=== {title} ===");
        Console.WriteLine($"{"Pipeline",-44} | {"Uniq/Dup",8} | {"SpUt%",5} | {"Ovr%",5} | {"PSNR",5} | {"SSIM",6} | {"XBlk",5} | {"Fringe",7} | {"Mip1",6} | {"Mip2",6} | {"Mip3",6} | {"ms",6}");
        Console.WriteLine(new string('-', 140));
        foreach (var r in reports)
        {
            Console.WriteLine(
                $"{r.PipelineName,-44} | {r.UniqueSpritesPacked,3}/{r.DeduplicatedAliasCount,-4} | {r.SpriteAreaUtilizationPercent,5:F1} | {r.AverageOverdrawReductionPercent,5:F1} | {r.BlockCompressedPsnrDb,5:F2} | {r.BlockCompressedSsim,6:F4} | {r.CrossContaminatedBlocks,5} | {r.AlphaFringeHaloMse,7:F2} | {r.Mip1BleedMse,6:F2} | {r.Mip2BleedMse,6:F2} | {r.Mip3BleedMse,6:F2} | {r.BuildTimeMs,6:F1}");
        }
    }
}

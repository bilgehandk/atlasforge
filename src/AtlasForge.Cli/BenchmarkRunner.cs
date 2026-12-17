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

        var corpus = GenerateSyntheticGameCorpus(48);
        var pipeline = AtlasPipeline.CreateDefault();
        var profiler = new AtlasQualityProfiler();

        // 1. Baseline A: Naive Atlas (no trim, arbitrary coords, 0px pad, straight alpha, post-pack sRGB box mips)
        var naiveOpts = new AtlasOptions
        {
            AtlasName = "naive_atlas",
            MaxPageSize = 2048,
            PowerOfTwo = true,
            Padding = 0,
            BlockSize = 1,
            EnableTrimming = false,
            AllowRotation = false,
            EnableJfaDilation = false,
            PremultiplyAlpha = false,
            MipLevels = 3,
            MipFilter = MipFilter.Box,
            IsolatedPerSpriteMipmaps = false,
            LinearSpaceMipmaps = false
        };

        // 2. Baseline B: Standard Engine Default (Unity / Stride / Godot style: 2px transparent pad, no block align, post-pack sRGB mips)
        var engineOpts = new AtlasOptions
        {
            AtlasName = "engine_atlas",
            MaxPageSize = 2048,
            PowerOfTwo = true,
            Padding = 2,
            BlockSize = 1,
            EnableTrimming = true,
            AllowRotation = true,
            EnableJfaDilation = false,
            SimpleEdgeExtrudeFallback = false,
            PremultiplyAlpha = false,
            MipLevels = 3,
            MipFilter = MipFilter.Box,
            IsolatedPerSpriteMipmaps = false,
            LinearSpaceMipmaps = false
        };

        // 3. AtlasForge: Tight trim + 4x4/8x8 Block-Aligned MaxRects + JFA Voronoi Dilation + Isolated Linear-Light Lanczos-2 Mips
        var forgeOpts = new AtlasOptions
        {
            AtlasName = "atlasforge",
            MaxPageSize = 2048,
            PowerOfTwo = true,
            Padding = 4,
            BlockSize = 4,
            EnableTrimming = true,
            AllowRotation = true,
            EnableJfaDilation = true,
            PremultiplyAlpha = false,
            MipLevels = 3,
            MipFilter = MipFilter.Lanczos2,
            IsolatedPerSpriteMipmaps = true,
            LinearSpaceMipmaps = true
        };

        var (naiveRes, naiveTrim) = pipeline.Build(corpus, naiveOpts);
        var (engineRes, engineTrim) = pipeline.Build(corpus, engineOpts);
        var (forgeRes, forgeTrim) = pipeline.Build(corpus, forgeOpts);

        var naiveReport = profiler.Profile("Naive Atlas (0px pad, Straight Alpha)", naiveRes, naiveTrim, simulatedBlockSize: 4);
        var engineReport = profiler.Profile("Standard Engine (2px clamp, Unaligned)", engineRes, engineTrim, simulatedBlockSize: 4);
        var forgeReport = profiler.Profile("AtlasForge (Block-Aligned + JFA + Linear PMA)", forgeRes, forgeTrim, simulatedBlockSize: 4);

        // Save benchmark JSON
        var summary = new
        {
            generatedUtc = DateTime.UtcNow.ToString("O"),
            corpusSpriteCount = corpus.Count,
            simulatedBlockSize = 4,
            reports = new[] { naiveReport, engineReport, forgeReport }
        };
        File.WriteAllText(Path.Combine(docsAssetsDir, "benchmark-results.json"), JsonSerializer.Serialize(summary, JsonOptions));

        // Save visual atlases (with dark checkerboard background for crisp web viewing)
        PngCodec.Save(Path.Combine(docsAssetsDir, "atlas-naive.png"), RenderForDisplay(naiveRes.Pages[0].Image, showBlockGrid: false));
        PngCodec.Save(Path.Combine(docsAssetsDir, "atlas-forge.png"), RenderForDisplay(forgeRes.Pages[0].Image, showBlockGrid: true));

        // Save 6x zoomed visual comparison strip: Silhouette Bilinear + Block-Compression Fringe (Naive vs Engine vs AtlasForge)
        var fringeStrip = BuildVisualComparisonStrip(naiveRes.Pages[0], engineRes.Pages[0], forgeRes.Pages[0], "orb_00", mipLevel: 0, zoom: 5, ignoreAlpha: false);
        PngCodec.Save(Path.Combine(docsAssetsDir, "comparison-fringe.png"), fringeStrip);

        // Save 5x zoomed raw RGB channel view (ignoring alpha) so JFA Voronoi RGB dilation is unmistakably visible!
        var jfaRgbStrip = BuildVisualComparisonStrip(naiveRes.Pages[0], engineRes.Pages[0], forgeRes.Pages[0], "orb_00", mipLevel: 0, zoom: 5, ignoreAlpha: true);
        PngCodec.Save(Path.Combine(docsAssetsDir, "comparison-jfa-rgb.png"), jfaRgbStrip);

        // Save 10x zoomed visual comparison strip: Mip Level 2 Bleed (Naive vs Engine vs AtlasForge)
        var mipStrip = BuildVisualComparisonStrip(naiveRes.Pages[0], engineRes.Pages[0], forgeRes.Pages[0], "orb_00", mipLevel: 2, zoom: 10, ignoreAlpha: false);
        PngCodec.Save(Path.Combine(docsAssetsDir, "comparison-mipbleed.png"), mipStrip);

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
            var files = exporter.ExportFiles(forgeRes);
            foreach (var (relPath, content) in files)
            {
                // Keep Godot sample concise (first 4 sprites) so repo stays tidy
                if (exporter.EngineName == "Godot4" && !relPath.Contains("_00") && !relPath.Contains("_01") && !relPath.Contains("_02") && !relPath.Contains("_03"))
                    continue;
                var fullPath = Path.Combine(examplesDir, relPath);
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(fullPath, content);
            }
        }

        PrintConsoleTable(naiveReport, engineReport, forgeReport);
    }

    public static List<SpriteInput> GenerateSyntheticGameCorpus(int count)
    {
        var rng = new Random(20260401);
        var sprites = new List<SpriteInput>(count);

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

        for (int i = 0; i < count; i++)
        {
            int kind = i % 4;
            int w = 44 + (i * 17) % 84;
            int h = 44 + (i * 23) % 84;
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
                _ => "ui_badge"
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
                    float dist = kind switch
                    {
                        0 => MathF.Sqrt(nx * nx + ny * ny),                                     // Antialiased glowing orb
                        1 => MathF.Abs(nx) + MathF.Abs(ny),                                     // Sharp diamond crystal
                        2 => MathF.Max(MathF.Abs(nx), ny * 0.9f + 0.1f * nx * nx),              // Shield silhouette
                        _ => MathF.Pow(MathF.Pow(MathF.Abs(nx), 4) + MathF.Pow(MathF.Abs(ny), 4), 0.25f) // Squircle UI badge
                    };

                    if (dist > 1.08f)
                        continue; // Transparent (0, 0, 0, 0)

                    float alpha = Math.Clamp((1.05f - dist) * 6.5f, 0f, 1f);
                    float grad = Math.Clamp(0.55f + 0.45f * (-ny * 0.7f - nx * 0.3f), 0f, 1f);
                    float rim = Math.Clamp(1f - MathF.Abs(dist - 0.85f) * 6f, 0f, 1f);

                    byte r = (byte)Math.Clamp((int)(baseCol.R * grad + accentCol.R * rim * 0.55f), 0, 255);
                    byte g = (byte)Math.Clamp((int)(baseCol.G * grad + accentCol.G * rim * 0.55f), 0, 255);
                    byte b = (byte)Math.Clamp((int)(baseCol.B * grad + accentCol.B * rim * 0.55f), 0, 255);
                    byte a = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);

                    img.SetPixel(x, y, r, g, b, a);
                }
            }

            // Use realistic non-center pivots (e.g., bottom-middle for standing sprites)
            var pivot = kind == 2 ? new Vec2(0.5f, 1.0f) : new Vec2(0.5f, 0.5f);
            sprites.Add(new SpriteInput($"{prefix}_{i:D2}", img, pivot));
        }

        _ = rng;
        return sprites;
    }

    private static RgbaImage RenderForDisplay(RgbaImage atlas, bool showBlockGrid)
    {
        var dst = new RgbaImage(atlas.Width, atlas.Height);
        for (int y = 0; y < atlas.Height; y++)
        {
            for (int x = 0; x < atlas.Width; x++)
            {
                bool checker = ((x >> 3) + (y >> 3)) % 2 == 0;
                byte bg = checker ? (byte)22 : (byte)30;

                var (r, g, b, a) = atlas.GetPixel(x, y);
                float af = a / 255f;
                byte outR = (byte)Math.Clamp((int)(r * af + bg * (1f - af)), 0, 255);
                byte outG = (byte)Math.Clamp((int)(g * af + bg * (1f - af)), 0, 255);
                byte outB = (byte)Math.Clamp((int)(b * af + bg * (1f - af)), 0, 255);

                if (showBlockGrid && (x % 16 == 0 || y % 16 == 0))
                {
                    outR = (byte)Math.Min(255, outR + 12);
                    outG = (byte)Math.Min(255, outG + 28);
                    outB = (byte)Math.Min(255, outB + 36);
                }

                dst.SetPixel(x, y, outR, outG, outB, 255);
            }
        }
        return dst;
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
                    outR = r;
                    outG = g;
                    outB = b;
                }
                else
                {
                    // Composite over light-slate background so dark alpha fringes & neighbor bleeds pop visibly!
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

    private static void PrintConsoleTable(params QualityReport[] reports)
    {
        Console.WriteLine();
        Console.WriteLine("=== AtlasForge Profiling Benchmark Report (48-Sprite Corpus, 4x4 Block Codec) ===");
        Console.WriteLine($"{"Pipeline",-48} | {"Util%",6} | {"PSNR",6} | {"SSIM",6} | {"X-Blks",6} | {"X-MSE",6} | {"Fringe",7} | {"Mip1",6} | {"Mip2",6} | {"ms",6}");
        Console.WriteLine(new string('-', 128));
        foreach (var r in reports)
        {
            Console.WriteLine(
                $"{r.PipelineName,-48} | {r.AreaUtilizationPercent,6:F1} | {r.BlockCompressedPsnrDb,6:F2} | {r.BlockCompressedSsim,6:F4} | {r.CrossContaminatedBlocks,6} | {r.CrossSpriteBlockBleedMse,6:F2} | {r.AlphaFringeHaloMse,7:F2} | {r.Mip1BleedMse,6:F2} | {r.Mip2BleedMse,6:F2} | {r.BuildTimeMs,6:F1}");
        }
        Console.WriteLine();
    }
}

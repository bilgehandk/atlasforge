using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;
using AtlasForge.Core.Processing;

namespace AtlasForge.Core.Profiling;

/// <summary>
/// Measures sprite atlas visual fidelity (PSNR, SSIM, cross-sprite block bleed, alpha-fringe halo, mipmap bleed)
/// and GPU memory / bandwidth budgets across compression formats.
/// </summary>
public sealed class AtlasQualityProfiler : IQualityProfiler
{
    public QualityReport Profile(
        string pipelineName,
        AtlasBuildResult buildResult,
        IReadOnlyDictionary<string, TrimmedSprite> sourceLookup,
        int simulatedBlockSize = 4)
    {
        long totalPixels = buildResult.Pages.Sum(p => (long)p.Width * p.Height);
        double avgUtil = buildResult.Pages.Count > 0
            ? buildResult.Pages.Average(p => p.AreaUtilizationPercent)
            : 0.0;

        double totalPsnrSqErr = 0;
        long totalVisibleSamples = 0;
        double ssimSum = 0;
        int ssimWindows = 0;

        double crossBleedSqErr = 0;
        long crossBleedSamples = 0;
        int totalCrossBlocks = 0;

        double fringeSqErr = 0;
        long fringeSamples = 0;

        double mip1SqErr = 0;
        long mip1Samples = 0;
        double mip2SqErr = 0;
        long mip2Samples = 0;

        foreach (var page in buildResult.Pages)
        {
            // Build per-pixel sprite owner map (-1 = empty gutter)
            var ownerMap = new int[page.Width * page.Height];
            Array.Fill(ownerMap, -1);
            for (int sIdx = 0; sIdx < page.Sprites.Count; sIdx++)
            {
                var r = page.Sprites[sIdx].AtlasRect;
                for (int y = r.Y; y < r.Bottom && y < page.Height; y++)
                {
                    int row = y * page.Width;
                    for (int x = r.X; x < r.Right && x < page.Width; x++)
                        ownerMap[row + x] = sIdx;
                }
            }

            // 1. Simulate GPU B x B block compression (BC7 / ASTC / ETC2 endpoint-line quantization)
            var compressed = SimulateBlockCompression(page.Image, simulatedBlockSize, ownerMap, out int crossBlocks, out var crossBlockMask);
            totalCrossBlocks += crossBlocks;

            // Measure PSNR, SSIM, and Cross-Sprite Block-Bleed MSE on visible sprite pixels
            foreach (var sp in page.Sprites)
            {
                var r = sp.AtlasRect;
                for (int y = r.Y; y < r.Bottom && y < page.Height; y++)
                {
                    for (int x = r.X; x < r.Right && x < page.Width; x++)
                    {
                        var (or, og, ob, oa) = page.Image.GetPixel(x, y);
                        if (oa == 0) continue;

                        var (cr, cg, cb, ca) = compressed.GetPixel(x, y);
                        double dr = or - cr;
                        double dg = og - cg;
                        double db = ob - cb;
                        double da = oa - ca;
                        double err = (dr * dr + dg * dg + db * db + da * da) * 0.25;

                        totalPsnrSqErr += err;
                        totalVisibleSamples++;

                        int bx = x / simulatedBlockSize;
                        int by = y / simulatedBlockSize;
                        if (crossBlockMask[by * ((page.Width + simulatedBlockSize - 1) / simulatedBlockSize) + bx])
                        {
                            crossBleedSqErr += err;
                            crossBleedSamples++;
                        }
                    }
                }

                // Local 4x4 SSIM on sprite interior + silhouette
                AccumulateSsim(page.Image, compressed, r, ref ssimSum, ref ssimWindows);
            }

            // 2. Measure Alpha-Fringe Halo MSE (bilinear half-texel sample across silhouette boundary)
            foreach (var sp in page.Sprites)
            {
                var r = sp.AtlasRect;
                for (int y = r.Y; y < r.Bottom && y < page.Height; y++)
                {
                    for (int x = r.X; x < r.Right && x < page.Width; x++)
                    {
                        var (pr, pg, pb, pa) = page.Image.GetPixel(x, y);
                        if (pa == 0) continue; // silhouette pixel with non-zero alpha

                        // Check 4-connected neighbors for transparent boundary
                        ReadOnlySpan<(int dx, int dy)> dirs = [(-1, 0), (1, 0), (0, -1), (0, 1)];
                        foreach (var (dx, dy) in dirs)
                        {
                            int nx = x + dx;
                            int ny = y + dy;
                            if ((uint)nx >= (uint)page.Width || (uint)ny >= (uint)page.Height) continue;
                            var (nr, ng, nb, na) = page.Image.GetPixel(nx, ny);
                            if (na > 0) continue;

                            // Bilinear 50/50 RGB sample at edge vs ideal edge color (pr, pg, pb)
                            double blendR = 0.5 * (pr + nr);
                            double blendG = 0.5 * (pg + ng);
                            double blendB = 0.5 * (pb + nb);

                            double dr = pr - blendR;
                            double dg = pg - blendG;
                            double db = pb - blendB;
                            fringeSqErr += (dr * dr + dg * dg + db * db) / 3.0;
                            fringeSamples++;
                        }
                    }
                }
            }

            // 3. Measure Mipmap Bleed MSE (Mip 1 & Mip 2 vs ground-truth isolated linear downsample)
            if (page.MipChain.Count > 1)
                MeasureMipBleed(page, 1, sourceLookup, buildResult.Options.MipFilter, ref mip1SqErr, ref mip1Samples);
            if (page.MipChain.Count > 2)
                MeasureMipBleed(page, 2, sourceLookup, buildResult.Options.MipFilter, ref mip2SqErr, ref mip2Samples);
        }

        double mse = totalVisibleSamples > 0 ? totalPsnrSqErr / totalVisibleSamples : 0.0;
        double psnr = mse <= 1e-9 ? 99.0 : 10.0 * Math.Log10((255.0 * 255.0) / mse);
        double ssim = ssimWindows > 0 ? ssimSum / ssimWindows : 1.0;
        double crossBleedMse = crossBleedSamples > 0 ? crossBleedSqErr / crossBleedSamples : 0.0;
        double fringeMse = fringeSamples > 0 ? fringeSqErr / fringeSamples : 0.0;
        double mip1Mse = mip1Samples > 0 ? mip1SqErr / mip1Samples : 0.0;
        double mip2Mse = mip2Samples > 0 ? mip2SqErr / mip2Samples : 0.0;

        bool hasMips = buildResult.Options.MipLevels > 1;
        var estimates = BuildCompressionEstimates(totalPixels, hasMips);

        return new QualityReport(
            pipelineName,
            buildResult.Pages.Count,
            (int)totalPixels,
            Math.Round(avgUtil, 2),
            Math.Round(buildResult.BuildTimeMs, 2),
            Math.Round(psnr, 2),
            Math.Round(ssim, 4),
            Math.Round(crossBleedMse, 3),
            totalCrossBlocks,
            Math.Round(fringeMse, 3),
            Math.Round(mip1Mse, 3),
            Math.Round(mip2Mse, 3),
            estimates);
    }

    /// <summary>
    /// Simulates GPU B x B block compression (BC7/ASTC/ETC2): fits a 2-endpoint color line across all pixels
    /// in each B x B block and quantizes each texel to 8 interpolated steps (3-bit index).
    /// This accurately models endpoint pollution from (0,0,0,0) transparent pixels and cross-sprite block sharing.
    /// </summary>
    public static RgbaImage SimulateBlockCompression(
        RgbaImage src, int blockSize, int[] ownerMap, out int crossContaminatedBlocks, out bool[] crossMask)
    {
        var dst = new RgbaImage(src.Width, src.Height);
        int blocksX = (src.Width + blockSize - 1) / blockSize;
        int blocksY = (src.Height + blockSize - 1) / blockSize;
        crossMask = new bool[blocksX * blocksY];
        crossContaminatedBlocks = 0;

        for (int by = 0; by < blocksY; by++)
        {
            int y0 = by * blockSize;
            int y1 = Math.Min(src.Height, y0 + blockSize);

            for (int bx = 0; bx < blocksX; bx++)
            {
                int x0 = bx * blockSize;
                int x1 = Math.Min(src.Width, x0 + blockSize);

                int firstOwner = -1;
                bool isCross = false;

                float minR = 255, minG = 255, minB = 255, minA = 255;
                float maxR = 0, maxG = 0, maxB = 0, maxA = 0;

                for (int y = y0; y < y1; y++)
                {
                    int row = y * src.Width;
                    for (int x = x0; x < x1; x++)
                    {
                        int owner = ownerMap[row + x];
                        if (owner >= 0)
                        {
                            if (firstOwner < 0) firstOwner = owner;
                            else if (firstOwner != owner) isCross = true;
                        }

                        var (r, g, b, a) = src.GetPixel(x, y);
                        if (r < minR) minR = r; if (r > maxR) maxR = r;
                        if (g < minG) minG = g; if (g > maxG) maxG = g;
                        if (b < minB) minB = b; if (b > maxB) maxB = b;
                        if (a < minA) minA = a; if (a > maxA) maxA = a;
                    }
                }

                if (isCross)
                {
                    crossMask[by * blocksX + bx] = true;
                    crossContaminatedBlocks++;
                }

                float spanR = maxR - minR;
                float spanG = maxG - minG;
                float spanB = maxB - minB;
                float lenSq = spanR * spanR + spanG * spanG + spanB * spanB;
                float spanA = maxA - minA;

                for (int y = y0; y < y1; y++)
                {
                    for (int x = x0; x < x1; x++)
                    {
                        var (r, g, b, a) = src.GetPixel(x, y);

                        byte qr, qg, qb;
                        if (lenSq < 1e-4f)
                        {
                            qr = (byte)minR;
                            qg = (byte)minG;
                            qb = (byte)minB;
                        }
                        else
                        {
                            float t = ((r - minR) * spanR + (g - minG) * spanG + (b - minB) * spanB) / lenSq;
                            t = MathF.Round(Math.Clamp(t, 0f, 1f) * 7f) / 7f; // 3-bit BC7/ASTC weight quantization
                            qr = (byte)Math.Clamp((int)MathF.Round(minR + t * spanR), 0, 255);
                            qg = (byte)Math.Clamp((int)MathF.Round(minG + t * spanG), 0, 255);
                            qb = (byte)Math.Clamp((int)MathF.Round(minB + t * spanB), 0, 255);
                        }

                        byte qa = spanA < 1e-4f
                            ? (byte)minA
                            : (byte)Math.Clamp((int)MathF.Round(minA + MathF.Round((a - minA) / spanA * 7f) / 7f * spanA), 0, 255);

                        dst.SetPixel(x, y, qr, qg, qb, qa);
                    }
                }
            }
        }

        return dst;
    }

    private static void AccumulateSsim(RgbaImage a, RgbaImage b, IntRect rect, ref double ssimSum, ref int windows)
    {
        const double C1 = (0.01 * 255) * (0.01 * 255);
        const double C2 = (0.03 * 255) * (0.03 * 255);
        const int win = 4;

        for (int y = rect.Y; y + win <= rect.Bottom && y + win <= a.Height; y += win)
        {
            for (int x = rect.X; x + win <= rect.Right && x + win <= a.Width; x += win)
            {
                double meanA = 0, meanB = 0;
                int n = 0;

                for (int wy = 0; wy < win; wy++)
                {
                    for (int wx = 0; wx < win; wx++)
                    {
                        var pa = a.GetPixel(x + wx, y + wy);
                        if (pa.A == 0) continue;
                        var pb = b.GetPixel(x + wx, y + wy);
                        double lumA = 0.299 * pa.R + 0.587 * pa.G + 0.114 * pa.B;
                        double lumB = 0.299 * pb.R + 0.587 * pb.G + 0.114 * pb.B;
                        meanA += lumA;
                        meanB += lumB;
                        n++;
                    }
                }

                if (n < 4) continue;
                meanA /= n;
                meanB /= n;

                double varA = 0, varB = 0, cov = 0;
                for (int wy = 0; wy < win; wy++)
                {
                    for (int wx = 0; wx < win; wx++)
                    {
                        var pa = a.GetPixel(x + wx, y + wy);
                        if (pa.A == 0) continue;
                        var pb = b.GetPixel(x + wx, y + wy);
                        double da = (0.299 * pa.R + 0.587 * pa.G + 0.114 * pa.B) - meanA;
                        double db = (0.299 * pb.R + 0.587 * pb.G + 0.114 * pb.B) - meanB;
                        varA += da * da;
                        varB += db * db;
                        cov += da * db;
                    }
                }

                varA /= n;
                varB /= n;
                cov /= n;

                double ssim = ((2 * meanA * meanB + C1) * (2 * cov + C2)) /
                              ((meanA * meanA + meanB * meanB + C1) * (varA + varB + C2));
                ssimSum += ssim;
                windows++;
            }
        }
    }

    private static void MeasureMipBleed(
        AtlasPage page,
        int mipLevel,
        IReadOnlyDictionary<string, TrimmedSprite> sourceLookup,
        MipFilter filter,
        ref double sqErr,
        ref long samples)
    {
        var mipAtlas = page.MipChain[mipLevel];
        int scale = 1 << mipLevel;

        foreach (var sp in page.Sprites)
        {
            // Ground-truth isolated linear downsample of this sprite alone
            var srcSlot = page.Image.Crop(sp.SlotRect.X, sp.SlotRect.Y, sp.SlotRect.Width, sp.SlotRect.Height);
            var gt = srcSlot;
            for (int l = 1; l <= mipLevel; l++)
            {
                gt = LinearPmaMipmapGenerator.Downsample(
                    gt, Math.Max(1, gt.Width >> 1), Math.Max(1, gt.Height >> 1),
                    filter, linearSpace: true, premultiplyAlpha: true);
            }

            int mx0 = sp.AtlasRect.X / scale;
            int my0 = sp.AtlasRect.Y / scale;
            int mw = Math.Max(1, sp.AtlasRect.Width / scale);
            int mh = Math.Max(1, sp.AtlasRect.Height / scale);

            int localOffX = (sp.AtlasRect.X - sp.SlotRect.X) / scale;
            int localOffY = (sp.AtlasRect.Y - sp.SlotRect.Y) / scale;

            for (int y = 0; y < mh; y++)
            {
                int ay = my0 + y;
                int gy = localOffY + y;
                if ((uint)ay >= (uint)mipAtlas.Height || (uint)gy >= (uint)gt.Height) continue;

                for (int x = 0; x < mw; x++)
                {
                    int ax = mx0 + x;
                    int gx = localOffX + x;
                    if ((uint)ax >= (uint)mipAtlas.Width || (uint)gx >= (uint)gt.Width) continue;

                    var g = gt.GetPixel(gx, gy);
                    if (g.A < 32) continue;
                    var a = mipAtlas.GetPixel(ax, ay);

                    double dr = g.R - a.R;
                    double dg = g.G - a.G;
                    double db = g.B - a.B;
                    sqErr += (dr * dr + dg * dg + db * db) / 3.0;
                    samples++;
                }
            }
        }
    }

    public static IReadOnlyList<CompressionEstimate> BuildCompressionEstimates(long totalPixels, bool hasMipmaps)
    {
        double mipFactor = hasMipmaps ? 1.333333 : 1.0;
        double effectivePixels = totalPixels * mipFactor;

        CompressionEstimate Est(CompressionTarget target, string label, double bpp, double diskRatio)
        {
            double vramBytes = effectivePixels * (bpp / 8.0);
            double vramMb = vramBytes / (1024.0 * 1024.0);
            double diskKb = (vramBytes * diskRatio) / 1024.0;
            // Approximate GPU texture read bandwidth at 60 fps assuming 1.5x overdraw across active atlas working set
            double bwMbSec = vramMb * 60.0 * 0.5;
            return new CompressionEstimate(
                target,
                label,
                Math.Round(bpp, 2),
                Math.Round(vramMb, 3),
                Math.Round(diskKb, 1),
                Math.Round(bwMbSec, 1));
        }

        return
        [
            Est(CompressionTarget.Rgba8Uncompressed, "Uncompressed RGBA8", 32.0, 0.42),
            Est(CompressionTarget.Bc7, "BC7 (Desktop / Console, 4x4)", 8.0, 0.72),
            Est(CompressionTarget.Astc4x4, "ASTC 4x4 (Mobile High-Fidelity)", 8.0, 0.74),
            Est(CompressionTarget.BasisUastcZstd, "BasisU KTX2 UASTC + Zstd (Universal)", 8.0, 0.34),
            Est(CompressionTarget.Astc6x6, "ASTC 6x6 (Mobile Balanced)", 3.56, 0.78),
            Est(CompressionTarget.Astc8x8, "ASTC 8x8 (Mobile Compact)", 2.0, 0.80),
            Est(CompressionTarget.BasisEtc1sZstd, "BasisU KTX2 ETC1S + Zstd (Ultra-Small)", 4.0, 0.14),
        ];
    }
}

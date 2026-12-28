using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;
using AtlasForge.Core.Processing;

namespace AtlasForge.Core.Profiling;

/// <summary>
/// Measures sprite atlas visual fidelity (4x4 BC7/ASTC4x4 and 6x6 ASTC6x6 block-compression PSNR &amp; SSIM,
/// cross-sprite block bleed, silhouette alpha-fringe halo, isolated Mip 1/2/3 bleed, convex-hull overdraw reduction)
/// and GPU VRAM / disk / 60 fps memory bandwidth budgets.
/// </summary>
public sealed class AtlasQualityProfiler : IQualityProfiler
{
    public QualityReport Profile(string pipelineName, AtlasBuildResult buildResult, int simulatedBlockSize = 4)
    {
        ArgumentNullException.ThrowIfNull(buildResult);
        if (simulatedBlockSize < 1) throw new ArgumentOutOfRangeException(nameof(simulatedBlockSize));

        long totalPixels = buildResult.Pages.Sum(p => (long)p.Width * p.Height);
        long totalSpritePixels = buildResult.Pages.Sum(p => p.Sprites.Sum(s => s.AtlasRect.Area));
        long totalSlotPixels = buildResult.Pages.Sum(p => p.Sprites.Sum(s => s.SlotRect.Area));

        double spriteUtil = totalPixels > 0 ? (totalSpritePixels * 100.0) / totalPixels : 0.0;
        double slotUtil = totalPixels > 0 ? (totalSlotPixels * 100.0) / totalPixels : 0.0;

        var hullReductions = buildResult.Pages
            .SelectMany(p => p.Sprites)
            .Where(s => s.PolygonHull is not null)
            .Select(s => s.PolygonHull!.OverdrawReductionPercent)
            .ToList();
        double avgOverdrawReduction = hullReductions.Count > 0 ? hullReductions.Average() : 0.0;

        int uniquePacked = buildResult.Pages.Sum(p => p.Sprites.Count);

        double totalPsnrSqErr = 0;
        long totalVisibleSamples = 0;
        double ssimSum = 0;
        int ssimWindows = 0;

        double crossBleedSqErr = 0;
        long crossBleedSamples = 0;
        int totalCrossBlocks = 0;

        double fringeSqErr = 0;
        long fringeSamples = 0;

        double mip1SqErr = 0; long mip1Samples = 0;
        double mip2SqErr = 0; long mip2Samples = 0;
        double mip3SqErr = 0; long mip3Samples = 0;

        double worstBlockPsnr = 99.0;
        int highErrorBlocks = 0;
        int dualPlaneRiskBlocks = 0;
        int evaluatedBlocks = 0;

        foreach (var page in buildResult.Pages)
        {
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

            var compressed = SimulateBlockCompression(page.Image, simulatedBlockSize, ownerMap, out int crossBlocks, out var crossBlockMask);
            totalCrossBlocks += crossBlocks;
            int blocksX = (page.Width + simulatedBlockSize - 1) / simulatedBlockSize;

            AccumulateBlockDiagnostics(
                page.Image, compressed, ownerMap, simulatedBlockSize,
                ref worstBlockPsnr, ref highErrorBlocks, ref dualPlaneRiskBlocks, ref evaluatedBlocks);

            foreach (var sp in page.Sprites)
            {
                var r = sp.AtlasRect;
                for (int y = r.Y; y < r.Bottom && y < page.Height; y++)
                {
                    for (int x = r.X; x < r.Right && x < page.Width; x++)
                    {
                        var orig = page.Image.GetPixel(x, y);
                        if (orig.A == 0) continue;

                        var comp = compressed.GetPixel(x, y);
                        double dr = orig.R - comp.R;
                        double dg = orig.G - comp.G;
                        double db = orig.B - comp.B;
                        double da = orig.A - comp.A;
                        double err = (dr * dr + dg * dg + db * db + da * da) * 0.25;

                        totalPsnrSqErr += err;
                        totalVisibleSamples++;

                        int bx = x / simulatedBlockSize;
                        int by = y / simulatedBlockSize;
                        if (crossBlockMask[by * blocksX + bx])
                        {
                            crossBleedSqErr += err;
                            crossBleedSamples++;
                        }
                    }
                }

                AccumulateSsim(page.Image, compressed, r, ref ssimSum, ref ssimWindows);
                AccumulateAlphaFringe(page.Image, r, ref fringeSqErr, ref fringeSamples);
            }

            // Measure pure cross-sprite mipmap bleed at Mip 1, Mip 2, and Mip 3
            // Compares atlas mip vs isolated single-sprite downsample using the SAME filter & color-space
            var opts = buildResult.Options;
            bool useSrgbTransfer = opts.UsesSrgbTransfer;
            if (page.MipChain.Count > 1)
                MeasureMipBleed(page, 1, opts.MipFilter, useSrgbTransfer, opts.PremultiplyAlpha, ref mip1SqErr, ref mip1Samples);
            if (page.MipChain.Count > 2)
                MeasureMipBleed(page, 2, opts.MipFilter, useSrgbTransfer, opts.PremultiplyAlpha, ref mip2SqErr, ref mip2Samples);
            if (page.MipChain.Count > 3)
                MeasureMipBleed(page, 3, opts.MipFilter, useSrgbTransfer, opts.PremultiplyAlpha, ref mip3SqErr, ref mip3Samples);
        }

        double mse = totalVisibleSamples > 0 ? totalPsnrSqErr / totalVisibleSamples : 0.0;
        double psnr = mse <= 1e-9 ? 99.0 : 10.0 * Math.Log10((255.0 * 255.0) / mse);
        double ssim = ssimWindows > 0 ? ssimSum / ssimWindows : 1.0;
        double crossBleedMse = crossBleedSamples > 0 ? crossBleedSqErr / crossBleedSamples : 0.0;
        double fringeMse = fringeSamples > 0 ? fringeSqErr / fringeSamples : 0.0;
        double mip1Mse = mip1Samples > 0 ? mip1SqErr / mip1Samples : 0.0;
        double mip2Mse = mip2Samples > 0 ? mip2SqErr / mip2Samples : 0.0;
        double mip3Mse = mip3Samples > 0 ? mip3SqErr / mip3Samples : 0.0;

        var estimates = BuildCompressionEstimates(totalPixels, buildResult.Options.MipLevels > 1);
        var diagnostics = new BlockDiagnostics(
            Math.Round(evaluatedBlocks > 0 ? worstBlockPsnr : 99.0, 2),
            highErrorBlocks,
            dualPlaneRiskBlocks,
            evaluatedBlocks);

        return new QualityReport(
            pipelineName,
            simulatedBlockSize,
            buildResult.Pages.Count,
            totalPixels,
            uniquePacked,
            buildResult.DeduplicatedAliasCount,
            Math.Round(spriteUtil, 2),
            Math.Round(slotUtil, 2),
            Math.Round(avgOverdrawReduction, 2),
            Math.Round(buildResult.BuildTimeMs, 2),
            Math.Round(psnr, 2),
            Math.Round(ssim, 4),
            Math.Round(crossBleedMse, 3),
            totalCrossBlocks,
            Math.Round(fringeMse, 3),
            Math.Round(mip1Mse, 3),
            Math.Round(mip2Mse, 3),
            Math.Round(mip3Mse, 3),
            estimates,
            diagnostics);
    }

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

                        var p = src.GetPixel(x, y);
                        if (p.R < minR) minR = p.R; if (p.R > maxR) maxR = p.R;
                        if (p.G < minG) minG = p.G; if (p.G > maxG) maxG = p.G;
                        if (p.B < minB) minB = p.B; if (p.B > maxB) maxB = p.B;
                        if (p.A < minA) minA = p.A; if (p.A > maxA) maxA = p.A;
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
                        var p = src.GetPixel(x, y);

                        byte qr, qg, qb;
                        if (lenSq < 1e-4f)
                        {
                            qr = (byte)minR;
                            qg = (byte)minG;
                            qb = (byte)minB;
                        }
                        else
                        {
                            float t = ((p.R - minR) * spanR + (p.G - minG) * spanG + (p.B - minB) * spanB) / lenSq;
                            t = MathF.Round(Math.Clamp(t, 0f, 1f) * 7f) / 7f;
                            qr = (byte)Math.Clamp((int)MathF.Round(minR + t * spanR), 0, 255);
                            qg = (byte)Math.Clamp((int)MathF.Round(minG + t * spanG), 0, 255);
                            qb = (byte)Math.Clamp((int)MathF.Round(minB + t * spanB), 0, 255);
                        }

                        byte qa = spanA < 1e-4f
                            ? (byte)minA
                            : (byte)Math.Clamp((int)MathF.Round(minA + MathF.Round((p.A - minA) / spanA * 7f) / 7f * spanA), 0, 255);

                        dst.SetPixel(x, y, qr, qg, qb, qa);
                    }
                }
            }
        }

        return dst;
    }

    private static void AccumulateAlphaFringe(RgbaImage image, IntRect rect, ref double fringeSqErr, ref long fringeSamples)
    {
        ReadOnlySpan<(int dx, int dy)> dirs = [(-1, 0), (1, 0), (0, -1), (0, 1)];

        for (int y = rect.Y; y < rect.Bottom && y < image.Height; y++)
        {
            for (int x = rect.X; x < rect.Right && x < image.Width; x++)
            {
                var p = image.GetPixel(x, y);
                if (p.A == 0) continue;

                foreach (var (dx, dy) in dirs)
                {
                    int nx = x + dx;
                    int ny = y + dy;
                    if ((uint)nx >= (uint)image.Width || (uint)ny >= (uint)image.Height) continue;
                    var n = image.GetPixel(nx, ny);
                    if (n.A > 0) continue;

                    double blendR = 0.5 * (p.R + n.R);
                    double blendG = 0.5 * (p.G + n.G);
                    double blendB = 0.5 * (p.B + n.B);

                    double dr = p.R - blendR;
                    double dg = p.G - blendG;
                    double db = p.B - blendB;
                    fringeSqErr += (dr * dr + dg * dg + db * db) / 3.0;
                    fringeSamples++;
                }
            }
        }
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
                        meanA += Luminance(pa);
                        meanB += Luminance(pb);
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
                        double da = Luminance(pa) - meanA;
                        double db = Luminance(pb) - meanB;
                        varA += da * da;
                        varB += db * db;
                        cov += da * db;
                    }
                }

                varA /= n;
                varB /= n;
                cov /= n;

                ssimSum += ((2 * meanA * meanB + C1) * (2 * cov + C2)) /
                           ((meanA * meanA + meanB * meanB + C1) * (varA + varB + C2));
                windows++;
            }
        }
    }

    private static double Luminance((byte R, byte G, byte B, byte A) p) =>
        0.299 * p.R + 0.587 * p.G + 0.114 * p.B;

    private static void MeasureMipBleed(
        AtlasPage page,
        int mipLevel,
        MipFilter filter,
        bool linearSpace,
        bool premultiplyAlpha,
        ref double sqErr,
        ref long samples)
    {
        var mipAtlas = page.MipChain[mipLevel];
        int scale = 1 << mipLevel;

        foreach (var sp in page.Sprites)
        {
            // Ground-truth isolated single-sprite mipmap using identical filter & color-space
            // so the metric measures PURE cross-sprite bleed (never conflating gamma curves)
            var isolated = page.Image.Crop(sp.SlotRect.X, sp.SlotRect.Y, sp.SlotRect.Width, sp.SlotRect.Height);
            for (int l = 1; l <= mipLevel; l++)
            {
                isolated = LinearPmaMipmapGenerator.Downsample(
                    isolated, Math.Max(1, isolated.Width >> 1), Math.Max(1, isolated.Height >> 1),
                    filter, linearSpace, premultiplyAlpha);
            }

            int mx0 = sp.AtlasRect.X >> mipLevel;
            int my0 = sp.AtlasRect.Y >> mipLevel;
            int mw = Math.Max(1, (sp.AtlasRect.Right + scale - 1) / scale - mx0);
            int mh = Math.Max(1, (sp.AtlasRect.Bottom + scale - 1) / scale - my0);

            int localOffX = (sp.AtlasRect.X - sp.SlotRect.X) >> mipLevel;
            int localOffY = (sp.AtlasRect.Y - sp.SlotRect.Y) >> mipLevel;

            for (int y = 0; y < mh; y++)
            {
                int ay = my0 + y;
                int gy = localOffY + y;
                if ((uint)ay >= (uint)mipAtlas.Height || (uint)gy >= (uint)isolated.Height) continue;

                for (int x = 0; x < mw; x++)
                {
                    int ax = mx0 + x;
                    int gx = localOffX + x;
                    if ((uint)ax >= (uint)mipAtlas.Width || (uint)gx >= (uint)isolated.Width) continue;

                    var g = isolated.GetPixel(gx, gy);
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

    private static void AccumulateBlockDiagnostics(
        RgbaImage orig,
        RgbaImage comp,
        int[] ownerMap,
        int blockSize,
        ref double worstBlockPsnr,
        ref int highErrorBlocks,
        ref int dualPlaneRiskBlocks,
        ref int evaluatedBlocks)
    {
        int blocksX = (orig.Width + blockSize - 1) / blockSize;
        int blocksY = (orig.Height + blockSize - 1) / blockSize;

        for (int by = 0; by < blocksY; by++)
        {
            int y0 = by * blockSize;
            int y1 = Math.Min(orig.Height, y0 + blockSize);

            for (int bx = 0; bx < blocksX; bx++)
            {
                int x0 = bx * blockSize;
                int x1 = Math.Min(orig.Width, x0 + blockSize);

                double blockSqErr = 0;
                int visibleCount = 0;
                int totalCount = 0;

                double sumL = 0, sumA = 0, sumR = 0, sumG = 0, sumB = 0;
                for (int y = y0; y < y1; y++)
                {
                    int row = y * orig.Width;
                    for (int x = x0; x < x1; x++)
                    {
                        var o = orig.GetPixel(x, y);
                        sumL += Luminance(o);
                        sumA += o.A;
                        sumR += o.R;
                        sumG += o.G;
                        sumB += o.B;
                        totalCount++;

                        if (ownerMap[row + x] >= 0 && o.A > 0)
                        {
                            var c = comp.GetPixel(x, y);
                            double dr = o.R - c.R;
                            double dg = o.G - c.G;
                            double db = o.B - c.B;
                            double da = o.A - c.A;
                            blockSqErr += (dr * dr + dg * dg + db * db + da * da) * 0.25;
                            visibleCount++;
                        }
                    }
                }

                if (visibleCount == 0)
                    continue;

                evaluatedBlocks++;
                double blockMse = blockSqErr / visibleCount;
                double blockPsnr = blockMse <= 1e-9 ? 99.0 : 10.0 * Math.Log10((255.0 * 255.0) / blockMse);
                if (blockPsnr < worstBlockPsnr)
                    worstBlockPsnr = blockPsnr;
                if (blockPsnr < 28.0)
                    highErrorBlocks++;

                // ASTC dual-plane risk: high uncorrelated RGB and alpha variance inside the same block
                // forces dual-plane weight splitting (reducing partition count and quantization bits).
                double meanL = sumL / totalCount;
                double meanA = sumA / totalCount;
                double meanR = sumR / totalCount;
                double meanG = sumG / totalCount;
                double meanB = sumB / totalCount;
                double varL = 0, varA = 0, covLA = 0, varRgb = 0;

                for (int y = y0; y < y1; y++)
                {
                    for (int x = x0; x < x1; x++)
                    {
                        var o = orig.GetPixel(x, y);
                        double dl = Luminance(o) - meanL;
                        double da = o.A - meanA;
                        double dr = o.R - meanR;
                        double dg = o.G - meanG;
                        double db = o.B - meanB;
                        varL += dl * dl;
                        varA += da * da;
                        covLA += dl * da;
                        varRgb += (dr * dr + dg * dg + db * db) / 3.0;
                    }
                }

                double stdA = Math.Sqrt(varA / totalCount);
                double stdRgb = Math.Sqrt(varRgb / totalCount);
                if (stdA >= 24.0 && stdRgb >= 24.0)
                {
                    double denom = Math.Sqrt(varL * varA);
                    double absCorr = denom > 1e-6 ? Math.Abs(covLA / denom) : 0.0;
                    if (absCorr < 0.65)
                        dualPlaneRiskBlocks++;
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
            // Mobile 60 fps texture read bandwidth assuming 1.5x overdraw across active atlas working set
            double bwMbSec = vramMb * 60.0 * 1.5;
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
            Est(CompressionTarget.Astc5x5, "ASTC 5x5 (Mobile High-Quality Sweet Spot)", 5.12, 0.76),
            Est(CompressionTarget.Astc6x6, "ASTC 6x6 (Mobile Balanced)", 3.56, 0.78),
            Est(CompressionTarget.Astc8x8, "ASTC 8x8 (Mobile Compact)", 2.0, 0.80),
        ];
    }
}

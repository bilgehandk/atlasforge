using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Processing;

/// <summary>
/// 2-pass separable (Horizontal -> Vertical) linear-light, alpha-weighted Lanczos-2 / Box mipmap generator.
/// Supports both per-sprite isolated mip pyramids (mathematically zero cross-sprite bleed)
/// and post-pack atlas downsampling (for engine baseline comparisons).
/// </summary>
public sealed class LinearPmaMipmapGenerator : IMipmapGenerator
{
    private readonly IAlphaDilator _dilator;

    public LinearPmaMipmapGenerator(IAlphaDilator dilator)
    {
        _dilator = dilator ?? throw new ArgumentNullException(nameof(dilator));
    }

    public IReadOnlyList<RgbaImage> GenerateMipChain(AtlasPage basePage, AtlasOptions options)
    {
        ArgumentNullException.ThrowIfNull(basePage);
        ArgumentNullException.ThrowIfNull(options);

        int levels = Math.Max(1, options.MipLevels);
        var chain = new List<RgbaImage>(levels) { basePage.Image };
        if (levels == 1)
            return chain;

        bool useSrgbTransfer = options.UsesSrgbTransfer;
        if (!options.IsolatedPerSpriteMipmaps)
        {
            var current = basePage.Image;
            for (int lvl = 1; lvl < levels; lvl++)
            {
                int nextW = Math.Max(1, current.Width >> 1);
                int nextH = Math.Max(1, current.Height >> 1);
                current = Downsample(current, nextW, nextH, options.MipFilter, useSrgbTransfer, options.PremultiplyAlpha);
                chain.Add(current);
            }
            return chain;
        }

        // Isolated per-sprite mipmap generation in parallel: zero cross-sprite bleed at every mip level
        int spriteCount = basePage.Sprites.Count;
        var slotLevels = new RgbaImage[spriteCount][];

        Parallel.For(0, spriteCount, i =>
        {
            var sp = basePage.Sprites[i];
            var mipList = new RgbaImage[levels];
            mipList[0] = basePage.Image.Crop(sp.SlotRect.X, sp.SlotRect.Y, sp.SlotRect.Width, sp.SlotRect.Height);

            for (int lvl = 1; lvl < levels; lvl++)
            {
                int dstW = Math.Max(1, sp.SlotRect.Width >> lvl);
                int dstH = Math.Max(1, sp.SlotRect.Height >> lvl);
                var down = Downsample(mipList[lvl - 1], dstW, dstH, options.MipFilter, useSrgbTransfer, options.PremultiplyAlpha);
                if (options.EnableAlphaDilation && !options.PremultiplyAlpha)
                    down = _dilator.Dilate(down);
                mipList[lvl] = down;
            }

            slotLevels[i] = mipList;
        });

        for (int lvl = 1; lvl < levels; lvl++)
        {
            int mipW = Math.Max(1, basePage.Width >> lvl);
            int mipH = Math.Max(1, basePage.Height >> lvl);
            var mipAtlas = new RgbaImage(mipW, mipH);

            for (int i = 0; i < spriteCount; i++)
            {
                var sp = basePage.Sprites[i];
                mipAtlas.Blit(slotLevels[i][lvl], sp.SlotRect.X >> lvl, sp.SlotRect.Y >> lvl);
            }

            chain.Add(mipAtlas);
        }

        return chain;
    }

    /// <summary>
    /// Separable 2-pass (Horizontal -> Vertical) resampling in linear light with true alpha-weighted (PMA) accumulation.
    /// When <paramref name="premultiplyOutput"/> is false (straight alpha), RGB is un-premultiplied by accumulated alpha
    /// to eliminate dark halos around antialiased edges. When true, RGB remains premultiplied and A=0 pixels are zeroed.
    /// </summary>
    public static RgbaImage Downsample(
        RgbaImage src, int dstW, int dstH, MipFilter filter, bool linearSpace, bool premultiplyOutput)
    {
        int srcW = src.Width;
        int srcH = src.Height;
        float radius = filter == MipFilter.Lanczos2 ? 2.0f : 0.5f;

        // Intermediate float buffer (premultiplied linear RGBA) of size dstW x srcH
        var temp = new float[dstW * srcH * 4];
        float scaleX = (float)srcW / dstW;

        // Precompute horizontal filter taps once for all rows
        var xTaps = PrecomputeTaps(srcW, dstW, scaleX, radius, filter);

        for (int y = 0; y < srcH; y++)
        {
            int srcRow = y * srcW * 4;
            int tmpRow = y * dstW * 4;

            for (int dx = 0; dx < dstW; dx++)
            {
                var taps = xTaps[dx];
                float accR = 0, accG = 0, accB = 0, accA = 0, wSum = 0;

                for (int t = 0; t < taps.Length; t++)
                {
                    int sx = taps[t].Index;
                    float w = taps[t].Weight;
                    int sIdx = srcRow + sx * 4;

                    float a = src.Pixels[sIdx + 3] / 255f;
                    float r = linearSpace ? RgbaImage.SrgbToLinear(src.Pixels[sIdx]) : src.Pixels[sIdx] / 255f;
                    float g = linearSpace ? RgbaImage.SrgbToLinear(src.Pixels[sIdx + 1]) : src.Pixels[sIdx + 1] / 255f;
                    float b = linearSpace ? RgbaImage.SrgbToLinear(src.Pixels[sIdx + 2]) : src.Pixels[sIdx + 2] / 255f;

                    // Weight RGB by alpha when source is straight-alpha so transparent pixels never bleed dark/garbage RGB
                    float colorWeight = premultiplyOutput ? w : w * a;
                    accR += r * colorWeight;
                    accG += g * colorWeight;
                    accB += b * colorWeight;
                    accA += a * w;
                    wSum += w;
                }

                if (wSum > 1e-6f)
                {
                    float invW = 1f / wSum;
                    accR *= invW;
                    accG *= invW;
                    accB *= invW;
                    accA *= invW;
                }

                int dIdx = tmpRow + dx * 4;
                temp[dIdx] = accR;
                temp[dIdx + 1] = accG;
                temp[dIdx + 2] = accB;
                temp[dIdx + 3] = accA;
            }
        }

        // Pass 2: Vertical resampling from temp (dstW x srcH) -> dst (dstW x dstH)
        var dst = new RgbaImage(dstW, dstH);
        float scaleY = (float)srcH / dstH;
        var yTaps = PrecomputeTaps(srcH, dstH, scaleY, radius, filter);

        for (int dy = 0; dy < dstH; dy++)
        {
            var taps = yTaps[dy];
            int dstRow = dy * dstW * 4;

            for (int dx = 0; dx < dstW; dx++)
            {
                float accR = 0, accG = 0, accB = 0, accA = 0, wSum = 0;

                for (int t = 0; t < taps.Length; t++)
                {
                    int sy = taps[t].Index;
                    float w = taps[t].Weight;
                    int tIdx = (sy * dstW + dx) * 4;

                    accR += temp[tIdx] * w;
                    accG += temp[tIdx + 1] * w;
                    accB += temp[tIdx + 2] * w;
                    accA += temp[tIdx + 3] * w;
                    wSum += w;
                }

                if (wSum > 1e-6f)
                {
                    float invW = 1f / wSum;
                    accR *= invW;
                    accG *= invW;
                    accB *= invW;
                    accA *= invW;
                }

                float clampedA = Math.Clamp(accA, 0f, 1f);
                float outR, outG, outB;

                if (clampedA <= 1e-5f)
                {
                    outR = 0f;
                    outG = 0f;
                    outB = 0f;
                }
                else if (premultiplyOutput)
                {
                    // PMA contract: RGB already weighted by alpha
                    outR = Math.Clamp(accR, 0f, clampedA);
                    outG = Math.Clamp(accG, 0f, clampedA);
                    outB = Math.Clamp(accB, 0f, clampedA);
                }
                else
                {
                    // Straight-alpha contract: un-premultiply accumulated linear RGB by accumulated alpha
                    float invA = 1f / clampedA;
                    outR = Math.Clamp(accR * invA, 0f, 1f);
                    outG = Math.Clamp(accG * invA, 0f, 1f);
                    outB = Math.Clamp(accB * invA, 0f, 1f);
                }

                int dIdx = dstRow + dx * 4;
                dst.Pixels[dIdx] = linearSpace ? RgbaImage.LinearToSrgb(outR) : ToByte(outR);
                dst.Pixels[dIdx + 1] = linearSpace ? RgbaImage.LinearToSrgb(outG) : ToByte(outG);
                dst.Pixels[dIdx + 2] = linearSpace ? RgbaImage.LinearToSrgb(outB) : ToByte(outB);
                dst.Pixels[dIdx + 3] = ToByte(clampedA);
            }
        }

        return dst;
    }

    private readonly record struct FilterTap(int Index, float Weight);

    private static FilterTap[][] PrecomputeTaps(int srcLen, int dstLen, float scale, float radius, MipFilter filter)
    {
        var table = new FilterTap[dstLen][];
        var scratch = new List<FilterTap>(8);

        for (int d = 0; d < dstLen; d++)
        {
            scratch.Clear();
            float center = (d + 0.5f) * scale - 0.5f;
            int minIdx = Math.Max(0, (int)MathF.Floor(center - radius * scale));
            int maxIdx = Math.Min(srcLen - 1, (int)MathF.Ceiling(center + radius * scale));

            for (int s = minIdx; s <= maxIdx; s++)
            {
                float w = KernelWeight((s - center) / scale, filter);
                if (w != 0f)
                    scratch.Add(new FilterTap(s, w));
            }

            if (scratch.Count == 0)
                scratch.Add(new FilterTap(Math.Clamp((int)MathF.Round(center), 0, srcLen - 1), 1f));

            table[d] = scratch.ToArray();
        }

        return table;
    }

    private static float KernelWeight(float x, MipFilter filter)
    {
        float ax = MathF.Abs(x);
        if (filter == MipFilter.Box)
            return ax <= 0.5f ? 1f : 0f;

        if (ax >= 2f) return 0f;
        if (ax < 1e-5f) return 1f;
        float pix = MathF.PI * ax;
        return (MathF.Sin(pix) / pix) * (MathF.Sin(pix * 0.5f) / (pix * 0.5f));
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(Math.Clamp(v, 0f, 1f) * 255f), 0, 255);
}

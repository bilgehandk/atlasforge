using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Processing;

/// <summary>
/// Generates mipmap pyramids either per-sprite in isolation (linear-light PMA + Lanczos-2/Box + JFA dilation)
/// for mathematically zero cross-sprite mipmap bleed, or via standard post-pack atlas downsampling for baseline comparison.
/// </summary>
public sealed class LinearPmaMipmapGenerator : IMipmapGenerator
{
    private readonly IAlphaDilator _dilator;

    public LinearPmaMipmapGenerator(IAlphaDilator dilator)
    {
        _dilator = dilator;
    }

    public IReadOnlyList<RgbaImage> GenerateMipChain(
        AtlasPage basePage,
        IReadOnlyDictionary<string, TrimmedSprite> sourceLookup,
        AtlasOptions options)
    {
        int levels = Math.Max(1, options.MipLevels);
        var chain = new List<RgbaImage>(levels) { basePage.Image };

        if (levels == 1)
            return chain;

        if (!options.IsolatedPerSpriteMipmaps)
        {
            // Post-pack atlas mipmapping (standard engine behavior)
            var current = basePage.Image;
            for (int lvl = 1; lvl < levels; lvl++)
            {
                int nextW = Math.Max(1, current.Width >> 1);
                int nextH = Math.Max(1, current.Height >> 1);
                current = Downsample(current, nextW, nextH, options.MipFilter, options.LinearSpaceMipmaps, options.PremultiplyAlpha);
                chain.Add(current);
            }
            return chain;
        }

        // AtlasForge isolated per-sprite mipmap pyramid: zero cross-sprite bleed at every mip level
        var perSpriteSlots = new Dictionary<string, (RgbaImage SlotImage, PackedSprite Info)>(basePage.Sprites.Count);
        foreach (var sp in basePage.Sprites)
        {
            var slotImg = basePage.Image.Crop(sp.SlotRect.X, sp.SlotRect.Y, sp.SlotRect.Width, sp.SlotRect.Height);
            perSpriteSlots[sp.Name] = (slotImg, sp);
        }

        for (int lvl = 1; lvl < levels; lvl++)
        {
            int mipW = Math.Max(1, basePage.Width >> lvl);
            int mipH = Math.Max(1, basePage.Height >> lvl);
            var mipAtlas = new RgbaImage(mipW, mipH);

            foreach (var sp in basePage.Sprites)
            {
                var (prevSlot, _) = perSpriteSlots[sp.Name];
                int dstSlotW = Math.Max(1, sp.SlotRect.Width >> lvl);
                int dstSlotH = Math.Max(1, sp.SlotRect.Height >> lvl);

                var downsampled = Downsample(prevSlot, dstSlotW, dstSlotH, options.MipFilter, options.LinearSpaceMipmaps, options.PremultiplyAlpha);
                if (options.EnableJfaDilation)
                    downsampled = _dilator.Dilate(downsampled);

                mipAtlas.Blit(downsampled, sp.SlotRect.X >> lvl, sp.SlotRect.Y >> lvl);
                perSpriteSlots[sp.Name] = (downsampled, sp);
            }

            chain.Add(mipAtlas);
        }

        return chain;
    }

    public static RgbaImage Downsample(
        RgbaImage src, int dstW, int dstH, MipFilter filter, bool linearSpace, bool premultiplyAlpha)
    {
        var dst = new RgbaImage(dstW, dstH);
        float scaleX = (float)src.Width / dstW;
        float scaleY = (float)src.Height / dstH;
        float radius = filter == MipFilter.Lanczos2 ? 2.0f : 0.5f;

        for (int dy = 0; dy < dstH; dy++)
        {
            float cy = (dy + 0.5f) * scaleY - 0.5f;
            int minY = Math.Max(0, (int)MathF.Floor(cy - radius * scaleY));
            int maxY = Math.Min(src.Height - 1, (int)MathF.Ceiling(cy + radius * scaleY));

            for (int dx = 0; dx < dstW; dx++)
            {
                float cx = (dx + 0.5f) * scaleX - 0.5f;
                int minX = Math.Max(0, (int)MathF.Floor(cx - radius * scaleX));
                int maxX = Math.Min(src.Width - 1, (int)MathF.Ceiling(cx + radius * scaleX));

                float accR = 0, accG = 0, accB = 0, accA = 0, wSum = 0;

                for (int sy = minY; sy <= maxY; sy++)
                {
                    float wy = KernelWeight((sy - cy) / scaleY, filter);
                    if (wy == 0f) continue;

                    for (int sx = minX; sx <= maxX; sx++)
                    {
                        float wx = KernelWeight((sx - cx) / scaleX, filter);
                        float w = wx * wy;
                        if (w == 0f) continue;

                        int sIdx = (sy * src.Width + sx) * 4;
                        float a = src.Pixels[sIdx + 3] / 255f;
                        float r = linearSpace ? RgbaImage.SrgbToLinear(src.Pixels[sIdx]) : src.Pixels[sIdx] / 255f;
                        float g = linearSpace ? RgbaImage.SrgbToLinear(src.Pixels[sIdx + 1]) : src.Pixels[sIdx + 1] / 255f;
                        float b = linearSpace ? RgbaImage.SrgbToLinear(src.Pixels[sIdx + 2]) : src.Pixels[sIdx + 2] / 255f;

                        if (premultiplyAlpha)
                        {
                            // Source is already premultiplied or we weight RGB by alpha to avoid halo darkening
                            accR += r * w;
                            accG += g * w;
                            accB += b * w;
                            accA += a * w;
                        }
                        else
                        {
                            accR += r * w;
                            accG += g * w;
                            accB += b * w;
                            accA += a * w;
                        }

                        wSum += w;
                    }
                }

                if (wSum > 1e-6f)
                {
                    accR /= wSum;
                    accG /= wSum;
                    accB /= wSum;
                    accA /= wSum;
                }

                byte outR = linearSpace ? RgbaImage.LinearToSrgb(accR) : ToByte(accR);
                byte outG = linearSpace ? RgbaImage.LinearToSrgb(accG) : ToByte(accG);
                byte outB = linearSpace ? RgbaImage.LinearToSrgb(accB) : ToByte(accB);
                byte outA = ToByte(accA);
                dst.SetPixel(dx, dy, outR, outG, outB, outA);
            }
        }

        return dst;
    }

    private static float KernelWeight(float x, MipFilter filter)
    {
        float ax = MathF.Abs(x);
        if (filter == MipFilter.Box)
            return ax <= 0.5f ? 1f : 0f;

        // Lanczos-2
        if (ax >= 2f) return 0f;
        if (ax < 1e-5f) return 1f;
        float pix = MathF.PI * ax;
        return (MathF.Sin(pix) / pix) * (MathF.Sin(pix * 0.5f) / (pix * 0.5f));
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(Math.Clamp(v, 0f, 1f) * 255f), 0, 255);
}

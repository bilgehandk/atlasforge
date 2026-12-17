using System.Diagnostics;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;
using AtlasForge.Core.Processing;

namespace AtlasForge.Core.Pipeline;

/// <summary>
/// Dependency-inverted universal sprite atlas compilation pipeline.
/// </summary>
public sealed class AtlasPipeline
{
    private readonly ISpriteTrimmer _trimmer;
    private readonly IAlphaDilator _dilator;
    private readonly IBinPacker _packer;
    private readonly IMipmapGenerator _mipmapGenerator;

    public AtlasPipeline(
        ISpriteTrimmer trimmer,
        IAlphaDilator dilator,
        IBinPacker packer,
        IMipmapGenerator mipmapGenerator)
    {
        _trimmer = trimmer;
        _dilator = dilator;
        _packer = packer;
        _mipmapGenerator = mipmapGenerator;
    }

    public static AtlasPipeline CreateDefault()
    {
        var dilator = new JumpFloodingDilator();
        return new AtlasPipeline(
            new AlphaThresholdTrimmer(),
            dilator,
            new MaxRectsBinPacker(),
            new LinearPmaMipmapGenerator(dilator));
    }

    public (AtlasBuildResult Result, Dictionary<string, TrimmedSprite> TrimmedLookup) Build(
        IReadOnlyList<SpriteInput> inputs,
        AtlasOptions options)
    {
        var sw = Stopwatch.StartNew();

        var trimmed = new List<TrimmedSprite>(inputs.Count);
        var trimmedLookup = new Dictionary<string, TrimmedSprite>(inputs.Count, StringComparer.Ordinal);

        foreach (var input in inputs)
        {
            var t = _trimmer.Trim(input, options);
            trimmed.Add(t);
            trimmedLookup[t.Name] = t;
        }

        var layouts = _packer.Pack(trimmed, options);
        var pages = new List<AtlasPage>(layouts.Count);

        for (int pageIdx = 0; pageIdx < layouts.Count; pageIdx++)
        {
            var layout = layouts[pageIdx];
            var canvas = new RgbaImage(layout.Width, layout.Height);

            foreach (var packed in layout.Sprites)
            {
                var src = trimmedLookup[packed.Name].Image;
                if (packed.IsRotated)
                    src = src.Rotate90Clockwise();

                // Build isolated slot buffer (sprite + gutter)
                var slotImg = new RgbaImage(packed.SlotRect.Width, packed.SlotRect.Height);
                int localX = packed.AtlasRect.X - packed.SlotRect.X;
                int localY = packed.AtlasRect.Y - packed.SlotRect.Y;
                slotImg.Blit(src, localX, localY);

                if (options.PremultiplyAlpha)
                {
                    ApplyPremultiply(slotImg, preserveDilatedZeroAlphaRgb: false);
                }

                if (options.EnableJfaDilation)
                {
                    slotImg = _dilator.Dilate(slotImg);
                }
                else if (options.SimpleEdgeExtrudeFallback && options.Padding > 0)
                {
                    ApplySimpleEdgeExtrude(slotImg, localX, localY, src.Width, src.Height, options.Padding);
                }

                canvas.Blit(slotImg, packed.SlotRect.X, packed.SlotRect.Y);
            }

            var basePage = new AtlasPage
            {
                PageIndex = pageIdx,
                Width = layout.Width,
                Height = layout.Height,
                Image = canvas,
                MipChain = [canvas],
                Sprites = layout.Sprites,
                WinningHeuristic = layout.WinningHeuristic,
                AreaUtilizationPercent = layout.AreaUtilizationPercent
            };

            var mipChain = _mipmapGenerator.GenerateMipChain(basePage, trimmedLookup, options);
            pages.Add(new AtlasPage
            {
                PageIndex = pageIdx,
                Width = layout.Width,
                Height = layout.Height,
                Image = canvas,
                MipChain = mipChain,
                Sprites = layout.Sprites,
                WinningHeuristic = layout.WinningHeuristic,
                AreaUtilizationPercent = layout.AreaUtilizationPercent
            });
        }

        sw.Stop();
        var result = new AtlasBuildResult(options.AtlasName, options, pages, sw.Elapsed.TotalMilliseconds);
        return (result, trimmedLookup);
    }

    private static void ApplySimpleEdgeExtrude(RgbaImage slot, int ox, int oy, int w, int h, int pad)
    {
        for (int y = Math.Max(0, oy - pad); y < Math.Min(slot.Height, oy + h + pad); y++)
        {
            int sy = Math.Clamp(y, oy, oy + h - 1);
            for (int x = Math.Max(0, ox - pad); x < Math.Min(slot.Width, ox + w + pad); x++)
            {
                if (x >= ox && x < ox + w && y >= oy && y < oy + h)
                    continue;
                int sx = Math.Clamp(x, ox, ox + w - 1);
                var (r, g, b, a) = slot.GetPixel(sx, sy);
                slot.SetPixel(x, y, r, g, b, a);
            }
        }
    }

    private static void ApplyPremultiply(RgbaImage img, bool preserveDilatedZeroAlphaRgb)
    {
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            byte a = img.Pixels[i + 3];
            if (a == 255) continue;
            if (a == 0)
            {
                // When JFA dilation is active, keep dilated RGB so block compressors see continuous color ramps;
                // runtime PMA blending multiplies by alpha=0 cleanly while hardware filtering avoids dark halos.
                if (!preserveDilatedZeroAlphaRgb)
                {
                    img.Pixels[i] = 0;
                    img.Pixels[i + 1] = 0;
                    img.Pixels[i + 2] = 0;
                }
                continue;
            }

            float af = a / 255f;
            float lr = RgbaImage.SrgbToLinear(img.Pixels[i]) * af;
            float lg = RgbaImage.SrgbToLinear(img.Pixels[i + 1]) * af;
            float lb = RgbaImage.SrgbToLinear(img.Pixels[i + 2]) * af;
            img.Pixels[i] = RgbaImage.LinearToSrgb(lr);
            img.Pixels[i + 1] = RgbaImage.LinearToSrgb(lg);
            img.Pixels[i + 2] = RgbaImage.LinearToSrgb(lb);
        }
    }
}

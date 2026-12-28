using System.Diagnostics;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;
using AtlasForge.Core.Processing;

namespace AtlasForge.Core.Pipeline;

/// <summary>
/// Dependency-inverted, multi-threaded universal sprite atlas compilation pipeline.
/// All processing stages are injected via abstractions (full DIP).
/// </summary>
public sealed class AtlasPipeline
{
    private readonly ISpriteTrimmer _trimmer;
    private readonly ISpriteDeduplicator _deduplicator;
    private readonly IPolygonHullGenerator _hullGenerator;
    private readonly IAlphaDilator _dilator;
    private readonly IBinPacker _packer;
    private readonly IMipmapGenerator _mipmapGenerator;

    public AtlasPipeline(
        ISpriteTrimmer trimmer,
        ISpriteDeduplicator deduplicator,
        IPolygonHullGenerator hullGenerator,
        IAlphaDilator dilator,
        IBinPacker packer,
        IMipmapGenerator mipmapGenerator)
    {
        _trimmer = trimmer ?? throw new ArgumentNullException(nameof(trimmer));
        _deduplicator = deduplicator ?? throw new ArgumentNullException(nameof(deduplicator));
        _hullGenerator = hullGenerator ?? throw new ArgumentNullException(nameof(hullGenerator));
        _dilator = dilator ?? throw new ArgumentNullException(nameof(dilator));
        _packer = packer ?? throw new ArgumentNullException(nameof(packer));
        _mipmapGenerator = mipmapGenerator ?? throw new ArgumentNullException(nameof(mipmapGenerator));
    }

    public AtlasBuildResult Build(IReadOnlyList<SpriteInput> inputs, AtlasOptions options)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        // Guard against duplicate sprite names and assign monotonic never-zero SpriteIds
        // Pass 1: reserve every explicit SpriteId so auto-assigned IDs can never collide with later explicit ones.
        var seenNames = new HashSet<string>(inputs.Count, StringComparer.Ordinal);
        var seenIds = new HashSet<ulong>(inputs.Count);
        foreach (var inp in inputs)
        {
            if (!seenNames.Add(inp.Name))
                throw new ArgumentException($"Duplicate sprite name '{inp.Name}' in input set.", nameof(inputs));
            if (inp.SpriteId != 0 && !seenIds.Add(inp.SpriteId))
                throw new ArgumentException($"Duplicate SpriteId '{inp.SpriteId}' in input set.", nameof(inputs));
        }

        // Pass 2: assign monotonic never-zero IDs to inputs that did not provide one.
        var normalizedInputs = new SpriteInput[inputs.Count];
        ulong nextAutoId = 1;
        for (int i = 0; i < inputs.Count; i++)
        {
            var inp = inputs[i];
            if (inp.SpriteId != 0)
            {
                normalizedInputs[i] = inp;
                continue;
            }

            while (seenIds.Contains(nextAutoId))
                nextAutoId++;
            seenIds.Add(nextAutoId);
            normalizedInputs[i] = inp with { SpriteId = nextAutoId++ };
        }

        AtlasChannelMode resolvedChannels = options.OutputChannels switch
        {
            AtlasChannelMode.LuminanceR8 => AtlasChannelMode.LuminanceR8,
            AtlasChannelMode.Rgba => AtlasChannelMode.Rgba,
            _ => normalizedInputs.Length > 0 && normalizedInputs.All(s => s.IsGreyscale)
                ? AtlasChannelMode.LuminanceR8
                : AtlasChannelMode.Rgba
        };

        // Single-channel luminance pages store linear data (R8_UNORM), so their effective color space is Linear.
        var pageColorSpace = resolvedChannels == AtlasChannelMode.LuminanceR8 ? AtlasColorSpace.Linear : options.ColorSpace;

        var sw = Stopwatch.StartNew();

        // Stage 1: Tight alpha trimming (parallelized, deterministic order)
        var trimmedArr = new TrimmedSprite[normalizedInputs.Length];
        Parallel.For(0, normalizedInputs.Length, i => trimmedArr[i] = _trimmer.Trim(normalizedInputs[i], options));

        // Stage 2: SHA-256 content-addressable deduplication (preserves aliases & pivots)
        var uniqueSprites = _deduplicator.Deduplicate(trimmedArr, options, out int duplicateCount);
        var uniqueLookup = uniqueSprites.ToDictionary(s => s.Name, StringComparer.Ordinal);

        // Stage 3: Multi-sort, 5-heuristic GPU block-aligned MaxRects packing
        var layouts = _packer.Pack(uniqueSprites, options);
        var pages = new List<AtlasPage>(layouts.Count);

        // Stage 4 & 5: Parallel per-sprite Voronoi dilation / hull generation + compositing + isolated linear mipmaps
        for (int pageIdx = 0; pageIdx < layouts.Count; pageIdx++)
        {
            var layout = layouts[pageIdx];
            int count = layout.Sprites.Count;
            var preparedSlots = new RgbaImage[count];
            var enrichedSprites = new PackedSprite[count];

            Parallel.For(0, count, i =>
            {
                var packed = layout.Sprites[i];
                var src = uniqueLookup[packed.Name].Image;
                if (packed.IsRotated)
                    src = src.Rotate90Clockwise();

                PolygonHullResult? hull = options.EnablePolygonHulls
                    ? _hullGenerator.Generate(src, options.TrimAlphaThreshold, options.MaxHullVertices)
                    : null;
                var bounds = packed.CullingBounds ?? SpriteBoundsCalculator.CalculateForPackedSprite(packed);
                enrichedSprites[i] = packed with { PolygonHull = hull, CullingBounds = bounds };

                var slotImg = new RgbaImage(packed.SlotRect.Width, packed.SlotRect.Height);
                int localX = packed.AtlasRect.X - packed.SlotRect.X;
                int localY = packed.AtlasRect.Y - packed.SlotRect.Y;
                slotImg.Blit(src, localX, localY);

                if (options.PremultiplyAlpha)
                {
                    ApplyPremultiply(slotImg, options.ColorSpace == AtlasColorSpace.Srgb);
                }
                else if (options.EnableAlphaDilation)
                {
                    slotImg = _dilator.Dilate(slotImg);
                }
                else if (options.SimpleEdgeExtrudeFallback && options.Padding > 0)
                {
                    ApplySimpleEdgeExtrude(slotImg, localX, localY, src.Width, src.Height, options.Padding);
                }

                preparedSlots[i] = slotImg;
            });

            var canvas = new RgbaImage(layout.Width, layout.Height);
            for (int i = 0; i < count; i++)
                canvas.Blit(preparedSlots[i], enrichedSprites[i].SlotRect.X, enrichedSprites[i].SlotRect.Y);

            var basePage = new AtlasPage
            {
                PageIndex = pageIdx,
                Width = layout.Width,
                Height = layout.Height,
                Image = canvas,
                MipChain = [canvas],
                Sprites = enrichedSprites,
                WinningStrategy = layout.WinningStrategy,
                SpriteAreaUtilizationPercent = layout.SpriteAreaUtilizationPercent,
                SlotAreaUtilizationPercent = layout.SlotAreaUtilizationPercent,
                ColorSpace = pageColorSpace,
                ResolvedChannelMode = resolvedChannels
            };

            var mipChain = _mipmapGenerator.GenerateMipChain(basePage, options);
            pages.Add(new AtlasPage
            {
                PageIndex = pageIdx,
                Width = layout.Width,
                Height = layout.Height,
                Image = canvas,
                MipChain = mipChain,
                Sprites = enrichedSprites,
                WinningStrategy = layout.WinningStrategy,
                SpriteAreaUtilizationPercent = layout.SpriteAreaUtilizationPercent,
                SlotAreaUtilizationPercent = layout.SlotAreaUtilizationPercent,
                ColorSpace = pageColorSpace,
                ResolvedChannelMode = resolvedChannels
            });
        }

        sw.Stop();
        return new AtlasBuildResult(
            options.AtlasName,
            options,
            pages,
            inputs.Count,
            duplicateCount,
            sw.Elapsed.TotalMilliseconds);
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

    private static void ApplyPremultiply(RgbaImage img, bool isSrgb)
    {
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            byte a = img.Pixels[i + 3];
            if (a == 255) continue;
            if (a == 0)
            {
                img.Pixels[i] = 0;
                img.Pixels[i + 1] = 0;
                img.Pixels[i + 2] = 0;
                continue;
            }

            float af = a / 255f;
            if (isSrgb)
            {
                img.Pixels[i] = RgbaImage.LinearToSrgb(RgbaImage.SrgbToLinear(img.Pixels[i]) * af);
                img.Pixels[i + 1] = RgbaImage.LinearToSrgb(RgbaImage.SrgbToLinear(img.Pixels[i + 1]) * af);
                img.Pixels[i + 2] = RgbaImage.LinearToSrgb(RgbaImage.SrgbToLinear(img.Pixels[i + 2]) * af);
            }
            else
            {
                img.Pixels[i] = (byte)Math.Clamp((int)MathF.Round(img.Pixels[i] * af), 0, 255);
                img.Pixels[i + 1] = (byte)Math.Clamp((int)MathF.Round(img.Pixels[i + 1] * af), 0, 255);
                img.Pixels[i + 2] = (byte)Math.Clamp((int)MathF.Round(img.Pixels[i + 2] * af), 0, 255);
            }
        }
    }
}

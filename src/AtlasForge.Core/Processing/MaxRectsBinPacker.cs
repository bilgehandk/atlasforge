using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Processing;

/// <summary>
/// Multi-sort, 5-heuristic MaxRects 2D bin packer (Jylanki 2010) with strict GPU compression
/// block-boundary alignment (4x4 BC7/ASTC4x4, 6x6 ASTC6x6, 8x8 ASTC8x8, and mip-safe LCM alignment).
/// Evaluates 4 sort orders x 5 scoring heuristics (20 combinations) and selects the tightest valid page layout.
/// </summary>
public sealed class MaxRectsBinPacker : IBinPacker
{
    private enum Heuristic
    {
        BestShortSideFit,
        BestLongSideFit,
        BestAreaFit,
        BottomLeftRule,
        ContactPointRule
    }

    private enum SortOrder
    {
        MaxSideDesc,
        AreaDesc,
        PerimeterDesc,
        HeightDesc
    }

    private sealed record SpriteSlotRequest(
        TrimmedSprite Sprite,
        int SlotWidth,
        int SlotHeight,
        int RotatedSlotWidth,
        int RotatedSlotHeight);

    public IReadOnlyList<PackedPageLayout> Pack(IReadOnlyList<TrimmedSprite> sprites, AtlasOptions options)
    {
        ArgumentNullException.ThrowIfNull(sprites);
        ArgumentNullException.ThrowIfNull(options);
        if (sprites.Count == 0)
            return [];

        int align = options.EffectiveAlignment;
        int pad = options.Padding;
        int maxAllowedDim = AlignDown(options.MaxPageSize, align);
        if (maxAllowedDim < align)
            throw new InvalidOperationException($"MaxPageSize ({options.MaxPageSize}) is smaller than EffectiveAlignment ({align}).");

        var remaining = sprites
            .Select(s =>
            {
                int slotW = AlignUp(s.Image.Width + pad * 2, align);
                int slotH = AlignUp(s.Image.Height + pad * 2, align);
                int rotSlotW = AlignUp(s.Image.Height + pad * 2, align);
                int rotSlotH = AlignUp(s.Image.Width + pad * 2, align);
                return new SpriteSlotRequest(s, slotW, slotH, rotSlotW, rotSlotH);
            })
            .ToList();

        var pages = new List<PackedPageLayout>();
        while (remaining.Count > 0)
        {
            var (bestLayout, leftover) = PackSinglePageBest(remaining, options, align, pad, maxAllowedDim);
            if (bestLayout.Sprites.Count == 0)
            {
                var first = remaining[0];
                throw new InvalidOperationException(
                    $"Sprite '{first.Sprite.Name}' ({first.SlotWidth}x{first.SlotHeight}) exceeds max aligned page dimension ({maxAllowedDim}).");
            }

            pages.Add(bestLayout);
            remaining = leftover;
        }

        return pages;
    }

    private static (PackedPageLayout Best, List<SpriteSlotRequest> Leftover) PackSinglePageBest(
        List<SpriteSlotRequest> requests,
        AtlasOptions options,
        int align,
        int pad,
        int maxAllowedDim)
    {
        long totalSlotArea = requests.Sum(r => (long)r.SlotWidth * r.SlotHeight);

        // Compute guaranteed lower bounds for page width/height
        int minPageW = 0;
        int minPageH = 0;
        foreach (var r in requests)
        {
            if (options.AllowRotation)
            {
                int smallestSide = Math.Min(r.SlotWidth, r.SlotHeight);
                if (smallestSide > minPageW) minPageW = smallestSide;
                if (smallestSide > minPageH) minPageH = smallestSide;
            }
            else
            {
                if (r.SlotWidth > minPageW) minPageW = r.SlotWidth;
                if (r.SlotHeight > minPageH) minPageH = r.SlotHeight;
            }
        }

        var candidateSizes = GenerateCandidatePageSizes(totalSlotArea, minPageW, minPageH, maxAllowedDim, options.PowerOfTwo, align);
        var heuristics = Enum.GetValues<Heuristic>();
        var sortOrders = Enum.GetValues<SortOrder>();

        // Pre-sort request permutations once
        var sortedSets = sortOrders.Select(so => (Order: so, Items: ApplySort(requests, so))).ToArray();

        PackedPageLayout? bestLayout = null;
        List<SpriteSlotRequest>? bestLeftover = null;
        long bestArea = long.MaxValue;
        int bestPackedCount = -1;

        foreach (var (pageW, pageH) in candidateSizes)
        {
            foreach (var (sortOrder, orderedRequests) in sortedSets)
            {
                foreach (var h in heuristics)
                {
                    var (packed, leftover) = TryPackWithHeuristic(orderedRequests, pageW, pageH, h, options.AllowRotation, pad);
                    if (packed.Count == 0) continue;

                    long area = (long)pageW * pageH;
                    bool strictlyBetter =
                        packed.Count > bestPackedCount ||
                        (packed.Count == bestPackedCount && area < bestArea);

                    if (strictlyBetter)
                    {
                        bestPackedCount = packed.Count;
                        bestArea = area;
                        bestLeftover = leftover;
                        long spritePixels = packed.Sum(p => p.AtlasRect.Area);
                        long slotPixels = packed.Sum(p => p.SlotRect.Area);
                        double spriteUtil = area > 0 ? (spritePixels * 100.0) / area : 0.0;
                        double slotUtil = area > 0 ? (slotPixels * 100.0) / area : 0.0;
                        bestLayout = new PackedPageLayout(
                            pageW,
                            pageH,
                            $"{h}/{sortOrder}",
                            Math.Round(spriteUtil, 2),
                            Math.Round(slotUtil, 2),
                            packed);
                    }
                }
            }

            if (bestPackedCount == requests.Count)
                break;
        }

        return (bestLayout ?? new PackedPageLayout(align, align, "None", 0, 0, []), bestLeftover ?? requests);
    }

    private static List<SpriteSlotRequest> ApplySort(List<SpriteSlotRequest> requests, SortOrder order) =>
        order switch
        {
            SortOrder.MaxSideDesc => requests
                .OrderByDescending(r => Math.Max(r.SlotWidth, r.SlotHeight))
                .ThenByDescending(r => r.SlotWidth * r.SlotHeight)
                .ThenBy(r => r.Sprite.Name, StringComparer.Ordinal)
                .ToList(),
            SortOrder.AreaDesc => requests
                .OrderByDescending(r => r.SlotWidth * r.SlotHeight)
                .ThenByDescending(r => Math.Max(r.SlotWidth, r.SlotHeight))
                .ThenBy(r => r.Sprite.Name, StringComparer.Ordinal)
                .ToList(),
            SortOrder.PerimeterDesc => requests
                .OrderByDescending(r => r.SlotWidth + r.SlotHeight)
                .ThenByDescending(r => r.SlotWidth * r.SlotHeight)
                .ThenBy(r => r.Sprite.Name, StringComparer.Ordinal)
                .ToList(),
            SortOrder.HeightDesc => requests
                .OrderByDescending(r => r.SlotHeight)
                .ThenByDescending(r => r.SlotWidth)
                .ThenBy(r => r.Sprite.Name, StringComparer.Ordinal)
                .ToList(),
            _ => requests
        };

    private static List<(int W, int H)> GenerateCandidatePageSizes(
        long totalArea, int minW, int minH, int maxAllowedDim, bool powerOfTwo, int align)
    {
        var sizes = new List<(int W, int H)>();
        bool alignIsPowerOfTwo = (align & (align - 1)) == 0;

        if (powerOfTwo && alignIsPowerOfTwo)
        {
            for (int w = 64; w <= maxAllowedDim; w <<= 1)
            {
                for (int h = 64; h <= maxAllowedDim; h <<= 1)
                {
                    if (w < minW || h < minH) continue;
                    if ((long)w * h < totalArea && w < maxAllowedDim && h < maxAllowedDim) continue;
                    if (w % align != 0 || h % align != 0) continue;
                    sizes.Add((w, h));
                }
            }
        }
        else
        {
            // Non-POT or non-POT block alignment (e.g. ASTC 6x6): generate tight block-aligned page sizes <= maxAllowedDim
            int baseSide = Math.Min(maxAllowedDim, AlignUp(Math.Max((int)Math.Ceiling(Math.Sqrt(totalArea)), Math.Max(minW, minH)), align));
            int step = Math.Max(align, 64 / align * align);
            if (step < align) step = align;

            for (int dw = 0; dw <= 6; dw++)
            {
                int w = Math.Min(maxAllowedDim, AlignUp(baseSide + dw * step, align));
                for (int dh = -2; dh <= 6; dh++)
                {
                    int h = Math.Clamp(AlignUp(baseSide + dh * step, align), Math.Max(align, AlignUp(minH, align)), maxAllowedDim);
                    if (w >= minW && h >= minH && (long)w * h >= totalArea)
                        sizes.Add((w, h));
                }
            }
        }

        sizes.Add((maxAllowedDim, maxAllowedDim));

        return sizes
            .Where(s => s.W <= maxAllowedDim && s.H <= maxAllowedDim && s.W % align == 0 && s.H % align == 0)
            .Distinct()
            .OrderBy(s => (long)s.W * s.H)
            .ThenBy(s => Math.Abs(s.W - s.H))
            .ToList();
    }

    private static (List<PackedSprite> Packed, List<SpriteSlotRequest> Leftover) TryPackWithHeuristic(
        List<SpriteSlotRequest> requests,
        int binW,
        int binH,
        Heuristic heuristic,
        bool allowRotation,
        int pad)
    {
        var freeRects = new List<IntRect> { new(0, 0, binW, binH) };
        var usedRects = new List<IntRect>(requests.Count);
        var packed = new List<PackedSprite>(requests.Count);
        var leftover = new List<SpriteSlotRequest>();

        foreach (var req in requests)
        {
            var bestNode = FindPosition(freeRects, usedRects, binW, binH, req, heuristic, allowRotation, out bool rotated);
            if (bestNode.Width == 0)
            {
                leftover.Add(req);
                continue;
            }

            PlaceRect(freeRects, usedRects, bestNode);

            int imgW = rotated ? req.Sprite.Image.Height : req.Sprite.Image.Width;
            int imgH = rotated ? req.Sprite.Image.Width : req.Sprite.Image.Height;
            var atlasRect = new IntRect(bestNode.X + pad, bestNode.Y + pad, imgW, imgH);

            // Preserve exact pivot in both unrotated and 90-deg CW rotated atlas space: (x, y) -> (H - y, x)
            var unrotatedPivot = req.Sprite.PreservedPivotPixels;
            var atlasPivot = SpriteBoundsCalculator.ComputeAtlasPivot(req.Sprite.Image.Height, unrotatedPivot, rotated);
            var cullingBounds = SpriteBoundsCalculator.Calculate(
                req.Sprite.TrimRect.Width, req.Sprite.TrimRect.Height, unrotatedPivot);

            packed.Add(new PackedSprite(
                req.Sprite.Name,
                atlasRect,
                bestNode,
                rotated,
                req.Sprite.OriginalWidth,
                req.Sprite.OriginalHeight,
                req.Sprite.TrimRect,
                unrotatedPivot,
                atlasPivot,
                req.Sprite.Aliases ?? [],
                PolygonHull: null,
                SpriteId: req.Sprite.SpriteId,
                CullingBounds: cullingBounds));
        }

        return (packed, leftover);
    }

    private static IntRect FindPosition(
        List<IntRect> freeRects,
        List<IntRect> usedRects,
        int binW,
        int binH,
        SpriteSlotRequest req,
        Heuristic heuristic,
        bool allowRotation,
        out bool bestRotated)
    {
        IntRect bestNode = default;
        bool foundRotated = false;
        int bestPrimary = int.MaxValue;
        int bestSecondary = int.MaxValue;

        foreach (var free in freeRects)
        {
            TryCandidate(free, req.SlotWidth, req.SlotHeight, rotated: false);
            if (allowRotation && (req.RotatedSlotWidth != req.SlotWidth || req.RotatedSlotHeight != req.SlotHeight))
                TryCandidate(free, req.RotatedSlotWidth, req.RotatedSlotHeight, rotated: true);
        }

        bestRotated = foundRotated;
        return bestNode;

        void TryCandidate(IntRect free, int width, int height, bool rotated)
        {
            if (free.Width < width || free.Height < height)
                return;

            ScorePlacement(free, width, height, binW, binH, heuristic, usedRects, out int primary, out int secondary);
            if (primary < bestPrimary || (primary == bestPrimary && secondary < bestSecondary))
            {
                bestNode = new IntRect(free.X, free.Y, width, height);
                bestPrimary = primary;
                bestSecondary = secondary;
                foundRotated = rotated;
            }
        }
    }

    private static void ScorePlacement(
        IntRect free, int w, int h, int binW, int binH, Heuristic heuristic, List<IntRect> usedRects, out int primary, out int secondary)
    {
        int leftoverH = Math.Abs(free.Width - w);
        int leftoverV = Math.Abs(free.Height - h);

        switch (heuristic)
        {
            case Heuristic.BestShortSideFit:
                primary = Math.Min(leftoverH, leftoverV);
                secondary = Math.Max(leftoverH, leftoverV);
                break;
            case Heuristic.BestLongSideFit:
                primary = Math.Max(leftoverH, leftoverV);
                secondary = Math.Min(leftoverH, leftoverV);
                break;
            case Heuristic.BestAreaFit:
                primary = free.Width * free.Height - w * h;
                secondary = Math.Min(leftoverH, leftoverV);
                break;
            case Heuristic.BottomLeftRule:
                primary = free.Y + h;
                secondary = free.X;
                break;
            case Heuristic.ContactPointRule:
                primary = -ComputeContactScore(free.X, free.Y, w, h, binW, binH, usedRects);
                secondary = Math.Min(leftoverH, leftoverV);
                break;
            default:
                primary = int.MaxValue;
                secondary = int.MaxValue;
                break;
        }
    }

    private static int ComputeContactScore(int x, int y, int w, int h, int binW, int binH, List<IntRect> usedRects)
    {
        int score = 0;
        if (x == 0 || x + w == binW) score += h;
        if (y == 0 || y + h == binH) score += w;

        foreach (var u in usedRects)
        {
            if (u.X == x + w || u.Right == x)
                score += CommonIntervalLength(u.Y, u.Bottom, y, y + h);
            if (u.Y == y + h || u.Bottom == y)
                score += CommonIntervalLength(u.X, u.Right, x, x + w);
        }
        return score;
    }

    private static int CommonIntervalLength(int aStart, int aEnd, int bStart, int bEnd)
    {
        if (aEnd <= bStart || bEnd <= aStart) return 0;
        return Math.Min(aEnd, bEnd) - Math.Max(aStart, bStart);
    }

    private static void PlaceRect(List<IntRect> freeRects, List<IntRect> usedRects, IntRect node)
    {
        int initialCount = freeRects.Count;
        for (int i = 0; i < initialCount; i++)
        {
            if (SplitFreeNode(freeRects[i], node, freeRects))
            {
                freeRects[i] = default; // mark removed
            }
        }

        // Compact non-empty rects and prune contained rects in-place without O(F^2) RemoveAt shifts
        int write = 0;
        for (int i = 0; i < freeRects.Count; i++)
        {
            if (freeRects[i].Width > 0)
                freeRects[write++] = freeRects[i];
        }
        freeRects.RemoveRange(write, freeRects.Count - write);

        PruneFreeListInPlace(freeRects);
        usedRects.Add(node);
    }

    private static bool SplitFreeNode(IntRect free, IntRect used, List<IntRect> freeRects)
    {
        if (used.X >= free.Right || used.Right <= free.X || used.Y >= free.Bottom || used.Bottom <= free.Y)
            return false;

        if (used.X < free.Right && used.Right > free.X)
        {
            if (used.Y > free.Y && used.Y < free.Bottom)
                freeRects.Add(new IntRect(free.X, free.Y, free.Width, used.Y - free.Y));
            if (used.Bottom < free.Bottom)
                freeRects.Add(new IntRect(free.X, used.Bottom, free.Width, free.Bottom - used.Bottom));
        }

        if (used.Y < free.Bottom && used.Bottom > free.Y)
        {
            if (used.X > free.X && used.X < free.Right)
                freeRects.Add(new IntRect(free.X, free.Y, used.X - free.X, free.Height));
            if (used.Right < free.Right)
                freeRects.Add(new IntRect(used.Right, free.Y, free.Right - used.Right, free.Height));
        }

        return true;
    }

    private static void PruneFreeListInPlace(List<IntRect> freeRects)
    {
        int n = freeRects.Count;
        for (int i = 0; i < n; i++)
        {
            var a = freeRects[i];
            if (a.Width == 0) continue;

            for (int j = i + 1; j < n; j++)
            {
                var b = freeRects[j];
                if (b.Width == 0) continue;

                if (IsContainedIn(a, b))
                {
                    freeRects[i] = default;
                    break;
                }
                if (IsContainedIn(b, a))
                {
                    freeRects[j] = default;
                }
            }
        }

        int write = 0;
        for (int i = 0; i < n; i++)
        {
            if (freeRects[i].Width > 0)
                freeRects[write++] = freeRects[i];
        }
        freeRects.RemoveRange(write, n - write);
    }

    private static bool IsContainedIn(IntRect a, IntRect b) =>
        a.X >= b.X && a.Y >= b.Y && a.Right <= b.Right && a.Bottom <= b.Bottom;

    public static int AlignUp(int value, int alignment)
    {
        if (alignment <= 1) return value;
        int rem = value % alignment;
        return rem == 0 ? value : value + (alignment - rem);
    }

    public static int AlignDown(int value, int alignment)
    {
        if (alignment <= 1) return value;
        return (value / alignment) * alignment;
    }
}

using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Processing;

/// <summary>
/// Multi-heuristic MaxRects 2D bin packer (Jylanki 2010) with strict GPU compression
/// block-boundary alignment (4x4 / 6x6 / 8x8 / mip-safe LCM alignment).
/// Evaluates all 5 MaxRects scoring rules and automatically selects the tightest layout.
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

    private sealed record SpriteSlotRequest(
        TrimmedSprite Sprite,
        int SlotWidth,
        int SlotHeight,
        int RotatedSlotWidth,
        int RotatedSlotHeight);

    public IReadOnlyList<PackedPageLayout> Pack(IReadOnlyList<TrimmedSprite> sprites, AtlasOptions options)
    {
        if (sprites.Count == 0)
            return [];

        int align = options.EffectiveAlignment;
        int pad = Math.Max(0, options.Padding);

        var remaining = sprites
            .Select(s =>
            {
                int slotW = AlignUp(s.Image.Width + pad * 2, align);
                int slotH = AlignUp(s.Image.Height + pad * 2, align);
                int rotSlotW = AlignUp(s.Image.Height + pad * 2, align);
                int rotSlotH = AlignUp(s.Image.Width + pad * 2, align);
                return new SpriteSlotRequest(s, slotW, slotH, rotSlotW, rotSlotH);
            })
            .OrderByDescending(r => Math.Max(r.SlotWidth, r.SlotHeight))
            .ThenByDescending(r => r.SlotWidth * r.SlotHeight)
            .ToList();

        var pages = new List<PackedPageLayout>();

        while (remaining.Count > 0)
        {
            var (bestLayout, leftover) = PackSinglePageBest(remaining, options, align, pad);
            if (bestLayout.Sprites.Count == 0)
                throw new InvalidOperationException(
                    $"Sprite '{remaining[0].Sprite.Name}' ({remaining[0].SlotWidth}x{remaining[0].SlotHeight}) exceeds MaxPageSize {options.MaxPageSize}.");

            pages.Add(bestLayout);
            remaining = leftover;
        }

        return pages;
    }

    private static (PackedPageLayout Best, List<SpriteSlotRequest> Leftover) PackSinglePageBest(
        List<SpriteSlotRequest> requests,
        AtlasOptions options,
        int align,
        int pad)
    {
        long totalSlotArea = requests.Sum(r => (long)r.SlotWidth * r.SlotHeight);
        int maxW = requests.Max(r => options.AllowRotation ? Math.Min(r.SlotWidth, r.RotatedSlotWidth) : r.SlotWidth);
        int maxH = requests.Max(r => options.AllowRotation ? Math.Min(r.SlotHeight, r.RotatedSlotHeight) : r.SlotHeight);

        var candidateSizes = GenerateCandidatePageSizes(totalSlotArea, maxW, maxH, options.MaxPageSize, options.PowerOfTwo, align);
        var heuristics = Enum.GetValues<Heuristic>();

        PackedPageLayout? bestLayout = null;
        List<SpriteSlotRequest>? bestLeftover = null;
        long bestArea = long.MaxValue;
        int bestPackedCount = -1;

        foreach (var (pageW, pageH) in candidateSizes)
        {
            foreach (var h in heuristics)
            {
                var (packed, leftover) = TryPackWithHeuristic(requests, pageW, pageH, h, options.AllowRotation, pad);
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
                    long usedSpritePixels = packed.Sum(p => (long)p.SlotRect.Area);
                    double util = area > 0 ? (usedSpritePixels * 100.0) / area : 0.0;
                    bestLayout = new PackedPageLayout(pageW, pageH, h.ToString(), util, packed);
                }
            }

            // Early exit once all sprites fit cleanly on the smallest candidate page
            if (bestPackedCount == requests.Count)
                break;
        }

        return (bestLayout ?? new PackedPageLayout(align, align, "None", 0, []), bestLeftover ?? requests);
    }

    private static List<(int W, int H)> GenerateCandidatePageSizes(
        long totalArea, int minW, int minH, int maxPageSize, bool powerOfTwo, int align)
    {
        var sizes = new List<(int W, int H)>();

        if (powerOfTwo)
        {
            for (int w = 64; w <= maxPageSize; w <<= 1)
            {
                for (int h = 64; h <= maxPageSize; h <<= 1)
                {
                    if (w < minW || h < minH) continue;
                    if ((long)w * h < totalArea && w < maxPageSize && h < maxPageSize) continue;
                    if (w % align != 0 || h % align != 0) continue;
                    sizes.Add((w, h));
                }
            }
            if (sizes.Count == 0)
                sizes.Add((AlignUp(maxPageSize, align), AlignUp(maxPageSize, align)));
        }
        else
        {
            int side = AlignUp(Math.Max((int)Math.Ceiling(Math.Sqrt(totalArea)), Math.Max(minW, minH)), align);
            side = Math.Min(side, maxPageSize);
            sizes.Add((side, side));
            int wider = Math.Min(AlignUp((int)(side * 1.25), align), maxPageSize);
            if (wider != side)
            {
                sizes.Add((wider, side));
                sizes.Add((side, wider));
                sizes.Add((wider, wider));
            }
            sizes.Add((AlignUp(maxPageSize, align), AlignUp(maxPageSize, align)));
        }

        return sizes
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
        var usedRects = new List<IntRect>();
        var packed = new List<PackedSprite>(requests.Count);
        var leftover = new List<SpriteSlotRequest>();

        foreach (var req in requests)
        {
            var bestNode = FindPosition(freeRects, usedRects, req, heuristic, allowRotation, out bool rotated);
            if (bestNode.Width == 0)
            {
                leftover.Add(req);
                continue;
            }

            PlaceRect(freeRects, usedRects, bestNode);

            int imgW = rotated ? req.Sprite.Image.Height : req.Sprite.Image.Width;
            int imgH = rotated ? req.Sprite.Image.Width : req.Sprite.Image.Height;
            var atlasRect = new IntRect(bestNode.X + pad, bestNode.Y + pad, imgW, imgH);

            packed.Add(new PackedSprite(
                req.Sprite.Name,
                atlasRect,
                bestNode,
                rotated,
                req.Sprite.OriginalWidth,
                req.Sprite.OriginalHeight,
                req.Sprite.TrimRect,
                req.Sprite.PreservedPivotPixels));
        }

        return (packed, leftover);
    }

    private static IntRect FindPosition(
        List<IntRect> freeRects,
        List<IntRect> usedRects,
        SpriteSlotRequest req,
        Heuristic heuristic,
        bool allowRotation,
        out bool bestRotated)
    {
        IntRect bestNode = default;
        bestRotated = false;
        int bestScore1 = int.MaxValue;
        int bestScore2 = int.MaxValue;

        foreach (var free in freeRects)
        {
            // Try upright
            if (free.Width >= req.SlotWidth && free.Height >= req.SlotHeight)
            {
                ScorePlacement(free, req.SlotWidth, req.SlotHeight, heuristic, usedRects, out int s1, out int s2);
                if (s1 < bestScore1 || (s1 == bestScore1 && s2 < bestScore2))
                {
                    bestNode = new IntRect(free.X, free.Y, req.SlotWidth, req.SlotHeight);
                    bestScore1 = s1;
                    bestScore2 = s2;
                    bestRotated = false;
                }
            }

            // Try 90-degree rotated
            if (allowRotation && (req.RotatedSlotWidth != req.SlotWidth || req.RotatedSlotHeight != req.SlotHeight)
                && free.Width >= req.RotatedSlotWidth && free.Height >= req.RotatedSlotHeight)
            {
                ScorePlacement(free, req.RotatedSlotWidth, req.RotatedSlotHeight, heuristic, usedRects, out int s1, out int s2);
                if (s1 < bestScore1 || (s1 == bestScore1 && s2 < bestScore2))
                {
                    bestNode = new IntRect(free.X, free.Y, req.RotatedSlotWidth, req.RotatedSlotHeight);
                    bestScore1 = s1;
                    bestScore2 = s2;
                    bestRotated = true;
                }
            }
        }

        return bestNode;
    }

    private static void ScorePlacement(
        IntRect free, int w, int h, Heuristic heuristic, List<IntRect> usedRects, out int score1, out int score2)
    {
        int leftoverH = Math.Abs(free.Width - w);
        int leftoverV = Math.Abs(free.Height - h);

        switch (heuristic)
        {
            case Heuristic.BestShortSideFit:
                score1 = Math.Min(leftoverH, leftoverV);
                score2 = Math.Max(leftoverH, leftoverV);
                break;
            case Heuristic.BestLongSideFit:
                score1 = Math.Max(leftoverH, leftoverV);
                score2 = Math.Min(leftoverH, leftoverV);
                break;
            case Heuristic.BestAreaFit:
                score1 = free.Width * free.Height - w * h;
                score2 = Math.Min(leftoverH, leftoverV);
                break;
            case Heuristic.BottomLeftRule:
                score1 = free.Y + h;
                score2 = free.X;
                break;
            case Heuristic.ContactPointRule:
                score1 = -ComputeContactScore(free.X, free.Y, w, h, usedRects);
                score2 = Math.Min(leftoverH, leftoverV);
                break;
            default:
                score1 = int.MaxValue;
                score2 = int.MaxValue;
                break;
        }
    }

    private static int ComputeContactScore(int x, int y, int w, int h, List<IntRect> usedRects)
    {
        int score = 0;
        if (x == 0) score += h;
        if (y == 0) score += w;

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
        if (aEnd < bStart || bEnd < aStart) return 0;
        return Math.Min(aEnd, bEnd) - Math.Max(aStart, bStart);
    }

    private static void PlaceRect(List<IntRect> freeRects, List<IntRect> usedRects, IntRect node)
    {
        for (int i = freeRects.Count - 1; i >= 0; i--)
        {
            if (SplitFreeNode(freeRects[i], node, freeRects))
                freeRects.RemoveAt(i);
        }

        PruneFreeList(freeRects);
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

    private static void PruneFreeList(List<IntRect> freeRects)
    {
        for (int i = 0; i < freeRects.Count; i++)
        {
            for (int j = i + 1; j < freeRects.Count; j++)
            {
                if (IsContainedIn(freeRects[i], freeRects[j]))
                {
                    freeRects.RemoveAt(i);
                    i--;
                    break;
                }
                if (IsContainedIn(freeRects[j], freeRects[i]))
                {
                    freeRects.RemoveAt(j);
                    j--;
                }
            }
        }
    }

    private static bool IsContainedIn(IntRect a, IntRect b) =>
        a.X >= b.X && a.Y >= b.Y && a.Right <= b.Right && a.Bottom <= b.Bottom;

    public static int AlignUp(int value, int alignment)
    {
        if (alignment <= 1) return value;
        int rem = value % alignment;
        return rem == 0 ? value : value + (alignment - rem);
    }
}

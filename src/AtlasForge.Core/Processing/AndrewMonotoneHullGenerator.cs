using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Processing;

/// <summary>
/// Generates a tight convex polygon hull around a sprite's opaque silhouette using Andrew's Monotone Chain.
/// Encloses all opaque texels while trimming transparent quad corners to cut mobile GPU fragment overdraw.
/// </summary>
public sealed class AndrewMonotoneHullGenerator : IPolygonHullGenerator
{
    public PolygonHullResult Generate(RgbaImage spriteImage, byte alphaThreshold = 1, int maxVertices = 8)
    {
        ArgumentNullException.ThrowIfNull(spriteImage);
        int w = spriteImage.Width;
        int h = spriteImage.Height;
        double quadArea = (double)w * h;

        // Collect left-most and right-most opaque pixel corners per scanline (sufficient for exact convex hull!)
        var points = new List<Vec2>(h * 4);
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            int minX = -1, maxX = -1;
            for (int x = 0; x < w; x++)
            {
                if (spriteImage.Pixels[row + x * 4 + 3] >= alphaThreshold)
                {
                    if (minX < 0) minX = x;
                    maxX = x;
                }
            }

            if (minX >= 0)
            {
                // Include pixel outer corners so the hull strictly encloses the entire pixel footprint
                points.Add(new Vec2(minX, y));
                points.Add(new Vec2(minX, y + 1));
                points.Add(new Vec2(maxX + 1, y));
                points.Add(new Vec2(maxX + 1, y + 1));
            }
        }

        if (points.Count < 3)
        {
            Vec2[] fullQuad = [new(0, 0), new(w, 0), new(w, h), new(0, h)];
            return new PolygonHullResult(fullQuad, quadArea, quadArea, 0.0);
        }

        var hull = ComputeConvexHull(points);
        if (hull.Count > maxVertices && maxVertices >= 3)
            hull = SimplifyHullEnclosing(hull, maxVertices, w, h);

        double hullArea = Math.Min(quadArea, ComputePolygonArea(hull));
        double reduction = quadArea > 0 ? Math.Max(0.0, (1.0 - hullArea / quadArea) * 100.0) : 0.0;

        return new PolygonHullResult(
            hull,
            Math.Round(quadArea, 2),
            Math.Round(hullArea, 2),
            Math.Round(reduction, 2));
    }

    private static List<Vec2> ComputeConvexHull(List<Vec2> pts)
    {
        pts.Sort((a, b) =>
        {
            int cmp = a.X.CompareTo(b.X);
            return cmp != 0 ? cmp : a.Y.CompareTo(b.Y);
        });

        var lower = new List<Vec2>();
        foreach (var p in pts)
        {
            while (lower.Count >= 2 && Cross(lower[^2], lower[^1], p) <= 0)
                lower.RemoveAt(lower.Count - 1);
            lower.Add(p);
        }

        var upper = new List<Vec2>();
        for (int i = pts.Count - 1; i >= 0; i--)
        {
            var p = pts[i];
            while (upper.Count >= 2 && Cross(upper[^2], upper[^1], p) <= 0)
                upper.RemoveAt(upper.Count - 1);
            upper.Add(p);
        }

        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower;
    }

    /// <summary>
    /// Reduces vertex count to <= maxVertices by merging adjacent edges outward (strictly enclosing the original hull),
    /// clamping intersection vertices to the sprite bounds.
    /// </summary>
    private static List<Vec2> SimplifyHullEnclosing(List<Vec2> hull, int maxVertices, int w, int h)
    {
        var current = new List<Vec2>(hull);
        while (current.Count > maxVertices)
        {
            int n = current.Count;
            int bestIdx = -1;
            double bestAddedArea = double.MaxValue;
            Vec2 bestIntersection = default;

            for (int i = 0; i < n; i++)
            {
                var pPrev = current[(i - 1 + n) % n];
                var pA = current[i];
                var pB = current[(i + 1) % n];
                var pNext = current[(i + 2) % n];

                if (!TryIntersectLines(pPrev, pA, pNext, pB, out var inter))
                    continue;

                // Keep intersection within sprite bounding quad so it never bleeds into gutter
                if (inter.X < 0 || inter.X > w || inter.Y < 0 || inter.Y > h)
                    continue;

                double addedArea = Math.Abs(Cross(pA, pB, inter)) * 0.5;
                if (addedArea < bestAddedArea)
                {
                    bestAddedArea = addedArea;
                    bestIdx = i;
                    bestIntersection = inter;
                }
            }

            if (bestIdx < 0)
                break;

            int nextIdx = (bestIdx + 1) % current.Count;
            current[bestIdx] = bestIntersection;
            current.RemoveAt(nextIdx);
        }

        return current;
    }

    private static bool TryIntersectLines(Vec2 a1, Vec2 a2, Vec2 b1, Vec2 b2, out Vec2 intersection)
    {
        double dax = a2.X - a1.X;
        double day = a2.Y - a1.Y;
        double dbx = b2.X - b1.X;
        double dby = b2.Y - b1.Y;
        double denom = dax * dby - day * dbx;
        if (Math.Abs(denom) < 1e-6)
        {
            intersection = default;
            return false;
        }

        double t = ((b1.X - a1.X) * dby - (b1.Y - a1.Y) * dbx) / denom;
        double u = ((b1.X - a1.X) * day - (b1.Y - a1.Y) * dax) / denom;
        if (t < 1.0 || u < 1.0)
        {
            intersection = default;
            return false;
        }

        intersection = new Vec2((float)(a1.X + t * dax), (float)(a1.Y + t * day));
        return true;
    }

    private static double Cross(Vec2 o, Vec2 a, Vec2 b) =>
        (double)(a.X - o.X) * (b.Y - o.Y) - (double)(a.Y - o.Y) * (b.X - o.X);

    private static double ComputePolygonArea(List<Vec2> poly)
    {
        double sum = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            sum += (double)a.X * b.Y - (double)b.X * a.Y;
        }
        return Math.Abs(sum) * 0.5;
    }
}

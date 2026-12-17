using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Imaging;

namespace AtlasForge.Core.Processing;

/// <summary>
/// Jump Flooding Algorithm (JFA+1) Voronoi RGB alpha dilator.
/// Propagates nearest opaque texel RGB into transparent pixels (keeping Alpha = 0),
/// eliminating bilinear dark halos and preventing BC7/ASTC/UASTC endpoint pollution.
/// </summary>
public sealed class JumpFloodingDilator : IAlphaDilator
{
    public RgbaImage Dilate(RgbaImage source, int maxRadius = int.MaxValue)
    {
        int w = source.Width;
        int h = source.Height;
        int count = w * h;

        var seedX = new int[count];
        var seedY = new int[count];
        var nextSeedX = new int[count];
        var nextSeedY = new int[count];

        bool hasOpaque = false;
        bool hasTransparent = false;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                byte a = source.Pixels[idx * 4 + 3];
                if (a > 0)
                {
                    seedX[idx] = x;
                    seedY[idx] = y;
                    hasOpaque = true;
                }
                else
                {
                    seedX[idx] = -1;
                    seedY[idx] = -1;
                    hasTransparent = true;
                }
            }
        }

        if (!hasOpaque || !hasTransparent)
            return source.Clone();

        int maxDim = Math.Max(w, h);
        int step = 1;
        while (step < maxDim) step <<= 1;
        step >>= 1;
        if (step < 1) step = 1;

        // Standard JFA passes: step = 2^k, ..., 1, followed by JFA+1 refinement pass (step = 1)
        var steps = new List<int>();
        for (int s = step; s >= 1; s >>= 1)
            steps.Add(s);
        steps.Add(1); // JFA+1 eliminates rare Voronoi approximation errors

        foreach (int k in steps)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = y * w + x;
                    int bestX = seedX[idx];
                    int bestY = seedY[idx];
                    long bestDistSq = bestX >= 0
                        ? (long)(x - bestX) * (x - bestX) + (long)(y - bestY) * (y - bestY)
                        : long.MaxValue;

                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = y + dy * k;
                        if ((uint)ny >= (uint)h) continue;
                        int rowBase = ny * w;

                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = x + dx * k;
                            if ((uint)nx >= (uint)w) continue;

                            int nIdx = rowBase + nx;
                            int candX = seedX[nIdx];
                            if (candX < 0) continue;
                            int candY = seedY[nIdx];

                            long distSq = (long)(x - candX) * (x - candX) + (long)(y - candY) * (y - candY);
                            if (distSq < bestDistSq)
                            {
                                bestDistSq = distSq;
                                bestX = candX;
                                bestY = candY;
                            }
                        }
                    }

                    nextSeedX[idx] = bestX;
                    nextSeedY[idx] = bestY;
                }
            }

            (seedX, nextSeedX) = (nextSeedX, seedX);
            (seedY, nextSeedY) = (nextSeedY, seedY);
        }

        long maxRadiusSq = maxRadius >= int.MaxValue / 2 ? long.MaxValue : (long)maxRadius * maxRadius;
        var output = source.Clone();

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                int pIdx = idx * 4;
                if (output.Pixels[pIdx + 3] > 0)
                    continue;

                int sx = seedX[idx];
                int sy = seedY[idx];
                if (sx < 0) continue;

                long distSq = (long)(x - sx) * (x - sx) + (long)(y - sy) * (y - sy);
                if (distSq > maxRadiusSq) continue;

                int srcIdx = (sy * w + sx) * 4;
                output.Pixels[pIdx] = source.Pixels[srcIdx];
                output.Pixels[pIdx + 1] = source.Pixels[srcIdx + 1];
                output.Pixels[pIdx + 2] = source.Pixels[srcIdx + 2];
                // Keep Alpha = 0 intact
            }
        }

        return output;
    }
}

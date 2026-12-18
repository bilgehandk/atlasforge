using System.Buffers;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Imaging;

namespace AtlasForge.Core.Processing;

/// <summary>
/// Jump Flooding Algorithm (JFA+1) Voronoi RGB alpha dilator (GPU-style algorithm, CPU reference implementation).
/// Uses ArrayPool reuse and early-exit on opaque pixels. Prefer <see cref="ExactVoronoiDilator"/> on CPU for O(N) exactness.
/// </summary>
public sealed class JumpFloodingDilator : IAlphaDilator
{
    public RgbaImage Dilate(RgbaImage source)
    {
        ArgumentNullException.ThrowIfNull(source);
        int w = source.Width;
        int h = source.Height;
        int count = w * h;

        int[] seedX = ArrayPool<int>.Shared.Rent(count);
        int[] seedY = ArrayPool<int>.Shared.Rent(count);
        int[] nextSeedX = ArrayPool<int>.Shared.Rent(count);
        int[] nextSeedY = ArrayPool<int>.Shared.Rent(count);

        try
        {
            bool hasOpaque = false;
            bool hasTransparent = false;

            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int idx = row + x;
                    if (source.Pixels[idx * 4 + 3] > 0)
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
            step = Math.Max(1, step >> 1);

            var steps = new List<int>();
            for (int s = step; s >= 1; s >>= 1)
                steps.Add(s);
            steps.Add(1); // JFA+1

            foreach (int k in steps)
            {
                for (int y = 0; y < h; y++)
                {
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = row + x;
                        int bestX = seedX[idx];
                        int bestY = seedY[idx];

                        // Early-out for seed pixels (distance is already 0)
                        if (bestX == x && bestY == y)
                        {
                            nextSeedX[idx] = x;
                            nextSeedY[idx] = y;
                            continue;
                        }

                        long bestDistSq = bestX >= 0
                            ? (long)(x - bestX) * (x - bestX) + (long)(y - bestY) * (y - bestY)
                            : long.MaxValue;

                        for (int dy = -1; dy <= 1; dy++)
                        {
                            int ny = y + dy * k;
                            if ((uint)ny >= (uint)h) continue;
                            int nRow = ny * w;

                            for (int dx = -1; dx <= 1; dx++)
                            {
                                if (dx == 0 && dy == 0) continue;
                                int nx = x + dx * k;
                                if ((uint)nx >= (uint)w) continue;

                                int nIdx = nRow + nx;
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

            var output = source.Clone();
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int idx = row + x;
                    int pIdx = idx * 4;
                    if (output.Pixels[pIdx + 3] > 0) continue;

                    int sx = seedX[idx];
                    if (sx < 0) continue;
                    int sy = seedY[idx];
                    int srcIdx = (sy * w + sx) * 4;
                    output.Pixels[pIdx] = source.Pixels[srcIdx];
                    output.Pixels[pIdx + 1] = source.Pixels[srcIdx + 1];
                    output.Pixels[pIdx + 2] = source.Pixels[srcIdx + 2];
                }
            }

            return output;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(seedX);
            ArrayPool<int>.Shared.Return(seedY);
            ArrayPool<int>.Shared.Return(nextSeedX);
            ArrayPool<int>.Shared.Return(nextSeedY);
        }
    }
}

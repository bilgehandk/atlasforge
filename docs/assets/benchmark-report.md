# AtlasForge v3.0 Profiling Benchmark Report

- **Corpus:** 56 game sprites (48 unique across 6 archetypes + 8 duplicate animation frames)
- **CPU Exact O(N) Voronoi EDT vs JFA+1 Speedup:** **1.30x**
- **Native KTX 2.0 (4 isolated mip levels):** 2720.3 KB raw -> **881.3 KB** with ZLIB supercompression (**-67.6%**)

## Suite A: 4x4 Block Codec (BC7 / ASTC 4x4 / BasisU KTX2 UASTC)

| Pipeline | Unique / Dup | Sprite Util % | Overdraw Saved % | PSNR (dB) | Worst-Blk | SSIM | X-Blks | DP-Risk | Fringe MSE | Mip1 | Mip2 | Mip3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, Straight Alpha) | 56 / 0 | 58.8% | 0.0% | 39.03 | 20.4 | 0.9856 | 1294 | 103 | 3934.05 | 151.95 | 479.12 | 1239.49 | 47.8 |
| Standard Engine (2px Transparent Pad) | 56 / 0 | 70.2% | 0.0% | 39.12 | 20.3 | 0.9866 | 0 | 53 | 4068.73 | 117.38 | 171.81 | 443.97 | 27.6 |
| Standard Engine (2px Edge-Clamp) | 56 / 0 | 70.2% | 0.0% | 39.28 | 12.1 | 0.9884 | 0 | 65 | 3367.46 | 118.54 | 175.73 | 483.30 | 28.3 |
| AtlasForge v1 (CPU JFA+1 Reference) | 48 / 8 | 62.2% | 11.4% | 42.13 | 28.7 | 0.9964 | 0 | 1 | 0.26 | 0.00 | 0.00 | 0.00 | 31.0 |
| AtlasForge v3 (Exact O(N) EDT + Block-4x4) | 48 / 8 | 62.2% | 11.4% | 42.13 | 28.7 | 0.9964 | 0 | 1 | 0.26 | 0.00 | 0.00 | 0.00 | 23.8 |

## Suite B: 5x5 Block Codec (Mobile ASTC 5x5 Sweet Spot @ 5.12 bpp)

| Pipeline | Unique / Dup | Sprite Util % | Overdraw Saved % | PSNR (dB) | Worst-Blk | SSIM | X-Blks | DP-Risk | Fringe MSE | Mip1 | Mip2 | Mip3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, ASTC 5x5) | 56 / 0 | 58.8% | 0.0% | 36.70 | 16.4 | 0.9786 | 1193 | 43 | 3934.05 | 151.95 | 479.12 | 1239.49 | 47.8 |
| Standard Engine (2px Transparent, ASTC 5x5) | 56 / 0 | 70.2% | 0.0% | 36.53 | 18.4 | 0.9799 | 0 | 42 | 4068.73 | 117.38 | 171.81 | 443.97 | 27.6 |
| Standard Engine (2px Edge-Clamp, ASTC 5x5) | 56 / 0 | 70.2% | 0.0% | 36.39 | 11.3 | 0.9821 | 0 | 92 | 3367.46 | 118.54 | 175.73 | 483.30 | 28.3 |
| AtlasForge v3 (Exact EDT + Block-5x5) | 48 / 8 | 54.5% | 11.4% | 40.07 | 27.9 | 0.9916 | 0 | 16 | 0.26 | 0.00 | 0.00 | 0.00 | 16.4 |

## Suite C: 6x6 Block Codec (Mobile ASTC 6x6 @ 3.56 bpp)

| Pipeline | Unique / Dup | Sprite Util % | Overdraw Saved % | PSNR (dB) | Worst-Blk | SSIM | X-Blks | DP-Risk | Fringe MSE | Mip1 | Mip2 | Mip3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, ASTC 6x6) | 56 / 0 | 58.8% | 0.0% | 34.94 | 18.2 | 0.9716 | 1023 | 67 | 3934.05 | 151.95 | 479.12 | 1239.49 | 47.8 |
| Standard Engine (2px Transparent, ASTC 6x6) | 56 / 0 | 70.2% | 0.0% | 34.73 | 12.0 | 0.9742 | 141 | 63 | 4068.73 | 117.38 | 171.81 | 443.97 | 27.6 |
| Standard Engine (2px Edge-Clamp, ASTC 6x6) | 56 / 0 | 70.2% | 0.0% | 34.41 | 10.8 | 0.9758 | 141 | 133 | 3367.46 | 118.54 | 175.73 | 483.30 | 28.3 |
| AtlasForge v3 (Exact EDT + Block-6x6) | 48 / 8 | 60.5% | 11.4% | 38.56 | 27.1 | 0.9881 | 0 | 37 | 0.26 | 0.00 | 0.00 | 0.00 | 25.5 |

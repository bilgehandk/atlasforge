# AtlasForge v2.0 Profiling Benchmark Report

- **Corpus:** 56 game sprites (48 unique across 6 archetypes + 8 duplicate animation frames)
- **CPU Exact O(N) Voronoi EDT vs JFA+1 Speedup:** **1.39x**

## Suite A: 4x4 Block Codec (BC7 / ASTC 4x4 / BasisU KTX2 UASTC)

| Pipeline | Unique / Dup | Sprite Util % | Overdraw Saved % | PSNR (dB) | SSIM | Cross-Blks | Cross-MSE | Fringe MSE | Mip1 | Mip2 | Mip3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, Straight Alpha) | 56 / 0 | 58.8% | 0.0% | 39.03 | 0.9856 | 1294 | 47.02 | 3934.05 | 151.95 | 479.12 | 1239.49 | 41.5 |
| Standard Engine (2px Transparent Pad) | 56 / 0 | 70.2% | 0.0% | 39.12 | 0.9866 | 0 | 0.00 | 4068.73 | 117.38 | 171.81 | 443.97 | 26.9 |
| Standard Engine (2px Edge-Clamp) | 56 / 0 | 70.2% | 0.0% | 39.28 | 0.9884 | 0 | 0.00 | 3367.46 | 118.54 | 175.73 | 483.30 | 28.8 |
| AtlasForge v1 (CPU JFA+1 Reference) | 48 / 8 | 62.2% | 11.4% | 42.13 | 0.9964 | 0 | 0.00 | 0.26 | 0.00 | 0.00 | 0.00 | 33.6 |
| AtlasForge v2 (Exact O(N) EDT + Block-4x4) | 48 / 8 | 62.2% | 11.4% | 42.13 | 0.9964 | 0 | 0.00 | 0.26 | 0.00 | 0.00 | 0.00 | 24.2 |

## Suite B: 6x6 Block Codec (Mobile ASTC 6x6 @ 3.56 bpp)

| Pipeline | Unique / Dup | Sprite Util % | Overdraw Saved % | PSNR (dB) | SSIM | Cross-Blks | Cross-MSE | Fringe MSE | Mip1 | Mip2 | Mip3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, ASTC 6x6) | 56 / 0 | 58.8% | 0.0% | 34.94 | 0.9716 | 1023 | 93.27 | 3934.05 | 151.95 | 479.12 | 1239.49 | 41.5 |
| Standard Engine (2px Transparent, ASTC 6x6) | 56 / 0 | 70.2% | 0.0% | 34.73 | 0.9742 | 141 | 600.69 | 4068.73 | 117.38 | 171.81 | 443.97 | 26.9 |
| Standard Engine (2px Edge-Clamp, ASTC 6x6) | 56 / 0 | 70.2% | 0.0% | 34.41 | 0.9758 | 141 | 421.95 | 3367.46 | 118.54 | 175.73 | 483.30 | 28.8 |
| AtlasForge v2 (Exact EDT + Block-6x6) | 48 / 8 | 60.5% | 11.4% | 38.56 | 0.9881 | 0 | 0.00 | 0.26 | 0.00 | 0.00 | 0.00 | 22.7 |

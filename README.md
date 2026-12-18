# AtlasForge v2.1

**Zero-bleed, GPU block-aligned sprite atlas compiler, browser Studio Editor & compression profiler for Unity 6, Stride 3D, Godot 4, and Unreal Paper2D.**

[![License: MIT](https://img.shields.io/badge/License-MIT-34d399.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-38bdf8.svg)](https://dotnet.microsoft.com/)
[![Zero Dependencies](https://img.shields.io/badge/Core%20Dependencies-0%20NuGet-a78bfa.svg)](src/AtlasForge.Core/AtlasForge.Core.csproj)
[![Tests](https://img.shields.io/badge/Tests-14%2F14%20Passing-34d399.svg)](tests/AtlasForge.Tests/AtlasForgeTests.cs)
[![AtlasForge Studio Editor](https://img.shields.io/badge/Web%20Editor-Launch%20AtlasForge%20Studio-34d399.svg)](https://bilgehandk.github.io/atlasforge/editor.html)
[![Live Docs](https://img.shields.io/badge/GitHub%20Pages-Article%20%26%20Benchmarks-fbbf24.svg)](https://bilgehandk.github.io/atlasforge/)

> **Try the 100% Client-Side Browser Sprite Atlas Editor (Drag & Drop PNGs → Export Unity / Stride / Godot / Unreal):**  
> **https://bilgehandk.github.io/atlasforge/editor.html**  
> **Read the Full Technical Article & Live Benchmarks:**  
> **https://bilgehandk.github.io/atlasforge/**

![AtlasForge Studio Web Editor Tool](docs/assets/ui-editor.png)

---

## Why AtlasForge v2.0?

Auditing **Unity Sprite Atlas v2**, **Stride 3D (`AtlasTextureFactory.cs`)**, **Godot 4 (`AtlasTexture`)**, **Unreal Paper2D**, and commercial packers reveals four structural failure modes when atlases meet GPU block compression (**BC7**, **ASTC 4×4 & 6×6**, **Basis Universal KTX2 UASTC+Zstd**) and mipmaps:

1. **Cross-Sprite Block Contamination (Especially Mobile ASTC 6×6):** Even a 2px gutter (`2+2 = 4px`) leaves **141** 6×6 ASTC blocks straddling neighboring sprites in our 56-sprite benchmark. AtlasForge's strict `LCM(BlockSize, 2^MipLevel)` alignment drops this to **0**.
2. **Dark Alpha Halos & Endpoint Pollution:** Transparent `(0, 0, 0, 0)` pixels drag bilinear filtering and BC7/ASTC color endpoints toward black. AtlasForge runs **Felzenszwalb–Huttenlocher *O(N)* Exact Separable Voronoi EDT** to fill transparent RGB smoothly while keeping `Alpha = 0`, eliminating **99.994%** of silhouette halo MSE (`4,068.73 → 0.26`).
3. **Post-Pack Mipmap Bleed (Mip 1–3):** Post-pack atlas mipmapping collapses gutters (`2px → 1px → 0.5px → 0.25px`). AtlasForge builds isolated per-sprite **2-pass separable linear-light Lanczos-2** mip pyramids, hitting **0.00 MSE** across Mip 1, Mip 2, and Mip 3.
4. **Duplicate Animation Frames & Quad Overdraw:** AtlasForge adds **SHA-256 Content-Addressable Alias Deduplication** and **block-safe Andrew's Monotone Chain Tight Convex Hulls** to cut both VRAM and mobile GPU fragment overdraw — without breaking GPU block isolation.

---

## Measured Profiling Benchmarks (56-Sprite Corpus, Release Build)

> *Methodology note: PSNR and SSIM are measured with a deterministic 4×4 / 6×6 2-endpoint 3-bit block-codec proxy simulator modeling endpoint pollution and cross-block contamination. AtlasForge packs 48 unique sprites after SHA-256 deduplication of 8 identical frames.*

![AtlasForge v2.0 Dual 4x4 & Mobile ASTC 6x6 Benchmarks UI](docs/assets/ui-benchmarks.png)

### Suite A — 4×4 Block Codec (BC7 / ASTC 4×4 / BasisU KTX2 UASTC)

| Pipeline | Uniq / Dup | Sprite Util | Overdraw Saved | PSNR (dB) | SSIM | Cross-Blks | Fringe MSE | Mip 1 / 2 / 3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, Straight Alpha) | 56 / 0 | 58.8% | 0.0% | 39.03 | 0.9856 | 1,294 | 3,934.05 | 151.95 / 479.12 / 1239.49 | 41.5 |
| Standard Engine (2px Transparent Pad) | 56 / 0 | 70.2% | 0.0% | 39.12 | 0.9866 | 0 | 4,068.73 | 117.38 / 171.81 / 443.97 | 26.9 |
| Standard Engine (2px Edge-Clamp) | 56 / 0 | 70.2% | 0.0% | 39.28 | 0.9884 | 0 | 3,367.46 | 118.54 / 175.73 / 483.30 | 28.8 |
| AtlasForge v1 (CPU JFA+1 Ref) | 48 / 8 | 62.2% | 11.4% | 42.13 | 0.9964 | 0 | 0.26 | 0.00 / 0.00 / 0.00 | 33.6 |
| **AtlasForge v2 (Exact O(N) EDT + Block-4×4)** | **48 / 8** | **62.2%** | **11.4%** | **42.13 (+3.01)** | **0.9964** | **0** | **0.26 (-99.99%)** | **0.00 / 0.00 / 0.00** | **24.2** |

### Suite B — Mobile ASTC 6×6 Block Codec (3.56 bpp, -88.9% VRAM vs RGBA8)

| Pipeline | Uniq / Dup | PSNR (dB) | SSIM | Cross-Blks | Fringe MSE | Mip 1 / 2 / 3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, ASTC 6×6) | 56 / 0 | 34.94 | 0.9716 | 1,023 | 3,934.05 | 151.95 / 479.12 / 1239.49 | 41.5 |
| Standard Engine (2px Transparent, ASTC 6×6) | 56 / 0 | 34.73 | 0.9742 | 141 | 4,068.73 | 117.38 / 171.81 / 443.97 | 26.9 |
| Standard Engine (2px Edge-Clamp, ASTC 6×6) | 56 / 0 | 34.41 | 0.9758 | 141 | 3,367.46 | 118.54 / 175.73 / 483.30 | 28.8 |
| **AtlasForge v2 (Exact EDT + Block-6×6)** | **48 / 8** | **38.56 (+3.83)** | **0.9881** | **0** | **0.26** | **0.00 / 0.00 / 0.00** | **22.7** |

---

## Visual Proofs & Interactive Simulator

**Raw RGB Channel (Ignoring Alpha) — Naive vs Standard Engine 2px Gutter vs AtlasForge v2 Exact Voronoi EDT:**  
![Exact Voronoi RGB Dilation Comparison](docs/assets/comparison-jfa-rgb.png)

**Mip Level 2 (10× Zoom) — Neighbor Mipmap Bleed vs Isolated Linear-Light Lanczos-2:**  
![Mipmap Bleed Comparison](docs/assets/comparison-mipbleed.png)

**Interactive Browser Block-Alignment, Convex Hull & Deduplication Simulator (`https://bilgehandk.github.io/atlasforge/#playground`):**  
![AtlasForge v2.0 Interactive Browser Simulator](docs/assets/ui-simulator.png)

---

## Quick Start (Zero-Dependency .NET 10 CLI)

```bash
git clone https://github.com/bilgehandk/atlasforge.git
cd atlasforge

# Run all 13 unit & regression tests
dotnet test

# Pack any folder of PNGs into block-aligned atlases + mip chains + Unity/Stride/Godot/Unreal metadata
dotnet run --project src/AtlasForge.Cli -c Release -- pack \
  --input ./my-sprites \
  --output ./out/atlas \
  --name heroes \
  --block-size 4 \
  --padding 4 \
  --mips 4 \
  --engines unity,stride,godot,unreal,json

# Run the full 4x4 + 6x6 profiling benchmark suite
dotnet run --project src/AtlasForge.Cli -c Release -- benchmark
```

## Architecture & Engineering Docs

- [Live Interactive Article & Simulator (GitHub Pages)](https://bilgehandk.github.io/atlasforge/)
- [Product Requirements Document v2.0 (PRD)](docs/PRD.md)
- [Two-Axis Code Review & Phased Principal Engineer Grilling v2.0](docs/GRILLING_V2_PHASES.md)
- [Original Architecture Grilling & ADRs (v1.0)](docs/ARCHITECTURE_GRILLING.md)
- [Generated Multi-Engine Export Examples](examples/) (`Unity`, `Stride .sdsheet`, `Godot 4 .tres`, `Unreal Paper2D`, `Universal JSON`)

## License

MIT — see [LICENSE](LICENSE).

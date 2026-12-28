# AtlasForge v3.0

**Zero-bleed, GPU block-aligned sprite atlas compiler, native KTX 2.0 + OpenEXR studio & compression profiler for Unity 6, Stride 3D, Godot 4, and Unreal Paper2D.**

[![License: MIT](https://img.shields.io/badge/License-MIT-34d399.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-38bdf8.svg)](https://dotnet.microsoft.com/)
[![Zero Dependencies](https://img.shields.io/badge/Core%20Dependencies-0%20NuGet-a78bfa.svg)](src/AtlasForge.Core/AtlasForge.Core.csproj)
[![Tests](https://img.shields.io/badge/Tests-27%2F27%20Passing-34d399.svg)](tests/AtlasForge.Tests/)
[![AtlasForge Studio v3.0](https://img.shields.io/badge/Web%20Editor-Launch%20Studio%20v3.0-34d399.svg)](https://bilgehandk.github.io/atlasforge/editor.html)
[![Live Docs](https://img.shields.io/badge/GitHub%20Pages-Article%20%26%20Benchmarks-fbbf24.svg)](https://bilgehandk.github.io/atlasforge/)

> **Try AtlasForge Studio v3.0 in Your Browser (PNG / WebP / OpenEXR → Native `.ktx2` + Block Heatmap + Mip 0–3 + Culling Bounds + Unity/Stride/Godot/Unreal):**  
> **https://bilgehandk.github.io/atlasforge/editor.html**  
> **Read the Full Technical Article & Tri-Codec Benchmarks:**  
> **https://bilgehandk.github.io/atlasforge/**

![AtlasForge Studio v3.0 Web Editor Tool](docs/assets/ui-editor.png)

---

## What's New in AtlasForge v3.0

Distilled directly from upstream graphics-engine and texture-codec engineering across **Stride 3D**, **Google Filament**, **ARM ASTC**, and **Khronos KTX 2.0**:

1. **Native Zero-Dependency KTX 2.0 Encoder, Decoder & Strict Validator (`Ktx2Codec` + `Ktx2Validator`):**
   - Emits spec-compliant `.ktx2` containers directly from `.NET 10` and the browser Studio Editor — full 80-byte header, smallest-to-largest embedded mip pyramid, **DFD v1.3** (`KHR_DF_TRANSFER_SRGB` with mandatory Alpha `LINEAR` qualifier vs. `KHR_DF_TRANSFER_LINEAR`, PMA flag), UTF-8 sorted KVD (`KTXorientation=rd`, `KTXswizzle=rrr1` for single-channel luminance, `KTXwriter`), and optional RFC-1950 **ZLIB supercompression (-67.6% disk size)**.
   - Replaces legacy `toktx --assign_oetf` recipes with modern **`ktx create`** and **`astcenc -cs` / `-cl`** commands.
2. **Zero-Dependency OpenEXR (`.exr`) Intake & Strict Channel Validation (`ExrCodec`):**
   - Decodes scanline & tiled OpenEXR (`NONE`, `ZIPS`, `ZIP`; `HALF`, `FLOAT`, `UINT`), preserves single-channel `"Y"` greyscale luminance into **`VK_FORMAT_R8_UNORM` + `KTXswizzle=rrr1`** (**-75% VRAM**), warns when ignoring extra AOVs alongside RGBA, and explicitly rejects unrecognized-only (`Z`, `X/Y/Z`), luminance-chroma (`Y/RY/BY`), and luminance-alpha (`Y/A`) files instead of silently outputting black frames.
3. **End-to-End Linear vs. sRGB Color Space Discipline & Monotonic `SpriteId`:**
   - Linear data atlases (normal maps, roughness, metallic, SDF/height masks) skip sRGB gamma transfer in mipmaps & PMA, emit `R8G8B8A8_UNORM` / `R8_UNORM` in KTX 2.0, and automatically set `importer.sRGBTexture = false` in `AtlasForgeUnityImporter.cs`.
   - Monotonic never-reused `SpriteId` eliminates stale selection and cache aliasing across edits.
4. **Pivot-Aware Culling Bounds (`SpriteBoundsCalculator`):**
   - Single-source-of-truth `centerOffset`, `localMin/Max`, and camera-independent `billboardRadius` (safe for `Rotated90` and empty regions without NaN) exported to Universal JSON v3, Unity, and Stride `.sdsheet` — and visualized live in Studio v3.0.
5. **Mobile ASTC 5×5 Sweet Spot (5.12 bpp) & Per-Block Risk Profiler:**
   - Benchmarks **4×4**, **5×5**, and **6×6** block footprints plus **Worst-Block PSNR** and **ASTC Dual-Plane Risk** blocks (uncorrelated RGB+Alpha variance).

---

## Measured Tri-Codec Benchmarks (56-Sprite Corpus, Release Build)

> *Headline finding: **AtlasForge v3 ASTC 5×5 (`40.07 dB` @ 5.12 bpp, -36% VRAM vs 4×4)** beats **Standard Engine 4×4 (`39.12 dB` @ 8.0 bpp)** by **+0.95 dB**, while Voronoi dilation lifts worst-block PSNR by **+8.4 to +15.1 dB** and cuts 4×4 ASTC dual-plane risk blocks from **53 → 1 (-98.1%)**.*

![AtlasForge v3.0 Tri-Codec Benchmarks UI](docs/assets/ui-benchmarks.png)

### Suite A — 4×4 Block Codec (BC7 / ASTC 4×4 / BasisU KTX2 UASTC)

| Pipeline | Uniq / Dup | Util | PSNR (dB) | Worst-Blk | SSIM | X-Blks | DP-Risk | Fringe MSE | Mip 1 / 2 / 3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad) | 56 / 0 | 58.8% | 39.03 | 20.4 | 0.9856 | 1,294 | 103 | 3,934.05 | 152 / 479 / 1239 | 47.8 |
| Standard Engine (2px Transparent) | 56 / 0 | 70.2% | 39.12 | 20.3 | 0.9866 | 0 | 53 | 4,068.73 | 117 / 172 / 444 | 27.6 |
| Standard Engine (2px Edge-Clamp) | 56 / 0 | 70.2% | 39.28 | 12.1 | 0.9884 | 0 | 65 | 3,367.46 | 119 / 176 / 483 | 28.3 |
| **AtlasForge v3 (Exact O(N) EDT + 4×4)** | **48 / 8** | **62.2%** | **42.13 (+3.01)** | **28.7 (+8.4)** | **0.9964** | **0** | **1 (-98%)** | **0.26 (-99.99%)** | **0 / 0 / 0** | **23.8** |

### Suite B — Mobile ASTC 5×5 Sweet Spot (5.12 bpp, -84.0% VRAM vs RGBA8)

| Pipeline | Uniq / Dup | PSNR (dB) | Worst-Blk | SSIM | X-Blks | DP-Risk | Fringe MSE | Mip 1 / 2 / 3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, ASTC 5×5) | 56 / 0 | 36.70 | 16.4 | 0.9786 | 1,193 | 43 | 3,934.05 | 152 / 479 / 1239 | 47.8 |
| Standard Engine (2px Transparent, 5×5) | 56 / 0 | 36.53 | 18.4 | 0.9799 | 0 | 42 | 4,068.73 | 117 / 172 / 444 | 27.6 |
| Standard Engine (2px Edge-Clamp, 5×5) | 56 / 0 | 36.39 | 11.3 | 0.9821 | 0 | 92 | 3,367.46 | 119 / 176 / 483 | 28.3 |
| **AtlasForge v3 (Exact EDT + 5×5)** | **48 / 8** | **40.07 (+3.54)** | **27.9 (+9.5)** | **0.9916** | **0** | **16** | **0.26** | **0 / 0 / 0** | **16.4** |

### Suite C — Mobile ASTC 6×6 Block Codec (3.56 bpp, -88.9% VRAM vs RGBA8)

| Pipeline | Uniq / Dup | PSNR (dB) | Worst-Blk | SSIM | X-Blks | DP-Risk | Fringe MSE | Mip 1 / 2 / 3 | Build (ms) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, ASTC 6×6) | 56 / 0 | 34.94 | 18.2 | 0.9716 | 1,023 | 67 | 3,934.05 | 152 / 479 / 1239 | 47.8 |
| Standard Engine (2px Transparent, 6×6) | 56 / 0 | 34.73 | 12.0 | 0.9742 | 141 | 63 | 4,068.73 | 117 / 172 / 444 | 27.6 |
| Standard Engine (2px Edge-Clamp, 6×6) | 56 / 0 | 34.41 | 10.8 | 0.9758 | 141 | 133 | 3,367.46 | 119 / 176 / 483 | 28.3 |
| **AtlasForge v3 (Exact EDT + 6×6)** | **48 / 8** | **38.56 (+3.83)** | **27.1 (+15.1)** | **0.9881** | **0** | **37** | **0.26** | **0 / 0 / 0** | **25.5** |

---

## Visual Proofs

**Raw RGB Channel (Ignoring Alpha) — Naive vs Standard Engine 2px Gutter vs AtlasForge v3 Exact Voronoi EDT:**  
![Exact Voronoi RGB Dilation Comparison](docs/assets/comparison-jfa-rgb.png)

**Mip Level 2 (10× Zoom) — Neighbor Mipmap Bleed vs Isolated Linear-Light Lanczos-2:**  
![Mipmap Bleed Comparison](docs/assets/comparison-mipbleed.png)

---

## Quick Start (Zero-Dependency .NET 10 CLI)

```bash
git clone https://github.com/bilgehandk/atlasforge.git
cd atlasforge

# Run all 27 unit & regression tests
dotnet test -c Release

# Pack any folder of PNG and/or OpenEXR (.exr) sprites into block-aligned PNG + native KTX 2.0 + engine metadata
dotnet run --project src/AtlasForge.Cli -c Release -- pack \
  --input ./my-sprites \
  --output ./out/atlas \
  --name heroes \
  --block-size 5 \
  --padding 4 \
  --mips 4 \
  --color-space srgb \
  --ktx2-zlib \
  --engines unity,stride,godot,unreal,json

# Validate any KTX 2.0 container (80-byte header, DFD v1.3, KVD, mip layout)
dotnet run --project src/AtlasForge.Cli -c Release -- validate-ktx2 ./out/atlas/heroes_0.ktx2

# Run the full 4x4 + 5x5 + 6x6 profiling benchmark suite
dotnet run --project src/AtlasForge.Cli -c Release -- benchmark
```

## Architecture & Engineering Docs

- [Live Interactive Article & Benchmarks (GitHub Pages)](https://bilgehandk.github.io/atlasforge/)
- [AtlasForge Studio v3.0 Web Editor](https://bilgehandk.github.io/atlasforge/editor.html)
- [v3.0 Senior TPM Spec & Phased Principal Engineer Grilling](docs/GRILLING_V3_PHASES.md)
- [v2.0 Two-Axis Code Review & Phased Grilling](docs/GRILLING_V2_PHASES.md)
- [Product Requirements Document (PRD)](docs/PRD.md)
- [Generated Multi-Engine Export Examples](examples/) (`Unity`, `Stride .sdsheet`, `Godot 4 .tres`, `Unreal Paper2D`, `Universal JSON v3`)

## License

MIT — see [LICENSE](LICENSE).

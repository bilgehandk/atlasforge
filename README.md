# AtlasForge

**Zero-bleed, GPU block-aligned sprite atlas packer & compression pipeline for Unity, Stride, Godot 4, and Unreal Paper2D.**

[![License: MIT](https://img.shields.io/badge/License-MIT-34d399.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-38bdf8.svg)](https://dotnet.microsoft.com/)
[![Live Docs & Simulator](https://img.shields.io/badge/GitHub%20Pages-Live%20Article%20%26%20Demo-a78bfa.svg)](https://bilgehandk.github.io/atlasforge/)

> **Read the full interactive technical article, visual proofs, and live browser atlas simulator:**  
> **https://bilgehandk.github.io/atlasforge/**

---

## Why AtlasForge?

Built-in sprite atlas packers in **Unity**, **Stride**, **Godot 4**, and **Unreal Paper2D** pack sprites at arbitrary pixel coordinates, leave transparent gutters filled with `(0, 0, 0, 0)`, and generate mipmaps *after* packing. When combined with GPU block compression (**BC7**, **ASTC 4×4 / 6×6**, **ETC2**, **Basis Universal KTX2 UASTC**) and mipmapping, this causes:

1. **Cross-Sprite Block Contamination** — 4×4 or 6×6 compression blocks straddle adjacent sprites and bleed colors across them.
2. **Dark Alpha Halos (Fringing)** — `(0, 0, 0, 0)` transparent pixels drag bilinear filtering and BC7/ASTC color endpoints toward black.
3. **Cross-Sprite Mipmap Bleed** — gutters collapse at Mip 1–2 (`2px -> 1px -> 0.5px`), mixing neighbor sprites together.

**AtlasForge** fixes all three at the architectural root:
- **Strict GPU Block-Boundary Alignment** — Every slot snaps to `LCM(BlockSize, 2^MipLevel)` via 5-heuristic **MaxRects** (Jylänki 2010), guaranteeing **0 cross-contaminated blocks**.
- **Per-Sprite JFA+1 Voronoi Alpha Dilation** — Propagates nearest opaque RGB into transparent pixels (keeping `Alpha = 0`), eliminating **99.98%** of silhouette halos and boosting 4×4 block-codec PSNR.
- **Per-Sprite Isolated Linear-Light Lanczos-2 Mipmaps** — Downsamples each sprite independently in linear light before compositing into atlas mip levels, achieving **0.00 Mip-1 bleed**.
- **Tight Alpha Trimming with Sub-Pixel Pivot Preservation** — Strips empty transparent margins while preserving exact pivot coordinates across engines.
- **Universal Cross-Engine Exporters (`IAtlasExporter`)** — Native outputs for **Unity**, **Stride (`.sdsheet`)**, **Godot 4 (`.tres`)**, **Unreal Paper2D**, and **Universal JSON** — with **zero external NuGet dependencies** in `AtlasForge.Core`.

---

## Measured Profiling Results (48-Sprite Corpus, 4×4 Block Codec)

| Pipeline | Area Util % | 4×4 PSNR (dB) | 4×4 SSIM | Cross-Blks | Fringe Halo MSE | Mip-1 Bleed MSE | Mip-2 Bleed MSE |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Naive Atlas (0px pad, Straight Alpha) | 53.1% | 40.13 | 0.9896 | 1,015 | 607.63 | 146.70 | 599.49 |
| Standard Engine (2px pad, Unaligned) | 65.3% | 39.86 | 0.9906 | 0 | 1,808.05 | 145.96 | 228.96 |
| **AtlasForge (Block-Aligned + JFA + Linear Mips)** | **74.2%** | **41.29** | **0.9958** | **0** | **0.26** | **0.00** | **0.07** |

### Visual Proof

**Raw RGB Channel (JFA+1 Voronoi Dilation vs Black Void):**  
![JFA Voronoi RGB Dilation Comparison](docs/assets/comparison-jfa-rgb.png)

**Mip Level 2 Bleed (10× Zoom — Naive vs Standard Engine 2px Pad vs AtlasForge):**  
![Mipmap Bleed Comparison](docs/assets/comparison-mipbleed.png)

---

## Quick Start

```bash
git clone https://github.com/bilgehandk/atlasforge.git
cd atlasforge
dotnet test
dotnet run --project src/AtlasForge.Cli -c Release -- benchmark
```

## Documentation

- [Live Interactive Article & Simulator (GitHub Pages)](https://bilgehandk.github.io/atlasforge/)
- [Product Requirements Document (PRD)](docs/PRD.md)
- [Architecture Grilling & Decision Records (ADRs)](docs/ARCHITECTURE_GRILLING.md)
- [Generated Multi-Engine Export Examples](examples/)

## License

MIT — see [LICENSE](LICENSE).

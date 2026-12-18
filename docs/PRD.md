# Product Requirements Document (PRD): AtlasForge v2.0

**Document Owner:** Senior Technical Product Manager  
**Engineering Lead:** Principal Game Engine Architect  
**Status:** v2.0 Production Specification  
**Target Engines:** Unity 6 (URP/HDRP), Stride 3D, Godot 4, Unreal Engine (Paper2D), WebGPU / Custom Engines

---

## 1. Executive Summary

Every major game engine's built-in sprite atlas pipeline (**Unity Sprite Atlas v2**, **Stride SpriteSheet**, **Godot 4 AtlasTexture**, **Unreal Paper2D**) and even commercial packers (**TexturePacker**) leave measurable quality, VRAM, or overdraw performance on the table when combined with modern GPU block compression (**BC7**, **ASTC 4×4 / 6×6**, **Basis Universal KTX2 UASTC+Zstd**) and mipmapping:

1. **Cross-Sprite Block Contamination (4×4 & 6×6):** Arbitrary packing or 2px gutters still allow 4×4 (at 0–1px pad) and **6×6 ASTC** (even at 2px pad!) blocks to straddle neighboring sprites.
2. **Dark Alpha Halos & Endpoint Pollution:** `(0, 0, 0, 0)` transparent pixels drag bilinear filtering and BC7/ASTC color endpoints toward black.
3. **Post-Pack Mipmap Bleed (Mip 1–3) & Gamma Darkening:** Post-pack mipmapping collapses gutters at Mip 1–3 and darkens antialiased edges in sRGB space.
4. **Redundant Animation Frames & Quad Overdraw:** Duplicate frames waste VRAM, while full-quad sprites waste mobile GPU fillrate on transparent corners.

**AtlasForge v2.0** solves all four in a **zero-dependency .NET 10 library & CLI** (`atlasforge pack` & `atlasforge benchmark`) with exact $O(N)$ Voronoi dilation, block-aligned multi-sort MaxRects, SHA-256 deduplication, tight convex hulls, isolated linear-light Lanczos-2 mipmaps (Mip 0–3), and deterministic cross-engine exporters.

---

## 2. Competitive Matrix (v2.0)

| Capability | Unity Atlas v2 | Stride 3D | Godot 4 | Unreal Paper2D | TexturePacker | **AtlasForge v2.0** |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| **Multi-Sort + 5-Heuristic MaxRects** | Partial | Single-sort | Manual | Basic | Yes | **Yes (20 combinations auto-best)** |
| **GPU Block Alignment (4×4 & 6×6 ASTC)** | No | No | No | No | Partial | **Yes (Strict LCM Grid, 0 cross-blocks)** |
| **Exact $O(N)$ Voronoi Alpha Dilation** | No | No | No | No | Approx bleed | **Yes (Felzenszwalb-Huttenlocher EDT)** |
| **Isolated Linear-Light Lanczos-2 Mipmaps** | No | No | No | No | No | **Yes (Mip 0–3, 0.00 bleed)** |
| **SHA-256 Duplicate Sprite Deduplication** | No | No | No | No | Yes (Paid) | **Yes (Open-Source MIT)** |
| **Tight Convex Hull + Overdraw Metrics** | Yes (Breaks blocks) | No | No | Yes | Yes (Paid) | **Yes (Block-safe hulls + overdraw %)** |
| **Cross-Engine Exporters (Deterministic)** | Unity only | Stride only | Godot only | Unreal only | Multi | **Unity + Stride + Godot + Unreal + JSON** |
| **Built-in 4×4 & 6×6 Quality/VRAM Profiler** | No | No | No | No | No | **Yes (PSNR/SSIM/Bleed/VRAM/BW)** |

---

## 3. Target KPIs (v2.0)

- **Cross-Contaminated Blocks (4×4 BC7/ASTC4×4 AND 6×6 ASTC6×6):** `0` blocks (`0.00 MSE`)
- **Alpha-Fringe Halo MSE:** `< 1.0` (> 99.9% reduction vs standard transparent-black gutters)
- **Mip 1 / Mip 2 / Mip 3 Cross-Sprite Bleed MSE:** `0.00` across all 3 mip levels
- **4×4 & 6×6 Block-Codec PSNR / SSIM:** Strictly higher than Naive, Engine 2px-Transparent, and Engine 2px-Clamp baselines
- **CPU Build Time (56-sprite corpus, multi-threaded Exact EDT + Separable Lanczos-2):** `< 60 ms` (≥ 3× faster than v1 JFA!)
- **Duplicate Frame VRAM Savings:** Automatic alias collapsing (100% exact SHA-256 match)
- **Mobile GPU Overdraw Reduction:** Measured per-sprite convex hull area savings (`25–55%` on non-rectangular sprites)

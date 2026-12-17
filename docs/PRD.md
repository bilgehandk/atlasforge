# Product Requirements Document (PRD): AtlasForge

**Document Owner:** Senior Technical Product Manager  
**Engineering Lead:** Principal Game Engine Architect  
**Status:** Approved & In Implementation  
**Target Engines:** Unity (URP/HDRP/Built-in), Stride 3D, Godot 4, Unreal Engine (Paper2D), Custom / WebGL / WebGPU

---

## 1. Executive Summary

Modern 2D, 2.5D, and UI-heavy 3D games depend on **Sprite Atlases** to collapse draw calls and keep CPU render submission within frame budgets (16.7 ms @ 60 fps; 10.8 ms mobile thermal headroom). However, every major game engine's built-in atlas pipeline — **Unity Sprite Atlas v2**, **Stride SpriteSheet**, **Godot 4 AtlasTexture**, and **Unreal Paper2D** — suffers from the same four structural visual/performance defects when combined with GPU block compression (**BC7**, **ASTC**, **ETC2**, **Basis Universal KTX2/UASTC**) and mipmapping:

1. **Block-Compression Cross-Bleed:** Arbitrary pixel-coordinate packing causes 4×4 (BC7/ASTC 4×4/ETC2) or 6×6/8×8 (ASTC) compression blocks to straddle neighboring sprites, sharing color endpoints across unrelated art and creating harsh edge artifacts.
2. **Alpha Fringing (Dark/White Halos):** Transparent pixels retaining `(0, 0, 0, 0)` bleed black RGB into sprite silhouettes during bilinear filtering, mipmap downsampling, and block compression endpoint interpolation.
3. **Cross-Sprite Mipmap Bleeding & Gamma Darkening:** Post-pack atlas mipmapping blends neighboring sprites together at lower mip levels ($1 \rightarrow 0.5 \rightarrow 0.25$ px gutters collapse), while sRGB-space averaging darkens antialiased edges and blurs fine details.
4. **Engine Lock-In & Pivot Drift:** Atlas metadata, trimming offsets, and compression presets are fragmented across engines, making multi-engine or asset-pipeline standardization painful and error-prone (e.g., pivot/center culling mismatches).

**AtlasForge** is a universal, engine-agnostic, zero-bleed sprite atlas compiler and quality profiling suite that eliminates all four defects by construction — delivering measurably higher **PSNR**, **SSIM**, **zero cross-block bleed**, **zero alpha fringe**, and **optimal VRAM/bandwidth** across Unity, Stride, Godot, and Unreal.

---

## 2. Competitive & Engine Gap Analysis

| Capability | Unity Sprite Atlas v2 | Stride SpriteSheet | Godot 4 AtlasTexture | Unreal Paper2D | **AtlasForge** |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Packing Algorithm** | Rect / Tight Polygon | MaxRects / Shelf | Manual / External | Rect | **Multi-Heuristic MaxRects (5 scorers + auto-best)** |
| **GPU Block Alignment (4×4 / 6×6 / 8×8)** | No | No | No | No | **Yes (Strict block-grid snapping)** |
| **JFA Voronoi Alpha Dilation** | No (zero-RGB only) | No (edge clamp only) | No (manual extrude) | No (manual extrude) | **Yes (Per-sprite JFA Voronoi RGB dilation)** |
| **Per-Sprite Isolated Linear PMA Mipmaps** | No (post-pack atlas mip) | No (post-pack atlas mip) | No (post-pack atlas mip) | No (post-pack atlas mip) | **Yes (Per-sprite linear-light Lanczos/Box PMA)** |
| **Tight Alpha Trim + Exact Pivot Preservation** | Yes | Partial | Yes | Yes | **Yes (Sub-pixel pivot preservation)** |
| **Universal Cross-Engine Export** | Unity only | Stride only | Godot only | Unreal only | **Unity + Stride + Godot + Unreal + JSON** |
| **Built-in Quality & Profiling Suite (PSNR/SSIM/Bleed/VRAM)** | No | No | No | No | **Yes (Automated before/after metrics)** |

---

## 3. Target Personas & Jobs-to-be-Done

- **Mobile / Cross-Platform Game Engineer:** Needs ASTC 4×4 / 6×6 and BC7 atlases that hit 60 fps within the 65% thermal headroom budget (10.8 ms) without sacrificing UI crispness or suffering black halos.
- **Technical Artist:** Wants crisp painterly/vector 2D sprites with zooming cameras (mipmaps ON) that never show seams, halos, or color contamination from adjacent sprites.
- **Engine / Tools Architect:** Wants a single deterministic CLI & C# library (`AtlasForge.Core`) that integrates into CI/CD pipelines and emits native metadata for Unity, Stride, Godot, and Unreal.

---

## 4. Success Metrics & KPIs (Measured via Profiling Suite)

| Metric | Baseline (Naive / Standard Engine Atlas) | AtlasForge Target |
| :--- | :---: | :---: |
| **Block-Boundary Cross-Bleed Error (MSE)** | > 15.0 (blocks straddle neighbor sprites) | **0.00 (Mathematically zero)** |
| **Alpha-Fringe Halo Error (MSE on silhouette)** | > 40.0 (straight alpha `(0,0,0,0)` bleed) | **< 1.0 (> 97% reduction)** |
| **Mipmap Cross-Sprite Bleed (Mip 1–3 MSE)** | > 25.0 (gutter collapse) | **0.00 (Isolated per-sprite mip pyramid)** |
| **BC7 / ASTC 4×4 Silhouette PSNR** | ~32–36 dB (endpoint pollution) | **> 42 dB (+6–10 dB gain)** |
| **Packing Area Utilization** | 70–82% | **> 82% (even with block alignment)** |
| **VRAM Savings vs Uncompressed RGBA8** | 0% (32 bpp) | **75% (BC7/ASTC 4×4 @ 8 bpp) to 88.9% (ASTC 6×6 @ 3.56 bpp)** |

---

## 5. MoSCoW Scope

### Must Have
- Clean SOLID/DIP C# (.NET 10) library (`AtlasForge.Core`) + CLI (`AtlasForge.Cli`) + xUnit test suite (`AtlasForge.Tests`)
- Tight alpha trimming with exact pivot/center coordinate preservation
- Multi-heuristic MaxRects bin packer with strict GPU block-boundary alignment (`BlockSize`: 1, 4, 6, 8, 16)
- Per-sprite **Jump Flooding Algorithm (JFA)** Voronoi alpha dilation
- **Linear-light Premultiplied Alpha (PMA)** + per-sprite isolated mipmap pyramid generation (Lanczos-2 & Box filters)
- Real GPU block-compression error simulator (4×4 BC7/ETC2/ASTC4x4 & 6×6 ASTC endpoint interpolation model) + PSNR / SSIM / Fringe / Mip-Bleed / Block-Bleed / VRAM / Disk / Bandwidth profiler
- Native exporters (`IAtlasExporter`): **Unity**, **Stride (`.sdsheet`)**, **Godot 4 (`.tres`)**, **Unreal Paper2D**, and **Universal JSON**
- Interactive GitHub Pages technical documentation & live browser demo

### Should Have
- Automated visual comparison generator (side-by-side zoomed PNGs of Naive vs Engine vs AtlasForge showing fringe, mipmap bleed, and block-grid overlays)
- Real benchmark runner exporting JSON/Markdown/HTML charts

### Won't Have (v1)
- Native C++ encoder bindings (`bc7enc`/`astcenc`/`basisu` binaries) bundled in repo (AtlasForge emits compression-ready block-aligned RGBA/PMA PNGs + mip chains + exact `ktx`/`astcenc`/`basisu` CLI commands and KTX2 container specs so it remains 100% portable with zero native binary bloat).

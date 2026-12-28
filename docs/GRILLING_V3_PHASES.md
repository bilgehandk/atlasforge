# AtlasForge v3.0 — Senior TPM Spec & Phased Principal Engineer `/grilling` Design Tree

> **Authoring Context:** Every architectural decision in AtlasForge v3.0 distills real-world production lessons from upstream graphics engine and texture-codec engineering across **Stride 3D (`#4490`)**, **Google Filament (`#10956`, `#10974`, `#10874`)**, **ARM `astc-encoder` (`#874`, `#876`)**, and **Khronos `KTX-Software` (`#1345`, `#971`)**, combined with the Khronos KTX 2.0 / DFD v1.3 specification, OpenEXR luminance channel conventions, and ARM ASTC encoding guidelines.

---

## Part 1: Senior Technical Product Manager — Refined Engineering Brief (v3.0)

### Problem Statement
AtlasForge v2.1 solved cross-block GPU bleeding, alpha-fringe halos, and post-pack mipmap collapse for RGBA8 PNG sprites, but a principal-level production audit reveals **six high-impact engineering gaps** that separate a strong sprite packer from an industry-grade graphics asset compiler:

1. **Obsolete KTX CLI & Missing Native KTX 2.0 Output:** `JsonAtlasExporter` still emits the removed `toktx --assign_oetf` command (deleted in `KTX-Software#1110`). AtlasForge outputs only PNGs instead of emitting real, spec-valid **Khronos KTX 2.0 (`.ktx2`)** containers with embedded mip pyramids, DFD v1.3 metadata, `KTXorientation`, `KTXswizzle`, and optional ZLIB supercompression.
2. **Missing Linear vs. sRGB Color Space Discipline:** `UnityAtlasExporter` hardcodes `importer.sRGBTexture = true`, `LinearPmaMipmapGenerator` always applies sRGB gamma transfer when `LinearSpaceMipmaps` is enabled, and CLI command hints lack linear data-map flags (`--assign-tf linear`, `astcenc -cl`). Packing normal maps, roughness masks, height maps, or SDF atlases silently corrupts linear values.
3. **No OpenEXR Ingestion or Channel Validation:** Modern 2D/2.5D VFX, HDR emissives, and greyscale luminance masks arrive as `.exr`. Naïve decoders silently produce black textures on non-RGBA AOVs (`Z`, `D/S`, `X/Y/Z`, `Y/RY/BY`, `Y/A`) or drop single-channel `"Y"` greyscale luminance semantics.
4. **No Pivot-Aware Culling Bounds or Billboard Radii:** Off-center pivots (e.g., bottom-middle characters) shift rendered quads away from entity origins. Without single-source-of-truth culling bounds (`centerOffset`, `localMin`, `localMax`, `billboardRadius`, safe for `Rotated90` and empty regions), downstream engines suffer frustum-culling pop-out (the exact Stride `#3227`/`#4490` defect).
5. **Missing ASTC 5×5 Sweet Spot & Per-Block Risk Diagnostics:** ARM's ASTC guidelines highlight **5×5 (5.12 bpp)** as the high-quality mobile sweet spot between 4×4 (8.0 bpp) and 6×6 (3.56 bpp). Aggregate PSNR also hides localized worst-case block blowups and **dual-plane risk blocks** (high uncorrelated RGB chroma + alpha variance inside a single ASTC block).
6. **Studio Web Editor Defects & Missing Inspection Workflows:** `docs/editor.js` draws the pivot crosshair in unrotated coordinates when `p.rotated === true` (`editor.js:487-488`) and exports untrimmed/unrotated Unity pivots (`editor.js:695`). The editor lacks native browser `.ktx2` export, `.exr` drop support, live block-error heatmap, mip-level scrubbing, and culling-bounds overlay.

### Release Acceptance Criteria (v3.0)
- **Zero NuGet dependencies** preserved in `AtlasForge.Core` (`.NET 10`, `<AllowUnsafeBlocks>false</AllowUnsafeBlocks>`).
- **100% Red-to-Green `/diagnosing-bugs` proof:** Every identified bug and new invariant is locked down by unit/integration tests before implementation.
- **Native KTX 2.0 Encoder, Decoder & Strict Spec Validator (`Ktx2Codec` + `Ktx2Validator`):** Emits valid `.ktx2` for `RGBA8_SRGB`, `RGBA8_UNORM`, and single-channel `R8_UNORM` (`KTXswizzle = "rrr1"`), with embedded mip pyramids and optional `KTX_SS_ZLIB` supercompression.
- **Zero-Dependency OpenEXR Reader (`ExrCodec`):** Decodes scanline & tiled uncompressed/ZIPS/ZIP OpenEXR (`HALF`/`FLOAT`/`UINT`), supports single-channel `"Y"` luminance, ignores extra AOVs with warnings when RGB exists, and explicitly rejects unrecognized-only (`Z`, `X/Y/Z`), luminance-chroma (`Y/RY/BY`), and luminance-alpha (`Y/A`) files.
- **Pivot-Aware Culling Bounds (`SpriteBoundsCalculator`):** Single-source-of-truth center offset, local AABB, and billboard radius for all sprites and deduplicated aliases, rotation-safe and NaN-safe.
- **Color Space & ASTC 5×5 + Per-Block Diagnostics:** Full `AtlasColorSpace` (`Srgb` / `Linear`) propagation, `BlockSize = 5` ASTC 5×5 benchmark suite, worst-block PSNR & dual-plane risk metrics, and modern `ktx create` / `astcenc` CLI generation.
- **AtlasForge Studio v3.0 & Mobile-Responsive GitHub Pages:** Both editor bugs fixed, browser `.ktx2` export + header/DFD inspector, browser `.exr` drop + channel validator, 5 viewport modes (`RGBA`, `Raw RGB`, `Alpha`, `Block Heatmap`, `Mip 0–3`), live `Bounds` overlay, monotonic never-reused `spriteId`, verified visually on desktop & mobile.

---

## Part 2: Phased Principal Game Engine Engineer `/grilling` Design Tree

### Round 1 — Container Format, Binary Layout & Zero-Dependency Scope

❓ **Q1 — Should AtlasForge shell out to external `ktx`/`astcenc` binaries for `.ktx2` output, or build a native zero-dependency KTX 2.0 codec inside `AtlasForge.Core`?**

➡️ **Principal Engineer Decision (ADR-012: Native Zero-Dependency KTX 2.0 Container + Strict Spec Validator):**  
Shelling out breaks CI portability, offline deterministic builds, and browser Studio parity. Instead, `AtlasForge.Core.Imaging` implements **`Ktx2Codec`** and **`Ktx2Validator`** natively in pure .NET 10:
- **Exact KTX 2.0 binary compliance:** 80-byte header (`«KTX 20»\r\n\x1A\n`), 24-byte `levelIndex[0..levelCount-1]`, **Basic Data Format Descriptor (DFD v1.3)** (`vendorId=0`, `descriptorType=0`, `versionNumber=2`, `colorModel=KHR_DF_MODEL_RGBSDA`, `colorPrimaries=KHR_DF_PRIMARIES_BT709`), lexicographically sorted **Key/Value Data (KVD)** (`KTXorientation="rd\0"`, `KTXswizzle="rrr1\0"` for single-channel greyscale, `KTXwriter="AtlasForge v3.0\0"`), and **smallest-to-largest mip image payload ordering** (`levelCount - 1` down to `0`) with exact 4-byte/typeSize alignment per KTX 2.0 §3.11.
- **DFD Transfer & Alpha Correctness:** For `VK_FORMAT_R8G8B8A8_SRGB`, DFD uses `KHR_DF_TRANSFER_SRGB` and sets `KHR_DF_SAMPLE_DATATYPE_LINEAR` (`0x10`) ONLY on channel 3 (Alpha) — never on RGB. For `VK_FORMAT_R8G8B8A8_UNORM` and `VK_FORMAT_R8_UNORM`, DFD uses `KHR_DF_TRANSFER_LINEAR` (no `LINEAR` flag needed on samples since transfer function is already linear, matching Khronos DFD v1.3 specification). `KHR_DF_FLAG_ALPHA_PREMULTIPLIED` (`0x01`) is set iff `PremultiplyAlpha == true`.
- **Optional ZLIB Supercompression (`KTX_SS_ZLIB = 3`):** Powered by BCL `System.IO.Compression.ZLibStream` — zero external packages, dramatically smaller `.ktx2` files on disk, and round-trip decoded/verified by `Ktx2Codec.Decode` and `Ktx2Validator.Validate`.
- **Modern External Transcoding Recipes:** `JsonAtlasExporter` emits current Khronos **`ktx create`** commands (replacing deleted `toktx` and `--assign_oetf`) for UASTC/ETC1S hardware transcoding and **`astcenc -cs` / `-cl`** for native ASTC 4×4, 5×5, and 6×6!

---

❓ **Q2 — How should single-channel greyscale textures (e.g., opacity masks, SDFs, height maps, OpenEXR `"Y"` luminance) be represented in KTX 2.0 and the atlas pipeline?**

➡️ **Principal Engineer Decision (ADR-013: First-Class Luminance Preservation + `R8_UNORM` + `KTXswizzle = "rrr1"`):**  
Packing greyscale masks as 4-channel `RGBA8` wastes **75% VRAM** and forces `sRGB` gamma traps.
- `SpriteInput` records `IsGreyscale` (automatically `true` for single-channel OpenEXR `"Y"` inputs or explicit greyscale PNGs when `OutputChannels == AtlasChannelMode.Auto`).
- When every sprite on an atlas page is greyscale (or `AtlasOptions.OutputChannels == AtlasChannelMode.LuminanceR8`), `AtlasPage.ChannelMode` resolves to `LuminanceR8`:
  - `Ktx2Codec` writes **`VK_FORMAT_R8_UNORM`** (1 byte/pixel — **4× smaller** than RGBA8!), sets DFD to 1-channel `KHR_DF_CHANNEL_RGBSDA_RED` (`0`) with `KHR_DF_TRANSFER_LINEAR`, and writes KVD **`KTXswizzle = "rrr1"`** so Vulkan/Filament/Unity/Godot sample `(Y, Y, Y, 1.0)` automatically without shader edits!
  - `JsonAtlasExporter` emits `ktx create --format R8_UNORM --assign-tf linear --swizzle rrr1 ...`.

---

### Round 2 — OpenEXR Channel Safety, Color Space & Pivot-Aware Bounds

❓ **Q3 — What subset of OpenEXR must a zero-dependency reader support, and what failure modes must it explicitly guard against?**

➡️ **Principal Engineer Decision (ADR-014: Strict OpenEXR Channel Validation Matching `KTX-Software#1345`):**  
Most engine EXR loaders fail silently by producing black RGBA frames when handed non-color AOVs (`Z`, `normal.X/Y/Z`, `Y/RY/BY`, `Y/A`). `ExrCodec` implements:
- **Container & Compression:** OpenEXR v2 magic (`0x01312F76`), single-part scanline (`flags` bit 9 = 0) AND tiled (`flags` bit 9 = 1) files, `NO_COMPRESSION (0)`, `ZIPS (2)`, and `ZIP (3)` (via BCL `ZLibStream` + OpenEXR horizontal delta predictor & byte deinterleaver), and `HALF (1)`, `FLOAT (2)`, `UINT (0)` pixel types.
- **Channel Semantics (Zero Silent Black Frames):**
  1. **Standard RGBA subset:** At least one of `R`, `G`, `B` exists (case-sensitive OpenEXR convention; `A` optional, defaulting to `1.0`). Any extra channels (`Z`, `depth`, auxiliary `Y/RY/BY`) are ignored with structured `Warnings` on `ExrLoadResult`.
  2. **Single-channel Luminance (`"Y"`):** Exact single channel `"Y"` (no `R/G/B`, no `RY/BY`, no `A`) → decoded as `IsGreyscale = true`, `ColorSpace = Linear`, with RGB preview `(Y, Y, Y, 1.0)`.
  3. **Explicit Rejection (`InvalidDataException`):**
     - Unrecognized-only channels (e.g., `Z`, `D/S`, `X/Y/Z`, `layer.R/G/B`)
     - Luminance/chroma (`Y/RY/BY` without `R/G/B`) — requires chroma upsampling not silently approximated as black
     - Luminance-alpha (`Y/A` without `R/G/B`) — distinct dual-channel contract not silently dropped
- **Linear vs. sRGB Ingestion:** When `decodeAsLinear == true`, values are clamped `[0, 1]` linearly to 8-bit without gamma; when `false`, linear HDR values undergo exposure scaling and IEC 61966-2-1 linear-to-sRGB encoding.

---

❓ **Q4 — How do we guarantee Linear Data Atlases (normal maps, roughness, metallic, SDFs) never suffer sRGB gamma corruption across mipmaps, KTX2, and Unity?**

➡️ **Principal Engineer Decision (ADR-015: End-to-End `AtlasColorSpace` Contract):**  
Add `AtlasColorSpace { Srgb, Linear }` to `AtlasOptions` (default `Srgb` for backward compatibility).
- `LinearPmaMipmapGenerator`: When `options.ColorSpace == AtlasColorSpace.Linear`, pixels are already linear — `useSrgbTransfer = false` (no `SrgbToLinear` / `LinearToSrgb` gamma curve applied!), preserving exact linear averages for normals/roughness/masks!
- `Ktx2Codec`: Maps `Srgb` → `VK_FORMAT_R8G8B8A8_SRGB` (`KHR_DF_TRANSFER_SRGB`), `Linear` → `VK_FORMAT_R8G8B8A8_UNORM` or `VK_FORMAT_R8_UNORM` (`KHR_DF_TRANSFER_LINEAR`).
- `UnityAtlasExporter`: Generates `importer.sRGBTexture = false;` when `ColorSpace == Linear` (fixing the hardcoded `true` bug!).
- `JsonAtlasExporter`: Switches `ktx create` format/transfer flags and `astcenc -cs` vs `-cl` automatically.

---

❓ **Q5 — How do we eliminate Stride `#3227`-style frustum-culling pop-out for off-center pivots across all target engines?**

➡️ **Principal Engineer Decision (ADR-016: Single-Source-of-Truth `SpriteBoundsCalculator`):**  
Mirroring the exact architecture merged in `stride3d/stride#4490`:
- For any sprite (or deduplicated alias) with original size `(W, H)`, trimmed rect `(tx, ty, tw, th)`, and preserved pivot `(px, py)` in trimmed-local pixel coordinates (top-left origin, Y-down):
  - Trimmed center in unrotated local coordinates: `centerLocal = (tw / 2, th / 2)`.
  - Pivot-to-center offset (Y-up engine space, matching Stride/Unity/Unreal):
    `centerOffset = (tw * 0.5f - px, py - th * 0.5f)` (and zero if `tw <= 0 || th <= 0` — guaranteed NaN-free!).
  - Local culling AABB around pivot:
    `localMin = (centerOffset.X - tw * 0.5f, centerOffset.Y - th * 0.5f)`,
    `localMax = (centerOffset.X + tw * 0.5f, centerOffset.Y + th * 0.5f)`.
  - Camera-independent **Billboard Culling Radius** (covers arbitrary 3D camera-facing rotation around the pivot!):
    `billboardRadius = hypot(|centerOffset.X| + tw * 0.5f, |centerOffset.Y| + th * 0.5f)`.
  - **Atlas-Space Rotated Pivot Helper:** `ExporterUtilities.ComputeAliasAtlasPivot` + `SpriteBoundsCalculator.ComputeAtlasPivot` guarantees identical 90° CW rotation math (`(trimH - py, px)`) in C# Core AND `docs/editor.js`.

---

### Round 3 — Mobile ASTC 5×5, Per-Block Risk Profiler & Studio Editor v3.0

❓ **Q6 — Why add ASTC 5×5 and per-block dual-plane risk diagnostics to `AtlasQualityProfiler`?**

➡️ **Principal Engineer Decision (ADR-017: ASTC 5×5 Suite + Localized Block Risk Metrics):**  
- **ASTC 5×5 (5.12 bpp)** is ARM's recommended mobile sweet spot for hero UI/2D art when 4×4 (8.0 bpp) exceeds VRAM/bandwidth budget but 6×6 (3.56 bpp) softens sharp bevels. Supporting `BlockSize = 5` aligns slots to exact multiples of 5 (`AlignDown(MaxPageSize, 5)`), guaranteeing **0 cross-contaminated 5×5 blocks** where standard 2px-padded engines contaminate hundreds!
- **Per-Block Diagnostics (`BlockDiagnosticReport`):** Mean PSNR masks localized edge failure. For every `blockSize × blockSize` block containing foreground pixels, we compute:
  1. Per-block compression MSE & `WorstBlockPsnrDb` (the worst 1% / single worst block on the page).
  2. `HighErrorBlockCount` (blocks with PSNR < 28 dB).
  3. **`DualPlaneRiskBlockCount`:** Blocks where both RGB chromatic variance AND alpha variance exceed thresholds while `|corr(luma, alpha)| < 0.65` — the exact statistical signature that forces ASTC encoders into dual-plane mode (reducing available partition count and weight precision).

---

❓ **Q7 — How do we prevent stale cache/selection aliasing in AtlasForge metadata and Studio Editor across sprite edits?**

➡️ **Principal Engineer Decision (ADR-018: Monotonic Never-Reused `SpriteId`):**  
Directly applying the `google/filament#10956` lesson (never key caches/selection by recycled handles or array indices):
- Every `SpriteInput`, `PackedSprite`, and `SpriteAlias` carries a monotonic, never-reused `ulong SpriteId` (starting at `1`; `0` reserved as invalid sentinel).
- In `AtlasForge Studio`, deleting, clearing, or re-adding sprites monotonically increments `nextSpriteId` — selection state, inspector bindings, and exported `atlasforge/v3` metadata can never alias a deleted sprite.

---

❓ **Q8 — What makes AtlasForge Studio v3.0 (`docs/editor.html`) a genuinely useful, daily-driver graphics engineering tool on desktop AND mobile?**

➡️ **Principal Engineer Decision (ADR-019: Browser-Native KTX2 + EXR + Block Heatmap + Bounds Studio):**
1. Fix both real v2.1 editor bugs immediately:
   - Rotated 90° CW pivot crosshair drawing (`editor.js:487-488`).
   - Unity JSON export using trimmed + rotated `atlasPivot` (`editor.js:695`).
2. Add **zero-dependency browser `.ktx2` binary writer & KTX2 Header/DFD Inspector** (download real `.ktx2` with mipmaps directly from GitHub Pages!).
3. Add **zero-dependency browser `.exr` drag-and-drop parser** (uncompressed scanlines, `HALF`/`FLOAT`, single-channel `"Y"` luminance + strict channel validation alert banner).
4. Add **5 live viewport modes:** `RGBA`, `Raw RGB (Voronoi)`, `Alpha`, **`Block Heatmap`** (cross-blocks in magenta, high-error blocks in crimson, ASTC dual-plane risk blocks in amber), and **`Mip Preview`** (`Mip 0 / 1 / 2 / 3` live isolated mip scrubber).
5. Add **Live Culling Bounds Overlay (`Bounds`)** showing rotated pivot crosshair, exact local culling AABB, and billboard culling radius updating live as pivot X/Y sliders move!
6. Add **Color Space (`sRGB` / `Linear`)**, **ASTC `5×5` (5.12 bpp)** alignment preset, modern `ktx create` / `astcenc` export command preview, and clean responsive layout on 390px mobile viewports.

---

## Part 3: Execution Phases

| Phase | Scope | Verification Gate |
| :--- | :--- | :--- |
| **Phase 1 (Red Tests)** | Failing tests proving all v2.1 bugs (`toktx`, Unity `sRGBTexture`, missing culling bounds, EXR channel validation, native KTX2 + validator, ASTC 5×5 & block risk) | Tests fail for exact expected reasons |
| **Phase 2 (Core v3.0)** | `AtlasModels`, `Ktx2Codec`, `Ktx2Validator`, `ExrCodec`, `SpriteBoundsCalculator`, `LinearPmaMipmapGenerator`, `AtlasQualityProfiler`, `AtlasPipeline` | All unit tests green, 0 warnings, 0 NuGet deps |
| **Phase 3 (CLI & Exporters)** | Modern `ktx create`/`astcenc`, `Json`/`Unity`/`Stride` v3 updates, CLI `.exr` + `--color-space` + `--ktx2` + `--ktx2-zlib` + `validate-ktx2`, `BenchmarkRunner` 3-suite refresh (`4×4`, `5×5`, `6×6`) | `dotnet test -c Release` 100% green + CLI E2E smoke test |
| **Phase 4 (Studio v3.0 & Docs)** | Fix `editor.js` bugs, add browser KTX2 + EXR + Heatmap + Mip Preview + Bounds + ColorSpace + ASTC 5×5, update `docs/index.html`, `docs/app.js`, `README.md` | Browser subagent visual + interactive check (desktop + mobile) + fresh screenshots |
| **Phase 5 (`/code-review` & Ship)** | Parallel Standards + Spec fresh subagent reviews, fix every finding, re-verify, push branch & pass `static` CI | Clean merge / green CI |

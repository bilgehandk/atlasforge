// AtlasForge Studio v3.0 — Client-Side Block-Aligned Packer, Exact O(N) Voronoi EDT,
// Native KTX 2.0 Binary Encoder, OpenEXR Reader/Validator, Block Error & Dual-Plane Heatmap,
// Isolated Mipmaps, and Pivot-Aware Culling Bounds.
(function () {
  // Mobile nav toggle
  const navToggle = document.getElementById('navToggle');
  const navLinks = document.getElementById('navLinks');
  if (navToggle && navLinks) {
    navToggle.addEventListener('click', () => {
      const open = navLinks.classList.toggle('open');
      navToggle.setAttribute('aria-expanded', String(open));
    });
  }

  const dropzone = document.getElementById('dropzone');
  const fileInput = document.getElementById('fileInput');
  const canvas = document.getElementById('editorCanvas');
  if (!canvas) return;
  const ctx = canvas.getContext('2d');

  // Monotonic never-reused sprite ID counter (prevents stale selection/cache aliasing across edits)
  let nextSpriteId = 1;
  let inputSprites = []; // { id, name, width, height, data: Uint8ClampedArray, pivotX, pivotY, isGreyscale }
  let lastBuild = null;
  let selectedSpriteId = null;
  let viewMode = 'rgba';

  const els = {
    atlasName: document.getElementById('edAtlasName'),
    colorSpace: document.getElementById('edColorSpace'),
    channelMode: document.getElementById('edChannelMode'),
    maxSize: document.getElementById('edMaxSize'),
    blockSize: document.getElementById('edBlockSize'),
    padding: document.getElementById('edPadding'),
    padVal: document.getElementById('edPadVal'),
    trim: document.getElementById('edTrim'),
    dedupe: document.getElementById('edDedupe'),
    voronoi: document.getElementById('edVoronoi'),
    hulls: document.getElementById('edHulls'),
    rotate: document.getElementById('edRotate'),
    ovGrid: document.getElementById('ovGrid'),
    ovSlots: document.getElementById('ovSlots'),
    ovHulls: document.getElementById('ovHulls'),
    ovBounds: document.getElementById('ovBounds'),
    mipLevel: document.getElementById('edMipLevel'),
    zoom: document.getElementById('edZoom'),
    spriteList: document.getElementById('spriteList'),
    count: document.getElementById('edCount'),
    dedup: document.getElementById('edDedup'),
    warn: document.getElementById('edWarn'),
    error: document.getElementById('edError'),
    heatmapLegend: document.getElementById('heatmapLegend'),
    inspBox: document.getElementById('inspectorBox'),
    inspName: document.getElementById('inspName'),
    inspMeta: document.getElementById('inspMeta'),
    inspBoundsBox: document.getElementById('inspBoundsBox'),
    inspPivotX: document.getElementById('inspPivotX'),
    inspPivotY: document.getElementById('inspPivotY'),
    inspPivotXVal: document.getElementById('inspPivotXVal'),
    inspPivotYVal: document.getElementById('inspPivotYVal'),
    ktxFmt: document.getElementById('ktxFmt'),
    ktxTransfer: document.getElementById('ktxTransfer'),
    ktxSwizzle: document.getElementById('ktxSwizzle'),
    ktxBytes: document.getElementById('ktxBytes'),
    ktxCliPreview: document.getElementById('ktxCliPreview')
  };

  const alignUp = (v, a) => (a <= 1 ? v : (v % a === 0 ? v : v + (a - (v % a))));

  // sRGB <-> Linear transfer LUTs
  const SRGB_TO_LIN = new Float32Array(256);
  for (let i = 0; i < 256; i++) {
    const c = i / 255;
    SRGB_TO_LIN[i] = c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
  }
  function linToSrgbByte(v) {
    if (!Number.isFinite(v) || v <= 0) return 0;
    if (v >= 1) return 255;
    const s = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.pow(v, 1 / 2.4) - 0.055;
    return Math.max(0, Math.min(255, Math.round(s * 255)));
  }

  // Single-source-of-truth pivot & culling bounds math (matching SpriteBoundsCalculator.cs)
  function computePreservedPivot(s) {
    return {
      x: s.pivotX * s.origW - s.trimX,
      y: s.pivotY * s.origH - s.trimY
    };
  }

  function computeAtlasPivot(s, rotated) {
    const p = computePreservedPivot(s);
    return rotated ? { x: s.trimH - p.y, y: p.x } : p;
  }

  function computeCullingBounds(s) {
    const w = s.trimW, h = s.trimH;
    if (w <= 0 || h <= 0) {
      return { offsetX: 0, offsetY: 0, minX: 0, minY: 0, maxX: 0, maxY: 0, billboardRadius: 0 };
    }
    const p = computePreservedPivot(s);
    const halfW = w * 0.5, halfH = h * 0.5;
    const offsetX = halfW - p.x;
    const offsetY = p.y - halfH; // Y-up engine convention
    const extX = Math.abs(offsetX) + halfW;
    const extY = Math.abs(offsetY) + halfH;
    return {
      offsetX,
      offsetY,
      minX: offsetX - halfW,
      minY: offsetY - halfH,
      maxX: offsetX + halfW,
      maxY: offsetY + halfH,
      billboardRadius: Math.hypot(extX, extY)
    };
  }

  // IEEE-754 half-float (16-bit) decoder for client-side OpenEXR reading
  function halfToFloat(h) {
    const s = (h & 0x8000) >> 15;
    const e = (h & 0x7c00) >> 10;
    const f = h & 0x03ff;
    if (e === 0) return (s ? -1 : 1) * Math.pow(2, -14) * (f / 1024);
    if (e === 31) return f ? NaN : ((s ? -1 : 1) * Infinity);
    return (s ? -1 : 1) * Math.pow(2, e - 15) * (1 + f / 1024);
  }

  // Zero-dependency OpenEXR v2 scanline decoder (uncompressed HALF/FLOAT) with strict channel validation
  function decodeExr(arrayBuffer, decodeLinear) {
    const bytes = new Uint8Array(arrayBuffer);
    const dv = new DataView(arrayBuffer);
    if (bytes.length < 16 || dv.getUint32(0, true) !== 0x01312f76) {
      throw new Error('Invalid OpenEXR magic header.');
    }
    const verFlags = dv.getUint32(4, true);
    if ((verFlags & 0xff) !== 2) throw new Error('Only OpenEXR v2 is supported.');
    if (verFlags & 0x200) throw new Error('Tiled OpenEXR: use the AtlasForge .NET CLI for tiled/ZIP EXR packing.');
    if (verFlags & 0x1800) throw new Error('Deep / multi-part OpenEXR images are not supported.');

    let pos = 8;
    const readCStr = () => {
      const start = pos;
      while (pos < bytes.length && bytes[pos] !== 0) pos++;
      const s = new TextDecoder('ascii').decode(bytes.subarray(start, pos));
      pos++;
      return s;
    };

    let channels = null;
    let compression = 0;
    let dataWin = null;
    while (pos < bytes.length) {
      if (bytes[pos] === 0) { pos++; break; }
      const name = readCStr();
      const type = readCStr();
      const size = dv.getInt32(pos, true); pos += 4;
      const start = pos;
      if (name === 'channels' && type === 'chlist') {
        channels = [];
        let cp = start;
        while (cp < start + size && bytes[cp] !== 0) {
          const cs = cp;
          while (cp < start + size && bytes[cp] !== 0) cp++;
          const chName = new TextDecoder('ascii').decode(bytes.subarray(cs, cp));
          cp++;
          const pixelType = dv.getInt32(cp, true);
          const xSamp = dv.getInt32(cp + 8, true);
          const ySamp = dv.getInt32(cp + 12, true);
          cp += 16;
          channels.push({ name: chName, pixelType, xSamp, ySamp });
        }
      } else if (name === 'compression' && size >= 1) {
        compression = bytes[start];
      } else if (name === 'dataWindow' && size >= 16) {
        dataWin = {
          xMin: dv.getInt32(start, true), yMin: dv.getInt32(start + 4, true),
          xMax: dv.getInt32(start + 8, true), yMax: dv.getInt32(start + 12, true)
        };
      }
      pos += size;
    }

    if (!channels || !dataWin) throw new Error('OpenEXR missing required channels or dataWindow attribute.');
    if (compression !== 0) {
      throw new Error(`OpenEXR compression mode ${compression} requires AtlasForge .NET CLI (browser editor supports uncompressed NONE EXR).`);
    }

    // Exact KTX-Software#1345 channel validation contract
    const names = channels.map(c => c.name);
    const hasRgb = names.some(n => n === 'R' || n === 'G' || n === 'B');
    const hasY = names.includes('Y');
    const hasChroma = names.includes('RY') || names.includes('BY');
    const hasA = names.includes('A');
    const warnings = [];
    let isGreyscale = false;

    if (hasRgb) {
      for (const n of names) {
        if (n !== 'R' && n !== 'G' && n !== 'B' && n !== 'A') warnings.push(`Ignoring extra EXR channel '${n}'.`);
      }
    } else if (hasY && hasChroma) {
      throw new Error('OpenEXR luminance/chroma (Y/RY/BY) without RGB channels is rejected.');
    } else if (hasY && hasA) {
      throw new Error('OpenEXR luminance-alpha (Y/A) without RGB channels is rejected.');
    } else if (hasY && names.length === 1) {
      isGreyscale = true;
    } else {
      throw new Error(`OpenEXR has no recognized color channels (${names.join(', ')}). Expected R/G/B[/A] or single-channel Y.`);
    }

    const width = dataWin.xMax - dataWin.xMin + 1;
    const height = dataWin.yMax - dataWin.yMin + 1;
    const sorted = [...channels].sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0));
    const lin = new Float32Array(width * height * 4);
    for (let i = 3; i < lin.length; i += 4) lin[i] = 1;

    const offsetTable = pos;
    for (let row = 0; row < height; row++) {
      const off = Number(dv.getBigUint64(offsetTable + row * 8, true));
      const chunkY = dv.getInt32(off, true) - dataWin.yMin;
      let p = off + 8;
      if (chunkY < 0 || chunkY >= height) continue;
      for (const ch of sorted) {
        const bps = ch.pixelType === 1 ? 2 : 4;
        for (let x = 0; x < width; x++) {
          let v = 0;
          if (ch.pixelType === 1) v = halfToFloat(dv.getUint16(p, true));
          else if (ch.pixelType === 2) v = dv.getFloat32(p, true);
          else v = dv.getUint32(p, true) / 0xffffffff;
          p += bps;
          if (!Number.isFinite(v)) v = 0;
          const di = (chunkY * width + x) * 4;
          if (isGreyscale) { lin[di] = v; lin[di + 1] = v; lin[di + 2] = v; lin[di + 3] = 1; }
          else if (ch.name === 'R') lin[di] = v;
          else if (ch.name === 'G') lin[di + 1] = v;
          else if (ch.name === 'B') lin[di + 2] = v;
          else if (ch.name === 'A') lin[di + 3] = v;
        }
      }
    }

    // Single-channel Y luminance is linear data destined for R8_UNORM: never sRGB-encode it.
    const linearOut = decodeLinear || isGreyscale;
    const data = new Uint8ClampedArray(width * height * 4);
    for (let i = 0; i < width * height; i++) {
      const k = i * 4;
      const toB = (v) => linearOut ? Math.max(0, Math.min(255, Math.round(v * 255))) : linToSrgbByte(v);
      data[k] = toB(lin[k]);
      data[k + 1] = toB(lin[k + 1]);
      data[k + 2] = toB(lin[k + 2]);
      data[k + 3] = Math.max(0, Math.min(255, Math.round(Math.max(0, Math.min(1, lin[k + 3])) * 255)));
    }
    return { width, height, data, isGreyscale, warnings };
  }

  // Native Client-Side KTX 2.0 Binary Encoder (mirrors Ktx2Codec.cs byte-for-byte!)
  function encodeKtx2(mipChain, { isSrgb, isSingleChannel, writer = 'AtlasForge Studio v3.0' }) {
    const magic = [0xab, 0x4b, 0x54, 0x58, 0x20, 0x32, 0x30, 0xbb, 0x0d, 0x0a, 0x1a, 0x0a];
    const base = mipChain[0];
    const levelCount = mipChain.length;
    const vkFormat = isSingleChannel ? 9 : (isSrgb ? 43 : 37); // R8_UNORM | R8G8B8A8_SRGB | R8G8B8A8_UNORM
    const bpp = isSingleChannel ? 1 : 4;

    // 1. DFD v1.3 Basic block
    const blockSize = 24 + bpp * 16;
    const dfdLen = 4 + blockSize;
    const dfd = new Uint8Array(dfdLen);
    const dfdView = new DataView(dfd.buffer);
    dfdView.setUint32(0, dfdLen, true);
    dfdView.setUint32(4, 0, true);
    dfdView.setUint32(8, 2 | (blockSize << 16), true);
    dfd[12] = 1; // RGBSDA
    dfd[13] = 1; // BT.709
    dfd[14] = (!isSingleChannel && isSrgb) ? 2 : 1; // SRGB or LINEAR
    dfd[15] = 0; // straight alpha
    dfd[20] = bpp;
    const chIds = isSingleChannel ? [0] : [0, 1, 2, 15 | (isSrgb ? 0x10 : 0)];
    for (let c = 0; c < bpp; c++) {
      const o = 28 + c * 16;
      dfdView.setUint16(o, c * 8, true);
      dfd[o + 2] = 7;
      dfd[o + 3] = chIds[c];
      dfdView.setUint32(o + 12, 255, true);
    }

    // 2. Sorted KVD
    const enc = new TextEncoder();
    const kvPairs = [['KTXorientation', 'rd\0']];
    if (isSingleChannel) kvPairs.push(['KTXswizzle', 'rrr1\0']);
    kvPairs.push(['KTXwriter', `${writer}\0`]);
    kvPairs.sort((a, b) => (a[0] < b[0] ? -1 : a[0] > b[0] ? 1 : 0));

    const kvdChunks = [];
    let kvdLen = 0;
    for (const [k, v] of kvPairs) {
      const kb = enc.encode(k), vb = enc.encode(v);
      const entryLen = kb.length + 1 + vb.length;
      const pad = (4 - (entryLen & 3)) & 3;
      const chunk = new Uint8Array(4 + entryLen + pad);
      new DataView(chunk.buffer).setUint32(0, entryLen, true);
      chunk.set(kb, 4);
      chunk[4 + kb.length] = 0;
      chunk.set(vb, 4 + kb.length + 1);
      kvdChunks.push(chunk);
      kvdLen += chunk.length;
    }

    // 3. Extract level payloads
    const payloads = mipChain.map(m => {
      if (!isSingleChannel) return new Uint8Array(m.data.buffer, m.data.byteOffset, m.data.byteLength);
      const out = new Uint8Array(m.w * m.h);
      for (let i = 0; i < out.length; i++) {
        const k = i * 4;
        const r = m.data[k], g = m.data[k + 1], b = m.data[k + 2];
        out[i] = (r === g && g === b) ? r : Math.round(0.2126 * r + 0.7152 * g + 0.0722 * b);
      }
      return out;
    });

    const dfdOffset = 80 + levelCount * 24;
    const kvdOffset = dfdOffset + dfdLen;
    let cursor = kvdOffset + kvdLen;
    const levelIndex = new Array(levelCount);
    // KTX 2.0 §3.11 smallest-to-largest mip storage order
    for (let lvl = levelCount - 1; lvl >= 0; lvl--) {
      cursor = alignUp(cursor, 4);
      levelIndex[lvl] = { offset: cursor, len: payloads[lvl].length };
      cursor += payloads[lvl].length;
    }

    const out = new Uint8Array(cursor);
    const dv = new DataView(out.buffer);
    out.set(magic, 0);
    dv.setUint32(12, vkFormat, true);
    dv.setUint32(16, 1, true); // typeSize
    dv.setUint32(20, base.w, true);
    dv.setUint32(24, base.h, true);
    dv.setUint32(28, 0, true);
    dv.setUint32(32, 0, true);
    dv.setUint32(36, 1, true); // faceCount
    dv.setUint32(40, levelCount, true);
    dv.setUint32(44, 0, true); // NONE supercompression
    dv.setUint32(48, dfdOffset, true);
    dv.setUint32(52, dfdLen, true);
    dv.setUint32(56, kvdOffset, true);
    dv.setUint32(60, kvdLen, true);
    dv.setBigUint64(64, 0n, true);
    dv.setBigUint64(72, 0n, true);

    for (let lvl = 0; lvl < levelCount; lvl++) {
      const o = 80 + lvl * 24;
      dv.setBigUint64(o, BigInt(levelIndex[lvl].offset), true);
      dv.setBigUint64(o + 8, BigInt(levelIndex[lvl].len), true);
      dv.setBigUint64(o + 16, BigInt(levelIndex[lvl].len), true);
    }

    out.set(dfd, dfdOffset);
    let kp = kvdOffset;
    for (const chunk of kvdChunks) { out.set(chunk, kp); kp += chunk.length; }
    for (let lvl = levelCount - 1; lvl >= 0; lvl--) out.set(payloads[lvl], levelIndex[lvl].offset);
    return out;
  }

  // Fast FNV-1a dual hash for deduplication
  function hashPixels(w, h, data) {
    let h1 = 0x811c9dc5 ^ w;
    let h2 = 0x01000193 ^ h;
    for (let i = 0; i < data.length; i++) {
      h1 = Math.imul(h1 ^ data[i], 0x01000193);
      h2 = Math.imul(h2 ^ data[i], 0x27d4eb2d);
    }
    return `${w}x${h}_${(h1 >>> 0).toString(16)}_${(h2 >>> 0).toString(16)}`;
  }

  function trimSprite(sp, enableTrim) {
    if (!enableTrim) {
      return {
        ...sp,
        trimX: 0, trimY: 0, trimW: sp.width, trimH: sp.height,
        trimmedData: new Uint8ClampedArray(sp.data),
        origW: sp.width, origH: sp.height
      };
    }
    let minX = sp.width, minY = sp.height, maxX = -1, maxY = -1;
    for (let y = 0; y < sp.height; y++) {
      for (let x = 0; x < sp.width; x++) {
        if (sp.data[(y * sp.width + x) * 4 + 3] >= 1) {
          if (x < minX) minX = x;
          if (x > maxX) maxX = x;
          if (y < minY) minY = y;
          if (y > maxY) maxY = y;
        }
      }
    }
    if (maxX < minX) { minX = 0; minY = 0; maxX = 0; maxY = 0; }
    const tw = maxX - minX + 1;
    const th = maxY - minY + 1;
    const out = new Uint8ClampedArray(tw * th * 4);
    for (let y = 0; y < th; y++) {
      const srcOff = ((minY + y) * sp.width + minX) * 4;
      out.set(sp.data.subarray(srcOff, srcOff + tw * 4), y * tw * 4);
    }
    return { ...sp, trimX: minX, trimY: minY, trimW: tw, trimH: th, trimmedData: out, origW: sp.width, origH: sp.height };
  }

  // Exact O(N) Felzenszwalb-Huttenlocher 1D parabolic lower-envelope DT
  function dt1d(f, n, v, z, dOut, argMin) {
    const INF = 1e18;
    let k = 0;
    v[0] = 0; z[0] = -Infinity; z[1] = Infinity;
    for (let q = 1; q < n; q++) {
      const fq = f[q];
      if (fq >= INF * 0.5) continue;
      while (true) {
        const vk = v[k], fvk = f[vk];
        if (fvk >= INF * 0.5) { v[k] = q; break; }
        const s = ((fq + q * q) - (fvk + vk * vk)) / (2 * (q - vk));
        if (s <= z[k]) {
          k--;
          if (k < 0) { k = 0; v[0] = q; z[0] = -Infinity; z[1] = Infinity; break; }
        } else {
          k++; v[k] = q; z[k] = s; z[k + 1] = Infinity; break;
        }
      }
    }
    k = 0;
    for (let q = 0; q < n; q++) {
      while (z[k + 1] < q) k++;
      const bestP = v[k];
      const diff = q - bestP;
      dOut[q] = diff * diff + f[bestP];
      argMin[q] = bestP;
    }
  }

  function exactVoronoiDilate(w, h, data) {
    const INF = 1e18;
    const count = w * h;
    let hasSeed = false, hasTrans = false;
    for (let i = 0; i < count; i++) {
      if (data[i * 4 + 3] > 0) hasSeed = true; else hasTrans = true;
    }
    if (!hasSeed || !hasTrans) return data;

    const maxDim = Math.max(w, h);
    const colDist = new Float64Array(count);
    const colSeedY = new Int32Array(count);
    const fBuf = new Float64Array(maxDim), vBuf = new Int32Array(maxDim);
    const zBuf = new Float64Array(maxDim + 1), dOut = new Float64Array(maxDim), argMin = new Int32Array(maxDim);

    for (let x = 0; x < w; x++) {
      for (let y = 0; y < h; y++) fBuf[y] = data[(y * w + x) * 4 + 3] > 0 ? 0 : INF;
      dt1d(fBuf, h, vBuf, zBuf, dOut, argMin);
      for (let y = 0; y < h; y++) { colDist[y * w + x] = dOut[y]; colSeedY[y * w + x] = argMin[y]; }
    }

    const out = new Uint8ClampedArray(data);
    for (let y = 0; y < h; y++) {
      const row = y * w;
      for (let x = 0; x < w; x++) fBuf[x] = colDist[row + x];
      dt1d(fBuf, w, vBuf, zBuf, dOut, argMin);
      for (let x = 0; x < w; x++) {
        const dp = (row + x) * 4;
        if (out[dp + 3] > 0) continue;
        const sx = argMin[x];
        if (sx < 0 || sx >= w || dOut[x] >= INF * 0.5) continue;
        const sy = colSeedY[y * w + sx];
        const sp = (sy * w + sx) * 4;
        out[dp] = data[sp]; out[dp + 1] = data[sp + 1]; out[dp + 2] = data[sp + 2];
      }
    }
    return out;
  }

  // Alpha-weighted downsample (respecting sRGB vs Linear color space)
  function downsampleHalf(srcW, srcH, src, useSrgb) {
    const dstW = Math.max(1, srcW >> 1);
    const dstH = Math.max(1, srcH >> 1);
    const out = new Uint8ClampedArray(dstW * dstH * 4);
    for (let dy = 0; dy < dstH; dy++) {
      const sy0 = Math.min(srcH - 1, dy * 2);
      const sy1 = Math.min(srcH - 1, sy0 + 1);
      for (let dx = 0; dx < dstW; dx++) {
        const sx0 = Math.min(srcW - 1, dx * 2);
        const sx1 = Math.min(srcW - 1, sx0 + 1);
        let rAcc = 0, gAcc = 0, bAcc = 0, aAcc = 0;
        const coords = [[sx0, sy0], [sx1, sy0], [sx0, sy1], [sx1, sy1]];
        for (const [sx, sy] of coords) {
          const i = (sy * srcW + sx) * 4;
          const a = src[i + 3] / 255;
          const r = useSrgb ? SRGB_TO_LIN[src[i]] : src[i] / 255;
          const g = useSrgb ? SRGB_TO_LIN[src[i + 1]] : src[i + 1] / 255;
          const b = useSrgb ? SRGB_TO_LIN[src[i + 2]] : src[i + 2] / 255;
          rAcc += r * a; gAcc += g * a; bAcc += b * a; aAcc += a;
        }
        const di = (dy * dstW + dx) * 4;
        const avgA = aAcc * 0.25;
        if (aAcc > 1e-5) {
          const inv = 1 / aAcc;
          out[di] = useSrgb ? linToSrgbByte(rAcc * inv) : Math.round(rAcc * inv * 255);
          out[di + 1] = useSrgb ? linToSrgbByte(gAcc * inv) : Math.round(gAcc * inv * 255);
          out[di + 2] = useSrgb ? linToSrgbByte(bAcc * inv) : Math.round(bAcc * inv * 255);
        }
        out[di + 3] = Math.round(avgA * 255);
      }
    }
    return { w: dstW, h: dstH, data: out };
  }

  function buildIsolatedMipChain(width, height, baseRgba, packed, useSrgb, useVoronoi) {
    const maxLevels = Math.min(4, Math.floor(Math.log2(Math.max(width, height))) + 1);
    const chain = [{ w: width, h: height, data: baseRgba }];
    if (maxLevels <= 1) return chain;

    const slotMips = packed.map(p => {
      const m0 = new Uint8ClampedArray(p.slot.w * p.slot.h * 4);
      for (let y = 0; y < p.slot.h; y++) {
        const srcOff = ((p.slot.y + y) * width + p.slot.x) * 4;
        m0.set(baseRgba.subarray(srcOff, srcOff + p.slot.w * 4), y * p.slot.w * 4);
      }
      const list = [{ w: p.slot.w, h: p.slot.h, data: m0 }];
      for (let lvl = 1; lvl < maxLevels; lvl++) {
        const prev = list[lvl - 1];
        let down = downsampleHalf(prev.w, prev.h, prev.data, useSrgb);
        if (useVoronoi) down = { ...down, data: exactVoronoiDilate(down.w, down.h, down.data) };
        list.push(down);
      }
      return list;
    });

    for (let lvl = 1; lvl < maxLevels; lvl++) {
      const mw = Math.max(1, width >> lvl);
      const mh = Math.max(1, height >> lvl);
      const mipData = new Uint8ClampedArray(mw * mh * 4);
      for (let i = 0; i < packed.length; i++) {
        const p = packed[i];
        const sm = slotMips[i][lvl];
        const dx = p.slot.x >> lvl, dy = p.slot.y >> lvl;
        for (let y = 0; y < sm.h && dy + y < mh; y++) {
          const copyW = Math.min(sm.w, mw - dx);
          if (copyW <= 0) continue;
          const sOff = y * sm.w * 4;
          const dOff = ((dy + y) * mw + dx) * 4;
          mipData.set(sm.data.subarray(sOff, sOff + copyW * 4), dOff);
        }
      }
      chain.push({ w: mw, h: mh, data: mipData });
    }
    return chain;
  }

  // Per-block error, cross-block & ASTC dual-plane risk analyzer (for Heatmap + KPIs)
  function analyzeBlocks(width, height, rgba, packed, checkBlock) {
    const bxCount = Math.ceil(width / checkBlock);
    const byCount = Math.ceil(height / checkBlock);
    const totalBlocks = bxCount * byCount;
    const ownerMap = new Int32Array(width * height).fill(-1);
    packed.forEach((p, idx) => {
      for (let y = p.rect.y; y < p.rect.y + p.rect.h && y < height; y++) {
        const row = y * width;
        for (let x = p.rect.x; x < p.rect.x + p.rect.w && x < width; x++) ownerMap[row + x] = idx;
      }
    });

    const blockStatus = new Uint8Array(totalBlocks); // 0=empty, 1=clean, 2=dpRisk, 3=highErr, 4=crossBleed
    let crossBlocks = 0, dpRiskBlocks = 0, highErrBlocks = 0, worstPsnr = 99;

    for (let by = 0; by < byCount; by++) {
      const y0 = by * checkBlock, y1 = Math.min(height, y0 + checkBlock);
      for (let bx = 0; bx < bxCount; bx++) {
        const x0 = bx * checkBlock, x1 = Math.min(width, x0 + checkBlock);
        let firstOwner = -1, isCross = false, visible = 0, total = 0;
        let minR = 255, minG = 255, minB = 255, minA = 255;
        let maxR = 0, maxG = 0, maxB = 0, maxA = 0;
        let sumL = 0, sumA = 0, sumR = 0, sumG = 0, sumB = 0;

        for (let y = y0; y < y1; y++) {
          const row = y * width;
          for (let x = x0; x < x1; x++) {
            const own = ownerMap[row + x];
            if (own >= 0) {
              if (firstOwner < 0) firstOwner = own;
              else if (firstOwner !== own) isCross = true;
            }
            const i = (row + x) * 4;
            const r = rgba[i], g = rgba[i + 1], b = rgba[i + 2], a = rgba[i + 3];
            if (r < minR) minR = r; if (r > maxR) maxR = r;
            if (g < minG) minG = g; if (g > maxG) maxG = g;
            if (b < minB) minB = b; if (b > maxB) maxB = b;
            if (a < minA) minA = a; if (a > maxA) maxA = a;
            sumL += 0.299 * r + 0.587 * g + 0.114 * b;
            sumA += a; sumR += r; sumG += g; sumB += b;
            total++;
            if (own >= 0 && a > 0) visible++;
          }
        }
        if (visible === 0) continue;

        const spanR = maxR - minR, spanG = maxG - minG, spanB = maxB - minB, spanA = maxA - minA;
        const lenSq = spanR * spanR + spanG * spanG + spanB * spanB;
        let sqErr = 0;
        const meanL = sumL / total, meanA = sumA / total, meanR = sumR / total, meanG = sumG / total, meanB = sumB / total;
        let varL = 0, varA = 0, covLA = 0, varRgb = 0;

        for (let y = y0; y < y1; y++) {
          const row = y * width;
          for (let x = x0; x < x1; x++) {
            const i = (row + x) * 4;
            const r = rgba[i], g = rgba[i + 1], b = rgba[i + 2], a = rgba[i + 3];
            const dl = (0.299 * r + 0.587 * g + 0.114 * b) - meanL;
            const da = a - meanA;
            varL += dl * dl; varA += da * da; covLA += dl * da;
            varRgb += ((r - meanR) ** 2 + (g - meanG) ** 2 + (b - meanB) ** 2) / 3;

            if (ownerMap[row + x] >= 0 && a > 0) {
              let qr = minR, qg = minG, qb = minB;
              if (lenSq >= 1e-4) {
                let t = ((r - minR) * spanR + (g - minG) * spanG + (b - minB) * spanB) / lenSq;
                t = Math.round(Math.max(0, Math.min(1, t)) * 7) / 7;
                qr = Math.round(minR + t * spanR);
                qg = Math.round(minG + t * spanG);
                qb = Math.round(minB + t * spanB);
              }
              const qa = spanA < 1e-4 ? minA : Math.round(minA + (Math.round(((a - minA) / spanA) * 7) / 7) * spanA);
              sqErr += ((r - qr) ** 2 + (g - qg) ** 2 + (b - qb) ** 2 + (a - qa) ** 2) * 0.25;
            }
          }
        }

        const mse = sqErr / visible;
        const psnr = mse <= 1e-9 ? 99 : 10 * Math.log10((255 * 255) / mse);
        if (psnr < worstPsnr) worstPsnr = psnr;

        const stdA = Math.sqrt(varA / total), stdRgb = Math.sqrt(varRgb / total);
        let isDpRisk = false;
        if (stdA >= 24 && stdRgb >= 24) {
          const denom = Math.sqrt(varL * varA);
          const absCorr = denom > 1e-6 ? Math.abs(covLA / denom) : 0;
          if (absCorr < 0.65) isDpRisk = true;
        }

        const bIdx = by * bxCount + bx;
        if (isCross) { crossBlocks++; blockStatus[bIdx] = 4; }
        else if (psnr < 28) { highErrBlocks++; blockStatus[bIdx] = 3; }
        else if (isDpRisk) { dpRiskBlocks++; blockStatus[bIdx] = 2; }
        else { blockStatus[bIdx] = 1; }
      }
    }

    return { bxCount, byCount, checkBlock, blockStatus, crossBlocks, dpRiskBlocks, highErrBlocks, worstPsnr };
  }

  // Andrew's Monotone Chain convex hull on opaque pixels
  function computeConvexHull(w, h, data) {
    const pts = [];
    for (let y = 0; y < h; y++) {
      let minX = -1, maxX = -1;
      for (let x = 0; x < w; x++) {
        if (data[(y * w + x) * 4 + 3] >= 1) {
          if (minX < 0) minX = x;
          maxX = x;
        }
      }
      if (minX >= 0) pts.push([minX, y], [minX, y + 1], [maxX + 1, y], [maxX + 1, y + 1]);
    }
    if (pts.length < 3) return { verts: [[0, 0], [w, 0], [w, h], [0, h]], ovrSaved: 0 };
    pts.sort((a, b) => a[0] - b[0] || a[1] - b[1]);
    const cross = (o, a, b) => (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
    const lower = [];
    for (const p of pts) {
      while (lower.length >= 2 && cross(lower[lower.length - 2], lower[lower.length - 1], p) <= 0) lower.pop();
      lower.push(p);
    }
    const upper = [];
    for (let i = pts.length - 1; i >= 0; i--) {
      const p = pts[i];
      while (upper.length >= 2 && cross(upper[upper.length - 2], upper[upper.length - 1], p) <= 0) upper.pop();
      upper.push(p);
    }
    lower.pop(); upper.pop();
    const hull = lower.concat(upper);
    let area = 0;
    for (let i = 0; i < hull.length; i++) {
      const a = hull[i], b = hull[(i + 1) % hull.length];
      area += a[0] * b[1] - b[0] * a[1];
    }
    area = Math.abs(area) * 0.5;
    const quad = w * h;
    return { verts: hull, ovrSaved: quad > 0 ? Math.max(0, (1 - area / quad) * 100) : 0 };
  }

  function rotate90CW(w, h, data) {
    const out = new Uint8ClampedArray(w * h * 4);
    for (let y = 0; y < h; y++) {
      const dx = h - 1 - y;
      for (let x = 0; x < w; x++) {
        const s = (y * w + x) * 4;
        const d = (x * h + dx) * 4;
        out[d] = data[s]; out[d + 1] = data[s + 1]; out[d + 2] = data[s + 2]; out[d + 3] = data[s + 3];
      }
    }
    return out;
  }

  function packMaxRects(items, pageW, pageH, align, pad, allowRot) {
    let free = [{ x: 0, y: 0, w: pageW, h: pageH }];
    const placed = [];
    let unplaced = 0;

    for (const item of items) {
      const sw = alignUp(item.trimW + pad * 2, align);
      const sh = alignUp(item.trimH + pad * 2, align);
      const rsw = alignUp(item.trimH + pad * 2, align);
      const rsh = alignUp(item.trimW + pad * 2, align);

      let best = null, bestS = Infinity, bestL = Infinity, rotated = false;
      for (const f of free) {
        if (f.w >= sw && f.h >= sh) {
          const s = Math.min(f.w - sw, f.h - sh), l = Math.max(f.w - sw, f.h - sh);
          if (s < bestS || (s === bestS && l < bestL)) { bestS = s; bestL = l; best = { x: f.x, y: f.y, w: sw, h: sh }; rotated = false; }
        }
        if (allowRot && (rsw !== sw || rsh !== sh) && f.w >= rsw && f.h >= rsh) {
          const s = Math.min(f.w - rsw, f.h - rsh), l = Math.max(f.w - rsw, f.h - rsh);
          if (s < bestS || (s === bestS && l < bestL)) { bestS = s; bestL = l; best = { x: f.x, y: f.y, w: rsw, h: rsh }; rotated = true; }
        }
      }

      if (!best) { unplaced++; continue; }
      const imgW = rotated ? item.trimH : item.trimW;
      const imgH = rotated ? item.trimW : item.trimH;
      placed.push({ item, slot: best, rect: { x: best.x + pad, y: best.y + pad, w: imgW, h: imgH }, rotated });

      const nextFree = [];
      for (const f of free) {
        if (best.x >= f.x + f.w || best.x + best.w <= f.x || best.y >= f.y + f.h || best.y + best.h <= f.y) {
          nextFree.push(f); continue;
        }
        if (best.y > f.y && best.y < f.y + f.h) nextFree.push({ x: f.x, y: f.y, w: f.w, h: best.y - f.y });
        if (best.y + best.h < f.y + f.h) nextFree.push({ x: f.x, y: best.y + best.h, w: f.w, h: f.y + f.h - (best.y + best.h) });
        if (best.x > f.x && best.x < f.x + f.w) nextFree.push({ x: f.x, y: f.y, w: best.x - f.x, h: f.h });
        if (best.x + best.w < f.x + f.w) nextFree.push({ x: best.x + best.w, y: f.y, w: f.x + f.w - (best.x + best.w), h: f.h });
      }
      free = nextFree.filter((a, i) =>
        !nextFree.some((b, j) => i !== j && a.x >= b.x && a.y >= b.y && a.x + a.w <= b.x + b.w && a.y + a.h <= b.y + b.h)
      );
    }
    return { placed, unplaced };
  }

  function showError(msg) {
    if (!els.error) return;
    if (msg) { els.error.textContent = msg; els.error.style.display = 'block'; }
    else { els.error.style.display = 'none'; }
  }

  function rebuildAtlas() {
    const maxSize = parseInt(els.maxSize.value, 10);
    const blockSize = parseInt(els.blockSize.value, 10);
    const pad = parseInt(els.padding.value, 10);
    const colorSpace = els.colorSpace.value;
    const reqChannels = els.channelMode.value;
    els.padVal.textContent = `${pad} px`;

    if (inputSprites.length === 0) {
      lastBuild = null;
      els.count.textContent = '0';
      els.dedup.textContent = '0';
      els.spriteList.innerHTML = '<div style="font-size:0.82rem;color:var(--muted);">No sprites loaded yet. Drop PNG/WebP/EXR files or click a sample pack.</div>';
      els.inspBox.style.display = 'none';
      els.warn.style.display = 'none';
      document.getElementById('edDim').textContent = '—';
      document.getElementById('edCross').textContent = '0';
      document.getElementById('edWorstPsnr').textContent = '—';
      document.getElementById('edDpRisk').textContent = '0';
      document.getElementById('edUtil').textContent = '—';
      ctx.clearRect(0, 0, canvas.width, canvas.height);
      return;
    }

    const isSingleChannel = reqChannels === 'r8' || (reqChannels === 'auto' && inputSprites.every(s => s.isGreyscale));
    const isSrgb = !isSingleChannel && colorSpace === 'srgb';

    // 1. Trim
    const trimmed = inputSprites.map(s => trimSprite(s, els.trim.checked));

    // 2. Deduplicate
    let unique = [];
    let deduped = 0;
    if (els.dedupe.checked) {
      const byHash = new Map();
      for (const t of trimmed) {
        const h = hashPixels(t.trimW, t.trimH, t.trimmedData);
        if (byHash.has(h)) {
          byHash.get(h).aliases.push(t);
          deduped++;
        } else {
          const entry = { ...t, aliases: [] };
          byHash.set(h, entry);
          unique.push(entry);
        }
      }
    } else {
      unique = trimmed.map(t => ({ ...t, aliases: [] }));
    }

    unique.sort((a, b) => Math.max(b.trimW, b.trimH) - Math.max(a.trimW, a.trimH));

    // 3. Find smallest valid aligned page <= maxSize
    const gcd = (a, b) => (b === 0 ? a : gcd(b, a % b));
    const align = blockSize <= 1 ? 1 : (blockSize / gcd(blockSize, 8)) * 8; // mip-3 + block-aligned
    const maxAllowed = Math.floor(maxSize / align) * align;
    let chosenW = maxAllowed, chosenH = maxAllowed, packRes = null;

    const candidates = [];
    if ((align & (align - 1)) === 0) {
      for (let w = Math.max(128, align); w <= maxAllowed; w <<= 1)
        for (let h = Math.max(128, align); h <= maxAllowed; h <<= 1)
          candidates.push([w, h]);
    } else {
      const step = Math.max(align, Math.ceil(64 / align) * align);
      for (let s = step * 2; s <= maxAllowed; s += step) candidates.push([s, s]);
      candidates.push([maxAllowed, maxAllowed]);
    }
    candidates.sort((a, b) =>
      (a[0] * a[1]) - (b[0] * b[1]) ||
      Math.abs(a[0] - a[1]) - Math.abs(b[0] - b[1]) ||
      (b[0] - a[0])
    );

    for (const [cw, ch] of candidates) {
      const res = packMaxRects(unique, cw, ch, align, pad, els.rotate.checked);
      if (res.unplaced === 0) { chosenW = cw; chosenH = ch; packRes = res; break; }
    }
    if (!packRes) packRes = packMaxRects(unique, maxAllowed, maxAllowed, align, pad, els.rotate.checked);

    // 4. Composite + Voronoi Dilation + Convex Hulls + Bounds
    const rgba = new Uint8ClampedArray(chosenW * chosenH * 4);
    const enriched = [];
    let spritePixels = 0, ovrSum = 0;

    for (const p of packRes.placed) {
      const srcData = p.rotated ? rotate90CW(p.item.trimW, p.item.trimH, p.item.trimmedData) : p.item.trimmedData;
      const w = p.rect.w, h = p.rect.h;
      const hull = els.hulls.checked ? computeConvexHull(w, h, srcData) : null;
      if (hull) ovrSum += hull.ovrSaved;
      spritePixels += w * h;

      let slotBuf = new Uint8ClampedArray(p.slot.w * p.slot.h * 4);
      const lx = p.rect.x - p.slot.x, ly = p.rect.y - p.slot.y;
      for (let y = 0; y < h; y++) {
        slotBuf.set(srcData.subarray(y * w * 4, (y + 1) * w * 4), ((ly + y) * p.slot.w + lx) * 4);
      }
      if (els.voronoi.checked) slotBuf = exactVoronoiDilate(p.slot.w, p.slot.h, slotBuf);

      for (let y = 0; y < p.slot.h; y++) {
        const dstOff = ((p.slot.y + y) * chosenW + p.slot.x) * 4;
        rgba.set(slotBuf.subarray(y * p.slot.w * 4, (y + 1) * p.slot.w * 4), dstOff);
      }

      enriched.push({
        ...p,
        hull,
        atlasPivot: computeAtlasPivot(p.item, p.rotated),
        cullingBounds: computeCullingBounds(p.item)
      });
    }

    const checkBlock = Math.max(4, blockSize);
    const blockDiag = analyzeBlocks(chosenW, chosenH, rgba, enriched, checkBlock);
    const mipChain = buildIsolatedMipChain(chosenW, chosenH, rgba, enriched, isSrgb, els.voronoi.checked);
    const ktx2Bytes = encodeKtx2(mipChain, { isSrgb, isSingleChannel });

    lastBuild = {
      width: chosenW, height: chosenH, rgba, mipChain, packed: enriched,
      unplaced: packRes.unplaced, deduped, blockSize, checkBlock, blockDiag,
      isSrgb, isSingleChannel, ktx2Bytes
    };

    // Update KPIs
    document.getElementById('edDim').textContent = `${chosenW}×${chosenH}`;
    const crossEl = document.getElementById('edCross');
    crossEl.textContent = String(blockDiag.crossBlocks);
    crossEl.style.color = blockDiag.crossBlocks === 0 ? '#34d399' : '#f87171';
    const worstEl = document.getElementById('edWorstPsnr');
    worstEl.textContent = `${blockDiag.worstPsnr.toFixed(1)} dB`;
    worstEl.style.color = blockDiag.worstPsnr >= 27 ? '#34d399' : '#fbbf24';
    const dpEl = document.getElementById('edDpRisk');
    dpEl.textContent = String(blockDiag.dpRiskBlocks);
    dpEl.style.color = blockDiag.dpRiskBlocks <= 5 ? '#34d399' : '#fbbf24';

    const utilPct = ((spritePixels / (chosenW * chosenH)) * 100).toFixed(1);
    const ovrPct = enriched.length > 0 && els.hulls.checked ? (ovrSum / enriched.length).toFixed(1) : '0.0';
    document.getElementById('edUtil').textContent = `${utilPct}% / ${ovrPct}%`;
    els.dedup.textContent = String(deduped);

    // Update KTX2 & CLI inspector
    const stem = `${els.atlasName.value || 'atlas'}_0`;
    const astcDim = `${checkBlock}x${checkBlock}`;
    els.ktxFmt.textContent = isSingleChannel ? 'R8_UNORM' : (isSrgb ? 'R8G8B8A8_SRGB' : 'R8G8B8A8_UNORM');
    els.ktxTransfer.textContent = isSingleChannel ? 'LINEAR (1-ch)' : (isSrgb ? 'SRGB (A: LINEAR)' : 'LINEAR (4-ch)');
    els.ktxSwizzle.textContent = isSingleChannel ? 'rrr1 / rd' : 'none / rd';
    els.ktxBytes.textContent = `${(ktx2Bytes.length / 1024).toFixed(1)} KB (${mipChain.length} mips)`;

    const ktxCmd = isSingleChannel
      ? `ktx create --format R8_UNORM --assign-tf linear --swizzle rrr1 --encode uastc --zstd 18 ${stem}.png ${stem}.ktx2`
      : isSrgb
        ? `ktx create --format R8G8B8A8_SRGB --encode uastc --zstd 18 ${stem}.png ${stem}.ktx2`
        : `ktx create --format R8G8B8A8_UNORM --assign-tf linear --encode uastc --zstd 18 ${stem}.png ${stem}.ktx2`;
    const astcCmd = `astcenc ${isSrgb ? '-cs' : '-cl'} ${stem}.png ${stem}.astc ${astcDim} -thorough`;
    els.ktxCliPreview.textContent = `# Hardware transcode (KTX-Software v4+ & ARM astcenc)\n${ktxCmd}\n${astcCmd}`;

    if (packRes.unplaced > 0) {
      els.warn.textContent = `Warning: ${packRes.unplaced} sprite(s) did not fit inside ${chosenW}×${chosenH}. Increase Max Page Size or enable Trimming/Deduplication.`;
      els.warn.style.display = 'block';
    } else {
      els.warn.style.display = 'none';
    }

    renderSpriteList();
    renderCanvas();
    updateInspector();
  }

  function renderCanvas() {
    if (!lastBuild) return;
    const { width, height, rgba, mipChain, packed, blockSize, blockDiag } = lastBuild;
    const zoom = parseFloat(els.zoom.value);

    const isMipView = viewMode === 'mip';
    const isHeatView = viewMode === 'heatmap';
    els.mipLevel.style.display = isMipView ? 'inline-block' : 'none';
    els.heatmapLegend.style.display = isHeatView ? 'flex' : 'none';

    const mipIdx = isMipView ? Math.min(parseInt(els.mipLevel.value, 10), mipChain.length - 1) : 0;
    const srcImg = isMipView ? mipChain[mipIdx] : { w: width, h: height, data: rgba };
    const displayW = Math.round(width * zoom);
    const displayH = Math.round(height * zoom);
    canvas.width = displayW;
    canvas.height = displayH;
    canvas.style.width = `${displayW}px`;
    canvas.style.height = `${displayH}px`;

    const off = document.createElement('canvas');
    off.width = srcImg.w; off.height = srcImg.h;
    const octx = off.getContext('2d');
    const imgData = octx.createImageData(srcImg.w, srcImg.h);
    const d = imgData.data;

    for (let y = 0; y < srcImg.h; y++) {
      for (let x = 0; x < srcImg.w; x++) {
        const i = (y * srcImg.w + x) * 4;
        const r = srcImg.data[i], g = srcImg.data[i + 1], b = srcImg.data[i + 2], a = srcImg.data[i + 3];
        if (viewMode === 'rgb') {
          d[i] = r; d[i + 1] = g; d[i + 2] = b; d[i + 3] = 255;
        } else if (viewMode === 'alpha') {
          d[i] = a; d[i + 1] = a; d[i + 2] = a; d[i + 3] = 255;
        } else {
          const chk = (((x >> 3) + (y >> 3)) & 1) === 0 ? 18 : 28;
          const af = a / 255;
          d[i] = Math.round(r * af + chk * (1 - af));
          d[i + 1] = Math.round(g * af + chk * (1 - af));
          d[i + 2] = Math.round(b * af + chk * (1 - af));
          d[i + 3] = 255;
        }
      }
    }
    octx.putImageData(imgData, 0, 0);

    ctx.imageSmoothingEnabled = false;
    ctx.drawImage(off, 0, 0, displayW, displayH);

    // Block Error & Dual-Plane Risk Heatmap overlay
    if (isHeatView) {
      const cb = blockDiag.checkBlock;
      for (let by = 0; by < blockDiag.byCount; by++) {
        for (let bx = 0; bx < blockDiag.bxCount; bx++) {
          const st = blockDiag.blockStatus[by * blockDiag.bxCount + bx];
          if (st === 0) continue;
          ctx.fillStyle = st === 4 ? 'rgba(232, 121, 249, 0.72)'
            : st === 3 ? 'rgba(248, 113, 113, 0.65)'
            : st === 2 ? 'rgba(251, 191, 36, 0.58)'
            : 'rgba(52, 211, 153, 0.20)';
          ctx.fillRect(bx * cb * zoom, by * cb * zoom, cb * zoom, cb * zoom);
        }
      }
    }

    // Block grid overlay
    if (els.ovGrid.checked) {
      const step = Math.max(4, blockSize) * (zoom < 1 ? 4 : 1);
      ctx.strokeStyle = 'rgba(56, 189, 248, 0.16)';
      ctx.lineWidth = 1;
      for (let x = 0; x <= width; x += step) { ctx.beginPath(); ctx.moveTo(x * zoom, 0); ctx.lineTo(x * zoom, displayH); ctx.stroke(); }
      for (let y = 0; y <= height; y += step) { ctx.beginPath(); ctx.moveTo(0, y * zoom); ctx.lineTo(displayW, y * zoom); ctx.stroke(); }
    }

    // Slot, convex hull, fixed rotated pivot crosshair & culling bounds overlay
    for (const p of packed) {
      const isSel = p.item.id === selectedSpriteId;
      if (els.ovSlots.checked || isSel) {
        ctx.strokeStyle = isSel ? '#fbbf24' : 'rgba(56, 189, 248, 0.45)';
        ctx.lineWidth = isSel ? 2 : 1;
        ctx.strokeRect(p.slot.x * zoom + 0.5, p.slot.y * zoom + 0.5, p.slot.w * zoom - 1, p.slot.h * zoom - 1);
      }
      if (els.ovHulls.checked && p.hull && !isMipView) {
        ctx.strokeStyle = '#34d399';
        ctx.lineWidth = 1.5;
        ctx.beginPath();
        p.hull.verts.forEach(([vx, vy], idx) => {
          const px = (p.rect.x + vx) * zoom;
          const py = (p.rect.y + vy) * zoom;
          if (idx === 0) ctx.moveTo(px, py); else ctx.lineTo(px, py);
        });
        ctx.closePath();
        ctx.stroke();
      }
      if (isSel) {
        // Fixed rotation-aware atlas pivot crosshair!
        const ap = p.atlasPivot;
        const px = (p.rect.x + ap.x) * zoom;
        const py = (p.rect.y + ap.y) * zoom;

        if (els.ovBounds.checked) {
          ctx.save();
          ctx.setLineDash([4, 3]);
          // Local sprite AABB in atlas space
          ctx.strokeStyle = '#fbbf24';
          ctx.lineWidth = 1.5;
          ctx.strokeRect(p.rect.x * zoom, p.rect.y * zoom, p.rect.w * zoom, p.rect.h * zoom);

          // Camera-independent billboard culling radius circle around pivot (Stride #4490 visualizer!)
          const rPx = p.cullingBounds.billboardRadius * zoom;
          ctx.strokeStyle = 'rgba(167, 139, 250, 0.85)';
          ctx.beginPath();
          ctx.arc(px, py, rPx, 0, Math.PI * 2);
          ctx.stroke();
          ctx.restore();
        }

        ctx.strokeStyle = '#f87171';
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.moveTo(px - 7, py); ctx.lineTo(px + 7, py);
        ctx.moveTo(px, py - 7); ctx.lineTo(px, py + 7);
        ctx.stroke();
      }
    }
  }

  function renderSpriteList() {
    els.count.textContent = String(inputSprites.length);
    els.spriteList.innerHTML = '';
    if (!lastBuild) return;
    for (const p of lastBuild.packed) {
      const div = document.createElement('div');
      div.className = 'sprite-item' + (p.item.id === selectedSpriteId ? ' selected' : '');

      const leftSpan = document.createElement('span');
      leftSpan.style.overflow = 'hidden';
      leftSpan.style.textOverflow = 'ellipsis';
      leftSpan.textContent = `#${p.item.id} ${p.item.name}`;

      if (p.item.isGreyscale) {
        const yTag = document.createElement('span');
        yTag.className = 'pill pill-good';
        yTag.style.marginLeft = '4px';
        yTag.textContent = 'Y';
        leftSpan.appendChild(yTag);
      }
      if (p.item.aliases.length > 0) {
        const dupTag = document.createElement('span');
        dupTag.className = 'pill pill-warn';
        dupTag.style.marginLeft = '4px';
        dupTag.textContent = `+${p.item.aliases.length} dup`;
        leftSpan.appendChild(dupTag);
      }

      const rightSpan = document.createElement('span');
      rightSpan.style.fontFamily = 'var(--mono)';
      rightSpan.style.color = 'var(--muted)';
      rightSpan.textContent = `${p.rect.w}×${p.rect.h}${p.rotated ? ' ↻' : ''}`;

      div.appendChild(leftSpan);
      div.appendChild(rightSpan);
      div.addEventListener('click', () => {
        selectedSpriteId = p.item.id;
        renderSpriteList(); renderCanvas(); updateInspector();
      });
      els.spriteList.appendChild(div);
    }
  }

  function updateInspector() {
    if (!lastBuild || !selectedSpriteId) { els.inspBox.style.display = 'none'; return; }
    const p = lastBuild.packed.find(x => x.item.id === selectedSpriteId);
    if (!p) { els.inspBox.style.display = 'none'; return; }
    els.inspBox.style.display = 'block';
    els.inspName.textContent = `#${p.item.id} ${p.item.name}`;
    const ovr = p.hull ? `${p.hull.ovrSaved.toFixed(1)}%` : '0%';
    els.inspMeta.innerHTML =
      `Atlas Rect: (${p.rect.x}, ${p.rect.y}, ${p.rect.w}×${p.rect.h}) ${p.rotated ? '[Rotated90]' : ''}<br/>` +
      `Block Slot: (${p.slot.x}, ${p.slot.y}, ${p.slot.w}×${p.slot.h})<br/>` +
      `Original: ${p.item.origW}×${p.item.origH} | Trim: (${p.item.trimX},${p.item.trimY})<br/>` +
      `Overdraw Saved: ${ovr} | Aliases: ${p.item.aliases.length}`;
    els.inspPivotX.value = p.item.pivotX;
    els.inspPivotY.value = p.item.pivotY;
    els.inspPivotXVal.textContent = Number(p.item.pivotX).toFixed(2);
    els.inspPivotYVal.textContent = Number(p.item.pivotY).toFixed(2);

    const b = p.cullingBounds;
    const ap = p.atlasPivot;
    els.inspBoundsBox.innerHTML =
      `<strong style="color:var(--accent);">Pivot-Aware Culling Bounds (Y-up px)</strong><br/>` +
      `Atlas Pivot: (${ap.x.toFixed(1)}, ${ap.y.toFixed(1)})<br/>` +
      `Center Offset: (${b.offsetX.toFixed(1)}, ${b.offsetY.toFixed(1)})<br/>` +
      `Local AABB: [${b.minX.toFixed(1)}, ${b.minY.toFixed(1)}] .. [${b.maxX.toFixed(1)}, ${b.maxY.toFixed(1)}]<br/>` +
      `Billboard Radius: <strong>${b.billboardRadius.toFixed(1)} px</strong>`;
  }

  // Click canvas to select sprite
  canvas.addEventListener('click', (e) => {
    if (!lastBuild) return;
    const rect = canvas.getBoundingClientRect();
    const zoom = parseFloat(els.zoom.value);
    const mx = (e.clientX - rect.left) / zoom;
    const my = (e.clientY - rect.top) / zoom;
    const hit = lastBuild.packed.find(p => mx >= p.slot.x && mx <= p.slot.x + p.slot.w && my >= p.slot.y && my <= p.slot.y + p.slot.h);
    if (hit) {
      selectedSpriteId = hit.item.id;
      renderSpriteList(); renderCanvas(); updateInspector();
    }
  });

  // Pivot editing
  function setSelectedPivot(px, py) {
    const sp = inputSprites.find(s => s.id === selectedSpriteId);
    if (!sp) return;
    sp.pivotX = px; sp.pivotY = py;
    rebuildAtlas();
  }
  els.inspPivotX.addEventListener('input', () => setSelectedPivot(parseFloat(els.inspPivotX.value), parseFloat(els.inspPivotY.value)));
  els.inspPivotY.addEventListener('input', () => setSelectedPivot(parseFloat(els.inspPivotX.value), parseFloat(els.inspPivotY.value)));
  document.querySelectorAll('[data-pivot]').forEach(btn => {
    btn.addEventListener('click', () => {
      const [px, py] = btn.dataset.pivot.split(',').map(Number);
      setSelectedPivot(px, py);
    });
  });

  // File upload & Drag/Drop (PNG, WebP, JPEG, and OpenEXR .exr!)
  async function ingestFiles(fileList) {
    showError('');
    const errors = [];
    for (const file of fileList) {
      const baseName = file.name.replace(/\.[^.]+$/, '');
      let name = baseName, n = 1;
      while (inputSprites.some(s => s.name === name)) name = `${baseName}_${n++}`;

      if (file.name.toLowerCase().endsWith('.exr')) {
        try {
          const buf = await file.arrayBuffer();
          const exr = decodeExr(buf, els.colorSpace.value === 'linear');
          const id = nextSpriteId++;
          inputSprites.push({ id, name, width: exr.width, height: exr.height, data: exr.data, pivotX: 0.5, pivotY: 0.5, isGreyscale: exr.isGreyscale });
          if (!selectedSpriteId) selectedSpriteId = id;
          if (exr.warnings.length > 0) errors.push(`${file.name}: ${exr.warnings.join(' ')}`);
        } catch (err) {
          errors.push(`EXR rejected (${file.name}): ${err.message}`);
        }
        continue;
      }

      if (!file.type.startsWith('image/')) continue;
      const bmp = await createImageBitmap(file);
      const c = document.createElement('canvas');
      c.width = bmp.width; c.height = bmp.height;
      const cctx = c.getContext('2d');
      cctx.drawImage(bmp, 0, 0);
      const data = cctx.getImageData(0, 0, bmp.width, bmp.height).data;
      const id = nextSpriteId++;
      inputSprites.push({ id, name, width: bmp.width, height: bmp.height, data, pivotX: 0.5, pivotY: 0.5, isGreyscale: false });
      if (!selectedSpriteId) selectedSpriteId = id;
    }
    if (errors.length > 0) showError(errors.join(' | '));
    rebuildAtlas();
  }

  dropzone.addEventListener('click', () => fileInput.click());
  dropzone.addEventListener('keydown', (e) => { if (e.key === 'Enter' || e.key === ' ') fileInput.click(); });
  fileInput.addEventListener('change', () => { ingestFiles(fileInput.files); fileInput.value = ''; });
  dropzone.addEventListener('dragover', (e) => { e.preventDefault(); dropzone.classList.add('dragover'); });
  dropzone.addEventListener('dragleave', () => dropzone.classList.remove('dragover'));
  dropzone.addEventListener('drop', (e) => { e.preventDefault(); dropzone.classList.remove('dragover'); ingestFiles(e.dataTransfer.files); });

  // Sample Pack 1: RGBA Hero Sprites (16 sprites incl. 2 duplicate anim frames & bottom-mid pivots)
  function loadSamplePack() {
    showError('');
    els.colorSpace.value = 'srgb';
    els.channelMode.value = 'auto';
    inputSprites = [];
    const palette = [[255, 82, 119], [64, 224, 208], [255, 206, 68], [138, 92, 246], [72, 232, 134], [255, 134, 54]];
    for (let i = 0; i < 14; i++) {
      const w = 64 + (i % 4) * 18;
      const h = 64 + ((i + 1) % 3) * 20;
      const data = new Uint8ClampedArray(w * h * 4);
      const [cr, cg, cb] = palette[i % palette.length];
      const kind = i % 3;
      const cx = w * 0.5, cy = h * 0.5, rx = w * 0.36, ry = h * 0.36;
      for (let y = 0; y < h; y++) {
        for (let x = 0; x < w; x++) {
          const nx = (x - cx) / rx, ny = (y - cy) / ry;
          const dist = kind === 0 ? Math.hypot(nx, ny) : (kind === 1 ? Math.abs(nx) + Math.abs(ny) : Math.pow(Math.pow(Math.abs(nx), 4) + Math.pow(Math.abs(ny), 4), 0.25));
          if (dist > 1.05) continue;
          const a = Math.max(0, Math.min(1, (1.03 - dist) * 6));
          const g = Math.max(0.45, Math.min(1, 0.7 - ny * 0.35));
          const idx = (y * w + x) * 4;
          data[idx] = Math.round(cr * g); data[idx + 1] = Math.round(cg * g); data[idx + 2] = Math.round(cb * g); data[idx + 3] = Math.round(a * 255);
        }
      }
      const names = ['orb', 'crystal', 'badge'];
      inputSprites.push({
        id: nextSpriteId++,
        name: `${names[kind]}_${String(i).padStart(2, '0')}`,
        width: w, height: h, data,
        pivotX: 0.5, pivotY: kind === 1 ? 1.0 : 0.5,
        isGreyscale: false
      });
    }
    inputSprites.push({ ...inputSprites[0], id: nextSpriteId++, name: 'orb_00_anim_dup', data: new Uint8ClampedArray(inputSprites[0].data) });
    inputSprites.push({ ...inputSprites[1], id: nextSpriteId++, name: 'crystal_01_anim_dup', data: new Uint8ClampedArray(inputSprites[1].data) });
    selectedSpriteId = inputSprites[1].id; // Select crystal_01 (bottom-mid pivot) so Bounds overlay shines immediately!
    rebuildAtlas();
  }

  // Sample Pack 2: Single-Channel OpenEXR "Y" Greyscale SDF / Roughness Masks -> R8_UNORM + KTXswizzle=rrr1
  function loadLuminanceMaskPack() {
    showError('');
    els.colorSpace.value = 'linear';
    els.channelMode.value = 'auto';
    inputSprites = [];
    for (let i = 0; i < 10; i++) {
      const w = 72 + (i % 3) * 16;
      const h = 72 + ((i + 1) % 3) * 16;
      const data = new Uint8ClampedArray(w * h * 4);
      const cx = w * 0.5, cy = h * 0.5, rMax = Math.min(w, h) * 0.42;
      for (let y = 0; y < h; y++) {
        for (let x = 0; x < w; x++) {
          const d = Math.hypot(x - cx, y - cy) / rMax;
          if (d > 1.05) continue;
          const lum = Math.max(0, Math.min(255, Math.round((1 - Math.min(1, d * 0.85)) * 255)));
          const idx = (y * w + x) * 4;
          data[idx] = lum; data[idx + 1] = lum; data[idx + 2] = lum; data[idx + 3] = 255;
        }
      }
      inputSprites.push({
        id: nextSpriteId++,
        name: `sdf_mask_Y_${String(i).padStart(2, '0')}`,
        width: w, height: h, data,
        pivotX: 0.5, pivotY: 0.5,
        isGreyscale: true
      });
    }
    selectedSpriteId = inputSprites[0].id;
    rebuildAtlas();
  }

  document.getElementById('loadSampleBtn').addEventListener('click', loadSamplePack);
  document.getElementById('loadMaskSampleBtn').addEventListener('click', loadLuminanceMaskPack);
  document.getElementById('clearSpritesBtn').addEventListener('click', () => {
    inputSprites = []; selectedSpriteId = null; showError(''); rebuildAtlas();
  });

  // View mode tabs
  document.querySelectorAll('.tab-btn[data-view]').forEach(btn => {
    btn.addEventListener('click', () => {
      document.querySelectorAll('.tab-btn[data-view]').forEach(b => { b.classList.remove('active'); b.setAttribute('aria-selected', 'false'); });
      btn.classList.add('active'); btn.setAttribute('aria-selected', 'true');
      viewMode = btn.dataset.view;
      renderCanvas();
    });
  });

  // Control bindings
  [els.atlasName, els.colorSpace, els.channelMode, els.maxSize, els.blockSize, els.padding, els.trim, els.dedupe, els.voronoi, els.hulls, els.rotate].forEach(el => {
    el.addEventListener('input', rebuildAtlas);
  });
  [els.ovGrid, els.ovSlots, els.ovHulls, els.ovBounds, els.mipLevel, els.zoom].forEach(el => {
    el.addEventListener('change', renderCanvas);
  });

  // Download helpers
  function downloadBlob(filename, blob) {
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = filename;
    a.click();
    URL.revokeObjectURL(a.href);
  }

  function downloadText(filename, text, mime = 'text/plain') {
    downloadBlob(filename, new Blob([text], { type: mime }));
  }

  document.getElementById('dlKtx2Btn').addEventListener('click', () => {
    if (!lastBuild) return;
    downloadBlob(`${els.atlasName.value || 'atlas'}_0.ktx2`, new Blob([lastBuild.ktx2Bytes], { type: 'image/ktx2' }));
  });

  document.getElementById('dlPngBtn').addEventListener('click', () => {
    if (!lastBuild) return;
    const off = document.createElement('canvas');
    off.width = lastBuild.width; off.height = lastBuild.height;
    const octx = off.getContext('2d');
    const imgData = octx.createImageData(lastBuild.width, lastBuild.height);
    imgData.data.set(lastBuild.rgba);
    octx.putImageData(imgData, 0, 0);
    off.toBlob((blob) => downloadBlob(`${els.atlasName.value || 'atlas'}_0.png`, blob), 'image/png');
  });

  document.getElementById('dlJsonBtn').addEventListener('click', () => {
    if (!lastBuild) return;
    const name = els.atlasName.value || 'atlas';
    const stem = `${name}_0`;
    const doc = {
      schema: 'atlasforge/v3',
      atlasName: name,
      colorSpace: lastBuild.isSrgb ? 'srgb' : 'linear',
      channelMode: lastBuild.isSingleChannel ? 'r8_luminance' : 'rgba8',
      ktxSwizzle: lastBuild.isSingleChannel ? 'rrr1' : null,
      blockSize: lastBuild.blockSize,
      width: lastBuild.width,
      height: lastBuild.height,
      mipLevels: lastBuild.mipChain.length,
      ktx2: `${stem}.ktx2`,
      sprites: lastBuild.packed.map(p => ({
        spriteId: p.item.id,
        name: p.item.name,
        x: p.rect.x, y: p.rect.y, width: p.rect.w, height: p.rect.h,
        slotX: p.slot.x, slotY: p.slot.y, slotWidth: p.slot.w, slotHeight: p.slot.h,
        rotated: p.rotated,
        atlasPivotX: Number(p.atlasPivot.x.toFixed(4)),
        atlasPivotY: Number(p.atlasPivot.y.toFixed(4)),
        cullingBounds: p.cullingBounds,
        aliases: p.item.aliases.map(a => ({ spriteId: a.id, name: a.name, cullingBounds: computeCullingBounds(a) })),
        polygonHull: p.hull ? p.hull.verts : null
      }))
    };
    downloadText(`${name}.atlasforge.json`, JSON.stringify(doc, null, 2), 'application/json');
  });

  document.getElementById('dlUnityBtn').addEventListener('click', () => {
    if (!lastBuild) return;
    const name = els.atlasName.value || 'atlas';
    const doc = {
      texture: `${name}_0.png`,
      width: lastBuild.width,
      height: lastBuild.height,
      colorSpace: lastBuild.isSrgb ? 'srgb' : 'linear',
      sRGBTexture: lastBuild.isSrgb,
      sprites: lastBuild.packed.flatMap(p => [p.item, ...p.item.aliases].map(s => {
        // Fixed v3.0: uses trimmed + rotated atlasPivot matching UnityAtlasExporter.cs!
        const ap = computeAtlasPivot(s, p.rotated);
        const cb = computeCullingBounds(s);
        return {
          spriteId: s.id,
          name: s.name,
          rect: { x: p.rect.x, y: lastBuild.height - (p.rect.y + p.rect.h), width: p.rect.w, height: p.rect.h },
          pivot: {
            x: Number((ap.x / Math.max(1, p.rect.w)).toFixed(6)),
            y: Number((1 - (ap.y / Math.max(1, p.rect.h))).toFixed(6))
          },
          rotated: p.rotated,
          cullingBounds: {
            centerOffsetX: Number(cb.offsetX.toFixed(4)),
            centerOffsetY: Number(cb.offsetY.toFixed(4)),
            billboardRadius: Number(cb.billboardRadius.toFixed(4))
          }
        };
      }))
    };
    downloadText(`${name}_0.unity.atlas.json`, JSON.stringify(doc, null, 2), 'application/json');
  });

  document.getElementById('dlStrideBtn').addEventListener('click', () => {
    if (!lastBuild) return;
    const name = els.atlasName.value || 'atlas';
    const lines = [
      '!SpriteSheet',
      'SerializedVersion: {Stride: 2.0.0.0}',
      'Type: Sprite2D',
      `ColorSpace: ${lastBuild.isSrgb ? 'sRGB' : 'Linear'}`,
      'Packing:',
      '    Enabled: false',
      'Sprites:'
    ];
    for (const p of lastBuild.packed) {
      for (const s of [p.item, ...p.item.aliases]) {
        const up = computePreservedPivot(s);
        const cb = computeCullingBounds(s);
        lines.push(`    -   Source: !file ${name}_0.png`);
        lines.push(`        Name: ${s.name}`);
        lines.push(`        TextureRegion: {X: ${p.rect.x}, Y: ${p.rect.y}, Width: ${p.rect.w}, Height: ${p.rect.h}}`);
        lines.push(`        Orientation: ${p.rotated ? 'Rotated90' : 'AsIs'}`);
        lines.push('        CenterFromMiddle: false');
        lines.push(`        Center: {X: ${up.x.toFixed(4)}, Y: ${up.y.toFixed(4)}}`);
        lines.push(`        # CullingBounds (Y-up px): CenterOffset=(${cb.offsetX.toFixed(2)}, ${cb.offsetY.toFixed(2)}), BillboardRadius=${cb.billboardRadius.toFixed(2)}`);
      }
    }
    downloadText(`${name}_0.sdsheet`, lines.join('\n'));
  });

  document.getElementById('dlGodotBtn').addEventListener('click', () => {
    if (!lastBuild) return;
    const name = els.atlasName.value || 'atlas';
    const blocks = lastBuild.packed.flatMap(p => [p.item, ...p.item.aliases].map(s =>
      `# ${s.name}.tres\n[gd_resource type="AtlasTexture" load_steps=2 format=3]\n[ext_resource type="Texture2D" path="res://atlases/${name}_0.png" id="1"]\n[resource]\natlas = ExtResource("1")\nregion = Rect2(${p.rect.x}, ${p.rect.y}, ${p.rect.w}, ${p.rect.h})\nmargin = Rect2(${s.trimX}, ${s.trimY}, ${s.origW - s.trimW}, ${s.origH - s.trimH})\nfilter_clip = true\n`
    ));
    downloadText(`${name}_godot_atlas_textures.tres`, blocks.join('\n'));
  });

  document.getElementById('dlUnrealBtn').addEventListener('click', () => {
    if (!lastBuild) return;
    const name = els.atlasName.value || 'atlas';
    const frames = {};
    for (const p of lastBuild.packed) {
      for (const s of [p.item, ...p.item.aliases]) {
        frames[s.name] = {
          frame: { x: p.rect.x, y: p.rect.y, w: p.rect.w, h: p.rect.h },
          rotated: p.rotated,
          spriteSourceSize: { x: s.trimX, y: s.trimY, w: s.trimW, h: s.trimH },
          sourceSize: { w: s.origW, h: s.origH },
          pivot: { x: s.pivotX, y: s.pivotY }
        };
      }
    }
    downloadText(`${name}_0.paper2dsprites`, JSON.stringify({ frames, meta: { app: 'AtlasForge Studio', version: '3.0', image: `${name}_0.png`, size: { w: lastBuild.width, h: lastBuild.height } } }, null, 2), 'application/json');
  });

  // Boot with sample pack
  loadSamplePack();
})();

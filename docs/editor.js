// AtlasForge Studio v2.1 — Real Client-Side Block-Aligned Packer, Exact O(N) Voronoi EDT, Convex Hulls & Multi-Engine Exporter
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

  // State
  let inputSprites = []; // { name, width, height, data: Uint8ClampedArray, pivotX: 0.5, pivotY: 0.5 }
  let lastBuild = null;  // { width, height, rgba: Uint8ClampedArray, packed: [], unplaced: 0, deduped: 0, blockSize }
  let selectedName = null;
  let viewMode = 'rgba';

  const els = {
    atlasName: document.getElementById('edAtlasName'),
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
    zoom: document.getElementById('edZoom'),
    spriteList: document.getElementById('spriteList'),
    count: document.getElementById('edCount'),
    warn: document.getElementById('edWarn'),
    inspBox: document.getElementById('inspectorBox'),
    inspName: document.getElementById('inspName'),
    inspMeta: document.getElementById('inspMeta'),
    inspPivotX: document.getElementById('inspPivotX'),
    inspPivotY: document.getElementById('inspPivotY'),
    inspPivotXVal: document.getElementById('inspPivotXVal'),
    inspPivotYVal: document.getElementById('inspPivotYVal')
  };

  const alignUp = (v, a) => (a <= 1 ? v : (v % a === 0 ? v : v + (a - (v % a))));

  // Fast FNV-1a 64-bit-ish dual hash for client-side sprite deduplication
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
    v[0] = 0;
    z[0] = -Infinity;
    z[1] = Infinity;
    for (let q = 1; q < n; q++) {
      const fq = f[q];
      if (fq >= INF * 0.5) continue;
      while (true) {
        const vk = v[k];
        const fvk = f[vk];
        if (fvk >= INF * 0.5) { v[k] = q; break; }
        const s = ((fq + q * q) - (fvk + vk * vk)) / (2 * (q - vk));
        if (s <= z[k]) {
          k--;
          if (k < 0) { k = 0; v[0] = q; z[0] = -Infinity; z[1] = Infinity; break; }
        } else {
          k++;
          v[k] = q;
          z[k] = s;
          z[k + 1] = Infinity;
          break;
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
      const a = data[i * 4 + 3];
      if (a > 0) hasSeed = true; else hasTrans = true;
    }
    if (!hasSeed || !hasTrans) return data;

    const maxDim = Math.max(w, h);
    const colDist = new Float64Array(count);
    const colSeedY = new Int32Array(count);
    const fBuf = new Float64Array(maxDim);
    const vBuf = new Int32Array(maxDim);
    const zBuf = new Float64Array(maxDim + 1);
    const dOut = new Float64Array(maxDim);
    const argMin = new Int32Array(maxDim);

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
        out[dp] = data[sp];
        out[dp + 1] = data[sp + 1];
        out[dp + 2] = data[sp + 2];
      }
    }
    return out;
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
      if (minX >= 0) {
        pts.push([minX, y], [minX, y + 1], [maxX + 1, y], [maxX + 1, y + 1]);
      }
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

  function rebuildAtlas() {
    const maxSize = parseInt(els.maxSize.value, 10);
    const blockSize = parseInt(els.blockSize.value, 10);
    const pad = parseInt(els.padding.value, 10);
    els.padVal.textContent = `${pad} px`;

    if (inputSprites.length === 0) {
      lastBuild = null;
      els.count.textContent = '0';
      els.spriteList.innerHTML = '<div style="font-size:0.82rem;color:var(--muted);">No sprites loaded yet. Drop PNGs or click "Load Sample Pack".</div>';
      els.inspBox.style.display = 'none';
      els.warn.style.display = 'none';
      document.getElementById('edDim').textContent = '—';
      document.getElementById('edCross').textContent = '0';
      document.getElementById('edUtil').textContent = '—';
      document.getElementById('edOvr').textContent = '—';
      document.getElementById('edDedup').textContent = '0';
      ctx.clearRect(0, 0, canvas.width, canvas.height);
      return;
    }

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

    // 3. Find smallest valid page <= maxSize
    const align = blockSize;
    const maxAllowed = Math.floor(maxSize / align) * align;
    let chosenW = maxAllowed, chosenH = maxAllowed, packRes = null;

    const candidates = [];
    if ((align & (align - 1)) === 0) {
      for (let w = 128; w <= maxAllowed; w <<= 1)
        for (let h = 128; h <= maxAllowed; h <<= 1)
          candidates.push([w, h]);
    } else {
      for (let s = align * 16; s <= maxAllowed; s += align * 16) candidates.push([s, s]);
      candidates.push([maxAllowed, maxAllowed]);
    }
    candidates.sort((a, b) => (a[0] * a[1]) - (b[0] * b[1]));

    for (const [cw, ch] of candidates) {
      const res = packMaxRects(unique, cw, ch, align, pad, els.rotate.checked);
      if (res.unplaced === 0) { chosenW = cw; chosenH = ch; packRes = res; break; }
    }
    if (!packRes) packRes = packMaxRects(unique, maxAllowed, maxAllowed, align, pad, els.rotate.checked);

    // 4. Composite + Voronoi Dilation + Convex Hulls
    const rgba = new Uint8ClampedArray(chosenW * chosenH * 4);
    const enriched = [];
    let spritePixels = 0;
    let ovrSum = 0;

    for (const p of packRes.placed) {
      const srcData = p.rotated ? rotate90CW(p.item.trimW, p.item.trimH, p.item.trimmedData) : p.item.trimmedData;
      const w = p.rect.w, h = p.rect.h;
      const hull = els.hulls.checked ? computeConvexHull(w, h, srcData) : null;
      if (hull) ovrSum += hull.ovrSaved;
      spritePixels += w * h;

      // Build isolated slot buffer
      let slotBuf = new Uint8ClampedArray(p.slot.w * p.slot.h * 4);
      const lx = p.rect.x - p.slot.x;
      const ly = p.rect.y - p.slot.y;
      for (let y = 0; y < h; y++) {
        slotBuf.set(srcData.subarray(y * w * 4, (y + 1) * w * 4), ((ly + y) * p.slot.w + lx) * 4);
      }

      if (els.voronoi.checked) slotBuf = exactVoronoiDilate(p.slot.w, p.slot.h, slotBuf);

      for (let y = 0; y < p.slot.h; y++) {
        const dstOff = ((p.slot.y + y) * chosenW + p.slot.x) * 4;
        rgba.set(slotBuf.subarray(y * p.slot.w * 4, (y + 1) * p.slot.w * 4), dstOff);
      }

      enriched.push({ ...p, hull });
    }

    // Cross-block check
    let crossBlocks = 0;
    const checkBlock = Math.max(4, blockSize);
    const bxCount = Math.ceil(chosenW / checkBlock);
    const byCount = Math.ceil(chosenH / checkBlock);
    const owners = new Int32Array(bxCount * byCount).fill(-1);
    const dirty = new Uint8Array(bxCount * byCount);
    enriched.forEach((p, idx) => {
      const x0 = Math.floor(p.rect.x / checkBlock), y0 = Math.floor(p.rect.y / checkBlock);
      const x1 = Math.floor((p.rect.x + p.rect.w - 1) / checkBlock), y1 = Math.floor((p.rect.y + p.rect.h - 1) / checkBlock);
      for (let by = y0; by <= y1; by++)
        for (let bx = x0; bx <= x1; bx++) {
          const k = by * bxCount + bx;
          if (owners[k] === -1) owners[k] = idx;
          else if (owners[k] !== idx) dirty[k] = 1;
        }
    });
    for (let i = 0; i < dirty.length; i++) crossBlocks += dirty[i];

    lastBuild = { width: chosenW, height: chosenH, rgba, packed: enriched, unplaced: packRes.unplaced, deduped, blockSize };

    // Update KPIs
    document.getElementById('edDim').textContent = `${chosenW}×${chosenH}`;
    const crossEl = document.getElementById('edCross');
    crossEl.textContent = String(crossBlocks);
    crossEl.style.color = crossBlocks === 0 ? '#34d399' : '#f87171';
    document.getElementById('edUtil').textContent = `${((spritePixels / (chosenW * chosenH)) * 100).toFixed(1)}%`;
    document.getElementById('edOvr').textContent = enriched.length > 0 && els.hulls.checked ? `${(ovrSum / enriched.length).toFixed(1)}%` : '0.0%';
    document.getElementById('edDedup').textContent = String(deduped);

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
    const { width, height, rgba, packed, blockSize } = lastBuild;
    const zoom = parseFloat(els.zoom.value);
    canvas.width = Math.round(width * zoom);
    canvas.height = Math.round(height * zoom);
    canvas.style.width = `${canvas.width}px`;
    canvas.style.height = `${canvas.height}px`;

    // Build offscreen image for current viewMode
    const off = document.createElement('canvas');
    off.width = width; off.height = height;
    const octx = off.getContext('2d');
    const imgData = octx.createImageData(width, height);
    const d = imgData.data;

    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        const i = (y * width + x) * 4;
        const r = rgba[i], g = rgba[i + 1], b = rgba[i + 2], a = rgba[i + 3];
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
    ctx.drawImage(off, 0, 0, canvas.width, canvas.height);

    // Block grid overlay
    if (els.ovGrid.checked) {
      const step = Math.max(4, blockSize) * (zoom < 1 ? 4 : 1);
      ctx.strokeStyle = 'rgba(56, 189, 248, 0.16)';
      ctx.lineWidth = 1;
      for (let x = 0; x <= width; x += step) { ctx.beginPath(); ctx.moveTo(x * zoom, 0); ctx.lineTo(x * zoom, canvas.height); ctx.stroke(); }
      for (let y = 0; y <= height; y += step) { ctx.beginPath(); ctx.moveTo(0, y * zoom); ctx.lineTo(canvas.width, y * zoom); ctx.stroke(); }
    }

    // Slot & hull & pivot overlays
    for (const p of packed) {
      const isSel = p.item.name === selectedName;
      if (els.ovSlots.checked || isSel) {
        ctx.strokeStyle = isSel ? '#fbbf24' : 'rgba(56, 189, 248, 0.45)';
        ctx.lineWidth = isSel ? 2 : 1;
        ctx.strokeRect(p.slot.x * zoom + 0.5, p.slot.y * zoom + 0.5, p.slot.w * zoom - 1, p.slot.h * zoom - 1);
      }
      if (els.ovHulls.checked && p.hull) {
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
        const px = (p.rect.x + (p.item.pivotX * p.item.origW - p.item.trimX)) * zoom;
        const py = (p.rect.y + (p.item.pivotY * p.item.origH - p.item.trimY)) * zoom;
        ctx.strokeStyle = '#f87171';
        ctx.lineWidth = 2;
        ctx.beginPath(); ctx.moveTo(px - 6, py); ctx.lineTo(px + 6, py); ctx.moveTo(px, py - 6); ctx.lineTo(px, py + 6); ctx.stroke();
      }
    }
  }

  function renderSpriteList() {
    els.count.textContent = String(inputSprites.length);
    els.spriteList.innerHTML = '';
    if (!lastBuild) return;
    for (const p of lastBuild.packed) {
      const div = document.createElement('div');
      div.className = 'sprite-item' + (p.item.name === selectedName ? ' selected' : '');
      const aliasTag = p.item.aliases.length > 0 ? ` <span class="pill pill-warn">+${p.item.aliases.length} dup</span>` : '';
      div.innerHTML = `<span style="overflow:hidden;text-overflow:ellipsis;">${p.item.name}${aliasTag}</span><span style="font-family:var(--mono);color:var(--muted);">${p.rect.w}×${p.rect.h}</span>`;
      div.addEventListener('click', () => { selectedName = p.item.name; renderSpriteList(); renderCanvas(); updateInspector(); });
      els.spriteList.appendChild(div);
    }
  }

  function updateInspector() {
    if (!lastBuild || !selectedName) { els.inspBox.style.display = 'none'; return; }
    const p = lastBuild.packed.find(x => x.item.name === selectedName);
    if (!p) { els.inspBox.style.display = 'none'; return; }
    els.inspBox.style.display = 'block';
    els.inspName.textContent = p.item.name;
    const ovr = p.hull ? `${p.hull.ovrSaved.toFixed(1)}%` : '0%';
    els.inspMeta.innerHTML =
      `Atlas Rect: (${p.rect.x}, ${p.rect.y}, ${p.rect.w}×${p.rect.h})<br/>` +
      `Block Slot: (${p.slot.x}, ${p.slot.y}, ${p.slot.w}×${p.slot.h})<br/>` +
      `Original: ${p.item.origW}×${p.item.origH} | Trim: (${p.item.trimX},${p.item.trimY})<br/>` +
      `Overdraw Saved: ${ovr} | Aliases: ${p.item.aliases.length}`;
    els.inspPivotX.value = p.item.pivotX;
    els.inspPivotY.value = p.item.pivotY;
    els.inspPivotXVal.textContent = Number(p.item.pivotX).toFixed(2);
    els.inspPivotYVal.textContent = Number(p.item.pivotY).toFixed(2);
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
      selectedName = hit.item.name;
      renderSpriteList(); renderCanvas(); updateInspector();
    }
  });

  // Pivot editing
  function setSelectedPivot(px, py) {
    const sp = inputSprites.find(s => s.name === selectedName);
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

  // File upload & Drag/Drop
  async function ingestFiles(fileList) {
    for (const file of fileList) {
      if (!file.type.startsWith('image/')) continue;
      const bmp = await createImageBitmap(file);
      const c = document.createElement('canvas');
      c.width = bmp.width; c.height = bmp.height;
      const cctx = c.getContext('2d');
      cctx.drawImage(bmp, 0, 0);
      const data = cctx.getImageData(0, 0, bmp.width, bmp.height).data;
      const baseName = file.name.replace(/\.[^.]+$/, '');
      let name = baseName, n = 1;
      while (inputSprites.some(s => s.name === name)) name = `${baseName}_${n++}`;
      inputSprites.push({ name, width: bmp.width, height: bmp.height, data, pivotX: 0.5, pivotY: 0.5 });
      if (!selectedName) selectedName = name;
    }
    rebuildAtlas();
  }

  dropzone.addEventListener('click', () => fileInput.click());
  dropzone.addEventListener('keydown', (e) => { if (e.key === 'Enter' || e.key === ' ') fileInput.click(); });
  fileInput.addEventListener('change', () => { ingestFiles(fileInput.files); fileInput.value = ''; });
  dropzone.addEventListener('dragover', (e) => { e.preventDefault(); dropzone.classList.add('dragover'); });
  dropzone.addEventListener('dragleave', () => dropzone.classList.remove('dragover'));
  dropzone.addEventListener('drop', (e) => { e.preventDefault(); dropzone.classList.remove('dragover'); ingestFiles(e.dataTransfer.files); });

  // Sample Pack Generator (16 realistic sprites incl. 2 duplicate anim frames)
  function loadSamplePack() {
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
      inputSprites.push({ name: `${names[kind]}_${String(i).padStart(2, '0')}`, width: w, height: h, data, pivotX: 0.5, pivotY: kind === 1 ? 1.0 : 0.5 });
    }
    // Add 2 duplicate animation frames
    inputSprites.push({ ...inputSprites[0], name: 'orb_00_anim_dup', data: new Uint8ClampedArray(inputSprites[0].data) });
    inputSprites.push({ ...inputSprites[1], name: 'crystal_01_anim_dup', data: new Uint8ClampedArray(inputSprites[1].data) });
    selectedName = inputSprites[0].name;
    rebuildAtlas();
  }

  document.getElementById('loadSampleBtn').addEventListener('click', loadSamplePack);
  document.getElementById('clearSpritesBtn').addEventListener('click', () => { inputSprites = []; selectedName = null; rebuildAtlas(); });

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
  [els.maxSize, els.blockSize, els.padding, els.trim, els.dedupe, els.voronoi, els.hulls, els.rotate].forEach(el => {
    el.addEventListener('input', rebuildAtlas);
  });
  [els.ovGrid, els.ovSlots, els.ovHulls, els.zoom].forEach(el => {
    el.addEventListener('change', renderCanvas);
  });

  // Download helpers
  function downloadText(filename, text, mime = 'text/plain') {
    const blob = new Blob([text], { type: mime });
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = filename;
    a.click();
    URL.revokeObjectURL(a.href);
  }

  document.getElementById('dlPngBtn').addEventListener('click', () => {
    if (!lastBuild) return;
    const off = document.createElement('canvas');
    off.width = lastBuild.width; off.height = lastBuild.height;
    const octx = off.getContext('2d');
    const imgData = octx.createImageData(lastBuild.width, lastBuild.height);
    imgData.data.set(lastBuild.rgba);
    octx.putImageData(imgData, 0, 0);
    off.toBlob((blob) => {
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `${els.atlasName.value || 'atlas'}_0.png`;
      a.click();
      URL.revokeObjectURL(a.href);
    }, 'image/png');
  });

  document.getElementById('dlJsonBtn').addEventListener('click', () => {
    if (!lastBuild) return;
    const name = els.atlasName.value || 'atlas';
    const doc = {
      schema: 'atlasforge/v2',
      atlasName: name,
      blockSize: lastBuild.blockSize,
      width: lastBuild.width,
      height: lastBuild.height,
      sprites: lastBuild.packed.map(p => ({
        name: p.item.name,
        x: p.rect.x, y: p.rect.y, width: p.rect.w, height: p.rect.h,
        slotX: p.slot.x, slotY: p.slot.y, slotWidth: p.slot.w, slotHeight: p.slot.h,
        rotated: p.rotated,
        pivotX: p.item.pivotX, pivotY: p.item.pivotY,
        aliases: p.item.aliases.map(a => a.name),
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
      width: lastBuild.width, height: lastBuild.height,
      sprites: lastBuild.packed.flatMap(p => [p.item, ...p.item.aliases].map(s => ({
        name: s.name,
        rect: { x: p.rect.x, y: lastBuild.height - (p.rect.y + p.rect.h), width: p.rect.w, height: p.rect.h },
        pivot: { x: s.pivotX, y: 1 - s.pivotY },
        rotated: p.rotated
      })))
    };
    downloadText(`${name}_0.unity.atlas.json`, JSON.stringify(doc, null, 2), 'application/json');
  });

  document.getElementById('dlStrideBtn').addEventListener('click', () => {
    if (!lastBuild) return;
    const name = els.atlasName.value || 'atlas';
    const lines = ['!SpriteSheet', 'SerializedVersion: {Stride: 2.0.0.0}', 'Type: Sprite2D', 'Packing:', '    Enabled: false', 'Sprites:'];
    for (const p of lastBuild.packed) {
      for (const s of [p.item, ...p.item.aliases]) {
        lines.push(`    -   Source: !file ${name}_0.png`);
        lines.push(`        Name: ${s.name}`);
        lines.push(`        TextureRegion: {X: ${p.rect.x}, Y: ${p.rect.y}, Width: ${p.rect.w}, Height: ${p.rect.h}}`);
        lines.push(`        Orientation: ${p.rotated ? 'Rotated90' : 'AsIs'}`);
        lines.push('        CenterFromMiddle: false');
        lines.push(`        Center: {X: ${(s.pivotX * s.origW - s.trimX).toFixed(4)}, Y: ${(s.pivotY * s.origH - s.trimY).toFixed(4)}}`);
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
    downloadText(`${name}_0.paper2dsprites`, JSON.stringify({ frames, meta: { app: 'AtlasForge Studio', version: '2.1', image: `${name}_0.png`, size: { w: lastBuild.width, h: lastBuild.height } } }, null, 2), 'application/json');
  });

  // Boot with sample pack so users see a live interactive atlas immediately!
  loadSamplePack();
})();

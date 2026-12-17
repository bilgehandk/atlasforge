// AtlasForge Interactive Browser Simulator & VRAM/Bandwidth Profiler
(function () {
  const spriteCountEl = document.getElementById('spriteCount');
  const spriteCountVal = document.getElementById('spriteCountVal');
  const blockSizeEl = document.getElementById('blockSize');
  const paddingEl = document.getElementById('paddingSize');
  const paddingVal = document.getElementById('paddingVal');
  const codecEl = document.getElementById('codecSelect');
  const mipToggleEl = document.getElementById('mipToggle');
  const canvas = document.getElementById('atlasCanvas');
  if (!canvas) return;
  const ctx = canvas.getContext('2d');

  const CODECS = {
    rgba8: { name: 'Uncompressed RGBA8', bpp: 32, diskRatio: 0.42, block: 1 },
    bc7: { name: 'BC7 (Desktop/Console 4x4)', bpp: 8, diskRatio: 0.72, block: 4 },
    astc4: { name: 'ASTC 4x4 (Mobile High-Fidelity)', bpp: 8, diskRatio: 0.74, block: 4 },
    uastc: { name: 'BasisU KTX2 UASTC + Zstd', bpp: 8, diskRatio: 0.34, block: 4 },
    astc6: { name: 'ASTC 6x6 (Mobile Balanced)', bpp: 3.56, diskRatio: 0.78, block: 6 },
    astc8: { name: 'ASTC 8x8 (Mobile Compact)', bpp: 2.0, diskRatio: 0.80, block: 8 },
    etc1s: { name: 'BasisU KTX2 ETC1S + Zstd', bpp: 4.0, diskRatio: 0.14, block: 4 }
  };

  const PALETTE = ['#f43f5e', '#38bdf8', '#fbbf24', '#a78bfa', '#34d399', '#fb923c', '#60a5fa', '#e879f9'];

  function alignUp(v, a) {
    if (a <= 1) return v;
    const rem = v % a;
    return rem === 0 ? v : v + (a - rem);
  }

  function seededSprites(n) {
    const out = [];
    for (let i = 0; i < n; i++) {
      const w = 22 + ((i * 29 + 11) % 58);
      const h = 22 + ((i * 37 + 17) % 58);
      out.push({ id: i, w, h, color: PALETTE[i % PALETTE.length] });
    }
    return out.sort((a, b) => Math.max(b.w, b.h) - Math.max(a.w, a.h));
  }

  // MaxRects Best-Short-Side-Fit in browser
  function packMaxRects(sprites, pageSize, align, pad) {
    let free = [{ x: 0, y: 0, w: pageSize, h: pageSize }];
    const placed = [];

    for (const sp of sprites) {
      const sw = alignUp(sp.w + pad * 2, align);
      const sh = alignUp(sp.h + pad * 2, align);
      let best = null;
      let bestShort = Infinity;
      let bestLong = Infinity;

      for (const f of free) {
        if (f.w >= sw && f.h >= sh) {
          const lh = Math.abs(f.w - sw);
          const lv = Math.abs(f.h - sh);
          const s = Math.min(lh, lv);
          const l = Math.max(lh, lv);
          if (s < bestShort || (s === bestShort && l < bestLong)) {
            bestShort = s;
            bestLong = l;
            best = { x: f.x, y: f.y, w: sw, h: sh };
          }
        }
      }

      if (!best) continue;
      placed.push({ ...sp, slot: best, rect: { x: best.x + pad, y: best.y + pad, w: sp.w, h: sp.h } });

      // Split free rects
      const nextFree = [];
      for (const f of free) {
        if (best.x >= f.x + f.w || best.x + best.w <= f.x || best.y >= f.y + f.h || best.y + best.h <= f.y) {
          nextFree.push(f);
          continue;
        }
        if (best.y > f.y && best.y < f.y + f.h)
          nextFree.push({ x: f.x, y: f.y, w: f.w, h: best.y - f.y });
        if (best.y + best.h < f.y + f.h)
          nextFree.push({ x: f.x, y: best.y + best.h, w: f.w, h: f.y + f.h - (best.y + best.h) });
        if (best.x > f.x && best.x < f.x + f.w)
          nextFree.push({ x: f.x, y: f.y, w: best.x - f.x, h: f.h });
        if (best.x + best.w < f.x + f.w)
          nextFree.push({ x: best.x + best.w, y: f.y, w: f.x + f.w - (best.x + best.w), h: f.h });
      }

      // Prune contained
      free = nextFree.filter((a, i) =>
        !nextFree.some((b, j) => i !== j && a.x >= b.x && a.y >= b.y && a.x + a.w <= b.x + b.w && a.y + a.h <= b.y + b.h)
      );
    }

    return placed;
  }

  function countCrossBlocks(placed, pageSize, codecBlock) {
    if (codecBlock <= 1) return 0;
    const bxCount = Math.ceil(pageSize / codecBlock);
    const byCount = Math.ceil(pageSize / codecBlock);
    const owners = new Int16Array(bxCount * byCount).fill(-1);
    const dirty = new Uint8Array(bxCount * byCount);

    for (const p of placed) {
      const x0 = Math.floor(p.rect.x / codecBlock);
      const y0 = Math.floor(p.rect.y / codecBlock);
      const x1 = Math.floor((p.rect.x + p.rect.w - 1) / codecBlock);
      const y1 = Math.floor((p.rect.y + p.rect.h - 1) / codecBlock);
      for (let by = y0; by <= y1; by++) {
        for (let bx = x0; bx <= x1; bx++) {
          const idx = by * bxCount + bx;
          if (owners[idx] === -1) owners[idx] = p.id;
          else if (owners[idx] !== p.id) dirty[idx] = 1;
        }
      }
    }

    let count = 0;
    for (let i = 0; i < dirty.length; i++) count += dirty[i];
    return count;
  }

  function update() {
    const count = parseInt(spriteCountEl.value, 10);
    const align = parseInt(blockSizeEl.value, 10);
    const pad = parseInt(paddingEl.value, 10);
    const codec = CODECS[codecEl.value];
    const hasMips = mipToggleEl.checked;

    spriteCountVal.textContent = count;
    paddingVal.textContent = pad + ' px';

    const pageSize = 512;
    const sprites = seededSprites(count);
    const placed = packMaxRects(sprites, pageSize, align, pad);
    const crossBlocks = countCrossBlocks(placed, pageSize, codec.block);

    // Draw canvas
    const scale = canvas.width / pageSize;
    ctx.fillStyle = '#070b14';
    ctx.fillRect(0, 0, canvas.width, canvas.height);

    // Draw GPU block grid
    const gridStep = Math.max(4, codec.block) * 2;
    ctx.strokeStyle = 'rgba(56, 189, 248, 0.10)';
    ctx.lineWidth = 1;
    for (let g = 0; g <= pageSize; g += gridStep) {
      ctx.beginPath(); ctx.moveTo(g * scale, 0); ctx.lineTo(g * scale, canvas.height); ctx.stroke();
      ctx.beginPath(); ctx.moveTo(0, g * scale); ctx.lineTo(canvas.width, g * scale); ctx.stroke();
    }

    let usedSlotArea = 0;
    for (const p of placed) {
      usedSlotArea += p.slot.w * p.slot.h;
      // Gutter / JFA dilation slot
      ctx.fillStyle = 'rgba(56, 189, 248, 0.14)';
      ctx.fillRect(p.slot.x * scale, p.slot.y * scale, p.slot.w * scale, p.slot.h * scale);
      ctx.strokeStyle = 'rgba(56, 189, 248, 0.45)';
      ctx.strokeRect(p.slot.x * scale + 0.5, p.slot.y * scale + 0.5, p.slot.w * scale - 1, p.slot.h * scale - 1);

      // Actual sprite
      ctx.fillStyle = p.color;
      ctx.globalAlpha = 0.85;
      ctx.fillRect(p.rect.x * scale, p.rect.y * scale, p.rect.w * scale, p.rect.h * scale);
      ctx.globalAlpha = 1.0;
    }

    const util = ((usedSlotArea / (pageSize * pageSize)) * 100).toFixed(1);
    const mipFactor = hasMips ? 1.3333 : 1.0;
    const pixels = pageSize * pageSize * mipFactor;
    const vramBytes = pixels * (codec.bpp / 8);
    const vramMb = (vramBytes / (1024 * 1024)).toFixed(3);
    const diskKb = ((vramBytes * codec.diskRatio) / 1024).toFixed(1);
    const bwMbSec = ((vramBytes / (1024 * 1024)) * 30).toFixed(1);

    document.getElementById('simPlaced').textContent = `${placed.length} / ${count}`;
    document.getElementById('simUtil').textContent = `${util}%`;
    document.getElementById('simCross').textContent = crossBlocks;
    document.getElementById('simCross').style.color = crossBlocks === 0 ? '#34d399' : '#f87171';
    document.getElementById('simVram').textContent = `${vramMb} MB`;
    document.getElementById('simDisk').textContent = `${diskKb} KB`;
    document.getElementById('simBw').textContent = `${bwMbSec} MB/s`;
  }

  [spriteCountEl, blockSizeEl, paddingEl, codecEl, mipToggleEl].forEach(el => {
    el.addEventListener('input', update);
    el.addEventListener('change', update);
  });

  update();
})();

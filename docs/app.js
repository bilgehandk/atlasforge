// AtlasForge v2.1 — Mobile Nav + Live Benchmark Loader + Block-Aligned Hull & Dedupe Simulator
(function () {
  // === 0. Mobile Collapsible Navbar ===
  const navToggle = document.getElementById('navToggle');
  const navLinks = document.getElementById('navLinks');
  if (navToggle && navLinks) {
    navToggle.addEventListener('click', () => {
      const open = navLinks.classList.toggle('open');
      navToggle.setAttribute('aria-expanded', String(open));
    });
    navLinks.querySelectorAll('a').forEach(a => {
      a.addEventListener('click', () => {
        navLinks.classList.remove('open');
        navToggle.setAttribute('aria-expanded', 'false');
      });
    });
  }

  // === 1. Benchmark Suite Tabs & Live JSON Loading ===
  let BENCH_DATA = {
    '4x4': [
      { name: 'Naive Atlas (0px pad)', uniq: '56 / 0', util: '58.8%', ovr: '0.0%', psnr: 39.03, ssim: 0.9856, xblk: 1294, fringe: 3934.05, mip1: 151.95, mip2: 479.12, mip3: 1239.49, ms: 41.5 },
      { name: 'Standard Engine (2px Transparent)', uniq: '56 / 0', util: '70.2%', ovr: '0.0%', psnr: 39.12, ssim: 0.9866, xblk: 0, fringe: 4068.73, mip1: 117.38, mip2: 171.81, mip3: 443.97, ms: 26.9 },
      { name: 'Standard Engine (2px Edge-Clamp)', uniq: '56 / 0', util: '70.2%', ovr: '0.0%', psnr: 39.28, ssim: 0.9884, xblk: 0, fringe: 3367.46, mip1: 118.54, mip2: 175.73, mip3: 483.30, ms: 28.8 },
      { name: 'AtlasForge v1 (CPU JFA+1 Ref)', uniq: '48 / 8', util: '62.2%', ovr: '11.4%', psnr: 42.13, ssim: 0.9964, xblk: 0, fringe: 0.26, mip1: 0.00, mip2: 0.00, mip3: 0.00, ms: 33.6 },
      { name: 'AtlasForge v2 (Exact O(N) EDT)', uniq: '48 / 8', util: '62.2%', ovr: '11.4%', psnr: 42.13, ssim: 0.9964, xblk: 0, fringe: 0.26, mip1: 0.00, mip2: 0.00, mip3: 0.00, ms: 24.2, best: true }
    ],
    '6x6': [
      { name: 'Naive Atlas (0px pad)', uniq: '56 / 0', util: '58.8%', ovr: '0.0%', psnr: 34.94, ssim: 0.9716, xblk: 1023, fringe: 3934.05, mip1: 151.95, mip2: 479.12, mip3: 1239.49, ms: 41.5 },
      { name: 'Standard Engine (2px Transparent)', uniq: '56 / 0', util: '70.2%', ovr: '0.0%', psnr: 34.73, ssim: 0.9742, xblk: 141, fringe: 4068.73, mip1: 117.38, mip2: 171.81, mip3: 443.97, ms: 26.9 },
      { name: 'Standard Engine (2px Edge-Clamp)', uniq: '56 / 0', util: '70.2%', ovr: '0.0%', psnr: 34.41, ssim: 0.9758, xblk: 141, fringe: 3367.46, mip1: 118.54, mip2: 175.73, mip3: 483.30, ms: 28.8 },
      { name: 'AtlasForge v2 (Exact EDT + Block-6×6)', uniq: '48 / 8', util: '60.5%', ovr: '11.4%', psnr: 38.56, ssim: 0.9881, xblk: 0, fringe: 0.26, mip1: 0.00, mip2: 0.00, mip3: 0.00, ms: 22.7, best: true }
    ]
  };

  let activeSuite = '4x4';

  function mapReportRow(r, isLast) {
    return {
      name: r.PipelineName,
      uniq: `${r.UniqueSpritesPacked} / ${r.DeduplicatedAliasCount}`,
      util: `${Number(r.SpriteAreaUtilizationPercent).toFixed(1)}%`,
      ovr: `${Number(r.AverageOverdrawReductionPercent).toFixed(1)}%`,
      psnr: Number(r.BlockCompressedPsnrDb),
      ssim: Number(r.BlockCompressedSsim),
      xblk: Number(r.CrossContaminatedBlocks),
      fringe: Number(r.AlphaFringeHaloMse),
      mip1: Number(r.Mip1BleedMse),
      mip2: Number(r.Mip2BleedMse),
      mip3: Number(r.Mip3BleedMse),
      ms: Number(r.BuildTimeMs),
      best: isLast
    };
  }

  function renderBenchmarks(suiteKey) {
    activeSuite = suiteKey;
    const rows = BENCH_DATA[suiteKey];
    const tbody = document.getElementById('benchTableBody');
    if (!tbody || !rows) return;

    tbody.innerHTML = rows.map(r => `
      <tr class="${r.best ? 'highlight' : ''}">
        <td>${r.best ? `<strong>${r.name}</strong>` : r.name}</td>
        <td>${r.uniq}</td>
        <td>${r.util}</td>
        <td>${r.ovr}</td>
        <td><strong>${r.psnr.toFixed(2)}</strong></td>
        <td>${r.ssim.toFixed(4)}</td>
        <td><span class="pill ${r.xblk === 0 ? 'pill-good' : 'pill-bad'}">${r.xblk}</span></td>
        <td><span class="pill ${r.fringe < 1 ? 'pill-good' : 'pill-bad'}">${r.fringe.toFixed(2)}</span></td>
        <td><span class="pill ${r.mip1 === 0 ? 'pill-good' : 'pill-bad'}">${r.mip1.toFixed(2)}</span></td>
        <td><span class="pill ${r.mip2 === 0 ? 'pill-good' : 'pill-bad'}">${r.mip2.toFixed(2)}</span></td>
        <td><span class="pill ${r.mip3 === 0 ? 'pill-good' : 'pill-bad'}">${r.mip3.toFixed(2)}</span></td>
        <td><strong>${r.ms.toFixed(1)}</strong></td>
      </tr>
    `).join('');

    const psnrChart = document.getElementById('psnrChart');
    const speedChart = document.getElementById('speedChart');
    if (psnrChart) {
      const minP = suiteKey === '6x6' ? 32 : 37;
      const maxP = suiteKey === '6x6' ? 40 : 43;
      psnrChart.innerHTML = rows.map(r => {
        const pct = Math.max(8, Math.min(100, ((r.psnr - minP) / (maxP - minP)) * 100));
        const color = r.best ? 'linear-gradient(90deg,#34d399,#38bdf8)' : '#475569';
        return `<div class="bar-row">
          <div class="bar-header"><span>${r.name}</span><strong>${r.psnr.toFixed(2)} dB</strong></div>
          <div class="bar-track"><div class="bar-fill" style="width:${pct.toFixed(1)}%; background:${color};"></div></div>
        </div>`;
      }).join('');
    }
    if (speedChart) {
      const maxMs = Math.max(...rows.map(r => r.ms));
      speedChart.innerHTML = rows.map(r => {
        const pct = Math.max(8, (r.ms / maxMs) * 100);
        const color = r.best ? 'linear-gradient(90deg,#38bdf8,#a78bfa)' : '#475569';
        return `<div class="bar-row">
          <div class="bar-header"><span>${r.name}</span><strong>${r.ms.toFixed(1)} ms</strong></div>
          <div class="bar-track"><div class="bar-fill" style="width:${pct.toFixed(1)}%; background:${color};"></div></div>
        </div>`;
      }).join('');
    }
  }

  document.querySelectorAll('.tab-btn[data-suite]').forEach(btn => {
    btn.addEventListener('click', () => {
      document.querySelectorAll('.tab-btn[data-suite]').forEach(b => {
        b.classList.remove('active');
        b.setAttribute('aria-selected', 'false');
      });
      btn.classList.add('active');
      btn.setAttribute('aria-selected', 'true');
      renderBenchmarks(btn.dataset.suite);
    });
  });

  // Dynamically hydrate from generated benchmark-results.json when served over HTTP(S)
  fetch('assets/benchmark-results.json')
    .then(r => (r.ok ? r.json() : null))
    .then(data => {
      if (data && Array.isArray(data.suite4x4) && Array.isArray(data.suite6x6)) {
        BENCH_DATA['4x4'] = data.suite4x4.map((row, idx) => mapReportRow(row, idx === data.suite4x4.length - 1));
        BENCH_DATA['6x6'] = data.suite6x6.map((row, idx) => mapReportRow(row, idx === data.suite6x6.length - 1));
        renderBenchmarks(activeSuite);
      }
    })
    .catch(() => {});

  renderBenchmarks('4x4');

  // === 2. Interactive Browser Simulator ===
  const spriteCountEl = document.getElementById('spriteCount');
  const spriteCountVal = document.getElementById('spriteCountVal');
  const blockSizeEl = document.getElementById('blockSize');
  const paddingEl = document.getElementById('paddingSize');
  const paddingVal = document.getElementById('paddingVal');
  const codecEl = document.getElementById('codecSelect');
  const mipToggleEl = document.getElementById('mipToggle');
  const hullToggleEl = document.getElementById('hullToggle');
  const dedupeToggleEl = document.getElementById('dedupeToggle');
  const simWarnEl = document.getElementById('simWarn');
  const canvas = document.getElementById('atlasCanvas');
  if (!canvas) return;
  const ctx = canvas.getContext('2d');

  const CODECS = {
    rgba8: { bpp: 32, block: 1 },
    bc7: { bpp: 8, block: 4 },
    astc4: { bpp: 8, block: 4 },
    uastc: { bpp: 8, block: 4 },
    astc6: { bpp: 3.56, block: 6 },
    astc8: { bpp: 2.0, block: 8 }
  };

  const PALETTE = ['#f43f5e', '#38bdf8', '#fbbf24', '#a78bfa', '#34d399', '#fb923c', '#60a5fa', '#e879f9'];

  function alignUp(v, a) {
    if (a <= 1) return v;
    const rem = v % a;
    return rem === 0 ? v : v + (a - rem);
  }

  function seededSprites(n, dedupe) {
    const out = [];
    const dupCount = Math.floor(n * 0.16);
    const effective = dedupe ? Math.max(1, n - dupCount) : n;
    for (let i = 0; i < effective; i++) {
      const w = 24 + ((i * 29 + 11) % 54);
      const h = 24 + ((i * 37 + 17) % 54);
      const shape = i % 3;
      const ovrSaved = shape === 0 ? 48.0 : (shape === 1 ? 21.5 : 8.5);
      out.push({ id: i, w, h, shape, ovrSaved, color: PALETTE[i % PALETTE.length] });
    }
    return { sprites: out.sort((a, b) => Math.max(b.w, b.h) - Math.max(a.w, a.h)), deduped: dedupe ? dupCount : 0 };
  }

  function packMaxRects(sprites, pageSize, align, pad) {
    let free = [{ x: 0, y: 0, w: pageSize, h: pageSize }];
    const placed = [];

    for (const sp of sprites) {
      const sw = alignUp(sp.w + pad * 2, align);
      const sh = alignUp(sp.h + pad * 2, align);
      let best = null, bestShort = Infinity, bestLong = Infinity;

      for (const f of free) {
        if (f.w >= sw && f.h >= sh) {
          const s = Math.min(f.w - sw, f.h - sh), l = Math.max(f.w - sw, f.h - sh);
          if (s < bestShort || (s === bestShort && l < bestLong)) {
            bestShort = s; bestLong = l;
            best = { x: f.x, y: f.y, w: sw, h: sh };
          }
        }
      }
      if (!best) continue;
      placed.push({ ...sp, slot: best, rect: { x: best.x + pad, y: best.y + pad, w: sp.w, h: sp.h } });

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
    return placed;
  }

  function countCrossBlocks(placed, pageSize, codecBlock) {
    if (codecBlock <= 1) return 0;
    const bxCount = Math.ceil(pageSize / codecBlock);
    const byCount = Math.ceil(pageSize / codecBlock);
    const owners = new Int16Array(bxCount * byCount).fill(-1);
    const dirty = new Uint8Array(bxCount * byCount);

    for (const p of placed) {
      const x0 = Math.floor(p.rect.x / codecBlock), y0 = Math.floor(p.rect.y / codecBlock);
      const x1 = Math.floor((p.rect.x + p.rect.w - 1) / codecBlock), y1 = Math.floor((p.rect.y + p.rect.h - 1) / codecBlock);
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

  function drawHull(r, shape, scale) {
    const x = r.x * scale, y = r.y * scale, w = r.w * scale, h = r.h * scale;
    ctx.beginPath();
    if (shape === 0) {
      ctx.moveTo(x + w * 0.5, y); ctx.lineTo(x + w, y + h * 0.5); ctx.lineTo(x + w * 0.5, y + h); ctx.lineTo(x, y + h * 0.5);
    } else if (shape === 1) {
      const cx = w * 0.25, cy = h * 0.25;
      ctx.moveTo(x + cx, y); ctx.lineTo(x + w - cx, y); ctx.lineTo(x + w, y + cy); ctx.lineTo(x + w, y + h - cy);
      ctx.lineTo(x + w - cx, y + h); ctx.lineTo(x + cx, y + h); ctx.lineTo(x, y + h - cy); ctx.lineTo(x, y + cy);
    } else {
      const c = Math.min(w, h) * 0.14;
      ctx.moveTo(x + c, y); ctx.lineTo(x + w - c, y); ctx.lineTo(x + w, y + c); ctx.lineTo(x + w, y + h - c);
      ctx.lineTo(x + w - c, y + h); ctx.lineTo(x + c, y + h); ctx.lineTo(x, y + h - c); ctx.lineTo(x, y + c);
    }
    ctx.closePath();
  }

  function update() {
    const count = parseInt(spriteCountEl.value, 10);
    const align = parseInt(blockSizeEl.value, 10);
    const pad = parseInt(paddingEl.value, 10);
    const codec = CODECS[codecEl.value];
    const hasMips = mipToggleEl.checked;
    const showHulls = hullToggleEl.checked;
    const useDedupe = dedupeToggleEl.checked;

    spriteCountVal.textContent = count;
    paddingVal.textContent = pad + ' px';

    const pageSize = 512;
    const { sprites, deduped } = seededSprites(count, useDedupe);
    const placed = packMaxRects(sprites, pageSize, align, pad);
    const overflowed = sprites.length - placed.length;
    const crossBlocks = countCrossBlocks(placed, pageSize, codec.block);

    const scale = canvas.width / pageSize;
    ctx.fillStyle = '#060a14';
    ctx.fillRect(0, 0, canvas.width, canvas.height);

    const gridStep = Math.max(4, codec.block) * 2;
    ctx.strokeStyle = 'rgba(56, 189, 248, 0.10)';
    ctx.lineWidth = 1;
    for (let g = 0; g <= pageSize; g += gridStep) {
      ctx.beginPath(); ctx.moveTo(g * scale, 0); ctx.lineTo(g * scale, canvas.height); ctx.stroke();
      ctx.beginPath(); ctx.moveTo(0, g * scale); ctx.lineTo(canvas.width, g * scale); ctx.stroke();
    }

    let spriteArea = 0;
    let ovrSum = 0;
    for (const p of placed) {
      spriteArea += p.rect.w * p.rect.h;
      ovrSum += p.ovrSaved;
      ctx.fillStyle = 'rgba(56, 189, 248, 0.12)';
      ctx.fillRect(p.slot.x * scale, p.slot.y * scale, p.slot.w * scale, p.slot.h * scale);
      ctx.strokeStyle = 'rgba(56, 189, 248, 0.38)';
      ctx.strokeRect(p.slot.x * scale + 0.5, p.slot.y * scale + 0.5, p.slot.w * scale - 1, p.slot.h * scale - 1);

      drawHull(p.rect, p.shape, scale);
      ctx.fillStyle = p.color;
      ctx.globalAlpha = 0.78;
      ctx.fill();
      ctx.globalAlpha = 1.0;

      if (showHulls) {
        ctx.strokeStyle = '#34d399';
        ctx.lineWidth = 1.4;
        ctx.stroke();
        ctx.lineWidth = 1;
      }
    }

    const util = ((spriteArea / (pageSize * pageSize)) * 100).toFixed(1);
    const avgOvr = showHulls && placed.length > 0 ? (ovrSum / placed.length).toFixed(1) : '0.0';
    const mipFactor = hasMips ? 1.3333 : 1.0;
    const pixels = pageSize * pageSize * mipFactor;
    const vramBytes = pixels * (codec.bpp / 8);
    const vramMb = (vramBytes / (1024 * 1024)).toFixed(3);
    const bwMbSec = ((vramBytes / (1024 * 1024)) * 60 * 1.5).toFixed(1);

    document.getElementById('simPlaced').textContent = `${placed.length} (${deduped} dup)`;
    document.getElementById('simUtil').textContent = `${util}%`;
    document.getElementById('simCross').textContent = crossBlocks;
    document.getElementById('simCross').style.color = crossBlocks === 0 ? '#34d399' : '#f87171';
    document.getElementById('simOvr').textContent = `${avgOvr}%`;
    document.getElementById('simVram').textContent = `${vramMb} MB`;
    document.getElementById('simBw').textContent = `${bwMbSec} MB/s`;

    if (simWarnEl) {
      if (overflowed > 0) {
        simWarnEl.textContent = `${overflowed} sprite(s) overflowed the 512×512 preview page (would spill to Page 2 in production).`;
        simWarnEl.style.display = 'block';
      } else {
        simWarnEl.style.display = 'none';
      }
    }
  }

  [spriteCountEl, paddingEl].forEach(el => el.addEventListener('input', update));
  [blockSizeEl, codecEl, mipToggleEl, hullToggleEl, dedupeToggleEl].forEach(el => el.addEventListener('change', update));
  update();
})();

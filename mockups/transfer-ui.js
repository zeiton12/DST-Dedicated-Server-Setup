'use strict';

/* Shared transfer card renderer for LocalShare desktop + mobile.
 * Obsidian & Gold "Night Glow" card: an 8 × 40 gold pixel wall.
 * UMD: module.exports in Node (pure helpers tested by node --test), window.LocalTransferUI in the browser.
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.LocalTransferUI = factory();
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  var ACTIVE = { offered: 1, accepted: 1, 'auto-accepted': 1, connecting: 1, queued: 1, transferring: 1, 'needs-tap': 1 };
  var TERMINAL = { complete: 1, rejected: 1, failed: 1, cancelled: 1 };

  var GRID_COLS = 40;
  var GRID_ROWS = 8;
  var OPENING_MS = 450;
  var PROGRESS_TAU = 120; // smooths the ~180 ms server progress cadence
  var SNAP = 0.0004;
  var PARTICLE_COUNT = 38;
  var BURST_MARKUP = '<span></span><span></span><span></span><span></span><span></span><span></span><span></span><span></span><span></span><span></span><span></span><span></span>';

  function clamp01(n) {
    var value = Number(n);
    if (!isFinite(value)) return 0;
    return Math.max(0, Math.min(1, value));
  }

  function progressOf(bytes, size) {
    var b = Number(bytes) || 0;
    var s = Number(size) || 0;
    if (s <= 0) return 0;
    return clamp01(b / s);
  }

  function statusLabel(status, direction) {
    var incoming = direction === 'in';
    switch (status) {
      case 'offered': return incoming ? 'Incoming' : 'Waiting for recipient';
      case 'accepted':
      case 'auto-accepted': return 'Starting';
      case 'connecting': return 'Connecting';
      case 'transferring': return incoming ? 'Receiving' : 'Sending';
      case 'complete': return incoming ? 'Received' : 'Delivered';
      case 'rejected': return 'Declined';
      case 'failed': return 'Failed';
      case 'cancelled': return 'Cancelled';
      case 'needs-tap': return 'Needs a tap';
      case 'queued': return 'Queued';
      default: return status ? String(status) : '';
    }
  }

  function isActiveStatus(status) { return ACTIVE[status] === 1; }
  function isTerminalStatus(status) { return TERMINAL[status] === 1; }

  function formatEta(remainingBytes, bytesPerSec) {
    var remaining = Number(remainingBytes);
    var speed = Number(bytesPerSec);
    if (!isFinite(remaining) || remaining <= 0) return '<1s';
    if (!isFinite(speed) || speed <= 0) return '—';
    var rawSeconds = remaining / speed;
    if (rawSeconds < 1) return '<1s';
    var seconds = Math.ceil(rawSeconds);
    if (seconds < 60) return seconds + 's';
    var minutes = Math.floor(seconds / 60);
    var rest = seconds % 60;
    return minutes + 'm ' + rest + 's';
  }

  function isChromeAndroid(ua) {
    var text = String(ua || '');
    if (!/Android/i.test(text)) return false;
    if (!/Chrome\//i.test(text)) return false;
    return !/Edg|EdgA|OPR|SamsungBrowser|Firefox|FxiOS/i.test(text);
  }

  function isMobileUA(ua) {
    return /Android|iPhone|iPad|iPod|Mobile/i.test(String(ua || ''));
  }

  // 'chrome' => show the Chrome Android helper with test button
  // 'note'   => other mobile browser: neutral one-line note only
  // 'none'   => desktop: nothing
  function mobileHelperMode(ua) {
    if (isChromeAndroid(ua)) return 'chrome';
    if (isMobileUA(ua)) return 'note';
    return 'none';
  }

  function defaultFormatBytes(bytes) {
    var n = Number(bytes || 0);
    if (!isFinite(n)) return '—';
    if (n < 1024) return n + ' B';
    var units = ['KB', 'MB', 'GB', 'TB'];
    var value = n;
    var i = -1;
    do { value /= 1024; i++; } while (value >= 1024 && i < units.length - 1);
    return (value >= 100 ? value.toFixed(0) : value >= 10 ? value.toFixed(1) : value.toFixed(2)) + ' ' + units[i];
  }

  function defaultFormatSpeed(bytes, startedAt) {
    if (!startedAt) return '—';
    var seconds = Math.max((Date.now() - startedAt) / 1000, 0.001);
    return defaultFormatBytes((Number(bytes) || 0) / seconds) + '/s';
  }

  /* ---------------- Pixel-wall fill plan (pure, unit-tested) ---------------- */

  // Approved opening: coin-flip fast/slow tags clamped to 2–6 fast rows;
  // fast rows spawn across the first half and race 4–6 columns; slow rows spawn
  // across the second half (slight overlap) and crawl toward 1–2 columns; the
  // latest slow row lights near the end of the 450 ms window.
  function openingPlan(rng) {
    rng = typeof rng === 'function' ? rng : Math.random;
    var tags = [];
    var r;
    for (r = 0; r < GRID_ROWS; r++) tags.push(rng() < 0.5);
    var fastCount = 0;
    for (r = 0; r < GRID_ROWS; r++) if (tags[r]) fastCount++;
    if (fastCount < 2) {
      var slowIdx = [];
      for (r = 0; r < GRID_ROWS; r++) if (!tags[r]) slowIdx.push(r);
      while (fastCount < 2) {
        var pick = slowIdx.splice(Math.floor(rng() * slowIdx.length), 1)[0];
        tags[pick] = true;
        fastCount++;
      }
    } else if (fastCount > 6) {
      var fastIdx = [];
      for (r = 0; r < GRID_ROWS; r++) if (tags[r]) fastIdx.push(r);
      while (fastCount > 6) {
        var drop = fastIdx.splice(Math.floor(rng() * fastIdx.length), 1)[0];
        tags[drop] = false;
        fastCount--;
      }
    }
    var rows = [];
    var lastSlow = -1;
    var lastSlowAt = -1;
    for (r = 0; r < GRID_ROWS; r++) {
      var row;
      if (tags[r]) {
        row = { tag: 'fast', spawnAt: (0.02 + rng() * 0.54) * OPENING_MS, target: 4 + rng() * 2 };
      } else {
        row = { tag: 'slow', spawnAt: (0.44 + rng() * 0.50) * OPENING_MS, target: 1.15 + rng() * 0.85 };
        if (row.spawnAt > lastSlowAt) { lastSlowAt = row.spawnAt; lastSlow = r; }
      }
      rows.push(row);
    }
    if (lastSlow !== -1) rows[lastSlow].spawnAt = (0.95 + rng() * 0.04) * OPENING_MS;
    var openingEnd = 0;
    for (r = 0; r < GRID_ROWS; r++) if (rows[r].spawnAt > openingEnd) openingEnd = rows[r].spawnAt;
    return { openingMs: OPENING_MS, openingEnd: openingEnd, rows: rows };
  }

  // Frontier in columns (0 = not spawned; 1 at spawn = first square lit; linear
  // from 1 to target until the opening closes, where it rests at target).
  function frontierAt(rowPlan, openingEnd, elapsed) {
    if (elapsed < rowPlan.spawnAt) return 0;
    var denom = openingEnd - rowPlan.spawnAt;
    if (denom <= 0.001) return 1;
    var k = Math.min(1, (Math.min(elapsed, openingEnd) - rowPlan.spawnAt) / denom);
    return 1 + k * (rowPlan.target - 1);
  }

  // Thresholds in 0..1 progress space for every cell. Cells already lit during
  // the opening get -1; the rest map left → right from closeProgress to a fresh
  // random finish point (78%–100%), one per row.
  function postOpeningPlan(frontiers, closeProgress, rng) {
    rng = typeof rng === 'function' ? rng : Math.random;
    var e = clamp01(closeProgress);
    var thresholds = [];
    for (var r = 0; r < GRID_ROWS; r++) {
      var F = Math.max(0, Math.min(GRID_COLS, Number(frontiers[r]) || 0));
      var span = GRID_COLS - F;
      var row = [];
      if (span <= 0) {
        for (var f = 0; f < GRID_COLS; f++) row.push(-1);
        thresholds.push(row);
        continue;
      }
      var endP = 0.78 + rng() * 0.22;
      if (endP <= e + 0.08) endP = Math.min(1, e + 0.12 + rng() * 0.08);
      if (endP <= e) endP = Math.min(1, e + 0.02);
      var spacing = (endP - e) / span;
      var prevT = e;
      for (var c = 0; c < GRID_COLS; c++) {
        if (c + 1 <= F + 1e-6) { row.push(-1); continue; }
        var base = e + ((c + 1 - F) / span) * (endP - e);
        var t = base + (rng() - 0.5) * spacing * 0.3;
        t = Math.max(e + 1e-6, Math.min(endP, t));
        if (t <= prevT) t = Math.min(endP, prevT + Math.max(1e-6, spacing * 0.01));
        row.push(t);
        prevT = t;
      }
      thresholds.push(row);
    }
    return thresholds;
  }

  // Reduced motion: a plain, even 8 × 40 wall (no opening, no sparks).
  function linearWallThresholds() {
    var thresholds = [];
    for (var r = 0; r < GRID_ROWS; r++) {
      var row = [];
      for (var c = 0; c < GRID_COLS; c++) row.push((c + 1) / GRID_COLS);
      thresholds.push(row);
    }
    return thresholds;
  }

  /* ---------------- Browser card ---------------- */

  function setText(el, value) {
    if (el && el.textContent !== value) el.textContent = value;
  }

  function rnd(seed) {
    var x = Math.sin(seed * 12.9898) * 43758.5453;
    return x - Math.floor(x);
  }

  function nowMs() {
    if (typeof performance !== 'undefined' && typeof performance.now === 'function') return performance.now();
    return Date.now();
  }

  function prefersReducedMotion() {
    return typeof window !== 'undefined' && typeof window.matchMedia === 'function' &&
      window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  }

  function wallMarkup() {
    return '' +
      '<div class="transfer__head">' +
        '<div class="transfer__thumb" aria-hidden="true">' +
          '<svg class="transfer__file-icon" viewBox="0 0 24 24"><path d="M6 3h8l4 4v14H6z"/><path d="M14 3v4h4"/></svg>' +
          '<span class="transfer__done"><svg viewBox="0 0 24 24"><path d="M5 12.5l4.3 4.3L19 7"/></svg></span>' +
        '</div>' +
        '<div class="transfer__title">' +
          '<span class="transfer__file"></span>' +
          '<span class="transfer__line"><span class="transfer__size mono"></span><span class="transfer__route"></span></span>' +
        '</div>' +
        '<div class="transfer__right">' +
          '<span class="transfer__pct mono"></span>' +
          '<span class="transfer__status"></span>' +
        '</div>' +
      '</div>' +
      '<div class="transfer__field">' +
        '<div class="transfer__glow-layer" aria-hidden="true"></div>' +
        '<div class="transfer__wall" role="progressbar" aria-valuemin="0" aria-valuemax="100" aria-valuenow="0" aria-label="Transfer progress"></div>' +
        '<div class="transfer__particles" aria-hidden="true"></div>' +
        '<div class="transfer__burst" aria-hidden="true">' + BURST_MARKUP + '</div>' +
      '</div>' +
      '<footer class="transfer__meta">' +
        '<span class="transfer__bytes mono"></span>' +
        '<span class="transfer__stats"><span class="transfer__speed mono"></span><span class="transfer__eta mono"></span></span>' +
      '</footer>' +
      '<p class="transfer__error" hidden></p>' +
      '<div class="transfer__actions">' +
        '<button type="button" class="btn btn--quiet transfer__cancel" data-cancel>Cancel</button>' +
        '<button type="button" class="btn btn--primary transfer__save" data-save hidden>Tap to save</button>' +
      '</div>';
  }

  // Builds the 8 × 40 wall and owns the per-card animation loop.
  function createWall(card) {
    var wallEl = card.querySelector('.transfer__wall');
    var glowLayer = card.querySelector('.transfer__glow-layer');
    var particlesEl = card.querySelector('.transfer__particles');
    var rows = [];
    for (var r = 0; r < GRID_ROWS; r++) {
      var rowEl = document.createElement('div');
      rowEl.className = 'transfer__row';
      var cells = [];
      for (var c = 0; c < GRID_COLS; c++) {
        var span = document.createElement('span');
        span.className = 'transfer__cell';
        rowEl.appendChild(span);
        cells.push({ el: span, col: c, threshold: 0, lit: false });
      }
      wallEl.appendChild(rowEl);
      var glow = document.createElement('div');
      glow.className = 'transfer__row-glow';
      glow.style.top = ((r + 0.5) / GRID_ROWS * 100) + '%';
      glowLayer.appendChild(glow);
      rows.push({ r: r, cells: cells, glow: glow, litCount: 0, lastHead: '', glowVisible: false });
    }
    wallEl.addEventListener('animationend', function (event) {
      var target = event.target;
      if (target && target.classList && target.classList.contains('transfer__cell')) target.classList.remove('hot');
    });
    var coarse = typeof window !== 'undefined' && (
      (typeof window.matchMedia === 'function' && window.matchMedia('(pointer: coarse)').matches) ||
      /Android|iPhone|iPad|iPod|Mobile/i.test(navigator.userAgent || '')
    );
    var particleCount = coarse ? 20 : PARTICLE_COUNT;
    var particles = [];
    for (var i = 0; i < particleCount; i++) {
      var p = document.createElement('span');
      var prow = Math.floor(rnd(i * 3.37 + 1.9) * GRID_ROWS);
      var ang = rnd(i * 2.3 + 0.7) * Math.PI * 2;
      var dist = 9 + rnd(i * 5.1 + 2.2) * 22;
      p.style.setProperty('--rowTop', (((prow + 0.5) / GRID_ROWS) * 100).toFixed(2) + '%');
      p.style.setProperty('--px', (rnd(i * 1.7 + 1.1) * 18 - 9).toFixed(1) + 'px');
      p.style.setProperty('--py', (rnd(i * 4.3 + 0.4) * 24 - 12).toFixed(1) + 'px');
      p.style.setProperty('--dx', (Math.cos(ang) * dist).toFixed(1) + 'px');
      p.style.setProperty('--dy', (-Math.abs(Math.sin(ang)) * dist * 1.15 - 8).toFixed(1) + 'px');
      p.style.setProperty('--rot', Math.round(rnd(i) * 140 - 70) + 'deg');
      p.style.setProperty('--sz', (2 + rnd(i * 3.1) * 2.6).toFixed(1) + 'px');
      p.style.setProperty('--delay', Math.round(rnd(i * 6.7) * 900) + 'ms');
      p.style.setProperty('--dur', Math.round(620 + rnd(i * 8.9) * 640) + 'ms');
      p.style.setProperty('--rp', '0');
      particlesEl.appendChild(p);
      particles.push({ el: p, row: prow, lastRp: -1, visible: false });
    }

    var state = {
      phase: 'idle', // idle | opening | running | complete | halted
      plan: null,
      thresholds: null,
      startTime: 0,
      openingEnd: 0,
      shown: 0,
      target: 0,
      raf: 0,
      lastFrame: 0
    };

    function stopLoop() {
      if (state.raf) cancelAnimationFrame(state.raf);
      state.raf = 0;
    }
    function schedule() {
      if (state.raf || typeof requestAnimationFrame !== 'function') return;
      state.raf = requestAnimationFrame(tick);
    }
    function ensureLoop() {
      if (state.raf) return;
      if (state.phase !== 'opening' && state.phase !== 'running') return;
      state.lastFrame = nowMs();
      schedule();
    }
    function setAnimating(on) {
      card.classList.toggle('is-animating', on);
    }
    function setRowHead(row, rp) {
      var head = rp.toFixed(3);
      if (row.lastHead === head) return;
      row.lastHead = head;
      row.glow.style.left = (rp * 100).toFixed(2) + '%';
      var visible = rp > 0.0001 && rp < 0.9999;
      if (visible !== row.glowVisible) {
        row.glowVisible = visible;
        row.glow.style.opacity = visible ? '1' : '0';
      }
    }
    function setParticles(rowProgress) {
      for (var k = 0; k < particles.length; k++) {
        var p = particles[k];
        var rp = rowProgress[p.row] || 0;
        // Quantize so particles only touch CSS when their row visibly moves.
        var q = Math.round(rp * 1000) / 1000;
        if (p.lastRp === q) continue;
        p.lastRp = q;
        p.el.style.setProperty('--rp', q.toFixed(3));
        var visible = q > 0.0001 && q < 0.9999;
        if (visible !== p.visible) {
          p.visible = visible;
          p.el.style.visibility = visible ? 'visible' : 'hidden';
        }
      }
    }
    function hideChrome() {
      for (var k = 0; k < rows.length; k++) {
        rows[k].lastHead = '';
        rows[k].glowVisible = false;
        rows[k].glow.style.opacity = '0';
      }
      for (var j = 0; j < particles.length; j++) {
        particles[j].lastRp = -1;
        particles[j].visible = false;
        particles[j].el.style.visibility = 'hidden';
      }
    }
    // Only cells that actually cross their threshold touch the DOM, and the
    // white-gold flash is a one-shot CSS animation (removed on animationend)
    // instead of a per-frame scan over all 320 cells.
    function setCellLit(cell, lit, noHot) {
      if (lit === cell.lit) return;
      cell.lit = lit;
      if (lit) {
        cell.el.classList.add('lit');
        if (!noHot) cell.el.classList.add('hot');
      } else {
        cell.el.classList.remove('lit', 'hot');
      }
    }
    function setRowLitCount(row, target, noHot) {
      target = Math.max(0, Math.min(GRID_COLS, target));
      while (row.litCount < target) {
        setCellLit(row.cells[row.litCount], true, noHot);
        row.litCount++;
      }
      while (row.litCount > target) {
        row.litCount--;
        setCellLit(row.cells[row.litCount], false, noHot);
      }
    }
    function litCountForRow(row, shown) {
      // Thresholds rise left to right (opening cells are -1), so binary search
      // finds the lit prefix in ~6 comparisons.
      var lo = 0;
      var hi = GRID_COLS;
      while (lo < hi) {
        var mid = (lo + hi) >> 1;
        if (row.cells[mid].threshold <= shown) lo = mid + 1;
        else hi = mid;
      }
      return lo;
    }
    function paintOpening(elapsed, noHot) {
      var rowProgress = [];
      for (var k = 0; k < rows.length; k++) {
        var row = rows[k];
        var f = frontierAt(state.plan.rows[k], state.openingEnd, elapsed);
        var target = f > 0 ? Math.min(GRID_COLS, Math.floor(f + 1e-9)) : 0;
        setRowLitCount(row, target, noHot);
        var rp = f / GRID_COLS;
        rowProgress[k] = rp;
        setRowHead(row, rp);
      }
      setParticles(rowProgress);
    }
    function paintRunning(noHot) {
      var rowProgress = [];
      for (var k = 0; k < rows.length; k++) {
        var row = rows[k];
        setRowLitCount(row, litCountForRow(row, state.shown), noHot);
        var rp = row.litCount / GRID_COLS;
        rowProgress[k] = rp;
        setRowHead(row, rp);
      }
      setParticles(rowProgress);
    }
    function applyThresholds() {
      for (var k = 0; k < rows.length; k++) {
        var row = rows[k];
        var th = state.thresholds[k];
        for (var c = 0; c < row.cells.length; c++) row.cells[c].threshold = th[c];
      }
    }
    function closeOpening() {
      var frontiers = [];
      for (var k = 0; k < GRID_ROWS; k++) {
        frontiers.push(frontierAt(state.plan.rows[k], state.openingEnd, state.openingEnd));
      }
      state.thresholds = postOpeningPlan(frontiers, state.shown, Math.random);
      applyThresholds();
      state.plan = null;
      state.phase = 'running';
    }
    function tick(now) {
      state.raf = 0;
      if (state.phase !== 'opening' && state.phase !== 'running') return;
      var dt = Math.min(80, Math.max(0, now - state.lastFrame));
      state.lastFrame = now;
      if (dt > 0) state.shown += (state.target - state.shown) * (1 - Math.exp(-dt / PROGRESS_TAU));
      if (Math.abs(state.target - state.shown) < SNAP) state.shown = state.target;
      var elapsed = Math.max(0, now - state.startTime);
      if (state.phase === 'opening') {
        if (elapsed >= state.openingEnd) {
          closeOpening();
        } else {
          paintOpening(elapsed, false);
          schedule();
          return;
        }
      }
      paintRunning(false);
      if (Math.abs(state.target - state.shown) >= SNAP) schedule();
    }

    function begin(now) {
      if (state.phase === 'opening' || state.phase === 'running' || state.phase === 'complete') return;
      if (prefersReducedMotion()) {
        state.plan = null;
        state.thresholds = linearWallThresholds();
        applyThresholds();
        state.phase = 'running';
        state.shown = state.target;
        setAnimating(false);
        paintRunning(true);
        return;
      }
      state.plan = openingPlan(Math.random);
      state.thresholds = null;
      state.openingEnd = state.plan.openingEnd;
      state.startTime = now;
      state.phase = 'opening';
      setAnimating(true);
      ensureLoop();
    }

    function setTarget(progress, now) {
      state.target = clamp01(progress);
      if (prefersReducedMotion()) {
        if (state.phase === 'running') {
          state.shown = state.target;
          paintRunning(true);
        }
        return;
      }
      if (state.phase === 'opening' || state.phase === 'running') ensureLoop();
    }

    function complete(now) {
      if (state.phase === 'complete') return;
      stopLoop();
      state.phase = 'complete';
      state.shown = 1;
      state.target = 1;
      setAnimating(false);
      for (var k = 0; k < rows.length; k++) {
        var cells = rows[k].cells;
        rows[k].litCount = GRID_COLS;
        for (var c = 0; c < cells.length; c++) {
          var cell = cells[c];
          if (!cell.lit) {
            cell.lit = true;
            cell.el.classList.add('lit');
          }
          cell.el.classList.remove('hot');
        }
      }
      hideChrome();
    }

    function halt() {
      if (state.phase === 'complete') return;
      stopLoop();
      state.phase = 'halted';
      setAnimating(false);
      for (var k = 0; k < rows.length; k++) {
        var cells = rows[k].cells;
        for (var c = 0; c < cells.length; c++) {
          if (cells[c].el.classList.contains('hot')) cells[c].el.classList.remove('hot');
        }
      }
      hideChrome();
    }

    function destroy() {
      stopLoop();
      state.phase = 'halted';
      setAnimating(false);
    }

    return {
      begin: begin,
      setTarget: setTarget,
      complete: complete,
      halt: halt,
      destroy: destroy
    };
  }

  function createCard(id) {
    var el = document.createElement('article');
    el.className = 'transfer';
    el.dataset.id = id;
    el.innerHTML = wallMarkup();
    return el;
  }

  function createTransferList(container, options) {
    options = options || {};
    var onCancel = typeof options.onCancel === 'function' ? options.onCancel : function () {};
    var onSave = typeof options.onSave === 'function' ? options.onSave : function () {};
    var vibrate = typeof options.vibrate === 'function' ? options.vibrate : null;
    var selfLabel = options.selfLabel || 'This device';
    var emptyText = options.emptyText || 'No transfers yet.';
    var formatBytes = typeof options.formatBytes === 'function' ? options.formatBytes : defaultFormatBytes;
    var formatSpeed = typeof options.formatSpeed === 'function' ? options.formatSpeed : defaultFormatSpeed;

    container.innerHTML = '';
    var empty = document.createElement('div');
    empty.className = 'transfer-empty';
    empty.textContent = emptyText;
    container.appendChild(empty);

    var cards = new Map();

    container.addEventListener('click', function (event) {
      var target = event.target instanceof Element ? event.target : null;
      if (!target) return;
      var card = target.closest('.transfer');
      if (!card || !container.contains(card)) return;
      var id = card.dataset.id;
      if (target.closest('[data-cancel]')) {
        event.preventDefault();
        onCancel(id);
      } else if (target.closest('[data-save]')) {
        event.preventDefault();
        onSave(id);
      }
    });

    function updateCard(card, a) {
      var el = card.el;
      var wall = card.wall;
      var status = a.status || 'offered';
      var direction = a.direction === 'in' ? 'in' : 'out';
      var p = status === 'complete' ? 1 : progressOf(a.bytes, a.size);
      el.dataset.status = status;
      el.dataset.direction = direction;

      var peer = a.peer || {};
      var peerName = peer.name || 'Device';
      var peerIp = peer.ip || '';
      var fromName = direction === 'out' ? selfLabel : peerName;
      var toName = direction === 'out' ? peerName : selfLabel;

      setText(el.querySelector('.transfer__file'), a.fileName || 'File');
      setText(el.querySelector('.transfer__size'), formatBytes(a.size || 0));
      setText(el.querySelector('.transfer__route'), fromName + ' → ' + toName + (peerIp ? ' · ' + peerIp : ''));
      var label = statusLabel(status, direction);
      setText(el.querySelector('.transfer__status'), label);

      var bytes = status === 'complete' ? a.size : (Number(a.bytes) || 0);
      var pct = status === 'complete' ? 100 : Math.round(p * 100);
      setText(el.querySelector('.transfer__pct'), pct + '%');
      setText(el.querySelector('.transfer__bytes'), formatBytes(bytes) + ' / ' + formatBytes(a.size || 0));

      var active = isActiveStatus(status);
      var speedText = '—';
      var etaText = '';
      if ((status === 'transferring' || status === 'complete') && a.startedAt && bytes > 0) {
        speedText = formatSpeed(bytes, a.startedAt);
        var elapsed = Math.max((Date.now() - a.startedAt) / 1000, 0.001);
        var bps = bytes / elapsed;
        if (status === 'transferring' && a.size > bytes) {
          etaText = formatEta(a.size - bytes, bps) + ' left';
        }
      } else if (active && status !== 'needs-tap') {
        speedText = 'waiting';
      }
      setText(el.querySelector('.transfer__speed'), speedText);
      setText(el.querySelector('.transfer__eta'), etaText);

      var errEl = el.querySelector('.transfer__error');
      var reason = (status === 'failed' || status === 'cancelled') && a.error ? String(a.error) : '';
      if (errEl.textContent !== reason) errEl.textContent = reason;
      errEl.hidden = !reason;

      var cancelBtn = el.querySelector('[data-cancel]');
      var saveBtn = el.querySelector('[data-save]');
      cancelBtn.hidden = !active;
      saveBtn.hidden = status !== 'needs-tap';
      el.querySelector('.transfer__actions').hidden = cancelBtn.hidden && saveBtn.hidden;

      var wallEl = el.querySelector('.transfer__wall');
      wallEl.setAttribute('aria-valuenow', String(pct));
      wallEl.setAttribute('aria-valuetext', label + ', ' + pct + '%');

      var wallNow = nowMs();
      if (status === 'complete') {
        wall.complete(wallNow);
        if (!el.classList.contains('is-landed')) {
          el.classList.add('is-landed');
          if (vibrate) { try { vibrate(12); } catch (e) {} }
        }
      } else if (status === 'transferring') {
        wall.setTarget(p, wallNow);
        wall.begin(wallNow);
      } else if (status === 'failed' || status === 'cancelled' || status === 'rejected' || status === 'needs-tap') {
        wall.halt();
      } else {
        wall.setTarget(p, wallNow);
      }
    }

    function sync(activities) {
      var list = Array.isArray(activities) ? activities : Array.from(activities || []);
      var seen = new Set();
      for (var i = 0; i < list.length; i++) {
        var a = list[i];
        if (!a || !a.id) continue;
        seen.add(a.id);
        var card = cards.get(a.id);
        if (!card) {
          var el = createCard(a.id);
          var firstCard = container.querySelector('.transfer');
          container.insertBefore(el, firstCard || empty);
          card = { el: el, wall: createWall(el) };
          cards.set(a.id, card);
        }
        updateCard(card, a);
      }
      cards.forEach(function (card, id) {
        if (!seen.has(id)) {
          card.wall.destroy();
          card.el.remove();
          cards.delete(id);
        }
      });
      empty.hidden = seen.size > 0;
    }

    function clear() {
      cards.forEach(function (card) { card.wall.destroy(); card.el.remove(); });
      cards.clear();
      empty.hidden = false;
    }

    return { sync: sync, clear: clear };
  }

  return {
    clamp01: clamp01,
    progressOf: progressOf,
    statusLabel: statusLabel,
    formatEta: formatEta,
    isActiveStatus: isActiveStatus,
    isTerminalStatus: isTerminalStatus,
    isChromeAndroid: isChromeAndroid,
    isMobileUA: isMobileUA,
    mobileHelperMode: mobileHelperMode,
    createTransferList: createTransferList,
    GRID_COLS: GRID_COLS,
    GRID_ROWS: GRID_ROWS,
    OPENING_MS: OPENING_MS,
    openingPlan: openingPlan,
    frontierAt: frontierAt,
    postOpeningPlan: postOpeningPlan,
    linearWallThresholds: linearWallThresholds
  };
});

(() => {
  'use strict';

  const state = {
    token: localStorage.getItem('dsthost_token') || '',
    user: null,
    page: 'dashboard',
    publicFromApp: false,
    publicUrl: location.origin,
    health: null,
    status: null,
    updates: null,
    users: [],
    peers: [],
    world: null,
    backups: [],
    configFile: 'cluster',
    configContent: '',
    logs: '',
    consoleOutput: '',
    peerConfig: null,
    peerStatus: '',
    join: null,
    registrationOpen: true,
    hostingTab: 'settings',
    hostingView: 'picker',
    hostingStatus: null,
    hostingWorld: null,
    hostingNewWorld: false,
    hostingSchema: null,
    hosting: null,
    hostingPresets: [],
    hostingWorlds: [],
    hostingBackups: [],
    availableMods: [],
    rollbackInfo: null,
  };

  const $ = (id) => document.getElementById(id);
  const content = () => $('page-content');
  const esc = (v) => String(v ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const randomPassword = (len = 12) => {
    const alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789';
    const bytes = crypto.getRandomValues(new Uint8Array(len));
    let out = '';
    for (let i = 0; i < len; i++) out += alphabet[bytes[i] % alphabet.length];
    return out;
  };
  function bindPasswordTools(root) {
    root.querySelectorAll('[data-randomize-password]').forEach((btn) => {
      btn.onclick = () => {
        const input = document.getElementById(btn.dataset.randomizePassword);
        if (!input) return;
        input.value = randomPassword();
        input.dispatchEvent(new Event('input', { bubbles: true }));
        input.focus();
        input.select();
      };
    });
    root.querySelectorAll('[data-copy-password]').forEach((btn) => {
      btn.onclick = () => {
        const input = document.getElementById(btn.dataset.copyPassword);
        if (input) copyText(input.value || '');
      };
    });
  }
  const fmtBytes = (n) => {
    if (n === null || n === undefined) return '—';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    let v = Number(n), i = 0;
    while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
    return `${v.toFixed(i === 0 ? 0 : 1)} ${units[i]}`;
  };
  const fmtDate = (iso) => {
    if (!iso) return '—';
    const d = new Date(iso);
    return Number.isNaN(d.getTime()) ? iso : d.toLocaleString();
  };
  const initial = (name) => (String(name || '?').trim()[0] || '?').toUpperCase();
  const icon = (paths) => `<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">${paths.map((p) => `<path d="${p}"/>`).join('')}</svg>`;
  const badge = (text, tone = '') => `<span class="badge ${tone}"><span class="dot"></span>${esc(text)}</span>`;
  const kv = (k, v) => `<div class="kv"><span class="k">${k}</span><span class="v">${v}</span></div>`;
  const loadingHtml = '<div class="row small muted"><span class="spinner"></span> Loading…</div>';
  const errorHtml = (msg) => `<div class="callout danger"><div>${esc(msg)}</div></div>`;

  function toast(msg, isError = false) {
    const t = $('toast');
    t.textContent = msg;
    t.className = `toast ${isError ? 'error' : 'ok'}`;
    clearTimeout(toast._timer);
    toast._timer = setTimeout(() => { t.className = 'toast hidden'; }, 4500);
  }

  async function api(path, options = {}) {
    const headers = Object.assign({}, options.headers || {});
    if (state.token) headers.Authorization = `Bearer ${state.token}`;
    let body = options.body;
    if (body !== undefined && !(body instanceof FormData) && typeof body !== 'string') {
      headers['Content-Type'] = 'application/json';
      body = JSON.stringify(body);
    }
    const res = await fetch(path, { method: options.method || 'GET', headers, body });
    const text = await res.text();
    let data = null;
    if (text) {
      try { data = JSON.parse(text); } catch { data = text; }
    }
    if (!res.ok) {
      const message = (data && (data.error || data.message)) || (typeof data === 'string' && data) || `HTTP ${res.status}`;
      const err = new Error(message);
      err.status = res.status;
      if (res.status === 401 && state.token && path !== '/api/auth/login') {
        state.token = '';
        state.user = null;
        localStorage.removeItem('dsthost_token');
        showLogin();
      }
      throw err;
    }
    return data;
  }

  async function publicApi(path) {
    const res = await fetch(path);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    return res.json();
  }

  async function apiText(path) {
    const res = await fetch(path, { headers: state.token ? { Authorization: `Bearer ${state.token}` } : {} });
    const text = await res.text();
    if (!res.ok) throw new Error(text || `HTTP ${res.status}`);
    return text;
  }

  async function downloadAuth(path, filename) {
    const res = await fetch(path, { headers: { Authorization: `Bearer ${state.token}` } });
    if (!res.ok) {
      let msg = `HTTP ${res.status}`;
      try { const j = await res.json(); msg = j.error || msg; } catch { /* ignore */ }
      throw new Error(msg);
    }
    const blob = await res.blob();
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url; a.download = filename;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 5000);
  }

  function copyText(text) {
    if (navigator.clipboard && window.isSecureContext) {
      navigator.clipboard.writeText(text).then(() => toast('Copied to clipboard.')).catch(() => fallbackCopy(text));
    } else fallbackCopy(text);
  }
  function fallbackCopy(text) {
    const ta = document.createElement('textarea');
    ta.value = text; ta.style.position = 'fixed'; ta.style.opacity = '0';
    document.body.appendChild(ta); ta.select();
    try { document.execCommand('copy'); toast('Copied to clipboard.'); } catch { toast('Copy failed.', true); }
    ta.remove();
  }

  // ---------- Views ----------
  function hideViews() {
    ['boot-view', 'login-view', 'public-view', 'app-view'].forEach((id) => $(id).classList.add('hidden'));
  }
  function isOwner() {
    return state.user && state.user.role === 'mod' && state.user.isOwner && state.user.status === 'approved';
  }
  function isStaff() {
    return state.user && state.user.role === 'mod' && state.user.status === 'approved';
  }

  async function refreshClientDownload() {
    try {
      const info = await publicApi('/api/public/client/info');
      const text = info.available
        ? `${info.fileName} / ${fmtBytes(info.sizeBytes)} / Windows x64`
        : 'Player app is not uploaded on this server yet.';
      const loginInfo = $('login-client-info');
      if (loginInfo) loginInfo.textContent = text;
      const links = [$('login-client-download'), $('public-client-download')].filter(Boolean);
      links.forEach((link) => {
        if (info.available) {
          link.href = info.downloadUrl || '/api/public/client/download';
          link.classList.remove('disabled');
          link.removeAttribute('aria-disabled');
        } else {
          link.href = '#';
          link.classList.add('disabled');
          link.setAttribute('aria-disabled', 'true');
        }
      });
    } catch { /* keep static login download link */ }
  }

  async function showLogin() {
    hideViews();
    $('login-view').classList.remove('hidden');
    $('login-user').focus();
    void refreshClientDownload();
    try {
      const h = await publicApi('/api/health');
      state.health = h;
      state.publicUrl = h.publicUrl || location.origin;
      $('login-server-info').textContent = `${location.host} / panel v${h.version}${h.mock ? ' (mock)' : ''}`;
    } catch {
      $('login-server-info').textContent = `${location.host} / server unreachable`;
    }
  }

  async function showPublic(fromApp = false) {
    hideViews();
    state.publicFromApp = fromApp && isStaff();
    $('public-view').classList.remove('hidden');
    const btn = $('public-auth-btn');
    btn.textContent = state.publicFromApp ? 'Back to panel' : (isStaff() ? 'Staff panel' : 'Staff sign in');
    btn.classList.toggle('primary', !state.publicFromApp && !isStaff());
    await loadPublic();
  }

  async function loadPublic() {
    try {
      void refreshClientDownload();
      const [health, mods] = await Promise.all([publicApi('/api/health'), publicApi('/api/public/mods')]);
      state.health = health;
      state.publicUrl = health.publicUrl || location.origin;
      $('public-health').className = `badge ${health.gameServerActive ? 'ok' : 'warn'}`;
      $('public-health').textContent = health.gameServerActive ? 'Server online' : 'Server offline';
      $('public-cluster').textContent = `Cluster ${health.clusterName}`;
      $('public-mode').textContent = `Mode ${health.mode}`;
      $('public-version').textContent = `Panel v${health.version}${health.mock ? ' / mock' : ''}`;
      $('public-mod-count').textContent = `${mods.length} mod${mods.length === 1 ? '' : 's'}`;
      const list = $('public-mods');
      if (!mods.length) {
        list.innerHTML = '<div class="small muted">No mods uploaded yet.</div>';
      } else {
        list.innerHTML = mods.map((m) => `
          <div class="list-item ${m.enabled ? 'highlight' : ''}">
            <div style="min-width:0">
              <div class="title">${esc(m.name)} ${m.enabled ? badge('Server enabled', 'ok') : badge('Not enabled', '')}</div>
              <div class="meta">${fmtBytes(m.sizeBytes)} / SHA-256 <span class="mono">${esc(m.sha256.slice(0, 16))}…</span></div>
            </div>
            <div class="right"><a class="btn ghost sm" href="/api/public/mods/${encodeURIComponent(m.name)}/download">Download</a></div>
          </div>`).join('');
      }
    } catch (e) {
      $('public-health').className = 'badge danger';
      $('public-health').textContent = `Panel unreachable: ${e.message}`;
      $('public-mods').innerHTML = errorHtml(e.message);
    }
  }

  function showApp() {
    hideViews();
    $('app-view').classList.remove('hidden');
    $('side-panel-host').textContent = location.host;
    $('side-username').textContent = state.user.username;
    $('side-role').textContent = state.user.isOwner ? 'Main mod' : state.user.role === 'mod' ? 'Mod' : state.user.role;
    const peersNav = document.querySelector('#app-view .nav-item[data-page="peers"]');
    if (peersNav) peersNav.classList.toggle('hidden', !isOwner());
    $('side-avatar').textContent = initial(state.user.username);
    $('head-avatar').textContent = initial(state.user.username);
    refreshPendingCount();
    navigate('dashboard');
  }

  function updateSidebarServer(s) {
    $('side-cluster').textContent = s.clusterName || '—';
    const active = s.master && s.master.active;
    $('side-server-badge').className = `badge ${active ? 'ok' : 'warn'}`;
    $('side-server-badge').innerHTML = `<span class="dot"></span>${active ? 'Online' : 'Stopped'}`;
    const hb = $('head-server-badge');
    hb.className = `badge ${active ? 'ok' : 'warn'}`;
    hb.innerHTML = `<span class="dot"></span>${active ? 'Server running' : 'Server stopped'}`;
  }

  function setPendingCount(n) {
    const pc = $('pending-count');
    const hp = $('head-pending');
    pc.textContent = String(n);
    pc.classList.toggle('hidden', n === 0);
    hp.classList.toggle('hidden', n === 0);
    $('head-pending-text').textContent = `${n} pending`;
  }

  async function refreshPendingCount() {
    if (!isStaff()) { setPendingCount(0); return; }
    try {
      const users = await api('/api/users');
      state.users = users;
      setPendingCount(users.filter((u) => u.status === 'pending').length);
    } catch { /* ignore */ }
  }

  // ---------- Navigation ----------
  const pageTitles = {
    dashboard: ['Panel / Dashboard', 'Dashboard'],
    hosting: ['Panel / Hosting', 'Worlds'],
    users: ['Panel / Community', 'Users & approvals'],
    peers: ['Panel / Network', 'WireGuard peers'],
    console: ['Panel / Operations', 'Console & Logs'],
    commands: ['Panel / Help', 'Commands & Help'],
    backups: ['Panel / Safety', 'Backups'],
  };

  async function navigate(page) {
    if (page === 'public') { await showPublic(true); return; }
    state.page = page;
    if (page === 'hosting') { state.hostingView = 'picker'; state.hostingNewWorld = false; state.hosting = null; }
    document.querySelectorAll('#app-view .nav-item[data-page]').forEach((n) => n.classList.toggle('active', n.dataset.page === page));
    const meta = pageTitles[page] || ['Panel', page];
    $('page-crumb').textContent = meta[0];
    $('page-title').textContent = meta[1];
    content().innerHTML = loadingHtml;
    try {
      if (page === 'dashboard') await renderDashboard();
      else if (page === 'hosting') await renderHosting();
      else if (page === 'users') await renderUsers();
      else if (page === 'peers') await renderPeers();
      else if (page === 'console') await renderConsole();
      else if (page === 'commands') await renderCommands();
      else if (page === 'backups') await renderBackups();
    } catch (e) {
      content().innerHTML = `<div class="card">${errorHtml(e.message)}<div class="row mt14"><button class="btn primary" id="btn-page-retry">Retry</button></div></div>`;
      const retry = $('btn-page-retry');
      if (retry) retry.onclick = () => { navigate(page); };
    }
  }

  // ---------- Dashboard ----------
  async function loadStatus() {
    if (!state.token || !isStaff()) return;
    try {
      const s = await api('/api/status');
      state.status = s;
      updateSidebarServer(s);
      const peersNav = document.querySelector('#app-view .nav-item[data-page="peers"]');
      if (peersNav) peersNav.classList.toggle('hidden', !isOwner() || String(s.mode || '').toLowerCase() === 'online');
      if (state.page === 'dashboard') await renderDashboard(true);
    } catch { /* api() handles auth */ }
  }

  async function loadJoinInfo() {
    try { state.join = await api('/api/join'); } catch { state.join = null; }
  }

  async function renderDashboard(quiet = false) {
    if (!quiet) { try { state.status = await api('/api/status'); updateSidebarServer(state.status); } catch (e) { content().innerHTML = errorHtml(e.message); return; } }
    const s = state.status;
    if (!s) return;
    let updates = state.updates;
    if (!quiet) {
      try { updates = await api('/api/updates'); state.updates = updates; } catch { updates = null; }
    }
    if (!quiet) {
      try { state.clusterSettings = await api('/api/cluster/settings'); } catch { state.clusterSettings = null; }
    }
    await loadJoinInfo();
    const mode = String(s.mode || '').toLowerCase();
    const settings = state.clusterSettings || {};
    const serverName = settings.serverName || s.clusterName || '';
    const tokenPresent = Boolean(settings.tokenPresent);
    const peersNav = document.querySelector('#app-view .nav-item[data-page="peers"]');
    if (peersNav) peersNav.classList.toggle('hidden', !isOwner() || mode === 'online');
    const m = s.metrics || {};
    const active = s.master && s.master.active;
    const cavesActive = s.caves && s.caves.active;
    const portRows = (s.ports || []).map((p) => kv(`${esc(p.protocol.toUpperCase())} <span class="mono">${p.port}</span>`, badge(p.listening ? 'Listening' : 'Not listening', p.listening ? 'ok' : 'warn'))).join('');
    const statusBadge = active ? badge('All systems running', 'ok') : badge('Shards stopped', 'warn');
    const updatesBadge = !updates
      ? badge('Not checked', 'info')
      : !updates.steamCmdAvailable
        ? badge('Unavailable', 'warn')
        : updates.updateAvailable
          ? badge('Update available', 'warn')
          : badge('Up to date', 'ok');
    if (quiet) {
      const tag = document.activeElement && document.activeElement.tagName;
      if (tag === 'SELECT' || tag === 'INPUT' || tag === 'TEXTAREA') return;
    }
    content().innerHTML = `
      <div class="grid cols-4">
        <div class="stat"><div class="label">Master shard</div><div class="value ${active ? 'tone-good' : 'tone-danger'}">${active ? 'Running' : 'Stopped'}</div><div class="sub">${esc(s.master.state)}/${esc(s.master.subState)}${s.master.mainPid ? ` / PID ${s.master.mainPid}` : ''}</div></div>
        <div class="stat"><div class="label">Caves shard</div><div class="value ${!s.cavesEnabled ? 'tone-muted' : cavesActive ? 'tone-good' : 'tone-warn'}">${s.cavesEnabled ? (cavesActive ? 'Running' : 'Stopped') : 'Disabled'}</div><div class="sub">${s.cavesEnabled ? `${esc(s.caves.state)}/${esc(s.caves.subState)}${s.caves.mainPid ? ` / PID ${s.caves.mainPid}` : ''}` : 'Master only'}</div></div>
        <div class="stat"><div class="label">Mode</div><div class="value" style="text-transform:capitalize">${esc(s.mode)}</div><div class="sub">${mode === 'offline' ? 'Offline LAN / WireGuard' : 'Online Klei / Steam'}</div></div>
        <div class="stat"><div class="label">Cluster</div><div class="value" style="font-size:18px">${esc(s.clusterName)}</div><div class="sub">${badge('Panel v' + s.panelVersion, 'info')} ${s.mock ? badge('MOCK', 'gold') : ''}</div></div>
      </div>
      <div class="panel-grid-2 mt14">
        <div class="card">
          <div class="card-head"><div><h2>Server control</h2><div class="sub">Master + Caves are managed as systemd services.</div></div>${statusBadge}</div>
          <div class="row wrap">
            <button class="btn danger" data-server-action="stop">Stop</button>
            <button class="btn warn" data-server-action="restart">Restart</button>
            <button class="btn good" data-server-action="start">Start</button>
            <button class="btn ghost" id="btn-dashboard-refresh">Check status</button>
            <button class="btn ghost" id="btn-dash-public">Public page</button>
          </div>
          <div class="divider"></div>
          <div class="row between wrap">
            <div>
              <div class="small muted">Server mode</div>
              <div class="tiny faint">${mode === 'online' ? 'Online: direct join, WireGuard is disabled.' : 'Offline: LAN-only with WireGuard tunnel.'}</div>
            </div>
            <label class="switch" title="Switch Online / Offline mode">
              <input type="checkbox" id="mode-switch" ${mode === 'online' ? 'checked' : ''} />
              <span class="switch-track"></span>
              <span class="switch-label">${mode === 'online' ? 'Online' : 'Offline'}</span>
            </label>
          </div>
          ${mode === 'online' && state.join ? `
          <div class="divider"></div>
          <div class="small muted">Online direct join (approved players see this in the Player app)</div>
          <div class="row between wrap mt6">
            <span class="mono">${esc(state.join.connectHost)}:${esc(state.join.port)}</span>
            <span class="row gap6">${badge('Password', 'info')}<span class="mono">${esc(state.join.password || '—')}</span></span>
          </div>
          <div class="tiny faint mt6">No WireGuard or tunnel is needed in online mode. The server is listed under ${esc(state.join.clusterName)} when Klei/Steam are reachable.</div>` : ''}
          <div class="divider"></div>
          <div class="section-title">Server identity &amp; Klei token</div>
          <div class="field">
            <label class="small muted">Server list name</label>
            <div class="row mt6">
              <input class="input" id="server-name-input" value="${esc(serverName)}" maxlength="80" />
              <button class="btn ghost sm" id="btn-save-name">Save name</button>
            </div>
          </div>
          <div class="field mt10">
            <label class="small muted">Klei cluster token ${badge(tokenPresent ? 'Present' : 'Missing', tokenPresent ? 'ok' : 'warn')}</label>
            <div class="row mt6">
              <input class="input mono" id="token-input" aria-label="Klei cluster token" type="password" autocomplete="off" placeholder="Paste only the token (pds-g^KU_...)" />
              <button class="btn ghost sm" id="btn-save-token">Save token</button>
            </div>
            <div class="tiny faint mt6">Saved on the VPS only and never shown again. Online mode requires a token; offline mode does not.</div>
          </div>
        </div>
        <div class="card">
          <div class="card-head"><div><h2>Updates</h2><div class="sub">Panel payload updates come from the Admin app; DST updates use SteamCMD.</div></div>${updatesBadge}</div>
          ${kv('Panel component', `<span>v${esc(s.panelVersion)} <span class="muted">(bundled payload)</span></span>`)}
          ${kv('DST dedicated server', `<span class="mono">${esc((updates && updates.installedBuildId) || s.dstVersion || 'unknown')}</span>`)}
          ${updates ? kv('Latest DST build', `<span class="mono">${esc(updates.latestBuildId || 'unknown')}</span>`) : ''}
          ${kv('SteamCMD', updates ? badge(updates.steamCmdAvailable ? 'available' : 'missing', updates.steamCmdAvailable ? 'ok' : 'warn') : '<span class="muted">not checked</span>')}
          <div class="row wrap mt14">
            ${updates && updates.updateAvailable ? '<button class="btn warn" id="btn-update-dst">Update DST server</button>' : ''}
            <button class="btn ${updates && updates.updateAvailable ? 'ghost' : 'primary'}" id="btn-check-updates">Check updates</button>
          </div>
          ${updates && updates.notes ? `<div class="callout info mt14"><div>${esc(updates.notes)}</div></div>` : ''}
        </div>
      </div>
      <div class="panel-grid-2 mt14">
        <div class="card">
          <div class="card-head"><div><h2>Ports &amp; health</h2><div class="sub">Checked every 10 seconds from the panel.</div></div>${badge(`${(s.ports || []).length} checks`, 'info')}</div>
          ${portRows || '<div class="small muted">No port information.</div>'}
          ${s.lastLogLine ? `<div class="tiny muted mt10 mono-break">${esc(s.lastLogLine)}</div>` : ''}
        </div>
        <div class="card">
          <div class="card-head"><div><h2>Resources</h2><div class="sub">Live from /proc on the VPS.</div></div><span class="muted small">load ${(m.load1 ?? 0).toFixed(2)}</span></div>
          <div class="small muted">CPU <span class="metric-value">${Math.round(m.cpuPercent || 0)}%</span></div>
          <div class="bar-track mt6"><span style="width:${Math.min(100, Math.max(2, m.cpuPercent || 0))}%"></span></div>
          <div class="small muted mt14">RAM <span class="metric-value">${m.memoryUsedMb || 0} / ${m.memoryTotalMb || 0} MB</span></div>
          <div class="bar-track mt6"><span style="width:${m.memoryTotalMb ? Math.min(100, Math.round((m.memoryUsedMb / m.memoryTotalMb) * 100)) : 2}%"></span></div>
          <div class="small muted mt14">Disk <span class="metric-value">${m.diskUsedGb || 0} / ${m.diskTotalGb || 0} GB</span></div>
          <div class="bar-track mt6"><span style="width:${m.diskTotalGb ? Math.min(100, Math.round((m.diskUsedGb / m.diskTotalGb) * 100)) : 2}%"></span></div>
          ${(s.notes || []).length ? `<div class="callout info mt14" style="padding:8px 10px"><div>${s.notes.map(esc).join('<br>')}</div></div>` : ''}
        </div>
      </div>`;

    content().querySelectorAll('[data-server-action]').forEach((btn) => {
      btn.onclick = async () => {
        const action = btn.dataset.serverAction;
        try {
          const r = await api(`/api/server/${action}`, { method: 'POST' });
          toast(r.output || `${action} requested`, !r.success);
          await loadStatus();
        } catch (e) { toast(e.message, true); }
      };
    });
    const refresh = $('btn-dashboard-refresh');
    if (refresh) refresh.onclick = () => { loadStatus(); };
    const pub = $('btn-dash-public');
    if (pub) pub.onclick = () => { showPublic(true); };
    const modeSwitch = $('mode-switch');
    if (modeSwitch) modeSwitch.onchange = async () => {
      const target = modeSwitch.checked ? 'online' : 'offline';
      modeSwitch.disabled = true;
      try {
        const r = await api('/api/server/mode', { method: 'POST', body: { mode: target } });
        toast(r.output || 'Mode updated', !r.success);
      } catch (e) { toast(e.message, true); }
      await renderDashboard();
    };
    const saveName = $('btn-save-name');
    if (saveName) saveName.onclick = async () => {
      const name = ($('server-name-input') && $('server-name-input').value || '').trim();
      if (!name) { toast('Enter a server list name.', true); return; }
      try {
        const r = await api('/api/cluster/name', { method: 'POST', body: { name } });
        toast(r.output || 'Server name saved.', !r.success);
        await renderDashboard();
      } catch (e) { toast(e.message, true); }
    };
    const saveToken = $('btn-save-token');
    if (saveToken) saveToken.onclick = async () => {
      const token = ($('token-input') && $('token-input').value || '').trim();
      if (!token) { toast('Paste the Klei cluster token first.', true); return; }
      if (/c_connect/i.test(token)) { toast('That is a c_connect command, not a Klei token. Paste only pds-g^KU_...', true); return; }
      try {
        const r = await api('/api/cluster/token', { method: 'POST', body: { token } });
        toast(r.output || 'Klei token saved.', !r.success);
        if (r.success && $('token-input')) $('token-input').value = '';
        await renderDashboard();
      } catch (e) { toast(e.message, true); }
    };
    const check = $('btn-check-updates');
    if (check) check.onclick = async () => {
      check.disabled = true;
      try {
        const info = await api('/api/updates?force=1');
        state.updates = info;
        await renderDashboard(true);
        if (!info.steamCmdAvailable) toast(info.notes || 'SteamCMD is not installed on the VPS.', true);
        else if (info.updateAvailable) toast(`DST update available: build ${info.installedBuildId || 'unknown'} → ${info.latestBuildId || 'unknown'}.`);
        else toast(info.notes || 'DST server is up to date.');
      } catch (e) {
        check.disabled = false;
        toast(e.message, true);
      }
    };
    const upd = $('btn-update-dst');
    if (upd) upd.onclick = async () => {
      if (!confirm('Update DST dedicated server via SteamCMD? Running shards are stopped and restarted.')) return;
      upd.disabled = true;
      try {
        const r = await api('/api/server/update', { method: 'POST' });
        try { state.updates = await api('/api/updates'); } catch { /* keep last known */ }
        await loadStatus();
        toast(r.success ? 'DST server updated.' : (r.error || r.output || 'Update failed'), !r.success);
      } catch (e) {
        try { state.updates = await api('/api/updates'); } catch { /* keep last known */ }
        await loadStatus();
        toast(e.message, true);
      }
    };
  }

  // ---------- Users ----------
  async function renderUsers() {
    const [users, cfg, presence] = await Promise.all([
      api('/api/users'),
      api('/api/auth/config'),
      api('/api/presence').catch(() => []),
    ]);
    const peers = isOwner() ? await api('/api/peers').catch(() => []) : [];
    const onlineMode = String((state.status && state.status.mode) || '').toLowerCase() === 'online';
    state.users = users;
    state.registrationOpen = cfg.open;
    state.peers = peers;
    state.presence = presence;
    const pending = users.filter((u) => u.status === 'pending');
    const accounts = users.filter((u) => u.status !== 'pending');
    setPendingCount(pending.length);
    const peerByUser = new Map();
    peers.forEach((p) => { if (p.userId) peerByUser.set(p.userId, p); });
    const presenceByUser = new Map();
    presence.forEach((p) => presenceByUser.set(p.userId, p));
    const roleLabel = (r) => r === 'mod' ? 'Mod' : 'Player';
    const canManageTarget = (u) => u.id !== state.user.id && !u.isOwner;
    const canChangeRole = (u) => u.id !== state.user.id && !u.isOwner;
    const presenceCell = (u) => {
      const p = presenceByUser.get(u.id);
      if (!p || !p.lastSeen) return '<span class="faint">Not seen</span>';
      const bits = [];
      if (p.appOpen) bits.push('<span class="badge ok">App open</span>'); else bits.push(`<span class="badge">${esc(fmtDate(p.lastSeen))}</span>`);
      if (p.appOpen && p.ip) bits.push(`<div class="tiny mono">${esc(p.ip)}</div>`);
      if (p.appOpen && p.localIp && p.localIp !== p.ip) bits.push(`<div class="tiny faint mono">local ${esc(p.localIp)}</div>`);
      if (p.wireGuardIp) bits.push(`<div class="tiny faint mono">WG ${esc(p.wireGuardIp)}</div>`);
      if (p.appOpen && (p.dstRunning || p.steamPlaying)) bits.push(`<div class="tiny">${esc(p.steamPlaying || "Don't Starve Together")}</div>`);
      return bits.join('');
    };

    const pendingHtml = pending.length ? pending.map((u) => `
      <div class="list-item highlight">
        <div class="avatar">${esc(initial(u.username))}</div>
        <div style="min-width:0">
          <div class="title">${esc(u.username)}</div>
          <div class="meta">registered ${esc(fmtDate(u.createdAt))} / player app / waiting for review</div>
        </div>
        <div class="right">
          <button class="btn primary sm" data-approve="${u.id}">Approve</button>
          <button class="btn ghost sm" data-deny="${u.id}">Deny</button>
        </div>
      </div>`).join('') : '<div class="small muted">No pending registrations.</div>';

    const accountRows = accounts.map((u) => {
      const peer = peerByUser.get(u.id);
      const statusTone = u.status === 'approved' ? 'ok' : u.status === 'disabled' ? 'danger' : 'pending';
      const roleSelect = canChangeRole(u)
        ? `<select class="input" data-role-user="${u.id}" style="min-width:120px"><option value="user" ${u.role === 'user' ? 'selected' : ''}>Player</option><option value="mod" ${u.role === 'mod' ? 'selected' : ''}>Mod</option></select>`
        : `<span class="badge ${u.role === 'mod' ? 'info' : ''}">${u.isOwner ? 'Main mod' : roleLabel(u.role)}</span>`;
      return `<tr>
        <td><div class="row"><div class="avatar sm">${esc(initial(u.username))}</div><div><b>${esc(u.username)}</b>${u.id === state.user.id ? ' <span class="faint small">(you)</span>' : ''}${u.kleiId ? `<div class="tiny faint mono">${esc(u.kleiId)}</div>` : ''}</div></div></td>
        <td>${roleSelect}</td>
        <td>${badge(u.status, statusTone)}</td>
        <td>${presenceCell(u)}</td>
        ${isOwner() ? `<td>${peer ? `<span class="mono">${esc(peer.assignedIp)}</span>` : '<span class="faint">—</span>'}</td>` : ''}
        <td>${esc(fmtDate(u.createdAt))}</td>
        <td class="right">
          <div class="row" style="justify-content:flex-end;gap:6px;flex-wrap:wrap">
            ${canManageTarget(u) && u.status === 'approved' ? `<button class="btn ghost sm" data-revoke="${u.id}">Revoke</button>` : ''}
            ${canManageTarget(u) && u.status === 'disabled' ? `<button class="btn good sm" data-approve="${u.id}">Approve</button>` : ''}
            ${(u.id === state.user.id || canChangeRole(u)) ? `<button class="btn ghost sm" data-klei="${u.id}" data-username="${esc(u.username)}">Set Klei ID</button>` : ''}
            ${isStaff() ? `<button class="btn ghost sm" data-reset="${u.id}" data-username="${esc(u.username)}">Reset password</button>` : ''}
            ${isStaff() && u.id !== state.user.id && !u.isOwner ? `<button class="btn danger sm" data-delete="${u.id}" data-username="${esc(u.username)}">Delete</button>` : ''}
          </div>
        </td>
      </tr>`;
    }).join('');

    content().innerHTML = `
      <div class="card">
        <div class="card-head">
          <div><h2>Pending approval ${pending.length ? badge(pending.length + ' waiting', 'pending') : ''}</h2><div class="sub">${onlineMode ? 'Approving unlocks direct server access, the join password and mod sync in the Player app. Online mode does not use WireGuard.' : "Approving creates the player's WireGuard keypair and fixed IP, applies wg0 syncconf and unlocks config + mod sync in the Player app."}</div></div>
          ${isStaff() ? `<button class="btn ${state.registrationOpen ? 'good' : 'ghost'} sm" id="btn-toggle-registration">${state.registrationOpen ? 'Registration open' : 'Registration closed'}</button>` : ''}
        </div>
        <div class="stack gap6">${pendingHtml}</div>
      </div>
      <div class="card mt14">
        <div class="card-head">
          <div><h2>Accounts</h2><div class="sub">Local username/password accounts. No email or verification is required.</div></div>
          <div class="row gap6">
            <button class="btn ghost sm" id="btn-users-refresh">Refresh</button>
            <button class="btn ghost sm" id="btn-toggle-create-user">Create user</button>
            <button class="btn ghost sm" id="btn-toggle-change-pass">Change my password</button>
          </div>
        </div>
        <div id="create-user-panel" class="hidden" style="margin-bottom:14px">
          <div class="inline-form">
            <div class="field"><label>Username</label><input class="input" id="new-user-name" aria-label="New username" placeholder="player_name" /></div>
            <div class="field"><label>Password</label><div class="row gap6"><input class="input mono" id="new-user-pass" aria-label="New user password" type="text" autocomplete="off" placeholder="min 6 chars" /><button type="button" class="btn ghost sm" data-randomize-password="new-user-pass">Randomize</button><button type="button" class="btn ghost sm" data-copy-password="new-user-pass">Copy</button></div></div>
            <div class="field"><label>Role</label><select class="input" id="new-user-role"><option value="user">Player</option><option value="mod">Mod</option></select></div>
            <button class="btn primary" id="btn-user-create">Create user</button>
          </div>
          <div class="tiny faint mt6">${onlineMode ? 'Mod-created players are approved immediately and can join the online server with the server password.' : 'Mod-created players are approved immediately and receive a WireGuard peer.'}</div>
        </div>
        <div id="change-pass-panel" class="hidden" style="margin-bottom:14px">
          <div class="inline-form">
            <div class="field"><label>Current password</label><input class="input" id="cur-pass" type="password" /></div>
            <div class="field"><label>New password</label><input class="input" id="new-pass" aria-label="New password" type="password" placeholder="min 6 chars" /></div>
            <button class="btn primary" id="btn-change-pass">Update password</button>
          </div>
        </div>
        <div class="table-wrap">
          <table class="table">
            <thead><tr><th>User</th><th>Role</th><th>Status</th><th>Presence</th>${isOwner() ? '<th>WireGuard</th>' : ''}<th>Created</th><th class="right">Actions</th></tr></thead>
            <tbody>${accountRows || `<tr><td colspan="${isOwner() ? 7 : 6}" class="muted">No accounts yet.</td></tr>`}</tbody>
          </table>
        </div>
      </div>
      <div class="callout info mt14"><div><b>Approval gate:</b> ${onlineMode ? 'pending users can sign in to the Player app and see the waiting screen, but the server join password is locked (<span class="mono">/api/join</span> returns 403) until you approve them. Revoking blocks login and removes access.' : 'pending users can sign in to the Player app and see the waiting screen, but <span class="mono">/api/peers/self</span> returns 403/404 and no WireGuard config is generated until you approve them. Revoking deletes the peer from wg0.'}</div></div>`;

    content().querySelectorAll('[data-approve]').forEach((btn) => {
      btn.onclick = async () => {
        try {
          const u = await api(`/api/users/${btn.dataset.approve}/approve`, { method: 'POST' });
          toast(`Approved ${u.username}. ${onlineMode ? 'Server access unlocked.' : 'WireGuard peer released.'}`);
          await renderUsers();
        } catch (e) { toast(e.message, true); }
      };
    });
    content().querySelectorAll('[data-deny]').forEach((btn) => {
      btn.onclick = async () => {
        if (!confirm('Deny this registration and disable the account?')) return;
        try {
          const r = await api(`/api/users/${btn.dataset.deny}/revoke`, { method: 'POST' });
          toast(r.output || 'Registration denied.', !r.success);
          await renderUsers();
        } catch (e) { toast(e.message, true); }
      };
    });
    content().querySelectorAll('[data-revoke]').forEach((btn) => {
      btn.onclick = async () => {
        const id = btn.dataset.revoke;
        if (!confirm('Revoke approval? This deletes the WireGuard peer and blocks the account.')) return;
        try {
          const r = await api(`/api/users/${id}/revoke`, { method: 'POST' });
          toast(r.output || 'Access revoked.', !r.success);
          await renderUsers();
        } catch (e) { toast(e.message, true); }
      };
    });
    content().querySelectorAll('[data-delete]').forEach((btn) => {
      btn.onclick = async () => {
        if (!confirm(`Delete user ${btn.dataset.username}?`)) return;
        try {
          await api(`/api/users/${btn.dataset.delete}`, { method: 'DELETE' });
          toast('User deleted.');
          await renderUsers();
        } catch (e) { toast(e.message, true); }
      };
    });
    content().querySelectorAll('[data-reset]').forEach((btn) => {
      btn.onclick = () => {
        const userId = btn.dataset.reset;
        const username = btn.dataset.username || 'user';
        const overlay = document.createElement('div');
        overlay.className = 'modal-backdrop';
        overlay.id = 'reset-password-modal';
        overlay.innerHTML = `<div class="modal-card" role="dialog" aria-modal="true" aria-labelledby="reset-pass-title">
          <h2 id="reset-pass-title">Reset password for ${esc(username)}</h2>
          <p>Enter a new password or generate a random one. The user signs in with this password immediately; share it with them privately.</p>
          <div class="field"><label>New password</label>
            <div class="row gap6">
              <input class="input mono" id="reset-pass-input" type="text" autocomplete="off" value="${esc(randomPassword())}" />
              <button type="button" class="btn ghost sm" data-randomize-password="reset-pass-input">Randomize</button>
              <button type="button" class="btn ghost sm" data-copy-password="reset-pass-input">Copy</button>
            </div>
          </div>
          <div class="row mt14" style="justify-content:flex-end;gap:8px">
            <button type="button" class="btn ghost" id="reset-pass-cancel">Cancel</button>
            <button type="button" class="btn primary" id="reset-pass-apply">Reset password</button>
          </div>
        </div>`;
        document.body.appendChild(overlay);
        overlay.querySelector('.modal-card').addEventListener('click', (e) => e.stopPropagation());
        bindPasswordTools(overlay);
        const input = overlay.querySelector('#reset-pass-input');
        const close = () => overlay.remove();
        overlay.addEventListener('click', (e) => { if (e.target === overlay) close(); });
        overlay.querySelector('#reset-pass-cancel').onclick = close;
        overlay.querySelector('#reset-pass-apply').onclick = async () => {
          const pass = input.value;
          if (!pass || pass.length < 6) { toast('Password must be at least 6 characters.', true); return; }
          const applyBtn = overlay.querySelector('#reset-pass-apply');
          applyBtn.disabled = true;
          try {
            await api(`/api/users/${userId}/password`, { method: 'POST', body: { newPassword: pass } });
            toast(`Password reset for ${username}. New password: ${pass}`);
            close();
            await renderUsers();
          } catch (e) {
            applyBtn.disabled = false;
            toast(e.message, true);
          }
        };
        input.focus();
        input.select();
      };
    });
    content().querySelectorAll('[data-role-user]').forEach((sel) => {
      sel.onchange = async () => {
        const id = sel.dataset.roleUser;
        try {
          const u = await api(`/api/users/${id}/role`, { method: 'POST', body: { role: sel.value } });
          toast(`${u.username} is now ${u.role === 'mod' ? 'Mod' : 'Player'}.`);
          await renderUsers();
        } catch (e) { toast(e.message, true); await renderUsers(); }
      };
    });
    content().querySelectorAll('[data-klei]').forEach((btn) => {
      btn.onclick = async () => {
        const klei = prompt(`Klei ID for ${btn.dataset.username} (looks like KU_xxxxxxxx):`);
        if (klei === null) return;
        try {
          await api(`/api/users/${btn.dataset.klei}/klei-id`, { method: 'POST', body: { kleiId: klei.trim() || null } });
          toast('Klei ID saved.');
          await renderUsers();
        } catch (e) { toast(e.message, true); }
      };
    });
    const usersRefresh = $('btn-users-refresh');
    if (usersRefresh) usersRefresh.onclick = () => renderUsers();
    const regBtn = $('btn-toggle-registration');
    if (regBtn) regBtn.onclick = async () => {
      try {
        const cfg2 = await api('/api/settings/registration', { method: 'POST', body: { open: !state.registrationOpen } });
        state.registrationOpen = cfg2.open;
        toast(cfg2.open ? 'Registration opened for player sign-ups.' : 'Registration closed.');
        await renderUsers();
      } catch (e) { toast(e.message, true); }
    };
    $('btn-toggle-create-user').onclick = () => {
      const panel = $('create-user-panel');
      panel.classList.toggle('hidden');
      if (!panel.classList.contains('hidden')) {
        const pass = $('new-user-pass');
        if (!pass.value) pass.value = randomPassword();
        $('new-user-name').focus();
      }
    };
    $('btn-toggle-change-pass').onclick = () => { $('change-pass-panel').classList.toggle('hidden'); };
    bindPasswordTools(content());
    $('btn-user-create').onclick = async () => {
      const username = $('new-user-name').value.trim();
      const password = $('new-user-pass').value;
      if (!username) { toast('Enter a username.', true); return; }
      if (!password || password.length < 6) { toast('Password must be at least 6 characters.', true); return; }
      try {
        const u = await api('/api/users', { method: 'POST', body: { username, password, role: $('new-user-role').value } });
        toast(`Created ${u.username} (${u.role}). Password: ${password}`);
        await renderUsers();
      } catch (e) { toast(e.message, true); }
    };
    $('btn-change-pass').onclick = async () => {
      try {
        await api('/api/auth/change-password', { method: 'POST', body: { currentPassword: $('cur-pass').value, newPassword: $('new-pass').value } });
        $('cur-pass').value = ''; $('new-pass').value = '';
        toast('Password changed. Use it on next sign in.');
      } catch (e) { toast(e.message, true); }
    };
  }

  // ---------- WireGuard peers ----------
  async function renderPeers() {
    const peers = await api('/api/peers');
    state.peers = peers;
    const configBox = state.peerConfig ? `
      <div class="card mt14">
        <div class="card-head"><div><h2>WireGuard client config: ${esc(state.peerConfig.name)}</h2><div class="sub">${esc(state.peerConfig.address)}. Hand this to the player. The Player app fetches it automatically after approval.</div></div><button class="btn ghost sm" id="btn-copy-peer-config">Copy config</button></div>
        <div class="codebox" style="max-height:320px;overflow:auto;white-space:pre">${esc(state.peerConfig.config)}</div>
      </div>` : '';
    const statusBox = state.peerStatus ? `<div class="card mt14"><div class="card-head"><div><h2>WireGuard status</h2><div class="sub">Output of <span class="mono">wg show</span> on the VPS.</div></div></div><div class="codebox" style="max-height:220px;overflow:auto;white-space:pre">${esc(state.peerStatus)}</div></div>` : '';
    const rows = peers.length ? peers.map((p) => `
      <tr>
        <td><b>${esc(p.name)}</b></td>
        <td><span class="mono">${esc(p.assignedIp)}/24</span></td>
        <td><span class="mono">${esc(p.publicKey.slice(0, 22))}…</span></td>
        <td>${p.userId ? badge(p.userApproved ? 'Approved user' : 'User pending', p.userApproved ? 'ok' : 'pending') : badge('Manual peer', 'info')}</td>
        <td>${esc(fmtDate(p.createdAt))}</td>
        <td class="right"><div class="row" style="justify-content:flex-end;gap:6px"><button class="btn ghost sm" data-peer-config="${p.id}">Show config</button><button class="btn danger sm" data-peer-delete="${p.id}" data-peer-name="${esc(p.name)}">Delete</button></div></td>
      </tr>`).join('') : '<tr><td colspan="6" class="muted">No WireGuard peers yet. Approve a player or add a manual peer above.</td></tr>';
    content().innerHTML = `
      <div class="card">
        <div class="card-head"><div><h2>Add manual peer</h2><div class="sub">Player accounts get a peer automatically when approved. Use this for extra devices or custom peers.</div></div><button class="btn ghost sm" id="btn-peer-status">WireGuard status</button></div>
        <div class="inline-form">
          <div class="field"><label>Peer name</label><input class="input mono" id="peer-name" aria-label="Peer name" placeholder="player or device name" /></div>
          <button class="btn primary" id="btn-peer-create">Create peer</button>
        </div>
        <div class="tiny faint mt6">Fixed IPs are allocated from 10.8.0.0/24; each peer receives a ready-to-import WireGuard config.</div>
      </div>
      <div class="card mt14">
        <div class="card-head"><div><h2>Peers</h2><div class="sub">WireGuard hub interface <span class="mono">wg0</span> on the VPS.</div></div>${badge(peers.length + ' peer' + (peers.length === 1 ? '' : 's'), 'info')}</div>
        <div class="table-wrap"><table class="table"><thead><tr><th>Name</th><th>Address</th><th>Public key</th><th>Account</th><th>Created</th><th class="right">Actions</th></tr></thead><tbody>${rows}</tbody></table></div>
      </div>
      ${configBox}
      ${statusBox}`;

    content().querySelectorAll('[data-peer-config]').forEach((btn) => {
      btn.onclick = async () => {
        try {
          state.peerStatus = '';
          state.peerConfig = await api(`/api/peers/${btn.dataset.peerConfig}/config`);
          await renderPeers();
        } catch (e) { toast(e.message, true); }
      };
    });
    content().querySelectorAll('[data-peer-delete]').forEach((btn) => {
      btn.onclick = async () => {
        if (!confirm(`Delete peer ${btn.dataset.peerName}? Its config will stop working.`)) return;
        try {
          const r = await api(`/api/peers/${btn.dataset.peerDelete}`, { method: 'DELETE' });
          toast(r.output || 'Peer deleted.', !r.success);
          state.peerConfig = null;
          await renderPeers();
        } catch (e) { toast(e.message, true); }
      };
    });
    $('btn-peer-create').onclick = async () => {
      const name = $('peer-name').value.trim();
      if (!name) { toast('Enter a peer name.', true); return; }
      try {
        const cfg = await api('/api/peers', { method: 'POST', body: { name } });
        state.peerStatus = '';
        state.peerConfig = cfg;
        toast(`Peer ${cfg.name} created (${cfg.address}).`);
        await renderPeers();
      } catch (e) { toast(e.message, true); }
    };
    $('btn-peer-status').onclick = async () => {
      try {
        state.peerConfig = null;
        state.peerStatus = await apiText('/api/peers/status');
        await renderPeers();
      } catch (e) { toast(e.message, true); }
    };
    const copy = $('btn-copy-peer-config');
    if (copy) copy.onclick = () => copyText(state.peerConfig.config);
  }

  // ---------- Hosting settings (DST Host Game parity) ----------
  async function loadHostingData(forceSchema = false) {
    if (forceSchema || !state.hostingSchema) {
      const res = await fetch('/hosting-schema.json');
      if (!res.ok) throw new Error('Could not load hosting schema.');
      state.hostingSchema = await res.json();
    }
    const [settings, presets, mods] = await Promise.all([
      api('/api/hosting/settings'),
      api('/api/hosting/presets'),
      api('/api/mods').catch(() => state.availableMods || []),
    ]);
    state.hosting = settings;
    state.hosting.cluster = state.hosting.cluster || {};
    state.hosting.masterOverrides = state.hosting.masterOverrides || {};
    state.hosting.cavesOverrides = state.hosting.cavesOverrides || {};
    state.hosting.enabledMods = state.hosting.enabledMods || [];
    state.hostingPresets = presets;
    state.availableMods = mods || [];
  }

  function hostingPresetsSelectHtml(current) {
    const presetList = (state.hostingSchema && state.hostingSchema.presets) || [];
    const ids = presetList.map((p) => p.id);
    if (current && !ids.includes(current)) ids.unshift(current);
    return ids.map((id) => {
      const found = presetList.find((p) => p.id === id);
      return `<option value="${esc(id)}" ${id === current ? 'selected' : ''}>${esc(found ? found.name : id)}</option>`;
    }).join('');
  }

  function hostingClusterFieldHtml(field) {
    const value = String(state.hosting.cluster[field.key] ?? field.default ?? '');
    const attrs = `data-hosting-cluster="${esc(field.key)}"`;
    if (field.key === 'cluster_password') {
      return `<div class="hosting-opt"><label>${esc(field.label)}</label>
        <div class="row gap6">
          <input class="input mono" id="hosting-cluster-password" aria-label="Cluster password" type="text" autocomplete="off" ${attrs} value="${esc(value)}" placeholder="Random password" />
          <button type="button" class="btn ghost sm" data-randomize-password="hosting-cluster-password">Randomize</button>
          <button type="button" class="btn ghost sm" data-copy-password="hosting-cluster-password">Copy</button>
        </div>
        <div class="hint">Randomized for each new world. Used for direct Online join; share it with approved players.</div>
      </div>`;
    }
    let control;
    if (field.type === 'bool') {
      control = `<label class="toggle-row"><input type="checkbox" ${attrs} ${value === 'true' ? 'checked' : ''} /> <span>${esc(field.label)}</span></label>`;
      return `<div class="hosting-opt"><label>${esc(field.label)}</label><label class="toggle-row"><input type="checkbox" ${attrs} ${value === 'true' ? 'checked' : ''} /> Enabled</label></div>`;
    }
    if (field.type === 'select') {
      control = `<select class="input" ${attrs}>${(field.choices || []).map((c) => `<option value="${esc(c.value)}" ${String(c.value) === value ? 'selected' : ''}>${esc(c.label)}</option>`).join('')}</select>`;
    } else if (field.type === 'number') {
      control = `<input class="input" type="number" ${attrs} value="${esc(value)}" />`;
    } else {
      control = `<input class="input" type="text" ${attrs} value="${esc(value)}" />`;
    }
    return `<div class="hosting-opt"><label>${esc(field.label)}</label>${control}</div>`;
  }

  function hostingClusterFieldsHtml() {
    const schema = (state.hostingSchema && state.hostingSchema.cluster) || [];
    const groups = new Map();
    for (const field of schema) {
      const g = field.group || 'Settings';
      if (!groups.has(g)) groups.set(g, []);
      groups.get(g).push(field);
    }
    return [...groups.entries()].map(([group, fields]) => `
      <div class="hosting-group">
        <h3>${esc(group)}</h3>
        <div class="hosting-opt-grid">${fields.map(hostingClusterFieldHtml).join('')}</div>
      </div>`).join('');
  }

  function hostingWorldGroups(shard) {
    const world = (state.hostingSchema && state.hostingSchema.world) || [];
    const opts = world.filter((o) => !o.worlds || o.worlds.includes(shard));
    const map = new Map();
    for (const o of opts) {
      const k = `${o.category || 'settings'}|${o.group_order ?? 99}|${o.group || 'World'}`;
      if (!map.has(k)) map.set(k, { ...o, options: [] });
      map.get(k).options.push(o);
    }
    return [...map.values()].sort((a, b) => (a.group_order ?? 99) - (b.group_order ?? 99) || String(a.group || '').localeCompare(String(b.group || '')));
  }

  function hostingWorldOptionHtml(shard, option, values) {
    const value = String(values[option.key] ?? option.default ?? 'default');
    const attrs = `data-hosting-world="${shard === 'forest' ? 'master' : 'cave'}" data-hosting-key="${esc(option.key)}"`;
    let control;
    if (option.choices && option.choices.length) {
      control = `<select class="input" ${attrs}>${option.choices.map((c) => `<option value="${esc(c.value)}" ${String(c.value) === value ? 'selected' : ''}>${esc(c.label)}</option>`).join('')}</select>`;
    } else if (String(option.default) === 'true' || String(option.default) === 'false') {
      control = `<label class="toggle-row"><input type="checkbox" ${attrs} ${value === 'true' ? 'checked' : ''} /> Enabled</label>`;
    } else {
      control = `<input class="input" type="text" ${attrs} value="${esc(value)}" />`;
    }
    return `<div class="hosting-opt"><label>${esc(option.label || option.key)}</label>${control}${option.help ? `<div class="hint">${esc(option.help)}</div>` : ''}</div>`;
  }

  function hostingWorldFieldsHtml(shard) {
    const values = shard === 'forest' ? state.hosting.masterOverrides : state.hosting.cavesOverrides;
    return hostingWorldGroups(shard).map((group) => {
      const title = group.category === 'worldgen' ? `${group.group}` : `${group.group}`;
      return `<div class="hosting-group">
        <h3>${esc(title)}</h3>
        <div class="hosting-opt-grid">${group.options.map((o) => hostingWorldOptionHtml(shard, o, values)).join('')}</div>
      </div>`;
    }).join('');
  }

  function hostingPresetSidebarHtml() {
    return `<div class="hosting-side">
      <div class="card">
        <div class="section-title">World Presets</div>
        <div class="stack gap6">
          <div class="field"><label>Preset</label><select class="input" id="hosting-preset-select">
            <option value="">Choose a preset…</option>
            ${state.hostingPresets.map((p) => `<option value="${esc(p.name)}">${esc(p.name)}${p.builtIn ? ' (built-in)' : ''}</option>`).join('')}
          </select></div>
          <button class="btn primary sm" id="btn-hosting-preset-apply">Choose Preset</button>
          <button class="btn ghost sm" id="btn-hosting-preset-save">Save As New Preset</button>
          <button class="btn danger sm" id="btn-hosting-preset-delete">Delete Preset</button>
          <div class="tiny faint">Presets save the current Forest and Caves customizations and seed.</div>
        </div>
      </div>
    </div>`;
  }

  function hostingRollbackPointsHtml(info, interactive) {
    const points = (info && info.points) || [];
    if (!points.length) {
      return '<div class="hosting-empty">No older DST snapshots are available yet. The server creates snapshots as the world autosaves (count controlled by max_snapshots).</div>';
    }
    return `<div class="stack gap6">${points.map((p) => {
      const hasDay = Number(p.day) > 0;
      const title = hasDay ? `Day ${esc(p.day)}` : `Rollback point ${esc(p.count)}`;
      const backLabel = `${esc(p.count)} save${Number(p.count) === 1 ? '' : 's'} back`;
      const snapshotNo = String(p.snapshot || '').replace(/^0+/, '') || '0';
      const btnLabel = hasDay ? `Roll back to Day ${esc(p.day)}` : `Roll back ${backLabel}`;
      return `<div class="list-item rollback-day">
      <div class="icon gold">↺</div>
      <div style="min-width:0"><div class="title">${title} <span class="badge">${hasDay ? backLabel : 'snapshot'}</span></div><div class="meta">Snapshot #${esc(snapshotNo)} / ${esc(fmtDate(p.savedAt))}</div></div>
      <div class="right"><button class="btn good sm" data-rollback-count="${p.count}" data-rollback-day="${hasDay ? esc(p.day) : ''}" ${interactive ? '' : 'disabled title="Start the server to roll back"'}>${btnLabel}</button></div>
    </div>`;
    }).join('')}</div>`;
  }

  function hostingRollbackHtml() {
    const info = state.rollbackInfo || { serverRunning: false, currentDay: 0, points: [] };
    return `<div class="card">
      <div class="card-head"><div><h2>In-game rollback</h2><div class="sub">Rolls the world back to a previous DST save snapshot using the server's in-game <span class="mono">c_rollback</span> command. Master and Caves roll back together to the same day. This is not a VPS backup restore.</div></div><div class="row gap6"><span class="badge info">${Number(info.currentDay) > 0 ? `Current Day ${esc(info.currentDay)}` : 'Current day unavailable'}</span><button class="btn ghost sm" id="btn-hosting-rollback-refresh">Refresh</button></div></div>
      ${info.serverRunning
        ? '<div class="callout info mb12"><span>↺</span><div>Choose a snapshot to roll the active world back. Players will be disconnected while DST reloads.</div></div>'
        : '<div class="callout info mb12"><span>↺</span><div>Start the server from the Worlds page to use in-game rollback. The day list is read from the world snapshots and stays synced across shards.</div></div>'}
      ${hostingRollbackPointsHtml(info, !!info.serverRunning)}
    </div>`;
  }

  function hostingModsHtml() {
    const h = state.hosting;
    const selectedLower = new Set((h.enabledMods || []).map((n) => String(n).toLowerCase()));
    const mods = state.availableMods || [];
    const rows = mods.length ? mods.map((m) => {
      const checked = selectedLower.has(m.name.toLowerCase());
      const label = m.displayName || m.name;
      const meta = [m.version ? `v${m.version}` : null, m.author || null, fmtBytes(m.sizeBytes)].filter(Boolean).join(' / ');
      return `<label class="list-item mod-select-row" style="cursor:pointer">
        <input type="checkbox" data-hosting-mod="${esc(m.name)}" ${checked ? 'checked' : ''} />
        <div class="mod-icon">◈</div>
        <div style="min-width:0"><div class="title">${esc(label)} <span class="faint mono" style="font-weight:400">${esc(m.name)}</span></div><div class="meta">${esc(meta)}</div></div>
        <div class="right">${checked ? '<span class="badge ok"><span class="dot"></span>Selected</span>' : '<span class="badge">Available</span>'}</div>
      </label>`;
    }).join('') : '<div class="hosting-empty">No uploaded mods yet. Upload mods from the Admin app Mods page, then select them here for this world.</div>';
    return `<div class="card">
      <div class="card-head"><div><h2>World mods</h2><div class="sub">Uploaded mods are a server library; only the mods selected here are enabled for this world and required by players. New worlds start with none selected.</div></div><div class="row gap6"><span class="badge info">${selectedLower.size} selected</span>${state.hostingNewWorld
        ? '<button class="btn primary sm" id="btn-hosting-editor-generate">Create &amp; Start New World</button>'
        : '<button class="btn primary sm" id="btn-hosting-save">Save world mods</button>'}</div></div>
      <div class="stack gap6">${rows}</div>
    </div>`;
  }

  function hostingSavedRowsHtml(disableLoad = false) {
    const worlds = state.hostingWorlds || [];
    return worlds.map((saved) => {
      const modCount = saved.modCount ?? (saved.enabledMods ? saved.enabledMods.length : 0);
      const displayName = saved.clusterName && saved.clusterName !== saved.name ? `${saved.clusterName}` : saved.name;
      return `<div class="world-item saved">
      <div class="world-icon">◈</div>
      <div>
        <div class="world-title-row">
          <span class="world-name">${esc(displayName)}</span>
          <span class="badge"><span class="dot"></span>Saved world</span>
        </div>
        <div class="world-meta"><b>Forest</b> ${esc(saved.masterPreset)} / <b>${saved.cavesEnabled ? 'Caves enabled' : 'Forest only'}</b> / ${modCount} mod${modCount === 1 ? '' : 's'} / ${fmtBytes(saved.sizeBytes)} / saved ${esc(fmtDate(saved.createdAt))}</div>
        <div class="world-sub">Slot ${esc(saved.name)} / includes saves, world settings and selected mods</div>
      </div>
      <div class="world-actions">
        <button class="btn good sm" data-hosting-world-load="${esc(saved.name)}" ${disableLoad ? 'disabled title="Stop the server before making a saved world current"' : ''}>Make current</button>
        <button class="btn ghost sm" data-hosting-world-download="${esc(saved.name)}">Download</button>
        <button class="btn danger sm" data-hosting-world-delete="${esc(saved.name)}">Delete</button>
      </div>
    </div>`;
    }).join('');
  }

  function hostingActiveHtml() {
    const h = state.hosting;
    const s = state.hostingStatus || {};
    const masterOn = !!(s.master && s.master.active);
    const cavesOn = !!(s.caves && s.caves.active);
    const overrides = Object.keys(h.masterOverrides || {}).length + Object.keys(h.cavesOverrides || {}).length;
    return `<div class="hosting-intro">
        <div class="sub">The server is running. Editing setup is locked until you stop it.</div>
        <div class="row gap6"><button class="btn ghost sm" id="btn-hosting-worlds-refresh">Refresh</button></div>
      </div>
      <div class="section-label">Your worlds <span class="badge info">1 host</span></div>
      <div class="world-list">
        <div class="world-item current">
          <div class="world-icon">⌂</div>
          <div>
            <div class="world-title-row">
              <span class="world-name">${esc(h.cluster.cluster_name || 'Unnamed world')}</span>
              <span class="badge info"><span class="dot"></span>Current host</span>
              <span class="badge ok"><span class="dot"></span>Running</span>
            </div>
            <div class="world-meta"><b>${h.mode === 'online' ? 'Online' : 'Offline'}</b> / Forest <b>${esc(h.masterPreset)}</b> / Caves <b>${h.cavesEnabled ? (cavesOn ? 'running' : 'enabled') : 'disabled'}</b> / ${(h.enabledMods || []).length} mods / ${overrides} overrides</div>
            <div class="world-sub">${masterOn ? 'Master shard running' : 'Master stopped'}${cavesOn ? ' / Caves shard running' : ''} / ${h.tokenPresent ? 'Klei token present' : 'Klei token missing'} / ${esc(h.clusterName || 'Cluster_1')}</div>
          </div>
          <div class="world-actions">
            <button class="btn warn sm" id="btn-hosting-active-rollback">Roll Back</button>
            <button class="btn danger sm" id="btn-hosting-active-delete" disabled title="Stop the server before deleting the current world">Delete</button>
            <button class="btn danger sm" id="btn-hosting-stop-active">Stop Server</button>
          </div>
        </div>
      </div>
      ${(state.hostingWorlds || []).length ? `<div class="section-label" style="margin-top:16px">Saved worlds <span class="badge info">${state.hostingWorlds.length}</span></div>
      <div class="world-list">${hostingSavedRowsHtml(true)}</div>
      <div class="hosting-note">Load a saved world after clicking <b>Stop Server</b>.</div>` : ''}
      <div class="hosting-note"><b>Roll Back</b> uses DST's in-game snapshot rollback to move the world to an earlier day. Old worlds are archived automatically as saved slots when you generate or load another world.</div>`;
  }

  function hostingPickerHtml() {
    const h = state.hosting;
    const w = state.hostingWorld || {};
    const worlds = state.hostingWorlds || [];
    const hasWorld = !!w.worldExists;
    const savedRows = hostingSavedRowsHtml(false);
    const totalWorlds = (hasWorld ? 1 : 0) + worlds.length;
    return `<div class="hosting-intro">
        <div class="sub">Pick a world to host or edit, move a saved world to current, or create a new one. Running hosts stay read-only until you stop them.</div>
        <div class="row gap6"><span class="badge warn">Server stopped</span><button class="btn ghost sm" id="btn-hosting-worlds-refresh">Refresh</button></div>
      </div>
      <div class="section-label">Your worlds <span class="badge info">${totalWorlds} host${totalWorlds === 1 ? '' : 's'}</span></div>
      <div class="world-list">
        ${hasWorld ? `<div class="world-item current">
          <div class="world-icon">⌂</div>
          <div>
            <div class="world-title-row">
              <span class="world-name">${esc(h.cluster.cluster_name || 'Unnamed world')}</span>
              <span class="badge info"><span class="dot"></span>Current host</span>
              <span class="badge${hasWorld ? ' ok' : ' warn'}"><span class="dot"></span>${hasWorld ? 'Ready' : 'Not generated'}</span>
            </div>
            <div class="world-meta"><b>${h.mode === 'online' ? 'Online' : 'Offline'}</b> / Forest <b>${esc(h.masterPreset)}</b> / Caves <b>${h.cavesEnabled ? 'enabled' : 'disabled'}</b> / ${worlds.length} saved slot${worlds.length === 1 ? '' : 's'}</div>
            <div class="world-sub">${h.tokenPresent ? 'Klei token present' : 'Klei token missing'} / ${hasWorld ? 'world save found' : 'world not generated yet'}</div>
          </div>
          <div class="world-actions">
            <button class="btn good sm" id="btn-hosting-start-current">Start Server</button>
            <button class="btn primary sm" id="btn-hosting-edit-current">Open &amp; edit</button>
            <button class="btn danger sm" id="btn-hosting-delete-current">Delete</button>
          </div>
        </div>` : ''}
        ${savedRows}
        ${totalWorlds === 0 ? '<div class="hosting-empty">No current or archived worlds yet. Create a new world to get started.</div>' : ''}
        <div class="create-item">
          <div class="world-icon">+</div>
          <div>
            <div class="world-name">Create new world</div>
            <div class="world-meta">Start from a clean preset, configure Settings / Forest / Caves, then generate it.</div>
          </div>
          <div class="world-actions"><button class="btn primary sm" id="btn-hosting-create-new">Create new world</button></div>
        </div>
      </div>
      <div class="hosting-note"><b>Old worlds:</b> changed worlds are kept automatically (never duplicated). <b>Make current</b> moves that saved item into the active host (it is not duplicated), then click <b>Start Server</b>. <b>Create &amp; Start New World</b> deletes the old save and lets DST generate from scratch.</div>`;
  }

  function hostingDraftBody() {
    const h = state.hosting;
    return {
      cluster: h.cluster,
      masterPreset: h.masterPreset,
      cavesPreset: h.cavesPreset,
      seed: h.seed || null,
      masterOverrides: h.masterOverrides,
      cavesOverrides: h.cavesOverrides,
      cavesEnabled: !!h.cavesEnabled,
      enabledMods: h.enabledMods || [],
    };
  }

  function applyNewWorldDraft() {
    const cur = state.hosting || {};
    const cluster = { ...(cur.cluster || {}) };
    const stamp = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    cluster.cluster_name = `New World ${stamp}`;
    cluster.cluster_description = '';
    cluster.cluster_password = randomPassword();
    state.hosting = {
      ...cur,
      cluster,
      masterPreset: 'SURVIVAL_TOGETHER',
      cavesPreset: 'DST_CAVE',
      seed: '',
      masterOverrides: {},
      cavesOverrides: {},
      enabledMods: [],
    };
  }

  async function saveHostingDraft() {
    return api('/api/hosting/settings', { method: 'PUT', body: hostingDraftBody() });
  }

  async function renderHosting(refresh = false) {
    if (refresh || !state.hosting) await loadHostingData(false);
    try { state.hostingStatus = await api('/api/status'); } catch { state.hostingStatus = null; }
    const s = state.hostingStatus;
    const active = !!(s && ((s.master && s.master.active) || (s.caves && s.caves.active)));
    if (active) {
      try { state.hostingWorlds = await api('/api/worlds'); } catch { /* keep previous */ }
      content().innerHTML = hostingActiveHtml();
      bindHostingEvents();
      return;
    }
    if (state.hostingView === 'picker' || state.hostingView !== 'editor') {
      try {
        const [worlds, world] = await Promise.all([api('/api/worlds'), api('/api/world')]);
        state.hostingWorlds = worlds;
        state.hostingWorld = world;
      } catch { /* keep previous */ }
      content().innerHTML = hostingPickerHtml();
      bindHostingEvents();
      return;
    }
    if (state.hostingTab === 'rollback') {
      try { state.rollbackInfo = await api('/api/hosting/rollback'); } catch { state.rollbackInfo = null; }
    }
    const h = state.hosting;
    const tabs = [['settings', 'Settings'], ['forest', 'Forest'], ['caves', 'Caves'], ['mods', 'Mods'], ['rollback', 'Rollback']];
    const newWorldBanner = state.hostingNewWorld ? `<div class="callout info" style="margin-bottom:12px"><span>✦</span><div><b>New world draft.</b> Fresh name, no seed, default world settings and no mods selected. Configure Settings / Forest / Caves / Mods, then press <button class="btn primary sm" id="btn-hosting-banner-generate">Create &amp; Start New World</button>. <span class="tiny">Nothing on the current host changes unless you press Create &amp; Start; Back cancels the draft.</span></div></div>` : '';
    let body = '';
    if (state.hostingTab === 'settings') {
      body = `<div class="card">
        <div class="card-head"><div><h2>Hosting settings</h2><div class="sub">Matches DST Host Game → Settings. Changes are written to cluster.ini.</div></div><div class="row gap6">${badge(h.mode === 'online' ? 'Online mode' : 'Offline mode', h.mode === 'online' ? 'ok' : 'info')}<button class="btn ghost sm" id="btn-hosting-mode">Switch to ${h.mode === 'online' ? 'Offline' : 'Online'}</button></div></div>
        ${hostingClusterFieldsHtml()}
        <div class="hosting-actions">${state.hostingNewWorld
          ? '<button class="btn primary" id="btn-hosting-editor-generate">Create &amp; Start New World</button>'
          : '<button class="btn primary" id="btn-hosting-save">Save hosting settings</button>'}<span class="tiny faint">${h.tokenPresent ? 'Klei token present' : 'Klei token missing (required for Online mode)'}${state.hostingNewWorld ? ' / New world draft only; current host is untouched' : ''}</span></div>
      </div>`;
    } else if (state.hostingTab === 'forest' || state.hostingTab === 'caves') {
      const isForest = state.hostingTab === 'forest';
      const presetKey = isForest ? 'masterPreset' : 'cavesPreset';
      body = `<div class="hosting-layout">
        ${hostingPresetSidebarHtml()}
        <div>
          <div class="card">
            <div class="card-head"><div><h2>${isForest ? 'Forest' : 'Caves'} world settings</h2><div class="sub">${isForest ? 'The surface world. Matches DST Host Game > Forest.' : 'The caves shard. Matches DST Host Game > Caves.'}</div></div></div>
            <div class="field-grid">
              <div class="field"><label>${isForest ? 'Forest' : 'Caves'} preset</label><select class="input" ${isForest ? 'id="hosting-master-preset"' : 'id="hosting-caves-preset"'}>${hostingPresetsSelectHtml(h[presetKey])}</select></div>
              ${isForest ? `<div class="field"><label>World seed (optional)</label><input class="input mono" id="hosting-seed" aria-label="World seed" value="${esc(h.seed || '')}" placeholder="empty = random" /></div>` : `<div class="field"><label>Caves shard</label><label class="toggle-row" style="height:38px"><input type="checkbox" id="hosting-caves-enabled" ${h.cavesEnabled ? 'checked' : ''} /> Enable Caves shard</label></div>`}
            </div>
            <div class="hosting-actions">${state.hostingNewWorld ? '' : `<button class="btn primary" id="btn-hosting-save">Save ${isForest ? 'Forest' : 'Caves'} settings</button>`}<button class="btn ghost" id="btn-hosting-reset-defaults">Reset overrides to defaults</button><button class="btn ${state.hostingNewWorld ? 'primary' : 'ghost'}" id="btn-hosting-generate">${state.hostingNewWorld ? 'Create &amp; Start New World' : 'Generate &amp; Start New World'}</button></div>
            <div class="tiny faint mt6">Saving updates the world files. Generate &amp; Start requires the server stopped, keeps the current world only if changed, then starts DST to generate a fresh world.</div>
          </div>
          <div class="mt14">${hostingWorldFieldsHtml(isForest ? 'forest' : 'cave')}</div>
        </div>
      </div>`;
    } else if (state.hostingTab === 'mods') {
      body = hostingModsHtml();
    } else {
      body = hostingRollbackHtml();
    }
    const hNew = state.hostingNewWorld;
    const tabHint = `<span class="tiny faint">${hNew ? 'Creating a new world draft. The current host is unchanged until you press Create & Start.' : `Editing ${esc(h.cluster.cluster_name || 'world')} / server stopped`}</span>`;
    const tabBar = `<div class="hosting-top"><button class="btn ghost sm" id="btn-hosting-editor-back">← Worlds / Hosts</button>${tabHint}</div><div class="hosting-tabs">${tabs.map(([id, label]) => `<button type="button" class="${state.hostingTab === id ? 'active' : ''}" data-hosting-tab="${id}">${esc(label)}</button>`).join('')}</div>`;
    content().innerHTML = `${tabBar}${newWorldBanner}${body}`;
    bindHostingEvents();
  }

  function bindHostingEvents() {
    const root = content();
    const syncInput = (el) => {
      const h = state.hosting;
      if (el.dataset.hostingCluster) {
        h.cluster[el.dataset.hostingCluster] = el.type === 'checkbox' ? String(el.checked) : el.value;
        if (el.dataset.hostingCluster === 'cluster_name') h.cluster.cluster_name = el.value;
      } else if (el.dataset.hostingKey) {
        const bucket = el.dataset.hostingWorld === 'master' ? h.masterOverrides : h.cavesOverrides;
        bucket[el.dataset.hostingKey] = el.type === 'checkbox' ? String(el.checked) : el.value;
      } else if (el.id === 'hosting-master-preset') h.masterPreset = el.value;
      else if (el.id === 'hosting-caves-preset') h.cavesPreset = el.value;
      else if (el.id === 'hosting-seed') h.seed = el.value;
      else if (el.id === 'hosting-caves-enabled') h.cavesEnabled = el.checked;
      else if (el.dataset.hostingMod) {
        const name = el.dataset.hostingMod;
        const set = new Set((h.enabledMods || []).map((n) => String(n).toLowerCase()));
        if (el.checked) set.add(name.toLowerCase()); else set.delete(name.toLowerCase());
        h.enabledMods = (state.availableMods || []).map((m) => m.name).filter((n) => set.has(n.toLowerCase()));
      }
    };
    root.querySelectorAll('input, select').forEach((el) => {
      el.addEventListener('input', () => syncInput(el));
      el.addEventListener('change', () => {
        syncInput(el);
        if (el.dataset.hostingMod) void renderHosting(false);
      });
    });

    root.querySelectorAll('[data-hosting-tab]').forEach((btn) => {
      btn.onclick = async () => {
        state.hostingTab = btn.dataset.hostingTab;
        await renderHosting(false);
      };
    });

    const syncAllInputs = () => root.querySelectorAll('input, select').forEach((el) => syncInput(el));
    function syncInputExternal(el) { syncInput(el); }
    bindPasswordTools(root);

    const saveHosting = root.querySelector('#btn-hosting-save');
    if (saveHosting) saveHosting.onclick = async () => {
      syncAllInputs();
      try {
        const r = await saveHostingDraft();
        toast(r.output || 'Hosting settings saved.', !r.success);
        await loadHostingData(false);
        await renderHosting(false);
      } catch (e) { toast(e.message, true); }
    };

    const modeBtn = root.querySelector('#btn-hosting-mode');
    if (modeBtn) modeBtn.onclick = async () => {
      const target = (state.hosting.mode || '').toLowerCase() === 'online' ? 'offline' : 'online';
      if (!confirm(`Switch server mode to ${target}? Running shards will restart and players will be disconnected.`)) return;
      try {
        const r = await api('/api/server/mode', { method: 'POST', body: { mode: target } });
        toast(r.output || `Mode switched to ${target}.`, !r.success);
        await loadHostingData(false);
        await renderHosting(false);
      } catch (e) { toast(e.message, true); }
    };

    const resetBtn = root.querySelector('#btn-hosting-reset-defaults');
    if (resetBtn) resetBtn.onclick = async () => {
      if (!confirm('Reset this tab\'s world overrides to DST defaults? Click Save after to store them.')) return;
      if (state.hostingTab === 'forest') state.hosting.masterOverrides = {};
      else state.hosting.cavesOverrides = {};
      await renderHosting(false);
    };

    async function generateFromEditor() {
      if (!confirm('Create and start a brand-new world? The current world is kept as a saved item only if it has changed. DST will start generating the fresh world.')) return;
      syncAllInputs();
      try {
        const r = await api('/api/hosting/world/generate', { method: 'POST', body: { ...hostingDraftBody(), autoStart: true } });
        toast(r.output || (r.success ? 'New world created and server starting.' : 'Failed'), !r.success);
        if (r.success) {
          state.hostingNewWorld = false;
          state.hostingView = 'picker';
          await loadHostingData(false);
          await renderHosting(false);
        }
      } catch (e) { toast(e.message, true); }
    }
    const genBtn = root.querySelector('#btn-hosting-generate');
    if (genBtn) genBtn.onclick = generateFromEditor;
    const editorGenBtn = root.querySelector('#btn-hosting-editor-generate');
    if (editorGenBtn) editorGenBtn.onclick = generateFromEditor;
    const bannerGenBtn = root.querySelector('#btn-hosting-banner-generate');
    if (bannerGenBtn) bannerGenBtn.onclick = generateFromEditor;

    const applyPreset = root.querySelector('#btn-hosting-preset-apply');
    if (applyPreset) applyPreset.onclick = async () => {
      const sel = root.querySelector('#hosting-preset-select');
      if (!sel || !sel.value) { toast('Choose a preset first.', true); return; }
      if (!confirm(`Apply preset "${sel.value}"? This replaces the current Forest/Caves overrides.`)) return;
      try {
        const r = await api(`/api/hosting/presets/${encodeURIComponent(sel.value)}/apply`, { method: 'POST' });
        toast(r.output || (r.success ? 'Preset applied.' : 'Failed'), !r.success);
        await loadHostingData(false);
        await renderHosting(false);
      } catch (e) { toast(e.message, true); }
    };
    const savePreset = root.querySelector('#btn-hosting-preset-save');
    if (savePreset) savePreset.onclick = async () => {
      root.querySelectorAll('input, select').forEach(syncInputExternal);
      const name = prompt('Name for the new preset:');
      if (!name || !name.trim()) return;
      try {
        const r = await api('/api/hosting/presets', { method: 'POST', body: {
          name: name.trim(), masterPreset: state.hosting.masterPreset, cavesPreset: state.hosting.cavesPreset,
          seed: state.hosting.seed || null, masterOverrides: state.hosting.masterOverrides, cavesOverrides: state.hosting.cavesOverrides,
        } });
        toast(r.output || (r.success ? 'Preset saved.' : 'Failed'), !r.success);
        state.hostingPresets = await api('/api/hosting/presets');
        await renderHosting(false);
      } catch (e) { toast(e.message, true); }
    };
    const deletePreset = root.querySelector('#btn-hosting-preset-delete');
    if (deletePreset) deletePreset.onclick = async () => {
      const sel = root.querySelector('#hosting-preset-select');
      if (!sel || !sel.value) { toast('Choose a custom preset first.', true); return; }
      const preset = state.hostingPresets.find((p) => p.name === sel.value);
      if (preset && preset.builtIn) { toast('Built-in presets cannot be deleted.', true); return; }
      if (!confirm(`Delete preset "${sel.value}"?`)) return;
      try {
        const r = await api(`/api/hosting/presets/${encodeURIComponent(sel.value)}`, { method: 'DELETE' });
        toast(r.output || (r.success ? 'Deleted.' : 'Failed'), !r.success);
        state.hostingPresets = await api('/api/hosting/presets');
        await renderHosting(false);
      } catch (e) { toast(e.message, true); }
    };

    async function performRollback(count, overlay, dayLabel) {
      if (!count || Number(count) < 1) { toast('Choose a rollback day first.', true); return; }
      if (!confirm(`Roll the server back to Day ${dayLabel || '?'}? DST will reload the world and disconnect players. This cannot be undone.`)) return;
      try {
        const r = await api('/api/hosting/rollback', { method: 'POST', body: { count: Number(count) } });
        toast(r.output || (r.success ? 'Rollback requested.' : 'Failed'), !r.success);
        if (r.success) {
          if (overlay) overlay.remove();
          await new Promise((resolve) => window.setTimeout(resolve, 800));
          await renderHosting(false);
        }
      } catch (e) { toast(e.message, true); }
    }

    async function openRollbackModal() {
      let info;
      try { info = await api('/api/hosting/rollback'); } catch (e) { toast(e.message, true); return; }
      if (!info.serverRunning) { toast('Start the server before rolling back its in-game world.', true); return; }
      if (!(info.points || []).length) { toast('No older snapshots are available to roll back to yet.', true); return; }
      const overlay = document.createElement('div');
      overlay.className = 'modal-backdrop';
      overlay.id = 'rollback-modal';
      overlay.innerHTML = `<div class="modal-card" role="dialog" aria-modal="true" aria-labelledby="rollback-title" style="max-width:680px;max-height:82vh;overflow:auto">
        <h2 id="rollback-title">Roll Back World</h2>
        <p>Current world: <b>${Number(info.currentDay) > 0 ? `Day ${esc(info.currentDay)}` : 'day unknown'}</b>. Choose an earlier snapshot below. DST's in-game <span class="mono">c_rollback</span> command applies to Master and Caves together, so both shards stay on the same day.</p>
        ${hostingRollbackPointsHtml(info, true)}
        <div class="row mt14" style="justify-content:flex-end"><button class="btn ghost" id="rollback-modal-close">Cancel</button></div>
      </div>`;
      document.body.appendChild(overlay);
      overlay.querySelector('.modal-card').addEventListener('click', (e) => e.stopPropagation());
      const close = () => overlay.remove();
      overlay.addEventListener('click', (e) => { if (e.target === overlay) close(); });
      overlay.querySelector('#rollback-modal-close').onclick = close;
      overlay.querySelectorAll('[data-rollback-count]').forEach((btn) => {
        btn.onclick = () => performRollback(btn.dataset.rollbackCount, overlay, btn.dataset.rollbackDay);
      });
    }
    const activeRollback = root.querySelector('#btn-hosting-active-rollback');
    if (activeRollback) activeRollback.onclick = () => { void openRollbackModal(); };

    const activeStop = root.querySelector('#btn-hosting-stop-active');
    if (activeStop) activeStop.onclick = async () => {
      if (!confirm('Stop the server? Players will be disconnected and the Hosting page will show the worlds list.')) return;
      try {
        const r = await api('/api/server/stop', { method: 'POST' });
        toast(r.output || (r.success ? 'Server stopped.' : 'Failed'), !r.success);
        if (r.success) {
          state.hostingView = 'picker';
          state.hostingNewWorld = false;
          for (let attempt = 0; attempt < 12; attempt++) {
            await new Promise((resolve) => window.setTimeout(resolve, 300));
            try {
              const st = await api('/api/status');
              if (!(st.master && st.master.active) && !(st.caves && st.caves.active)) break;
            } catch { /* retry */ }
          }
          await loadHostingData(false);
          try { state.hostingWorlds = await api('/api/worlds'); } catch { /* keep */ }
          await renderHosting(false);
        }
      } catch (e) { toast(e.message, true); }
    };

    const pickerDelete = root.querySelector('#btn-hosting-delete-current');
    if (pickerDelete) pickerDelete.onclick = async () => {
      const display = state.hosting?.cluster?.cluster_name || 'current world';
      if (!confirm(`Delete the current world "${display}"? Its Master/Caves saves will be permanently removed. Saved world slots are not affected.`)) return;
      pickerDelete.disabled = true;
      try {
        const r = await api('/api/world/current', { method: 'DELETE' });
        toast(r.output || (r.success ? 'Deleted current world.' : 'Failed'), !r.success);
        if (r.success) {
          await loadHostingData(false);
          try { state.hostingWorlds = await api('/api/worlds'); } catch { /* keep */ }
          await renderHosting(false);
        } else pickerDelete.disabled = false;
      } catch (e) { toast(e.message, true); pickerDelete.disabled = false; }
    };
    const pickerStart = root.querySelector('#btn-hosting-start-current');
    if (pickerStart) pickerStart.onclick = async () => {
      pickerStart.disabled = true;
      try {
        const r = await api('/api/server/start', { method: 'POST' });
        toast(r.output || (r.success ? 'Server started.' : 'Failed'), !r.success);
        if (r.success) {
          for (let attempt = 0; attempt < 12; attempt++) {
            await new Promise((resolve) => window.setTimeout(resolve, 400));
            try {
              const st = await api('/api/status');
              if ((st.master && st.master.active) || (st.caves && st.caves.active)) break;
            } catch { /* retry */ }
          }
          await loadHostingData(false);
          await renderHosting(false);
        } else {
          pickerStart.disabled = false;
        }
      } catch (e) { toast(e.message, true); pickerStart.disabled = false; }
    };
    const pickerEdit = root.querySelector('#btn-hosting-edit-current');
    if (pickerEdit) pickerEdit.onclick = async () => {
      state.hostingView = 'editor';
      state.hostingTab = 'settings';
      state.hostingNewWorld = false;
      await renderHosting(false);
    };
    const pickerNew = root.querySelector('#btn-hosting-create-new');
    if (pickerNew) pickerNew.onclick = async () => {
      applyNewWorldDraft();
      state.hostingView = 'editor';
      state.hostingTab = 'settings';
      state.hostingNewWorld = true;
      await renderHosting(false);
    };
    const editorBack = root.querySelector('#btn-hosting-editor-back');
    if (editorBack) editorBack.onclick = async () => {
      state.hostingView = 'picker';
      state.hostingNewWorld = false;
      state.hosting = null;
      await renderHosting(true);
    };
    const worldsRefresh = root.querySelector('#btn-hosting-worlds-refresh');
    if (worldsRefresh) worldsRefresh.onclick = () => renderHosting(false);
    root.querySelectorAll('[data-hosting-world-load]').forEach((btn) => {
      btn.onclick = async () => {
        const name = btn.dataset.hostingWorldLoad;
        if (!confirm(`Make world "${name}" the current host? It will be moved out of saved worlds, and the current world is kept as a saved item only if it changed. Server must be stopped.`)) return;
        try {
          const r = await api(`/api/worlds/${encodeURIComponent(name)}/load`, { method: 'POST' });
          toast(r.output || (r.success ? 'World is now current.' : 'Failed'), !r.success);
          if (r.success) {
            state.hostingView = 'picker';
            state.hostingTab = 'settings';
            state.hostingNewWorld = false;
            await loadHostingData(false);
            try { state.hostingWorlds = await api('/api/worlds'); } catch { /* keep */ }
            await renderHosting(false);
          }
        } catch (e) { toast(e.message, true); }
      };
    });
    root.querySelectorAll('[data-hosting-world-download]').forEach((btn) => {
      btn.onclick = () => downloadAuth(`/api/worlds/${encodeURIComponent(btn.dataset.hostingWorldDownload)}/download`, btn.dataset.hostingWorldDownload + '.zip').catch((e) => toast(e.message, true));
    });
    root.querySelectorAll('[data-hosting-world-delete]').forEach((btn) => {
      btn.onclick = async () => {
        const name = btn.dataset.hostingWorldDelete;
        if (!confirm(`Delete saved world "${name}"?`)) return;
        try {
          const r = await api(`/api/worlds/${encodeURIComponent(name)}`, { method: 'DELETE' });
          toast(r.output || (r.success ? 'Deleted.' : 'Failed'), !r.success);
          state.hostingWorlds = await api('/api/worlds');
          await renderHosting(false);
        } catch (e) { toast(e.message, true); }
      };
    });

    const rbRefresh = root.querySelector('#btn-hosting-rollback-refresh');
    if (rbRefresh) rbRefresh.onclick = () => renderHosting(false);
    root.querySelectorAll('[data-rollback-count]').forEach((btn) => {
      btn.onclick = () => performRollback(btn.dataset.rollbackCount, null, btn.dataset.rollbackDay);
    });
  }

  // ---------- Commands & Help ----------
  async function renderCommands() {
    const role = state.user?.role || 'user';
    const roleName = state.user?.isOwner ? 'Main mod' : role === 'mod' ? 'Mod' : 'Player';
    const sections = [
      {
        title: 'Web panel & server control',
        items: [
          ['Start / Stop / Restart server', 'Turn the Master/Caves shards on or off', 'Mod'],
          ['Hosting settings, presets, worlds, rollback', 'Configure, generate, load, delete, or roll back worlds', 'Mod'],
          ['Upload, update, and delete mods', 'Manage the server mod library', 'Mod'],
          ['Console & Logs', 'View logs and send allowed DST console commands', 'Mod'],
          ['Approve, revoke, deny, and delete players', 'Control who can join the server', 'Mod'],
          ['Promote a player to Mod / demote another Mod', 'Manage other Mod accounts (never the Main mod)', 'Mod'],
          ['Reset passwords, registration, panel/server update', 'Account and server maintenance', 'Mod'],
          ['WireGuard peers/configs', 'Sensitive connection-key operations', 'Main mod only'],
          ['Raw Lua in console', 'Arbitrary server scripting beyond the curated app commands', 'Main mod only'],
        ],
      },
      {
        title: 'Server console commands',
        items: [
          ['c_announce("message")', 'Broadcast a message to the server', 'Mod'],
          ['c_listallplayers()', 'List connected players', 'Mod'],
          ['c_kick("KU_xxxxxxxx")', 'Kick a player by Klei ID', 'Mod'],
          ['c_ban("KU_xxxxxxxx", "reason")', 'Ban a player by Klei ID', 'Mod'],
          ['c_unban("KU_xxxxxxxx")', 'Remove a player from the ban list', 'Mod'],
          ['c_rollback(N)', 'Roll the world back to the snapshot N saves ago', 'Mod'],
          ['c_save()', 'Force a world save', 'Mod'],
          ['c_shutdown(true/false)', 'Save and shut down, or shut down without saving', 'Mod'],
          ['c_spawn("prefab", count)', 'Spawn an entity near the world origin', 'Mod'],
          ['c_give("prefab", count)', 'Give an item to the selected player', 'Mod'],
          ['c_select("KU_xxxxxxxx")', 'Select a player as the command target', 'Mod'],
          ['c_move("KU_xxxxxxxx", x, y, z)', 'Teleport a player', 'Mod'],
          ['c_speedmult(multiplier)', 'Change movement speed', 'Mod'],
          ['c_setsanity(value)', 'Set sanity for the selected player', 'Mod'],
          ['c_sethealth(percent)', 'Set health for the selected player', 'Mod'],
          ['c_regenerateworld()', 'Regenerate the world (destructive; use Hosting page)', 'Mod'],
        ],
        note: 'Mods can run curated c_* commands. Raw Lua, file/system access, and arbitrary server scripting are Main mod only. Commands require the matching shard to be running.',
      },
      {
        title: 'Player app / in-game connection',
        items: [
          ['c_connect("IP", port)', 'Join a server from the DST console (~). The Player app generates this command.', 'Player'],
          ['c_connect("IP", port, "password")', 'Join a password-protected online server', 'Player'],
          ['~ (tilde)', 'Open/close the in-game console in DST. The server must allow the console.', 'Player'],
          ['Play Offline + c_connect', 'Use when the server is in Offline/WireGuard mode. Start the tunnel first.', 'Player'],
        ],
        note: 'Mods are in-game admins when their Klei ID (KU_...) is saved on their account; the panel writes adminlist.txt automatically.',
      },
    ];
    content().innerHTML = `
      <div class="card">
        <div class="card-head">
          <div><h2>Commands &amp; Help</h2><div class="sub">Your role: ${badge(roleName, role === 'mod' ? 'info' : 'keep')}. Use this reference for what your account can do.</div></div>
        </div>
        <div class="callout info"><div>There is one staff role: Mod. The Main mod is the protected primary account and is the only one that can open WireGuard configs or send raw Lua. The Player app has the same command guide for players.</div></div>
      </div>
      ${sections.map((s) => `
      <div class="card mt14">
        <div class="card-head"><div><h2>${esc(s.title)}</h2></div></div>
        <div class="table-wrap"><table class="table">
          <thead><tr><th>Command / action</th><th>What it does</th><th>Who can use it</th></tr></thead>
          <tbody>${s.items.map(([cmd, what, who]) => `<tr><td class="mono">${esc(cmd)}</td><td>${esc(what)}</td><td><span class="small">${esc(who)}</span></td></tr>`).join('')}</tbody>
        </table></div>
        ${s.note ? `<div class="tiny faint mt6">${esc(s.note)}</div>` : ''}
      </div>`).join('')}`;
  }

  // ---------- Console & Logs ----------
  async function renderConsole(loadLogs = true) {
    if (loadLogs) {
      try { state.logs = await apiText(`/api/logs?shard=Master&lines=300`); } catch (e) { state.logs = `Log error: ${e.message}`; }
    }
    content().innerHTML = `
      <div class="card">
        <div class="card-head"><div><h2>Console command</h2><div class="sub">Send a DST console command to a running shard (for example <span class="mono">c_announce("hello")</span> or <span class="mono">c_save()</span>).</div></div></div>
        <div class="inline-form">
          <div class="field"><label>Shard</label><select class="input" id="console-shard"><option value="Master">Master</option><option value="Caves">Caves</option></select></div>
          <div class="field" style="flex:1;min-width:300px"><label>Command</label><input class="input mono" id="console-cmd" aria-label="Console command" placeholder='c_announce("Hello from panel")' /></div>
          <button class="btn primary" id="btn-console-send">Send command</button>
        </div>
        ${state.consoleOutput ? `<div class="codebox mt14">${esc(state.consoleOutput)}</div>` : ''}
      </div>
      <div class="card mt14">
        <div class="card-head">
          <div><h2>Server logs</h2><div class="sub">Last 300 lines of the active shard log.</div></div>
          <div class="row gap6">
            <select class="input" id="log-shard" style="width:140px"><option value="Master">Master</option><option value="Caves">Caves</option></select>
            <button class="btn ghost sm" id="btn-load-logs">Refresh logs</button>
          </div>
        </div>
        <div class="log-output" id="logs-output">${esc(state.logs || '(no logs)')}</div>
      </div>`;
    $('btn-console-send').onclick = async () => {
      const command = $('console-cmd').value.trim();
      if (!command) return;
      try {
        const r = await api('/api/console', { method: 'POST', body: { shard: $('console-shard').value, command } });
        state.consoleOutput = r.output || (r.success ? 'Command sent.' : (r.error || 'Failed'));
        toast(r.success ? 'Command sent.' : (r.error || 'Command failed'), !r.success);
        await renderConsole(false);
        $('console-cmd').value = '';
        setTimeout(loadLogsIntoView, 500);
      } catch (e) { toast(e.message, true); }
    };
    $('btn-load-logs').onclick = loadLogsIntoView;
    $('log-shard').onchange = loadLogsIntoView;
    const out = $('logs-output');
    if (out) out.scrollTop = out.scrollHeight;
  }
  async function loadLogsIntoView() {
    const shard = $('log-shard') ? $('log-shard').value : 'Master';
    try {
      const text = await apiText(`/api/logs?shard=${encodeURIComponent(shard)}&lines=300`);
      state.logs = text;
      const out = $('logs-output');
      if (out) { out.textContent = text || '(no logs)'; out.scrollTop = out.scrollHeight; }
    } catch (e) { toast(e.message, true); }
  }

  // ---------- Backups ----------
  async function renderBackups() {
    const items = await api('/api/backups');
    state.backups = items;
    const rows = items.length ? items.map((b) => `
      <tr>
        <td><b class="mono">${esc(b.name)}</b></td>
        <td>${fmtBytes(b.sizeBytes)}</td>
        <td>${esc(fmtDate(b.createdAt))}</td>
        <td class="right"><div class="row" style="justify-content:flex-end;gap:6px"><button class="btn ghost sm" data-backup-download="${esc(b.name)}">Download</button><button class="btn warn sm" data-backup-restore="${esc(b.name)}">Restore</button><button class="btn danger sm" data-backup-delete="${esc(b.name)}">Delete</button></div></td>
      </tr>`).join('') : '<tr><td colspan="4" class="muted">No backups yet. Create one before risky changes.</td></tr>';
    content().innerHTML = `
      <div class="card">
        <div class="card-head">
          <div><h2>VPS backups</h2><div class="sub">Zips stored in <span class="mono">/var/lib/dst-host/backups</span>. Create a snapshot before world changes or server updates.</div></div>
          <div class="row gap6"><button class="btn primary sm" id="btn-backup-create">Create backup</button><button class="btn ghost sm" id="btn-backups-refresh">Refresh</button></div>
        </div>
        <div class="table-wrap"><table class="table"><thead><tr><th>Backup</th><th>Size</th><th>Created</th><th class="right">Actions</th></tr></thead><tbody>${rows}</tbody></table></div>
      </div>
      <div class="callout info mt14"><div>Backups include cluster configs, world saves and the enabled mod state. Restoring replaces the current cluster files.</div></div>`;
    $('btn-backups-refresh').onclick = () => renderBackups();
    $('btn-backup-create').onclick = async () => {
      try { const b = await api('/api/backups', { method: 'POST' }); toast(`Created ${b.name}`); await renderBackups(); }
      catch (e) { toast(e.message, true); }
    };
    content().querySelectorAll('[data-backup-download]').forEach((btn) => {
      btn.onclick = () => { downloadAuth(`/api/backups/${encodeURIComponent(btn.dataset.backupDownload)}/download`, btn.dataset.backupDownload).catch((e) => toast(e.message, true)); };
    });
    content().querySelectorAll('[data-backup-restore]').forEach((btn) => {
      btn.onclick = async () => {
        const name = btn.dataset.backupRestore;
        if (!confirm(`Restore ${name}? The current cluster will be replaced; stop the server first.`)) return;
        try { const r = await api(`/api/backups/${encodeURIComponent(name)}/restore`, { method: 'POST' }); toast(r.output || (r.success ? 'Restored.' : 'Failed'), !r.success); await renderBackups(); }
        catch (e) { toast(e.message, true); }
      };
    });
    content().querySelectorAll('[data-backup-delete]').forEach((btn) => {
      btn.onclick = async () => {
        const name = btn.dataset.backupDelete;
        if (!confirm(`Delete backup ${name}?`)) return;
        try { await api(`/api/backups/${encodeURIComponent(name)}`, { method: 'DELETE' }); toast('Backup deleted.'); await renderBackups(); }
        catch (e) { toast(e.message, true); }
      };
    });
  }

  // ---------- Event wiring ----------
  $('login-form').addEventListener('submit', async (ev) => {
    ev.preventDefault();
    const err = $('login-error');
    err.classList.add('hidden');
    try {
      const res = await fetch('/api/auth/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ username: $('login-user').value.trim(), password: $('login-pass').value }),
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
      if (data.user.role !== 'mod' || data.user.status !== 'approved') {
        await fetch('/api/auth/logout', { method: 'POST', headers: { Authorization: `Bearer ${data.token}` } }).catch(() => {});
        throw new Error('This account is not an approved Mod. Players use the DST Hosting Player app.');
      }
      state.token = data.token;
      state.user = data.user;
      localStorage.setItem('dsthost_token', data.token);
      $('login-pass').value = '';
      showApp();
    } catch (e) {
      err.textContent = e.message;
      err.classList.remove('hidden');
    }
  });

  $('show-public').onclick = () => showPublic(false);
  $('public-auth-btn').onclick = () => {
    if (state.publicFromApp && isStaff()) { showApp(); return; }
    if (isStaff()) { showApp(); return; }
    showLogin();
  };
  $('btn-logout').onclick = async () => {
    try { await api('/api/auth/logout', { method: 'POST' }); } catch { /* ignore */ }
    state.token = ''; state.user = null; state.status = null; state.updates = null;
    localStorage.removeItem('dsthost_token');
    showLogin();
  };
  document.querySelectorAll('#app-view .nav-item[data-page]').forEach((btn) => {
    btn.onclick = () => navigate(btn.dataset.page);
  });

  // ---------- Boot ----------
  (async () => {
    let restored = false;
    if (state.token) {
      try {
        const me = await api('/api/auth/me');
        if (me.role === 'mod' && me.status === 'approved') {
          state.user = me;
          restored = true;
        } else {
          state.token = '';
          localStorage.removeItem('dsthost_token');
        }
      } catch {
        state.token = '';
        localStorage.removeItem('dsthost_token');
      }
    }
    if (restored) showApp(); else await showLogin();
    setInterval(() => {
      if (state.token && isStaff() && state.page === 'dashboard' && !$('app-view').classList.contains('hidden')) loadStatus();
      if (state.token && isStaff() && state.page === 'users' && !$('app-view').classList.contains('hidden')) {
        // Never re-render the Users page while a form/modal is open: that used to
        // close the Create user panel after ten seconds and wipe typed values.
        const createPanel = document.getElementById('create-user-panel');
        const changePanel = document.getElementById('change-pass-panel');
        const active = document.activeElement;
        const editing = active && ['INPUT', 'SELECT', 'TEXTAREA'].includes(active.tagName);
        const formOpen = (createPanel && !createPanel.classList.contains('hidden')) ||
                         (changePanel && !changePanel.classList.contains('hidden')) ||
                         !!document.querySelector('.modal-backdrop');
        if (!formOpen && !editing) {
          const refresh = document.getElementById('btn-users-refresh');
          if (refresh) refresh.click();
        }
      }
    }, 10000);
  })();
})();

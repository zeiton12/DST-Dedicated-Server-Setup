#!/usr/bin/env python3
"""Generate static UI mockups for DST Hosting Admin, Player and Panel apps."""
import os

ROOT = os.path.dirname(os.path.abspath(__file__))
HTML_DIR = os.path.join(ROOT, "html")
os.makedirs(HTML_DIR, exist_ok=True)

ICONS = {
    "flame": '<path d="M12 3c2.6 3 4.5 5.2 4.5 8.6A4.5 4.5 0 0 1 12 16a4.5 4.5 0 0 1-4.5-4.4C7.5 8.2 9.4 6 12 3Z"/><path d="M8.5 19.5 12 16l3.5 3.5"/><path d="M6 21h12"/>',
    "plug": '<path d="M12 22v-5"/><path d="M9 8V2"/><path d="M15 8V2"/><path d="M18 8v5a6 6 0 0 1-12 0V8Z"/>',
    "rocket": '<path d="M4.5 16.5c-1.5 1.26-2 5-2 5s3.74-.5 5-2c.71-.84.7-2.13-.09-2.91a2.18 2.18 0 0 0-2.91-.09Z"/><path d="m12 15-3-3a22 22 0 0 1 2-3.95A12.88 12.88 0 0 1 22 2c0 2.72-.78 7.5-6 11a22.35 22.35 0 0 1-4 2Z"/><path d="M9 12H4s.55-3.03 2-4c1.62-1.08 5 0 5 0"/><path d="M12 15v5s3.03-.55 4-2c1.08-1.62 0-5 0-5"/>',
    "gauge": '<path d="m12 14 4-4"/><path d="M3.34 19a10 10 0 1 1 17.32 0"/>',
    "archive": '<rect width="20" height="5" x="2" y="3" rx="1"/><path d="M4 8v11a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8"/><path d="M10 12h4"/>',
    "users": '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M22 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/>',
    "shield": '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/><path d="m9 12 2 2 4-4"/>',
    "puzzle": '<path d="M19.439 7.85c-.049.322.059.648.289.878l1.568 1.568c.47.47.706 1.087.706 1.704s-.235 1.233-.706 1.704l-1.611 1.611a.98.98 0 0 1-.837.276c-.47-.07-.802-.48-.968-.925a2.501 2.501 0 1 0-3.214 3.214c.446.166.855.497.925.968a.979.979 0 0 1-.276.837l-1.61 1.61a2.404 2.404 0 0 1-1.705.707 2.402 2.402 0 0 1-1.704-.706l-1.568-1.568a1.026 1.026 0 0 0-.877-.29c-.493.074-.84.504-1.02.968a2.5 2.5 0 1 1-3.237-3.237c.464-.18.894-.527.967-1.02a1.026 1.026 0 0 0-.289-.877l-1.568-1.568A2.402 2.402 0 0 1 1.998 12c0-.617.236-1.234.706-1.704L4.23 8.77c.24-.24.581-.353.917-.303.515.077.877.528 1.073 1.01a2.5 2.5 0 1 0 3.259-3.259c-.482-.196-.933-.558-1.01-1.073-.05-.336.062-.676.303-.917l1.525-1.525A2.402 2.402 0 0 1 12 1.998c.617 0 1.234.236 1.704.706l1.568 1.568c.23.23.556.338.877.29.493-.074.84-.504 1.02-.968a2.5 2.5 0 1 1 3.237 3.237c-.464.18-.894.527-.967 1.02Z"/>',
    "globe": '<circle cx="12" cy="12" r="10"/><path d="M12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0-20"/><path d="M2 12h20"/>',
    "file": '<path d="M10 12.5 8 15l2 2.5"/><path d="m14 12.5 2 2.5-2 2.5"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/><path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z"/>',
    "terminal": '<path d="m4 17 6-6-6-6"/><path d="M12 19h8"/>',
    "home": '<path d="m3 9 9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><polyline points="9 22 9 12 15 12 15 22"/>',
    "key": '<circle cx="7.5" cy="15.5" r="5.5"/><path d="m21 2-9.6 9.6"/><path d="m15.5 7.5 3 3L22 7l-3-3"/>',
    "user": '<path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>',
    "download": '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" x2="12" y1="15" y2="3"/>',
    "upload": '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="17 8 12 3 7 8"/><line x1="12" x2="12" y1="3" y2="15"/>',
    "play": '<polygon points="6 3 20 12 6 21 6 3"/>',
    "check": '<path d="M20 6 9 17l-5-5"/>',
    "clock": '<circle cx="12" cy="12" r="10"/><polyline points="12 6 12 12 16 14"/>',
    "list": '<path d="M8 6h13"/><path d="M8 12h13"/><path d="M8 18h13"/><path d="M3 6h.01"/><path d="M3 12h.01"/><path d="M3 18h.01"/>',
    "x": '<path d="M18 6 6 18"/><path d="m6 6 12 12"/>',
    "warn": '<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><path d="M12 9v4"/><path d="M12 17h.01"/>',
    "copy": '<rect width="14" height="14" x="8" y="8" rx="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/>',
    "refresh": '<path d="M21 12a9 9 0 0 0-9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/><path d="M3 12a9 9 0 0 0 9 9 9.75 9.75 0 0 0 6.74-2.74L21 16"/><path d="M16 16h5v5"/>',
    "eye": '<path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7-10-7-10-7Z"/><circle cx="12" cy="12" r="3"/>',
    "lock": '<rect width="18" height="11" x="3" y="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
    "server": '<rect width="20" height="8" x="2" y="2" rx="2"/><rect width="20" height="8" x="2" y="14" rx="2"/><line x1="6" x2="6.01" y1="6" y2="6"/><line x1="6" x2="6.01" y1="18" y2="18"/>',
    "wifi": '<path d="M5 12.55a11 11 0 0 1 14.08 0"/><path d="M1.42 9a16 16 0 0 1 21.16 0"/><path d="M8.53 16.11a6 6 0 0 1 6.95 0"/><line x1="12" x2="12.01" y1="20" y2="20"/>',
    "plus": '<path d="M5 12h14"/><path d="M12 5v14"/>',
    "trash": '<path d="M3 6h18"/><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6"/><path d="M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/>',
    "search": '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>',
    "arrow": '<path d="M5 12h14"/><path d="m13 6 6 6-6 6"/>',
    "user-plus": '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="19" x2="19" y1="8" y2="14"/><line x1="22" x2="16" y1="11" y2="11"/>',
    "logout": '<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" x2="9" y1="12" y2="12"/>',
    "power": '<path d="M12 2v10"/><path d="M18.4 6.6a9 9 0 1 1-12.77.04"/>',
    "code": '<polyline points="16 18 22 12 16 6"/><polyline points="8 6 2 12 8 18"/>',
    "database": '<ellipse cx="12" cy="5" rx="9" ry="3"/><path d="M3 5v14a9 3 0 0 0 18 0V5"/><path d="M3 12a9 3 0 0 0 18 0"/>',
    "cloud": '<path d="M17.5 19H9a7 7 0 1 1 6.71-9h1.79a4.5 4.5 0 1 1 0 9Z"/>',
    "menu": '<line x1="4" x2="20" y1="12" y2="12"/><line x1="4" x2="20" y1="6" y2="6"/><line x1="4" x2="20" y1="18" y2="18"/>',
    "settings": '<path d="M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.38a2 2 0 0 0-.73-2.73l-.15-.1a2 2 0 0 1-1-1.72v-.51a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2Z"/><circle cx="12" cy="12" r="3"/>',
}


def icon(name):
    return f'<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">{ICONS[name]}</svg>'


def badge(text, kind="", dot=True):
    d = '<span class="dot"></span>' if dot else ""
    return f'<span class="badge {kind}">{d}{text}</span>'


def btn(text, kind="", ico=None, extra=""):
    ic = icon(ico) if ico else ""
    return f'<span class="btn {kind} {extra}">{ic}{text}</span>'


def small_btn(text, kind="", ico=None):
    return btn(text, kind, ico, "sm")


def field(label, value, ph=False, mono=False, focus=False, ico=None, suffix=None):
    cls = "input" + (" mono" if mono else "") + (" focus" if focus else "")
    ic = icon(ico) if ico else ""
    val = f'<span class="ph">{value}</span>' if ph else f'<span>{value}</span>'
    suffix_html = f'<span class="grow"></span>{suffix}' if suffix else ""
    return f'<div class="field"><label>{label}</label><div class="{cls}">{ic}{val}{suffix_html}</div></div>'


def page(title, body):
    return f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>{title}</title>
<link rel="stylesheet" href="../mockups.css">
</head>
<body>
<div class="stage">{body}</div>
</body>
</html>
"""


def brand_mark():
    return f'<span class="brand-mark">{icon("flame")}</span>'


def titlebar(sub):
    return f"""<div class="titlebar"><div class="tb-brand">{brand_mark()}DST Hosting <span class="sub">· {sub}</span></div><div class="tb-actions">—&nbsp;&nbsp;▢&nbsp;&nbsp;✕</div></div>"""


def browser_bar(url):
    lock = icon("lock")
    return f"""<div class="browser-bar"><div class="browser-dots"><i></i><i></i><i></i></div><div class="urlbar"><span class="secure">{lock}</span><span class="url">{url}</span></div></div>"""


def sidebar(kind, active):
    if kind == "admin":
        label = "Admin Console"
        sub = "VPS tools"
        items = [("Connect", "plug", None), ("Install & Update", "rocket", None), ("Server", "gauge", None), ("Saves & Backups", "archive", None)]
        bottom = f"""<div class="side-bottom"><div class="side-card"><div class="label">Last VPS</div><div class="value"><span>203.0.113.10</span>{badge("Online", "ok")}</div></div><div class="side-user"><div class="avatar">A</div><div><div class="name">admin</div><div class="role">Owner</div></div></div></div>"""
    elif kind == "player":
        label = "Player"
        sub = "Connect & play"
        items = [("Home", "home", None), ("Mods", "puzzle", None), ("WireGuard", "shield", None), ("Account", "user", None)]
        bottom = f"""<div class="side-bottom"><div class="side-card"><div class="label">Tunnel</div><div class="value"><span class="mono">10.8.0.5</span>{badge("Up", "ok")}</div></div><div class="side-user"><div class="avatar">P</div><div><div class="name">player_one</div><div class="role">Approved player</div></div></div></div>"""
    else:
        label = "Control panel"
        sub = "203.0.113.10:8080"
        items = [("Dashboard", "gauge", None), ("Users", "users", ("3", "pend")), ("WireGuard", "shield", None), ("Mods", "puzzle", None), ("World", "globe", None), ("Config", "file", None), ("Console & Logs", "terminal", None), ("Backups", "archive", None), ("Public Page", "globe", None)]
        bottom = f"""<div class="side-bottom"><div class="side-card"><div class="label">Server</div><div class="value"><span>Daredevil's World</span>{badge("Online", "ok")}</div></div><div class="side-user"><div class="avatar">A</div><div><div class="name">admin</div><div class="role">Administrator</div></div></div></div>"""
    nav_html = f'<div class="nav-label">Menu</div>'
    for name, ico, count in items:
        cls = "nav-item active" if name == active else "nav-item"
        count_html = ""
        if count:
            ctext, ccls = count
            count_html = f'<span class="count {ccls}">{ctext}</span>'
        nav_html += f'<div class="{cls}">{icon(ico)}<span>{name}</span>{count_html}</div>'
    return f"""<aside class="sidebar"><div class="side-logo">{brand_mark()}<div><div class="logo-name">DST Hosting</div><div class="logo-sub">{label} · {sub}</div></div></div>{nav_html}{bottom}</aside>"""


def app_shell(kind, active, crumb, title, head_right, content):
    titlebar_html = titlebar({"admin": "Admin", "player": "Player", "panel": "Panel"}[kind]) if kind != "panel" else browser_bar("http://203.0.113.10:8080/" + {"Dashboard": "dashboard", "Users": "users", "WireGuard": "wireguard", "Mods": "mods", "World": "world", "Config": "config", "Console & Logs": "console", "Backups": "backups", "Public Page": ""}[active])
    shell = f"""<div class="app-shell">{sidebar(kind, active)}<div class="main"><div class="page-head"><div><div class="crumb">{crumb}</div><h1>{title}</h1></div><div class="head-right">{head_right}</div></div><div class="content">{content}</div></div></div>"""
    return f'<div class="window">{titlebar_html}{shell}</div>'


def auth_page(title, art_headline, art_text, form_html, is_panel=False):
    art = f"""<div class="auth-art"><div><div class="big-logo">{icon("flame")}</div><div style="height:26px"></div><h2>{art_headline}</h2><p>{art_text}</p></div><div class="feature-row"><span class="mini-feature">{icon("shield")}WireGuard tunnel</span><span class="mini-feature">{icon("puzzle")}Mod sync</span><span class="mini-feature">{icon("cloud")}Offline ready</span></div></div>"""
    body = f'<div class="window">{titlebar("Player") if not is_panel else browser_bar("http://203.0.113.10:8080/login")}<div class="auth-layout">{art}<div class="auth-form-side"><div class="auth-card">{form_html}</div></div></div></div>'
    return page(title, body)


screens = {}


def screen(name, title, body):
    screens[name] = (title, body)


# ============================================================
# ADMIN APP
# ============================================================

admin_connect_content = f"""
<div class="split">
  <div class="card">
    <div class="card-head">
      <div><h2>Connect to your VPS</h2><div class="sub">SSH into a fresh Ubuntu or Debian server. The installer prepares DST, WireGuard and the panel for you.</div></div>
      {badge("SSH-2", "info")}
    </div>
    <div class="form-stack">
      <div class="field-grid">
        {field("Host / IP", "203.0.113.10", mono=True, focus=True, ico="server")}
        {field("SSH port", "22", mono=True)}
      </div>
      <div class="field-grid">
        {field("Username", "root", mono=True, ico="user")}
        <div class="field"><label>Authentication</label><div class="input"><span>Password</span><span class="grow"></span><span class="select-arrow">▾</span></div></div>
      </div>
      <div class="field"><label>Password / key passphrase</label><div class="input"><span class="dots">••••••••••••••••</span><span class="grow"></span>{icon("eye")}</div></div>
      <div class="row wrap">
        {btn("Connect", "primary", "plug")}
        {btn("Test connection", "ghost", "wifi")}
        <span class="hint small faint">Passwordless sudo works too. Host key is pinned after you verify it.</span>
      </div>
    </div>
    <div class="divider"></div>
    <div class="section-title">Saved VPS profiles</div>
    <div class="stack gap6">
      <div class="list-item highlight">
        <div class="icon">{icon("server")}</div>
        <div><div class="title">IR-VPS-01 <span class="mono faint small">· 203.0.113.10</span></div><div class="meta">Ubuntu 24.04 · root · last used 2 hours ago</div></div>
        <div class="right">{small_btn("Use", "primary")}</div>
      </div>
      <div class="list-item">
        <div class="icon purple">{icon("server")}</div>
        <div><div class="title">Home lab <span class="mono faint small">· 192.168.70.10</span></div><div class="meta">Ubuntu 22.04 · local network</div></div>
        <div class="right">{small_btn("Use", "ghost")}</div>
      </div>
    </div>
  </div>
  <div class="stack">
    <div class="card">
      <h3>What happens next</h3>
      <div class="dot-list mt14">
        <div class="dot-row">{icon("plug")}<div><b style="color:#dbe9fa">Connect</b><br><span class="muted">Verify the host key, check OS, disk, sudo and egress.</span></div></div>
        <div class="dot-row">{icon("rocket")}<div><b style="color:#dbe9fa">Configure</b><br><span class="muted">Panel admin, mode, ports, cluster and optional Klei token.</span></div></div>
        <div class="dot-row">{icon("download")}<div><b style="color:#dbe9fa">Install</b><br><span class="muted">Packages, SteamCMD, DST 343050, systemd units, UFW and WireGuard.</span></div></div>
        <div class="dot-row">{icon("play")}<div><b style="color:#dbe9fa">Launch</b><br><span class="muted">Panel starts automatically. Open it from the next screen.</span></div></div>
      </div>
    </div>
    <div class="card">
      <h3>VPS requirements</h3>
      <div class="dot-list mt14">
        <div class="dot-row ok">{icon("check")}<div>Ubuntu 22.04 / 24.04 or Debian 12 <span class="muted">(x64)</span></div></div>
        <div class="dot-row ok">{icon("check")}<div>2 vCPU · 2 GB RAM · 5 GB free disk</div></div>
        <div class="dot-row ok">{icon("check")}<div>Outbound internet for install &amp; updates</div></div>
        <div class="dot-row ok">{icon("check")}<div>Public IPv4 + SSH access</div></div>
      </div>
      <div class="callout info mt14">{icon("lock")}<div>Offline mode keeps running without Klei/Steam after install. Online mode additionally needs reachable Klei &amp; Steam.</div></div>
    </div>
    <div class="card">
      <div class="row between"><div><h3>Host key fingerprint</h3><div class="sub">Shown once on first connection</div></div>{badge("Trusted", "ok")}</div>
      <div class="codebox mt10" style="padding:9px 11px">SHA256: 7B3D:9F02:C4E1:88AA:...:A14C</div>
    </div>
  </div>
</div>
"""
screen("admin-connect", "Admin · Connect", app_shell("admin", "Connect", "Admin / Connection", "Connect to your VPS", badge("Disconnected", "warn"), admin_connect_content))

admin_install_content = f"""
<div class="card" style="padding:13px 16px">
  <div class="steps">
    <div class="step done"><span class="num">{icon("check")}</span><span>Connect</span></div>
    <div class="step-line"></div>
    <div class="step active"><span class="num">2</span><span>Configure</span></div>
    <div class="step-line"></div>
    <div class="step"><span class="num">3</span><span>Install</span></div>
    <div class="step-line"></div>
    <div class="step"><span class="num">4</span><span>Start</span></div>
  </div>
  <div class="row between"><span class="muted small">Target: <span class="mono">root@203.0.113.10</span> · Ubuntu 24.04 · 4 GB RAM · 60 GB disk</span><span class="row gap6">{badge("Egress OK", "ok")}{badge("Preflight passed", "info")}</span></div>
</div>
<div class="grid cols-2 mt10" style="grid-template-columns:1.16fr .84fr">
  <div class="card compact">
    <div class="card-head"><div><h2>Server configuration</h2><div class="sub">These values are written once. Existing configs are preserved on updates.</div></div></div>
    <div class="form-stack">
      <div class="field-grid">
        {field("Admin user", "admin", mono=True)}
        {field("Admin password", "c9Ww4LKkQskQ6VQa", mono=True)}
      </div>
      <div class="field-grid three">
        {field("Panel port", "8080", mono=True)}
        {field("WireGuard port", "51820", mono=True)}
        {field("WireGuard address", "10.8.0.1/24", mono=True)}
      </div>
      <div class="field-grid">
        {field("Cluster name", "Cluster_1", mono=True)}
        <div class="field"><label>Server mode</label><div class="segmented"><span class="active">Online</span><span>Offline</span></div></div>
      </div>
      <div class="row gap16">
        <span class="toggle-row"><span class="toggle"></span> Enable Caves shard</span>
        <span class="toggle-row"><span class="toggle on"></span> Start server after install</span>
      </div>
      {field("Klei cluster token", "Optional for offline mode — required for online gifts / browser listing", ph=True)}
      <div class="row mt6">
        {btn("Install &amp; Prepare", "primary", "rocket")}
        {btn("Update Panel", "ghost", "refresh")}
        {btn("Update DST Server", "ghost", "download")}
      </div>
      <div class="hint">First install downloads DST (~3 GB) via SteamCMD; later updates replace only the panel and scripts.</div>
    </div>
  </div>
  <div class="stack">
    <div class="card">
      <h3>Install plan</h3>
      <div class="stack gap6 mt12">
        <div class="row between small"><span class="row gap6">{icon("check")} System packages</span>{badge("Ready", "ok")}</div>
        <div class="row between small"><span class="row gap6">{icon("check")} SteamCMD</span>{badge("Ready", "ok")}</div>
        <div class="row between small"><span class="row gap6">{icon("check")} DST server 343050</span>{badge("62%", "info")}</div>
        <div class="row between small"><span class="row gap6">{icon("check")} systemd units</span>{badge("Ready", "ok")}</div>
        <div class="row between small"><span class="row gap6">{icon("check")} WireGuard hub</span>{badge("Ready", "ok")}</div>
        <div class="row between small"><span class="row gap6">{icon("check")} UFW rules</span>{badge("Ready", "ok")}</div>
        <div class="row between small"><span class="row gap6">{icon("check")} Panel service</span>{badge("Ready", "ok")}</div>
      </div>
    </div>
    <div class="card">
      <h3>Downloads</h3>
      <div class="kv"><span class="k">Panel binary</span><span class="v mono">51 MB</span></div>
      <div class="kv"><span class="k">SteamCMD</span><span class="v mono">12 MB</span></div>
      <div class="kv"><span class="k">DST dedicated server</span><span class="v mono">~3.1 GB</span></div>
      <div class="kv"><span class="k">Time estimate</span><span class="v">3–6 min</span></div>
    </div>
  </div>
</div>
<div class="card" style="margin-top:7px;padding:11px 14px">
  <div class="row between"><h3>Live log</h3><span class="muted small">Streaming from 203.0.113.10</span></div>
  <div class="codebox mt10" style="padding:9px 12px"><span class="c1">22:14:19</span> <span class="c3">[dst-host]</span> Downloading DST dedicated server (app 343050)...
<span class="c1">22:14:24</span> <span class="c2">[steamcmd]</span> Update state (0x61) downloading, progress: 62.4 (11285761 / 3220867211)</div>
</div>
"""
screen("admin-install", "Admin · Install", app_shell("admin", "Install & Update", "Admin / Installer", "Install & Prepare VPS", f'{badge("Connected", "ok")}{btn("Open Panel", "ghost", "globe", "sm")}', admin_install_content))

admin_dashboard_content = f"""
<div class="grid cols-5">
  <div class="stat"><div class="label">VPS</div><div class="value">Online</div><div class="sub">203.0.113.10 · Ubuntu 24.04</div></div>
  <div class="stat"><div class="label">Master shard</div><div class="value" style="color:#7ee7ba">Running</div><div class="sub">PID 16880 · 2h 14m</div></div>
  <div class="stat"><div class="label">Caves shard</div><div class="value" style="color:#7ee7ba">Running</div><div class="sub">PID 25456 · 2h 14m</div></div>
  <div class="stat"><div class="label">Mode</div><div class="value">Online</div><div class="sub">Gifts enabled · Klei reachable</div></div>
  <div class="stat"><div class="label">Mods</div><div class="value">3 <span class="faint" style="font-size:13px;font-weight:500">enabled</span></div><div class="sub">4 uploaded · synced</div></div>
</div>
<div class="grid cols-2 mt14">
  <div class="card">
    <div class="card-head"><div><h2>Server control</h2><div class="sub">Master + Caves are managed as systemd services.</div></div>{badge("All systems running", "ok")}</div>
    <div class="row gap16" style="padding:6px 0 14px">
      <div class="icon" style="width:42px;height:42px;border-radius:12px;display:grid;place-items:center;background:rgba(61,220,151,.12);color:#7ee7ba">{icon("server")}</div>
      <div><div style="font-weight:650">dst-master.service</div><div class="muted small">Listening UDP 10999 · 3/6 players · uptime 2h 14m</div></div>
    </div>
    <div class="row wrap">
      {btn("Stop", "danger", "power")}
      {btn("Restart", "warn", "refresh")}
      {btn("Start", "good", "play")}
      {btn("Open web panel", "ghost", "globe")}
      {btn("Check status", "ghost", "gauge")}
    </div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Updates</h2><div class="sub">Panel payload updates come from this app; DST updates use SteamCMD.</div></div>{badge("Up to date", "ok")}</div>
    <div class="kv"><span class="k">Panel component</span><span class="v">v1.0.0 <span class="muted">· bundled payload</span></span></div>
    <div class="kv"><span class="k">DST dedicated server</span><span class="v">build 19564023</span></div>
    <div class="kv"><span class="k">Last checked</span><span class="v">just now</span></div>
    <div class="row mt14">{btn("Update panel", "primary", "refresh")}{btn("Update DST server", "ghost", "download")}{btn("Check updates", "ghost", "search")}</div>
  </div>
</div>
<div class="grid cols-2 mt14">
  <div class="card">
    <div class="card-head"><div><h2>Ports &amp; health</h2><div class="sub">Checked every 10s over SSH.</div></div>{badge("7 checks", "info")}</div>
    <div class="kv"><span class="k">Master game <span class="mono">10999/udp</span></span><span class="v">{badge("Listening", "ok")}</span></div>
    <div class="kv"><span class="k">Caves game <span class="mono">10998/udp</span></span><span class="v">{badge("Listening", "ok")}</span></div>
    <div class="kv"><span class="k">WireGuard <span class="mono">51820/udp</span></span><span class="v">{badge("Listening", "ok")}</span></div>
    <div class="kv"><span class="k">Web panel <span class="mono">8080/tcp</span></span><span class="v">{badge("Healthy", "ok")}</span></div>
    <div class="kv"><span class="k">Last log line</span><span class="v mono small" style="color:#8ce3ff">Server registered via geo DNS</span></div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Resources</h2><div class="sub">Live from /proc on the VPS.</div></div><span class="muted small">load 0.12</span></div>
    <div class="small muted">CPU <span style="float:right;color:#b9cfe6">14%</span></div>
    <div class="bar-track mt6"><span style="width:14%"></span></div>
    <div class="small muted mt14">RAM <span style="float:right;color:#b9cfe6">1.6 / 4.0 GB</span></div>
    <div class="bar-track mt6"><span style="width:40%"></span></div>
    <div class="small muted mt14">Disk <span style="float:right;color:#b9cfe6">18 / 60 GB</span></div>
    <div class="bar-track mt6"><span style="width:30%"></span></div>
    <div class="callout info mt14" style="padding:8px 10px">{icon("check")}<div>Backups: latest 2h ago · saves are archived before any world replacement.</div></div>
  </div>
</div>
"""
screen("admin-dashboard", "Admin · Server", app_shell("admin", "Server", "Admin / 203.0.113.10", "Server overview", f'{badge("Connected", "ok")}{btn("Open web panel", "primary", "globe", "sm")}', admin_dashboard_content))

admin_saves_content = f"""
<div class="grid cols-2">
  <div class="card">
    <div class="card-head"><div><h2>Download saves from VPS</h2><div class="sub">Packs the cluster folder into a tar.gz and downloads it to your PC.</div></div><div class="icon" style="width:38px;height:38px;border-radius:10px;display:grid;place-items:center;background:rgba(57,208,255,.1);color:#7be1ff">{icon("archive")}</div></div>
    <div class="form-stack">
      <div class="field-grid">
        {field("Cluster", "Cluster_1", mono=True)}
        {field("Shards", "Master + Caves", mono=True)}
      </div>
      <div class="callout info">{icon("check")}<div>Server can stay running; saves are copied atomically from <span class="mono">/home/dst/.klei/DoNotStarveTogether/Cluster_1</span>.</div></div>
      <div class="row">
        {btn("Download Cluster_1 saves (.tgz)", "primary", "download")}
        {btn("Copy path", "ghost", "copy")}
      </div>
      <div class="hint">Last downloaded: never · Last backup on VPS: 2 hours ago (12.4 MB)</div>
    </div>
  </div>
  <div class="stack">
    <div class="card">
      <h3>Quick actions</h3>
      <div class="row wrap mt12">
        {btn("Open web panel", "primary", "globe")}
        {btn("Check status", "ghost", "gauge")}
        {btn("Open backups", "ghost", "archive")}
        {btn("Download panel logs", "ghost", "terminal")}
      </div>
      <div class="kv mt14"><span class="k">Panel URL</span><span class="v mono">http://203.0.113.10:8080</span></div>
      <div class="kv"><span class="k">DNS / domain</span><span class="v">Not needed — IP:port</span></div>
    </div>
    <div class="card" style="border-color:rgba(255,107,107,.24);background:rgba(255,107,107,.035)">
      <div class="card-head"><div><h2 style="color:#ffb3b3">Uninstall DST Hosting</h2><div class="sub">Stops and removes panel/game services and scripts.</div></div>{badge("Danger zone", "danger")}</div>
      <div class="row between">
        <span class="toggle-row"><span class="toggle"></span> Also purge saves, data, server files &amp; WireGuard config</span>
        {btn("Uninstall...", "danger", "trash")}
      </div>
      <div class="hint mt10">Without purge, your cluster saves and panel data stay on the VPS and can be reinstalled later.</div>
    </div>
  </div>
</div>
<div class="card mt14">
  <div class="card-head"><div><h2>VPS backups</h2><div class="sub">Zips stored in <span class="mono">/var/lib/dst-host/backups</span> and managed from the panel.</div></div>{btn("Refresh", "ghost", "refresh", "sm")}</div>
  <table class="table">
    <tr><th>Backup</th><th>Size</th><th>Created</th><th class="right">Action</th></tr>
    <tr><td><div class="row gap6">{icon("archive")}<span class="mono">backup-20261222-211422-8f2a.zip</span> {badge("Latest", "ok")}</div></td><td>12.4 MB</td><td>Today, 21:14</td><td class="right">{small_btn("Download", "ghost", "download")}</td></tr>
    <tr><td><div class="row gap6">{icon("archive")}<span class="mono">backup-20261221-190201-1c7d.zip</span></div></td><td>12.1 MB</td><td>Yesterday, 19:02</td><td class="right">{small_btn("Download", "ghost", "download")}</td></tr>
    <tr><td><div class="row gap6">{icon("archive")}<span class="mono">backup-20261220-153344-b4e1.zip</span></div></td><td>11.8 MB</td><td>Dec 20, 15:33</td><td class="right">{small_btn("Download", "ghost", "download")}</td></tr>
  </table>
</div>
"""
screen("admin-saves", "Admin · Saves", app_shell("admin", "Saves & Backups", "Admin / Data", "Saves & backups", badge("Connected", "ok"), admin_saves_content))


# ============================================================
# PLAYER APP
# ============================================================

login_form = f"""
<h1>Welcome back</h1>
<p class="lead">Sign in with the account you created on this server. No email or verification code.</p>
<div class="form-stack">
  {field("Server URL", "http://203.0.113.10:8080", mono=True, ico="globe")}
  {field("Username", "player_one", mono=True, ico="user")}
  <div class="field"><label>Password</label><div class="input focus"><span class="dots">••••••••••••••</span><span class="grow"></span>{icon("eye")}</div></div>
  {btn("Sign in", "primary", "logout", "lg block")}
</div>
<div class="row mt14" style="gap:10px"><div class="divider grow" style="margin:0"></div><span class="tiny faint">NEW HERE?</span><div class="divider grow" style="margin:0"></div></div>
<div class="mt10">{btn("Create account", "ghost", "user-plus", "block")}</div>
<div class="auth-foot">New accounts stay pending until the server admin approves them.<br>WireGuard config and mod access unlock after approval.</div>
"""
screen("player-login", "Player · Login", auth_page("Player · Login", "Play together, even when the internet isn't.", "One small app for your friends: sign in, wait for admin approval, sync the server's mods, open a private WireGuard tunnel and launch Don't Starve Together.", login_form))

register_form = f"""
<h1>Create account</h1>
<p class="lead">Pick a username and password. No email, no verification link — the server admin approves you manually.</p>
<div class="form-stack">
  {field("Username", "player_two", mono=True, ico="user")}
  {field("Password", "At least 6 characters", ph=True)}
  {field("Confirm password", "Repeat your password", ph=True)}
</div>
<div class="callout info mt14">{icon("shield")}<div>After creating the account you can sign in, but WireGuard config, mod sync and Play unlock only after admin approval.</div></div>
<div class="mt14">{btn("Create account", "primary", "user-plus", "lg block")}</div>
<div class="mt10">{btn("I already have an account", "ghost", "arrow", "block")}</div>
<div class="auth-foot">Server: <span class="mono" style="color:#a9c3df">http://203.0.113.10:8080</span></div>
"""
screen("player-register", "Player · Register", auth_page("Player · Register", "Join the world.", "Registration is open. Your account is created instantly, then the admin reviews it from the panel before unlocking your encrypted tunnel.", register_form))

pending_content = f"""
<div class="card pending-card">
  <div class="pending-icon">{icon("clock")}</div>
  {badge("Awaiting admin review", "pending")}
  <h1 style="font-size:25px;margin:14px 0 6px">You're almost in, player_one</h1>
  <p class="muted" style="max-width:560px;margin:0 auto;line-height:1.6">Your account was created successfully. The server admin needs to approve it before your WireGuard config, mod sync and Play button become available.</p>
  <div class="timeline">
    <div class="tl-step done"><div class="tl-icon">{icon("check")}</div><div><div class="t">Account created</div><div class="m">player_one · just now</div></div></div>
    <div class="tl-step active"><div class="tl-icon">{icon("clock")}</div><div><div class="t">Admin approval</div><div class="m">The admin sees you in Users → Pending</div></div></div>
    <div class="tl-step"><div class="tl-icon">{icon("lock")}</div><div><div class="t">WireGuard &amp; mods</div><div class="m">Unlocked automatically after approval</div></div></div>
  </div>
  <div class="row" style="justify-content:center;margin-top:22px;gap:10px">
    {btn("Refresh status", "primary", "refresh")}
    {btn("Sign out", "ghost", "logout")}
  </div>
  <div class="auth-foot">This screen checks automatically every 10 seconds.<br>Server: <span class="mono" style="color:#a9c3df">http://203.0.113.10:8080</span></div>
</div>
"""
screen("player-pending", "Player · Pending approval", f'<div class="window">{titlebar("Player")}<div class="center-wrap">{pending_content}</div></div>')

player_home_content = f"""
<div class="player-hero">
  <div>
    <div class="row gap6">{badge("Approved", "ok")}{badge("Online mode", "info")}{badge("Caves enabled", "")}</div>
    <h2 style="margin-top:12px">Daredevil's World</h2>
    <div class="muted">Server online · 3 players connected · Cluster_1</div>
  </div>
  <div>{btn("Play Don't Starve Together", "gold", "play", "lg big-play")}</div>
</div>
<div class="row between mt12" style="padding:0 4px">
  <div class="conn-box grow"><span class="muted small">In-game console connect</span><code>c_connect("10.8.0.1", 10999)</code><span class="grow"></span>{small_btn("Copy", "ghost", "copy")}</div>
</div>
<div class="grid cols-3 mt14">
  <div class="stat"><div class="label">Server</div><div class="value" style="color:#7ee7ba">{icon("server")} Online</div><div class="sub">Klei &amp; Steam reachable</div></div>
  <div class="stat"><div class="label">Tunnel</div><div class="value" style="color:#7ee7ba">{icon("shield")} Connected</div><div class="sub">Your IP 10.8.0.5 · endpoint 203.0.113.10:51820</div></div>
  <div class="stat"><div class="label">Mods</div><div class="value" style="color:#8ce3ff">{icon("puzzle")} 3 / 3</div><div class="sub">enabled mods synced · SHA-256 verified</div></div>
</div>
<div class="grid cols-2 mt14">
  <div class="card">
    <div class="card-head"><div><h2>Quick start</h2><div class="sub">Everything is ready — launch the game and join.</div></div>{badge("Ready", "ok")}</div>
    <div class="dot-list">
      <div class="dot-row ok">{icon("check")}<div><b style="color:#dbe9fa">Tunnel is up</b> <span class="muted">— 10.8.0.5 ↔ 10.8.0.1</span></div></div>
      <div class="dot-row ok">{icon("check")}<div><b style="color:#dbe9fa">Mods synced</b> <span class="muted">— 3 enabled mods match the server hashes</span></div></div>
      <div class="dot-row">{icon("play")}<div><b style="color:#dbe9fa">Launch DST</b> <span class="muted">— choose Play Offline during blackouts</span></div></div>
      <div class="dot-row">{icon("terminal")}<div><b style="color:#dbe9fa">Press ~ in game</b> <span class="muted">— paste the c_connect command above</span></div></div>
    </div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Server details</h2><div class="sub">From the panel's public status endpoint.</div></div>{badge("Live", "info")}</div>
    <div class="kv"><span class="k">Cluster</span><span class="v mono">Cluster_1</span></div>
    <div class="kv"><span class="k">Mode</span><span class="v">Online · Klei gifts enabled</span></div>
    <div class="kv"><span class="k">Tunnel server</span><span class="v mono">10.8.0.1:10999</span></div>
    <div class="kv"><span class="k">WireGuard endpoint</span><span class="v mono">203.0.113.10:51820</span></div>
    <div class="kv"><span class="k">Players</span><span class="v">3 / 6 <span class="muted">(2 online now)</span></span></div>
  </div>
</div>
"""
screen("player-home", "Player · Home", app_shell("player", "Home", "Player / Home", "Ready to play", f'{badge("Approved", "ok")}<div class="avatar">P</div>', player_home_content))

player_mods_content = f"""
<div class="card">
  <div class="row between">
    <div class="row gap12">
      <div class="icon" style="width:40px;height:40px;border-radius:11px;display:grid;place-items:center;background:rgba(61,220,151,.12);color:#7ee7ba">{icon("check")}</div>
      <div><h2 style="margin:0;font-size:15px">All server mods are up to date</h2><div class="sub">Last synced 2 minutes ago · 3 enabled mods installed · DST folder <span class="mono" style="color:#9db8d7">E:\\SteamLibrary\\...\\Don't Starve Together\\mods</span></div></div>
    </div>
    {small_btn("Re-check", "ghost", "refresh")}
  </div>
  <div class="progress good mt14"><span style="width:100%"></span></div>
</div>
<div class="card mt14">
  <div class="card-head"><div><h2>Server mods</h2><div class="sub">Only mods enabled on the server are synced. SHA-256 is verified before extraction.</div></div>{badge("3 enabled / 4 uploaded", "info")}</div>
  <table class="table">
    <tr><th>Mod</th><th>Status</th><th>SHA-256</th><th class="right">Action</th></tr>
    <tr>
      <td><div class="row gap6"><div class="icon" style="width:30px;height:30px;border-radius:8px;display:grid;place-items:center;background:rgba(57,208,255,.1);color:#7be1ff">{icon("puzzle")}</div><div><div style="font-weight:600">Global Positions</div><div class="muted small">enabled · client &amp; server</div></div></div></td>
      <td>{badge("Installed", "ok")}</td><td class="mono small">9a3c…e21f</td><td class="right">{badge("Up to date", "ok", dot=False)}</td>
    </tr>
    <tr>
      <td><div class="row gap6"><div class="icon" style="width:30px;height:30px;border-radius:8px;display:grid;place-items:center;background:rgba(139,92,246,.15);color:#c9b6ff">{icon("puzzle")}</div><div><div style="font-weight:600">Combined Status</div><div class="muted small">enabled · HUD status</div></div></div></td>
      <td>{badge("Installed", "ok")}</td><td class="mono small">52d1…77ac</td><td class="right">{badge("Up to date", "ok", dot=False)}</td>
    </tr>
    <tr>
      <td><div class="row gap6"><div class="icon" style="width:30px;height:30px;border-radius:8px;display:grid;place-items:center;background:rgba(255,200,87,.1);color:#ffd166">{icon("puzzle")}</div><div><div style="font-weight:600">Everyone Health Bar</div><div class="muted small">enabled · party health</div></div></div></td>
      <td>{badge("Installed", "ok")}</td><td class="mono small">a7e0…1b6c</td><td class="right">{badge("Up to date", "ok", dot=False)}</td>
    </tr>
    <tr>
      <td><div class="row gap6"><div class="icon" style="width:30px;height:30px;border-radius:8px;display:grid;place-items:center;background:rgba(130,150,178,.1);color:#b6c8df">{icon("puzzle")}</div><div><div style="font-weight:600">Simple Health Bar DST</div><div class="muted small">disabled on server</div></div></div></td>
      <td>{badge("Not enabled", "", dot=False)}</td><td class="mono small">c4b9…02d1</td><td class="right"><span class="muted small">Skipped</span></td>
    </tr>
  </table>
</div>
<div class="callout info mt14">{icon("puzzle")}<div><b>Need mods on another PC?</b> Open this screen on that machine and press Sync enabled mods. The app downloads each mod zip from the panel's public page, verifies its SHA-256 and extracts it into the DST mods folder.</div></div>
"""
screen("player-mods", "Player · Mods", app_shell("player", "Mods", "Player / Mods", "Server mods", f'{badge("Synced", "ok")}<div class="avatar">P</div>', player_mods_content))

player_tunnel_content = f"""
<div class="card wg-status-card">
  <div class="wg-orb">{icon("shield")}</div>
  <div class="grow">
    <div class="row gap6">{badge("Connected", "ok")}<span class="muted small">handshake 8s ago</span></div>
    <h2 style="margin:8px 0 4px;font-size:20px">WireGuard tunnel is active</h2>
    <div class="muted small">Your PC <span class="mono" style="color:#a9dfff">10.8.0.5</span> ↔ server <span class="mono" style="color:#a9dfff">10.8.0.1</span> · endpoint <span class="mono" style="color:#a9dfff">203.0.113.10:51820</span></div>
  </div>
  <div class="row">{btn("Restart", "ghost", "refresh", "sm")}{btn("Stop tunnel", "danger", "power", "sm")}</div>
</div>
<div class="grid cols-2 mt10">
  <div class="card">
    <div class="card-head"><div><h2>Your peer</h2><div class="sub">Only approved accounts receive a peer config.</div></div>{badge("Admin approved", "ok")}</div>
    <div class="kv"><span class="k">Peer name</span><span class="v mono">player_one</span></div>
    <div class="kv"><span class="k">Assigned IP</span><span class="v mono">10.8.0.5 / 24</span></div>
    <div class="kv"><span class="k">Approved</span><span class="v">Today, 21:02 by admin</span></div>
    <div class="kv"><span class="k">Key fingerprint</span><span class="v mono small">4f:9d:c2:11:...:ae:70</span></div>
    <div class="kv"><span class="k">Config file</span><span class="v mono small">%LOCALAPPDATA%\\DSTHosting\\dsthost.conf</span></div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Tunnel actions</h2><div class="sub">The app manages the official WireGuard for Windows tunnel service.</div></div></div>
    <div class="row wrap">{btn("Download my config", "primary", "download")}{btn("Show config", "ghost", "eye")}{btn("Copy endpoint", "ghost", "copy")}</div>
    <div class="divider"></div>
    <div class="kv"><span class="k">WireGuard for Windows</span><span class="v">{badge("Detected", "ok")}</span></div>
    <div class="kv"><span class="k">Tunnel service</span><span class="v mono">dsthost</span></div>
    <div class="callout info mt14">{icon("lock")}<div>If the admin revokes or disables your account, the peer is removed from the server and this tunnel stops authenticating immediately.</div></div>
  </div>
</div>
<div class="card" style="margin-top:7px">
  <div class="card-head"><div><h2>Config preview</h2><div class="sub">Private key is stored locally after download and never shown fully here.</div></div>{badge("Read only", "", dot=False)}</div>
  <div class="codebox">[Interface]
PrivateKey = <span class="c1">••••••••••••••••••••••••••••••••••••••••••••</span>
Address = <span class="c3">10.8.0.5/24</span>
[Peer]
PublicKey = <span class="c5">xR2m...server...public...key...=</span>
Endpoint = <span class="c2">203.0.113.10:51820</span>
AllowedIPs = <span class="c4">10.8.0.0/24</span>
PersistentKeepalive = 25</div>
</div>
"""
screen("player-tunnel", "Player · WireGuard", app_shell("player", "WireGuard", "Player / Tunnel", "WireGuard tunnel", f'{badge("Connected", "ok")}<div class="avatar">P</div>', player_tunnel_content))

player_account_content = f"""
<div class="grid cols-2">
  <div class="card">
    <div class="row gap12">
      <div class="avatar" style="width:52px;height:52px;font-size:18px">P</div>
      <div><div style="font-size:18px;font-weight:700">player_one</div><div class="row gap6 mt6">{badge("Approved", "ok")}{badge("Player", "info")}</div></div>
    </div>
    <div class="divider"></div>
    <div class="kv"><span class="k">Server</span><span class="v mono small">http://203.0.113.10:8080</span></div>
    <div class="kv"><span class="k">Account created</span><span class="v">Today, 20:58</span></div>
    <div class="kv"><span class="k">Approved</span><span class="v">Today, 21:02 by admin</span></div>
    <div class="row mt14">{btn("Sign out", "ghost", "logout")}</div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Approval &amp; access</h2><div class="sub">Controlled by the server admin from the panel.</div></div>{badge("Access active", "ok")}</div>
    <div class="kv"><span class="k">WireGuard peer</span><span class="v">{badge("Released", "ok")} <span class="mono small">10.8.0.5</span></span></div>
    <div class="kv"><span class="k">Mod sync</span><span class="v">{badge("Unlocked", "ok")}</span></div>
    <div class="kv"><span class="k">Server mode</span><span class="v">Online</span></div>
    <div class="callout info mt14">{icon("shield")}<div>Your admin can revoke access at any time. Revoking removes your peer from <span class="mono">wg0</span>; existing configs stop working on the next handshake.</div></div>
  </div>
</div>
<div class="grid cols-2 mt14">
  <div class="card">
    <div class="card-head"><div><h2>Change password</h2><div class="sub">Local account password only — no email recovery.</div></div></div>
    <div class="form-stack">
      {field("Current password", "••••••••••••", ph=False)}
      {field("New password", "At least 6 characters", ph=True)}
      {field("Confirm new password", "Repeat new password", ph=True)}
      <div>{btn("Update password", "primary", "key")}</div>
    </div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Application</h2><div class="sub">Player app details.</div></div></div>
    <div class="kv"><span class="k">DST Hosting Player</span><span class="v">v1.0.0</span></div>
    <div class="kv"><span class="k">Server panel</span><span class="v">v1.0.0</span></div>
    <div class="kv"><span class="k">WireGuard tunnel name</span><span class="v mono">dsthost</span></div>
    <div class="kv"><span class="k">Mods folder</span><span class="v mono small">E:\\SteamLibrary\\...\\Don't Starve Together\\mods</span></div>
    <div class="callout info mt14">{icon("refresh")}<div>When the admin updates the server mods, open Mods and press Sync enabled mods again.</div></div>
  </div>
</div>
"""
screen("player-account", "Player · Account", app_shell("player", "Account", "Player / Account", "Account", f'{badge("Approved", "ok")}<div class="avatar">P</div>', player_account_content))


# ============================================================
# WEB PANEL
# ============================================================

panel_login_form = f"""
<h1>Sign in to panel</h1>
<p class="lead">Admin and player accounts are local usernames and passwords. No email, no verification.</p>
<div class="form-stack">
  {field("Username", "admin", mono=True, focus=True, ico="user")}
  <div class="field"><label>Password</label><div class="input"><span class="dots">••••••••••••••••</span><span class="grow"></span>{icon("eye")}</div></div>
  {btn("Sign in", "primary", "logout", "lg block")}
</div>
<div class="callout info mt14">{icon("user-plus")}<div>New players create their own account in the <b>DST Hosting Player</b> app. They stay pending until you approve them in <b>Users</b>.</div></div>
<div class="row between mt18"><span class="auth-note">Server: 203.0.113.10 · panel v1.0.0</span><span class="small" style="color:#8ce3ff">{icon("globe")} Public page →</span></div>
<div class="auth-foot">Admin panel access is password protected. Put it behind HTTPS or the WireGuard tunnel in production.</div>
"""
screen("panel-login", "Panel · Login", auth_page("Panel · Login", "Control the world.", "Approve players, manage mods, create worlds, run console commands and keep every save backed up — all from one dark panel on your VPS.", panel_login_form, is_panel=True))

panel_dashboard_content = f"""
<div class="grid cols-4">
  <div class="stat"><div class="label">Master shard</div><div class="value" style="color:#7ee7ba">{icon("check")} Running</div><div class="sub">pid 16880 · active/running</div></div>
  <div class="stat"><div class="label">Caves shard</div><div class="value" style="color:#7ee7ba">{icon("check")} Running</div><div class="sub">pid 25456 · active/running</div></div>
  <div class="stat"><div class="label">Server mode</div><div class="value">Online</div><div class="sub">Klei/Steam · gifts enabled</div></div>
  <div class="stat"><div class="label">Players</div><div class="value">3 / 6</div><div class="sub">2 online · 2 approved · 3 pending</div></div>
</div>
<div class="grid cols-2 mt14">
  <div class="card">
    <div class="card-head"><div><h2>Server control</h2><div class="sub">systemd services on the VPS · writes apply immediately.</div></div>{badge("All systems running", "ok")}</div>
    <div class="row wrap">
      {btn("Start", "good", "play")}
      {btn("Stop", "danger", "power")}
      {btn("Restart", "warn", "refresh")}
      {btn("Open logs", "ghost", "terminal")}
      {btn("Check updates", "ghost", "search")}
    </div>
    <div class="divider"></div>
    <div class="row between">
      <div><div class="small faint">Mode switch</div><div class="row gap6 mt6"><span class="segmented"><span class="active">Online</span><span>Offline</span></span><span class="muted small">Offline switches to LAN/WireGuard-only and restarts shards.</span></div></div>
      {btn("Apply mode", "ghost", "refresh", "sm")}
    </div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Updates</h2><div class="sub">Panel component is updated from the Windows Admin app.</div></div>{badge("Up to date", "ok")}</div>
    <div class="kv"><span class="k">Panel version</span><span class="v">v1.0.0</span></div>
    <div class="kv"><span class="k">DST server build</span><span class="v">19564023 <span class="muted small">· latest</span></span></div>
    <div class="kv"><span class="k">SteamCMD</span><span class="v">{badge("Available", "ok")}</span></div>
    <div class="row mt14">{btn("Update DST server", "primary", "download")}{btn("Check now", "ghost", "refresh")}</div>
  </div>
</div>
<div class="grid cols-2 mt14">
  <div class="card">
    <div class="card-head"><div><h2>Ports &amp; health</h2><div class="sub">UDP listeners and recent log signal.</div></div>{badge("Healthy", "ok")}</div>
    <div class="kv"><span class="k">Master game <span class="mono">10999/udp</span></span><span class="v">{badge("Listening", "ok")}</span></div>
    <div class="kv"><span class="k">Caves game <span class="mono">10998/udp</span></span><span class="v">{badge("Listening", "ok")}</span></div>
    <div class="kv"><span class="k">WireGuard <span class="mono">51820/udp</span></span><span class="v">{badge("Listening", "ok")}</span></div>
    <div class="kv"><span class="k">Last log</span><span class="v mono small" style="color:#8ce3ff">[00:00:32] Client connected from [LAN] 10.8.0.5</span></div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Resources</h2><div class="sub">VPS load and storage.</div></div><span class="badge">4 vCPU · 4 GB</span></div>
    <div class="small muted">CPU <span style="float:right;color:#b9cfe6">14%</span></div><div class="bar-track mt6"><span style="width:14%"></span></div>
    <div class="small muted mt14">RAM <span style="float:right;color:#b9cfe6">1.6 / 4.0 GB</span></div><div class="bar-track mt6"><span style="width:40%"></span></div>
    <div class="small muted mt14">Disk <span style="float:right;color:#b9cfe6">18 / 60 GB</span></div><div class="bar-track mt6"><span style="width:30%"></span></div>
  </div>
</div>
"""
screen("panel-dashboard", "Panel · Dashboard", app_shell("panel", "Dashboard", "Panel / Server overview", "Dashboard", f'{badge("Panel online", "ok")}<div class="avatar">A</div>', panel_dashboard_content))

panel_users_content = f"""
<div class="card">
  <div class="card-head"><div><div class="row gap6"><h2>Pending approval</h2>{badge("3 waiting", "pending")}</div><div class="sub">Approving creates the player's WireGuard keypair and fixed IP, applies <span class="mono">wg syncconf</span> and unlocks config + mod sync in the Player app.</div></div><span class="badge ok"><span class="dot"></span>Registration open</span></div>
  <div class="stack gap6">
    <div class="list-item highlight">
      <div class="avatar">S</div>
      <div><div class="title">sara</div><div class="meta">registered 12 min ago · player app · waiting for review</div></div>
      <div class="right">{small_btn("Approve", "primary", "check")}{small_btn("Deny", "ghost", "x")}</div>
    </div>
    <div class="list-item highlight">
      <div class="avatar">R</div>
      <div><div class="title">reza</div><div class="meta">registered 28 min ago · player app · waiting for review</div></div>
      <div class="right">{small_btn("Approve", "primary", "check")}{small_btn("Deny", "ghost", "x")}</div>
    </div>
    <div class="list-item">
      <div class="avatar">M</div>
      <div><div class="title">maryam</div><div class="meta">registered 1 hour ago · waiting for review</div></div>
      <div class="right">{small_btn("Approve", "primary", "check")}{small_btn("Deny", "ghost", "x")}</div>
    </div>
  </div>
</div>
<div class="card mt14">
  <div class="card-head"><div><h2>Accounts</h2><div class="sub">Local username/password accounts. No email or verification is required.</div></div><div class="row gap6">{small_btn("Create user", "ghost", "plus")}{small_btn("Change my password", "ghost", "key")}</div></div>
  <table class="table">
    <tr><th>User</th><th>Role</th><th>Status</th><th>WireGuard</th><th>Created</th><th class="right">Actions</th></tr>
    <tr>
      <td><div class="row gap6"><div class="avatar">A</div><b>admin</b> <span class="muted small">(you)</span></div></td>
      <td>{badge("Admin", "info", dot=False)}</td><td>{badge("Approved", "ok")}</td><td><span class="mono small">10.8.0.1</span></td><td class="muted small">Dec 20</td><td class="right">{small_btn("Reset password", "ghost", "key")}</td>
    </tr>
    <tr>
      <td><div class="row gap6"><div class="avatar">P</div><b>player_one</b></div></td>
      <td>{badge("Player", "", dot=False)}</td><td>{badge("Approved", "ok")}</td><td><span class="mono small">10.8.0.2</span> {badge("online", "ok", dot=False)}</td><td class="muted small">Today, 20:58</td><td class="right">{small_btn("Revoke", "ghost", "x")}{small_btn("Reset", "ghost", "key")}</td>
    </tr>
    <tr>
      <td><div class="row gap6"><div class="avatar">F</div><b>friend2</b></div></td>
      <td>{badge("Player", "", dot=False)}</td><td>{badge("Approved", "ok")}</td><td><span class="mono small">10.8.0.3</span></td><td class="muted small">Dec 21</td><td class="right">{small_btn("Revoke", "ghost", "x")}{small_btn("Reset", "ghost", "key")}</td>
    </tr>
  </table>
</div>
<div class="callout info mt14">{icon("shield")}<div><b>Approval gate:</b> pending users can sign in to the Player app and see the waiting screen, but <span class="mono">/api/peers/self</span> returns 404/403 and no WireGuard config is generated until you approve them. Revoking deletes the peer from <span class="mono">wg0</span>.</div></div>
"""
screen("panel-users", "Panel · Users", app_shell("panel", "Users", "Panel / Community", "Users & approvals", f'{badge("3 pending", "pending")}<div class="avatar">A</div>', panel_users_content))

panel_wireguard_content = f"""
<div class="grid cols-4">
  <div class="stat"><div class="label">Interface</div><div class="value" style="color:#7ee7ba">{icon("shield")} wg0</div><div class="sub">up · 10.8.0.1/24</div></div>
  <div class="stat"><div class="label">Listen port</div><div class="value mono">51820</div><div class="sub">UDP · public endpoint</div></div>
  <div class="stat"><div class="label">Server public key</div><div class="value mono" style="font-size:15px">xR2m…sK9Q</div><div class="sub">stored in /var/lib/dst-host</div></div>
  <div class="stat"><div class="label">Peers</div><div class="value">2 <span class="faint" style="font-size:13px;font-weight:500">/ 254</span></div><div class="sub">2 approved · 0 revoked</div></div>
</div>
<div class="card mt14">
  <div class="card-head"><div><h2>WireGuard peers</h2><div class="sub">One peer per approved user. Clients get <span class="mono">10.8.0.0/24</span> as AllowedIPs and connect to <span class="mono">203.0.113.10:51820</span>.</div></div>{badge("wg0 synced", "ok")}{small_btn("Show wg status", "ghost", "terminal")}</div>
  <table class="table">
    <tr><th>Peer</th><th>Assigned IP</th><th>Public key</th><th>Handshake</th><th>Status</th><th class="right">Actions</th></tr>
    <tr>
      <td><div class="row gap6"><div class="avatar">P</div><b>player_one</b></div></td><td class="mono">10.8.0.2 / 24</td><td class="mono small">9aF2…Q1x</td><td class="muted small">8s ago</td><td>{badge("Connected", "ok")}</td>
      <td class="right">{small_btn("Show config", "ghost", "eye")}{small_btn("Revoke", "danger", "x")}</td>
    </tr>
    <tr>
      <td><div class="row gap6"><div class="avatar">F</div><b>friend2</b></div></td><td class="mono">10.8.0.3 / 24</td><td class="mono small">K2p8…mE4</td><td class="muted small">4m ago</td><td>{badge("Idle", "warn")}</td>
      <td class="right">{small_btn("Show config", "ghost", "eye")}{small_btn("Revoke", "danger", "x")}</td>
    </tr>
  </table>
</div>
<div class="grid cols-2 mt14">
  <div class="card">
    <div class="card-head"><div><h2>How access works</h2><div class="sub">Key delivery is tied to your approval decision.</div></div></div>
    <div class="dot-list">
      <div class="dot-row">{icon("user-plus")}<div>Player registers in the Player app → status <b>pending</b>.</div></div>
      <div class="dot-row">{icon("check")}<div>You approve in <b>Users</b> → keypair generated, IP allocated, peer added to <span class="mono">wg0</span>.</div></div>
      <div class="dot-row">{icon("download")}<div>The Player app fetches <span class="mono">/api/peers/self</span> and receives the config only when approved.</div></div>
      <div class="dot-row">{icon("x")}<div>Revoke removes the peer immediately; old configs stop handshaking.</div></div>
    </div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Client config preview</h2><div class="sub">Generated per approved user.</div></div>{badge("Per-user keys", "info", dot=False)}</div>
    <div class="codebox">[Interface]
PrivateKey = <span class="c1">••••••••••••••••••••••••••••••••••••••••</span>
Address = <span class="c3">10.8.0.2/24</span>

[Peer]
PublicKey = <span class="c5">xR2m…server…public…key…=</span>
Endpoint = <span class="c2">203.0.113.10:51820</span>
AllowedIPs = <span class="c4">10.8.0.0/24</span>
PersistentKeepalive = 25</div>
  </div>
</div>
"""
screen("panel-wireguard", "Panel · WireGuard", app_shell("panel", "WireGuard", "Panel / Network", "WireGuard", f'{badge("wg0 up", "ok")}<div class="avatar">A</div>', panel_wireguard_content))

panel_mods_content = f"""
<div class="grid cols-2" style="grid-template-columns:1.12fr .88fr">
  <div class="card">
    <div class="card-head"><div><h2>Upload mod</h2><div class="sub">A .zip whose root or top folder contains <span class="mono">modinfo.lua</span>. Path traversal and symlinks are rejected.</div></div></div>
    <div class="upload-zone">
      <div class="uz-icon">{icon("upload")}</div>
      <div style="font-weight:600">Drop a mod .zip here or browse</div>
      <div class="muted small mt6">Optional mod name field in the Player/Admin upload dialog</div>
      <div class="row" style="justify-content:center;margin-top:12px">{btn("Browse files", "ghost", "upload", "sm")}</div>
    </div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Mod library</h2><div class="sub">Shared with the public download page.</div></div></div>
    <div class="kv"><span class="k">Uploaded mods</span><span class="v">4</span></div>
    <div class="kv"><span class="k">Enabled on server</span><span class="v">3</span></div>
    <div class="kv"><span class="k">Last upload</span><span class="v">Today, 21:10</span></div>
    <div class="divider"></div>
    <div class="small faint">Public download URL</div>
    <div class="codebox mt6" style="padding:8px 10px">http://203.0.113.10:8080/api/public/mods/&lt;name&gt;/download</div>
    <div class="row mt12">{small_btn("Open public page", "ghost", "globe")}</div>
  </div>
</div>
<div class="card mt14">
  <div class="card-head"><div><h2>Mods</h2><div class="sub">Check the mods to enable, then save. The panel writes <span class="mono">modoverrides.lua</span> and copies mod folders into the server.</div></div><div class="row gap6">{small_btn("Upload", "primary", "upload")}{small_btn("Save enabled mods", "ghost", "check")}</div></div>
  <table class="table">
    <tr><th style="width:36px"></th><th>Mod</th><th>SHA-256</th><th>Size</th><th>Status</th><th class="right">Actions</th></tr>
    <tr>
      <td><span class="toggle on" style="margin-top:4px"></span></td>
      <td><div class="row gap6"><div class="icon" style="width:30px;height:30px;border-radius:8px;display:grid;place-items:center;background:rgba(57,208,255,.1);color:#7be1ff">{icon("puzzle")}</div><div><b>Global Positions</b><div class="muted small">globalpos · modinfo.lua ok</div></div></div></td>
      <td class="mono small">9a3c…e21f</td><td>4.2 MB</td><td>{badge("Enabled", "ok")}</td><td class="right">{small_btn("Download", "ghost", "download")}{small_btn("Delete", "danger", "trash")}</td>
    </tr>
    <tr>
      <td><span class="toggle on" style="margin-top:4px"></span></td>
      <td><div class="row gap6"><div class="icon" style="width:30px;height:30px;border-radius:8px;display:grid;place-items:center;background:rgba(139,92,246,.15);color:#c9b6ff">{icon("puzzle")}</div><div><b>Combined Status</b><div class="muted small">combinedstatus · modinfo.lua ok</div></div></div></td>
      <td class="mono small">52d1…77ac</td><td>1.8 MB</td><td>{badge("Enabled", "ok")}</td><td class="right">{small_btn("Download", "ghost", "download")}{small_btn("Delete", "danger", "trash")}</td>
    </tr>
    <tr>
      <td><span class="toggle on" style="margin-top:4px"></span></td>
      <td><div class="row gap6"><div class="icon" style="width:30px;height:30px;border-radius:8px;display:grid;place-items:center;background:rgba(255,200,87,.1);color:#ffd166">{icon("puzzle")}</div><div><b>Everyone Health Bar</b><div class="muted small">everyhealthbar · modinfo.lua ok</div></div></div></td>
      <td class="mono small">a7e0…1b6c</td><td>860 KB</td><td>{badge("Enabled", "ok")}</td><td class="right">{small_btn("Download", "ghost", "download")}{small_btn("Delete", "danger", "trash")}</td>
    </tr>
    <tr>
      <td><span class="toggle" style="margin-top:4px"></span></td>
      <td><div class="row gap6"><div class="icon" style="width:30px;height:30px;border-radius:8px;display:grid;place-items:center;background:rgba(130,150,178,.1);color:#b6c8df">{icon("puzzle")}</div><div><b>Simple Health Bar DST</b><div class="muted small">simplehealthbar · disabled</div></div></div></td>
      <td class="mono small">c4b9…02d1</td><td>640 KB</td><td>{badge("Not enabled", "", dot=False)}</td><td class="right">{small_btn("Download", "ghost", "download")}{small_btn("Delete", "danger", "trash")}</td>
    </tr>
  </table>
</div>
"""
screen("panel-mods", "Panel · Mods", app_shell("panel", "Mods", "Panel / Content", "Mods", f'{badge("3 enabled", "info")}<div class="avatar">A</div>', panel_mods_content))

panel_world_content = f"""
<div class="grid cols-2">
  <div class="card">
    <div class="card-head"><div><h2>Current world</h2><div class="sub">World settings are applied at world creation; runtime settings live in <span class="mono">cluster.ini</span>.</div></div><div class="row gap6">{badge("Caves enabled", "info")}{badge("World exists", "ok")}</div></div>
    <div class="row between" style="margin-bottom:6px"><div><div class="mono" style="font-size:18px;color:#dff4ff">SURVIVAL_TOGETHER</div><div class="muted small">Master + Caves · generated today</div></div>{icon("globe")}</div>
    <div class="kv"><span class="k">Preset</span><span class="v mono">SURVIVAL_TOGETHER</span></div>
    <div class="kv"><span class="k">Caves shard</span><span class="v">Enabled · UDP 10998</span></div>
    <div class="kv"><span class="k">Save folder</span><span class="v mono small">/home/dst/.klei/.../Master/save</span></div>
    <div class="kv"><span class="k">Files</span><span class="v">cluster.ini · server.ini · worldgenoverride.lua · modoverrides.lua</span></div>
    <div class="row mt14">{btn("Export saves (.zip)", "ghost", "download")}{btn("Import world", "ghost", "upload")}</div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Create new world</h2><div class="sub">Archives the existing save to Backups, then writes fresh worldgen files.</div></div>{badge("Server must be stopped", "warn")}</div>
    <div class="form-stack">
      <div class="field-grid">
        <div class="field"><label>Preset</label><div class="input"><span class="mono">SURVIVAL_TOGETHER</span><span class="grow"></span><span class="select-arrow">▾</span></div></div>
        {field("Seed", "Optional seed", ph=True, mono=True)}
      </div>
      <div class="row gap16"><span class="toggle-row"><span class="toggle on"></span> Enable Caves shard</span><span class="muted small">Adds the Caves server process</span></div>
      <div class="callout">{icon("warn")}<div>Existing world saves are archived first. This cannot be undone from the panel without restoring a backup. Start the server after creating the world to generate it.</div></div>
      <div>{btn("Create world", "warn", "globe")}</div>
    </div>
  </div>
</div>
<div class="card mt14">
  <div class="card-head"><div><h2>Worldgen preview</h2><div class="sub">Written to <span class="mono">Master/worldgenoverride.lua</span> and <span class="mono">Caves/worldgenoverride.lua</span>.</div></div>{badge("Lua overrides", "", dot=False)}</div>
  <div class="codebox">return {{
    override_enabled = true,
    preset = <span class="c2">"SURVIVAL_TOGETHER"</span>,
    seed = <span class="c2">"s1"</span>,
    overrides = {{
        [<span class="c3">"world_size"</span>] = <span class="c4">"large"</span>,
        [<span class="c3">"pvp"</span>] = <span class="c5">false</span>,
    }},
}}</div>
</div>
"""
screen("panel-world", "Panel · World", app_shell("panel", "World", "Panel / Content", "World", f'{badge("Master + Caves", "info")}<div class="avatar">A</div>', panel_world_content))

panel_config_content = f"""
<div class="split">
  <div class="card">
      <div class="card-head"><div><h2>Config files</h2><div class="sub">Validated as INI · .bak kept on save</div></div><div class="file-tabs"><span class="file-tab active">cluster.ini</span><span class="file-tab">Master/server.ini</span><span class="file-tab">Caves/server.ini</span></div></div>
    <div class="editor">
      <div class="ln"><span class="no">1</span><span class="cmt">[GAMEPLAY]</span></div>
      <div class="ln"><span class="no">2</span><span class="key">game_mode</span> = <span class="val">survival</span></div>
      <div class="ln"><span class="no">3</span><span class="key">max_players</span> = <span class="val">6</span></div>
      <div class="ln"><span class="no">4</span><span class="key">pvp</span> = <span class="val">false</span></div>
      <div class="ln"><span class="no">5</span><span class="key">pause_when_empty</span> = <span class="val">true</span></div>
      <div class="ln"><span class="no">6</span></div>
      <div class="ln"><span class="no">7</span><span class="cmt">[NETWORK]</span></div>
      <div class="ln"><span class="no">8</span><span class="key">lan_only_cluster</span> = <span class="val">false</span></div>
      <div class="ln"><span class="no">9</span><span class="key">cluster_password</span> =</div>
      <div class="ln"><span class="no">10</span><span class="key">cluster_description</span> =</div>
      <div class="ln"><span class="no">11</span><span class="key">cluster_name</span> = <span class="val">Daredevil's World</span></div>
      <div class="ln"><span class="no">12</span><span class="key">offline_cluster</span> = <span class="val">false</span></div>
      <div class="ln"><span class="no">13</span><span class="key">cluster_language</span> = <span class="val">en</span></div>
      <div class="ln"><span class="no">14</span></div>
      <div class="ln"><span class="no">15</span><span class="cmt">[MISC]</span></div>
      <div class="ln"><span class="no">16</span><span class="key">console_enabled</span> = <span class="val">true</span></div>
      <div class="ln"><span class="no">17</span></div>
      <div class="ln"><span class="no">18</span><span class="cmt">[SHARD]</span></div>
      <div class="ln"><span class="no">19</span><span class="key">shard_enabled</span> = <span class="val">true</span></div>
      <div class="ln"><span class="no">20</span><span class="key">bind_ip</span> = <span class="val">127.0.0.1</span></div>
      <div class="ln"><span class="no">21</span><span class="key">master_port</span> = <span class="val">10888</span></div>
    </div>
    <div class="row between mt14"><span class="muted small">Last saved 5 min ago by <b style="color:#b9cfe6">admin</b></span><div class="row gap6">{btn("Reload", "ghost", "refresh", "sm")}{btn("Save config", "primary", "check", "sm")}</div></div>
  </div>
  <div class="stack">
    <div class="card">
      <div class="card-head"><div><h2>Validation</h2><div class="sub">Parsed before writing.</div></div>{badge("Valid INI", "ok")}</div>
      <div class="dot-list">
        <div class="dot-row ok">{icon("check")}<div>Cluster name present</div></div>
        <div class="dot-row ok">{icon("check")}<div>Mode flags consistent</div></div>
        <div class="dot-row ok">{icon("check")}<div>Shard settings valid</div></div>
      </div>
      <div class="callout info mt14">{icon("refresh")}<div>Some changes require restarting the shard. The panel restarts it automatically after saving mode changes.</div></div>
    </div>
    <div class="card">
      <h3>Common keys</h3>
      <div class="kv"><span class="k mono">max_players</span><span class="v">1–64</span></div>
      <div class="kv"><span class="k mono">offline_cluster</span><span class="v">LAN/VPN only</span></div>
      <div class="kv"><span class="k mono">lan_only_cluster</span><span class="v">hide from browser</span></div>
      <div class="kv"><span class="k mono">PASSWORD</span><span class="v">cluster_password</span></div>
      <div class="kv"><span class="k mono">console_enabled</span><span class="v">remote console</span></div>
    </div>
    <div class="card">
      <div class="card-head"><div><h3>Other files</h3><div class="sub">Open or edit from the tabs above.</div></div></div>
      <div class="dot-list">
        <div class="dot-row">{icon("file")}<div><b>Master/server.ini</b><br><span class="muted small">port 10999 · is_master=true</span></div></div>
        <div class="dot-row">{icon("file")}<div><b>Caves/server.ini</b><br><span class="muted small">port 10998 · master_server_port 27017</span></div></div>
      </div>
    </div>
  </div>
</div>
"""
screen("panel-config", "Panel · Config", app_shell("panel", "Config", "Panel / Server", "Config files", f'{badge("Valid INI", "ok")}<div class="avatar">A</div>', panel_config_content))

panel_console_content = f"""
<div class="card">
  <div class="card-head"><div><h2>Server console</h2><div class="sub">Commands are written to the shard's stdin FIFO and output appears in the log below.</div></div>{badge("console_enabled = true", "ok", dot=False)}</div>
  <div class="row gap6">
    <select class="input" style="width:130px"><option>Master</option></select>
    <div class="input focus grow mono"><span class="ph">c_announce("Server restarting in 5 minutes")</span><span class="caret"></span></div>
    {btn("Send", "primary", "terminal")}
  </div>
  <div class="row wrap mt10 gap6">
    <span class="muted small">Quick commands</span>
    <span class="kbd">c_save()</span>
    <span class="kbd">c_announce("hi")</span>
    <span class="kbd">c_listallplayers()</span>
    <span class="kbd">c_shutdown(true)</span>
    <span class="kbd">c_rollback(1)</span>
  </div>
</div>
<div class="card mt14">
  <div class="card-head"><div><h2>Logs — Master</h2><div class="sub">journalctl -u dst-master · last 300 lines</div></div><div class="row gap6"><span class="badge info"><span class="dot"></span>Live tail</span>{small_btn("Load logs", "ghost", "refresh")}</div></div>
  <div class="codebox console-lines"><span class="c1">22:14:02</span> [dst-host] Starting Don't Starve Together dedicated server...
<span class="c1">22:14:03</span> [200] Starting Dedicated Server
<span class="c1">22:14:07</span> [Shard] Starting master shard
<span class="c1">22:14:21</span> Sim paused
<span class="c1">22:14:27</span> Server registered via geo DNS in eu-central-1
<span class="c1">22:14:29</span> [Shard] Secondary shard Caves(3145984190) connected: [LAN] 127.0.0.1
<span class="c1">22:14:30</span> [Shard] Secondary Caves(3145984190) ready!
<span class="c1">22:14:30</span> World 3145984190(Caves) is now connected
<span class="c1">22:14:31</span> [SyncWorldSettings] Sending master world settings...
<span class="c1">22:14:43</span> [Shard] Read save location file for (KU_t3V5-voO)
<span class="c1">22:14:45</span> [ClientObject] Initialized (authenticated) on server: userid=KU_t3V5-voO
<span class="c1">22:14:51</span> [P2P] Received from 10.8.0.5 &lt;76561198994824405&gt;
<span class="c1">22:14:59</span> [Shard] Read save location file for (OU_7f1c…)
<span class="c1">22:15:03</span> Client connected from [LAN] 10.8.0.5 — player_one
<span class="c1">22:15:04</span> <span class="c2">Resuming user session...</span></div>
</div>
"""
screen("panel-console", "Panel · Console", app_shell("panel", "Console & Logs", "Panel / Operations", "Console & logs", f'{badge("Master active", "ok")}<div class="avatar">A</div>', panel_console_content))

panel_backups_content = f"""
<div class="grid cols-4">
  <div class="stat"><div class="label">Latest backup</div><div class="value">2h ago</div><div class="sub">backup-20261222-211422-8f2a.zip</div></div>
  <div class="stat"><div class="label">Stored backups</div><div class="value">4</div><div class="sub">in /var/lib/dst-host/backups</div></div>
  <div class="stat"><div class="label">Total size</div><div class="value">47 MB</div><div class="sub">zips of Cluster_1</div></div>
  <div class="stat"><div class="label">Last restore</div><div class="value">Never</div><div class="sub">safety backup kept on change</div></div>
</div>
<div class="card mt14">
  <div class="card-head"><div><h2>Backups</h2><div class="sub">Create a zip of the cluster at any time. Restore requires the server to be stopped.</div></div><div class="row gap6">{small_btn("Refresh", "ghost", "refresh")}{small_btn("Create backup", "primary", "archive")}</div></div>
  <table class="table">
    <tr><th>Backup</th><th>Size</th><th>Created</th><th>Status</th><th class="right">Actions</th></tr>
    <tr>
      <td><div class="row gap6">{icon("archive")}<span class="mono">backup-20261222-211422-8f2a.zip</span> {badge("Latest", "ok", dot=False)}</div></td><td>12.4 MB</td><td>Today, 21:14</td><td>{badge("Complete", "ok")}</td>
      <td class="right">{small_btn("Download", "ghost", "download")}{small_btn("Restore", "warn", "refresh")}{small_btn("Delete", "danger", "trash")}</td>
    </tr>
    <tr>
      <td><div class="row gap6">{icon("archive")}<span class="mono">backup-20261221-190201-1c7d.zip</span></div></td><td>12.1 MB</td><td>Yesterday, 19:02</td><td>{badge("Complete", "ok")}</td>
      <td class="right">{small_btn("Download", "ghost", "download")}{small_btn("Restore", "warn", "refresh")}{small_btn("Delete", "danger", "trash")}</td>
    </tr>
    <tr>
      <td><div class="row gap6">{icon("archive")}<span class="mono">backup-20261220-153344-b4e1.zip</span></div></td><td>11.8 MB</td><td>Dec 20, 15:33</td><td>{badge("Complete", "ok")}</td>
      <td class="right">{small_btn("Download", "ghost", "download")}{small_btn("Restore", "warn", "refresh")}{small_btn("Delete", "danger", "trash")}</td>
    </tr>
    <tr>
      <td><div class="row gap6">{icon("archive")}<span class="mono">backup-20261219-131129-7a9e.zip</span></div></td><td>10.7 MB</td><td>Dec 19, 13:11</td><td>{badge("Complete", "ok")}</td>
      <td class="right">{small_btn("Download", "ghost", "download")}{small_btn("Restore", "warn", "refresh")}{small_btn("Delete", "danger", "trash")}</td>
    </tr>
  </table>
</div>
<div class="callout info mt14">{icon("shield")}<div><b>Before restore:</b> stop the server (or the panel refuses), a safety backup is kept, and the cluster folder is replaced atomically. Download a copy to your PC from the Admin app too.</div></div>
"""
screen("panel-backups", "Panel · Backups", app_shell("panel", "Backups", "Panel / Operations", "Backups", f'{badge("Panel online", "ok")}<div class="avatar">A</div>', panel_backups_content))

panel_public_content = f"""
<div class="card hero">
  <div class="row between">
    <div>
      <div class="row gap6">{badge("Online", "ok")}{badge("3 / 6 players", "info")}{badge("Cluster_1", "")}{badge("Online mode · Klei gifts", "gold")}</div>
      <h2 style="font-size:26px;margin:14px 0 6px">Daredevil's World</h2>
      <div class="muted" style="max-width:600px;line-height:1.55">A Don't Starve Together server hosted on an Iranian VPS. Get the mods below, open the Player app, and join your friends — the WireGuard tunnel works even when Steam and Klei are unreachable.</div>
    </div>
    <div style="text-align:right"><div class="small faint">Tunnel server</div><div class="mono" style="font-size:18px;color:#a9e6ff;margin-top:4px">10.8.0.1:10999</div><div class="muted small mt6">Panel v1.0.0 · online</div></div>
  </div>
</div>
<div class="section-head mt18"><h3>Server mods</h3><span class="muted small">Download and enable these in DST before joining</span></div>
<div class="grid cols-3">
  <div class="card">
    <div class="row between"><div class="row gap6"><div class="icon" style="width:36px;height:36px;border-radius:10px;display:grid;place-items:center;background:rgba(57,208,255,.1);color:#7be1ff">{icon("puzzle")}</div><div><b>Global Positions</b><div class="muted small">4.2 MB · enabled</div></div></div>{badge("Zip", "info", dot=False)}</div>
    <div class="small muted mt12" style="line-height:1.55">Show everyone's position on the map. Uploaded by the admin and served directly from this VPS.</div>
    <div class="row between mt14"><span class="mono tiny faint">SHA 9a3c…e21f</span>{small_btn("Download", "primary", "download")}</div>
  </div>
  <div class="card">
    <div class="row between"><div class="row gap6"><div class="icon" style="width:36px;height:36px;border-radius:10px;display:grid;place-items:center;background:rgba(139,92,246,.15);color:#c9b6ff">{icon("puzzle")}</div><div><b>Combined Status</b><div class="muted small">1.8 MB · enabled</div></div></div>{badge("Zip", "info", dot=False)}</div>
    <div class="small muted mt12" style="line-height:1.55">A combined HUD for world and player status.</div>
    <div class="row between mt14"><span class="mono tiny faint">SHA 52d1…77ac</span>{small_btn("Download", "primary", "download")}</div>
  </div>
  <div class="card">
    <div class="row between"><div class="row gap6"><div class="icon" style="width:36px;height:36px;border-radius:10px;display:grid;place-items:center;background:rgba(255,200,87,.1);color:#ffd166">{icon("puzzle")}</div><div><b>Everyone Health Bar</b><div class="muted small">860 KB · enabled</div></div></div>{badge("Zip", "info", dot=False)}</div>
    <div class="small muted mt12" style="line-height:1.55">See party health bars above players.</div>
    <div class="row between mt14"><span class="mono tiny faint">SHA a7e0…1b6c</span>{small_btn("Download", "primary", "download")}</div>
  </div>
</div>
<div class="grid cols-2 mt18">
  <div class="card">
    <div class="card-head"><div><h2>Join the server</h2><div class="sub">Use the DST Hosting Player app for automatic mod sync and the WireGuard tunnel.</div></div>{badge("Player app", "info", dot=False)}</div>
    <div class="dot-list">
      <div class="dot-row">{icon("user-plus")}<div>Create an account in the Player app — wait for the admin to approve it.</div></div>
      <div class="dot-row">{icon("puzzle")}<div>Press <b>Sync enabled mods</b>; the app downloads from this page and checks SHA-256.</div></div>
      <div class="dot-row">{icon("shield")}<div>Download your WireGuard config, start the tunnel, then launch DST.</div></div>
    </div>
    <div class="conn-box mt14"><code>c_connect("10.8.0.1", 10999)</code><span class="grow"></span>{small_btn("Copy", "ghost", "copy")}</div>
  </div>
  <div class="card">
    <div class="card-head"><div><h2>Offline / blackout ready</h2><div class="sub">What still works when Steam or Klei is unreachable.</div></div>{badge("WireGuard", "ok")}</div>
    <div class="dot-list">
      <div class="dot-row ok">{icon("check")}<div>Domestic Iran routing: Player ↔ VPS</div></div>
      <div class="dot-row ok">{icon("check")}<div>Offline cluster mode: no Klei/Steam required</div></div>
      <div class="dot-row ok">{icon("check")}<div>Mods served from the VPS, hashes verified</div></div>
      <div class="dot-row ok">{icon("check")}<div>Steam Offline + Play Offline in DST</div></div>
    </div>
  </div>
</div>
"""
public_shell = f"""<div class="window">{browser_bar("http://203.0.113.10:8080/")}<div class="app-shell"><div class="main"><div class="page-head"><div><div class="crumb">PUBLIC SERVER PAGE · NO LOGIN REQUIRED</div><h1>DST Hosting</h1></div><div class="head-right">{badge("Server online", "ok")}{btn("Panel login", "primary", "logout", "sm")}</div></div><div class="content">{panel_public_content}</div></div></div></div>"""
screen("panel-public", "Panel · Public page", public_shell)


def main():
    for name, (title, body) in screens.items():
        path = os.path.join(HTML_DIR, name + ".html")
        with open(path, "w", encoding="utf-8") as f:
            f.write(page(title, body))
    print(f"Generated {len(screens)} screens in {HTML_DIR}")
    for name in screens:
        print(" -", name)


if __name__ == "__main__":
    main()

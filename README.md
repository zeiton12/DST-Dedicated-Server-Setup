# DST Dedicated Server Setup

Windows **Tauri Admin app** + **Tauri Player app** + self-hosted Linux VPS **web panel** for running a Don't Starve Together dedicated server.

> **Offline installation is not included in this version.** This release supports normal online installation (the VPS downloads DST app `343050` with SteamCMD) and an **Offline runtime mode** (WireGuard/LAN after installation). A bundled/air-gapped **Offline installation** that uploads pre-downloaded DST server files from the Admin app does **not** exist here; the VPS needs outbound internet during installation. `--skip-server-download` only skips the download if `/opt/dst/server` is already preloaded manually.

- **Admin app (`DST Hosting Admin`)** — SSH into a Linux VPS with pinned host-key verification, run preflight checks, install / update / uninstall, start/stop/restart shards, download cluster saves, manage VPS backups, **detect local DST mods from the game mods folder and Steam Workshop and upload selected mods to the server with a LocalShare-style progress card, or pick a mod ZIP manually to preview its name before confirming upload**, and open/sign in to the web panel. Embeds the Linux panel binary and installer script, so it is a single standalone `.exe`.
- **Player app (`DST Hosting Player`)** — Register or sign in with the panel URL, wait in a pending-approval screen until the admin approves the account, **check the local DST mods folder against server-required mods, download only missing mods with a LocalShare-style progress card and verify SHA-256 before installing**, **Import worlds from this PC into the server's Hosting saved worlds** (auto-detected saves or a manual ZIP with upload progress), download/save your WireGuard config, start/stop the WireGuard tunnel, launch DST, and copy `c_connect`.
- **Portable desktop behavior** — both Windows apps are standalone portable `.exe` builds. Closing them with **X** hides them to the system tray; **Quit (stop app)** in the tray menu is the only way to exit. Launching the `.exe` while an instance is already running focuses the existing window instead of starting a second copy.
- **VPS web panel** — ASP.NET Core self-contained single binary + SQLite + embedded dark UI (`http://VPS_IP:8080`). Login page and public page offer the uploaded **DST Hosting Player** download; public status & mod downloads; login for Dashboard, Hosting (worlds/settings/forest/caves/presets/rollback), user approvals, WireGuard peers, console/logs, commands/help, backups, and update checks.
- **VPS installer** — `scripts/install.sh`: Debian/Ubuntu x64. Installs packages, SteamCMD, DST dedicated server (app 343050), creates `dst` user, configures cluster, systemd units (`dst-master`, `dst-caves`, `dst-panel`), WireGuard hub `10.8.0.1/24` (UDP 51820), UFW rules. The Admin app embeds the Player client and installer installs it to `/opt/dst-host/client/DST-Hosting-Player.exe` for the login-page download. Idempotent updates, uninstall / purge, `--dry-run`.
- **Online mode** — direct internet join, no WireGuard/tunnel required. The server is searchable in DST's browser (with a Klei token) and protected by an auto-generated join password visible to approved players in the Player app and web panel. WireGuard is always stopped/disabled and its UDP port is closed in online mode.
- **Offline / blackout mode** — dedicated server runs with `offline_cluster=true` + `-offline` (no Steam/Klei required, LAN-only). Approved players get WireGuard configs and join with `c_connect("10.8.0.1", 10999)` through "Play Offline"; `10.8.0.0/24` peers are seen as local by DST.
- **No ZeroTier required** — the panel manages WireGuard peers/keys for offline mode and hands per-user configs to approved players only. The Player app bundles the official WireGuard installer and installs it from inside the app.

## Player account & approval flow

1. **Player registers** in `DST Hosting Player` with this panel's URL + a username/password (no email or verification). The account starts as `pending`; the app shows the pending screen and polls `/api/auth/me`.
2. While pending, the account can sign in and see the waiting screen, but `/api/peers/self` returns `403` and no WireGuard config exists.
3. **Admin approves** the player in the web panel → **Users → Pending approval**. Approval unlocks server access (online password or offline WireGuard peer), mod sync and Play in the Player app.
   - **Online mode:** no WireGuard is used. The Player app shows the server address, cluster name and auto-generated join password for approved accounts; players search the server in DST or use `c_connect("VPS_IP", 10999)`.
   - **Offline mode:** approval provisions a WireGuard keypair and fixed `10.8.0.x` address, writes it into `wg0`, and unlocks the config/tunnel page.
4. **Player (offline mode)** opens **WireGuard**, installs WireGuard from the app if needed, saves their config to `%LOCALAPPDATA%\DSTHosting\dsthost.conf`, starts the tunnel (Windows admin prompt), launches DST, chooses **Play Offline**, and runs `c_connect("10.8.0.1", 10999)` in the console (`~`).
5. **Deny / Revoke** blocks login/tokens and removes the peer from `wg0`. The panel can open/close player registration from **Users**. Admin-created player accounts are approved immediately and receive a peer.

## Layout

```
src/DSTHosting.Core       Shared models, INI/Lua writers, hashing/passwords, mod zip import, Panel API client
src/DSTHosting.Panel      ASP.NET Core panel binary (API + embedded web UI + Linux/Mock server control)
apps/admin-app            Tauri Admin console (React + TypeScript + Rust/ssh2 backend)
apps/player-app           Tauri Player client (React + TypeScript + Rust/sha2/zip backend)
apps/shared/ui.css        Shared ink-and-embers field-ledger theme for Admin and Player (light/dark, reduced motion)
scripts/install.sh        Self-contained VPS installer/updater/uninstaller
build/build.ps1           Release publish script (Linux panel, Tauri apps, zip)
build/smoke-test.sh       End-to-end API smoke test against the panel in mock mode
mockups/                  Approved UI mockups and screenshots (reference only)
dist/                     Build artifacts (generated by build/build.ps1)
```

## Build

Requirements: .NET 10 SDK, Node.js/npm, Rust (MSVC toolchain + VS Build Tools), and Tauri CLI (`cargo install tauri-cli --version "^2"` or `cargo tauri --version`).

```powershell
# from E:\DST Hosting
.\build\build.ps1
```

Outputs:
- `dist/panel-linux/dst-panel` — Linux x64 self-contained single-file panel.
- `dist/admin-app/DST Hosting Admin.exe` — standalone Tauri Admin app with embedded fresh panel binary + installer.
- `dist/player-app/DST Hosting Player.exe` — standalone Tauri Player app.
- `dist/DSTHosting-windows-x64.zip` — zip containing both apps.

Development builds:

```powershell
dotnet test tests/DSTHosting.Tests/DSTHosting.Tests.csproj

cd apps\admin-app;  npm install; cargo tauri dev
cd apps\player-app; npm install; cargo tauri dev
```

> Note: `NuGet.config` adds `local-packages/` as a package source with a pre-fetched
> `microsoft.netcore.app.host.linux-x64` package, because nuget.org timed out on this network.
> On a normal connection it is safe to remove both.

## VPS install (via Admin app)

1. Run `DST Hosting Admin.exe`.
2. **Connect**: enter host/IP, SSH port, user, password or private key. The host key fingerprint is shown and pinned after you verify it; future connections verify it automatically. Non-root users need passwordless sudo.
3. **Install & Update**: if a full installation is already detected on the VPS (panel + DST server), the fresh installer is hidden and only update actions are shown. On a fresh VPS, optionally run **Preflight**; set panel admin credentials, panel port, WireGuard port/address, cluster, online/offline mode, Caves, start-server flag and optional Klei token. Click **Install & Prepare**.
   - Uploads the embedded `dst-panel`, Player client and `install.sh` and streams the installer log live.
   - First install downloads the DST dedicated server (~3 GB) via SteamCMD and can take several minutes.
   - **Update Panel** re-uploads and replaces only the panel binary/scripts. **Check updates** forces a fresh SteamCMD app-info query; **Update DST Server** appears only when the latest app 343050 build differs from the installed build, then runs SteamCMD update (stopping/restarting running shards if needed).
4. On success the app auto signs in to the web panel (admin credentials entered above) and stores the panel session token locally.
5. **Server**: dashboard shows VPS, Master/Caves status, mode, mods, ports, resources and updates; buttons call `/api/server/start|stop|restart` via the panel (or over SSH when not signed in).
6. **Saves & Backups**: download the cluster as a `.tgz` to Windows Downloads (server may stay running), list/download server-managed backups, uninstall (optionally purge saves/data/server files/WireGuard config).

## Web panel pages

- **Dashboard** — master/caves service state, mode switcher, updates (**Check updates** forces a live SteamCMD query; **Update DST server** is shown only when a newer build exists), ports health, CPU/RAM/disk metrics.
- **Users & approvals** — pending registration queue (Approve / Deny), open/close registration, user table with status, linked WireGuard peer, reset password, revoke, delete, create user, change own password.
- **WireGuard** — peer list (account-linked + manual peers), create peer, show client config, copy config, delete peer, `wg show` status.
- **Hosting** — world picker with the active host, saved worlds (including worlds uploaded from the Player app), **Start Server**, **Create new world**, **Load**, **Delete**, and download actions. Opening a host gives **Settings**, **Forest**, **Caves**, **Mods**, and **In-game Rollback** tabs: full DST world-settings schema, presets, per-world mod selection, generate-and-start fresh worlds, and snapshot rollback days.
- Mods are managed from the Windows **Admin app** (auto-detect local mods across game mods and Steam Workshop folders → select → upload, plus manual mod ZIP → preview name → confirm upload) and **Player app** (installed/missing check → download only missing). The browser panel has no Mods tab and no raw Config tab.
- **Console & Logs** — run DST console commands per shard, view last 300 log lines.
- **Backups** — create, download, restore, delete server backups (`/var/lib/dst-host/backups`).
- **Public Page** — no-login server status + public mod downloads + Player app download, also reachable by players.
- **Commands & Help** — role-aware command/help reference for Mods and players (`Commands` tab in Player app).

## Player world import

The Player app's **Import** tab uploads an approved player's local DST world into the server's Hosting saved-world list. Uploading never replaces the active server world; after upload, stop the server and **Load** the new saved world from Hosting.

- **Detected worlds** — scans `Documents\Klei\DoNotStarveTogether\<account>\CloudSaves\<world-id>` (Cloud saves) and local/dedicated `Cluster_*` folders for `cluster.ini` plus `Master.zip` or `Master/save`.
- **Manual ZIP** — accepts:
  - CloudSave world folder ZIP: `cluster.ini`, `Master.zip`, optional `Caves.zip`.
  - Cluster folder ZIP: `cluster.ini`, `Master/save/...`, optional `Caves/save/...` and shard override `.lua` files.
  - Saved-world export ZIP downloaded from Hosting: `world.json`, `Master/save/...`, optional `Caves/save/...`.
- **Transport** — the Player app packages the world as a ZIP, uploads it with progress to `POST /api/worlds/import` using the player token (approved accounts only), and the panel normalizes/deduplicates it into the saved-world store. Maximum upload is 300 MB; ZIP extraction rejects traversal/symlink entries and oversized archives.
- **Mods** — mod folder contents are not uploaded with the world. Upload mods separately from the Admin app, then select them in Hosting; imported `modoverrides.lua` references are applied only for mods already present on the server.

## VPS requirements

- Ubuntu 22.04/24.04 (or Debian 12) x64, root or passwordless-sudo SSH access, public IPv4.
- 2 vCPU, 2–4 GB RAM, 15–20 GB SSD (DST server ~3 GB + mods/saves/backups).
- Outbound internet for install (packages, SteamCMD, DST app 343050, Klei token validation in online mode, Workshop mods). Offline mode after install needs no Klei/Steam.
- Ports: SSH 22, panel TCP 8080, WireGuard UDP 51820, DST UDP 10999/10998/27016/27017/8766/8767.
- Online-mode players need no tunnel or WireGuard at all; they use the server password shown by the Player app.
- Offline-mode players get WireGuard installed by the Player app (bundled official MSI); Windows shows UAC prompts for installation and tunnel start.

## Panel smoke test (mock mode)

```bash
# terminal 1 (PowerShell): start panel against local temp data
$env:ASPNETCORE_URLS="http://127.0.0.1:5099"; $env:DSTHOST_MOCK="1";
$env:DSTHOST_DATA_DIR="E:\DST Hosting\.smoke-data\data";
$env:DSTHOST_SERVER_DIR="E:\DST Hosting\.smoke-data\server";
$env:DSTHOST_KLEI_DIR="E:\DST Hosting\.smoke-data\klei";
$env:DSTHOST_ADMIN_USER="admin"; $env:DSTHOST_ADMIN_PASSWORD="secret123";
$env:DSTHOST_PUBLIC_HOST="203.0.113.10";
dotnet run --project src/DSTHosting.Panel

# terminal 2 (Git Bash)
bash build/smoke-test.sh http://127.0.0.1:5099
```

The smoke test covers registration → pending → blocked WireGuard config → admin approval → peer release → revoke, plus users, mods, world, backups, console/logs, config, updates and peer config generation.

## Security notes

- The panel service runs as `root` because it controls systemd, WireGuard and files owned by `dst`. Treat port 8080 as admin-only: strong admin password and optionally restrict port 8080 with UFW or reach it through the WireGuard tunnel.
- Approval gate: pending players cannot fetch a WireGuard config (`403`); revoking deletes their peer and invalidates login/sessions (`401`). Registration can be closed by the admin.
- Host keys are pinned by the Admin app on first verified connection; a changed fingerprint requires explicit replacement confirmation.
- Admin/player panel session tokens are stored in each app's local storage (`localStorage` in the WebView2 profile). Panel admin passwords are not persisted by the apps.
- The panel API enables CORS for desktop clients (`AllowAnyOrigin`); authentication is bearer-token based. Use HTTPS or WireGuard if exposing the panel beyond a trusted network.
- Passwords hashed with PBKDF2-SHA256 (120k iterations); sessions are random 256-bit tokens stored hashed with 30-day expiry.
- Installer writes `/etc/dst-host/panel.env` with mode 600 (contains bootstrap admin password for first run; DB users persist afterwards).
- Mod zips are validated against path traversal/symlink entries and size limits in both the panel and Player app. DST mods still execute Lua — only upload/sync trusted mods.
- Public endpoints: `/api/health`, `/api/auth/config`, `/api/auth/register` (when open), `/api/public/mods`, `/api/public/mods/{name}/download`.

## Known limitations

- First install requires downloading the DST dedicated server (~3 GB) via SteamCMD on the VPS; **offline / air-gapped installation is not included in this version** (`--skip-server-download` exists only if `/opt/dst/server` is manually preloaded).
- Panel **Update DST server** uses SteamCMD on the VPS (needs egress); clients update their own game through Steam.
- Offline/LAN mode requires WireGuard (or physical LAN) for remote players because DST rejects non-local clients.
- Windows apps target Windows 10/11 x64 with WebView2 runtime (preinstalled on Windows 11, usually present on Windows 10).
- The apps release builds are standalone `.exe`s (`cargo tauri build --no-bundle`); MSI/NSIS installers can be produced with `cargo tauri build` when WiX/NSIS downloads are available.
- Changing the panel's registration open/closed setting affects new registrations only; existing pending accounts still need Approve/Deny.
- Switching the server mode updates `cluster.ini`: online mode requires saved Klei token + DST server files, stops/disables WireGuard, ensures a non-empty `cluster_password` (auto-generated, shown to approved users); offline mode requires WireGuard config/keys, clears the join password, starts WireGuard and provisions peers for already-approved players. Missing prerequisites fail before changing the mode.
- The web panel dashboard can rename the DST server list entry, replace the Klei token, and switch Online/Offline from one UI; Admin has separate Save Name / Save Token buttons. Panel updates upload the gzip-compressed panel payload (~50 MB → ~44 MB) plus the gzip-compressed Player client, and release zips use maximum deflate compression.
- Installation does not upload the DST server build; it downloads app 343050 on the VPS. Fully air-gapped install/upload is not implemented yet.

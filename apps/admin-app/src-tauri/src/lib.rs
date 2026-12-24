use base64::Engine;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use ssh2::{ExtendedData, Session};
use std::collections::HashMap;
use std::fs;
use std::io::{Cursor, Read, Write};
use std::net::{TcpStream, ToSocketAddrs};
use std::path::{Path, PathBuf};
use std::process::Command;
use std::sync::{Arc, Mutex};
use std::time::{Duration, SystemTime, UNIX_EPOCH};
use tauri::menu::{Menu, MenuItem};
use tauri::tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent};
use tauri::{AppHandle, Emitter, Manager, State, WindowEvent};

const PANEL_GZ_BYTES: &[u8] = include_bytes!("../resources/dst-panel.gz");
const PLAYER_GZ_BYTES: &[u8] = include_bytes!("../resources/dst-player.exe.gz");
const INSTALL_SH: &str = include_str!("../resources/install.sh");
const MAX_MOD_ZIP_BYTES: u64 = 256 * 1024 * 1024;
const MAX_MOD_EXTRACTED_BYTES: u64 = 512 * 1024 * 1024;
const MAX_MOD_ZIP_ENTRIES: usize = 5000;

#[derive(Clone, Default)]
struct SharedState {
    conn: Arc<Mutex<Option<Conn>>>,
}

struct Conn {
    session: Session,
    host: String,
    username: String,
    port: u16,
    fingerprint: String,
    is_root: bool,
    sudo_ok: bool,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct HostKeyInfo {
    fingerprint: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ConnectParams {
    host: String,
    port: u16,
    username: String,
    auth_type: String,
    #[serde(default)]
    secret: String,
    #[serde(default)]
    key_path: String,
    expected_fingerprint: String,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct ConnectedInfo {
    host: String,
    port: u16,
    username: String,
    fingerprint: String,
    is_root: bool,
    sudo_ok: bool,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct InstallState {
    installed: bool,
    panel_installed: bool,
    dst_installed: bool,
    panel_version: String,
    panel_port: String,
    mode: String,
    cluster: String,
    admin_user: String,
    admin_password: String,
    token_present: bool,
    join_password: String,
    server_name: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct InstallParams {
    admin_user: String,
    admin_password: String,
    panel_port: String,
    wg_port: String,
    wg_address: String,
    cluster: String,
    mode: String,
    caves: bool,
    start_server: bool,
    #[serde(default)]
    token: String,
    #[serde(default)]
    update: bool,
    #[serde(default)]
    update_server: bool,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct InstallResult {
    success: bool,
    output: String,
    exit_code: i32,
}

#[derive(Serialize, Clone)]
struct LogLine {
    line: String,
}

fn emit_line(app: &AppHandle, line: impl Into<String>) {
    let _ = app.emit("admin-log", LogLine { line: line.into() });
}

fn lock_err<T>(e: std::sync::PoisonError<T>) -> String {
    format!("internal state lock error: {e}")
}

fn shell_quote(value: &str) -> String {
    format!("'{}'", value.replace('\'', "'\"'\"'"))
}

fn valid_name(value: &str) -> bool {
    let mut chars = value.chars();
    match chars.next() {
        Some(c) if c.is_ascii_alphanumeric() => {}
        _ => return false,
    }
    value.len() <= 64
        && !value.contains("..")
        && chars.all(|c| c.is_ascii_alphanumeric() || matches!(c, '_' | '.' | '-'))
}

fn open_session(host: &str, port: u16) -> Result<Session, String> {
    let address = format!("{host}:{port}");
    let mut addrs = address
        .to_socket_addrs()
        .map_err(|e| format!("Cannot resolve {address}: {e}"))?;
    let addr = addrs.next().ok_or_else(|| format!("No address found for {address}"))?;
    let stream = TcpStream::connect_timeout(&addr, Duration::from_secs(10))
        .map_err(|e| format!("SSH connection to {address} failed: {e}"))?;
    let _ = stream.set_read_timeout(Some(Duration::from_secs(30)));
    let _ = stream.set_write_timeout(Some(Duration::from_secs(30)));
    let mut session = Session::new().map_err(|e| format!("SSH init failed: {e}"))?;
    session.set_tcp_stream(stream);
    session.set_timeout(20_000);
    session.handshake().map_err(|e| format!("SSH handshake failed: {e}"))?;
    Ok(session)
}

fn host_fingerprint(session: &Session) -> Result<String, String> {
    let (blob, _) = session.host_key().ok_or_else(|| "SSH server did not provide a host key.".to_string())?;
    let digest = Sha256::digest(blob);
    Ok(format!("SHA256:{}", base64::engine::general_purpose::STANDARD_NO_PAD.encode(digest)))
}

fn exec_capture(session: &Session, command: &str, timeout_ms: u32) -> Result<(String, i32), String> {
    session.set_timeout(timeout_ms);
    let mut channel = session.channel_session().map_err(|e| format!("SSH channel failed: {e}"))?;
    channel
        .handle_extended_data(ExtendedData::Merge)
        .map_err(|e| format!("SSH channel setup failed: {e}"))?;
    channel.exec(command).map_err(|e| format!("SSH exec failed: {e}"))?;
    let mut output: Vec<u8> = Vec::new();
    let mut buffer = [0u8; 8192];
    loop {
        match channel.read(&mut buffer) {
            Ok(0) => break,
            Ok(n) => output.extend_from_slice(&buffer[..n]),
            Err(e) => return Err(format!("SSH read failed: {e}")),
        }
    }
    let _ = channel.wait_close();
    let exit = channel.exit_status().unwrap_or(0);
    Ok((String::from_utf8_lossy(&output).to_string(), exit))
}

fn exec_stream(
    app: &AppHandle,
    session: &Session,
    command: &str,
    timeout_ms: u32,
) -> Result<(String, i32), String> {
    session.set_timeout(timeout_ms);
    let mut channel = session.channel_session().map_err(|e| format!("SSH channel failed: {e}"))?;
    channel
        .handle_extended_data(ExtendedData::Merge)
        .map_err(|e| format!("SSH channel setup failed: {e}"))?;
    channel.exec(command).map_err(|e| format!("SSH exec failed: {e}"))?;
    let mut all = String::new();
    let mut pending: Vec<u8> = Vec::new();
    let mut buffer = [0u8; 4096];
    loop {
        match channel.read(&mut buffer) {
            Ok(0) => break,
            Ok(n) => {
                let chunk = String::from_utf8_lossy(&buffer[..n]).to_string();
                all.push_str(&chunk);
                pending.extend_from_slice(&buffer[..n]);
                while let Some(pos) = pending.iter().position(|b| *b == b'\n') {
                    let line_bytes: Vec<u8> = pending.drain(..=pos).collect();
                    let line = String::from_utf8_lossy(&line_bytes).trim_end_matches(['\r', '\n']).to_string();
                    if !line.is_empty() {
                        emit_line(app, line);
                    }
                }
            }
            Err(e) => return Err(format!("SSH read failed: {e}")),
        }
    }
    if !pending.is_empty() {
        let line = String::from_utf8_lossy(&pending).trim_end().to_string();
        if !line.is_empty() {
            emit_line(app, line);
        }
    }
    let _ = channel.wait_close();
    let exit = channel.exit_status().unwrap_or(0);
    Ok((all, exit))
}

fn upload_bytes(
    app: &AppHandle,
    session: &Session,
    remote_path: &str,
    bytes: &[u8],
    label: &str,
) -> Result<(), String> {
    emit_line(app, format!("Uploading {label} ({:.1} MB) to {remote_path}...", bytes.len() as f64 / 1_048_576.0));
    let sftp = session.sftp().map_err(|e| format!("Cannot start SFTP session: {e}"))?;
    let mut file = sftp
        .create(Path::new(remote_path))
        .map_err(|e| format!("Cannot create {remote_path}: {e}"))?;
    let mut written = 0usize;
    let mut next_pct = 25u32;
    while written < bytes.len() {
        let end = (written + 65_536).min(bytes.len());
        file.write_all(&bytes[written..end])
            .map_err(|e| format!("Upload of {label} failed: {e}"))?;
        written = end;
        let pct = ((written as f64 / bytes.len().max(1) as f64) * 100.0) as u32;
        if pct >= next_pct && pct < 100 {
            emit_line(app, format!("  {label}: {pct}%"));
            next_pct += 25;
        }
    }
    file.flush().map_err(|e| format!("Upload flush failed: {e}"))?;
    drop(file);
    emit_line(app, format!("  {label}: uploaded."));
    Ok(())
}

fn downloads_dir() -> PathBuf {
    if let Ok(profile) = std::env::var("USERPROFILE") {
        let dir = PathBuf::from(profile).join("Downloads");
        if dir.exists() {
            return dir;
        }
        return dir;
    }
    PathBuf::from(".")
}

fn utc_stamp() -> String {
    let secs = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0);
    let days = (secs / 86_400) as i64;
    let rem = secs % 86_400;
    let (h, m, s) = (rem / 3600, (rem % 3600) / 60, rem % 60);
    // civil_from_days (Howard Hinnant)
    let z = days + 719_468;
    let era = if z >= 0 { z } else { z - 146_096 } / 146_097;
    let doe = (z - era * 146_097) as u64;
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let y = yoe as i64 + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let mth = if mp < 10 { mp + 3 } else { mp - 9 };
    let y = if mth <= 2 { y + 1 } else { y };
    format!("{y:04}{mth:02}{d:02}-{h:02}{m:02}{s:02}")
}

async fn blocking<F, T>(f: F) -> Result<T, String>
where
    F: FnOnce() -> Result<T, String> + Send + 'static,
    T: Send + 'static,
{
    tauri::async_runtime::spawn_blocking(f)
        .await
        .map_err(|e| format!("Background task failed: {e}"))?
}

fn hide_window(cmd: &mut Command) {
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        cmd.creation_flags(CREATE_NO_WINDOW);
    }
}

#[tauri::command]
async fn ssh_probe(host: String, port: u16) -> Result<HostKeyInfo, String> {
    blocking(move || {
        let host = host.trim().to_string();
        if host.is_empty() {
            return Err("Enter the VPS host or IP first.".to_string());
        }
        let session = open_session(&host, port)?;
        let fingerprint = host_fingerprint(&session)?;
        let _ = session.disconnect(None, "probe complete", None);
        Ok(HostKeyInfo { fingerprint })
    })
    .await
}

#[tauri::command]
async fn ssh_connect(params: ConnectParams, state: State<'_, SharedState>) -> Result<ConnectedInfo, String> {
    let shared = state.inner().clone();
    blocking(move || {
        let host = params.host.trim().to_string();
        let username = params.username.trim().to_string();
        if host.is_empty() {
            return Err("Enter the VPS host or IP first.".to_string());
        }
        if username.is_empty() {
            return Err("Enter the SSH username.".to_string());
        }
        let session = open_session(&host, params.port)?;
        let fingerprint = host_fingerprint(&session)?;
        if params.expected_fingerprint.trim().is_empty() {
            return Err(format!("HOST_KEY_UNVERIFIED::{fingerprint}"));
        }
        if !fingerprint.eq_ignore_ascii_case(params.expected_fingerprint.trim()) {
            return Err(format!("HOST_KEY_MISMATCH::{fingerprint}"));
        }

        session.set_timeout(20_000);
        let auth_result = match params.auth_type.as_str() {
            "key" => {
                if params.key_path.trim().is_empty() {
                    return Err("Enter the path to your private key file.".to_string());
                }
                let passphrase = if params.secret.is_empty() {
                    None
                } else {
                    Some(params.secret.as_str())
                };
                session.userauth_pubkey_file(
                    &username,
                    None,
                    Path::new(params.key_path.trim()),
                    passphrase,
                )
            }
            _ => session.userauth_password(&username, &params.secret),
        };
        if let Err(e) = auth_result {
            return Err(format!("SSH authentication failed: {e}"));
        }
        if !session.authenticated() {
            return Err("SSH authentication was rejected by the server.".to_string());
        }

        let (uid_out, _) = exec_capture(&session, "id -u", 10_000).unwrap_or((String::new(), 1));
        let is_root = uid_out.trim() == "0";
        let sudo_ok = if is_root {
            true
        } else {
            matches!(exec_capture(&session, "sudo -n true", 10_000), Ok((_, 0)))
        };

        let info = ConnectedInfo {
            host: host.clone(),
            port: params.port,
            username: username.clone(),
            fingerprint: fingerprint.clone(),
            is_root,
            sudo_ok,
        };
        *shared.conn.lock().map_err(lock_err)? = Some(Conn {
            session,
            host,
            username,
            port: params.port,
            fingerprint,
            is_root,
            sudo_ok,
        });
        Ok(info)
    })
    .await
}

#[tauri::command]
fn ssh_info(state: State<'_, SharedState>) -> Result<Option<ConnectedInfo>, String> {
    let guard = state.conn.lock().map_err(lock_err)?;
    Ok(guard.as_ref().map(|c| ConnectedInfo {
        host: c.host.clone(),
        port: c.port,
        username: c.username.clone(),
        fingerprint: c.fingerprint.clone(),
        is_root: c.is_root,
        sudo_ok: c.sudo_ok,
    }))
}

#[tauri::command]
fn ssh_disconnect(state: State<'_, SharedState>) -> Result<(), String> {
    let mut guard = state.conn.lock().map_err(lock_err)?;
    if let Some(conn) = guard.take() {
        let _ = conn.session.disconnect(None, "disconnected", None);
    }
    Ok(())
}

fn preflight_script() -> &'static str {
    "set +e; \
     echo '--- OS ---'; . /etc/os-release 2>/dev/null; echo \"$PRETTY_NAME ($(uname -m))\"; \
     echo '--- CPU / RAM / DISK ---'; echo \"CPU cores: $(nproc)\"; free -m | awk 'NR==2{print \"RAM MB: total=\" $2 \" available=\" $7}'; df -h / | awk 'NR==2{print \"Disk: total=\" $2 \" free=\" $4}'; \
     echo '--- Tools ---'; for c in apt-get systemctl curl tar wg steamcmd; do if command -v $c >/dev/null 2>&1; then echo \"$c: ok\"; else echo \"$c: MISSING\"; fi; done; \
     echo '--- Existing install ---'; [ -f /opt/dst-host/version ] && echo \"panel version: $(cat /opt/dst-host/version)\" || echo 'panel: not installed'; \
     [ -x /opt/dst/server/bin64/dontstarve_dedicated_server_nullrenderer_x64 ] && echo 'DST server: installed' || echo 'DST server: not installed'; \
     echo '--- Connectivity (VPS egress) ---'; curl -s -o /dev/null -w 'steam CDN HTTP: %{http_code} (%{time_total}s)\\n' --max-time 10 https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz || echo 'steam CDN: unreachable'; \
     curl -s -o /dev/null -w 'Klei accounts HTTP: %{http_code} (%{time_total}s)\\n' --max-time 10 https://accounts.klei.com/ || echo 'Klei: unreachable'"
}

fn status_script(is_root: bool, sudo_ok: bool) -> Result<String, String> {
    let sudo = if is_root {
        ""
    } else if sudo_ok {
        "sudo -n "
    } else {
        ""
    };
    Ok(r#"set +e;
echo "panel=$( __SUDO__systemctl is-active dst-panel 2>/dev/null )"
echo "master=$( __SUDO__systemctl is-active dst-master 2>/dev/null )"
echo "caves=$( __SUDO__systemctl is-active dst-caves 2>/dev/null )"
echo "caves_enabled=$( __SUDO__systemctl is-enabled dst-caves 2>/dev/null )"
echo "panel_version=$([ -f /opt/dst-host/version ] && cat /opt/dst-host/version || echo '')"
echo "dst_version=$([ -f /opt/dst/server/version.txt ] && cat /opt/dst/server/version.txt || echo '')"
echo "load=$(cut -d' ' -f1-3 /proc/loadavg 2>/dev/null)"
echo "mem_total_mb=$([ -r /proc/meminfo ] && awk '/MemTotal/{print int($2/1024)}' /proc/meminfo || echo 0)"
echo "mem_avail_mb=$([ -r /proc/meminfo ] && awk '/MemAvailable/{print int($2/1024)}' /proc/meminfo || echo 0)"
echo "disk_total_gb=$(df -BG / 2>/dev/null | awk 'NR==2{gsub(/G/,"",$2); print $2}')"
echo "disk_used_gb=$(df -BG / 2>/dev/null | awk 'NR==2{gsub(/G/,"",$3); print $3}')"
echo "mods_count=$(ls /var/lib/dst-host/mods/*.zip 2>/dev/null | wc -l)"
echo '--- listeners ---'
__SUDO__ss -lunp 2>/dev/null | grep -E ':(10999|10998|27016|27017|8766|8767|8080|51820)\b' || true
echo '--- wireguard ---'
__SUDO__wg show 2>/dev/null | head -30 || echo 'wg show unavailable'
"#.replace("__SUDO__", sudo))
}

#[tauri::command]
async fn ssh_preflight(state: State<'_, SharedState>) -> Result<String, String> {
    let shared = state.inner().clone();
    blocking(move || {
        let guard = shared.conn.lock().map_err(lock_err)?;
        let conn = guard.as_ref().ok_or_else(|| "Connect to the VPS first.".to_string())?;
        let (out, _) = exec_capture(&conn.session, preflight_script(), 120_000)?;
        Ok(out)
    })
    .await
}

#[tauri::command]
async fn ssh_status(state: State<'_, SharedState>) -> Result<String, String> {
    let shared = state.inner().clone();
    blocking(move || {
        let guard = shared.conn.lock().map_err(lock_err)?;
        let conn = guard.as_ref().ok_or_else(|| "Connect to the VPS first.".to_string())?;
        let script = status_script(conn.is_root, conn.sudo_ok)?;
        let (out, _) = exec_capture(&conn.session, &script, 60_000)?;
        Ok(out)
    })
    .await
}

#[tauri::command]
async fn ssh_server_action(action: String, state: State<'_, SharedState>) -> Result<String, String> {
    let shared = state.inner().clone();
    blocking(move || {
        let guard = shared.conn.lock().map_err(lock_err)?;
        let conn = guard.as_ref().ok_or_else(|| "Connect to the VPS first.".to_string())?;
        let sudo = if conn.is_root {
            ""
        } else if conn.sudo_ok {
            "sudo -n "
        } else {
            return Err("SSH user is not root and passwordless sudo is unavailable.".to_string());
        };
        let cmd = match action.as_str() {
            "start" => format!(
                "{sudo}systemctl start dst-master.service; if {sudo}systemctl is-enabled --quiet dst-caves.service 2>/dev/null; then {sudo}systemctl start dst-caves.service; fi; {sudo}systemctl is-active dst-master.service dst-caves.service 2>/dev/null || true"
            ),
            "stop" => format!(
                "{sudo}systemctl stop dst-caves.service 2>/dev/null || true; {sudo}systemctl stop dst-master.service; {sudo}systemctl is-active dst-master.service dst-caves.service 2>/dev/null || true"
            ),
            "restart" => format!(
                "{sudo}systemctl stop dst-caves.service 2>/dev/null || true; {sudo}systemctl stop dst-master.service; {sudo}systemctl start dst-master.service; if {sudo}systemctl is-enabled --quiet dst-caves.service 2>/dev/null; then {sudo}systemctl start dst-caves.service; fi; {sudo}systemctl is-active dst-master.service dst-caves.service 2>/dev/null || true"
            ),
            _ => return Err(format!("Unknown server action: {action}")),
        };
        let (out, exit) = exec_capture(&conn.session, &cmd, 90_000)?;
        if exit != 0 && out.trim().is_empty() {
            return Err(format!("Server action failed with exit code {exit}"));
        }
        Ok(out)
    })
    .await
}

#[tauri::command]
async fn ssh_install_state(state: State<'_, SharedState>) -> Result<InstallState, String> {
    let shared = state.inner().clone();
    blocking(move || {
        let guard = shared.conn.lock().map_err(lock_err)?;
        let conn = guard.as_ref().ok_or_else(|| "Connect to the VPS first.".to_string())?;
        let sudo = if conn.is_root {
            ""
        } else if conn.sudo_ok {
            "sudo -n "
        } else {
            return Err("SSH user is not root and passwordless sudo is unavailable.".to_string());
        };
        let script = format!(
            r#"set +e
PV=$({sudo}cat /opt/dst-host/version 2>/dev/null)
PB=$({sudo}test -x /opt/dst-host/dst-panel && echo yes || echo no)
DB=$({sudo}test -x /opt/dst/server/bin64/dontstarve_dedicated_server_nullrenderer_x64 && echo yes || echo no)
PP=$({sudo}grep -h '^ASPNETCORE_URLS=' /etc/dst-host/panel.env 2>/dev/null | sed 's/.*://')
MD=$({sudo}cat /var/lib/dst-host/mode 2>/dev/null | tr -d '\r\n')
CL=$({sudo}grep -h '^DSTHOST_CLUSTER_NAME=' /etc/dst-host/panel.env 2>/dev/null | cut -d= -f2-)
KLEI=$({sudo}grep -h '^DSTHOST_KLEI_DIR=' /etc/dst-host/panel.env 2>/dev/null | cut -d= -f2-)
AU=$({sudo}grep -h '^DSTHOST_ADMIN_USER=' /etc/dst-host/panel.env 2>/dev/null | cut -d= -f2-)
AP=$({sudo}grep -h '^DSTHOST_ADMIN_PASSWORD=' /etc/dst-host/panel.env 2>/dev/null | cut -d= -f2-)
TOKEN=no
if [ -n "$KLEI" ] && [ -n "$CL" ] && {sudo}test -s "$KLEI/$CL/cluster_token.txt"; then TOKEN=yes; fi
JP=$({sudo}sed -n 's/^[[:space:]]*cluster_password[[:space:]]*=[[:space:]]*//p' "$KLEI/$CL/cluster.ini" 2>/dev/null | head -n 1 | tr -d '\r')
SN=$({sudo}sed -n 's/^[[:space:]]*cluster_name[[:space:]]*=[[:space:]]*//p' "$KLEI/$CL/cluster.ini" 2>/dev/null | head -n 1 | tr -d '\r')
printf 'panel_version=%s\npanel_bin=%s\ndst_bin=%s\npanel_port=%s\nmode=%s\ncluster=%s\nadmin_user=%s\nadmin_password=%s\ntoken_present=%s\njoin_password=%s\nserver_name=%s\n' "$PV" "$PB" "$DB" "$PP" "$MD" "$CL" "$AU" "$AP" "$TOKEN" "$JP" "$SN"
"#
        );
        let (out, _) = exec_capture(&conn.session, &script, 15_000)?;
        let mut panel_version = String::new();
        let mut panel_installed = false;
        let mut dst_installed = false;
        let mut panel_port = String::new();
        let mut mode = String::new();
        let mut cluster = String::new();
        let mut admin_user = String::new();
        let mut admin_password = String::new();
        let mut token_present = false;
        let mut join_password = String::new();
        let mut server_name = String::new();
        for line in out.lines() {
            let Some((key, value)) = line.split_once('=') else { continue };
            let value = value.trim();
            match key.trim() {
                "panel_version" => panel_version = value.to_string(),
                "panel_bin" => panel_installed = value == "yes",
                "dst_bin" => dst_installed = value == "yes",
                "panel_port" => panel_port = value.to_string(),
                "mode" => mode = value.to_string(),
                "cluster" => cluster = value.to_string(),
                "admin_user" => admin_user = value.to_string(),
                "admin_password" => admin_password = value.to_string(),
                "token_present" => token_present = value == "yes",
                "join_password" => join_password = value.to_string(),
                "server_name" => server_name = value.to_string(),
                _ => {}
            }
        }
        if panel_port.is_empty() { panel_port = "8080".to_string(); }
        if cluster.is_empty() { cluster = "Cluster_1".to_string(); }
        if admin_user.is_empty() { admin_user = "admin".to_string(); }
        if server_name.is_empty() { server_name = cluster.clone(); }
        Ok(InstallState {
            installed: panel_installed && dst_installed,
            panel_installed,
            dst_installed,
            panel_version,
            panel_port,
            mode,
            cluster,
            admin_user,
            admin_password,
            token_present,
            join_password,
            server_name,
        })
    })
    .await
}

#[tauri::command]
async fn ssh_set_cluster_token(token: String, state: State<'_, SharedState>) -> Result<String, String> {
    let shared = state.inner().clone();
    let token = token.trim().to_string();
    if token.len() < 16 || token.len() > 2048 || token.chars().any(|c| c.is_whitespace() || c.is_control()) {
        return Err("That does not look like a Klei cluster token. Paste only the token string from accounts.klei.com (no spaces, quotes, or c_connect command).".to_string());
    }
    blocking(move || {
        let guard = shared.conn.lock().map_err(lock_err)?;
        let conn = guard.as_ref().ok_or_else(|| "Connect to the VPS first.".to_string())?;
        let sudo = if conn.is_root {
            ""
        } else if conn.sudo_ok {
            "sudo -n "
        } else {
            return Err("SSH user is not root and passwordless sudo is unavailable.".to_string());
        };
        let encoded = base64::engine::general_purpose::STANDARD.encode(token.as_bytes());
        let script = format!(
            r#"set -e
KLEI=$({sudo}grep -h '^DSTHOST_KLEI_DIR=' /etc/dst-host/panel.env | tail -n 1 | cut -d= -f2-)
CL=$({sudo}grep -h '^DSTHOST_CLUSTER_NAME=' /etc/dst-host/panel.env | tail -n 1 | cut -d= -f2-)
if [ -z "$KLEI" ] || [ -z "$CL" ]; then echo 'Could not read KLEI_DIR/CLUSTER_NAME from panel.env' >&2; exit 1; fi
DIR="$KLEI/$CL"
{sudo}install -d -m 0750 -o dst -g dst "$DIR"
TMP=$(mktemp)
echo '{encoded}' | base64 -d > "$TMP"
{sudo}install -m 0600 -o dst -g dst "$TMP" "$DIR/cluster_token.txt"
rm -f "$TMP"
echo "Klei cluster token written to $DIR/cluster_token.txt"
M=0; C=0
{sudo}systemctl is-active --quiet dst-master && M=1 || true
{sudo}systemctl is-active --quiet dst-caves && C=1 || true
if [ "$M" = "1" ]; then {sudo}systemctl restart dst-master; echo 'Restarted dst-master'; fi
if [ "$C" = "1" ]; then {sudo}systemctl restart dst-caves; echo 'Restarted dst-caves'; fi
"#
        );
        let (output, exit) = exec_capture(&conn.session, &script, 30_000)?;
        if exit != 0 {
            return Err(format!("Saving Klei token failed (exit {exit}): {}", output.trim()));
        }
        Ok(output.trim().to_string())
    })
    .await
}

#[tauri::command]
async fn ssh_set_cluster_name(name: String, state: State<'_, SharedState>) -> Result<String, String> {
    let shared = state.inner().clone();
    let name = name.trim().to_string();
    if name.is_empty()
        || name.len() > 80
        || !name.chars().all(|c| c.is_ascii_alphanumeric() || matches!(c, ' ' | '.' | '_' | '-'))
    {
        return Err("Server list name must be 1-80 characters using letters, digits, spaces, '.', '_' or '-'.".to_string());
    }
    blocking(move || {
        let guard = shared.conn.lock().map_err(lock_err)?;
        let conn = guard.as_ref().ok_or_else(|| "Connect to the VPS first.".to_string())?;
        let sudo = if conn.is_root {
            ""
        } else if conn.sudo_ok {
            "sudo -n "
        } else {
            return Err("SSH user is not root and passwordless sudo is unavailable.".to_string());
        };
        let encoded = base64::engine::general_purpose::STANDARD.encode(name.as_bytes());
        let script = format!(
            r#"set -e
KLEI=$({sudo}grep -h '^DSTHOST_KLEI_DIR=' /etc/dst-host/panel.env | tail -n 1 | cut -d= -f2-)
CL=$({sudo}grep -h '^DSTHOST_CLUSTER_NAME=' /etc/dst-host/panel.env | tail -n 1 | cut -d= -f2-)
if [ -z "$KLEI" ] || [ -z "$CL" ]; then echo 'Could not read KLEI_DIR/CLUSTER_NAME from panel.env' >&2; exit 1; fi
CFG="$KLEI/$CL/cluster.ini"
if [ ! -f "$CFG" ]; then echo "cluster.ini not found: $CFG" >&2; exit 1; fi
NAME=$(echo '{encoded}' | base64 -d)
if {sudo}grep -qE '^[[:space:]]*cluster_name[[:space:]]*=' "$CFG"; then
  {sudo}sed -i -E "s|^[[:space:]]*cluster_name[[:space:]]*=.*|cluster_name = ${{NAME}}|" "$CFG"
elif {sudo}grep -q '^\[NETWORK\]' "$CFG"; then
  {sudo}sed -i "/^\[NETWORK\]/a cluster_name = ${{NAME}}" "$CFG"
else
  TMP=$(mktemp)
  {sudo}cat "$CFG" > "$TMP"
  printf '\n[NETWORK]\ncluster_name = %s\n' "$NAME" >> "$TMP"
  {sudo}install -m 0640 -o dst -g dst "$TMP" "$CFG"
  rm -f "$TMP"
fi
{sudo}chown dst:dst "$CFG"
echo "Server list name set to: $NAME"
M=0; C=0
{sudo}systemctl is-active --quiet dst-master && M=1 || true
{sudo}systemctl is-active --quiet dst-caves && C=1 || true
if [ "$M" = "1" ]; then {sudo}systemctl restart dst-master; echo 'Restarted dst-master'; fi
if [ "$C" = "1" ]; then {sudo}systemctl restart dst-caves; echo 'Restarted dst-caves'; fi
"#
        );
        let (output, exit) = exec_capture(&conn.session, &script, 30_000)?;
        if exit != 0 {
            return Err(format!("Saving server name failed (exit {exit}): {}", output.trim()));
        }
        Ok(output.trim().to_string())
    })
    .await
}

#[tauri::command]
async fn ssh_install(
    app: AppHandle,
    params: InstallParams,
    state: State<'_, SharedState>,
) -> Result<InstallResult, String> {
    let shared = state.inner().clone();
    blocking(move || {
        if params.admin_user.trim().len() < 3 {
            return Err("Admin username must be at least 3 characters.".to_string());
        }
        if params.admin_password.len() < 6 {
            return Err("Admin password must be at least 6 characters.".to_string());
        }
        if !valid_name(params.cluster.trim()) {
            return Err("Invalid cluster name. Use letters, digits, '_', '.', '-' (max 64 chars).".to_string());
        }
        if !matches!(params.mode.as_str(), "online" | "offline") {
            return Err("Mode must be online or offline.".to_string());
        }
        if params.panel_port.parse::<u16>().is_err() || params.wg_port.parse::<u16>().is_err() {
            return Err("Panel and WireGuard ports must be numeric (1-65535).".to_string());
        }
        if params.wg_address.trim().is_empty() || !params.wg_address.contains('/') {
            return Err("WireGuard address must be in CIDR form, e.g. 10.8.0.1/24.".to_string());
        }

        let guard = shared.conn.lock().map_err(lock_err)?;
        let conn = guard.as_ref().ok_or_else(|| "Connect to the VPS first.".to_string())?;
        let sudo = if conn.is_root {
            ""
        } else if conn.sudo_ok {
            "sudo -n "
        } else {
            return Err("SSH user is not root and passwordless sudo is unavailable.".to_string());
        };

        upload_bytes(&app, &conn.session, "/tmp/dst-host-install.sh", INSTALL_SH.as_bytes(), "installer script")?;
        upload_bytes(&app, &conn.session, "/tmp/dst-host-panel.gz", PANEL_GZ_BYTES, "panel binary (compressed)")?;
        upload_bytes(&app, &conn.session, "/tmp/dst-host-player.exe.gz", PLAYER_GZ_BYTES, "Player client (compressed)")?;

        let mut args: Vec<String> = vec![
            "--panel-binary /tmp/dst-host-panel.gz".into(),
            "--player-binary /tmp/dst-host-player.exe.gz".into(),
            "--panel-version '1.0.0'".into(),
            format!("--admin-user {}", shell_quote(params.admin_user.trim())),
            format!("--admin-password {}", shell_quote(&params.admin_password)),
            format!("--panel-port {}", shell_quote(params.panel_port.trim())),
            format!("--wg-port {}", shell_quote(params.wg_port.trim())),
            "--wg-interface 'wg0'".into(),
            format!("--wg-address {}", shell_quote(params.wg_address.trim())),
            format!("--cluster {}", shell_quote(params.cluster.trim())),
            format!("--mode {}", shell_quote(&params.mode)),
            format!("--ssh-port {}", conn.port),
            if params.caves { "--with-caves".into() } else { "--no-caves".into() },
            format!("--public-host {}", shell_quote(&conn.host)),
        ];
        if !params.token.trim().is_empty() {
            args.push(format!("--token {}", shell_quote(params.token.trim())));
        }
        if params.start_server && !params.update && !params.update_server {
            args.push("--start-server".into());
        }
        if params.update {
            args.push("--update".into());
        }
        if params.update_server {
            args.push("--update-server".into());
        }

        let command = format!("{sudo}bash /tmp/dst-host-install.sh {}", args.join(" "));
        emit_line(&app, format!("Running installer on {}", conn.host));
        let (output, exit_code) = exec_stream(&app, &conn.session, &command, 3_600_000)?;
        let _ = exec_capture(&conn.session, "rm -f /tmp/dst-host-install.sh /tmp/dst-host-panel /tmp/dst-host-panel.gz /tmp/dst-host-player.exe.gz", 15_000);
        emit_line(&app, format!("Installer finished with exit code {exit_code}."));
        Ok(InstallResult { success: exit_code == 0, output, exit_code })
    })
    .await
}

#[tauri::command]
async fn ssh_uninstall(
    app: AppHandle,
    purge: bool,
    state: State<'_, SharedState>,
) -> Result<InstallResult, String> {
    let shared = state.inner().clone();
    blocking(move || {
        let guard = shared.conn.lock().map_err(lock_err)?;
        let conn = guard.as_ref().ok_or_else(|| "Connect to the VPS first.".to_string())?;
        let sudo = if conn.is_root {
            ""
        } else if conn.sudo_ok {
            "sudo -n "
        } else {
            return Err("SSH user is not root and passwordless sudo is unavailable.".to_string());
        };
        upload_bytes(&app, &conn.session, "/tmp/dst-host-install.sh", INSTALL_SH.as_bytes(), "installer script")?;
        let mut command = format!("{sudo}bash /tmp/dst-host-install.sh --uninstall --wg-interface 'wg0'");
        if purge {
            command.push_str(" --purge");
        }
        emit_line(&app, if purge { "Uninstalling DST Hosting (purge enabled)..." } else { "Uninstalling DST Hosting (keeping saves/data)..." });
        let (output, exit_code) = exec_stream(&app, &conn.session, &command, 300_000)?;
        let _ = exec_capture(&conn.session, "rm -f /tmp/dst-host-install.sh", 15_000);
        emit_line(&app, format!("Uninstall finished with exit code {exit_code}."));
        Ok(InstallResult { success: exit_code == 0, output, exit_code })
    })
    .await
}

#[tauri::command]
async fn ssh_download_saves(cluster: String, state: State<'_, SharedState>) -> Result<String, String> {
    let shared = state.inner().clone();
    blocking(move || {
        let cluster = cluster.trim().to_string();
        if !valid_name(&cluster) {
            return Err("Invalid cluster name.".to_string());
        }
        let guard = shared.conn.lock().map_err(lock_err)?;
        let conn = guard.as_ref().ok_or_else(|| "Connect to the VPS first.".to_string())?;
        let sudo = if conn.is_root {
            ""
        } else if conn.sudo_ok {
            "sudo -n "
        } else {
            return Err("SSH user is not root and passwordless sudo is unavailable.".to_string());
        };
        let remote = format!("/tmp/dst-saves-{}.tgz", SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_nanos());
        let cmd = format!(
            "{sudo}tar -czf {} -C /home/dst/.klei/DoNotStarveTogether {} && {sudo}chmod 644 {}",
            remote,
            shell_quote(&cluster),
            remote
        );
        let (out, exit) = exec_capture(&conn.session, &cmd, 120_000)?;
        if exit != 0 {
            let _ = exec_capture(&conn.session, &format!("{sudo}rm -f {remote}"), 15_000);
            return Err(format!("Saving cluster failed: {}", out.trim()));
        }

        conn.session.set_timeout(300_000);
        let sftp = conn.session.sftp().map_err(|e| format!("Cannot start SFTP: {e}"))?;
        let mut remote_file = sftp.open(Path::new(&remote)).map_err(|e| format!("Cannot open remote save archive: {e}"))?;
        let mut data = Vec::new();
        remote_file.read_to_end(&mut data).map_err(|e| format!("Downloading saves failed: {e}"))?;
        drop(remote_file);
        drop(sftp);
        let _ = exec_capture(&conn.session, &format!("{sudo}rm -f {remote}"), 15_000);

        let dir = downloads_dir();
        std::fs::create_dir_all(&dir).map_err(|e| format!("Cannot create downloads folder: {e}"))?;
        let filename = format!("{cluster}-saves-{}.tgz", utc_stamp());
        let target = dir.join(filename);
        std::fs::write(&target, &data).map_err(|e| format!("Cannot write {}: {e}", target.display()))?;
        Ok(target.to_string_lossy().to_string())
    })
    .await
}

#[tauri::command]
fn save_to_downloads(filename: String, bytes_base64: String) -> Result<String, String> {
    let base = Path::new(&filename)
        .file_name()
        .map(|s| s.to_string_lossy().to_string())
        .filter(|s| !s.is_empty())
        .ok_or_else(|| "Invalid filename.".to_string())?;
    let bytes = base64::engine::general_purpose::STANDARD
        .decode(bytes_base64.as_bytes())
        .map_err(|e| format!("Invalid download payload: {e}"))?;
    let dir = downloads_dir();
    std::fs::create_dir_all(&dir).map_err(|e| format!("Cannot create downloads folder: {e}"))?;
    let target = dir.join(base);
    std::fs::write(&target, &bytes).map_err(|e| format!("Cannot write {}: {e}", target.display()))?;
    Ok(target.to_string_lossy().to_string())
}

#[tauri::command]
fn copy_text(text: String) -> Result<(), String> {
    let b64 = base64::engine::general_purpose::STANDARD.encode(text.as_bytes());
    let script = format!(
        "$t=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{b64}')); Set-Clipboard -Value $t"
    );
    let mut cmd = Command::new("powershell");
    cmd.args(["-NoProfile", "-Command", &script]);
    hide_window(&mut cmd);
    let status = cmd.status().map_err(|e| format!("Clipboard failed: {e}"))?;
    if !status.success() {
        return Err("Clipboard command failed.".to_string());
    }
    Ok(())
}

#[tauri::command]
fn open_url(url: String) -> Result<String, String> {
    let url = url.trim().to_string();
    if !(url.starts_with("http://") || url.starts_with("https://")) {
        return Err("Only http:// and https:// URLs are allowed.".to_string());
    }
    let mut cmd = Command::new("cmd");
    cmd.args(["/C", "start", "", &url]);
    hide_window(&mut cmd);
    cmd.spawn().map_err(|e| format!("Failed to open browser: {e}"))?;
    Ok(url)
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct LocalModDto {
    name: String,
    display_name: String,
    author: String,
    description: String,
    version: String,
    size_bytes: u64,
    folder_name: String,
    path: String,
    workshop_id: String,
}

fn same_path(a: &Path, b: &Path) -> bool {
    a.to_string_lossy().eq_ignore_ascii_case(&b.to_string_lossy())
}

fn extract_vdf_paths(vdf: &str) -> Vec<PathBuf> {
    let mut out = Vec::new();
    for line in vdf.lines() {
        if !line.contains("\"path\"") {
            continue;
        }
        let mut parts: Vec<&str> = line.split('"').filter(|s| !s.trim().is_empty()).collect();
        if parts.len() >= 4 {
            let raw = parts.remove(3);
            out.push(PathBuf::from(raw.replace("\\\\", "\\")));
        }
    }
    out
}

fn steam_libraries() -> Vec<PathBuf> {
    let mut roots: Vec<PathBuf> = Vec::new();
    let mut cmd = Command::new("reg");
    cmd.args(["query", r"HKCU\Software\Valve\Steam", "/v", "SteamPath"]);
    hide_window(&mut cmd);
    if let Ok(output) = cmd.output() {
        let text = String::from_utf8_lossy(&output.stdout);
        for line in text.lines() {
            if let Some(idx) = line.find("REG_SZ") {
                let path = line[idx + 6..].trim().replace('/', "\\");
                if !path.is_empty() {
                    roots.push(PathBuf::from(path));
                }
            }
        }
    }
    for d in [r"C:\Program Files (x86)\Steam", r"C:\Program Files\Steam"] {
        let p = PathBuf::from(d);
        if p.exists() && !roots.iter().any(|r| same_path(r, &p)) {
            roots.push(p);
        }
    }
    let mut libraries = roots.clone();
    for root in &roots {
        if let Ok(vdf) = fs::read_to_string(root.join("steamapps").join("libraryfolders.vdf")) {
            for lib in extract_vdf_paths(&vdf) {
                if !libraries.iter().any(|l| same_path(l, &lib)) {
                    libraries.push(lib);
                }
            }
        }
    }
    for drive in b'C'..=b'Z' {
        let letter = drive as char;
        for sub in ["SteamLibrary", "Steam"] {
            let p = PathBuf::from(format!("{letter}:\\{sub}"));
            if p.join("steamapps").exists() && !libraries.iter().any(|l| same_path(l, &p)) {
                libraries.push(p);
            }
        }
    }
    libraries
}

fn add_existing_dir(roots: &mut Vec<PathBuf>, path: PathBuf) {
    if path.is_dir() && !roots.iter().any(|existing| same_path(existing, &path)) {
        roots.push(path);
    }
}

/// Folders that can contain playable DST mods on this PC: each Steam library's
/// game `mods` folder, subscribed Steam Workshop content for DST (app 322330),
/// and the Documents Klei mods folder.
fn mod_scan_roots() -> Vec<PathBuf> {
    let mut roots = Vec::new();
    for lib in steam_libraries() {
        let steamapps = lib.join("steamapps");
        add_existing_dir(
            &mut roots,
            steamapps.join("common").join("Don't Starve Together").join("mods"),
        );
        add_existing_dir(
            &mut roots,
            steamapps.join("workshop").join("content").join("322330"),
        );
    }
    if let Ok(profile) = std::env::var("USERPROFILE") {
        add_existing_dir(
            &mut roots,
            PathBuf::from(profile)
                .join("Documents")
                .join("Klei")
                .join("DoNotStarveTogether")
                .join("mods"),
        );
    }
    roots
}

#[tauri::command]
fn detect_mods_folders() -> Vec<String> {
    mod_scan_roots()
        .into_iter()
        .map(|path| path.to_string_lossy().to_string())
        .collect()
}

fn workshop_id_from_dir(dir: &Path) -> String {
    let Some(folder_name) = dir.file_name().and_then(|s| s.to_str()) else {
        return String::new();
    };
    if let Some(id) = folder_name.strip_prefix("workshop-") {
        if !id.is_empty() && id.chars().all(|c| c.is_ascii_digit()) {
            return id.to_string();
        }
    }
    let inside_dst_workshop = dir
        .parent()
        .and_then(|p| p.file_name())
        .and_then(|name| name.to_str())
        .map(|name| name == "322330")
        .unwrap_or(false);
    if inside_dst_workshop && !folder_name.is_empty() && folder_name.chars().all(|c| c.is_ascii_digit()) {
        return folder_name.to_string();
    }
    String::new()
}

fn canonical_mod_name(dir: &Path, folder_name: &str) -> String {
    let workshop_id = workshop_id_from_dir(dir);
    if workshop_id.is_empty() {
        sanitize_mod_folder_name(folder_name)
    } else {
        format!("workshop-{workshop_id}")
    }
}

fn sanitize_mod_folder_name(raw: &str) -> String {
    let mut out = String::new();
    for ch in raw.chars() {
        if ch.is_ascii_alphanumeric() || matches!(ch, '_' | '.' | '-') {
            out.push(ch);
        } else {
            out.push('_');
        }
    }
    while out.starts_with(|c: char| !c.is_ascii_alphanumeric()) {
        out.remove(0);
    }
    if out.is_empty() {
        out.push_str("mod");
    }
    out.truncate(64);
    out
}

fn extract_modinfo_string(text: &str, key: &str) -> Option<String> {
    for line in text.lines() {
        let trimmed = line.trim_start();
        let Some(rest) = trimmed.strip_prefix(key) else { continue };
        if !(rest.starts_with('=') || rest.starts_with(' ') || rest.starts_with('\t')) {
            continue;
        }
        let Some(eq) = rest.find('=') else { continue };
        let value = rest[eq + 1..].trim_start();
        let mut chars = value.chars();
        let Some(quote) = chars.next() else { continue };
        if quote != '"' && quote != '\'' {
            continue;
        }
        let mut out = String::new();
        let mut escaped = false;
        for ch in chars {
            if escaped {
                out.push(ch);
                escaped = false;
            } else if ch == '\\' {
                escaped = true;
            } else if ch == quote {
                break;
            } else {
                out.push(ch);
            }
        }
        if !out.is_empty() {
            return Some(out);
        }
    }
    None
}

fn dir_size(path: &Path) -> u64 {
    let mut total = 0u64;
    if let Ok(entries) = fs::read_dir(path) {
        for entry in entries.flatten() {
            let p = entry.path();
            if p.is_dir() {
                total = total.saturating_add(dir_size(&p));
            } else if let Ok(meta) = entry.metadata() {
                total = total.saturating_add(meta.len());
            }
        }
    }
    total
}

fn scan_mods_root(root: &Path) -> Result<Vec<LocalModDto>, String> {
    if !root.is_dir() {
        return Err(format!("Mods folder not found: {}", root.display()));
    }
    let mut dirs: Vec<PathBuf> = Vec::new();
    let entries = fs::read_dir(&root).map_err(|e| format!("Cannot read mods folder: {e}"))?;
    for entry in entries.flatten() {
        let path = entry.path();
        if !path.is_dir() {
            continue;
        }
        let name = path.file_name().map(|s| s.to_string_lossy().to_string()).unwrap_or_default();
        if name.starts_with('.') {
            continue;
        }
        if path.join("modinfo.lua").exists() {
            dirs.push(path);
        } else if let Ok(subs) = fs::read_dir(&path) {
            for sub in subs.flatten() {
                let sp = sub.path();
                if sp.is_dir() && sp.join("modinfo.lua").exists() {
                    dirs.push(sp);
                }
            }
        }
    }
    let mut out = Vec::new();
    for dir in dirs {
        let folder_name = dir
            .file_name()
            .map(|s| s.to_string_lossy().to_string())
            .unwrap_or_else(|| "mod".to_string());
        let ifno = dir.join("modinfo.lua");
        // Some Workshop modinfo files contain legacy-encoded comments; keep ASCII fields readable.
        let text = fs::read(&ifno)
            .map(|bytes| String::from_utf8_lossy(&bytes).into_owned())
            .unwrap_or_default();
        let display_name = extract_modinfo_string(&text, "name").unwrap_or_else(|| folder_name.clone());
        let author = extract_modinfo_string(&text, "author").unwrap_or_default();
        let description = extract_modinfo_string(&text, "description").unwrap_or_default();
        let version = extract_modinfo_string(&text, "version").unwrap_or_default();
        let workshop_id = workshop_id_from_dir(&dir);
        out.push(LocalModDto {
            name: canonical_mod_name(&dir, &folder_name),
            display_name,
            author,
            description,
            version,
            size_bytes: dir_size(&dir),
            folder_name,
            path: dir.to_string_lossy().to_string(),
            workshop_id,
        });
    }
    out.sort_by(|a, b| a.display_name.to_ascii_lowercase().cmp(&b.display_name.to_ascii_lowercase()));
    Ok(out)
}

#[tauri::command]
fn scan_local_mods(folder: String) -> Result<Vec<LocalModDto>, String> {
    scan_mods_root(Path::new(folder.trim()))
}

fn mod_dedupe_key(mod_: &LocalModDto) -> String {
    if mod_.workshop_id.is_empty() {
        format!("local:{}", mod_.folder_name.to_ascii_lowercase())
    } else {
        format!("workshop:{}", mod_.workshop_id)
    }
}

fn modinfo_modified(mod_: &LocalModDto) -> Option<SystemTime> {
    fs::metadata(Path::new(&mod_.path).join("modinfo.lua"))
        .ok()
        .and_then(|meta| meta.modified().ok())
}

fn replace_existing_mod(candidate: &LocalModDto, existing: &LocalModDto) -> bool {
    match (modinfo_modified(candidate), modinfo_modified(existing)) {
        (Some(new), Some(old)) => new > old,
        (Some(_), None) => true,
        _ => false,
    }
}

fn scan_mod_roots(roots: &[PathBuf]) -> Result<Vec<LocalModDto>, String> {
    let mut by_key: HashMap<String, LocalModDto> = HashMap::new();
    let mut errors = Vec::new();
    for root in roots {
        match scan_mods_root(root) {
            Ok(list) => {
                for mod_ in list {
                    let key = mod_dedupe_key(&mod_);
                    if let Some(existing) = by_key.get(&key) {
                        if replace_existing_mod(&mod_, existing) {
                            by_key.insert(key, mod_);
                        }
                    } else {
                        by_key.insert(key, mod_);
                    }
                }
            }
            Err(error) => errors.push(error),
        }
    }
    if by_key.is_empty() && !errors.is_empty() {
        return Err(errors.join("; "));
    }
    let mut out: Vec<LocalModDto> = by_key.into_values().collect();
    out.sort_by(|a, b| a.display_name.to_ascii_lowercase().cmp(&b.display_name.to_ascii_lowercase()));
    Ok(out)
}

#[tauri::command]
fn scan_detected_mods() -> Result<Vec<LocalModDto>, String> {
    let roots = mod_scan_roots();
    if roots.is_empty() {
        return Err("No DST mods or Steam Workshop folders found on this PC.".to_string());
    }
    scan_mod_roots(&roots)
}

fn add_dir_to_zip(zip: &mut zip::ZipWriter<Cursor<Vec<u8>>>, root: &Path, dir: &Path, prefix: &str) -> Result<(), String> {
    let opts = zip::write::SimpleFileOptions::default().compression_method(zip::CompressionMethod::Deflated);
    let entries = fs::read_dir(dir).map_err(|e| format!("Cannot read {}: {e}", dir.display()))?;
    for entry in entries.flatten() {
        let path = entry.path();
        if path.is_dir() {
            add_dir_to_zip(zip, root, &path, prefix)?;
        } else if path.is_file() {
            let rel = path
                .strip_prefix(root)
                .map_err(|_| "Invalid mod path".to_string())?
                .to_string_lossy()
                .replace('\\', "/");
            zip.start_file(format!("{prefix}/{rel}"), opts)
                .map_err(|e| format!("Zip entry failed: {e}"))?;
            let data = fs::read(&path).map_err(|e| format!("Cannot read {}: {e}", path.display()))?;
            zip.write_all(&data).map_err(|e| format!("Zip write failed: {e}"))?;
        }
    }
    Ok(())
}

#[tauri::command]
fn create_mod_zip_base64(path: String) -> Result<String, String> {
    let root = PathBuf::from(path.trim());
    if !root.is_dir() || !root.join("modinfo.lua").exists() {
        return Err("Selected mod folder does not contain modinfo.lua.".to_string());
    }
    let folder_name = root
        .file_name()
        .map(|s| s.to_string_lossy().to_string())
        .unwrap_or_else(|| "mod".to_string());
    let prefix = canonical_mod_name(&root, &folder_name);
    let cursor = Cursor::new(Vec::new());
    let mut zip = zip::ZipWriter::new(cursor);
    add_dir_to_zip(&mut zip, &root, &root, &prefix)?;
    let cursor = zip.finish().map_err(|e| format!("Zip finish failed: {e}"))?;
    let bytes = cursor.into_inner();
    Ok(base64::engine::general_purpose::STANDARD.encode(&bytes))
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct ManualModPreview {
    name: String,
    display_name: String,
    author: String,
    description: String,
    version: String,
    size_bytes: u64,
    folder_name: String,
    workshop_id: String,
}

struct AnalyzedManualMod {
    preview: ManualModPreview,
    prefix: String,
}

fn normalize_zip_entry_name(raw: &str) -> Result<String, String> {
    let replaced = raw.replace('\\', "/");
    let mut parts = Vec::new();
    for part in replaced.split('/') {
        if part.is_empty() || part == "." {
            continue;
        }
        if part == ".." {
            return Err("Mod ZIP contains an unsafe path (..).".to_string());
        }
        if part.contains(':') {
            return Err("Mod ZIP contains an unsafe absolute path.".to_string());
        }
        parts.push(part);
    }
    if parts.is_empty() {
        return Err("Mod ZIP contains an empty path.".to_string());
    }
    Ok(parts.join("/"))
}

fn workshop_id_from_name(value: &str) -> Option<String> {
    let candidate = value.trim().strip_prefix("workshop-").unwrap_or(value.trim());
    if !candidate.is_empty()
        && candidate.len() <= 20
        && candidate.chars().all(|c| c.is_ascii_digit())
    {
        Some(candidate.to_string())
    } else {
        None
    }
}

fn infer_workshop_id(prefix: &str, zip_path: &Path, modinfo: &str) -> String {
    for key in ["workshop_id", "workshopId"] {
        if let Some(value) = extract_modinfo_string(modinfo, key) {
            if let Some(id) = workshop_id_from_name(&value) {
                return id;
            }
        }
    }
    for segment in prefix.split('/').rev() {
        if segment == "322330" {
            continue;
        }
        if segment.starts_with("workshop-") || segment.chars().all(|c| c.is_ascii_digit()) {
            if let Some(id) = workshop_id_from_name(segment) {
                return id;
            }
        }
    }
    zip_path
        .file_stem()
        .and_then(|stem| stem.to_str())
        .and_then(workshop_id_from_name)
        .unwrap_or_default()
}

fn analyze_manual_mod_zip(path: &Path) -> Result<AnalyzedManualMod, String> {
    let meta = fs::metadata(path).map_err(|e| format!("Cannot read selected ZIP: {e}"))?;
    if !meta.is_file() {
        return Err("Select a .zip mod file.".to_string());
    }
    if meta.len() == 0 {
        return Err("Selected ZIP is empty.".to_string());
    }
    if meta.len() > MAX_MOD_ZIP_BYTES {
        return Err("Mod ZIP is larger than 256 MB.".to_string());
    }
    let file = fs::File::open(path).map_err(|e| format!("Cannot open selected ZIP: {e}"))?;
    let mut archive = zip::ZipArchive::new(file)
        .map_err(|e| format!("Selected file is not a valid ZIP: {e}"))?;
    if archive.len() > MAX_MOD_ZIP_ENTRIES {
        return Err("Mod ZIP has more than 5000 entries.".to_string());
    }

    let mut candidates: Vec<(String, usize)> = Vec::new();
    let mut total_uncompressed = 0u64;
    for index in 0..archive.len() {
        let entry = archive
            .by_index(index)
            .map_err(|e| format!("Cannot read ZIP entry: {e}"))?;
        if entry.is_dir() {
            continue;
        }
        let name = normalize_zip_entry_name(entry.name())?;
        total_uncompressed = total_uncompressed.saturating_add(entry.size());
        if total_uncompressed > MAX_MOD_EXTRACTED_BYTES {
            return Err("Mod ZIP expands beyond the 512 MB limit.".to_string());
        }
        if name.eq_ignore_ascii_case("modinfo.lua")
            || name.to_ascii_lowercase().ends_with("/modinfo.lua")
        {
            let cut = name.len() - "modinfo.lua".len();
            let prefix = name[..cut].trim_end_matches('/').to_string();
            candidates.push((prefix, index));
        }
    }
    if candidates.is_empty() {
        return Err("Mod ZIP does not contain modinfo.lua.".to_string());
    }
    if candidates.len() > 1 {
        return Err("Mod ZIP contains multiple modinfo.lua files; upload one mod per ZIP.".to_string());
    }

    let (prefix, index) = candidates.remove(0);
    let mut modinfo_entry = archive
        .by_index(index)
        .map_err(|e| format!("Cannot read modinfo.lua: {e}"))?;
    if modinfo_entry.size() > 8 * 1024 * 1024 {
        return Err("modinfo.lua is too large.".to_string());
    }
    let mut modinfo_bytes = Vec::new();
    modinfo_entry
        .read_to_end(&mut modinfo_bytes)
        .map_err(|e| format!("Cannot extract modinfo.lua: {e}"))?;
    if modinfo_bytes.len() as u64 > 8 * 1024 * 1024 {
        return Err("modinfo.lua is too large.".to_string());
    }
    let modinfo = String::from_utf8_lossy(&modinfo_bytes);

    let folder_name = prefix
        .rsplit('/')
        .next()
        .filter(|part| !part.is_empty())
        .map(|part| part.to_string())
        .unwrap_or_else(|| {
            path.file_stem()
                .map(|s| s.to_string_lossy().to_string())
                .filter(|s| !s.is_empty())
                .unwrap_or_else(|| "mod".to_string())
        });
    let workshop_id = infer_workshop_id(&prefix, path, &modinfo);
    let name = if workshop_id.is_empty() {
        sanitize_mod_folder_name(&folder_name)
    } else {
        format!("workshop-{workshop_id}")
    };
    let display_name = extract_modinfo_string(&modinfo, "name").unwrap_or_else(|| folder_name.clone());
    let author = extract_modinfo_string(&modinfo, "author").unwrap_or_default();
    let description = extract_modinfo_string(&modinfo, "description").unwrap_or_default();
    let version = extract_modinfo_string(&modinfo, "version").unwrap_or_default();

    Ok(AnalyzedManualMod {
        preview: ManualModPreview {
            name,
            display_name,
            author,
            description,
            version,
            size_bytes: meta.len(),
            folder_name,
            workshop_id,
        },
        prefix,
    })
}

#[tauri::command]
fn inspect_manual_mod_zip(path: String) -> Result<ManualModPreview, String> {
    Ok(analyze_manual_mod_zip(Path::new(path.trim()))?.preview)
}

#[tauri::command]
fn create_manual_mod_zip_base64(path: String) -> Result<String, String> {
    let source = PathBuf::from(path.trim());
    let analyzed = analyze_manual_mod_zip(&source)?;
    let include_prefix = if analyzed.prefix.is_empty() {
        String::new()
    } else {
        format!("{}/", analyzed.prefix)
    };
    let file = fs::File::open(&source).map_err(|e| format!("Cannot open selected ZIP: {e}"))?;
    let mut archive = zip::ZipArchive::new(file)
        .map_err(|e| format!("Selected file is not a valid ZIP: {e}"))?;
    let opts = zip::write::SimpleFileOptions::default()
        .compression_method(zip::CompressionMethod::Deflated);
    let mut writer = zip::ZipWriter::new(Cursor::new(Vec::new()));
    let mut total = 0u64;
    let mut saw_modinfo = false;
    for index in 0..archive.len() {
        let mut entry = archive
            .by_index(index)
            .map_err(|e| format!("Cannot read ZIP entry: {e}"))?;
        if entry.is_dir() {
            continue;
        }
        let name = normalize_zip_entry_name(entry.name())?;
        let relative = if include_prefix.is_empty() {
            name.as_str()
        } else {
            let matches_prefix = name
                .get(..include_prefix.len())
                .map(|head| head.eq_ignore_ascii_case(&include_prefix))
                .unwrap_or(false);
            if !matches_prefix {
                continue;
            }
            &name[include_prefix.len()..]
        };
        if relative.is_empty() {
            continue;
        }
        if entry.size() > MAX_MOD_EXTRACTED_BYTES
            || total.saturating_add(entry.size()) > MAX_MOD_EXTRACTED_BYTES
        {
            return Err("Mod ZIP expands beyond the 512 MB limit.".to_string());
        }
        let mut data = Vec::new();
        entry
            .read_to_end(&mut data)
            .map_err(|e| format!("Cannot extract {name}: {e}"))?;
        total = total.saturating_add(data.len() as u64);
        if total > MAX_MOD_EXTRACTED_BYTES {
            return Err("Mod ZIP expands beyond the 512 MB limit.".to_string());
        }
        if relative.eq_ignore_ascii_case("modinfo.lua") {
            saw_modinfo = true;
        }
        let target = format!("{}/{}", analyzed.preview.name, relative);
        writer
            .start_file(target, opts)
            .map_err(|e| format!("Zip entry failed: {e}"))?;
        writer
            .write_all(&data)
            .map_err(|e| format!("Zip write failed: {e}"))?;
    }
    if !saw_modinfo {
        return Err("Mod ZIP no longer contains modinfo.lua at its mod root.".to_string());
    }
    let cursor = writer.finish().map_err(|e| format!("Zip finish failed: {e}"))?;
    Ok(base64::engine::general_purpose::STANDARD.encode(cursor.into_inner()))
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct PresenceProbe {
    local_ip: Option<String>,
    steam_playing: Option<String>,
    dst_running: bool,
}

fn local_ip_address() -> Option<String> {
    let socket = std::net::UdpSocket::bind("0.0.0.0:0").ok()?;
    socket.connect("8.8.8.8:80").ok()?;
    socket.local_addr().ok().map(|a| a.ip().to_string())
}

fn process_list_text() -> String {
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x08000000;
        Command::new("tasklist")
            .args(["/FO", "CSV", "/NH"])
            .creation_flags(CREATE_NO_WINDOW)
            .output()
            .ok()
            .map(|o| String::from_utf8_lossy(&o.stdout).to_string())
            .unwrap_or_default()
    }
    #[cfg(not(windows))]
    {
        Command::new("ps")
            .args(["-eo", "comm"])
            .output()
            .ok()
            .map(|o| String::from_utf8_lossy(&o.stdout).to_string())
            .unwrap_or_default()
    }
}

#[tauri::command]
fn probe_presence() -> PresenceProbe {
    let processes = process_list_text().to_ascii_lowercase();
    let dst_running = processes.contains("dontstarve");
    let steam_running = processes.contains("steam.exe") || processes.contains("\nsteam\n");
    let steam_playing = if dst_running {
        Some("Don't Starve Together".to_string())
    } else if steam_running {
        Some("Steam".to_string())
    } else {
        None
    };
    PresenceProbe {
        local_ip: local_ip_address(),
        steam_playing,
        dst_running,
    }
}

const TRAY_SHOW_ID: &str = "tray-show";
const TRAY_QUIT_ID: &str = "tray-quit";

fn show_main_window(app: &AppHandle) {
    if let Some(window) = app.get_webview_window("main") {
        let _ = window.show();
        let _ = window.unminimize();
        let _ = window.set_focus();
    }
}

fn setup_tray(app: &tauri::App) -> tauri::Result<()> {
    let show = MenuItem::with_id(app, TRAY_SHOW_ID, "Show DST Hosting Admin", true, None::<&str>)?;
    let quit = MenuItem::with_id(app, TRAY_QUIT_ID, "Quit (stop app)", true, None::<&str>)?;
    let menu = Menu::with_items(app, &[&show, &quit])?;
    let mut builder = TrayIconBuilder::with_id("dst-hosting-admin-tray")
        .menu(&menu)
        .tooltip("DST Hosting Admin")
        .show_menu_on_left_click(false)
        .on_menu_event(|app, event| match event.id().as_ref() {
            TRAY_SHOW_ID => show_main_window(app),
            TRAY_QUIT_ID => app.exit(0),
            _ => {}
        })
        .on_tray_icon_event(|tray, event| match event {
            TrayIconEvent::Click {
                button: MouseButton::Left,
                button_state: MouseButtonState::Up,
                ..
            }
            | TrayIconEvent::DoubleClick {
                button: MouseButton::Left,
                ..
            } => show_main_window(tray.app_handle()),
            _ => {}
        });
    if let Some(icon) = app.default_window_icon() {
        builder = builder.icon(icon.clone());
    }
    builder.build(app)?;
    Ok(())
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_single_instance::init(|app, _args, _cwd| {
            show_main_window(app);
        }))
        .manage(SharedState::default())
        .setup(|app| {
            setup_tray(app)?;
            Ok(())
        })
        .on_window_event(|window, event| {
            if let WindowEvent::CloseRequested { api, .. } = event {
                api.prevent_close();
                let _ = window.hide();
            }
        })
        .invoke_handler(tauri::generate_handler![
            ssh_probe,
            ssh_connect,
            ssh_info,
            ssh_disconnect,
            ssh_preflight,
            ssh_status,
            ssh_server_action,
            ssh_install,
            ssh_install_state,
            ssh_set_cluster_token,
            ssh_set_cluster_name,
            ssh_uninstall,
            ssh_download_saves,
            save_to_downloads,
            detect_mods_folders,
            scan_local_mods,
            scan_detected_mods,
            create_mod_zip_base64,
            inspect_manual_mod_zip,
            create_manual_mod_zip_base64,
            copy_text,
            open_url,
            probe_presence,
        ])
        .run(tauri::generate_context!())
        .expect("error while running DST Hosting Admin");
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn temp_dir(label: &str) -> PathBuf {
        let unique = SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos();
        let dir = std::env::temp_dir().join(format!("dst-admin-{label}-{}-{unique}", std::process::id()));
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn write_mod(root: &Path, folder: &str, display_name: &str, version: &str) -> PathBuf {
        let dir = root.join(folder);
        fs::create_dir_all(&dir).unwrap();
        fs::write(
            dir.join("modinfo.lua"),
            format!("name = \"{display_name}\"\nauthor = \"Test\"\nversion = \"{version}\"\ndescription = \"Test mod\"\n"),
        )
        .unwrap();
        dir
    }

    #[test]
    fn scan_mod_roots_merges_game_mods_and_steam_workshop() {
        let base = temp_dir("scan-merge");
        let game_mods = base.join("game").join("mods");
        let workshop = base.join("workshop").join("322330");
        write_mod(&game_mods, "workshop-111", "Game Copy", "1.0");
        write_mod(&game_mods, "local_mod", "Local Mod", "1.0");
        write_mod(&workshop, "111", "Workshop Copy", "2.0");
        write_mod(&workshop, "222", "Workshop Only", "1.0");

        let found = scan_mod_roots(&[game_mods, workshop]).unwrap();
        assert_eq!(found.len(), 3);
        assert_eq!(found.iter().filter(|m| m.workshop_id == "111").count(), 1);
        let workshop_only = found.iter().find(|m| m.workshop_id == "222").unwrap();
        assert_eq!(workshop_only.name, "workshop-222");
        assert_eq!(workshop_only.display_name, "Workshop Only");
        let local = found.iter().find(|m| m.workshop_id.is_empty()).unwrap();
        assert_eq!(local.name, "local_mod");

        fs::remove_dir_all(&base).unwrap();
    }

    #[test]
    fn scan_mods_root_reads_name_when_modinfo_has_legacy_bytes() {
        let base = temp_dir("legacy-modinfo");
        let root = base.join("mods");
        let dir = root.join("666155465");
        fs::create_dir_all(&dir).unwrap();
        fs::write(
            dir.join("modinfo.lua"),
            b"name = \"Show Me (Origin)\"\nauthor = \"Star, +Serp\"\n-- legacy \xff\xfe\n",
        )
        .unwrap();

        let found = scan_mods_root(&root).unwrap();
        assert_eq!(found.len(), 1);
        assert_eq!(found[0].display_name, "Show Me (Origin)");
        assert_eq!(found[0].author, "Star, +Serp");

        fs::remove_dir_all(&base).unwrap();
    }

    #[test]
    fn workshop_mod_zip_uses_workshop_prefix() {
        let base = temp_dir("zip-prefix");
        let workshop = base.join("steamapps").join("workshop").join("content").join("322330");
        let dir = write_mod(&workshop, "333", "Workshop Zip", "1.0");

        let encoded = create_mod_zip_base64(dir.to_string_lossy().to_string()).unwrap();
        let bytes = base64::engine::general_purpose::STANDARD.decode(encoded).unwrap();
        let mut archive = zip::ZipArchive::new(Cursor::new(bytes)).unwrap();
        let names: Vec<String> = (0..archive.len())
            .map(|index| archive.by_index(index).unwrap().name().to_string())
            .collect();
        assert!(names.iter().any(|name| name.ends_with("modinfo.lua")));
        assert!(names.iter().all(|name| name.starts_with("workshop-333/")));

        fs::remove_dir_all(&base).unwrap();
    }

    fn write_test_zip(path: &Path, entries: &[(&str, &str)]) {
        let file = fs::File::create(path).unwrap();
        let mut writer = zip::ZipWriter::new(file);
        let opts = zip::write::SimpleFileOptions::default()
            .compression_method(zip::CompressionMethod::Deflated);
        for (name, content) in entries {
            writer.start_file(*name, opts).unwrap();
            writer.write_all(content.as_bytes()).unwrap();
        }
        writer.finish().unwrap();
    }

    #[test]
    fn manual_zip_preview_and_upload_use_canonical_workshop_name() {
        let base = temp_dir("manual-zip");
        let zip_path = base.join("123.zip");
        write_test_zip(
            &zip_path,
            &[
                (
                    "123/modinfo.lua",
                    "name = \"Preview Mod\"\nauthor = \"Tester\"\nversion = \"1.2\"\ndescription = \"Manual upload test\"\n",
                ),
                ("123/scripts/test.lua", "return true\n"),
                ("readme.txt", "outside mod root\n"),
            ],
        );

        let preview = inspect_manual_mod_zip(zip_path.to_string_lossy().to_string()).unwrap();
        assert_eq!(preview.name, "workshop-123");
        assert_eq!(preview.display_name, "Preview Mod");
        assert_eq!(preview.author, "Tester");
        assert_eq!(preview.version, "1.2");
        assert_eq!(preview.workshop_id, "123");
        assert_eq!(preview.folder_name, "123");

        let encoded = create_manual_mod_zip_base64(zip_path.to_string_lossy().to_string()).unwrap();
        let bytes = base64::engine::general_purpose::STANDARD.decode(encoded).unwrap();
        let mut archive = zip::ZipArchive::new(Cursor::new(bytes)).unwrap();
        let names: Vec<String> = (0..archive.len())
            .map(|index| archive.by_index(index).unwrap().name().to_string())
            .collect();
        assert!(names.iter().any(|name| name == "workshop-123/modinfo.lua"));
        assert!(names.iter().any(|name| name == "workshop-123/scripts/test.lua"));
        assert!(!names.iter().any(|name| name == "readme.txt"));
        assert!(names.iter().all(|name| name.starts_with("workshop-123/")));

        fs::remove_dir_all(&base).unwrap();
    }

    #[test]
    fn manual_zip_derives_workshop_id_from_numeric_filename_when_modinfo_is_at_root() {
        let base = temp_dir("manual-root-zip");
        let zip_path = base.join("987654.zip");
        write_test_zip(
            &zip_path,
            &[
                ("modinfo.lua", "name = \"Root Zip Mod\"\nversion = \"2.0\"\n"),
                ("scripts/main.lua", "return 1\n"),
            ],
        );

        let preview = inspect_manual_mod_zip(zip_path.to_string_lossy().to_string()).unwrap();
        assert_eq!(preview.name, "workshop-987654");
        assert_eq!(preview.display_name, "Root Zip Mod");
        assert_eq!(preview.workshop_id, "987654");

        fs::remove_dir_all(&base).unwrap();
    }
}

#!/usr/bin/env bash
# DST Hosting VPS installer / updater / uninstaller.
# Supported: Debian/Ubuntu x86_64 with systemd.
set -Eeuo pipefail

# ---------- Defaults ----------
ACTION="install"          # install | uninstall
PANEL_BINARY=""
PLAYER_BINARY=""
STATIC_PANEL_VERSION="1.0.0"
ADMIN_USER="admin"
ADMIN_PASSWORD=""
PANEL_PORT="8080"
WG_PORT="51820"
WG_INTERFACE="wg0"
WG_ADDRESS="10.8.0.1/24"
PUBLIC_HOST=""
PUBLIC_URL=""
CLUSTER_NAME="Cluster_1"
MODE="online"
ENABLE_CAVES="no"
START_SERVER="no"
CLUSTER_TOKEN=""
UPDATE_SERVER="no"
SKIP_DEPS="no"
SKIP_SERVER_DOWNLOAD="no"
WITH_WG="yes"
CONFIGURE_UFW="yes"
CLUSTER_PASSWORD=""
DRY_RUN="no"
PURGE="no"
SSH_PORT="22"

DATA_DIR="/var/lib/dst-host"
PANEL_DIR="/opt/dst-host"
SERVER_DIR="/opt/dst/server"
STEAMCMD_DIR="/opt/steamcmd"
DST_USER="dst"
DST_HOME="/home/dst"
KLEI_ROOT="${DST_HOME}/.klei"
KLEI_DIR="${KLEI_ROOT}/DoNotStarveTogether"
CONFIG_DIR="/etc/dst-host"
WG_DIR="/etc/wireguard"
PANEL_VERSION_FILE="${PANEL_DIR}/version"

log()  { printf '\033[1;36m[dst-host]\033[0m %s\n' "$*"; }
warn() { printf '\033[1;33m[dst-host][warn]\033[0m %s\n' "$*" >&2; }
die()  { printf '\033[1;31m[dst-host][error]\033[0m %s\n' "$*" >&2; exit 1; }

usage() {
  cat <<'EOF'
Usage: install.sh [options]

Fresh install / update:
  --panel-binary <path>     Required for install/update (Linux x64 self-contained dst-panel binary)
  --player-binary <path>    Optional Windows Player client installed for download from the panel login page
  --panel-version <ver>     Panel version to record (default: 1.0.0)
  --admin-user <name>       Bootstrap admin username (default: admin)
  --admin-password <pass>   Bootstrap admin password (min 6 chars; only used if no users exist yet)
  --panel-port <port>       Web panel TCP port (default: 8080)
  --cluster <name>          DST cluster folder name (default: Cluster_1)
  --mode online|offline     Initial cluster mode (default: online)
  --with-caves | --no-caves Enable/disable Caves shard (default: disabled)
  --token <cluster-token>   Klei cluster token for online mode
  --cluster-password <pass> Online join password (auto-generated when omitted)
  --public-host <host>      Public IPv4/hostname of this VPS (used in WireGuard client configs)
  --public-url <url>        Panel base URL (default: http://<public-host>:<port>)
  --wg-port <port>          WireGuard UDP port (default: 51820)
  --wg-interface <name>     WireGuard interface name (default: wg0)
  --wg-address <cidr>       WireGuard server address (default: 10.8.0.1/24)
  --no-wg                   Do not install/configure WireGuard
  --no-ufw                  Do not configure UFW
  --ssh-port <port>         SSH port to keep open in UFW (default: 22)
  --start-server            Start DST Master (and Caves) after install
  --skip-deps               Skip apt package installation
  --skip-server-download    Do not download/update DST dedicated server (requires preloaded files)
  --update                  Update panel binary/scripts/units only (skips deps & DST download)
  --update-server           Also run SteamCMD update for DST dedicated server (stops shards first)
  --dry-run                 Print actions without changing the system
  --uninstall               Stop and remove panel/game services and scripts (keeps saves/data)
  --purge                   With --uninstall: also delete saves, data, server files, WG config, user
  -h, --help                Show this help
EOF
}

need_arg() {
  [ $# -ge 2 ] && [ -n "${2:-}" ] || die "Option $1 requires a value."
}

while [ $# -gt 0 ]; do
  case "$1" in
    --panel-binary) need_arg "$@"; PANEL_BINARY="$2"; shift 2 ;;
    --player-binary) need_arg "$@"; PLAYER_BINARY="$2"; shift 2 ;;
    --panel-version) need_arg "$@"; STATIC_PANEL_VERSION="$2"; shift 2 ;;
    --admin-user) need_arg "$@"; ADMIN_USER="$2"; shift 2 ;;
    --admin-password) need_arg "$@"; ADMIN_PASSWORD="$2"; shift 2 ;;
    --panel-port) need_arg "$@"; PANEL_PORT="$2"; shift 2 ;;
    --cluster) need_arg "$@"; CLUSTER_NAME="$2"; shift 2 ;;
    --mode) need_arg "$@"; MODE="$2"; shift 2 ;;
    --with-caves) ENABLE_CAVES="yes"; shift ;;
    --no-caves) ENABLE_CAVES="no"; shift ;;
    --token) need_arg "$@"; CLUSTER_TOKEN="$2"; shift 2 ;;
    --cluster-password) need_arg "$@"; CLUSTER_PASSWORD="$2"; shift 2 ;;
    --public-host) need_arg "$@"; PUBLIC_HOST="$2"; shift 2 ;;
    --public-url) need_arg "$@"; PUBLIC_URL="$2"; shift 2 ;;
    --wg-port) need_arg "$@"; WG_PORT="$2"; shift 2 ;;
    --wg-interface) need_arg "$@"; WG_INTERFACE="$2"; shift 2 ;;
    --wg-address) need_arg "$@"; WG_ADDRESS="$2"; shift 2 ;;
    --no-wg) WITH_WG="no"; shift ;;
    --no-ufw) CONFIGURE_UFW="no"; shift ;;
    --ssh-port) need_arg "$@"; SSH_PORT="$2"; shift 2 ;;
    --start-server) START_SERVER="yes"; shift ;;
    --skip-deps) SKIP_DEPS="yes"; shift ;;
    --skip-server-download) SKIP_SERVER_DOWNLOAD="yes"; shift ;;
    --update) ACTION="update"; SKIP_DEPS="yes"; SKIP_SERVER_DOWNLOAD="yes"; shift ;;
    --update-server) UPDATE_SERVER="yes"; shift ;;
    --dry-run) DRY_RUN="yes"; shift ;;
    --uninstall) ACTION="uninstall"; shift ;;
    --purge) PURGE="yes"; shift ;;
    -h|--help) usage; exit 0 ;;
    *) die "Unknown option: $1 (use --help)" ;;
  esac
done

# ---------- Validation ----------
case "$MODE" in online|offline) ;; *) die "--mode must be online or offline." ;; esac
[[ "$CLUSTER_NAME" =~ ^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$ ]] || die "Invalid --cluster name."
[[ "$PANEL_PORT" =~ ^[0-9]+$ ]] && [ "$PANEL_PORT" -ge 1 ] && [ "$PANEL_PORT" -le 65535 ] || die "Invalid --panel-port."
[[ "$WG_PORT" =~ ^[0-9]+$ ]] && [ "$WG_PORT" -ge 1 ] && [ "$WG_PORT" -le 65535 ] || die "Invalid --wg-port."
[[ "$WG_INTERFACE" =~ ^[A-Za-z0-9_]{1,15}$ ]] || die "Invalid --wg-interface."
[[ "$WG_ADDRESS" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}/[0-9]{1,2}$ ]] || die "Invalid --wg-address (expected e.g. 10.8.0.1/24)."
[[ "$ADMIN_USER" =~ ^[A-Za-z0-9_][A-Za-z0-9_.-]{2,31}$ ]] || die "Invalid --admin-user."
if [ -n "$ADMIN_PASSWORD" ] && [ "${#ADMIN_PASSWORD}" -lt 6 ]; then die "--admin-password must be at least 6 characters."; fi
if [ -n "$CLUSTER_PASSWORD" ] && ! [[ "$CLUSTER_PASSWORD" =~ ^[A-Za-z0-9_.-]{6,64}$ ]]; then die "--cluster-password must be 6-64 chars (letters, digits, _ . -)."; fi

if [ "$ACTION" != "uninstall" ] && [ "$DRY_RUN" != "yes" ]; then
  [ "$(id -u)" -eq 0 ] || die "Run as root (use sudo)."
  if [ -z "$PANEL_BINARY" ]; then
    if [ -x "${PANEL_DIR}/dst-panel" ]; then PANEL_BINARY="${PANEL_DIR}/dst-panel"; else die "--panel-binary is required."; fi
  fi
  [ -f "$PANEL_BINARY" ] || die "Panel binary not found: $PANEL_BINARY"
  if [ -n "$PLAYER_BINARY" ]; then
    [ -f "$PLAYER_BINARY" ] || die "Player client binary not found: $PLAYER_BINARY"
  fi
fi

if [ -z "$PUBLIC_HOST" ]; then
  if [ -n "$PUBLIC_URL" ] && [[ "$PUBLIC_URL" =~ ^[a-z]+://([^/:]+) ]]; then
    PUBLIC_HOST="${BASH_REMATCH[1]}"
  elif [ "$DRY_RUN" != "yes" ]; then
    PUBLIC_HOST="$(curl -4 -fsS --max-time 4 https://api.ipify.org 2>/dev/null || hostname -I 2>/dev/null | awk '{print $1}' || true)"
  fi
  [ -n "$PUBLIC_HOST" ] || PUBLIC_HOST="127.0.0.1"
fi
if [ -z "$PUBLIC_URL" ]; then
  PUBLIC_URL="http://${PUBLIC_HOST}:${PANEL_PORT}"
fi

# On panel/script updates keep the mode the running panel/server already uses.
if [ "$ACTION" = "update" ] && [ -f "${DATA_DIR}/mode" ]; then
  EXISTING_MODE="$(tr -d '[:space:]' < "${DATA_DIR}/mode")"
  if [ "$EXISTING_MODE" = "online" ] || [ "$EXISTING_MODE" = "offline" ]; then
    MODE="$EXISTING_MODE"
  fi
fi

# ---------- Cluster password (online mode only) ----------
if [ "$MODE" = "offline" ]; then
  CLUSTER_PASSWORD=""
elif [ -z "$CLUSTER_PASSWORD" ]; then
  CLUSTER_PASSWORD="$(od -An -N6 -tx1 /dev/urandom | tr -d ' \n')"
fi

# ---------- Helpers ----------
run() {
  if [ "$DRY_RUN" = "yes" ]; then printf '[dry-run] %s\n' "$*"; else "$@"; fi
}
run_sh() {
  if [ "$DRY_RUN" = "yes" ]; then printf '[dry-run] bash -c %q\n' "$1"; else bash -c "$1"; fi
}
run_as_dst() {
  if [ "$DRY_RUN" = "yes" ]; then printf '[dry-run] (as %s) %s\n' "$DST_USER" "$*"; return 0; fi
  if command -v runuser >/dev/null 2>&1; then
    runuser -u "$DST_USER" -- "$@"
  else
    su -s /bin/bash "$DST_USER" -c "$(printf '%q ' "$@")"
  fi
}
write_file() {
  local path="$1" mode="${2:-0644}"
  if [ "$DRY_RUN" = "yes" ]; then
    printf '[dry-run] write %s (%s)\n' "$path" "$mode"
    cat >/dev/null
    return 0
  fi
  install -d -m 0755 "$(dirname "$path")"
  cat >"$path"
  chmod "$mode" "$path"
}
write_file_if_missing() {
  local path="$1" mode="${2:-0644}"
  if [ -e "$path" ]; then
    cat >/dev/null
    return 0
  fi
  write_file "$path" "$mode"
}
unit_exists() { [ -f "/etc/systemd/system/$1" ] || return 1; }

# ---------- Uninstall ----------
do_uninstall() {
  log "Stopping and disabling services..."
  run systemctl disable --now dst-panel.service 2>/dev/null || true
  run systemctl stop dst-master.service dst-caves.service 2>/dev/null || true
  run systemctl disable dst-master.service dst-caves.service 2>/dev/null || true
  if [ "$WITH_WG" = "yes" ]; then
    run systemctl disable --now "wg-quick@${WG_INTERFACE}.service" 2>/dev/null || true
  fi

  log "Removing unit files and helper scripts..."
  run rm -f /etc/systemd/system/dst-panel.service /etc/systemd/system/dst-master.service /etc/systemd/system/dst-caves.service
  run rm -f "${PANEL_DIR}/run-shard.sh" "${PANEL_DIR}/dst-panel" "${PANEL_VERSION_FILE}"
  run rm -rf "${PANEL_DIR}"
  run rm -rf "${CONFIG_DIR}"
  if [ "$WITH_WG" = "yes" ]; then
    run rm -f "${WG_DIR}/${WG_INTERFACE}.conf"
  fi
  run systemctl daemon-reload 2>/dev/null || true

  if [ "$PURGE" = "yes" ]; then
    log "Purging data, saves, server files and user..."
    run rm -rf "${DATA_DIR}" "${KLEI_DIR}" "${SERVER_DIR}"
    if id -u "$DST_USER" >/dev/null 2>&1; then
      run userdel -r "$DST_USER" 2>/dev/null || true
    fi
  else
    log "Saves and data kept:"
    log "  cluster saves: ${KLEI_DIR}/${CLUSTER_NAME}"
    log "  panel data:    ${DATA_DIR}"
    log "  DST server:    ${SERVER_DIR}"
    log "Run again with --purge to delete them."
  fi
  log "Uninstall complete."
}

if [ "$ACTION" = "uninstall" ]; then
  do_uninstall
  exit 0
fi

# ---------- System packages ----------
install_steamcmd() {
  local wrapper="/usr/local/bin/steamcmd"
  local wrapper_ok="no"
  if [ -f "$wrapper" ] && [ ! -L "$wrapper" ] && grep -qF "${STEAMCMD_DIR}/steamcmd.sh" "$wrapper" 2>/dev/null; then
    wrapper_ok="yes"
  fi
  if [ -x "${STEAMCMD_DIR}/steamcmd.sh" ] && [ -x "${STEAMCMD_DIR}/linux32/steamcmd" ] && [ "$wrapper_ok" = "yes" ]; then
    log "steamcmd already installed."
    return 0
  fi
  log "Installing SteamCMD from Valve..."
  if [ "$DRY_RUN" = "yes" ]; then
    printf '[dry-run] download steamcmd_linux.tar.gz to %s and write wrapper /usr/local/bin/steamcmd\n' "$STEAMCMD_DIR"
    return 0
  fi
  mkdir -p "$STEAMCMD_DIR"
  if [ ! -x "${STEAMCMD_DIR}/steamcmd.sh" ] || [ ! -x "${STEAMCMD_DIR}/linux32/steamcmd" ]; then
    curl -fsSL https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz | tar -xz -C "$STEAMCMD_DIR"
  fi
  chmod +x "${STEAMCMD_DIR}/steamcmd.sh"
  [ -f "${STEAMCMD_DIR}/linux32/steamcmd" ] && chmod +x "${STEAMCMD_DIR}/linux32/steamcmd"
  rm -f "$wrapper"
  printf '#!/bin/sh\nexec "%s/steamcmd.sh" "$@"\n' "$STEAMCMD_DIR" > "$wrapper"
  chmod 755 "$wrapper"
  if [ ! -x "${STEAMCMD_DIR}/steamcmd.sh" ] || [ ! -f "${STEAMCMD_DIR}/linux32/steamcmd" ]; then
    die "SteamCMD installation failed: ${STEAMCMD_DIR}/linux32/steamcmd missing."
  fi
}

if [ "$SKIP_DEPS" != "yes" ]; then
  command -v apt-get >/dev/null 2>&1 || die "This installer supports Debian/Ubuntu (apt-get not found)."
  log "Installing system packages (this may take a minute)..."
  if [ "$DRY_RUN" = "yes" ]; then
    echo "[dry-run] dpkg --add-architecture i386"
    echo "[dry-run] apt-get update && apt-get install -y curl ca-certificates tar unzip zip wireguard-tools iptables iproute2 lib32gcc-s1 lib32stdc++6 ufw"
  else
    export DEBIAN_FRONTEND=noninteractive
    dpkg --add-architecture i386 || true
    apt-get update -y
    apt-get install -y --no-install-recommends \
      curl ca-certificates tar unzip zip gzip iptables iproute2 \
      lib32gcc-s1 lib32stdc++6 wireguard-tools ufw
    # libcurl soname differs between Ubuntu 22.04 and 24.04.
    apt-get install -y --no-install-recommends libcurl4 2>/dev/null || apt-get install -y --no-install-recommends libcurl4t64 2>/dev/null || true
  fi
else
  log "Skipping system package installation (--skip-deps)."
fi

# ---------- Users and directories ----------
log "Creating '${DST_USER}' user and directories..."
if ! id -u "$DST_USER" >/dev/null 2>&1; then
  run useradd --create-home --home-dir "$DST_HOME" --shell /bin/bash "$DST_USER"
else
  run install -d -m 0755 -o "$DST_USER" -g "$DST_USER" "$DST_HOME"
fi
run install -d -m 0755 "$PANEL_DIR"
run install -d -m 0755 "$CONFIG_DIR"
run install -d -m 0755 "$WG_DIR"
run install -d -m 0750 "$DATA_DIR" "$DATA_DIR/backups" "$DATA_DIR/mods"
run install -d -m 0755 "$SERVER_DIR"
run install -d -m 0755 "$KLEI_DIR" "${KLEI_DIR}/${CLUSTER_NAME}" "${KLEI_DIR}/${CLUSTER_NAME}/Master" "${KLEI_DIR}/${CLUSTER_NAME}/Caves"
run chown -R "${DST_USER}:${DST_USER}" "$DST_HOME" "$SERVER_DIR"

# ---------- SteamCMD & DST server files ----------
DST_SERVER_BIN="${SERVER_DIR}/bin64/dontstarve_dedicated_server_nullrenderer_x64"
NEED_SERVER_DOWNLOAD="no"
if [ ! -x "$DST_SERVER_BIN" ]; then NEED_SERVER_DOWNLOAD="yes"; fi
if [ "$SKIP_SERVER_DOWNLOAD" = "yes" ]; then NEED_SERVER_DOWNLOAD="no"; fi
if [ "$UPDATE_SERVER" = "yes" ]; then NEED_SERVER_DOWNLOAD="yes"; fi

if [ "$NEED_SERVER_DOWNLOAD" = "yes" ]; then
  install_steamcmd
  if [ "$DRY_RUN" != "yes" ] && [ -d "$STEAMCMD_DIR" ]; then
    chown -R "${DST_USER}:${DST_USER}" "$STEAMCMD_DIR" 2>/dev/null || true
  fi
  if ! command -v steamcmd >/dev/null 2>&1 && [ "$DRY_RUN" != "yes" ]; then
    die "steamcmd is not installed; cannot download DST dedicated server."
  fi
  if [ "$UPDATE_SERVER" = "yes" ]; then
    log "Stopping shards before DST server update..."
    run systemctl stop dst-caves.service dst-master.service 2>/dev/null || true
  fi
  log "Downloading/updating Don't Starve Together dedicated server (app 343050, ~3 GB)..."
  if [ "$DRY_RUN" = "yes" ]; then
    printf '[dry-run] (as %s) steamcmd +force_install_dir %s +login anonymous +app_update 343050 validate +quit\n' "$DST_USER" "$SERVER_DIR"
  else
    # First run of steamcmd bootstraps itself; allow it to update.
    run_as_dst env HOME="$DST_HOME" steamcmd +force_install_dir "$SERVER_DIR" +login anonymous +app_update 343050 validate +quit
    chown -R "${DST_USER}:${DST_USER}" "$SERVER_DIR"
  fi
  if [ "$DRY_RUN" != "yes" ] && [ ! -x "$DST_SERVER_BIN" ]; then
    die "DST server binary not found after SteamCMD run: $DST_SERVER_BIN"
  fi
else
  log "Skipping DST server download (binary present or --skip-server-download)."
fi

# ---------- Cluster configuration ----------
CLUSTER_DIR="${KLEI_DIR}/${CLUSTER_NAME}"
log "Writing cluster defaults in ${CLUSTER_DIR} (existing files are preserved)..."
OFF_FLAG="false"; LAN_FLAG="false"
if [ "$MODE" = "offline" ]; then OFF_FLAG="true"; LAN_FLAG="true"; fi
CAVES_FLAG="false"; [ "$ENABLE_CAVES" = "yes" ] && CAVES_FLAG="true"
CAVES_ID=$(( (RANDOM << 15 ^ RANDOM) % 2000000000 + 1000000 ))

write_file_if_missing "${CLUSTER_DIR}/cluster.ini" 0640 <<EOF
[GAMEPLAY]
game_mode = survival
max_players = 6
pvp = false
pause_when_empty = true

[NETWORK]
lan_only_cluster = ${LAN_FLAG}
cluster_password = ${CLUSTER_PASSWORD}
cluster_description = 
cluster_name = DST Hosting Server
offline_cluster = ${OFF_FLAG}
cluster_language = en

[MISC]
console_enabled = true

[SHARD]
shard_enabled = ${CAVES_FLAG}
bind_ip = 127.0.0.1
master_ip = 127.0.0.1
master_port = 10888
cluster_key = defaultPass
EOF

write_file_if_missing "${CLUSTER_DIR}/Master/server.ini" 0640 <<EOF
[NETWORK]
server_port = 10999

[SHARD]
is_master = true

[ACCOUNT]
encode_user_path = true
EOF

write_file_if_missing "${CLUSTER_DIR}/Caves/server.ini" 0640 <<EOF
[NETWORK]
server_port = 10998

[SHARD]
is_master = false
name = Caves
id = ${CAVES_ID}

[ACCOUNT]
encode_user_path = true

[STEAM]
master_server_port = 27017
authentication_port = 8767
EOF

if [ -n "$CLUSTER_TOKEN" ]; then
  log "Writing cluster token."
  write_file "${CLUSTER_DIR}/cluster_token.txt" 0600 <<<"$CLUSTER_TOKEN"
elif [ "$MODE" = "online" ] && [ ! -f "${CLUSTER_DIR}/cluster_token.txt" ]; then
  warn "Online mode requires a Klei cluster token at ${CLUSTER_DIR}/cluster_token.txt (none provided)."
fi

# Preserve/repair the online cluster password when cluster.ini already exists.
if [ "$MODE" = "online" ] && [ -f "${CLUSTER_DIR}/cluster.ini" ]; then
  CURRENT_PW="$(sed -n 's/^[[:space:]]*cluster_password[[:space:]]*=[[:space:]]*//p' "${CLUSTER_DIR}/cluster.ini" | head -n 1 | tr -d '\r')"
  if [ -z "$CURRENT_PW" ]; then
    if grep -q '^[[:space:]]*cluster_password[[:space:]]*=' "${CLUSTER_DIR}/cluster.ini"; then
      sed -i "0,/^[[:space:]]*cluster_password[[:space:]]*=.*/s//cluster_password = ${CLUSTER_PASSWORD}/" "${CLUSTER_DIR}/cluster.ini"
    else
      sed -i "/^\[NETWORK\]/a cluster_password = ${CLUSTER_PASSWORD}" "${CLUSTER_DIR}/cluster.ini"
    fi
    CURRENT_PW="$CLUSTER_PASSWORD"
  fi
  CLUSTER_PASSWORD="$CURRENT_PW"
fi

# initial mode file consumed by run-shard.sh / panel
write_file "${DATA_DIR}/mode" 0644 <<<"${MODE}"
run chown -R "${DST_USER}:${DST_USER}" "${CLUSTER_DIR}"

# ---------- run-shard.sh ----------
log "Installing run-shard.sh wrapper..."
write_file "${PANEL_DIR}/run-shard.sh" 0755 <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
SHARD="${1:?shard required}"
CLUSTER="${2:-Cluster_1}"
MODE_FILE="/var/lib/dst-host/mode"
MODE="online"
if [ -f "$MODE_FILE" ]; then MODE="$(tr -d '[:space:]' < "$MODE_FILE")"; fi
FLAGS=()
if [ "$MODE" = "offline" ]; then FLAGS+=(-offline); fi
BIN="/opt/dst/server/bin64/dontstarve_dedicated_server_nullrenderer_x64"
CMD_DIR="/run/dst-host"
mkdir -p "$CMD_DIR"
FIFO="${CMD_DIR}/${SHARD,,}.commands"
rm -f "$FIFO"
mkfifo "$FIFO"
chown "${DST_USER:-dst}:${DST_USER:-dst}" "$FIFO" 2>/dev/null || true
chmod 0660 "$FIFO" || true
# Keep the FIFO open read/write so the server never sees EOF between console commands.
exec 3<>"$FIFO"
cd /opt/dst/server/bin64
exec "$BIN" "${FLAGS[@]}" -console \
  -persistent_storage_root /home/dst/.klei \
  -conf_dir DoNotStarveTogether \
  -cluster "$CLUSTER" \
  -shard "$SHARD" <&3 2>&1
EOF

# ---------- systemd units ----------
log "Installing systemd units..."
run install -d -m 0755 /etc/systemd/system

write_file /etc/systemd/system/dst-master.service 0644 <<EOF
[Unit]
Description=Don't Starve Together Master Shard (DST Hosting)
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=${DST_USER}
Group=${DST_USER}
WorkingDirectory=${SERVER_DIR}/bin64
ExecStart=${PANEL_DIR}/run-shard.sh Master ${CLUSTER_NAME}
Restart=always
RestartSec=5
TimeoutStopSec=40
KillSignal=SIGTERM
LimitNOFILE=65536
RuntimeDirectory=dst-host
RuntimeDirectoryMode=0755

[Install]
WantedBy=multi-user.target
EOF

write_file /etc/systemd/system/dst-caves.service 0644 <<EOF
[Unit]
Description=Don't Starve Together Caves Shard (DST Hosting)
After=network-online.target dst-master.service
Wants=network-online.target

[Service]
Type=simple
User=${DST_USER}
Group=${DST_USER}
WorkingDirectory=${SERVER_DIR}/bin64
ExecStart=${PANEL_DIR}/run-shard.sh Caves ${CLUSTER_NAME}
Restart=always
RestartSec=5
TimeoutStopSec=40
KillSignal=SIGTERM
LimitNOFILE=65536
RuntimeDirectory=dst-host
RuntimeDirectoryMode=0755

[Install]
WantedBy=multi-user.target
EOF

# ---------- WireGuard ----------
if [ "$WITH_WG" = "yes" ]; then
  log "Configuring WireGuard (${WG_INTERFACE}, ${WG_ADDRESS}, UDP ${WG_PORT})..."
  if [ "$DRY_RUN" = "yes" ]; then
    echo "[dry-run] generate WireGuard server key pair if missing"
    echo "[dry-run] write ${WG_DIR}/${WG_INTERFACE}.conf"
    echo "[dry-run] WireGuard will be enabled/started only when MODE=offline (online keeps it stopped/disabled)"
  else
    if ! command -v wg >/dev/null 2>&1; then
      warn "wg tool missing; skipping WireGuard configuration."
    else
      install -d -m 0700 "${DATA_DIR}"
      if [ ! -s "${DATA_DIR}/wg-server.key" ]; then
        umask 077
        wg genkey > "${DATA_DIR}/wg-server.key"
        wg pubkey < "${DATA_DIR}/wg-server.key" > "${DATA_DIR}/wg-server.pub"
        chmod 0600 "${DATA_DIR}/wg-server.key"
        chmod 0644 "${DATA_DIR}/wg-server.pub"
      fi
      SERVER_PRIV="$(tr -d '[:space:]' < "${DATA_DIR}/wg-server.key")"
      if [ ! -f "${WG_DIR}/${WG_INTERFACE}.conf" ]; then
        cat > "${WG_DIR}/${WG_INTERFACE}.conf" <<EOF
[Interface]
Address = ${WG_ADDRESS}
ListenPort = ${WG_PORT}
PrivateKey = ${SERVER_PRIV}
PostUp = sysctl -w net.ipv4.ip_forward=1; iptables -A FORWARD -i ${WG_INTERFACE} -o ${WG_INTERFACE} -j ACCEPT
PostDown = iptables -D FORWARD -i ${WG_INTERFACE} -o ${WG_INTERFACE} -j ACCEPT
EOF
        chmod 0600 "${WG_DIR}/${WG_INTERFACE}.conf"
      fi
      if [ "$MODE" = "offline" ]; then
        systemctl enable "wg-quick@${WG_INTERFACE}.service" >/dev/null 2>&1 || true
        systemctl restart "wg-quick@${WG_INTERFACE}.service" 2>/dev/null || warn "Could not start WireGuard interface yet (will work after panel adds a peer / module check)."
      else
        systemctl disable --now "wg-quick@${WG_INTERFACE}.service" >/dev/null 2>&1 || true
        systemctl stop "wg-quick@${WG_INTERFACE}.service" >/dev/null 2>&1 || true
        log "Online mode: WireGuard is installed for offline switching but kept stopped/disabled."
      fi
      if [ -f /etc/sysctl.d/99-dst-host.conf ] || true; then
        echo "net.ipv4.ip_forward=1" > /etc/sysctl.d/99-dst-host.conf
      fi
    fi
  fi
fi

# ---------- Panel ----------
log "Installing panel binary into ${PANEL_DIR}..."
PANEL_SRC="$PANEL_BINARY"
PANEL_TMP=""
if [ "$DRY_RUN" != "yes" ] && { [ "${PANEL_SRC##*.}" = "gz" ] || gzip -t "$PANEL_SRC" 2>/dev/null; }; then
  PANEL_TMP="$(mktemp)"
  gzip -dc "$PANEL_SRC" > "$PANEL_TMP" || die "Failed to decompress panel payload: $PANEL_SRC"
  PANEL_SRC="$PANEL_TMP"
fi
if [ "$DRY_RUN" = "yes" ]; then
  printf '[dry-run] install -m 0755 %s %s/dst-panel (decompress gzip payload if needed)\n' "$PANEL_BINARY" "$PANEL_DIR"
else
  install -m 0755 "$PANEL_SRC" "${PANEL_DIR}/dst-panel.new"
  mv -f "${PANEL_DIR}/dst-panel.new" "${PANEL_DIR}/dst-panel"
  if [ -n "$PANEL_TMP" ]; then rm -f "$PANEL_TMP"; fi
fi
write_file "${PANEL_VERSION_FILE}" 0644 <<<"${STATIC_PANEL_VERSION}"
# ---------- Player client download (served by the panel login page) ----------
CLIENT_DIR="${PANEL_DIR}/client"
CLIENT_FILE="${CLIENT_DIR}/DST-Hosting-Player.exe"
if [ -n "$PLAYER_BINARY" ]; then
  log "Installing Windows Player client into ${CLIENT_DIR}..."
  PLAYER_SRC="$PLAYER_BINARY"
  PLAYER_TMP=""
  if [ "$DRY_RUN" != "yes" ] && { [ "${PLAYER_SRC##*.}" = "gz" ] || gzip -t "$PLAYER_SRC" 2>/dev/null; }; then
    PLAYER_TMP="$(mktemp)"
    gzip -dc "$PLAYER_SRC" > "$PLAYER_TMP" || die "Failed to decompress Player payload: $PLAYER_SRC"
    PLAYER_SRC="$PLAYER_TMP"
  fi
  if [ "$DRY_RUN" = "yes" ]; then
    printf '[dry-run] install -m 0644 %s %s (decompress gzip payload if needed)\n' "$PLAYER_BINARY" "$CLIENT_FILE"
  else
    install -d -m 0755 "$CLIENT_DIR"
    install -m 0644 "$PLAYER_SRC" "${CLIENT_FILE}.new"
    mv -f "${CLIENT_FILE}.new" "$CLIENT_FILE"
    if [ -n "$PLAYER_TMP" ]; then rm -f "$PLAYER_TMP"; fi
    log "Player client installed: ${CLIENT_FILE}"
  fi
elif [ -f "$CLIENT_FILE" ]; then
  log "Keeping existing Player client at ${CLIENT_FILE}."
else
  warn "No Player client uploaded; login-page download will stay unavailable until the next Admin app update."
fi
# keep installer copy for manual/offline uninstall later
if [ -f "$0" ] && [ "$DRY_RUN" != "yes" ]; then
  cp -f "$0" "${PANEL_DIR}/install.sh" 2>/dev/null || true
  chmod 0755 "${PANEL_DIR}/install.sh" 2>/dev/null || true
fi

write_file "${CONFIG_DIR}/panel.env" 0600 <<EOF
ASPNETCORE_URLS=http://0.0.0.0:${PANEL_PORT}
DSTHOST_DATA_DIR=${DATA_DIR}
DSTHOST_SERVER_DIR=${SERVER_DIR}
DSTHOST_KLEI_DIR=${KLEI_DIR}
DSTHOST_CLUSTER_NAME=${CLUSTER_NAME}
DSTHOST_MOCK=0
DSTHOST_VERSION=${STATIC_PANEL_VERSION}
DSTHOST_ADMIN_USER=${ADMIN_USER}
DSTHOST_ADMIN_PASSWORD=${ADMIN_PASSWORD}
DSTHOST_PUBLIC_HOST=${PUBLIC_HOST}
DSTHOST_PUBLIC_URL=${PUBLIC_URL}
DSTHOST_WG_INTERFACE=${WG_INTERFACE}
DSTHOST_WG_CONFIG=${WG_DIR}/${WG_INTERFACE}.conf
DSTHOST_WG_PORT=${WG_PORT}
DSTHOST_WG_ADDRESS=${WG_ADDRESS}
DSTHOST_STEAMCMD=steamcmd
DSTHOST_DST_USER=${DST_USER}
DSTHOST_CLIENT_APP=${CLIENT_FILE}
EOF

run install -d -m 0755 "${KLEI_DIR}"
write_file /etc/systemd/system/dst-panel.service 0644 <<EOF
[Unit]
Description=DST Hosting Web Panel
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=root
EnvironmentFile=${CONFIG_DIR}/panel.env
ExecStart=${PANEL_DIR}/dst-panel
Restart=always
RestartSec=3

[Install]
WantedBy=multi-user.target
EOF

# ---------- UFW ----------
if [ "$CONFIGURE_UFW" = "yes" ] && command -v ufw >/dev/null 2>&1; then
  log "Configuring UFW firewall rules..."
  if [ "$DRY_RUN" = "yes" ]; then
    echo "[dry-run] ufw allow ${SSH_PORT}/tcp"
    echo "[dry-run] ufw allow ${PANEL_PORT}/tcp"
    if [ "$WITH_WG" = "yes" ] && [ "$MODE" = "offline" ]; then
      echo "[dry-run] ufw allow ${WG_PORT}/udp"
    else
      echo "[dry-run] ufw delete allow ${WG_PORT}/udp (online mode keeps WireGuard closed)"
    fi
    echo "[dry-run] ufw allow 10999/udp 10998/udp 27016/udp 27017/udp 8766/udp 8767/udp"
    echo "[dry-run] ufw --force enable"
  else
    ufw allow "${SSH_PORT}/tcp" >/dev/null || true
    ufw allow "${PANEL_PORT}/tcp" >/dev/null || true
    if [ "$WITH_WG" = "yes" ] && [ "$MODE" = "offline" ]; then
      ufw allow "${WG_PORT}/udp" >/dev/null || true
    else
      ufw delete allow "${WG_PORT}/udp" >/dev/null 2>&1 || true
    fi
    for p in 10999 10998 27016 27017 8766 8767; do ufw allow "${p}/udp" >/dev/null || true; done
    ufw --force enable >/dev/null || true
  fi
elif [ "$CONFIGURE_UFW" = "yes" ]; then
  warn "ufw not installed; skipping firewall configuration."
fi

# ---------- Enable / start services ----------
log "Reloading systemd and starting panel service..."
run systemctl daemon-reload
run systemctl enable dst-master.service >/dev/null 2>&1 || true
if [ "$ENABLE_CAVES" = "yes" ]; then
  run systemctl enable dst-caves.service >/dev/null 2>&1 || true
else
  if [ "$DRY_RUN" != "yes" ]; then systemctl disable dst-caves.service >/dev/null 2>&1 || true; fi
fi
run systemctl enable dst-panel.service >/dev/null 2>&1 || true
run systemctl restart dst-panel.service
if [ "$DRY_RUN" != "yes" ]; then
  sleep 2
  if systemctl is-active --quiet dst-panel.service; then
    log "Panel service is active."
  else
    warn "Panel service is not active yet; check: journalctl -u dst-panel -n 50 --no-pager"
  fi
fi

if [ "$START_SERVER" = "yes" ]; then
  log "Starting DST shard(s)..."
  run systemctl restart dst-master.service
  if [ "$ENABLE_CAVES" = "yes" ]; then run systemctl restart dst-caves.service; fi
fi

# ---------- Summary ----------
echo
log "=============================================="
log "DST Hosting installed"
log "  Panel URL : ${PUBLIC_URL}"
log "  Admin user: ${ADMIN_USER}"
if [ -n "$ADMIN_PASSWORD" ]; then
  log "  Admin pass: (as provided; first run only if no users existed)"
else
  log "  Admin pass: see ${DATA_DIR}/bootstrap-admin.txt or panel logs (generated if no users existed)"
fi
log "  Cluster   : ${KLEI_DIR}/${CLUSTER_NAME}"
log "  Mode      : ${MODE}"
log "  Caves     : ${ENABLE_CAVES}"
if [ "$WITH_WG" = "yes" ]; then
  log "  WireGuard : ${PUBLIC_HOST}:${WG_PORT}/udp (${WG_ADDRESS})"
fi
log "  DST ports : 10999/udp (Master), 10998/udp (Caves)"
log "=============================================="
log "Next steps: create a panel user / WireGuard peer in the panel, then start the server."

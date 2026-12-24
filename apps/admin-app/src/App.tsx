import { useEffect, useMemo, useState, type ReactNode } from "react";
import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { open } from "@tauri-apps/plugin-dialog";
import { Icon, BrandMark, type IconName } from "./icons";
import { TransferCard, type TransferActivity } from "./TransferCard";

type Page = "connect" | "install" | "server" | "saves" | "mods";

type LocalMod = {
  name: string;
  displayName: string;
  author: string;
  description: string;
  version: string;
  sizeBytes: number;
  folderName: string;
  path: string;
  workshopId: string;
};

type ManualModPreview = {
  name: string;
  displayName: string;
  author: string;
  description: string;
  version: string;
  sizeBytes: number;
  folderName: string;
  workshopId: string;
};

type ConnInfo = {
  host: string;
  port: number;
  username: string;
  fingerprint: string;
  isRoot: boolean;
  sudoOk: boolean;
};

type Profile = {
  id: string;
  name: string;
  host: string;
  port: string;
  username: string;
  authType: "password" | "key";
  keyPath: string;
  fingerprint: string;
  panelPort: string;
};

type PanelAuth = { token: string; username: string };

type FormState = {
  host: string;
  port: string;
  username: string;
  authType: "password" | "key";
  secret: string;
  keyPath: string;
  name: string;
};

type InstallCfg = {
  adminUser: string;
  adminPassword: string;
  panelPort: string;
  wgPort: string;
  wgAddress: string;
  cluster: string;
  mode: "online" | "offline";
  caves: boolean;
  startServer: boolean;
  token: string;
};

type ServiceStatus = { name: string; active: boolean; state: string; subState: string; mainPid: number | null; memoryBytes: number | null };
type PortStatus = { protocol: string; port: number; listening: boolean };
type Metrics = { cpuPercent: number; memoryTotalMb: number; memoryUsedMb: number; diskTotalGb: number; diskUsedGb: number; load1: number; load5: number; load15: number };
type StatusDto = {
  panelVersion: string; mock: boolean; mode: string; cavesEnabled: boolean; clusterName: string;
  master: ServiceStatus; caves: ServiceStatus; ports: PortStatus[]; metrics: Metrics;
  dstVersion: string | null; lastLogLine: string | null; checkedAt: string; notes: string[];
};
type ModDto = { name: string; sha256: string; sizeBytes: number; uploadedAt: string; enabled: boolean; hasModInfo: boolean; downloadUrl: string; version?: string | null; author?: string | null; workshopId?: string | null; displayName?: string | null };
type UpdateInfo = { panelVersion: string; installedDstVersion: string | null; installedBuildId: string | null; latestBuildId: string | null; updateAvailable: boolean; steamCmdAvailable: boolean; notes: string | null };
type BackupDto = { name: string; sizeBytes: number; createdAt: string };
type CommandResult = { success: boolean; output: string; error: string | null };
type InstallResult = { success: boolean; output: string; exitCode: number };
type InstallState = { installed: boolean; panelInstalled: boolean; dstInstalled: boolean; panelVersion: string; panelPort: string; mode: string; cluster: string; adminUser: string; adminPassword: string; tokenPresent: boolean; joinPassword: string; serverName: string };
type HostKeyInfo = { fingerprint: string };
type LogLine = { line: string };
type PanelBundle = { status: StatusDto; mods: ModDto[]; updates: UpdateInfo | null };
type ParsedSsh = {
  panel: string; master: string; caves: string; cavesEnabled: string; panelVersion: string; dstVersion: string;
  load: string; memTotalMb: number; memAvailMb: number; diskTotalGb: number; diskUsedGb: number; modsCount: number;
  listeners: Record<number, boolean>; wireguard: string; raw: string;
};
type ModalState = { title: string; body: ReactNode; confirmLabel: string; cancelLabel?: string; danger?: boolean; onConfirm: () => Promise<void> | void };

const LS_PROFILES = "dsthost.admin.profiles";
const LS_TRUSTED = "dsthost.admin.trusted";
const LS_PANEL_TOKENS = "dsthost.admin.panelTokens";
const LS_PANEL_PORT = "dsthost.admin.panelPort";

const panelPorts = [10999, 10998, 51820, 8080, 27016, 27017, 8766, 8767];

function loadJson<T>(key: string, fallback: T): T {
  try {
    const raw = localStorage.getItem(key);
    return raw ? (JSON.parse(raw) as T) : fallback;
  } catch {
    return fallback;
  }
}
function saveJson(key: string, value: unknown) {
  try { localStorage.setItem(key, JSON.stringify(value)); } catch { /* ignore */ }
}
function errText(e: unknown): string {
  if (typeof e === "string") return e;
  if (e instanceof Error) return e.message;
  return String(e);
}
function genPassword(): string {
  const chars = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
  const arr = new Uint32Array(16);
  crypto.getRandomValues(arr);
  return Array.from(arr, (n) => chars[n % chars.length]).join("");
}
function trustKey(host: string, port: string | number) {
  return `${host.trim()}:${String(port).trim()}`;
}
function bytesToBase64(bytes: Uint8Array): string {
  let binary = "";
  const chunk = 0x8000;
  for (let i = 0; i < bytes.length; i += chunk) {
    binary += String.fromCharCode(...bytes.subarray(i, i + chunk));
  }
  return btoa(binary);
}
function formatBytes(n: number): string {
  if (n >= 1e9) return `${(n / 1e9).toFixed(2)} GB`;
  if (n >= 1e6) return `${(n / 1e6).toFixed(1)} MB`;
  if (n >= 1e3) return `${(n / 1e3).toFixed(1)} KB`;
  return `${n} B`;
}
function formatDate(iso: string): string {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleString();
}
function parseSshStatus(raw: string): ParsedSsh {
  const get = (key: string) => {
    const m = raw.match(new RegExp(`^${key}=(.*)$`, "m"));
    return m ? m[1].trim() : "";
  };
  const listenersSection = raw.split("--- listeners ---")[1]?.split("--- wireguard ---")[0] ?? "";
  const listeners: Record<number, boolean> = {};
  for (const p of panelPorts) listeners[p] = new RegExp(`:${p}\\b`).test(listenersSection);
  const wgSection = raw.split("--- wireguard ---")[1] ?? "";
  const num = (v: string) => { const n = Number(v); return Number.isFinite(n) ? n : 0; };
  return {
    panel: get("panel"),
    master: get("master"),
    caves: get("caves"),
    cavesEnabled: get("caves_enabled"),
    panelVersion: get("panel_version"),
    dstVersion: get("dst_version"),
    load: get("load"),
    memTotalMb: num(get("mem_total_mb")),
    memAvailMb: num(get("mem_avail_mb")),
    diskTotalGb: num(get("disk_total_gb")),
    diskUsedGb: num(get("disk_used_gb")),
    modsCount: num(get("mods_count")),
    listeners,
    wireguard: wgSection.trim(),
    raw,
  };
}

function base64ToBytes(b64: string): Uint8Array {
  const binary = atob(b64);
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) out[i] = binary.charCodeAt(i);
  return out;
}

function uploadModWithProgress<T>(url: string, token: string, form: FormData, onProgress?: (loaded: number, total: number) => void): Promise<T> {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open("POST", url);
    xhr.setRequestHeader("Authorization", `Bearer ${token}`);
    xhr.upload.onprogress = (e) => { if (e.lengthComputable) onProgress?.(e.loaded, e.total); };
    xhr.onerror = () => reject(new Error("Upload failed (network error)."));
    xhr.onload = () => {
      if (xhr.status >= 200 && xhr.status < 300) {
        try { resolve(JSON.parse(xhr.responseText) as T); } catch { resolve(undefined as T); }
      } else {
        let msg = `HTTP ${xhr.status}`;
        try { const j = JSON.parse(xhr.responseText); msg = j.error || j.message || msg; } catch { /* ignore */ }
        reject(new Error(msg));
      }
    };
    xhr.send(form);
  });
}

async function panelRequest<T>(base: string, token: string | null, path: string, method = "GET", body?: unknown): Promise<T> {
  const res = await fetch(`${base.replace(/\/$/, "")}${path}`, {
    method,
    headers: {
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
      ...(body !== undefined ? { "Content-Type": "application/json" } : {}),
    },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  if (!res.ok) {
    let message = `HTTP ${res.status}`;
    try {
      const data = await res.json();
      message = data.error || data.message || message;
    } catch { /* ignore */ }
    const err = new Error(message) as Error & { status?: number };
    err.status = res.status;
    throw err;
  }
  if (res.status === 204) return undefined as T;
  return (await res.json()) as T;
}

function Badge({ tone, children, dot = true }: { tone?: "ok" | "info" | "warn" | "danger" | "pending" | "gold"; children: ReactNode; dot?: boolean }) {
  return <span className={`badge ${tone ?? ""}`}>{dot && <span className="dot" />}{children}</span>;
}

function KV({ k, v }: { k: ReactNode; v: ReactNode }) {
  return <div className="kv"><span className="k">{k}</span><span className="v">{v}</span></div>;
}

function Toggle({ on, onClick, children }: { on: boolean; onClick: () => void; children: ReactNode }) {
  return (
    <button type="button" className="toggle-row" onClick={onClick}>
      <span className={`toggle ${on ? "on" : ""}`} />
      {children}
    </button>
  );
}

const navItems: { page: Page; label: string; icon: IconName }[] = [
  { page: "connect", label: "Connect", icon: "plug" },
  { page: "install", label: "Install & Update", icon: "rocket" },
  { page: "server", label: "Server", icon: "gauge" },
  { page: "saves", label: "Saves & Backups", icon: "database" },
  { page: "mods", label: "Mods", icon: "puzzle" },
];

const pageMeta: Record<Page, { crumb: string; title: string }> = {
  connect: { crumb: "Admin / Connection", title: "Connect to VPS" },
  install: { crumb: "Admin / Setup", title: "Install & Update" },
  server: { crumb: "Admin / Server", title: "Server health & control" },
  saves: { crumb: "Admin / Data", title: "Saves & backups" },
  mods: { crumb: "Admin / Content", title: "Mods" },
};

export default function App() {
  const [page, setPage] = useState<Page>("connect");
  const [conn, setConn] = useState<ConnInfo | null>(null);
  const [connecting, setConnecting] = useState(false);
  const [form, setForm] = useState<FormState>(() => ({ host: "", port: "22", username: "root", authType: "password", secret: "", keyPath: "", name: "" }));
  const [profiles, setProfiles] = useState<Profile[]>(() => loadJson<Profile[]>(LS_PROFILES, []));
  const [trusted, setTrusted] = useState<Record<string, string>>(() => loadJson<Record<string, string>>(LS_TRUSTED, {}));
  const [probedFingerprint, setProbedFingerprint] = useState("");
  const [preflightDone, setPreflightDone] = useState(false);
  const [installState, setInstallState] = useState<InstallState | null>(null);
  const [serverNameDraft, setServerNameDraft] = useState("");
  const [logs, setLogs] = useState<string[]>([]);
  const [busy, setBusy] = useState("");
  const [toast, setToast] = useState<{ kind: "ok" | "error" | "warn" | "info"; text: string } | null>(null);
  const [modal, setModal] = useState<ModalState | null>(null);
  const [modalBusy, setModalBusy] = useState(false);
  useEffect(() => {
    if (!modal) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape" && !modalBusy) setModal(null);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [modal, modalBusy]);
  const [installCfg, setInstallCfg] = useState<InstallCfg>(() => ({
    adminUser: "admin",
    adminPassword: genPassword(),
    panelPort: localStorage.getItem(LS_PANEL_PORT) || "8080",
    wgPort: "51820",
    wgAddress: "10.8.0.1/24",
    cluster: "Cluster_1",
    mode: "online",
    caves: false,
    startServer: true,
    token: "",
  }));
  const [panelTokens, setPanelTokens] = useState<Record<string, PanelAuth>>(() => loadJson<Record<string, PanelAuth>>(LS_PANEL_TOKENS, {}));
  const [panelUsers, setPanelUsers] = useState<Record<string, string>>({});
  const [panelPass, setPanelPass] = useState("");
  const [panelData, setPanelData] = useState<PanelBundle | null>(null);
  const [updates, setUpdates] = useState<UpdateInfo | null>(null);
  const [panelError, setPanelError] = useState("");
  const [sshParsed, setSshParsed] = useState<ParsedSsh | null>(null);
  const [sshError, setSshError] = useState("");
  const [refreshTick, setRefreshTick] = useState(0);
  const [backups, setBackups] = useState<BackupDto[]>([]);
  const [backupsLoaded, setBackupsLoaded] = useState(false);
  const [lastDownload, setLastDownload] = useState("");
  const [purge, setPurge] = useState(false);

  const panelBase = useMemo(() => {
    const host = (conn?.host || form.host).trim();
    const port = installCfg.panelPort.trim() || "8080";
    return host ? `http://${host}:${port}` : "";
  }, [conn?.host, form.host, installCfg.panelPort]);
  const panelAuth = panelBase ? panelTokens[panelBase] : undefined;
  const panelUsername = panelBase ? (panelUsers[panelBase] ?? installCfg.adminUser) : installCfg.adminUser;

  useEffect(() => {
    if (!toast) return;
    const t = window.setTimeout(() => setToast(null), 4500);
    return () => window.clearTimeout(t);
  }, [toast]);

  useEffect(() => {
    let unlisten: (() => void) | undefined;
    listen<LogLine>("admin-log", (ev) => {
      const line = typeof ev.payload === "string" ? ev.payload : ev.payload.line;
      setLogs((prev) => [...prev.slice(-600), line]);
    }).then((fn) => { unlisten = fn; }).catch(() => { /* ignore */ });
    return () => { unlisten?.(); };
  }, []);

  useEffect(() => {
    invoke<ConnInfo | null>("ssh_info").then((info) => {
      if (info) {
        setConn(info);
        setForm((f) => ({ ...f, host: info.host, port: String(info.port), username: info.username }));
        setProbedFingerprint(info.fingerprint);
      }
    }).catch(() => { /* ignore */ });
  }, []);

  useEffect(() => {
    if (!panelBase) return;
    setPanelUsers((prev) => ({ ...prev, [panelBase]: prev[panelBase] ?? installCfg.adminUser }));
  }, [panelBase, installCfg.adminUser]);

  useEffect(() => {
    if (installCfg.panelPort.trim()) localStorage.setItem(LS_PANEL_PORT, installCfg.panelPort.trim());
  }, [installCfg.panelPort]);

  // Poll the panel API (rich status) with an SSH fallback when the panel is not signed in.
  useEffect(() => {
    if (!conn || (page !== "server" && page !== "saves" && page !== "mods" && page !== "install")) return;
    let cancelled = false;
    const run = async () => {
      const base = panelBase;
      const auth = panelAuth;
      if (auth) {
        try {
          const status = await panelRequest<StatusDto>(base, auth.token, "/api/status");
          let mods: ModDto[] = [];
          let updates: UpdateInfo | null = null;
          try {
            [mods, updates] = await Promise.all([
              panelRequest<ModDto[]>(base, auth.token, "/api/mods"),
              panelRequest<UpdateInfo>(base, auth.token, "/api/updates"),
            ]);
          } catch { /* ancillary */ }
          if (!cancelled) {
            setPanelData({ status, mods, updates });
            setUpdates(updates);
            setPanelError("");
            setSshError("");
          }
          return;
        } catch (e) {
          const status = (e as { status?: number }).status;
          if (!cancelled) {
            setPanelData(null);
            if (status === 401) {
              removePanelToken(base);
              setPanelError("Panel session expired. Sign in again.");
            } else {
              setPanelError(errText(e));
            }
          }
        }
      }
      try {
        const raw = await invoke<string>("ssh_status");
        if (!cancelled) {
          setSshParsed(parseSshStatus(raw));
          setSshError("");
        }
      } catch (e) {
        if (!cancelled) setSshError(errText(e));
      }
    };
    void run();
    const timer = window.setInterval(() => { void run(); }, 10000);
    return () => { cancelled = true; window.clearInterval(timer); };
  }, [conn, page, panelBase, panelAuth, refreshTick]);

  // Report this Admin app's IP and local Steam/DST presence to the panel.
  useEffect(() => {
    if (!panelBase || !panelAuth) return;
    let cancelled = false;
    const send = async () => {
      try {
        const probe = await invoke<{ localIp: string | null; steamPlaying: string | null; dstRunning: boolean }>("probe_presence")
          .catch(() => ({ localIp: null, steamPlaying: null, dstRunning: false }));
        if (cancelled) return;
        await panelRequest(panelBase, panelAuth.token, "/api/presence", "POST", {
          localIp: probe.localIp, steamPlaying: probe.steamPlaying, dstRunning: probe.dstRunning,
        });
      } catch { /* presence is best effort */ }
    };
    void send();
    const timer = window.setInterval(() => { void send(); }, 15000);
    return () => { cancelled = true; window.clearInterval(timer); };
  }, [panelBase, panelAuth]);

  // Load backups when the Saves page is open and the panel is authenticated.
  useEffect(() => {
    if (page !== "saves" || !panelAuth || !panelBase) return;
    let cancelled = false;
    panelRequest<BackupDto[]>(panelBase, panelAuth.token, "/api/backups")
      .then((list) => { if (!cancelled) { setBackups(list); setBackupsLoaded(true); } })
      .catch((e) => {
        if (cancelled) return;
        const status = (e as { status?: number }).status;
        if (status === 401) removePanelToken(panelBase);
        setPanelError(errText(e));
      });
    return () => { cancelled = true; };
  }, [page, panelBase, panelAuth]);

  function setPanelAuth(base: string, auth: PanelAuth | null) {
    setPanelTokens((prev) => {
      const next = { ...prev };
      if (auth) next[base] = auth; else delete next[base];
      saveJson(LS_PANEL_TOKENS, next);
      return next;
    });
  }
  function removePanelToken(base: string) {
    setPanelAuth(base, null);
    setPanelData(null);
    setUpdates(null);
  }

  async function panelSignIn(username = panelUsername, password = panelPass): Promise<void> {
    if (!panelBase) throw new Error("No VPS host set yet.");
    if (!username.trim() || !password) throw new Error("Enter the panel admin username and password.");
    const res = await panelRequest<{ token: string; user: { username: string } }>(panelBase, null, "/api/auth/login", "POST", {
      username: username.trim(), password,
    });
    const next = { ...panelTokens, [panelBase]: { token: res.token, username: res.user.username } };
    setPanelTokens(next);
    saveJson(LS_PANEL_TOKENS, next);
    setPanelUsers((prev) => ({ ...prev, [panelBase]: res.user.username }));
    setPanelPass("");
    setPanelError("");
    setRefreshTick((v) => v + 1);
    setToast({ kind: "ok", text: `Signed in to panel as ${res.user.username}.` });
  }

  async function signInPanelForm() {
    setBusy("panel-signin");
    try { await panelSignIn(); }
    catch (e) { setToast({ kind: "error", text: errText(e) }); }
    finally { setBusy(""); }
  }

  function upsertProfile(info: ConnInfo, fingerprint: string) {
    const next: Profile = {
      id: `${info.host}:${info.port}:${info.username}`,
      name: form.name.trim() || form.host.trim() || info.host,
      host: info.host,
      port: String(info.port),
      username: info.username,
      authType: form.authType,
      keyPath: form.keyPath.trim(),
      fingerprint,
      panelPort: installCfg.panelPort.trim() || "8080",
    };
    setProfiles((prev) => {
      const filtered = prev.filter((p) => p.id !== next.id);
      const updated = [next, ...filtered].slice(0, 12);
      saveJson(LS_PROFILES, updated);
      return updated;
    });
  }

  async function refreshInstallState(): Promise<InstallState> {
    try {
      const st = await invoke<InstallState>("ssh_install_state");
      setInstallState(st);
      if (st.panelPort || st.cluster || st.mode || st.adminUser) {
        setInstallCfg((c) => ({
          ...c,
          ...(st.panelPort ? { panelPort: st.panelPort } : {}),
          ...(st.cluster ? { cluster: st.cluster } : {}),
          ...(st.mode === "online" || st.mode === "offline" ? { mode: st.mode } : {}),
          ...(st.adminUser ? { adminUser: st.adminUser } : {}),
        }));
      }
      return st;
    } catch {
      const fallback: InstallState = {
        installed: false,
        panelInstalled: false,
        dstInstalled: false,
        panelVersion: "",
        panelPort: installCfg.panelPort || "8080",
        mode: installCfg.mode,
        cluster: installCfg.cluster || "Cluster_1",
        adminUser: installCfg.adminUser || "admin",
        adminPassword: "",
        tokenPresent: false,
        joinPassword: "",
        serverName: installCfg.cluster || "Cluster_1",
      };
      setInstallState(fallback);
      return fallback;
    }
  }

  async function doConnect(host: string, portNum: number, fingerprint: string) {
    setConnecting(true);
    try {
      const info = await invoke<ConnInfo>("ssh_connect", {
        params: {
          host,
          port: portNum,
          username: form.username.trim(),
          authType: form.authType,
          secret: form.secret,
          keyPath: form.keyPath.trim(),
          expectedFingerprint: fingerprint,
        },
      });
      setConn(info);
      setProbedFingerprint(info.fingerprint);
      setPreflightDone(false);
      setInstallState(null);
      setSshParsed(null);
      setPanelData(null);
      setSshError("");
      setPanelError("");
      upsertProfile(info, info.fingerprint);
      await refreshInstallState();
      setToast({
        kind: info.isRoot || info.sudoOk ? "ok" : "warn",
        text: info.isRoot
          ? `Connected to ${info.host} as root.`
          : info.sudoOk
            ? `Connected to ${info.host} as ${info.username} (passwordless sudo available).`
            : `Connected to ${info.host} as ${info.username}, but passwordless sudo is unavailable.`,
      });
      setPage("install");
      setForm((f) => ({ ...f, secret: "" }));
    } finally {
      setConnecting(false);
    }
  }

  async function handleConnect() {
    if (connecting || busy) return;
    const host = form.host.trim();
    const portNum = Number(form.port);
    if (!host) { setToast({ kind: "error", text: "Enter the VPS host or IP first." }); return; }
    if (!Number.isInteger(portNum) || portNum < 1 || portNum > 65535) { setToast({ kind: "error", text: "Invalid SSH port." }); return; }
    if (!form.username.trim()) { setToast({ kind: "error", text: "Enter the SSH username." }); return; }
    if (form.authType === "password" && !form.secret) { setToast({ kind: "error", text: "Enter the SSH password." }); return; }
    if (form.authType === "key" && !form.keyPath.trim()) { setToast({ kind: "error", text: "Enter the private key file path." }); return; }

    setConnecting(true);
    try {
      const probe = await invoke<HostKeyInfo>("ssh_probe", { host, port: portNum });
      setProbedFingerprint(probe.fingerprint);
      const key = trustKey(host, form.port);
      const known = trusted[key];
      if (!known) {
        setConnecting(false);
        setModal({
          title: `Trust ${host}?`,
          body: (
            <>
              <p>First connection to <b>{host}:{portNum}</b>. Verify this SHA-256 host key fingerprint before trusting the VPS:</p>
              <div className="codebox" style={{ padding: "10px 12px", wordBreak: "break-all" }}>{probe.fingerprint}</div>
              <p style={{ marginTop: 12 }}>The fingerprint is pinned for this host and checked on every future connection.</p>
            </>
          ),
          confirmLabel: "Trust & connect",
          onConfirm: async () => {
            setTrusted((prev) => { const next = { ...prev, [key]: probe.fingerprint }; saveJson(LS_TRUSTED, next); return next; });
            await doConnect(host, portNum, probe.fingerprint);
          },
        });
        return;
      }
      if (known !== probe.fingerprint) {
        setConnecting(false);
        setModal({
          title: "Host key changed",
          body: (
            <>
              <p><b>{host}:{portNum}</b> presented a different SSH host key than the one you previously trusted. This can happen after a VPS reinstall, but it can also indicate interception.</p>
              <div className="section-title">Previously trusted</div>
              <div className="codebox" style={{ padding: "8px 10px", wordBreak: "break-all" }}>{known}</div>
              <div className="section-title mt12">New fingerprint</div>
              <div className="codebox" style={{ padding: "8px 10px", wordBreak: "break-all" }}>{probe.fingerprint}</div>
            </>
          ),
          confirmLabel: "Replace key & connect",
          danger: true,
          onConfirm: async () => {
            setTrusted((prev) => { const next = { ...prev, [key]: probe.fingerprint }; saveJson(LS_TRUSTED, next); return next; });
            await doConnect(host, portNum, probe.fingerprint);
          },
        });
        return;
      }
      await doConnect(host, portNum, known);
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setConnecting(false);
    }
  }

  async function handleTestConnection() {
    const host = form.host.trim();
    const portNum = Number(form.port);
    if (!host) { setToast({ kind: "error", text: "Enter the VPS host or IP first." }); return; }
    if (!Number.isInteger(portNum) || portNum < 1 || portNum > 65535) { setToast({ kind: "error", text: "Invalid SSH port." }); return; }
    setConnecting(true);
    try {
      const probe = await invoke<HostKeyInfo>("ssh_probe", { host, port: portNum });
      setProbedFingerprint(probe.fingerprint);
      const known = trusted[trustKey(host, form.port)];
      setToast({
        kind: "ok",
        text: known === probe.fingerprint ? `SSH reachable / host key matches trusted fingerprint.` : `SSH reachable / host key SHA256:${probe.fingerprint.replace(/^SHA256:/, "")}.`,
      });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setConnecting(false);
    }
  }

  async function disconnect() {
    try { await invoke("ssh_disconnect"); } catch { /* ignore */ }
    setConn(null);
    setPanelData(null);
    setUpdates(null);
    setInstallState(null);
    setSshParsed(null);
    setPreflightDone(false);
    setToast({ kind: "info", text: "Disconnected from VPS." });
  }

  async function runPreflight() {
    if (!conn || busy) return;
    setBusy("preflight");
    setPage("install");
    try {
      const out = await invoke<string>("ssh_preflight");
      setLogs((prev) => [...prev.slice(-500), "== Preflight ==", ...out.split(/\r?\n/).filter(Boolean)]);
      setPreflightDone(true);
      setToast({ kind: "ok", text: "Preflight checks completed. See live log." });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setBusy("");
    }
  }

  useEffect(() => {
    if (installState?.serverName) setServerNameDraft(installState.serverName);
  }, [installState?.serverName]);

  async function saveClusterName() {
    if (!conn || busy) return;
    const name = serverNameDraft.trim();
    if (!name) { setToast({ kind: "error", text: "Enter a server list name first." }); return; }
    setBusy("name");
    setLogs((prev) => [...prev.slice(-500), "== Renaming server list entry =="]);
    try {
      const out = await invoke<string>("ssh_set_cluster_name", { name });
      setLogs((prev) => [...prev.slice(-500), ...out.split(/\r?\n/).filter(Boolean)]);
      setToast({ kind: "ok", text: "Server list name saved. Running shards were restarted." });
      await refreshInstallState();
      setRefreshTick((v) => v + 1);
    } catch (e) {
      const msg = errText(e);
      setLogs((prev) => [...prev.slice(-500), `Rename failed: ${msg}`]);
      setToast({ kind: "error", text: msg });
    } finally {
      setBusy("");
    }
  }

  async function saveClusterToken() {
    if (!conn || busy) return;
    const token = installCfg.token.trim();
    if (!token) { setToast({ kind: "error", text: "Paste a Klei cluster token first." }); return; }
    setBusy("token");
    setLogs((prev) => [...prev.slice(-500), "== Saving Klei cluster token =="]);
    try {
      const out = await invoke<string>("ssh_set_cluster_token", { token });
      setLogs((prev) => [...prev.slice(-500), ...out.split(/\r?\n/).filter(Boolean)]);
      setInstallCfg((c) => ({ ...c, token: "" }));
      setToast({ kind: "ok", text: "Klei token saved. Running shards were restarted." });
      await refreshInstallState();
      setRefreshTick((v) => v + 1);
    } catch (e) {
      const msg = errText(e);
      setLogs((prev) => [...prev.slice(-500), `Token save failed: ${msg}`]);
      setToast({ kind: "error", text: msg });
    } finally {
      setBusy("");
    }
  }

  async function runInstall(kind: "install" | "updatePanel" | "updateServer") {
    if (!conn) return;
    const execute = async () => {
      setPage("install");
      setLogs([]);
      setBusy(kind);
      try {
        const usingExisting = kind !== "install";
        const params = {
          adminUser: (usingExisting ? installState?.adminUser || installCfg.adminUser : installCfg.adminUser).trim(),
          adminPassword: usingExisting ? installState?.adminPassword || installCfg.adminPassword : installCfg.adminPassword,
          panelPort: (installState?.panelPort || installCfg.panelPort).trim() || "8080",
          wgPort: installCfg.wgPort.trim(),
          wgAddress: installCfg.wgAddress.trim(),
          cluster: (installState?.cluster || installCfg.cluster).trim() || "Cluster_1",
          mode: installState?.mode === "online" || installState?.mode === "offline" ? installState.mode : installCfg.mode,
          caves: installCfg.caves,
          startServer: installCfg.startServer,
          token: installCfg.token.trim(),
          update: kind !== "install",
          updateServer: kind === "updateServer",
        };
        const res = await invoke<InstallResult>("ssh_install", { params });
        if (!res.success) {
          setToast({ kind: "error", text: `Installer failed with exit code ${res.exitCode}. Check the live log.` });
          return;
        }
        localStorage.setItem(LS_PANEL_PORT, params.panelPort);
        setToast({ kind: "ok", text: kind === "install" ? "Installation completed. Panel is starting." : kind === "updatePanel" ? "Panel updated." : "DST server update finished." });
        if (kind === "install") {
          // Auto sign in to the panel so the dashboard can load immediately after a fresh install.
          const base = `http://${conn.host}:${params.panelPort}`;
          for (let attempt = 0; attempt < 6; attempt++) {
            try {
              const login = await panelRequest<{ token: string; user: { username: string } }>(base, null, "/api/auth/login", "POST", {
                username: installCfg.adminUser.trim(), password: installCfg.adminPassword,
              });
              const next = { ...panelTokens, [base]: { token: login.token, username: login.user.username } };
              setPanelTokens(next);
              saveJson(LS_PANEL_TOKENS, next);
              setPanelUsers((prev) => ({ ...prev, [base]: login.user.username }));
              break;
            } catch {
              await new Promise((r) => window.setTimeout(r, 2000));
            }
          }
        }
        await refreshInstallState();
        setRefreshTick((v) => v + 1);
      } catch (e) {
        setToast({ kind: "error", text: errText(e) });
      } finally {
        setBusy("");
      }
    };

    if (kind === "install") {
      setModal({
        title: `Install & prepare ${conn.host}?`,
        body: (
          <>
            <p>DST Hosting will be installed with the configuration shown on this page.</p>
            <KV k="Mode" v={installCfg.mode === "online" ? "Online (Klei/Steam features)" : "Offline / LAN"} />
            <KV k="Caves shard" v={installCfg.caves ? "Enabled" : "Disabled"} />
            <KV k="Panel" v={<span className="mono">{`http://${conn.host}:${installCfg.panelPort}`}</span>} />
            <p style={{ marginTop: 12 }}>First install downloads the DST dedicated server (~3 GB) via SteamCMD and can take several minutes.</p>
          </>
        ),
        confirmLabel: "Install & Prepare",
        onConfirm: execute,
      });
      return;
    }
    if (kind === "updateServer") {
      setModal({
        title: "Update DST dedicated server?",
        body: <p>SteamCMD will update app 343050. Running Master/Caves shards are stopped and restarted during the update.</p>,
        confirmLabel: "Update DST Server",
        danger: true,
        onConfirm: execute,
      });
      return;
    }
    await execute();
  }

  async function checkUpdates() {
    if (busy) return;
    if (!panelBase || !panelAuth) {
      setToast({ kind: "error", text: "Sign in to the web panel first, then check for DST updates." });
      return;
    }
    setBusy("checkUpdates");
    try {
      const info = await panelRequest<UpdateInfo>(panelBase, panelAuth.token, "/api/updates?force=1");
      setUpdates(info);
      if (!info.steamCmdAvailable) {
        setToast({ kind: "error", text: info.notes || "SteamCMD is not installed on the VPS." });
      } else if (info.updateAvailable) {
        setToast({ kind: "warn", text: `DST update available: build ${info.installedBuildId || "unknown"} → ${info.latestBuildId || "unknown"}.` });
      } else {
        setToast({ kind: "ok", text: info.notes || "DST dedicated server is up to date." });
      }
      setRefreshTick((v) => v + 1);
    } catch (e) {
      const status = (e as { status?: number }).status;
      if (status === 401) removePanelToken(panelBase);
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setBusy("");
    }
  }

  async function serverAction(action: "start" | "stop" | "restart") {
    if (!conn || busy) return;
    setBusy(action);
    try {
      if (panelAuth) {
        const res = await panelRequest<CommandResult>(panelBase, panelAuth.token, `/api/server/${action}`, "POST");
        if (!res.success) throw new Error(res.error || res.output || "Server command failed.");
      } else {
        await invoke<string>("ssh_server_action", { action });
      }
      setToast({ kind: "ok", text: `Server ${action} requested.` });
      setRefreshTick((v) => v + 1);
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setBusy("");
    }
  }

  async function downloadSaves() {
    if (!conn || busy) return;
    const cluster = installCfg.cluster.trim() || "Cluster_1";
    setBusy("saves");
    try {
      const path = await invoke<string>("ssh_download_saves", { cluster });
      setLastDownload(path);
      setToast({ kind: "ok", text: `Saves downloaded to ${path}` });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setBusy("");
    }
  }

  async function copyText(text: string) {
    try {
      await invoke("copy_text", { text });
      setToast({ kind: "ok", text: "Copied to clipboard." });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    }
  }

  async function openPanel() {
    if (!panelBase) return;
    try { await invoke("open_url", { url: panelBase }); }
    catch (e) { setToast({ kind: "error", text: errText(e) }); }
  }

  async function loadBackups() {
    if (!panelAuth || !panelBase) { setToast({ kind: "warn", text: "Sign in to the panel first to list backups." }); return; }
    try {
      const list = await panelRequest<BackupDto[]>(panelBase, panelAuth.token, "/api/backups");
      setBackups(list);
      setBackupsLoaded(true);
    } catch (e) { setToast({ kind: "error", text: errText(e) }); }
  }

  async function downloadBackup(b: BackupDto) {
    if (!panelAuth || !panelBase || busy) return;
    setBusy(`backup-${b.name}`);
    try {
      const res = await fetch(`${panelBase}/api/backups/${encodeURIComponent(b.name)}/download`, {
        headers: { Authorization: `Bearer ${panelAuth.token}` },
      });
      if (!res.ok) throw new Error(`Download failed (HTTP ${res.status})`);
      const bytes = new Uint8Array(await res.arrayBuffer());
      const path = await invoke<string>("save_to_downloads", { filename: b.name, bytesBase64: bytesToBase64(bytes) });
      setToast({ kind: "ok", text: `Backup saved to ${path}` });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setBusy("");
    }
  }

  function runUninstall() {
    if (!conn) return;
    setModal({
      title: purge ? "Uninstall and purge everything?" : "Uninstall DST Hosting?",
      body: purge
        ? <p>This stops and removes the panel and game services, then deletes all saves, panel data, DST server files, WireGuard configuration and the <span className="mono">dst</span> user. This cannot be undone.</p>
        : <p>This stops and removes the panel and game services plus scripts. Cluster saves, panel data and server files stay on the VPS and can be reinstalled later.</p>,
      confirmLabel: purge ? "Uninstall & purge" : "Uninstall",
      danger: true,
      onConfirm: async () => {
        setLogs([]);
        setBusy("uninstall");
        try {
          const res = await invoke<InstallResult>("ssh_uninstall", { purge });
          if (!res.success) {
            setToast({ kind: "error", text: `Uninstall failed with exit code ${res.exitCode}. Check the log.` });
            return;
          }
          setToast({ kind: "ok", text: purge ? "DST Hosting removed and data purged." : "DST Hosting uninstalled; saves and data were kept." });
          await refreshInstallState();
          if (purge) {
            try { await invoke("ssh_disconnect"); } catch { /* ignore */ }
            setConn(null);
            setPanelData(null);
            setPage("connect");
          }
          setRefreshTick((v) => v + 1);
        } catch (e) {
          setToast({ kind: "error", text: errText(e) });
        } finally {
          setBusy("");
        }
      },
    });
  }

  async function cancelModal() {
    if (modalBusy) return;
    setModal(null);
  }
  async function confirmModal() {
    if (!modal || modalBusy) return;
    setModalBusy(true);
    try {
      await modal.onConfirm();
      setModal(null);
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setModalBusy(false);
    }
  }

  function applyProfile(p: Profile) {
    setForm((f) => ({
      ...f,
      host: p.host, port: p.port, username: p.username, authType: p.authType, keyPath: p.keyPath, name: p.name, secret: "",
    }));
    if (p.fingerprint) setProbedFingerprint(p.fingerprint);
    setInstallCfg((c) => ({ ...c, panelPort: p.panelPort || c.panelPort }));
  }

  function deleteProfile(id: string) {
    setProfiles((prev) => {
      const next = prev.filter((p) => p.id !== id);
      saveJson(LS_PROFILES, next);
      return next;
    });
  }

  const trustedFingerprint = form.host.trim() ? trusted[trustKey(form.host, form.port)] : undefined;
  const activeFingerprint = probedFingerprint || trustedFingerprint || "";
  const fingerprintStatus = trustedFingerprint && activeFingerprint === trustedFingerprint ? "Trusted" : activeFingerprint ? "Unverified" : "Not probed";
  const meta = pageMeta[page];

  // Derived dashboard values: prefer panel API, fallback to SSH status + install defaults.
  const status = panelData?.status;
  const masterActive = status ? status.master.active : sshParsed?.master === "active";
  const cavesActive = status ? status.caves.active : sshParsed?.caves === "active";
  const cavesEnabled = status ? status.cavesEnabled : sshParsed ? sshParsed.cavesEnabled.includes("enabled") || sshParsed.caves === "active" : installCfg.caves;
  const modeDisplay = status?.mode ?? installCfg.mode;
  const clusterDisplay = status?.clusterName ?? installCfg.cluster;
  const modsList = panelData?.mods ?? [];
  const modsEnabled = modsList.filter((m) => m.enabled).length;
  const modsTotal = status ? modsList.length : (sshParsed?.modsCount ?? 0);
  const metrics = status?.metrics;
  const memTotal = metrics?.memoryTotalMb ?? sshParsed?.memTotalMb ?? 0;
  const memUsed = metrics?.memoryUsedMb ?? (sshParsed ? Math.max(0, sshParsed.memTotalMb - sshParsed.memAvailMb) : 0);
  const diskTotal = metrics?.diskTotalGb ?? sshParsed?.diskTotalGb ?? 0;
  const diskUsed = metrics?.diskUsedGb ?? sshParsed?.diskUsedGb ?? 0;
  const cpuPct = metrics?.cpuPercent ?? 0;
  const loadText = metrics ? metrics.load1.toFixed(2) : (sshParsed?.load.split(/\s+/)[0] ?? "—");
  const ports: PortStatus[] = status?.ports ?? panelPorts.map((port) => ({
    protocol: port === 51820 ? "udp" : port === 8080 ? "tcp" : "udp",
    port,
    listening: sshParsed?.listeners[port] ?? false,
  }));
  const dstVersion = status?.dstVersion ?? sshParsed?.dstVersion ?? "";
  const panelVersion = status?.panelVersion ?? sshParsed?.panelVersion ?? "1.0.0";
  const dashError = panelError || sshError;

  return (
    <div className="app-shell">
      <aside className="sidebar">
        <div className="side-logo">
          <BrandMark size={26} />
          <div>
            <div className="logo-name">DST Hosting</div>
            <div className="logo-sub">Admin console / VPS tools</div>
          </div>
        </div>
        <div className="nav-label">Menu</div>
        {navItems.map((item) => (
          <button key={item.page} type="button" className={`nav-item ${page === item.page ? "active" : ""}`} onClick={() => setPage(item.page)}>
            <Icon name={item.icon} />
            <span>{item.label}</span>
          </button>
        ))}
        <div className="side-bottom">
          <div className="side-card">
            <div className="label">VPS</div>
            <div className="value">
              <span className="mono">{conn?.host ?? (form.host.trim() || "Not connected")}</span>
              {conn ? <Badge tone="ok">Online</Badge> : <Badge>Offline</Badge>}
            </div>
            {conn && <div className="tiny faint mt6">{conn.username} / SSH {conn.port}{conn.isRoot ? " / root" : conn.sudoOk ? " / sudo" : " / no sudo"}</div>}
          </div>
          <div className="side-user">
            <div className="avatar sm">A</div>
            <div>
              <div className="name">{panelAuth?.username ?? "admin"}</div>
              <div className="role">{conn ? (conn.isRoot ? "VPS owner / root" : "VPS owner") : "Not connected"}</div>
            </div>
          </div>
        </div>
      </aside>

      <main className="main">
        <div className="page-head">
          <div>
            <div className="crumb">{meta.crumb}</div>
            <h1>{meta.title}</h1>
          </div>
          <div className="head-right">
            {busy && <span className="pill-line"><span className="spinner" /> {busy}</span>}
            {conn ? <Badge tone="ok">Connected</Badge> : <Badge tone="info">SSH-2</Badge>}
            {conn && page !== "connect" && (
              <button type="button" className="btn ghost sm" onClick={() => { void disconnect(); }}>
                <Icon name="logout" /> Disconnect
              </button>
            )}
          </div>
        </div>

        <div className="content">
          {page === "connect" && (
            <ConnectPage
              form={form}
              setForm={setForm}
              profiles={profiles}
              busy={connecting || !!busy}
              onConnect={() => { void handleConnect(); }}
              onTest={() => { void handleTestConnection(); }}
              onUseProfile={applyProfile}
              onDeleteProfile={deleteProfile}
              fingerprint={activeFingerprint}
              fingerprintStatus={fingerprintStatus}
              trustedFingerprint={trustedFingerprint}
              conn={conn}
              onContinue={() => setPage("install")}
            />
          )}

          {page === "install" && (
            <InstallPage
              conn={conn}
              preflightDone={preflightDone}
              installState={installState}
              onRefreshState={() => { void refreshInstallState(); }}
              onSaveToken={() => { void saveClusterToken(); }}
              serverNameDraft={serverNameDraft}
              onServerNameChange={setServerNameDraft}
              onSaveName={() => { void saveClusterName(); }}
              installCfg={installCfg}
              patchInstall={(patch) => setInstallCfg((c) => ({ ...c, ...patch }))}
              busy={busy}
              logs={logs}
              panelBase={panelBase}
              onGoConnect={() => setPage("connect")}
              updates={updates}
              canCheckUpdates={Boolean(panelAuth)}
              onCheckUpdates={() => { void checkUpdates(); }}
              onPreflight={() => { void runPreflight(); }}
              onInstall={() => { void runInstall("install"); }}
              onUpdatePanel={() => { void runInstall("updatePanel"); }}
              onUpdateServer={() => { void runInstall("updateServer"); }}
              onOpenPanel={() => { void openPanel(); }}
              onOpenServer={() => setPage("server")}
              onClearLog={() => setLogs([])}
              onRegenerate={() => setInstallCfg((c) => ({ ...c, adminPassword: genPassword() }))}
            />
          )}

          {page === "server" && (
            <ServerPage
              conn={conn}
              panelBase={panelBase}
              panelAuth={panelAuth}
              panelUsername={panelUsername}
              panelPass={panelPass}
              setPanelPass={setPanelPass}
              onSignIn={() => { void signInPanelForm(); }}
              busy={busy}
              masterActive={masterActive}
              cavesActive={cavesActive}
              cavesEnabled={cavesEnabled}
              mode={modeDisplay}
              cluster={clusterDisplay}
              modsEnabled={modsEnabled}
              modsTotal={modsTotal}
              ports={ports}
              metrics={metrics}
              memTotal={memTotal}
              memUsed={memUsed}
              diskTotal={diskTotal}
              diskUsed={diskUsed}
              cpuPct={cpuPct}
              loadText={loadText}
              panelVersion={panelVersion}
              dstVersion={dstVersion}
              updates={updates}
              onCheckUpdates={() => { void checkUpdates(); }}
              masterPid={status?.master.mainPid ?? null}
              cavesPid={status?.caves.mainPid ?? null}
              lastLog={status?.lastLogLine ?? sshParsed?.wireguard?.split("\n")[0] ?? ""}
              error={dashError}
              sshRaw={sshParsed?.raw ?? ""}
              onAction={(a) => { void serverAction(a); }}
              onRefresh={() => setRefreshTick((v) => v + 1)}
              onOpenPanel={() => { void openPanel(); }}
              onUpdatePanel={() => { setPage("install"); void runInstall("updatePanel"); }}
              onUpdateServer={() => { setPage("install"); void runInstall("updateServer"); }}
              onGoConnect={() => setPage("connect")}
            />
          )}

          {page === "mods" && (
            <ModsPage
              panelBase={panelBase}
              panelAuth={panelAuth}
              panelUsername={panelUsername}
              panelPass={panelPass}
              setPanelPass={setPanelPass}
              onSignIn={() => { void signInPanelForm(); }}
              busy={busy}
              serverMods={panelData?.mods ?? []}
              onGoServer={() => setPage("server")}
              onUploaded={() => setRefreshTick((v) => v + 1)}
              setToast={setToast}
            />
          )}

          {page === "saves" && (
            <SavesPage
              conn={conn}
              panelBase={panelBase}
              panelAuth={panelAuth}
              panelUsername={panelUsername}
              panelPass={panelPass}
              setPanelPass={setPanelPass}
              onSignIn={() => { void signInPanelForm(); }}
              busy={busy}
              installCfg={installCfg}
              patchInstall={(patch) => setInstallCfg((c) => ({ ...c, ...patch }))}
              logs={logs}
              onClearLog={() => setLogs([])}
              lastDownload={lastDownload}
              onDownloadSaves={() => { void downloadSaves(); }}
              onCopyPath={() => { if (lastDownload) void copyText(lastDownload); }}
              backups={backups}
              backupsLoaded={backupsLoaded}
              onLoadBackups={() => { void loadBackups(); }}
              onDownloadBackup={(b) => { void downloadBackup(b); }}
              purge={purge}
              setPurge={setPurge}
              onUninstall={runUninstall}
              onOpenPanel={() => { void openPanel(); }}
              onGoServer={() => setPage("server")}
              onGoConnect={() => setPage("connect")}
            />
          )}
        </div>
      </main>

      {toast && (
        <div className={`toast ${toast.kind === "error" ? "error" : toast.kind === "ok" ? "ok" : toast.kind === "warn" ? "warn" : ""}`}>
          {toast.text}
        </div>
      )}

      {modal && (
        <div className="modal-backdrop">
          <div className="modal-card" role="dialog" aria-modal="true" aria-labelledby="modal-title">
            <h2 id="modal-title">{modal.title}</h2>
            <div>{modal.body}</div>
            <div className="row mt18" style={{ justifyContent: "flex-end" }}>
              <button type="button" className="btn ghost" disabled={modalBusy} onClick={() => { void cancelModal(); }} autoFocus>
                {modal.cancelLabel ?? "Cancel"}
              </button>
              <button type="button" className={`btn ${modal.danger ? "danger" : "primary"}`} disabled={modalBusy} onClick={() => { void confirmModal(); }}>
                {modalBusy ? <span className="spinner" /> : null}
                {modal.confirmLabel}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

function ModsPage(props: {
  panelBase: string;
  panelAuth?: PanelAuth;
  panelUsername: string;
  panelPass: string;
  setPanelPass: (v: string) => void;
  onSignIn: () => void;
  busy: string;
  serverMods: ModDto[];
  onGoServer: () => void;
  onUploaded: () => void;
  setToast: (t: { kind: "ok" | "error" | "warn" | "info"; text: string } | null) => void;
}) {
  const { panelBase, panelAuth, panelUsername, panelPass, setPanelPass, onSignIn, busy, serverMods, onGoServer, onUploaded, setToast } = props;
  const [folder, setFolder] = useState("");
  const [detectedFolders, setDetectedFolders] = useState<string[]>([]);
  const [mods, setMods] = useState<LocalMod[]>([]);
  const [scanning, setScanning] = useState(false);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [uploading, setUploading] = useState(false);
  const [activity, setActivity] = useState<TransferActivity | null>(null);
  const [manualPath, setManualPath] = useState("");
  const [manualPreview, setManualPreview] = useState<ManualModPreview | null>(null);
  const [manualPicking, setManualPicking] = useState(false);
  const [manualUploading, setManualUploading] = useState(false);

  async function scan(path: string) {
    if (!path.trim()) return;
    setScanning(true);
    try {
      const list = await invoke<LocalMod[]>("scan_local_mods", { folder: path.trim() });
      setMods(list);
      setSelected((prev) => new Set([...prev].filter((p) => list.some((m) => m.path === p))));
      setToast({ kind: "ok", text: `Detected ${list.length} local mod(s).` });
    } catch (e) {
      setMods([]);
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setScanning(false);
    }
  }

  async function autoDetect() {
    setScanning(true);
    try {
      const folders = await invoke<string[]>("detect_mods_folders");
      setDetectedFolders(folders);
      setFolder(folders[0] ?? "");
      const list = await invoke<LocalMod[]>("scan_detected_mods");
      setMods(list);
      setToast({ kind: "ok", text: `Detected ${list.length} local mod(s).` });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setScanning(false);
    }
  }

  useEffect(() => { void autoDetect(); }, []);

  function toggle(path: string) {
    setSelected((prev) => {
      const next = new Set(prev);
      if (next.has(path)) next.delete(path); else next.add(path);
      return next;
    });
  }

  function serverModFor(mod: LocalMod) {
    return serverMods.find((s) => s.name.toLowerCase() === mod.name.toLowerCase() || s.name.toLowerCase() === mod.folderName.toLowerCase());
  }
  function onServer(mod: LocalMod) {
    return Boolean(serverModFor(mod));
  }
  function modNeedsUpdate(mod: LocalMod) {
    const s = serverModFor(mod);
    if (!s) return false;
    const localVersion = (mod.version || "").trim().toLowerCase();
    const serverVersion = (s.version || "").trim().toLowerCase();
    // If either side does not expose a version in modinfo, do not invent an
    // "update available" warning for a mod that is already uploaded.
    if (!localVersion || !serverVersion) return false;
    return localVersion !== serverVersion;
  }
  function modUpToDate(mod: LocalMod) {
    return onServer(mod) && !modNeedsUpdate(mod);
  }

  const picked = mods.filter((m) => selected.has(m.path) && !modUpToDate(m));
  const onServerCount = mods.filter(onServer).length;
  const uploadableMods = mods.filter((m) => !modUpToDate(m));
  const updateCount = mods.filter(modNeedsUpdate).length;

  async function uploadSelected() {
    if (!panelAuth) {
      setToast({ kind: "warn", text: "Sign in to the server panel first (see the sign-in card below)." });
      return;
    }
    if (picked.length === 0) {
      setToast({ kind: "warn", text: "Select at least one local mod to upload." });
      return;
    }
    setUploading(true);
    const totalRaw = picked.reduce((sum, m) => sum + m.sizeBytes, 0);
    const startedAt = Date.now();
    const peerHost = panelBase.replace(/^https?:\/\//, "").split(":")[0];
    setActivity({
      id: "mod-upload-batch",
      direction: "out",
      status: "transferring",
      fileName: `${picked.length} mod${picked.length === 1 ? "" : "s"} / ${picked.map((m) => m.displayName).join(" + ")}`,
      size: Math.max(totalRaw, 1),
      bytes: 0,
      startedAt,
      peer: { name: "dst server", ip: peerHost },
    });
    let bytesDone = 0;
    try {
      const uploadedNames: string[] = [];
      for (const mod of picked) {
        const base64 = await invoke<string>("create_mod_zip_base64", { path: mod.path });
        const zipBytes = base64ToBytes(base64);
        const zipBuffer = zipBytes.buffer.slice(zipBytes.byteOffset, zipBytes.byteOffset + zipBytes.byteLength) as ArrayBuffer;
        const form = new FormData();
        form.append("file", new File([zipBuffer], `${mod.name}.zip`, { type: "application/zip" }));
        form.append("name", mod.name);
        const baseBytes = bytesDone;
        const uploaded = await uploadModWithProgress<ModDto>(
          `${panelBase.replace(/\/$/, "")}/api/mods/upload`,
          panelAuth.token,
          form,
          (loaded) => {
            setActivity((prev) => prev ? { ...prev, bytes: Math.min(prev.size, baseBytes + loaded) } : prev);
          }
        );
        uploadedNames.push(uploaded.name);
        bytesDone += zipBytes.length;
        setActivity((prev) => prev ? { ...prev, bytes: Math.min(prev.size, bytesDone) } : prev);
      }
      setActivity((prev) => prev ? { ...prev, bytes: prev.size, status: "complete" } : prev);
      setSelected(new Set());
      setToast({ kind: "ok", text: `Uploaded/updated ${uploadedNames.length} mod(s). They are now available in Hosting → Mods for each world.` });
      onUploaded();
    } catch (e) {
      setActivity((prev) => prev ? { ...prev, status: "failed", error: errText(e) } : prev);
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setUploading(false);
    }
  }

  async function pickManualMod() {
    setManualPicking(true);
    try {
      const selected = await open({
        multiple: false,
        directory: false,
        title: "Choose DST mod ZIP",
        filters: [{ name: "DST mod ZIP", extensions: ["zip"] }],
      });
      if (!selected || Array.isArray(selected)) return;
      const preview = await invoke<ManualModPreview>("inspect_manual_mod_zip", { path: selected });
      setManualPath(selected);
      setManualPreview(preview);
      setToast({ kind: "info", text: `Found "${preview.displayName}". Review it and confirm to upload.` });
    } catch (e) {
      setManualPath("");
      setManualPreview(null);
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setManualPicking(false);
    }
  }

  async function uploadManualMod() {
    if (!panelAuth) {
      setToast({ kind: "warn", text: "Sign in to the server panel first (see the sign-in card below)." });
      return;
    }
    if (!manualPreview || !manualPath) return;
    setManualUploading(true);
    const startedAt = Date.now();
    const peerHost = panelBase.replace(/^https?:\/\//, "").split(":")[0];
    setActivity({
      id: "manual-mod-upload",
      direction: "out",
      status: "transferring",
      fileName: `${manualPreview.displayName} (${manualPreview.name})`,
      size: Math.max(manualPreview.sizeBytes, 1),
      bytes: 0,
      startedAt,
      peer: { name: "dst server", ip: peerHost },
    });
    try {
      const base64 = await invoke<string>("create_manual_mod_zip_base64", { path: manualPath });
      const zipBytes = base64ToBytes(base64);
      setActivity((prev) => prev ? { ...prev, size: Math.max(zipBytes.length, 1), bytes: 0 } : prev);
      const zipBuffer = zipBytes.buffer.slice(zipBytes.byteOffset, zipBytes.byteOffset + zipBytes.byteLength) as ArrayBuffer;
      const form = new FormData();
      form.append("file", new File([zipBuffer], `${manualPreview.name}.zip`, { type: "application/zip" }));
      form.append("name", manualPreview.name);
      const uploaded = await uploadModWithProgress<ModDto>(
        `${panelBase.replace(/\/$/, "")}/api/mods/upload`,
        panelAuth.token,
        form,
        (loaded) => {
          setActivity((prev) => prev ? { ...prev, bytes: Math.min(prev.size, loaded) } : prev);
        }
      );
      setActivity((prev) => prev ? { ...prev, size: zipBytes.length, bytes: zipBytes.length, status: "complete" } : prev);
      setToast({ kind: "ok", text: `Uploaded ${uploaded.displayName || uploaded.name} to the server mod library.` });
      setManualPreview(null);
      setManualPath("");
      onUploaded();
    } catch (e) {
      setActivity((prev) => prev ? { ...prev, status: "failed", error: errText(e) } : prev);
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setManualUploading(false);
    }
  }

  async function deleteServerMod(name: string) {
    if (!panelAuth) {
      setToast({ kind: "warn", text: "Sign in to the server panel first." });
      return;
    }
    if (!window.confirm(`Remove mod "${name}" from the server library? It will also be removed from the current world selection.`)) return;
    try {
      await panelRequest<CommandResult>(panelBase, panelAuth.token, `/api/mods/${encodeURIComponent(name)}`, "DELETE");
      setToast({ kind: "ok", text: `Removed ${name} from the server.` });
      onUploaded();
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    }
  }

  return (
    <>
      <div className="mod-two-col">
        <div className="stack" style={{ minHeight: 0 }}>
          <div className="card compact hero mod-hero">
            <div className="card-head" style={{ marginBottom: 10 }}>
              <div>
                <h2>Detect local mods</h2>
                <div className="sub">Find mods installed in DST game and Steam Workshop folders. Pick which ones to upload to the server.</div>
              </div>
              <div className="row gap6">
                <button type="button" className="btn ghost sm" disabled={scanning} onClick={() => { void autoDetect(); }}>
                  {scanning ? <span className="spinner" /> : <Icon name="folder" />} Auto-detect
                </button>
                <button type="button" className="btn primary sm" disabled={scanning || !folder.trim()} onClick={() => { void scan(folder); }}>
                  {scanning ? <span className="spinner" /> : null} Scan folder
                </button>
              </div>
            </div>
            <div className="field" style={{ marginBottom: 10 }}>
              <label>Folder to scan manually</label>
              <input className="input mono" aria-label="Folder to scan manually" value={folder} onChange={(e) => setFolder(e.target.value)} placeholder={String.raw`C:\SteamLibrary\steamapps\common\Don't Starve Together\mods`} />
              {detectedFolders.length > 0 && (
                <div className="tiny faint mt6" style={{ overflowWrap: "anywhere" }}>
                  Auto-detect scanned {detectedFolders.length} location{detectedFolders.length === 1 ? "" : "s"}: {detectedFolders.join("  /  ")}
                </div>
              )}
            </div>
            <div className="row gap12">
              <div className="mini-stat grow"><div className="ico">◈</div><div><div className="n">{mods.length}</div><div className="l">Detected mods</div></div></div>
              <div className="mini-stat grow"><div><div className="n">{onServerCount}</div><div className="l">Already on server</div></div></div>
              <div className="mini-stat grow"><div><div className="n">{picked.length}</div><div className="l">Selected to upload</div></div></div>
              <div className="mini-stat grow"><div><div className="n">{updateCount}</div><div className="l">Updates available</div></div></div>
            </div>
          </div>

          <div className="card" style={{ flex: 1, minHeight: 0, display: "flex", flexDirection: "column" }}>
            <div className="card-head" style={{ marginBottom: 10 }}>
              <div>
                <h2>Detected mods</h2>
                <div className="sub">Mods found on this PC. Mods already on the server with the same version are skipped; newer local versions show as updates.</div>
              </div>
              <div className="row gap6">
                <button
                  type="button"
                  className="btn ghost sm"
                  disabled={uploadableMods.length === 0}
                  onClick={() => setSelected((prev) => uploadableMods.every((m) => prev.has(m.path)) ? new Set() : new Set(uploadableMods.map((m) => m.path)))}
                >
                  {uploadableMods.length > 0 && uploadableMods.every((m) => selected.has(m.path)) ? "Clear all" : "Select uploadable"}
                </button>
                <button type="button" className="btn primary sm" disabled={uploading || manualUploading || manualPicking || picked.length === 0} onClick={() => { void uploadSelected(); }}>
                  {uploading ? <span className="spinner" /> : <Icon name="upload" />} Upload / update ({picked.length})
                </button>
              </div>
            </div>
            {mods.length === 0 ? (
              <div className="small muted">{scanning ? "Scanning local mods folder…" : "No mods with modinfo.lua found in this folder."}</div>
            ) : (
              <div className="mod-scroll">
                {mods.map((m) => {
                  const on = selected.has(m.path);
                  const already = onServer(m);
                  const upToDate = modUpToDate(m);
                  const needsUpdate = modNeedsUpdate(m);
                  const server = serverModFor(m);
                  return (
                    <div key={m.path} className={`mod-row ${on ? "selected" : ""}`}>
                      <button
                        type="button"
                        className={`check ${on ? "on" : ""}`}
                        disabled={upToDate}
                        title={upToDate ? "Same version already on server" : undefined}
                        onClick={() => { if (!upToDate) toggle(m.path); }}
                        aria-label={`Select ${m.displayName}`}
                      >
                        {on ? "✓" : ""}
                      </button>
                      <div className="mod-icon">◈</div>
                      <div className="grow">
                        <div className="mod-name">{m.displayName}</div>
                        <div className="mod-meta">
                          {m.version ? `v${m.version} / ` : ""}{m.workshopId ? `Workshop ${m.workshopId} / ` : ""}{m.author ? `${m.author} / ` : ""}{formatBytes(m.sizeBytes)}
                        </div>
                      </div>
                      {upToDate ? (
                        <Badge tone="ok">Up to date</Badge>
                      ) : needsUpdate ? (
                        <Badge tone="gold">Update available{server?.version ? ` (server v${server.version})` : ""}</Badge>
                      ) : already ? (
                        <Badge tone="ok">On server</Badge>
                      ) : (
                        <Badge tone={on ? "info" : undefined}>{on ? "Selected" : "Local only"}</Badge>
                      )}
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        </div>

        <div className="stack">
          <div className="card compact">
            <div className="card-head" style={{ marginBottom: 10 }}>
              <div>
                <h2>Upload mod ZIP manually</h2>
                <div className="sub">Pick a downloaded DST Workshop ZIP. Review the mod name first, then confirm the upload.</div>
              </div>
              <button
                type="button"
                className="btn ghost sm"
                disabled={manualPicking || manualUploading || uploading}
                onClick={() => { void pickManualMod(); }}
              >
                {manualPicking ? <span className="spinner" /> : <Icon name="folder" />} Choose ZIP
              </button>
            </div>
            {manualPreview ? (
              <div>
                <div className="mod-row">
                  <div className="mod-icon">◈</div>
                  <div className="grow">
                    <div className="mod-name">{manualPreview.displayName}</div>
                    <div className="mod-meta">
                      {manualPreview.version ? `v${manualPreview.version} / ` : ""}
                      {manualPreview.workshopId ? `Workshop ${manualPreview.workshopId} / ` : "Manual mod / "}
                      {manualPreview.author ? `${manualPreview.author} / ` : ""}
                      {formatBytes(manualPreview.sizeBytes)}
                    </div>
                    <div className="tiny faint mt6" style={{ overflowWrap: "anywhere" }}>
                      Server name: <span className="mono">{manualPreview.name}</span>
                      {manualPreview.description ? ` / ${manualPreview.description}` : ""}
                    </div>
                  </div>
                </div>
                <div className="row gap6" style={{ marginTop: 10 }}>
                  <button
                    type="button"
                    className="btn primary sm"
                    disabled={manualUploading || manualPicking}
                    onClick={() => { void uploadManualMod(); }}
                  >
                    {manualUploading ? <span className="spinner" /> : <Icon name="upload" />} Confirm &amp; upload
                  </button>
                  <button
                    type="button"
                    className="btn ghost sm"
                    disabled={manualUploading || manualPicking}
                    onClick={() => { setManualPreview(null); setManualPath(""); }}
                  >
                    Cancel
                  </button>
                </div>
              </div>
            ) : (
              <div className="small muted">No ZIP selected. Choose a .zip containing modinfo.lua to preview its name before uploading.</div>
            )}
          </div>
          {activity && <TransferCard activity={activity} />}
          <div className="card" style={{ flex: 1, minHeight: 0, display: "flex", flexDirection: "column" }}>
            <div className="card-head" style={{ marginBottom: 10 }}>
              <div>
                <h2>Server mods</h2>
                <div className="sub">Uploaded mod library. Worlds choose which mods are active in Hosting → Mods; players download only those selected mods.</div>
              </div>
              <Badge tone="ok">{serverMods.length} installed</Badge>
            </div>
            {!panelAuth ? (
              <div className="callout info">
                <Icon name="lock" />
                <div>Sign in to the web panel below to see and upload server mods.</div>
              </div>
            ) : serverMods.length === 0 ? (
              <div className="small muted">No mods uploaded on the server yet.</div>
            ) : (
              <div className="mod-scroll">
                {serverMods.map((m) => (
                  <div key={m.name} className="mod-row">
                    <div className="mod-icon installed">✓</div>
                    <div className="grow">
                      <div className="mod-name">{m.displayName || m.name}</div>
                      <div className="mod-meta">{m.version ? `v${m.version} / ` : ""}Uploaded / {formatBytes(m.sizeBytes)} / {m.enabled ? "selected in current world" : "library only"}</div>
                    </div>
                    <button type="button" className="btn danger sm" disabled={uploading || manualUploading || busy.startsWith("mod-")} onClick={() => { void deleteServerMod(m.name); }}>
                      <Icon name="trash" /> Remove
                    </button>
                  </div>
                ))}
              </div>
            )}
          </div>
        </div>
      </div>

      {!panelAuth && (
        <div className="mt14">
          <PanelSignInCard
            panelBase={panelBase}
            username={panelUsername}
            password={panelPass}
            setPassword={setPanelPass}
            onSignIn={onSignIn}
            busy={busy === "panel-signin"}
          />
        </div>
      )}
    </>
  );
}

function ConnectPage(props: {
  form: FormState;
  setForm: (updater: (f: FormState) => FormState) => void;
  profiles: Profile[];
  busy: boolean;
  onConnect: () => void;
  onTest: () => void;
  onUseProfile: (p: Profile) => void;
  onDeleteProfile: (id: string) => void;
  fingerprint: string;
  fingerprintStatus: string;
  trustedFingerprint: string | undefined;
  conn: ConnInfo | null;
  onContinue: () => void;
}) {
  const { form, setForm, profiles, busy, onConnect, onTest, onUseProfile, onDeleteProfile, fingerprint, fingerprintStatus, trustedFingerprint, conn, onContinue } = props;
  const [secretVisible, setSecretVisible] = useState(false);
  const patch = (p: Partial<FormState>) => setForm((f) => ({ ...f, ...p }));
  return (
    <div className="split">
      <div className="card">
        <div className="card-head">
          <div>
            <h2>Connect to your VPS</h2>
            <div className="sub">SSH into a fresh Ubuntu or Debian server. The installer prepares DST, WireGuard and the panel for you.</div>
          </div>
          <Badge tone="info">SSH-2</Badge>
        </div>
        <div className="form-stack">
          <div className="field-grid">
            <div className="field">
              <label>Host / IP</label>
              <input className="input mono" aria-label="Host or IP" placeholder="203.0.113.10" value={form.host} onChange={(e) => patch({ host: e.target.value })} autoFocus />
            </div>
            <div className="field">
              <label>SSH port</label>
              <input className="input mono" aria-label="SSH port" value={form.port} onChange={(e) => patch({ port: e.target.value })} placeholder="22" />
            </div>
          </div>
          <div className="field-grid">
            <div className="field">
              <label>Username</label>
              <input className="input mono" aria-label="SSH username" value={form.username} onChange={(e) => patch({ username: e.target.value })} placeholder="root" />
            </div>
            <div className="field">
              <label>Authentication</label>
              <select className="input" value={form.authType} onChange={(e) => patch({ authType: e.target.value as "password" | "key" })}>
                <option value="password">Password</option>
                <option value="key">Private key</option>
              </select>
            </div>
          </div>
          {form.authType === "key" && (
            <div className="field">
              <label>Private key file</label>
              <input className="input mono" aria-label="Private key file" placeholder={String.raw`C:\Users\you\.ssh\id_ed25519`} value={form.keyPath} onChange={(e) => patch({ keyPath: e.target.value })} />
            </div>
          )}
          <div className="field">
            <label>{form.authType === "key" ? "Key passphrase (optional)" : "Password"}</label>
            <div className="row" style={{ gap: 6 }}>
              <input
                className="input"
                aria-label={form.authType === "key" ? "Key passphrase" : "SSH password"}
                style={{ flex: 1 }}
                type={secretVisible ? "text" : "password"}
                placeholder={form.authType === "key" ? "Leave empty if the key has no passphrase" : "SSH password"}
                value={form.secret}
                onChange={(e) => patch({ secret: e.target.value })}
                onKeyDown={(e) => { if (e.key === "Enter") onConnect(); }}
              />
              <button type="button" className="btn ghost" style={{ padding: "8px 10px" }} onClick={() => setSecretVisible((v) => !v)} title="Show / hide">
                <Icon name={secretVisible ? "eyeOff" : "eye"} />
              </button>
            </div>
          </div>
          <div className="row wrap">
            <button type="button" className="btn primary" disabled={busy} onClick={onConnect}>
              {busy ? <span className="spinner" /> : <Icon name="plug" />}
              {conn ? "Reconnect" : "Connect"}
            </button>
            <button type="button" className="btn ghost" disabled={busy} onClick={onTest}>
              <Icon name="wifi" /> Test connection
            </button>
            {conn && (
              <button type="button" className="btn good" onClick={onContinue}>
                Continue <Icon name="chevronDown" />
              </button>
            )}
            <span className="hint small faint">Passwordless sudo works too. Host key is pinned after you verify it.</span>
          </div>
        </div>
        <div className="divider" />
        <div className="section-title">Saved VPS profiles</div>
        {profiles.length === 0 ? (
          <div className="small muted">No saved profiles yet. Connect once and the host, user and pinned fingerprint are remembered.</div>
        ) : (
          <div className="stack gap6">
            {profiles.map((p) => (
              <div key={p.id} className={`list-item ${form.host === p.host && form.port === p.port ? "highlight" : ""}`}>
                <div className={`icon ${form.host === p.host && form.port === p.port ? "" : "purple"}`}><Icon name="server" /></div>
                <div style={{ minWidth: 0 }}>
                  <div className="title">{p.name} <span className="mono faint small">({p.host}:{p.port})</span></div>
                  <div className="meta">{p.username} / {p.authType === "key" ? "private key" : "password"} / panel :{p.panelPort || "8080"}</div>
                </div>
                <div className="right">
                  <button type="button" className="btn primary sm" onClick={() => onUseProfile(p)}>Use</button>
                  <button type="button" className="btn ghost sm" onClick={() => onDeleteProfile(p.id)} title="Remove profile"><Icon name="trash" /></button>
                </div>
              </div>
            ))}
          </div>
        )}
      </div>

      <div className="stack">
        <div className="card">
          <h3>What happens next</h3>
          <div className="dot-list mt14">
            <StepRow icon="plug" title="Connect" text="Verify the host key, check OS, disk, sudo and egress." />
            <StepRow icon="settings" title="Configure" text="Panel admin, mode, ports, cluster and optional Klei token." />
            <StepRow icon="download" title="Install" text="Packages, SteamCMD, DST 343050, systemd units, UFW and WireGuard." />
            <StepRow icon="play" title="Launch" text="Panel starts automatically. Open it from the next screen." />
          </div>
        </div>
        <div className="card">
          <h3>VPS requirements</h3>
          <div className="dot-list mt14">
            <StepRow icon="check" ok text="Ubuntu 22.04 / 24.04 or Debian 12 (x64)" />
            <StepRow icon="check" ok text="2 vCPU / 2 GB RAM / 5 GB free disk" />
            <StepRow icon="check" ok text="Outbound internet for install & updates" />
            <StepRow icon="check" ok text="Public IPv4 + SSH access" />
          </div>
          <div className="callout info mt14">
            <Icon name="lock" />
            <div>Offline mode keeps running without Klei/Steam after install. Online mode additionally needs reachable Klei & Steam.</div>
          </div>
        </div>
        <div className="card">
          <div className="row between">
            <div>
              <h3>Host key fingerprint</h3>
              <div className="sub">Shown once on first connection</div>
            </div>
            <Badge tone={fingerprintStatus === "Trusted" ? "ok" : fingerprintStatus === "Unverified" ? "warn" : "info"}>{fingerprintStatus}</Badge>
          </div>
          <div className="codebox mt10 mono-break" style={{ padding: "9px 11px", minHeight: 38 }}>
            {fingerprint || "Enter a host and click Test connection to inspect its key."}
          </div>
          {trustedFingerprint && trustedFingerprint !== fingerprint && (
            <div className="tiny faint mt6">Trusted: <span className="mono mono-break">{trustedFingerprint}</span></div>
          )}
        </div>
      </div>
    </div>
  );
}

function StepRow({ icon, title, text, ok }: { icon: IconName; title?: string; text: string; ok?: boolean }) {
  return (
    <div className={`dot-row ${ok ? "ok" : ""}`}>
      <Icon name={icon} />
      <div>
        {title && <b>{title}<br /></b>}
        <span className={title ? "muted" : ""}>{text}</span>
      </div>
    </div>
  );
}

function InstallPage(props: {
  conn: ConnInfo | null;
  preflightDone: boolean;
  installState: InstallState | null;
  onRefreshState: () => void;
  onSaveToken: () => void;
  serverNameDraft: string;
  onServerNameChange: (value: string) => void;
  onSaveName: () => void;
  installCfg: InstallCfg;
  patchInstall: (patch: Partial<InstallCfg>) => void;
  busy: string;
  logs: string[];
  panelBase: string;
  updates: UpdateInfo | null;
  canCheckUpdates: boolean;
  onCheckUpdates: () => void;
  onGoConnect: () => void;
  onPreflight: () => void;
  onInstall: () => void;
  onUpdatePanel: () => void;
  onUpdateServer: () => void;
  onOpenPanel: () => void;
  onOpenServer: () => void;
  onClearLog: () => void;
  onRegenerate: () => void;
}) {
  const { conn, preflightDone, installState, onRefreshState, onSaveToken, serverNameDraft, onServerNameChange, onSaveName, installCfg, patchInstall, busy, logs, panelBase, updates, canCheckUpdates, onCheckUpdates, onGoConnect, onPreflight, onInstall, onUpdatePanel, onUpdateServer, onOpenPanel, onOpenServer, onClearLog, onRegenerate } = props;
  const [showPass, setShowPass] = useState(false);
  if (!conn) {
    return (
      <div className="card">
        <h2>Connect to a VPS first</h2>
        <div className="sub mt6">Install and update operations run over SSH on your server.</div>
        <div className="mt14"><button type="button" className="btn primary" onClick={onGoConnect}><Icon name="plug" /> Go to Connect</button></div>
      </div>
    );
  }
  const locked = busy !== "";
  if (!installState) {
    return (
      <div className="card">
        <div className="row gap12"><span className="spinner" /><div><h2>Checking the VPS installation…</h2><div className="sub mt6">Looking for the panel and DST dedicated server before showing install options.</div></div></div>
        <div className="mt14"><button type="button" className="btn ghost" onClick={onRefreshState}><Icon name="refresh" /> Check again</button></div>
      </div>
    );
  }
  if (installState.installed) {
    return (
      <>
        <div className="card" style={{ padding: "13px 16px" }}>
          <div className="steps">
            <div className="step done"><span className="num"><Icon name="check" size={13} /></span><span>Connect</span></div>
            <div className="step-line" />
            <div className="step done"><span className="num"><Icon name="check" size={13} /></span><span>Installed</span></div>
            <div className="step-line" />
            <div className={`step ${busy === "updatePanel" || busy === "updateServer" ? "active" : ""}`}><span className="num">3</span><span>Update</span></div>
          </div>
          <div className="row between wrap">
            <span className="muted small">Target: <span className="mono">{conn.username}@{conn.host}</span> / SSH {conn.port}</span>
            <span className="row gap6">
              <Badge tone="ok">Already installed</Badge>
              {conn.isRoot ? <Badge tone="info">root</Badge> : conn.sudoOk ? <Badge tone="info">sudo</Badge> : <Badge tone="danger">no sudo</Badge>}
            </span>
          </div>
        </div>

        <div className="grid cols-2 mt10" style={{ gridTemplateColumns: "1.15fr .85fr" }}>
          <div className="card">
            <div className="card-head">
              <div>
                <h2>DST Hosting is already installed on this VPS</h2>
                <div className="sub">Fresh installation is hidden so existing saves, users and settings are not touched. Use updates only.</div>
              </div>
              <Badge tone="ok">Installed</Badge>
            </div>
            <div className="stack gap6 mt12">
              <KV k="Panel" v={<span className="mono">v{installState.panelVersion || "1.0.0"}</span>} />
              <KV k="Panel URL" v={<span className="mono">{panelBase}</span>} />
              <KV k="Mode" v={<span style={{ textTransform: "capitalize" }}>{installState.mode || "unknown"}</span>} />
              <KV k="Cluster" v={<span className="mono">{installState.cluster}</span>} />
              <KV k="DST update" v={!updates ? <span className="muted">Not checked</span> : !updates.steamCmdAvailable ? <Badge tone="warn">SteamCMD missing</Badge> : updates.updateAvailable ? <Badge tone="warn">Update available{updates.latestBuildId ? ` / ${updates.latestBuildId}` : ""}</Badge> : <Badge tone="ok">Up to date</Badge>} />
            </div>
            <div className="row wrap mt14">
              <button type="button" className="btn primary" disabled={locked} onClick={onUpdatePanel}>
                {busy === "updatePanel" ? <span className="spinner" /> : <Icon name="refresh" />} Update Panel
              </button>
              <button type="button" className="btn ghost" disabled={locked || !canCheckUpdates} onClick={onCheckUpdates} title={canCheckUpdates ? "Query SteamCMD for the latest DST build" : "Sign in to the panel on Server health first"}>
                {busy === "checkUpdates" ? <span className="spinner" /> : <Icon name="refresh" />} Check updates
              </button>
              {updates?.updateAvailable && (
                <button type="button" className="btn warn" disabled={locked} onClick={onUpdateServer}>
                  {busy === "updateServer" ? <span className="spinner" /> : <Icon name="download" />} Update DST Server
                </button>
              )}
              <button type="button" className="btn ghost" onClick={onOpenServer}><Icon name="gauge" /> Server health</button>
              <button type="button" className="btn ghost" onClick={onOpenPanel} disabled={!panelBase}><Icon name="globe" /> Open web panel</button>
              <button type="button" className="btn ghost" onClick={onRefreshState} disabled={locked}><Icon name="refresh" /> Re-check</button>
            </div>
            <div className="hint">Check updates queries SteamCMD first. Update DST Server appears only when a newer app 343050 build exists; Update Panel uploads the fresh panel binary and scripts.</div>
          </div>
          <div className="stack">
            <div className="card">
              <div className="card-head">
                <div><h3>Admin &amp; join information</h3><div className="sub">Existing admin details are never hidden. Values come from the VPS config.</div></div>
                <Badge tone="info">Visible</Badge>
              </div>
              <KV k="Panel admin user" v={<span className="mono">{installState.adminUser || "admin"}</span>} />
              <div className="field mt10">
                <label>Panel admin password (bootstrap)</label>
                <div className="row" style={{ gap: 6 }}>
                  <input className="input mono" style={{ flex: 1 }} readOnly type={showPass ? "text" : "password"} value={installState.adminPassword || "(not stored)"} />
                  <button type="button" className="btn ghost" style={{ padding: "8px 9px" }} onClick={() => setShowPass((v) => !v)} title="Show / hide"><Icon name={showPass ? "eyeOff" : "eye"} /></button>
                </div>
              </div>
              <KV k="Klei cluster token" v={<Badge tone={installState.tokenPresent ? "ok" : "warn"}>{installState.tokenPresent ? "Present" : "Missing"}</Badge>} />
              <div className="field mt12">
                <label>DST server list name</label>
                <div className="row" style={{ gap: 8 }}>
                  <input className="input" aria-label="DST server list name" style={{ flex: 1 }} maxLength={80} placeholder="DST Hosting Server" value={serverNameDraft} onChange={(e) => onServerNameChange(e.target.value)} />
                  <button type="button" className="btn ghost" disabled={locked || !serverNameDraft.trim()} onClick={onSaveName}>
                    {busy === "name" ? <span className="spinner" /> : <Icon name="save" />} Save Name
                  </button>
                </div>
                <div className="hint">Shown in DST Browse Games. Renaming restarts running shards.</div>
              </div>
              {installState.mode === "online" && <KV k="Online join password" v={<span className="mono">{installState.joinPassword || "—"}</span>} />}
              <KV k="Panel files / DST files" v={<span className="row gap6"><Badge tone={installState.panelInstalled ? "ok" : "warn"}>{installState.panelInstalled ? "Panel present" : "Panel missing"}</Badge><Badge tone={installState.dstInstalled ? "ok" : "warn"}>{installState.dstInstalled ? "DST present" : "DST missing"}</Badge></span>} />
              <div className="field mt12">
                <label>Set / replace Klei cluster token</label>
                <div className="row" style={{ gap: 8 }}>
                  <input className="input" aria-label="Set or replace Klei cluster token" style={{ flex: 1 }} placeholder="Paste only the Klei token (pds-g^KU_...)" value={installCfg.token} onChange={(e) => patchInstall({ token: e.target.value })} />
                  <button type="button" className="btn primary" disabled={locked || !installCfg.token.trim()} onClick={onSaveToken}>
                    {busy === "token" ? <span className="spinner" /> : <Icon name="save" />} Save Token
                  </button>
                </div>
              </div>
              {installState.mode === "online" && !installState.tokenPresent && !installCfg.token.trim() && (
                <div className="callout danger mt10"><Icon name="alert" /><div><b>Online server has no token.</b> It will not appear in Browse Games and may fail to start. Paste a valid Klei token and click Update Panel.</div></div>
              )}
              <div className="tiny faint mt10">Panel password shown is the bootstrap password from <span className="mono">panel.env</span>; if changed in the web panel, use the new one there. Updating the token requires restarting Master/Caves.</div>
            </div>
          </div>
        </div>

        <div className="card" style={{ marginTop: 10, padding: "11px 14px" }}>
          <div className="row between">
            <h3>Live log</h3>
            <div className="row gap6">
              <span className="muted small">{conn.host}</span>
              <button type="button" className="btn ghost sm" onClick={onClearLog}>Clear</button>
            </div>
          </div>
          <div className="log-box mt10">
            {logs.length === 0
              ? <span className="muted">Run Update Panel or Update DST Server to stream output here.</span>
              : logs.map((line, i) => <div key={i}>{line}</div>)}
          </div>
        </div>
      </>
    );
  }
  return (
    <>
      <div className="card" style={{ padding: "13px 16px" }}>
        <div className="steps">
          <div className="step done"><span className="num"><Icon name="check" size={13} /></span><span>Connect</span></div>
          <div className="step-line" />
          <div className={`step ${busy === "preflight" ? "active" : preflightDone ? "done" : "active"}`}><span className="num">{preflightDone ? <Icon name="check" size={13} /> : "2"}</span><span>Configure</span></div>
          <div className="step-line" />
          <div className={`step ${busy === "install" ? "active" : ""}`}><span className="num">3</span><span>Install</span></div>
          <div className="step-line" />
          <div className="step"><span className="num">4</span><span>Start</span></div>
        </div>
        <div className="row between wrap">
          <span className="muted small">Target: <span className="mono">{conn.username}@{conn.host}</span> / SSH {conn.port}</span>
          <span className="row gap6">
            {preflightDone ? <Badge tone="ok">Preflight passed</Badge> : <Badge tone="warn">Preflight not run</Badge>}
            {conn.isRoot ? <Badge tone="info">root</Badge> : conn.sudoOk ? <Badge tone="info">sudo</Badge> : <Badge tone="danger">no sudo</Badge>}
          </span>
        </div>
      </div>

      <div className="grid cols-2 mt10" style={{ gridTemplateColumns: "1.16fr .84fr" }}>
        <div className="card compact">
          <div className="card-head">
            <div>
              <h2>Server configuration</h2>
              <div className="sub">These values are written once. Existing configs are preserved on updates.</div>
            </div>
          </div>
          <div className="form-stack">
            <div className="field-grid">
              <div className="field">
                <label>Admin user</label>
                <input className="input mono" value={installCfg.adminUser} onChange={(e) => patchInstall({ adminUser: e.target.value })} />
              </div>
              <div className="field">
                <label>Admin password</label>
                <div className="row" style={{ gap: 6 }}>
                  <input className="input mono" style={{ flex: 1 }} type={showPass ? "text" : "password"} value={installCfg.adminPassword} onChange={(e) => patchInstall({ adminPassword: e.target.value })} />
                  <button type="button" className="btn ghost" style={{ padding: "8px 9px" }} onClick={() => setShowPass((v) => !v)} title="Show / hide"><Icon name={showPass ? "eyeOff" : "eye"} /></button>
                  <button type="button" className="btn ghost" style={{ padding: "8px 9px" }} onClick={onRegenerate} title="Generate a new password"><Icon name="refresh" /></button>
                </div>
              </div>
            </div>
            <div className="field-grid three">
              <div className="field">
                <label>Panel port</label>
                <input className="input mono" value={installCfg.panelPort} onChange={(e) => patchInstall({ panelPort: e.target.value })} />
              </div>
              <div className="field">
                <label>WireGuard port</label>
                <input className="input mono" value={installCfg.wgPort} onChange={(e) => patchInstall({ wgPort: e.target.value })} />
              </div>
              <div className="field">
                <label>WireGuard address</label>
                <input className="input mono" value={installCfg.wgAddress} onChange={(e) => patchInstall({ wgAddress: e.target.value })} />
              </div>
            </div>
            <div className="field-grid">
              <div className="field">
                <label>Cluster name</label>
                <input className="input mono" value={installCfg.cluster} onChange={(e) => patchInstall({ cluster: e.target.value })} />
              </div>
              <div className="field">
                <label>Server mode</label>
                <div className="segmented">
                  <button type="button" className={installCfg.mode === "online" ? "active" : ""} onClick={() => patchInstall({ mode: "online" })}>Online</button>
                  <button type="button" className={installCfg.mode === "offline" ? "active" : ""} onClick={() => patchInstall({ mode: "offline" })}>Offline</button>
                </div>
              </div>
            </div>
            <div className="hint">
              {installCfg.mode === "online"
                ? "Online: direct join with a required server password (auto-generated and shown to approved players). No WireGuard needed. A Klei cluster token is required for browser listing."
                : "Offline: no Klei/Steam; approved players get WireGuard configs and join through the tunnel."}
            </div>
            <div className="row gap16 wrap">
              <Toggle on={installCfg.caves} onClick={() => patchInstall({ caves: !installCfg.caves })}>Enable Caves shard</Toggle>
              <Toggle on={installCfg.startServer} onClick={() => patchInstall({ startServer: !installCfg.startServer })}>Start server after install</Toggle>
            </div>
            <div className="field">
              <label>Klei cluster token</label>
              <input className="input" aria-label="Klei cluster token" placeholder="Optional for offline mode. Required for online gifts and server browser listing." value={installCfg.token} onChange={(e) => patchInstall({ token: e.target.value })} />
            </div>
            <div className="row wrap mt6">
              <button type="button" className="btn primary" disabled={locked} onClick={onInstall}>
                {busy === "install" ? <span className="spinner" /> : <Icon name="rocket" />} Install & Prepare
              </button>
              <button type="button" className="btn good" disabled={locked} onClick={onPreflight}>
                {busy === "preflight" ? <span className="spinner" /> : <Icon name="activity" />} Preflight
              </button>
              <button type="button" className="btn ghost" disabled={locked} onClick={onUpdatePanel}>
                {busy === "updatePanel" ? <span className="spinner" /> : <Icon name="refresh" />} Update Panel
              </button>
              {updates?.updateAvailable && (
                <button type="button" className="btn warn" disabled={locked} onClick={onUpdateServer}>
                  {busy === "updateServer" ? <span className="spinner" /> : <Icon name="download" />} Update DST Server
                </button>
              )}
              <button type="button" className="btn ghost" onClick={onOpenServer}><Icon name="gauge" /> Server health</button>
            </div>
            <div className="hint">First install downloads DST (~3 GB) via SteamCMD; later updates replace only the panel and scripts. Update DST Server appears only when a newer build exists.</div>
          </div>
        </div>

        <div className="stack">
          <div className="card">
            <h3>Install plan</h3>
            <div className="stack gap6 mt12">
              {["System packages", "SteamCMD", "DST server 343050", "systemd units", "WireGuard hub", "UFW rules", "Panel service"].map((item) => (
                <div key={item} className="row between small">
                  <span className="row gap6"><Icon name="check" /> {item}</span>
                  <Badge tone={busy === "install" ? "info" : "ok"}>{busy === "install" ? "Running" : "Ready"}</Badge>
                </div>
              ))}
            </div>
          </div>
          <div className="card">
            <h3>Downloads</h3>
            <KV k="Panel binary" v={<span className="mono">~51 MB</span>} />
            <KV k="SteamCMD" v={<span className="mono">12 MB</span>} />
            <KV k="DST dedicated server" v={<span className="mono">~3.1 GB</span>} />
            <KV k="Time estimate" v="3–6 min" />
            <div className="row mt14 wrap">
              <button type="button" className="btn ghost sm" onClick={onOpenPanel} disabled={!panelBase}><Icon name="globe" /> Open web panel</button>
              <span className="small faint mono">{panelBase}</span>
            </div>
          </div>
        </div>
      </div>

      <div className="card" style={{ marginTop: 10, padding: "11px 14px" }}>
        <div className="row between">
          <h3>Live log</h3>
          <div className="row gap6">
            <span className="muted small">{conn.host}</span>
            <button type="button" className="btn ghost sm" onClick={onClearLog}>Clear</button>
          </div>
        </div>
        <div className="log-box mt10">
          {logs.length === 0
            ? <span className="muted">Run Preflight or Install & Prepare to stream output here.</span>
            : logs.map((line, i) => <div key={i}>{line}</div>)}
        </div>
      </div>
    </>
  );
}

function PanelSignInCard(props: {
  panelBase: string;
  username: string;
  password: string;
  setPassword: (v: string) => void;
  onSignIn: () => void;
  busy: boolean;
  error?: string;
}) {
  const { panelBase, username, password, setPassword, onSignIn, busy, error } = props;
  return (
    <div className="card">
      <div className="card-head">
        <div>
          <h2>Sign in to web panel</h2>
          <div className="sub">Use the admin account created during install. The session token is stored locally.</div>
        </div>
        <Badge tone="warn">Not signed in</Badge>
      </div>
      <div className="form-stack">
        <div className="field-grid">
          <div className="field">
            <label>Admin user</label>
            <input className="input mono" value={username} readOnly />
          </div>
          <div className="field">
            <label>Password</label>
            <input className="input" aria-label="Panel admin password" type="password" value={password} placeholder="Panel admin password" onChange={(e) => setPassword(e.target.value)} onKeyDown={(e) => { if (e.key === "Enter") onSignIn(); }} />
          </div>
        </div>
        <div className="row between wrap">
          <span className="small faint mono">{panelBase}</span>
          <button type="button" className="btn primary" disabled={busy || !password} onClick={onSignIn}>
            {busy ? <span className="spinner" /> : <Icon name="lock" />} Sign in
          </button>
        </div>
        {error && <div className="callout danger"><Icon name="alert" /><div>{error}</div></div>}
      </div>
    </div>
  );
}

function ServerPage(props: {
  conn: ConnInfo | null;
  panelBase: string;
  panelAuth: PanelAuth | undefined;
  panelUsername: string;
  panelPass: string;
  setPanelPass: (v: string) => void;
  onSignIn: () => void;
  busy: string;
  masterActive: boolean;
  cavesActive: boolean;
  cavesEnabled: boolean;
  mode: string;
  cluster: string;
  modsEnabled: number;
  modsTotal: number;
  ports: PortStatus[];
  metrics: Metrics | undefined;
  memTotal: number;
  memUsed: number;
  diskTotal: number;
  diskUsed: number;
  cpuPct: number;
  loadText: string;
  panelVersion: string;
  dstVersion: string;
  updates: UpdateInfo | null;
  masterPid: number | null;
  cavesPid: number | null;
  lastLog: string;
  error: string;
  sshRaw: string;
  onAction: (a: "start" | "stop" | "restart") => void;
  onRefresh: () => void;
  onOpenPanel: () => void;
  onUpdatePanel: () => void;
  onUpdateServer: () => void;
  onCheckUpdates: () => void;
  onGoConnect: () => void;
}) {
  const { conn, panelBase, panelAuth, panelUsername, panelPass, setPanelPass, onSignIn, busy, masterActive, cavesActive, cavesEnabled, mode, cluster, modsEnabled, modsTotal, ports, metrics, memTotal, memUsed, diskTotal, diskUsed, cpuPct, loadText, panelVersion, dstVersion, updates, masterPid, cavesPid, lastLog, error, onAction, onRefresh, onOpenPanel, onUpdatePanel, onUpdateServer, onCheckUpdates, onGoConnect } = props;
  const locked = busy !== "";
  if (!conn) {
    return (
      <div className="card">
        <h2>Not connected</h2>
        <div className="sub mt6">Connect to your VPS to view health and control the shards.</div>
        <div className="mt14"><button type="button" className="btn primary" onClick={onGoConnect}><Icon name="plug" /> Go to Connect</button></div>
      </div>
    );
  }
  const runningCount = Number(masterActive) + (cavesEnabled ? Number(cavesActive) : 0);
  const memPct = memTotal > 0 ? Math.min(100, Math.round((memUsed / memTotal) * 100)) : 0;
  const diskPct = diskTotal > 0 ? Math.min(100, Math.round((diskUsed / diskTotal) * 100)) : 0;
  return (
    <>
      {!panelAuth && (
        <div style={{ marginBottom: 14 }}>
          <PanelSignInCard panelBase={panelBase} username={panelUsername} password={panelPass} setPassword={setPanelPass} onSignIn={onSignIn} busy={busy === "panel-signin"} error={error} />
        </div>
      )}
      {panelAuth && error && (
        <div className="callout danger" style={{ marginBottom: 14 }}>
          <Icon name="alert" /><div>{error} Showing SSH fallback data.</div>
        </div>
      )}
      <div className="grid cols-5">
        <div className="stat"><div className="label">VPS</div><div className="value">Online</div><div className="sub">{conn.host} / {conn.isRoot ? "root" : conn.username}</div></div>
        <div className="stat"><div className="label">Master shard</div><div className={`value ${masterActive ? "tone-good" : "tone-danger"}`}>{masterActive ? "Running" : "Stopped"}</div><div className="sub">{masterPid ? `PID ${masterPid}` : "dst-master.service"}</div></div>
        <div className="stat"><div className="label">Caves shard</div><div className={`value ${cavesActive ? "tone-good" : cavesEnabled ? "tone-warn" : "tone-muted"}`}>{cavesActive ? "Running" : cavesEnabled ? "Stopped" : "Disabled"}</div><div className="sub">{cavesPid ? `PID ${cavesPid}` : "dst-caves.service"}</div></div>
        <div className="stat"><div className="label">Mode</div><div className="value" style={{ textTransform: "capitalize" }}>{mode}</div><div className="sub">{mode === "online" ? "Gifts enabled / Klei reachable" : "Offline / WireGuard LAN"}</div></div>
        <div className="stat"><div className="label">Mods</div><div className="value">{modsEnabled} <span className="faint" style={{ fontSize: 13, fontWeight: 500 }}>enabled</span></div><div className="sub">{modsTotal} uploaded</div></div>
      </div>

      <div className="grid cols-2 mt14">
        <div className="card">
          <div className="card-head">
            <div>
              <h2>Server control</h2>
              <div className="sub">Master + Caves are managed as systemd services.</div>
            </div>
            <Badge tone={runningCount > 0 ? "ok" : "warn"} dot>{runningCount > 0 ? `${runningCount} service${runningCount === 1 ? "" : "s"} running` : "All shards stopped"}</Badge>
          </div>
          <div className="row gap16" style={{ padding: "6px 0 14px" }}>
            <div className="icon-tile green" style={{ width: 42, height: 42, borderRadius: 12 }}><Icon name="server" size={20} /></div>
            <div>
              <div style={{ fontWeight: 650 }}>{cluster}</div>
              <div className="muted small">
                Master UDP 10999 / {masterActive ? "active" : "inactive"}{cavesEnabled ? ` / Caves UDP 10998 / ${cavesActive ? "active" : "inactive"}` : " / Caves disabled"}
              </div>
            </div>
          </div>
          <div className="row wrap">
            <button type="button" className="btn danger" disabled={locked} onClick={() => onAction("stop")}><Icon name="stop" /> Stop</button>
            <button type="button" className="btn warn" disabled={locked} onClick={() => onAction("restart")}><Icon name="refresh" /> Restart</button>
            <button type="button" className="btn good" disabled={locked} onClick={() => onAction("start")}><Icon name="play" /> Start</button>
            <button type="button" className="btn ghost" onClick={onOpenPanel}><Icon name="globe" /> Open web panel</button>
            <button type="button" className="btn ghost" onClick={onRefresh}><Icon name="activity" /> Check status</button>
          </div>
          {!panelAuth && (
            <div className="callout info mt14"><Icon name="info" /><div>Server control uses SSH while the panel session is not signed in. Sign in above for panel metrics and mod details.</div></div>
          )}
        </div>

        <div className="card">
          <div className="card-head">
            <div>
              <h2>Updates</h2>
              <div className="sub">Panel payload updates come from this app; DST updates use SteamCMD.</div>
            </div>
            <Badge tone={!updates ? "info" : !updates.steamCmdAvailable ? "warn" : updates.updateAvailable ? "warn" : "ok"} dot>{!updates ? "Not checked" : !updates.steamCmdAvailable ? "Unavailable" : updates.updateAvailable ? "Update available" : "Up to date"}</Badge>
          </div>
          <KV k="Panel component" v={<span>v{panelVersion} <span className="muted">· bundled payload</span></span>} />
          <KV k="DST dedicated server" v={<span className="mono">{updates?.installedBuildId ? `build ${updates.installedBuildId}` : dstVersion || "unknown"}</span>} />
          <KV k="Latest DST build" v={<span className="mono">{updates?.latestBuildId ?? (updates ? "unknown" : "not checked")}</span>} />
          <KV k="SteamCMD on VPS" v={updates ? (updates.steamCmdAvailable ? "available" : "missing") : "not checked"} />
          <div className="row mt14 wrap">
            <button type="button" className="btn primary" disabled={locked} onClick={onUpdatePanel}><Icon name="refresh" /> Update panel</button>
            <button type="button" className="btn ghost" disabled={locked || !panelAuth} onClick={onCheckUpdates} title={panelAuth ? "Query SteamCMD for the latest DST build" : "Sign in to the panel first"}>
              {busy === "checkUpdates" ? <span className="spinner" /> : <Icon name="refresh" />} Check updates
            </button>
            {updates?.updateAvailable && (
              <button type="button" className="btn warn" disabled={locked} onClick={onUpdateServer}><Icon name="download" /> Update DST server</button>
            )}
          </div>
        </div>
      </div>

      <div className="grid cols-2 mt14">
        <div className="card">
          <div className="card-head">
            <div>
              <h2>Ports &amp; health</h2>
              <div className="sub">Checked every 10 seconds{panelAuth ? " via panel API" : " over SSH"}.</div>
            </div>
            <Badge tone="info" dot>{ports.length} checks</Badge>
          </div>
          {ports.map((p) => (
            <KV
              key={`${p.protocol}-${p.port}`}
              k={<span>{portLabel(p.port)} <span className="mono">{p.port}/{p.protocol}</span></span>}
              v={<Badge tone={p.listening ? "ok" : "warn"} dot>{p.listening ? "Listening" : "Closed"}</Badge>}
            />
          ))}
          {lastLog && <div className="tiny muted mt10" style={{ whiteSpace: "nowrap", overflow: "hidden", textOverflow: "ellipsis" }}>{lastLog}</div>}
        </div>
        <div className="card">
          <div className="card-head">
            <div>
              <h2>Resources</h2>
              <div className="sub">Live from the VPS.</div>
            </div>
            <span className="muted small">load {loadText}</span>
          </div>
          <div className="small muted">CPU <span className="metric-value">{Math.round(cpuPct)}%</span></div>
          <div className="bar-track mt6"><span style={{ width: `${Math.min(100, Math.max(2, cpuPct))}%` }} /></div>
          <div className="small muted mt14">RAM <span className="metric-value">{memUsed} / {memTotal} MB</span></div>
          <div className="bar-track mt6"><span style={{ width: `${Math.max(2, memPct)}%` }} /></div>
          <div className="small muted mt14">Disk <span className="metric-value">{diskUsed} / {diskTotal} GB</span></div>
          <div className="bar-track mt6"><span style={{ width: `${Math.max(2, diskPct)}%` }} /></div>
          <div className="callout info mt14" style={{ padding: "8px 10px" }}>
            <Icon name="check" />
            <div>{metrics ? "Metrics stream from the panel /proc collector." : "Sign in to the panel for CPU%, PID and uptime, or view SSH fallback memory/disk data."}</div>
          </div>
        </div>
      </div>
      {!panelAuth && !panelBase && <div className="small faint mt10">Panel URL is derived from host and panel port.</div>}
    </>
  );
}

function portLabel(port: number): string {
  switch (port) {
    case 10999: return "Master game";
    case 10998: return "Caves game";
    case 51820: return "WireGuard";
    case 8080: return "Web panel";
    case 27016: return "Master Steam";
    case 27017: return "Caves Steam";
    case 8766: return "Master keepalive";
    case 8767: return "Caves keepalive";
    default: return "Port";
  }
}

function SavesPage(props: {
  conn: ConnInfo | null;
  panelBase: string;
  panelAuth: PanelAuth | undefined;
  panelUsername: string;
  panelPass: string;
  setPanelPass: (v: string) => void;
  onSignIn: () => void;
  busy: string;
  installCfg: InstallCfg;
  patchInstall: (patch: Partial<InstallCfg>) => void;
  logs: string[];
  onClearLog: () => void;
  lastDownload: string;
  onDownloadSaves: () => void;
  onCopyPath: () => void;
  backups: BackupDto[];
  backupsLoaded: boolean;
  onLoadBackups: () => void;
  onDownloadBackup: (b: BackupDto) => void;
  purge: boolean;
  setPurge: (v: boolean) => void;
  onUninstall: () => void;
  onOpenPanel: () => void;
  onGoServer: () => void;
  onGoConnect: () => void;
}) {
  const { conn, panelBase, panelAuth, panelUsername, panelPass, setPanelPass, onSignIn, busy, installCfg, patchInstall, logs, onClearLog, lastDownload, onDownloadSaves, onCopyPath, backups, backupsLoaded, onLoadBackups, onDownloadBackup, purge, setPurge, onUninstall, onOpenPanel, onGoServer, onGoConnect } = props;
  const locked = busy !== "";
  if (!conn) {
    return (
      <div className="card">
        <h2>Not connected</h2>
        <div className="sub mt6">Connect to your VPS to download saves or manage backups.</div>
        <div className="mt14"><button type="button" className="btn primary" onClick={onGoConnect}><Icon name="plug" /> Go to Connect</button></div>
      </div>
    );
  }
  return (
    <>
      <div className="split">
        <div className="card">
          <div className="card-head">
            <div>
              <h2>Download saves from VPS</h2>
              <div className="sub">Packs the cluster folder into a tar.gz and downloads it to your PC.</div>
            </div>
            <div className="icon-tile"><Icon name="download" /></div>
          </div>
          <div className="field-grid">
            <div className="field">
              <label>Cluster</label>
              <input className="input mono" value={installCfg.cluster} onChange={(e) => patchInstall({ cluster: e.target.value })} />
            </div>
            <div className="field">
              <label>Shards</label>
              <div className="input"><span>{installCfg.caves ? "Master + Caves" : "Master"}</span></div>
            </div>
          </div>
          <div className="callout info mt14">
            <Icon name="check" />
            <div>Server can stay running: saves are copied atomically from <span className="mono">/home/dst/.klei/DoNotStarveTogether/{installCfg.cluster || "Cluster_1"}</span>.</div>
          </div>
          <div className="row wrap mt14">
            <button type="button" className="btn primary" disabled={locked} onClick={onDownloadSaves}>
              {busy === "saves" ? <span className="spinner" /> : <Icon name="download" />} Download {installCfg.cluster || "Cluster_1"} saves (.tgz)
            </button>
            <button type="button" className="btn ghost" disabled={!lastDownload} onClick={onCopyPath}><Icon name="copy" /> Copy path</button>
          </div>
          <div className="small muted mt14">
            {lastDownload ? <>Last downloaded: <span className="mono mono-break tone-accent">{lastDownload}</span></> : "Last downloaded: never"}
          </div>
        </div>

        <div className="stack">
          <div className="card">
            <h3>Quick actions</h3>
            <div className="row wrap mt12">
              <button type="button" className="btn primary" onClick={onOpenPanel}><Icon name="globe" /> Open web panel</button>
              <button type="button" className="btn ghost" onClick={onGoServer}><Icon name="activity" /> Check status</button>
              <button type="button" className="btn ghost" disabled={!panelAuth} onClick={onLoadBackups}><Icon name="archive" /> Open backups</button>
            </div>
            <KV k="Panel URL" v={<span className="mono">{panelBase || "set panel port in Install"}</span>} />
            <KV k="DNS / domain" v="Not needed. Use IP:port." />
          </div>
          <div className="card">
            <div className="card-head">
              <div>
                <h2>Uninstall DST Hosting</h2>
                <div className="sub">Stops and removes panel/game services and scripts.</div>
              </div>
              <Badge tone="danger" dot>Danger zone</Badge>
            </div>
            <div className="row between wrap">
              <Toggle on={purge} onClick={() => setPurge(!purge)}>Also purge saves, data, server files &amp; WireGuard config</Toggle>
              <button type="button" className="btn danger" disabled={locked} onClick={onUninstall}><Icon name="trash" /> Uninstall…</button>
            </div>
            <div className="small muted mt10">
              {purge
                ? "Purge deletes all saves, panel data and DST server files on the VPS. This cannot be undone."
                : "Without purge, your cluster saves and panel data stay on the VPS and can be reinstalled later."}
            </div>
          </div>
        </div>
      </div>

      {!panelAuth && (
        <div className="mt14">
          <PanelSignInCard panelBase={panelBase} username={panelUsername} password={panelPass} setPassword={setPanelPass} onSignIn={onSignIn} busy={busy === "panel-signin"} />
        </div>
      )}

      <div className="card mt14">
        <div className="card-head">
          <div>
            <h2>VPS backups</h2>
            <div className="sub">Zips stored in /var/lib/dst-host/backups and managed from the panel.</div>
          </div>
          <button type="button" className="btn ghost sm" disabled={!panelAuth} onClick={onLoadBackups}><Icon name="refresh" /> Refresh</button>
        </div>
        {!panelAuth ? (
          <div className="small muted">Sign in to the web panel above to list and download server-managed backups.</div>
        ) : backups.length === 0 ? (
          <div className="small muted">{backupsLoaded ? "No backups created yet. Create one from the web panel." : "Loading backups…"}</div>
        ) : (
          <table className="table">
            <thead>
              <tr><th>Backup</th><th>Size</th><th>Created</th><th className="right">Action</th></tr>
            </thead>
            <tbody>
              {backups.map((b, i) => (
                <tr key={b.name}>
                  <td><span className="mono">{b.name}</span> {i === 0 && <span className="badge ok" style={{ marginLeft: 8 }}><span className="dot" />Latest</span>}</td>
                  <td>{formatBytes(b.sizeBytes)}</td>
                  <td>{formatDate(b.createdAt)}</td>
                  <td className="right">
                    <button type="button" className="btn ghost sm" disabled={locked} onClick={() => onDownloadBackup(b)}>
                      {busy === `backup-${b.name}` ? <span className="spinner" /> : <Icon name="download" />} Download
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>

      {logs.length > 0 && (
        <div className="card mt14" style={{ padding: "12px 14px" }}>
          <div className="row between">
            <h3>Operation log</h3>
            <button type="button" className="btn ghost sm" onClick={onClearLog}>Clear</button>
          </div>
          <div className="log-box mt10">
            {logs.map((line, i) => <div key={i}>{line}</div>)}
          </div>
        </div>
      )}
    </>
  );
}

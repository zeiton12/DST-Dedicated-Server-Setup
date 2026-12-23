import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { invoke } from "@tauri-apps/api/core";
import { Icon, BrandMark, type IconName } from "./icons";
import { TransferCard, type TransferActivity } from "./TransferCard";

type UserDto = { id: number; username: string; role: string; status: string; createdAt: string; approvedAt: string | null; isOwner?: boolean; kleiId?: string | null };
type PresenceProbe = { localIp: string | null; steamPlaying: string | null; dstRunning: boolean };
type HealthDto = { status: string; version: string; mock: boolean; gameServerActive: boolean; mode: string; clusterName: string; modsCount: number; publicUrl: string | null };
type ModDto = { name: string; sha256: string; sizeBytes: number; uploadedAt: string; enabled: boolean; hasModInfo: boolean; downloadUrl: string; version?: string | null; displayName?: string | null; author?: string | null; workshopId?: string | null; description?: string | null };
type ModCheckResult = { name: string; installed: boolean; needsUpdate: boolean; localVersion?: string };
type PeerConfigDto = { name: string; address: string; config: string };
type JoinInfoDto = { mode: string; requiresTunnel: boolean; connectHost: string; port: number; password: string | null; clusterName: string; cavesEnabled: boolean };
type WgStatus = { installed: boolean; exePath: string; configPath: string; configExists: boolean; tunnelRunning: boolean };
type ImportedMod = { name: string; sha256: string; sizeBytes: number; path: string; files: number };
type LocalWorld = { name: string; worldId: string; accountId: string; path: string; storage: string; hasCaves: boolean; sizeBytes: number; modifiedAt: number };
type PreparedWorldUpload = { fileName: string; base64: string; sizeBytes: number; worldName: string };
type CommandResult = { success: boolean; output: string; error?: string | null };
type RegistrationConfig = { open: boolean };
type Page = "home" | "mods" | "import" | "wireguard" | "account" | "commands";
type SyncState = { running: boolean; current: string; done: number; total: number; log: string[] };
type Toast = { kind: "ok" | "error" | "warn" | "info"; text: string };

const LS_URL = "dsthost.player.url";
const LS_TOKEN = "dsthost.player.token";
const LS_MODS = "dsthost.player.modsFolder";
const OFFLINE_CONNECT_IP = "10.8.0.1";
const GAME_PORT = 10999;
function connectCommand(host: string, port: number, password?: string): string {
  if (!password) return `c_connect("${host}", ${port})`;
  const escaped = password.replace(/\\/g, "\\\\").replace(/"/g, '\\"');
  return `c_connect("${host}", ${port}, "${escaped}")`;
}

class ApiError extends Error {
  status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

function errText(e: unknown): string {
  if (typeof e === "string") return e;
  if (e instanceof Error) return e.message;
  return String(e);
}
function apiStatus(e: unknown): number {
  return e instanceof ApiError ? e.status : 0;
}
function normalizeUrl(value: string): string {
  let v = value.trim();
  if (!v) return "";
  if (!/^https?:\/\//i.test(v)) v = `http://${v}`;
  return v.replace(/\/+$/, "");
}
function downloadWithProgress(url: string, onProgress?: (loaded: number, total: number) => void): Promise<Uint8Array> {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open("GET", url);
    xhr.responseType = "arraybuffer";
    xhr.setRequestHeader("X-DSTHost-Client", "player");
    xhr.onprogress = (e) => { if (e.lengthComputable) onProgress?.(e.loaded, e.total); };
    xhr.onerror = () => reject(new Error("Download failed (network error)."));
    xhr.onload = () => {
      if (xhr.status >= 200 && xhr.status < 300) resolve(new Uint8Array(xhr.response as ArrayBuffer));
      else reject(new Error(`HTTP ${xhr.status}`));
    };
    xhr.send();
  });
}

function bytesToBase64(bytes: Uint8Array): string {
  let binary = "";
  const chunk = 0x8000;
  for (let i = 0; i < bytes.length; i += chunk) {
    binary += String.fromCharCode(...bytes.subarray(i, i + chunk));
  }
  return btoa(binary);
}
function base64ToBytes(value: string): Uint8Array {
  const binary = atob(value);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes;
}
function formatEpochDate(seconds: number): string {
  if (!seconds) return "Unknown";
  const d = new Date(seconds * 1000);
  return Number.isNaN(d.getTime()) ? "Unknown" : d.toLocaleString();
}
function parseUploadResponse(value: unknown): CommandResult | null {
  if (!value || typeof value !== "object") return null;
  const success = "success" in value && typeof value.success === "boolean" ? value.success : true;
  const output = "output" in value && typeof value.output === "string" ? value.output : "";
  const error = "error" in value && typeof value.error === "string" ? value.error : undefined;
  return { success, output, error };
}
function uploadWithProgress(
  url: string,
  token: string,
  form: FormData,
  onProgress?: (loaded: number, total: number) => void,
): Promise<CommandResult> {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open("POST", url);
    xhr.setRequestHeader("Authorization", `Bearer ${token}`);
    xhr.setRequestHeader("X-DSTHost-Client", "player");
    xhr.upload.onprogress = (e) => { if (e.lengthComputable) onProgress?.(e.loaded, e.total); };
    xhr.onerror = () => reject(new Error("Upload failed (network error)."));
    xhr.onload = () => {
      let data: CommandResult | null = null;
      try {
        const raw: unknown = JSON.parse(xhr.responseText);
        data = parseUploadResponse(raw);
      } catch { /* not JSON */ }
      const message = data?.error || data?.output;
      if (xhr.status >= 200 && xhr.status < 300) {
        if (data && !data.success) reject(new ApiError(xhr.status, message || "Upload failed."));
        else resolve(data ?? { success: true, output: "" });
      } else {
        reject(new ApiError(xhr.status, message || `HTTP ${xhr.status}`));
      }
    };
    xhr.send(form);
  });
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
function formatDateOnly(iso: string): string {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleDateString();
}
function initialOf(name: string): string {
  return (name.trim()[0] ?? "?").toUpperCase();
}
function configValue(config: string, key: string): string {
  const m = config.match(new RegExp(`^\\s*${key}\\s*=\\s*(.+)$`, "mi"));
  return m ? m[1].trim() : "";
}

async function request<T>(base: string, path: string, opts: { method?: string; token?: string | null; body?: unknown } = {}): Promise<T> {
  const res = await fetch(`${base}${path}`, {
    method: opts.method ?? "GET",
    headers: {
      ...(opts.token ? { Authorization: `Bearer ${opts.token}` } : {}),
      ...(opts.body !== undefined ? { "Content-Type": "application/json" } : {}),
    },
    body: opts.body !== undefined ? JSON.stringify(opts.body) : undefined,
  });
  if (!res.ok) {
    let msg = `HTTP ${res.status}`;
    try {
      const data = await res.json();
      msg = data.error || data.message || msg;
    } catch { /* ignore */ }
    throw new ApiError(res.status, msg);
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
  { page: "home", label: "Home", icon: "home" },
  { page: "mods", label: "Mods", icon: "puzzle" },
  { page: "import", label: "Import", icon: "upload" },
  { page: "wireguard", label: "WireGuard", icon: "shield" },
  { page: "account", label: "Account", icon: "user" },
  { page: "commands", label: "Commands", icon: "terminal" },
];
const pageMeta: Record<Page, { crumb: string; title: string }> = {
  home: { crumb: "Player / Home", title: "Home" },
  mods: { crumb: "Player / Mods", title: "Mods" },
  import: { crumb: "Player / Import", title: "Import World" },
  wireguard: { crumb: "Player / WireGuard", title: "WireGuard" },
  account: { crumb: "Player / Account", title: "Account" },
  commands: { crumb: "Player / Commands", title: "Commands & Help" },
};

export default function App() {
  const [booting, setBooting] = useState(true);
  const [urlInput, setUrlInput] = useState(() => localStorage.getItem(LS_URL) ?? "");
  const [serverUrl, setServerUrl] = useState(() => normalizeUrl(localStorage.getItem(LS_URL) ?? ""));
  const [token, setToken] = useState(() => localStorage.getItem(LS_TOKEN) ?? "");
  const [user, setUser] = useState<UserDto | null>(null);
  const [authMode, setAuthMode] = useState<"login" | "register">("login");
  const [authNotice, setAuthNotice] = useState("");
  const [authError, setAuthError] = useState("");
  const [authBusy, setAuthBusy] = useState(false);
  const [regOpen, setRegOpen] = useState<boolean | null>(null);
  const [serverInfo, setServerInfo] = useState<HealthDto | null>(null);
  const [serverProbeError, setServerProbeError] = useState("");
  const [page, setPage] = useState<Page>("home");
  const [toast, setToast] = useState<Toast | null>(null);
  const [health, setHealth] = useState<HealthDto | null>(null);
  const [healthError, setHealthError] = useState("");
  const [mods, setMods] = useState<ModDto[]>([]);
  const [modsLoading, setModsLoading] = useState(false);
  const [modsError, setModsError] = useState("");
  const [modsFolder, setModsFolder] = useState(() => localStorage.getItem(LS_MODS) ?? "");
  const [installedMods, setInstalledMods] = useState<ModCheckResult[]>([]);
  const [transferActivity, setTransferActivity] = useState<TransferActivity | null>(null);
  const [localWorlds, setLocalWorlds] = useState<LocalWorld[]>([]);
  const [localWorldsLoading, setLocalWorldsLoading] = useState(false);
  const [localWorldsError, setLocalWorldsError] = useState("");
  const [worldBusy, setWorldBusy] = useState("");
  const [worldTransfer, setWorldTransfer] = useState<TransferActivity | null>(null);
  const [worldImportMessage, setWorldImportMessage] = useState("");
  const [sync, setSync] = useState<SyncState>({ running: false, current: "", done: 0, total: 0, log: [] });
  const [peer, setPeer] = useState<PeerConfigDto | null>(null);
  const [peerError, setPeerError] = useState("");
  const [peerLoading, setPeerLoading] = useState(false);
  const [peerTick, setPeerTick] = useState(0);
  const [joinInfo, setJoinInfo] = useState<JoinInfoDto | null>(null);
  const [wg, setWg] = useState<WgStatus | null>(null);
  const [wgBusy, setWgBusy] = useState("");
  const [pendingBusy, setPendingBusy] = useState(false);
  const [passwordError, setPasswordError] = useState("");
  const [passwordBusy, setPasswordBusy] = useState(false);
  const syncRunningRef = useRef(false);

  useEffect(() => {
    if (!toast) return;
    const t = window.setTimeout(() => setToast(null), 4500);
    return () => window.clearTimeout(t);
  }, [toast]);

  const clearAuth = useCallback((notice: string) => {
    localStorage.removeItem(LS_TOKEN);
    setToken("");
    setUser(null);
    setPeer(null);
    setPeerError("");
    setJoinInfo(null);
    setHealth(null);
    setHealthError("");
    setMods([]);
    setModsError("");
    setLocalWorlds([]);
    setLocalWorldsLoading(false);
    setLocalWorldsError("");
    setWorldBusy("");
    setWorldTransfer(null);
    setWorldImportMessage("");
    setSync({ running: false, current: "", done: 0, total: 0, log: [] });
    setPage("home");
    setAuthMode("login");
    setAuthError("");
    setAuthNotice(notice);
    setPendingBusy(false);
  }, []);

  // Boot: restore session if a token is stored.
  useEffect(() => {
    let cancelled = false;
    (async () => {
      if (token && serverUrl) {
        try {
          const me = await request<UserDto>(serverUrl, "/api/auth/me", { token });
          if (!cancelled) setUser(me);
        } catch (e) {
          if (!cancelled) {
            localStorage.removeItem(LS_TOKEN);
            setToken("");
            if (apiStatus(e) === 401) setAuthNotice(errText(e));
          }
        }
      }
      if (!cancelled) setBooting(false);
    })();
    return () => { cancelled = true; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Probe the server from the auth screen (health + registration state).
  useEffect(() => {
    if (user || booting) return;
    const base = normalizeUrl(urlInput);
    if (!base) { setRegOpen(null); setServerInfo(null); setServerProbeError(""); return; }
    let cancelled = false;
    const timer = window.setTimeout(() => {
      Promise.all([
        request<RegistrationConfig>(base, "/api/auth/config"),
        request<HealthDto>(base, "/api/health"),
      ]).then(([cfg, h]) => {
        if (cancelled) return;
        setRegOpen(cfg.open);
        setServerInfo(h);
        setServerProbeError("");
      }).catch((e) => {
        if (cancelled) return;
        setRegOpen(null);
        setServerInfo(null);
        setServerProbeError(errText(e));
      });
    }, 350);
    return () => { cancelled = true; window.clearTimeout(timer); };
  }, [urlInput, user, booting]);

  const isApproved = user?.status === "approved";
  const autoStopAttempted = useRef(false);

  useEffect(() => {
    if (!user || !token || !serverUrl || !isApproved) return;
    let cancelled = false;
    const send = async () => {
      try {
        const probe = await invoke<PresenceProbe>("probe_presence").catch(() => ({ localIp: null, steamPlaying: null, dstRunning: false }));
        if (cancelled) return;
        await request(serverUrl, "/api/presence", {
          method: "POST",
          token,
          body: { localIp: probe.localIp, steamPlaying: probe.steamPlaying, dstRunning: probe.dstRunning },
        });
      } catch { /* presence is best effort */ }
    };
    void send();
    const t = window.setInterval(() => { void send(); }, 15000);
    return () => { cancelled = true; window.clearInterval(t); };
  }, [user?.id, token, serverUrl, isApproved]);
  const modeText = (joinInfo?.mode ?? health?.mode ?? "").toLowerCase();
  const offlineMode = modeText === "offline";
  const onlineMode = modeText === "online";
  const resolvedConnectHost = joinInfo?.connectHost
    || (offlineMode ? OFFLINE_CONNECT_IP : (() => {
      try { return new URL(serverUrl).hostname; } catch { return "YOUR_VPS_IP"; }
    })());
  const resolvedConnectPort = joinInfo?.port ?? GAME_PORT;
  const connectCmd = onlineMode
    ? connectCommand(resolvedConnectHost, resolvedConnectPort, joinInfo?.password ?? undefined)
    : connectCommand(resolvedConnectHost, resolvedConnectPort);

  // Load mods folder when approved; WireGuard status is only used in offline mode.
  useEffect(() => {
    if (!isApproved) return;
    let cancelled = false;
    if (!modsFolder) {
      invoke<string>("detect_mods_folder").then((folder) => {
        if (cancelled) return;
        setModsFolder((cur) => {
          if (cur) return cur;
          localStorage.setItem(LS_MODS, folder);
          return folder;
        });
      }).catch(() => { /* ignore */ });
    }
    if (!offlineMode) return () => { cancelled = true; };
    const refresh = () => {
      invoke<WgStatus>("wg_status").then((s) => { if (!cancelled) setWg(s); }).catch(() => { /* ignore */ });
    };
    refresh();
    const t = window.setInterval(refresh, 5000);
    return () => { cancelled = true; window.clearInterval(t); };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isApproved, offlineMode]);

  // In online mode, wireguard/tunnel data is not used; clear it and leave the WG page.
  useEffect(() => {
    if (!onlineMode) return;
    setPeer(null);
    setPeerError("");
    setWg(null);
    setPeerLoading(false);
    if (page === "wireguard") setPage("home");
  }, [onlineMode, page]);

  // The server switching Online should also tear down the local tunnel so no player
  // stays "connected" through a tunnel that the server no longer serves.
  useEffect(() => {
    if (!onlineMode) return;
    if (!isApproved || autoStopAttempted.current) return;
    autoStopAttempted.current = true;
    let cancelled = false;
    void (async () => {
      try {
        const s = await invoke<WgStatus>("wg_status");
        if (cancelled || !s.tunnelRunning) return;
        await invoke<string>("stop_tunnel");
        if (!cancelled) {
          setToast({ kind: "info", text: "Server switched to Online mode — WireGuard tunnel disconnected." });
        }
      } catch (e) {
        if (!cancelled) {
          setToast({ kind: "warn", text: `Server is in Online mode. Stop the WireGuard tunnel manually: ${errText(e)}` });
        }
      }
    })();
    return () => { cancelled = true; };
  }, [onlineMode, isApproved]);

  useEffect(() => {
    if (!offlineMode) return;
    autoStopAttempted.current = false;
  }, [offlineMode]);

  // Public health poll while approved.
  useEffect(() => {
    if (!isApproved || !serverUrl) return;
    let cancelled = false;
    const load = async () => {
      try {
        const h = await request<HealthDto>(serverUrl, "/api/health");
        if (!cancelled) { setHealth(h); setHealthError(""); }
      } catch (e) {
        if (!cancelled) setHealthError(errText(e));
      }
    };
    void load();
    const t = window.setInterval(() => { void load(); }, 10000);
    return () => { cancelled = true; window.clearInterval(t); };
  }, [isApproved, serverUrl]);

  const loadMods = useCallback(async () => {
    if (!serverUrl) return;
    setModsLoading(true);
    try {
      const list = await request<ModDto[]>(serverUrl, "/api/public/mods");
      setMods(list);
      setModsError("");
    } catch (e) {
      setModsError(errText(e));
    } finally {
      setModsLoading(false);
    }
  }, [serverUrl]);

  const refreshInstalled = useCallback(async (folderOverride?: string): Promise<ModCheckResult[]> => {
    const folder = (folderOverride ?? modsFolder).trim();
    const enabled = mods.filter((m) => m.enabled);
    if (!folder || enabled.length === 0) {
      setInstalledMods([]);
      return [];
    }
    try {
      const list = await invoke<ModCheckResult[]>("check_installed_mods", {
        modsRoot: folder,
        mods: enabled.map((m) => ({ name: m.name, sha256: m.sha256, version: m.version || "" })),
      });
      setInstalledMods(list);
      return list;
    } catch {
      setInstalledMods([]);
      return [];
    }
  }, [modsFolder, mods]);

  useEffect(() => {
    if (!isApproved) return;
    void refreshInstalled();
  }, [isApproved, refreshInstalled]);

  const loadPeer = useCallback(async () => {
    if (!serverUrl || !token) return;
    setPeerLoading(true);
    try {
      const cfg = await request<PeerConfigDto>(serverUrl, "/api/peers/self", { token });
      setPeer(cfg);
      setPeerError("");
      try {
        await invoke<string>("save_wg_config", { content: cfg.config });
        const s = await invoke<WgStatus>("wg_status");
        setWg(s);
      } catch { /* saving config is best-effort; displayed config remains */ }
    } catch (e) {
      setPeer(null);
      if (apiStatus(e) === 401) {
        clearAuth(errText(e));
      } else {
        setPeerError(errText(e));
      }
    } finally {
      setPeerLoading(false);
    }
  }, [serverUrl, token, clearAuth]);

  useEffect(() => {
    if (!isApproved) return;
    void loadMods();
  }, [isApproved, loadMods]);

  const loadLocalWorlds = useCallback(async () => {
    setLocalWorldsLoading(true);
    try {
      const list = await invoke<LocalWorld[]>("scan_local_worlds");
      setLocalWorlds(list);
      setLocalWorldsError("");
    } catch (e) {
      setLocalWorlds([]);
      setLocalWorldsError(errText(e));
    } finally {
      setLocalWorldsLoading(false);
    }
  }, []);

  useEffect(() => {
    if (!isApproved || page !== "import") return;
    void loadLocalWorlds();
  }, [isApproved, page, loadLocalWorlds]);

  useEffect(() => {
    if (!isApproved || !offlineMode) return;
    void loadPeer();
  }, [isApproved, offlineMode, loadPeer, peerTick]);

  const loadJoinInfo = useCallback(async () => {
    if (!isApproved || !serverUrl || !token) return;
    try {
      const info = await request<JoinInfoDto>(serverUrl, "/api/join", { token });
      setJoinInfo(info);
    } catch (e) {
      const status = apiStatus(e);
      if (status === 401) clearAuth(errText(e));
      else if (status === 403) clearAuth(errText(e));
    }
  }, [isApproved, serverUrl, token, clearAuth]);

  useEffect(() => {
    if (!isApproved) return;
    void loadJoinInfo();
    const t = window.setInterval(() => { void loadJoinInfo(); }, 10000);
    return () => { window.clearInterval(t); };
  }, [isApproved, loadJoinInfo]);

  // Pending screen: poll /api/auth/me every 10 seconds.
  const refreshPending = useCallback(async () => {
    if (!serverUrl || !token) return;
    try {
      const me = await request<UserDto>(serverUrl, "/api/auth/me", { token });
      if (me.status === "approved") {
        setUser(me);
        setToast({ kind: "ok", text: "Approved! Server access, mod sync and Play are now unlocked." });
      } else if (me.status === "disabled") {
        clearAuth("Your account access has been revoked by the server admin.");
      } else {
        setUser(me);
      }
    } catch (e) {
      const status = apiStatus(e);
      if (status === 401 || status === 403) clearAuth(errText(e));
      else setToast({ kind: "error", text: errText(e) });
    }
  }, [serverUrl, token, clearAuth]);

  useEffect(() => {
    if (!user || user.status !== "pending" || !token) return;
    const t = window.setInterval(() => { void refreshPending(); }, 10000);
    return () => window.clearInterval(t);
  }, [user, token, refreshPending]);

  async function submitAuth(mode: "login" | "register", values: { username: string; password: string; confirm?: string }) {
    const base = normalizeUrl(urlInput);
    if (!base) { setAuthError("Enter the panel URL of the server."); return; }
    if (!values.username.trim() || !values.password) { setAuthError("Username and password are required."); return; }
    if (mode === "register") {
      if (values.password.length < 6) { setAuthError("Password must be at least 6 characters."); return; }
      if (values.password !== values.confirm) { setAuthError("Passwords do not match."); return; }
    }
    setAuthBusy(true);
    setAuthError("");
    setAuthNotice("");
    try {
      if (mode === "register") {
        await request<UserDto>(base, "/api/auth/register", { method: "POST", body: { username: values.username.trim(), password: values.password } });
      }
      const login = await request<{ token: string; user: UserDto }>(base, "/api/auth/login", {
        method: "POST",
        body: { username: values.username.trim(), password: values.password },
      });
      localStorage.setItem(LS_URL, base);
      localStorage.setItem(LS_TOKEN, login.token);
      setServerUrl(base);
      setUrlInput(base);
      setToken(login.token);
      setUser(login.user);
      if (mode === "register") setToast({ kind: "ok", text: "Account created. Waiting for the server admin to approve it." });
      else setToast({ kind: "ok", text: `Signed in as ${login.user.username}.` });
    } catch (e) {
      if (mode === "register") {
        // Account might have been created even if auto-login failed; tell the player to sign in.
        const msg = errText(e);
        if (/already exists/i.test(msg)) {
          setAuthError(msg);
        } else {
          setAuthMode("login");
          setAuthNotice("Account created if registration succeeded. Sign in to check your approval status.");
          setAuthError(msg);
        }
      } else {
        setAuthError(errText(e));
      }
    } finally {
      setAuthBusy(false);
    }
  }

  async function signOut(notice = "") {
    try {
      if (serverUrl && token) await request(serverUrl, "/api/auth/logout", { method: "POST", token });
    } catch { /* ignore */ }
    clearAuth(notice);
  }

  async function launchDst() {
    try {
      const msg = await invoke<string>("launch_dst");
      setToast({ kind: "ok", text: msg });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    }
  }

  async function copyText(text: string, message = "Copied to clipboard.") {
    try {
      await invoke("copy_text", { text });
      setToast({ kind: "ok", text: message });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    }
  }

  async function openUrl(url: string) {
    try { await invoke("open_url", { url }); }
    catch (e) { setToast({ kind: "error", text: errText(e) }); }
  }

  async function refreshWg() {
    try {
      const s = await invoke<WgStatus>("wg_status");
      setWg(s);
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    }
  }

  async function installWireGuard() {
    if (wgBusy) return;
    setWgBusy("install");
    try {
      const msg = await invoke<string>("install_wireguard");
      setToast({ kind: "ok", text: msg });
      await refreshWg();
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setWgBusy("");
    }
  }

  async function startTunnel() {
    if (wgBusy) return;
    setWgBusy("start");
    try {
      const msg = await invoke<string>("start_tunnel");
      setToast({ kind: "ok", text: msg });
      await new Promise((r) => window.setTimeout(r, 1200));
      await refreshWg();
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setWgBusy("");
    }
  }

  async function stopTunnel() {
    if (wgBusy) return;
    setWgBusy("stop");
    try {
      const msg = await invoke<string>("stop_tunnel");
      setToast({ kind: "ok", text: msg });
      await new Promise((r) => window.setTimeout(r, 1200));
      await refreshWg();
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    } finally {
      setWgBusy("");
    }
  }

  async function persistConfig() {
    if (!peer) { setToast({ kind: "warn", text: "No WireGuard config available yet." }); return; }
    try {
      const path = await invoke<string>("save_wg_config", { content: peer.config });
      setToast({ kind: "ok", text: `WireGuard config saved to ${path}` });
      await refreshWg();
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    }
  }

  async function detectFolder() {
    try {
      const folder = await invoke<string>("detect_mods_folder");
      setModsFolder(folder);
      localStorage.setItem(LS_MODS, folder);
      setToast({ kind: "ok", text: `Detected DST mods folder: ${folder}` });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    }
  }

  function updateModsFolder(folder: string) {
    setModsFolder(folder);
    localStorage.setItem(LS_MODS, folder);
  }

  async function syncEnabledMods() {
    if (syncRunningRef.current) return;
    const folder = modsFolder.trim();
    if (!folder) { setToast({ kind: "error", text: "Select the DST mods folder first." }); return; }
    const enabled = mods.filter((m) => m.enabled);
    if (enabled.length === 0) { setToast({ kind: "info", text: "No enabled mods on the server to sync." }); return; }
    syncRunningRef.current = true;
    const checks = await refreshInstalled(folder);
    const checkMap = new Map(checks.map((c) => [c.name.toLowerCase(), c]));
    const missing = enabled.filter((m) => !checkMap.get(m.name.toLowerCase())?.installed);
    const updates = enabled.filter((m) => {
      const c = checkMap.get(m.name.toLowerCase());
      return Boolean(c?.installed && c.needsUpdate);
    });
    const pending = [...missing, ...updates];
    if (pending.length === 0) {
      syncRunningRef.current = false;
      setSync({ running: false, current: "", done: enabled.length, total: enabled.length, log: ["All required server mods are installed and up to date."] });
      setToast({ kind: "ok", text: "All server mods are installed and up to date." });
      return;
    }
    setSync({ running: true, current: "", done: enabled.length - pending.length, total: enabled.length, log: [] });
    const log: string[] = [];
    const push = (line: string) => {
      log.push(line);
      setSync((s) => ({ ...s, log: [...log] }));
    };
    push(`${enabled.length - pending.length} mod(s) up to date; ${missing.length} missing, ${updates.length} update(s).`);
    const totalBytes = Math.max(1, pending.reduce((sum, m) => sum + Math.max(0, m.sizeBytes), 0));
    const startedAt = Date.now();
    let host = "server";
    try { host = new URL(serverUrl).hostname; } catch { /* ignore */ }
    setTransferActivity({
      id: "mod-download-batch",
      direction: "in",
      status: "transferring",
      fileName: `${pending.length} mod${pending.length === 1 ? "" : "s"} (${missing.length} missing, ${updates.length} update) · ${pending.map((m) => m.name).join(" + ")}`,
      size: totalBytes,
      bytes: 0,
      startedAt,
      peer: { name: health?.clusterName || "Server", ip: host },
    });
    let bytesDone = 0;
    let done = enabled.length - pending.length;
    let failed = 0;
    let lastError = "";
    for (const mod of pending) {
      const isUpdate = updates.some((u) => u.name.toLowerCase() === mod.name.toLowerCase());
      setSync((s) => ({ ...s, current: mod.name }));
      push(`${isUpdate ? "Updating" : "Downloading"} ${mod.name} (${formatBytes(mod.sizeBytes)})...`);
      try {
        const path = mod.downloadUrl || `/api/public/mods/${encodeURIComponent(mod.name)}/download`;
        const baseUrl = /^https?:\/\//i.test(path) ? path : `${serverUrl}${path.startsWith("/") ? "" : "/"}${path}`;
        const url = `${baseUrl}${baseUrl.includes("?") ? "&" : "?"}inline=1`;
        const baseBytes = bytesDone;
        const bytes = await downloadWithProgress(url, (loaded) => {
          setTransferActivity((prev) => prev ? { ...prev, bytes: Math.min(prev.size, baseBytes + loaded) } : prev);
        });
        const zipBase64 = bytesToBase64(bytes);
        const result = await invoke<ImportedMod>("install_mod_zip", {
          zipBase64,
          modName: mod.name,
          expectedSha256: mod.sha256,
          modsRoot: folder,
        });
        bytesDone += bytes.length;
        done++;
        setTransferActivity((prev) => prev ? { ...prev, bytes: Math.min(prev.size, bytesDone) } : prev);
        push(`  ${isUpdate ? "Updated" : "Installed"} ${result.name} · ${result.files} files · SHA-256 verified · ${result.path}`);
      } catch (e) {
        failed++;
        lastError = errText(e);
        push(`  FAILED ${mod.name}: ${lastError}`);
      }
      setSync((s) => ({ ...s, done, log: [...log], current: "" }));
    }
    syncRunningRef.current = false;
    setSync((s) => ({ ...s, running: false, current: "", done, log: [...log] }));
    await refreshInstalled(folder);
    if (failed === 0) {
      setTransferActivity((prev) => prev ? { ...prev, bytes: prev.size, status: "complete" } : prev);
      setToast({ kind: "ok", text: `Installed/updated ${pending.length} mod(s) in the DST mods folder.` });
    } else {
      setTransferActivity((prev) => prev ? { ...prev, status: "failed", error: lastError } : prev);
      setToast({ kind: "warn", text: `Installed/updated ${pending.length - failed}/${pending.length} mod(s). Check the sync log.` });
    }
  }

  function serverHostname(): string {
    try { return new URL(serverUrl).hostname; } catch { return "server"; }
  }

  async function uploadWorldArchive(fileName: string, blob: Blob, displayName: string, sizeBytes: number): Promise<string> {
    if (!serverUrl || !token) throw new Error("Sign in to upload worlds.");
    const startedAt = Date.now();
    setWorldTransfer({
      id: `world-upload-${startedAt}`,
      direction: "out",
      status: "transferring",
      fileName,
      size: Math.max(1, sizeBytes),
      bytes: 0,
      startedAt,
      peer: { name: displayName || "Server", ip: serverHostname() },
    });
    const form = new FormData();
    form.append("file", blob, fileName);
    const result = await uploadWithProgress(`${serverUrl}/api/worlds/import`, token, form, (loaded) => {
      setWorldTransfer((prev) => prev ? { ...prev, bytes: Math.min(prev.size, loaded) } : prev);
    });
    setWorldTransfer((prev) => prev ? { ...prev, bytes: prev.size, status: "complete" } : prev);
    return result.output || "World uploaded to Hosting saved worlds.";
  }

  async function uploadDetectedWorld(world: LocalWorld) {
    if (worldBusy) return;
    setWorldBusy(`local:${world.path}`);
    setWorldImportMessage("");
    const startedAt = Date.now();
    setWorldTransfer({
      id: `world-prep-${startedAt}`,
      direction: "out",
      status: "connecting",
      fileName: `${world.worldId}.zip`,
      size: Math.max(1, world.sizeBytes),
      bytes: 0,
      startedAt,
      peer: { name: world.name, ip: serverHostname() },
    });
    try {
      const prepared = await invoke<PreparedWorldUpload>("prepare_world_zip_base64", { path: world.path });
      const bytes = base64ToBytes(prepared.base64);
      const blob = new Blob([bytes.slice()], { type: "application/zip" });
      const message = await uploadWorldArchive(prepared.fileName, blob, prepared.worldName || world.name, bytes.length);
      setWorldImportMessage(message);
      setToast({ kind: "ok", text: message });
    } catch (e) {
      const message = errText(e);
      setWorldTransfer((prev) => prev ? { ...prev, status: "failed", error: message } : prev);
      if (apiStatus(e) === 401) clearAuth(message);
      else setToast({ kind: "error", text: message });
    } finally {
      setWorldBusy("");
    }
  }

  async function uploadManualWorld(file: File): Promise<boolean> {
    if (worldBusy) return false;
    setWorldBusy("manual");
    setWorldImportMessage("");
    try {
      const message = await uploadWorldArchive(file.name, file, "Manual import", file.size);
      setWorldImportMessage(message);
      setToast({ kind: "ok", text: message });
      return true;
    } catch (e) {
      const message = errText(e);
      setWorldTransfer((prev) => prev ? { ...prev, status: "failed", error: message } : prev);
      if (apiStatus(e) === 401) clearAuth(message);
      else setToast({ kind: "error", text: message });
      return false;
    } finally {
      setWorldBusy("");
    }
  }

  async function saveKleiId(kleiId: string) {
    try {
      const updated = await request<UserDto>(serverUrl, "/api/auth/klei-id", { method: "POST", token, body: { kleiId: kleiId.trim() || null } });
      setUser(updated);
      setToast({ kind: "ok", text: updated.kleiId ? `Klei ID saved: ${updated.kleiId}` : "Klei ID cleared." });
    } catch (e) {
      setToast({ kind: "error", text: errText(e) });
    }
  }

  async function changePassword(currentPassword: string, newPassword: string, confirm: string) {
    if (!currentPassword) { setPasswordError("Enter your current password."); return; }
    if (newPassword.length < 6) { setPasswordError("New password must be at least 6 characters."); return; }
    if (newPassword !== confirm) { setPasswordError("New passwords do not match."); return; }
    setPasswordBusy(true);
    setPasswordError("");
    try {
      await request(serverUrl, "/api/auth/change-password", { method: "POST", token, body: { currentPassword, newPassword } });
      await signOut("Password changed. Sign in again with your new password.");
    } catch (e) {
      setPasswordError(errText(e));
    } finally {
      setPasswordBusy(false);
    }
  }

  // ---------- Render ----------
  if (booting) {
    return (
      <div className="auth-layout" style={{ height: "100vh", display: "flex", alignItems: "center", justifyContent: "center", gridTemplateColumns: "1fr" }}>
        <div className="stack" style={{ alignItems: "center", gap: 16 }}>
          <BrandMark size={46} />
          <div className="row"><span className="spinner" /> <span className="muted">Restoring session…</span></div>
        </div>
      </div>
    );
  }

  if (!user) {
    return (
      <>
        <AuthScreen
          mode={authMode}
          setMode={(m) => { setAuthMode(m); setAuthError(""); }}
          urlInput={urlInput}
          setUrlInput={setUrlInput}
          busy={authBusy}
          error={authError}
          notice={authNotice}
          regOpen={regOpen}
          serverInfo={serverInfo}
          probeError={serverProbeError}
          onSubmit={(values) => { void submitAuth(authMode, values); }}
        />
        {toast && <div className={`toast ${toast.kind === "error" ? "error" : toast.kind === "ok" ? "ok" : toast.kind === "warn" ? "warn" : ""}`}>{toast.text}</div>}
      </>
    );
  }

  if (user.status === "pending") {
    return (
      <>
        <PendingScreen
          user={user}
          serverUrl={serverUrl}
          busy={pendingBusy}
          onRefresh={() => { setPendingBusy(true); refreshPending().finally(() => setPendingBusy(false)); }}
          onSignOut={() => { void signOut(); }}
        />
        {toast && <div className={`toast ${toast.kind === "error" ? "error" : toast.kind === "ok" ? "ok" : toast.kind === "warn" ? "warn" : ""}`}>{toast.text}</div>}
      </>
    );
  }

  if (user.status !== "approved") {
    return (
      <>
        <PendingScreen
          user={user}
          serverUrl={serverUrl}
          busy={pendingBusy}
          revoked
          onRefresh={() => { void refreshPending(); }}
          onSignOut={() => { void signOut(); }}
        />
        {toast && <div className={`toast ${toast.kind === "error" ? "error" : toast.kind === "ok" ? "ok" : toast.kind === "warn" ? "warn" : ""}`}>{toast.text}</div>}
      </>
    );
  }

  const meta = pageMeta[page];
  const peerAddress = peer?.address.split("/")[0] ?? "";
  const visibleNav = navItems.filter((item) => item.page !== "wireguard" || !onlineMode);
  return (
    <div className="app-shell">
      <aside className="sidebar">
        <div className="side-logo">
          <BrandMark size={26} />
          <div>
            <div className="logo-name">DST Hosting</div>
            <div className="logo-sub">Player · Connect &amp; play</div>
          </div>
        </div>
        <div className="nav-label">Menu</div>
        {visibleNav.map((item) => (
          <button key={item.page} type="button" className={`nav-item ${page === item.page ? "active" : ""}`} onClick={() => setPage(item.page)}>
            <Icon name={item.icon} />
            <span>{item.label}</span>
          </button>
        ))}
        <div className="side-bottom">
          {onlineMode ? (
            <div className="side-card">
              <div className="label">Server</div>
              <div className="value">
                <span className="mono">{joinInfo?.connectHost || health?.clusterName || "Online"}</span>
                <Badge tone="ok">Online</Badge>
              </div>
            </div>
          ) : (
            <div className="side-card">
              <div className="label">Tunnel</div>
              <div className="value">
                <span className="mono">{peerAddress || "10.8.0.x"}</span>
                {wg?.tunnelRunning ? <Badge tone="ok">Up</Badge> : wg?.installed ? <Badge tone="warn">Down</Badge> : <Badge>Not installed</Badge>}
              </div>
            </div>
          )}
          <div className="side-user">
            <div className="avatar sm">{initialOf(user.username)}</div>
            <div>
              <div className="name">{user.username}</div>
              <div className="role">{user.role === "mod" ? (user.isOwner ? "Main mod" : "Mod") : "Approved player"}</div>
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
            {offlineMode && wg?.tunnelRunning && <Badge tone="ok">Tunnel up</Badge>}
            {onlineMode && <Badge tone="ok">Online server</Badge>}
            <Badge tone="ok">Approved</Badge>
            <div className="avatar sm" title={user.username}>{initialOf(user.username)}</div>
          </div>
        </div>

        <div className="content">
          {page === "home" && (
            <HomePage
              user={user}
              health={health}
              healthError={healthError}
              mods={mods}
              modsInstalled={mods.filter((m) => m.enabled).every((m) => {
                const c = installedMods.find((x) => x.name.toLowerCase() === m.name.toLowerCase());
                return Boolean(c?.installed && !c.needsUpdate);
              })}
              sync={sync}
              wg={wg}
              peer={peer}
              peerError={peerError}
              joinInfo={joinInfo}
              offlineMode={offlineMode}
              onlineMode={onlineMode}
              connectCmd={connectCmd}
              connectHost={resolvedConnectHost}
              connectPort={resolvedConnectPort}
              wgBusy={wgBusy}
              onLaunch={() => { void launchDst(); }}
              onCopyConnect={() => { void copyText(connectCmd, `Copied: ${connectCmd}`); }}
              onCopyPassword={() => { if (joinInfo?.password) void copyText(joinInfo.password, "Server password copied."); }}
              onGoWireGuard={() => setPage("wireguard")}
              onGoMods={() => setPage("mods")}
              onInstallWireGuard={() => { void installWireGuard(); }}
            />
          )}
          {page === "mods" && (
            <ModsPage
              mods={mods}
              loading={modsLoading}
              error={modsError}
              modsFolder={modsFolder}
              onFolderChange={updateModsFolder}
              onDetectFolder={() => { void detectFolder(); }}
              onRefresh={() => { void loadMods(); }}
              onSync={() => { void syncEnabledMods(); }}
              sync={sync}
              installedMods={installedMods}
              transferActivity={transferActivity}
              clusterName={health?.clusterName || "the server"}
            />
          )}
          {page === "import" && (
            <ImportPage
              worlds={localWorlds}
              loading={localWorldsLoading}
              error={localWorldsError}
              onRefresh={() => { void loadLocalWorlds(); }}
              busy={worldBusy}
              onUploadWorld={(world) => { void uploadDetectedWorld(world); }}
              onUploadManual={uploadManualWorld}
              transferActivity={worldTransfer}
              importMessage={worldImportMessage}
            />
          )}
          {page === "wireguard" && (
            <WireGuardPage
              peer={peer}
              peerError={peerError}
              loading={peerLoading}
              onRefreshPeer={() => setPeerTick((v) => v + 1)}
              wg={wg}
              wgBusy={wgBusy}
              onRefreshWg={() => { void refreshWg(); }}
              onStart={() => { void startTunnel(); }}
              onStop={() => { void stopTunnel(); }}
              onSaveConfig={() => { void persistConfig(); }}
              onCopyConfig={() => { if (peer) void copyText(peer.config, "WireGuard config copied."); }}
              onInstallWireGuard={() => { void installWireGuard(); }}
              onLaunch={() => { void launchDst(); }}
              onCopyConnect={() => { void copyText(connectCmd, `Copied: ${connectCmd}`); }}
              connectCmd={connectCmd}
            />
          )}
          {page === "account" && (
            <AccountPage
              user={user}
              serverUrl={serverUrl}
              health={health}
              peer={peer}
              peerError={peerError}
              wg={wg}
              offlineMode={offlineMode}
              joinInfo={joinInfo}
              modsFolder={modsFolder}
              passwordError={passwordError}
              passwordBusy={passwordBusy}
              onChangePassword={(c, n, cf) => { void changePassword(c, n, cf); }}
              onSaveKleiId={(k) => { void saveKleiId(k); }}
              onSignOut={() => { void signOut(); }}
            />
          )}
          {page === "commands" && <CommandsPage user={user} connectCmd={connectCmd} offlineMode={offlineMode} />}
        </div>
      </main>

      {toast && <div className={`toast ${toast.kind === "error" ? "error" : toast.kind === "ok" ? "ok" : toast.kind === "warn" ? "warn" : ""}`}>{toast.text}</div>}
    </div>
  );
}

function CommandsPage(props: { user: UserDto; connectCmd: string; offlineMode: boolean }) {
  const { user, connectCmd, offlineMode } = props;
  const staff = user.role === "mod";
  const roleName = user.isOwner ? "Main mod" : staff ? "Mod" : "Player";
  const playerRows: [string, string][] = [
    ["c_connect(\"IP\", port)", "Join the server from the DST console (~). Your app gives the exact command."],
    ["c_connect(\"IP\", port, \"password\")", "Join a password-protected online server."],
    ["~ (tilde)", "Open/close the in-game console. The server must allow it."],
    ["Play Offline + c_connect", offlineMode ? "Use this while the server is in Offline/WireGuard mode. Start the tunnel first." : "Only needed when the server switches to Offline/WireGuard mode."],
  ];
  const modRows: [string, string][] = [
    ["c_announce(\"message\")", "Broadcast a message to everyone."],
    ["c_listallplayers()", "List connected players."],
    ["c_kick(\"KU_xxxxxxxx\")", "Kick a player by Klei ID."],
    ["c_ban(\"KU_xxxxxxxx\", \"reason\")", "Ban a player by Klei ID."],
    ["c_unban(\"KU_xxxxxxxx\")", "Remove a ban."],
    ["c_rollback(N)", "Roll the world back N snapshots."],
    ["c_save()", "Force a save."],
    ["c_shutdown(true/false)", "Save and shut down, or shut down without saving."],
    ["c_spawn / c_give / c_select / c_move / c_speedmult / c_setsanity / c_sethealth", "Curated in-game admin commands for gameplay and testing."],
  ];
  return (
    <div className="stack">
      <div className="card">
        <div className="card-head">
          <div>
            <h2>Commands &amp; Help</h2>
            <div className="sub">Your role: {roleName}. Only the commands listed for your role are allowed.</div>
          </div>
          <Badge tone={staff ? "info" : "ok"}>{roleName}</Badge>
        </div>
        <KV k="Connection command" v={<span className="mono">{connectCmd}</span>} />
        {staff && <KV k="In-game admin" v={user.kleiId ? <span><Badge tone="ok">KU ID set</Badge> <span className="mono">{user.kleiId}</span></span> : <Badge tone="warn">Set Klei ID in Account</Badge>} />}
        <div className="callout info mt14">
          <Icon name="terminal" />
          <div>{staff ? "Mods are in-game admins by default once a Klei ID is set. WireGuard configs and raw Lua stay Main mod only." : "Players use the Player app for mod sync and the join command. Server console commands are reserved for Mods and the Main mod."}</div>
        </div>
      </div>
      <div className="card">
        <h2>Player commands</h2>
        <div className="stack gap6 mt10">
          {playerRows.map(([cmd, what]) => (
            <div className="list-item" key={cmd}>
              <div className="icon"><Icon name="terminal" /></div>
              <div><div className="title mono">{cmd}</div><div className="meta">{what}</div></div>
            </div>
          ))}
        </div>
      </div>
      {staff && (
        <div className="card">
          <h2>Mod server commands</h2>
          <div className="sub">Send these from the web panel Console &amp; Logs page. Only the Main mod can run raw Lua or file/system access.</div>
          <div className="stack gap6 mt10">
            {modRows.map(([cmd, what]) => (
              <div className="list-item" key={cmd}>
                <div className="icon green"><Icon name="terminal" /></div>
                <div><div className="title mono">{cmd}</div><div className="meta">{what}</div></div>
              </div>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

function AuthScreen(props: {
  mode: "login" | "register";
  setMode: (m: "login" | "register") => void;
  urlInput: string;
  setUrlInput: (v: string) => void;
  busy: boolean;
  error: string;
  notice: string;
  regOpen: boolean | null;
  serverInfo: HealthDto | null;
  probeError: string;
  onSubmit: (values: { username: string; password: string; confirm?: string }) => void;
}) {
  const { mode, setMode, urlInput, setUrlInput, busy, error, notice, regOpen, serverInfo, probeError, onSubmit } = props;
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [visible, setVisible] = useState(false);

  function submit() {
    onSubmit({ username, password, confirm });
  }
  const registrationClosed = mode === "register" && regOpen === false;

  return (
    <div className="auth-layout" style={{ height: "100vh" }}>
      <div className="auth-art">
        <div>
          <div className="row gap12" style={{ marginBottom: 46 }}>
            <span className="big-logo"><Icon name="flame" size={30} /></span>
            <div>
              <div style={{ fontWeight: 700, fontSize: 15 }}>DST Hosting</div>
              <div className="tiny faint">Player · Connect &amp; play</div>
            </div>
          </div>
          <h2>Play together —<br />anywhere.</h2>
          <p>
            Join your friends&apos; dedicated Don&apos;t Starve Together world directly when it&apos;s online, or through a private WireGuard tunnel during offline mode.
            Sync the server&apos;s mods automatically and keep playing even when the internet is having a bad day.
          </p>
        </div>
        <div>
          <div className="feature-row">
            <span className="mini-feature"><Icon name="shield" /> Online or tunnel join</span>
            <span className="mini-feature"><Icon name="puzzle" /> Mod sync</span>
            <span className="mini-feature"><Icon name="wifi" /> Offline ready</span>
          </div>
          <div className="tiny faint" style={{ marginTop: 14 }}>Local player account — no email, no verification.</div>
        </div>
      </div>
      <div className="auth-form-side">
        <form className="auth-card" onSubmit={(e) => { e.preventDefault(); submit(); }}>
          <h1>{mode === "login" ? "Sign in to play" : "Create your player account"}</h1>
          <p className="lead">
            {mode === "login"
              ? "Use the panel URL and the local username/password your server admin gave you."
              : "Register with a username and password. Your account stays pending until the server admin approves it."}
          </p>
          {serverInfo && (
            <div className="row wrap" style={{ marginBottom: 14 }}>
              <Badge tone={serverInfo.status === "ok" ? "ok" : "warn"}>{serverInfo.status === "ok" ? "Panel online" : serverInfo.status}</Badge>
              <span className="tiny faint">v{serverInfo.version} · {serverInfo.clusterName} · {serverInfo.mode}</span>
            </div>
          )}
          <div className="form-stack">
            <div className="field">
              <label>Panel URL</label>
              <input
                className="input mono"
                placeholder="http://203.0.113.10:8080"
                value={urlInput}
                onChange={(e) => setUrlInput(e.target.value)}
                autoFocus={!urlInput}
              />
              {probeError && <div className="hint" style={{ color: "var(--amber)" }}>Server not reachable yet: {probeError}</div>}
            </div>
            <div className="field">
              <label>Username</label>
              <input className="input" placeholder="player_one" value={username} onChange={(e) => setUsername(e.target.value)} autoComplete="username" />
            </div>
            <div className="field">
              <label>Password</label>
              <div className="row" style={{ gap: 6 }}>
                <input
                  className="input"
                  style={{ flex: 1 }}
                  type={visible ? "text" : "password"}
                  placeholder={mode === "register" ? "At least 6 characters" : "Your password"}
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  autoComplete={mode === "login" ? "current-password" : "new-password"}
                />
                <button type="button" className="btn ghost" style={{ padding: "8px 10px" }} onClick={() => setVisible((v) => !v)} title="Show / hide"><Icon name={visible ? "eyeOff" : "eye"} /></button>
              </div>
            </div>
            {mode === "register" && (
              <div className="field">
                <label>Confirm password</label>
                <input className="input" type={visible ? "text" : "password"} placeholder="Repeat password" value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="new-password" />
              </div>
            )}
            {notice && <div className="callout info"><Icon name="info" /><div>{notice}</div></div>}
            {error && <div className="callout danger"><Icon name="alert" /><div>{error}</div></div>}
            {registrationClosed && (
              <div className="callout">
                <Icon name="lock" />
                <div>Registration is currently closed by the server admin. Ask the admin to open it, or sign in with an existing account.</div>
              </div>
            )}
            <button type="submit" className="btn primary lg block" disabled={busy || registrationClosed}>
              {busy ? <span className="spinner" /> : <Icon name={mode === "login" ? "logout" : "plus"} />}
              {mode === "login" ? "Sign in" : "Create account"}
            </button>
          </div>
          <div style={{ marginTop: 16, textAlign: "center" }}>
            {mode === "login" ? (
              <button type="button" className="link-btn" onClick={() => setMode("register")}>New player? Create a player account</button>
            ) : (
              <button type="button" className="link-btn" onClick={() => setMode("login")}>Already registered? Sign in</button>
            )}
          </div>
          <div className="auth-foot">
            {mode === "login"
              ? "Player app only — the server admin manages users, mods and worlds from the web panel."
              : "Approval unlocks the server password or WireGuard config plus mod sync."}
          </div>
        </form>
      </div>
    </div>
  );
}

function PendingScreen(props: {
  user: UserDto;
  serverUrl: string;
  busy: boolean;
  revoked?: boolean;
  onRefresh: () => void;
  onSignOut: () => void;
}) {
  const { user, serverUrl, busy, revoked, onRefresh, onSignOut } = props;
  return (
    <div style={{ minHeight: "100vh", display: "flex", flexDirection: "column", background: "radial-gradient(900px 500px at 15% 0%,rgba(57,208,255,.10),transparent 60%),radial-gradient(800px 500px at 95% 100%,rgba(139,92,246,.12),transparent 62%),#060a11" }}>
      <div className="row between" style={{ padding: "14px 20px", borderBottom: "1px solid var(--border-soft)" }}>
        <div className="row gap12">
          <BrandMark size={26} />
          <div>
            <div style={{ fontWeight: 650 }}>DST Hosting <span className="faint" style={{ fontWeight: 400 }}>· Player</span></div>
          </div>
        </div>
        <Badge tone={revoked ? "danger" : "pending"}>{revoked ? "Access revoked" : "Awaiting admin review"}</Badge>
      </div>
      <div className="center-wrap" style={{ flex: 1 }}>
        <div className="card pending-card">
          <div className="pending-icon" style={revoked ? { color: "#ffb3b3", borderColor: "rgba(255,107,107,.35)" } : undefined}>
            <Icon name={revoked ? "lock" : "clock"} size={30} />
          </div>
          <div style={{ marginBottom: 10 }}>
            <Badge tone={revoked ? "danger" : "pending"}>{revoked ? "Approval removed" : "Awaiting admin review"}</Badge>
          </div>
          <h2 style={{ fontSize: 26, margin: "4px 0 10px" }}>{revoked ? `Access for ${user.username} was revoked` : `You're almost in, ${user.username}`}</h2>
          <p className="muted" style={{ maxWidth: 560, margin: "0 auto", lineHeight: 1.6 }}>
            {revoked
              ? "Your account was disabled by the server admin. You can no longer sync mods or receive server access. Contact the admin if you think this is a mistake."
              : "Your account was created successfully. The server admin needs to approve it before server access, mod sync and Play become available."}
          </p>
          {!revoked && (
            <div className="timeline">
              <div className="tl-step done">
                <div className="tl-icon"><Icon name="check" size={13} /></div>
                <div><div className="t">Account created</div><div className="m">{user.username} · {formatDateOnly(user.createdAt)}</div></div>
              </div>
              <div className="tl-step active">
                <div className="tl-icon"><Icon name="clock" size={13} /></div>
                <div><div className="t">Mod approval</div><div className="m">A Mod sees you in Users → Pending approval</div></div>
              </div>
              <div className="tl-step">
                <div className="tl-icon"><Icon name="shield" size={13} /></div>
                <div><div className="t">Server access &amp; mods</div><div className="m">Unlocked automatically after approval</div></div>
              </div>
            </div>
          )}
          <div className="row" style={{ justifyContent: "center", marginTop: 18 }}>
            <button type="button" className="btn primary" disabled={busy} onClick={onRefresh}>
              {busy ? <span className="spinner" /> : <Icon name="refresh" />} Refresh status
            </button>
            <button type="button" className="btn ghost" onClick={onSignOut}><Icon name="logout" /> Sign out</button>
          </div>
          <div className="tiny faint" style={{ marginTop: 18, lineHeight: 1.7 }}>
            {!revoked && "This screen checks automatically every 10 seconds."}<br />
            Server: <span className="mono">{serverUrl}</span>
          </div>
        </div>
      </div>
    </div>
  );
}

function HomePage(props: {
  user: UserDto;
  health: HealthDto | null;
  healthError: string;
  mods: ModDto[];
  modsInstalled: boolean;
  sync: SyncState;
  wg: WgStatus | null;
  peer: PeerConfigDto | null;
  peerError: string;
  joinInfo: JoinInfoDto | null;
  offlineMode: boolean;
  onlineMode: boolean;
  connectCmd: string;
  connectHost: string;
  connectPort: number;
  wgBusy: string;
  onLaunch: () => void;
  onCopyConnect: () => void;
  onCopyPassword: () => void;
  onGoWireGuard: () => void;
  onGoMods: () => void;
  onInstallWireGuard: () => void;
}) {
  const { user, health, healthError, mods, modsInstalled, sync, wg, peer, peerError, joinInfo, offlineMode, onlineMode, connectCmd, connectHost, connectPort, wgBusy, onLaunch, onCopyConnect, onCopyPassword, onGoWireGuard, onGoMods, onInstallWireGuard } = props;
  const enabledMods = mods.filter((m) => m.enabled).length;
  const serverActive = health?.gameServerActive ?? false;
  const modsSynced = modsInstalled;
  const clusterName = joinInfo?.clusterName ?? health?.clusterName ?? "DST Hosting Server";
  const onlinePassword = joinInfo?.password ?? "";
  return (
    <>
      <div className="player-hero">
        <div>
          <div className="row gap6" style={{ marginBottom: 8 }}>
            <Badge tone={health?.status === "ok" ? "ok" : "warn"}>{health ? (health.gameServerActive ? "Server running" : "Server stopped") : "Checking server…"}</Badge>
            {health && <span className="tiny faint">{health.clusterName} · {health.mode} mode</span>}
          </div>
          <h2>Ready to play, {user.username}</h2>
          <div className="muted small" style={{ lineHeight: 1.55 }}>
            {healthError
              ? `Cannot reach the panel right now: ${healthError}`
              : onlineMode
                ? serverActive
                  ? `The server is online. Find "${clusterName}" in the server browser or connect directly with the password below.`
                  : "The server is online mode, but it is not running yet. Ask the admin to start it, then launch DST."
                : wg?.tunnelRunning
                  ? "Your tunnel is up. Launch Don't Starve Together and join through Play Offline or the server browser."
                  : "Start your WireGuard tunnel, then launch Don't Starve Together to join your friends' world."}
          </div>
        </div>
        <button type="button" className="btn gold lg big-play" onClick={onLaunch}>
          <span className="play-icon"><Icon name="play" /></span>
          Launch Don't Starve Together
        </button>
      </div>

      <div className="grid cols-4 mt14">
        <div className="stat"><div className="label">Server</div><div className="value" style={{ color: serverActive ? "#7ee7ba" : "#ffd197" }}>{health ? (serverActive ? "Running" : "Stopped") : "—"}</div><div className="sub">{health?.clusterName ?? "Waiting for panel"}</div></div>
        <div className="stat"><div className="label">Mode</div><div className="value" style={{ textTransform: "capitalize" }}>{health?.mode ?? "—"}</div><div className="sub">{health?.mode === "offline" ? "Works during blackouts" : "Klei/Steam features"}</div></div>
        {onlineMode ? (
          <div className="stat"><div className="label">Join</div><div className="value mono" style={{ fontSize: 15 }}>{connectHost}:{connectPort}</div><div className="sub">{onlinePassword ? "Password ready" : "Waiting for server password"}</div></div>
        ) : (
          <div className="stat"><div className="label">Tunnel</div><div className="value" style={{ color: wg?.tunnelRunning ? "#7ee7ba" : "#ffd197" }}>{wg?.tunnelRunning ? "Up" : wg?.installed ? "Down" : "—"}</div><div className="sub">{peer ? peer.address : peerError ? "Peer not ready" : "Checking config"}</div></div>
        )}
        <div className="stat"><div className="label">Mods</div><div className="value">{enabledMods} <span className="faint" style={{ fontSize: 13, fontWeight: 500 }}>enabled</span></div><div className="sub">{mods.length} on server</div></div>
      </div>

      <div className="grid cols-2 mt14">
        <div className="card">
          <div className="card-head">
            <div>
              <h2>{onlineMode ? "Join the online server" : "Connect to the server"}</h2>
              <div className="sub">
                {onlineMode
                  ? "Direct connection over the internet — no tunnel or WireGuard needed. Search the server browser or use the console command."
                  : "Join via the WireGuard tunnel. DST sees 10.8.0.0/24 as local."}
              </div>
            </div>
            {onlineMode ? (
              <Badge tone={serverActive ? "ok" : "warn"}>{serverActive ? "Server online" : "Server stopped"}</Badge>
            ) : (
              <Badge tone={wg?.tunnelRunning ? "ok" : "warn"}>{wg?.tunnelRunning ? "Tunnel up" : "Tunnel down"}</Badge>
            )}
          </div>
          {onlineMode && (
            <>
              <div className="section-title">Server password (approved players only)</div>
              <div className="conn-box">
                <code>{onlinePassword || "Waiting for the server password…"}</code>
                <button type="button" className="btn ghost sm" disabled={!onlinePassword} onClick={onCopyPassword}><Icon name="copy" /> Copy password</button>
              </div>
            </>
          )}
          <div className="section-title">{onlineMode ? `Direct address ${connectHost}:${connectPort} — console command` : "In-game console command"}</div>
          <div className="conn-box">
            <code>{connectCmd}</code>
            <button type="button" className="btn ghost sm" onClick={onCopyConnect}><Icon name="copy" /> Copy command</button>
          </div>
          <div className="row wrap mt14">
            <button type="button" className="btn gold" onClick={onLaunch}><Icon name="play" /> {onlineMode ? "Launch DST" : "Play Offline / Launch DST"}</button>
            {!onlineMode && <button type="button" className="btn ghost" onClick={onGoWireGuard}><Icon name="shield" /> WireGuard &amp; config</button>}
            <button type="button" className="btn ghost" onClick={onGoMods}><Icon name="puzzle" /> Sync mods</button>
          </div>
          <div className="callout info mt14">
            <Icon name="info" />
            <div>
              {onlineMode ? (
                <>
                  In DST choose <b>Play Online</b> and search <b>{clusterName}</b> in the server browser, then enter the password. You can also press <span className="kbd">~</span> in game and run <span className="mono">{connectCmd}</span>.
                </>
              ) : (
                <>
                  In DST choose <b>Play Offline</b>, press <span className="kbd">~</span> to open the console and run <span className="mono">{connectCmd}</span>.
                </>
              )}
            </div>
          </div>
        </div>

        <div className="card">
          <div className="card-head">
            <div>
              <h2>Setup checklist</h2>
              <div className="sub">Everything needed before your first connection.</div>
            </div>
          </div>
          <div className="stack gap6">
            {onlineMode ? (
              <>
                <ChecklistItem
                  ok={serverActive}
                  icon="wifi"
                  title="Online server running"
                  meta={serverActive ? `${connectHost}:${connectPort} · listed as ${clusterName}` : "Waiting for the admin to start the server"}
                />
                <ChecklistItem
                  ok={!!onlinePassword}
                  icon="lock"
                  title="Server password available"
                  meta={onlinePassword ? "Approved players can copy the password above" : "Waiting for the panel to issue the join password"}
                />
              </>
            ) : (
              <>
                <ChecklistItem
                  ok={!!peer}
                  icon="shield"
                  title="WireGuard peer released"
                  meta={peer ? `${peer.name} · ${peer.address}` : peerError || "Waiting for the admin to assign your peer"}
                  action={!peer ? <button type="button" className="btn ghost sm" onClick={onGoWireGuard}>Open</button> : undefined}
                />
                <ChecklistItem
                  ok={!!wg?.installed}
                  icon="lock"
                  title="WireGuard for Windows installed"
                  meta={wg?.installed ? wg.exePath : "Required for offline tunnel — the app can install it for you"}
                  action={!wg?.installed ? <button type="button" className="btn ghost sm" disabled={wgBusy === "install"} onClick={onInstallWireGuard}>{wgBusy === "install" ? "Installing…" : "Install"}</button> : undefined}
                />
                <ChecklistItem
                  ok={!!wg?.tunnelRunning}
                  icon="wifi"
                  title="Tunnel dsthost running"
                  meta={wg?.tunnelRunning ? "Traffic to 10.8.0.0/24 is routed through the VPS" : wg?.configExists ? "Config saved — start the tunnel on the WireGuard page" : "Download your config first"}
                  action={<button type="button" className="btn ghost sm" onClick={onGoWireGuard}>{wg?.tunnelRunning ? "Manage" : "Start"}</button>}
                />
              </>
            )}
            <ChecklistItem
              ok={enabledMods === 0 || modsSynced}
              icon="puzzle"
              title="Server mods synced"
              meta={enabledMods === 0
                ? "No server mods enabled — you can jump straight in"
                : modsSynced
                  ? `Synced ${sync.done}/${sync.total} enabled mod(s) in this session`
                  : `${enabledMods} enabled mod(s) ready — run Sync from Mods`}
              action={<button type="button" className="btn ghost sm" onClick={onGoMods}>Mods</button>}
            />
          </div>
        </div>
      </div>
    </>
  );
}

function ChecklistItem({ ok, icon, title, meta, action }: { ok: boolean; icon: IconName; title: string; meta: string; action?: ReactNode }) {
  return (
    <div className="list-item">
      <div className={`icon ${ok ? "green" : ""}`}><Icon name={ok ? "check" : icon} /></div>
      <div style={{ minWidth: 0 }}>
        <div className="title">{title}</div>
        <div className="meta mono-break">{meta}</div>
      </div>
      {action && <div className="right">{action}</div>}
    </div>
  );
}

function ModsPage(props: {
  mods: ModDto[];
  loading: boolean;
  error: string;
  modsFolder: string;
  onFolderChange: (v: string) => void;
  onDetectFolder: () => void;
  onRefresh: () => void;
  onSync: () => void;
  sync: SyncState;
  installedMods: ModCheckResult[];
  transferActivity: TransferActivity | null;
  clusterName: string;
}) {
  const { mods, loading, error, modsFolder, onFolderChange, onDetectFolder, onRefresh, onSync, sync, installedMods, transferActivity, clusterName } = props;
  const enabledMods = mods.filter((m) => m.enabled);
  const checkMap = new Map(installedMods.map((c) => [c.name.toLowerCase(), c]));
  const installedCount = enabledMods.filter((m) => {
    const c = checkMap.get(m.name.toLowerCase());
    return Boolean(c?.installed && !c.needsUpdate);
  }).length;
  const missing = enabledMods.filter((m) => !checkMap.get(m.name.toLowerCase())?.installed);
  const updates = enabledMods.filter((m) => {
    const c = checkMap.get(m.name.toLowerCase());
    return Boolean(c?.installed && c.needsUpdate);
  });
  const pending = [...missing, ...updates];
  const total = enabledMods.length;
  const pct = total ? Math.round((installedCount / total) * 100) : 100;
  const pendingBytes = pending.reduce((sum, m) => sum + m.sizeBytes, 0);
  return (
    <div style={{ height: "100%", overflow: "auto", paddingBottom: 8 }}>
      <div className="mod-two-col">
        <div className="stack">
          <div className="card compact hero mod-hero">
            <div className="card-head" style={{ marginBottom: 8 }}>
              <div>
                <h2>Required by {clusterName}</h2>
                <div className="sub">The app checks your local Don&apos;t Starve Together mods folder and installs anything the server requires.</div>
              </div>
              <div className="row gap6">
                <button type="button" className="btn ghost sm" disabled={loading} onClick={onRefresh}>
                  {loading ? <span className="spinner" /> : <Icon name="refresh" />} Check again
                </button>
                <button type="button" className="btn primary sm" disabled={sync.running || pending.length === 0 || !modsFolder.trim()} onClick={onSync}>
                  {sync.running ? <span className="spinner" /> : <Icon name="download" />} {sync.running ? `Syncing ${sync.done}/${sync.total}…` : `Sync / update (${pending.length})`}
                </button>
              </div>
            </div>
            <div className="sync-summary">
              <div className="sync-ring" data-label={`${installedCount}/${total}`} style={{ background: `conic-gradient(#39d0ff 0 ${pct}%, #1b2d47 ${pct}% 100%)` }} />
              <div>
                <div style={{ fontWeight: 650, fontSize: 13, color: "#e4effb" }}>{installedCount} of {total} mods installed and up to date</div>
                <div className="small muted mt6">
                  {total === 0 ? "No server mods are selected for this world." : pending.length === 0 ? "All required server mods are installed and up to date." : `${missing.length} missing · ${updates.length} update${updates.length === 1 ? "" : "s"} available.`}
                </div>
              </div>
              <div className="grow" />
              {pending.length > 0 && (
                <div className="mini-stat"><div><div className="n" style={{ color: "#ffd08b" }}>{formatBytes(pendingBytes)}</div><div className="l">Download size</div></div></div>
              )}
            </div>
            <div className="field-grid mt14" style={{ gridTemplateColumns: "1fr auto" }}>
              <div className="field">
                <label>DST mods folder</label>
                <input className="input mono" value={modsFolder} onChange={(e) => onFolderChange(e.target.value)} placeholder={String.raw`C:\Program Files (x86)\Steam\steamapps\common\Don't Starve Together\mods`} />
              </div>
              <div className="field">
                <label>&nbsp;</label>
                <button type="button" className="btn ghost" onClick={onDetectFolder}><Icon name="folder" /> Auto-detect</button>
              </div>
            </div>
            {error && <div className="callout danger mt12"><Icon name="alert" /><div>{error}</div></div>}
          </div>

          <div className="card" style={{ flex: 1, minHeight: 0, display: "flex", flexDirection: "column" }}>
            <div className="card-head" style={{ marginBottom: 10 }}>
              <div>
                <h2>Server mod list</h2>
                <div className="sub">Uploaded by the admin · downloaded automatically when missing.</div>
              </div>
              <Badge tone="info">{total} required</Badge>
            </div>
            {enabledMods.length === 0 ? (
              <div className="small muted">{loading ? "Loading mods…" : "No enabled server mods yet."}</div>
            ) : (
              <div className="mod-scroll">
                {enabledMods.map((m) => {
                  const check = checkMap.get(m.name.toLowerCase());
                  const installed = Boolean(check?.installed);
                  const needsUpdate = Boolean(check?.installed && check.needsUpdate);
                  return (
                    <div key={m.name} className={`mod-row ${installed && !needsUpdate ? "" : "missing"}`}>
                      <div className={`mod-icon ${installed && !needsUpdate ? "installed" : "missing"}`}>{needsUpdate ? "↻" : installed ? "✓" : "↓"}</div>
                      <div className="grow">
                        <div className="mod-name">{m.displayName || m.name}</div>
                        <div className="mod-meta">
                          {m.version ? `v${m.version} · ` : ""}{m.author ? `by ${m.author} · ` : ""}{m.workshopId ? `Workshop ${m.workshopId} · ` : ""}{formatBytes(m.sizeBytes)}
                        </div>
                        {m.description && <div className="mod-meta">{m.description}</div>}
                        <div className="mod-meta">
                          <span className="mono">{m.name}</span> · SHA-256 <span className="mono">{m.sha256.slice(0, 12)}…</span> · {needsUpdate ? `update available (local v${check?.localVersion || "older"})` : installed ? `installed in mods\\${m.name}` : "not found in your local mods folder"}
                        </div>
                      </div>
                      <Badge tone={needsUpdate ? "gold" : installed ? "ok" : "warn"}>{needsUpdate ? "Update available" : installed ? "Installed" : "Missing"}</Badge>
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        </div>

        <div className="stack">
          {transferActivity && <TransferCard activity={transferActivity} />}
          <div className="card">
            <div className="card-head" style={{ marginBottom: 10 }}>
              <div>
                <h2>How mod sync works</h2>
                <div className="sub">Players never need to copy mod files manually.</div>
              </div>
            </div>
            <div className="stack gap12">
              <div className="setup-note"><Badge tone="info" dot={false}>1</Badge><div><b>Check local folder</b><br />Compares required server mods against your DST mods folder.</div></div>
              <div className="setup-note"><Badge tone="info" dot={false}>2</Badge><div><b>Download missing / updates</b><br />Fetches the admin-uploaded mod zip from the server; new versions replace the old local folder.</div></div>
              <div className="setup-note"><Badge tone="info" dot={false}>3</Badge><div><b>Verify &amp; install</b><br />Checks SHA-256, extracts safely, and writes an update marker for future checks.</div></div>
              <div className="setup-note"><Badge tone="ok" dot={false}>✓</Badge><div><b>Ready to play</b><br />When all mods are installed and up to date, launch DST and join normally.</div></div>
            </div>
          </div>
          {sync.log.length > 0 && (
            <div className="card compact">
              <div className="row between">
                <div className="section-title" style={{ margin: 0 }}>Sync log</div>
                <span className="small faint">{sync.done}/{sync.total} completed</span>
              </div>
              <div className="log-box mt10" style={{ maxHeight: 150 }}>
                {sync.log.map((line, i) => <div key={i}>{line}</div>)}
              </div>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

function ImportPage(props: {
  worlds: LocalWorld[];
  loading: boolean;
  error: string;
  onRefresh: () => void;
  busy: string;
  onUploadWorld: (world: LocalWorld) => void;
  onUploadManual: (file: File) => Promise<boolean>;
  transferActivity: TransferActivity | null;
  importMessage: string;
}) {
  const { worlds, loading, error, onRefresh, busy, onUploadWorld, onUploadManual, transferActivity, importMessage } = props;
  const [manualFile, setManualFile] = useState<File | null>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);
  const manualBusy = busy === "manual";

  async function handleManualUpload() {
    if (!manualFile || busy) return;
    const ok = await onUploadManual(manualFile);
    if (ok) {
      setManualFile(null);
      if (fileInputRef.current) fileInputRef.current.value = "";
    }
  }

  return (
    <div style={{ height: "100%", overflow: "auto", paddingBottom: 8 }}>
      <div className="mod-two-col">
        <div className="stack">
          <div className="card compact hero mod-hero">
            <div className="card-head" style={{ marginBottom: 8 }}>
              <div>
                <h2>Import a world to the server</h2>
                <div className="sub">Detect worlds saved on this PC and upload a copy to the server&apos;s Hosting saved worlds.</div>
              </div>
              <button type="button" className="btn ghost sm" disabled={loading || Boolean(busy)} onClick={onRefresh}>
                {loading ? <span className="spinner" /> : <Icon name="refresh" />} Rescan
              </button>
            </div>
            <div className="callout info">
              <Icon name="info" />
              <div>Uploading does not replace the active server world. After upload, open the web panel → <b>Hosting</b>, stop the server, then <b>Load</b> the new saved world.</div>
            </div>
            {importMessage && (
              <div className="callout info" style={{ marginTop: 12 }}>
                <Icon name="check" />
                <div>{importMessage}</div>
              </div>
            )}
          </div>

          <div className="card">
            <div className="card-head" style={{ marginBottom: 10 }}>
              <div>
                <h2>Worlds on this PC</h2>
                <div className="sub">Detected under <span className="mono">Documents\Klei\DoNotStarveTogether</span> — account CloudSaves and local Cluster folders.</div>
              </div>
              <Badge tone={worlds.length ? "info" : "pending"}>{worlds.length} found</Badge>
            </div>
            {error && (
              <div className="callout danger" style={{ marginBottom: 12 }}>
                <Icon name="alert" />
                <div>{error}</div>
              </div>
            )}
            {loading ? (
              <div className="row small muted"><span className="spinner" /> Scanning local DST worlds…</div>
            ) : worlds.length === 0 ? (
              <div className="callout">
                <Icon name="folder" />
                <div>
                  <b>No DST worlds detected.</b> Host or enter a world in DST once so it saves under <span className="mono">Documents\Klei\DoNotStarveTogether\&lt;account&gt;</span>, then press Rescan. You can still upload a ZIP manually on the right.
                </div>
              </div>
            ) : (
              <div style={{ display: "flex", flexDirection: "column", gap: 7 }}>
                {worlds.map((world) => {
                  const thisBusy = busy === `local:${world.path}`;
                  return (
                    <div key={world.path} className="mod-row">
                      <div className="mod-icon installed"><Icon name="archive" /></div>
                      <div className="grow">
                        <div className="mod-name">{world.name}</div>
                        <div className="mod-meta">
                          {world.storage} · folder <span className="mono">{world.worldId}</span> · account <span className="mono">{world.accountId}</span>
                        </div>
                        <div className="mod-meta">
                          {formatBytes(world.sizeBytes)} · {world.hasCaves ? "Forest + Caves" : "Forest only"} · modified {formatEpochDate(world.modifiedAt)}
                        </div>
                      </div>
                      <button type="button" className="btn primary sm" disabled={Boolean(busy)} onClick={() => onUploadWorld(world)}>
                        {thisBusy ? <span className="spinner" /> : <Icon name="upload" />} {thisBusy ? "Uploading…" : "Upload"}
                      </button>
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        </div>

        <div className="stack">
          {transferActivity && <TransferCard activity={transferActivity} />}

          <div className="card">
            <h2>Manual import</h2>
            <div className="sub">Choose a ZIP that already contains your world files. The server validates it and adds it as a saved world.</div>
            <div className="stack gap12" style={{ marginTop: 12 }}>
              <label className="btn ghost block" style={{ cursor: manualBusy ? "default" : "pointer" }}>
                <Icon name="archive" /> {manualFile ? "Change world ZIP" : "Choose world ZIP"}
                <input
                  ref={fileInputRef}
                  type="file"
                  accept=".zip,application/zip"
                  style={{ display: "none" }}
                  disabled={Boolean(busy)}
                  onChange={(e) => { setManualFile(e.target.files?.[0] ?? null); }}
                />
              </label>
              {manualFile && (
                <div className="folder-pill">
                  <Icon name="archive" />
                  <span>{manualFile.name} · {formatBytes(manualFile.size)}</span>
                </div>
              )}
              <button type="button" className="btn primary block" disabled={!manualFile || Boolean(busy)} onClick={() => { void handleManualUpload(); }}>
                {manualBusy ? <span className="spinner" /> : <Icon name="upload" />} {manualBusy ? "Uploading…" : "Upload ZIP to server"}
              </button>
            </div>
          </div>

          <div className="card">
            <h2>What to include in the ZIP</h2>
            <div className="stack gap12" style={{ marginTop: 10 }}>
              <div className="setup-note">
                <Badge tone="info" dot={false}>1</Badge>
                <div>
                  <b>Easiest — CloudSave world</b><br />
                  Zip the world folder from <span className="mono">...\CloudSaves\&lt;world-id&gt;</span>. It contains:
                  <div className="codebox mt6">{`cluster.ini
Master.zip     (save/ + world overrides)
Caves.zip      (optional)`}</div>
                </div>
              </div>
              <div className="setup-note">
                <Badge tone="info" dot={false}>2</Badge>
                <div>
                  <b>Local / dedicated cluster folder</b><br />
                  Zip the <span className="mono">Cluster_*</span> folder (or its contents) with:
                  <div className="codebox mt6">{`cluster.ini
Master/save/...
Caves/save/...                 (optional)
Master/leveldataoverride.lua   (optional)
Master/modoverrides.lua        (optional)`}</div>
                </div>
              </div>
              <div className="setup-note">
                <Badge tone="info" dot={false}>3</Badge>
                <div><b>Saved-world download</b><br />A ZIP downloaded from Hosting (<span className="mono">world.json</span> + <span className="mono">Master/save</span>) can also be uploaded here.</div>
              </div>
              <div className="callout">
                <Icon name="alert" />
                <div>Do not upload only <span className="mono">client_save</span>, mods, logs, or an unzipped folder. Maximum upload is 300 MB; keep the app open until the progress card completes.</div>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}

function WireGuardPage(props: {
  peer: PeerConfigDto | null;
  peerError: string;
  loading: boolean;
  onRefreshPeer: () => void;
  wg: WgStatus | null;
  wgBusy: string;
  onRefreshWg: () => void;
  onStart: () => void;
  onStop: () => void;
  onSaveConfig: () => void;
  onCopyConfig: () => void;
  onInstallWireGuard: () => void;
  onLaunch: () => void;
  onCopyConnect: () => void;
  connectCmd: string;
}) {
  const { peer, peerError, loading, onRefreshPeer, wg, wgBusy, onRefreshWg, onStart, onStop, onSaveConfig, onCopyConfig, onInstallWireGuard, onLaunch, onCopyConnect, connectCmd } = props;
  const running = wg?.tunnelRunning ?? false;
  const installed = wg?.installed ?? false;
  return (
    <>
      <div className={`card wg-status-card`}>
        <div className="wg-orb"><Icon name="shield" size={25} /></div>
        <div style={{ flex: 1 }}>
          <div className="row wrap" style={{ gap: 8 }}>
            <h2>WireGuard tunnel</h2>
            <Badge tone={running ? "ok" : installed ? "warn" : "danger"}>{running ? "Up" : installed ? "Down" : "WireGuard not installed"}</Badge>
            {peer && <Badge tone="info">dsthost</Badge>}
          </div>
          <div className="muted small mt6">
            {running
              ? "Tunnel dsthost is active. DST can now reach 10.8.0.1 as a local address."
              : installed
                ? "Tunnel is not running. Start it below (Windows will ask for administrator approval)."
                : "WireGuard is not installed yet. This app can install it now (Windows will ask for administrator approval)."}
          </div>
        </div>
        <div className="row wrap" style={{ justifyContent: "flex-end" }}>
          {!installed && (
            <button type="button" className="btn primary" disabled={wgBusy === "install"} onClick={onInstallWireGuard}>
              {wgBusy === "install" ? <span className="spinner" /> : <Icon name="download" />} Install WireGuard
            </button>
          )}
          <button type="button" className="btn good" disabled={!installed || !peer || running || wgBusy !== ""} onClick={onStart}>
            {wgBusy === "start" ? <span className="spinner" /> : <Icon name="play" />} Start tunnel
          </button>
          <button type="button" className="btn danger" disabled={wgBusy !== "" || !installed} onClick={onStop}>
            {wgBusy === "stop" ? <span className="spinner" /> : <Icon name="stop" />} Stop tunnel
          </button>
          <button type="button" className="btn ghost" onClick={onRefreshWg}><Icon name="refresh" /></button>
        </div>
      </div>

      <div className="grid cols-2 mt14" style={{ gridTemplateColumns: "1.15fr .85fr" }}>
        <div className="card">
          <div className="card-head">
            <div>
              <h2>Your WireGuard config</h2>
              <div className="sub">Issued by the server admin for your account. Saved to <span className="mono">{wg?.configPath ?? "%LOCALAPPDATA%\\DSTHosting\\dsthost.conf"}</span>.</div>
            </div>
            <Badge tone={peer ? "ok" : "pending"}>{peer ? "Released" : "Locked"}</Badge>
          </div>
          {peerError && !peer && (
            <div className="callout">
              <Icon name="lock" />
              <div>
                <b>No config yet.</b> {peerError} The admin needs to approve your account and release a WireGuard peer in the panel.
                <div className="row mt10"><button type="button" className="btn ghost sm" disabled={loading} onClick={onRefreshPeer}>{loading ? <span className="spinner" /> : <Icon name="refresh" />} Check again</button></div>
              </div>
            </div>
          )}
          {peer ? (
            <>
              <div className="row between wrap" style={{ marginBottom: 10 }}>
                <div className="small muted">Peer <b style={{ color: "#dbe9fa" }}>{peer.name}</b> · address <span className="mono">{peer.address}</span></div>
                <div className="row gap6">
                  <button type="button" className="btn ghost sm" onClick={onSaveConfig}><Icon name="save" /> Save config</button>
                  <button type="button" className="btn ghost sm" onClick={onCopyConfig}><Icon name="copy" /> Copy</button>
                  <button type="button" className="btn ghost sm" disabled={loading} onClick={onRefreshPeer}><Icon name="refresh" /></button>
                </div>
              </div>
              <div className="codebox" style={{ maxHeight: 300, overflow: "auto", whiteSpace: "pre" }}>{peer.config}</div>
            </>
          ) : !peerError ? (
            <div className="row small muted"><span className="spinner" /> Fetching your WireGuard config…</div>
          ) : null}
        </div>

        <div className="stack">
          <div className="card">
            <h3>Connection details</h3>
            <KV k="Tunnel name" v={<span className="mono">dsthost</span>} />
            <KV k="WireGuard client" v={installed ? "Installed" : "Not installed"} />
            <KV k="Config file" v={wg?.configExists ? "Saved" : "Not saved"} />
            {peer && (
              <>
                <KV k="Allowed IPs" v={<span className="mono">{configValue(peer.config, "AllowedIPs") || "10.8.0.0/24"}</span>} />
                <KV k="Endpoint" v={<span className="mono">{configValue(peer.config, "Endpoint") || "—"}</span>} />
              </>
            )}
            <div className="callout info mt14">
              <Icon name="info" />
              <div>Start the tunnel, launch DST, choose <b>Play Offline</b> and run <span className="mono">{connectCmd}</span> in the console (<span className="kbd">~</span>).</div>
            </div>
            <div className="row wrap mt14">
              <button type="button" className="btn gold" onClick={onLaunch}><Icon name="play" /> Launch DST</button>
              <button type="button" className="btn ghost" onClick={onCopyConnect}><Icon name="copy" /> Copy c_connect</button>
            </div>
          </div>
          {!installed && (
            <div className="card">
              <h3>WireGuard for Windows</h3>
              <div className="sub mt6">The official WireGuard client is bundled and installed by this app. It keeps your config in <span className="mono">%LOCALAPPDATA%\DSTHosting\dsthost.conf</span>. After installation, return here and click Start tunnel.</div>
              <div className="row mt14"><button type="button" className="btn primary" disabled={wgBusy === "install"} onClick={onInstallWireGuard}>{wgBusy === "install" ? <span className="spinner" /> : <Icon name="download" />} Install WireGuard</button></div>
            </div>
          )}
        </div>
      </div>
    </>
  );
}

function AccountPage(props: {
  user: UserDto;
  serverUrl: string;
  health: HealthDto | null;
  peer: PeerConfigDto | null;
  peerError: string;
  wg: WgStatus | null;
  offlineMode: boolean;
  joinInfo: JoinInfoDto | null;
  modsFolder: string;
  passwordError: string;
  passwordBusy: boolean;
  onChangePassword: (current: string, next: string, confirm: string) => void;
  onSaveKleiId: (kleiId: string) => void;
  onSignOut: () => void;
}) {
  const { user, serverUrl, health, peer, peerError, wg, offlineMode, joinInfo, modsFolder, passwordError, passwordBusy, onChangePassword, onSaveKleiId, onSignOut } = props;
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [confirm, setConfirm] = useState("");
  const [kleiDraft, setKleiDraft] = useState(user.kleiId ?? "");
  const roleLabel = user.isOwner ? "Main mod" : user.role === "mod" ? "Mod" : "Player";
  return (
    <div className="split-even">
      <div className="stack">
        <div className="card">
          <div className="row gap16">
            <div className="avatar lg">{initialOf(user.username)}</div>
            <div>
              <h2 style={{ fontSize: 20 }}>{user.username}</h2>
              <div className="row gap6 mt6">
                <Badge tone="ok">Approved</Badge>
                <Badge tone="info">{roleLabel}</Badge>
              </div>
            </div>
          </div>
          <div className="divider" />
          <KV k="Server" v={<span className="mono">{serverUrl}</span>} />
          <KV k="Account created" v={formatDate(user.createdAt)} />
          <KV k="Approved" v={user.approvedAt ? formatDate(user.approvedAt) : "—"} />
          <div className="row mt14">
            <button type="button" className="btn ghost" onClick={onSignOut}><Icon name="logout" /> Sign out</button>
          </div>
        </div>

        <div className="card">
          <div className="card-head">
            <div>
              <h2>Approval &amp; access</h2>
              <div className="sub">Controlled by the server admin from the panel.</div>
            </div>
            <Badge tone="ok">Access active</Badge>
          </div>
          <KV k="Mod sync" v={<Badge tone="ok">Unlocked</Badge>} />
          <KV k="Server mode" v={<span style={{ textTransform: "capitalize" }}>{joinInfo?.mode ?? health?.mode ?? "—"}</span>} />
          {offlineMode ? (
            <>
              <KV
                k="WireGuard peer"
                v={peer
                  ? <span className="row gap6"><Badge tone="ok">Released</Badge> <span className="mono">{peer.address}</span></span>
                  : <span className="row gap6"><Badge tone="pending">Locked</Badge> <span className="tiny faint">{peerError || "Not assigned"}</span></span>}
              />
              <KV k="Tunnel" v={wg?.tunnelRunning ? <Badge tone="ok">Up</Badge> : <Badge tone="warn">Down</Badge>} />
            </>
          ) : (
            <>
              <KV k="Connection" v={<Badge tone="ok">Direct online</Badge>} />
              <KV k="Server password" v={joinInfo?.password ? <span className="mono">{joinInfo.password}</span> : <span className="tiny faint">Waiting for panel</span>} />
            </>
          )}
          <div className="callout info mt14">
            <Icon name="shield" />
            <div>
              {offlineMode
                ? "Your admin can revoke access at any time. Revoking removes your peer from wg0; existing configs stop working on the next handshake."
                : "Your admin can revoke access at any time. Revoked accounts can no longer see the server password or join the world."}
            </div>
          </div>
        </div>
      </div>

      <div className="stack">
        <div className="card">
          <div className="card-head">
            <div>
              <h2>Klei ID &amp; in-game admin</h2>
              <div className="sub">Mod accounts are written to the DST server adminlist automatically when this is set.</div>
            </div>
            {user.kleiId ? <Badge tone="ok">Set</Badge> : <Badge tone="warn">Not set</Badge>}
          </div>
          <div className="field">
            <label>Klei ID (KU_xxxxxxxx)</label>
            <input className="input mono" value={kleiDraft} onChange={(e) => setKleiDraft(e.target.value)} placeholder="KU_xxxxxxxx" />
          </div>
          <div className="row mt10">
            <button type="button" className="btn primary sm" onClick={() => onSaveKleiId(kleiDraft)}><Icon name="save" /> Save Klei ID</button>
            {user.kleiId && <button type="button" className="btn ghost sm" onClick={() => { setKleiDraft(""); onSaveKleiId(""); }}>Clear</button>}
          </div>
          <div className="tiny faint mt6">Find your KU_... ID in the DST server admin list or in-game console. This is required for Mod in-game commands.</div>
        </div>

        <div className="card">
          <div className="card-head">
            <div>
              <h2>Change password</h2>
              <div className="sub">Local account password only — no email recovery.</div>
            </div>
          </div>
          <form
            className="form-stack"
            onSubmit={(e) => { e.preventDefault(); onChangePassword(current, next, confirm); }}
          >
            <div className="field">
              <label>Current password</label>
              <input className="input" type="password" value={current} onChange={(e) => setCurrent(e.target.value)} autoComplete="current-password" />
            </div>
            <div className="field">
              <label>New password</label>
              <input className="input" type="password" value={next} onChange={(e) => setNext(e.target.value)} placeholder="At least 6 characters" autoComplete="new-password" />
            </div>
            <div className="field">
              <label>Confirm new password</label>
              <input className="input" type="password" value={confirm} onChange={(e) => setConfirm(e.target.value)} placeholder="Repeat new password" autoComplete="new-password" />
            </div>
            {passwordError && <div className="callout danger"><Icon name="alert" /><div>{passwordError}</div></div>}
            <div>
              <button type="submit" className="btn primary" disabled={passwordBusy}>
                {passwordBusy ? <span className="spinner" /> : <Icon name="key" />} Update password
              </button>
              <div className="tiny faint mt6">You&apos;ll be signed out and asked to sign in again with the new password.</div>
            </div>
          </form>
        </div>

        <div className="card">
          <h2>Application</h2>
          <div className="sub">Player app details.</div>
          <div className="mt10">
            <KV k="DST Hosting Player" v="v1.0.0" />
            <KV k="Server panel" v={health ? `v${health.version}` : "—"} />
            {offlineMode && <KV k="WireGuard tunnel name" v={<span className="mono">dsthost</span>} />}
            <KV k="Mods folder" v={<span className="mono mono-break">{modsFolder || "Not set"}</span>} />
          </div>
          <div className="callout info mt14">
            <Icon name="refresh" />
            <div>When the admin updates the server mods, open Mods and press Sync enabled mods again.</div>
          </div>
        </div>
      </div>
    </div>
  );
}

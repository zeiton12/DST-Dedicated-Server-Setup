using DSTHosting.Core;

namespace DSTHosting.Panel;

public sealed class PanelOptions
{
    public string Version { get; init; } = AppInfo.Version;
    public string DataDir { get; init; } = DefaultDataDir();
    public string ServerDir { get; init; } = "/opt/dst/server";
    public string KleiDir { get; init; } = "/home/dst/.klei/DoNotStarveTogether";
    public string ClusterName { get; init; } = "Cluster_1";
    public bool Mock { get; init; }
    public string WireGuardInterface { get; init; } = "wg0";
    public string WireGuardConfigFile { get; init; } = "/etc/wireguard/wg0.conf";
    public string WireGuardServerKeyFile { get; init; } = "/etc/dst-host/wg-server.key";
    public string WireGuardServerPubFile { get; init; } = "/etc/dst-host/wg-server.pub";
    public string WireGuardAddress { get; init; } = "10.8.0.1/24";
    public int WireGuardPort { get; init; } = 51820;
    public string PublicHost { get; init; } = string.Empty;
    public string PublicUrl { get; init; } = string.Empty;
    public string BootstrapAdminUser { get; init; } = string.Empty;
    public string BootstrapAdminPassword { get; init; } = string.Empty;
    public string SteamCmdPath { get; init; } = "steamcmd";
    public string DstServerUser { get; init; } = "dst";
    public string ClientAppPath { get; init; } = DefaultClientAppPath();

    public string ClusterDir => Path.Combine(KleiDir, ClusterName);
    public string MasterDir => Path.Combine(ClusterDir, "Master");
    public string CavesDir => Path.Combine(ClusterDir, "Caves");
    public string BackupDir => Path.Combine(DataDir, "backups");
    public string ModsDir => Path.Combine(DataDir, "mods");
    public string ModeFile => Path.Combine(DataDir, "mode");

    public static PanelOptions FromEnvironment()
    {
        static string Env(string name, string fallback) =>
            Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

        var dataDir = Env("DSTHOST_DATA_DIR", DefaultDataDir());
        var mockDefault = !OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DSTHOST_REAL") != "1";
        var mock = Env("DSTHOST_MOCK", mockDefault ? "1" : "0") is "1" or "true" or "True";
        var wgAddress = Env("DSTHOST_WG_ADDRESS", "10.8.0.1/24");
        if (!int.TryParse(Env("DSTHOST_WG_PORT", "51820"), out var wgPort)) wgPort = 51820;
        return new PanelOptions
        {
            Version = Env("DSTHOST_VERSION", AppInfo.Version),
            DataDir = dataDir,
            ServerDir = Env("DSTHOST_SERVER_DIR", "/opt/dst/server"),
            KleiDir = Env("DSTHOST_KLEI_DIR", "/home/dst/.klei/DoNotStarveTogether"),
            ClusterName = Validation.ValidateClusterName(Env("DSTHOST_CLUSTER_NAME", "Cluster_1")),
            Mock = mock,
            WireGuardInterface = Env("DSTHOST_WG_INTERFACE", "wg0"),
            WireGuardConfigFile = Env("DSTHOST_WG_CONFIG", "/etc/wireguard/wg0.conf"),
            WireGuardServerKeyFile = Path.Combine(dataDir, "wg-server.key"),
            WireGuardServerPubFile = Path.Combine(dataDir, "wg-server.pub"),
            WireGuardAddress = wgAddress,
            WireGuardPort = wgPort,
            PublicHost = Env("DSTHOST_PUBLIC_HOST", string.Empty),
            PublicUrl = Env("DSTHOST_PUBLIC_URL", string.Empty),
            BootstrapAdminUser = Env("DSTHOST_ADMIN_USER", string.Empty),
            BootstrapAdminPassword = Env("DSTHOST_ADMIN_PASSWORD", string.Empty),
            SteamCmdPath = Env("DSTHOST_STEAMCMD", "steamcmd"),
            DstServerUser = Env("DSTHOST_DST_USER", "dst"),
            ClientAppPath = Env("DSTHOST_CLIENT_APP", DefaultClientAppPath())
        };
    }

    public static string DefaultClientAppPath() =>
        OperatingSystem.IsLinux()
            ? "/opt/dst-host/client/DST-Hosting-Player.exe"
            : Path.Combine(DefaultDataDir(), "client", "DST-Hosting-Player.exe");

    private static string DefaultDataDir()
    {
        if (OperatingSystem.IsLinux()) return "/var/lib/dst-host";
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSTHost", "panel-data");
    }
}

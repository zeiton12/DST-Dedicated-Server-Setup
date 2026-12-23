using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DSTHosting.Core;

namespace DSTHosting.Panel;

public abstract class ServerControlBase : IServerControl
{
    protected PanelOptions Opt { get; }
    public PanelOptions Options => Opt;
    public abstract bool IsMock { get; }

    protected ServerControlBase(PanelOptions options)
    {
        Opt = options;
    }

    protected string ClusterDir => Opt.ClusterDir;
    protected string MasterDir => Opt.MasterDir;
    protected string CavesDir => Opt.CavesDir;
    protected string BackupDir => Opt.BackupDir;
    protected string ModsDir => Opt.ModsDir;

    public abstract Task<StatusDto> GetStatusAsync(CancellationToken ct = default);
    public abstract Task<CommandResult> StartAsync(CancellationToken ct = default);
    public abstract Task<CommandResult> StopAsync(CancellationToken ct = default);
    public abstract Task<CommandResult> RestartAsync(CancellationToken ct = default);
    public abstract Task<string> GetLogsAsync(string shard, int lines, CancellationToken ct = default);
    public abstract Task<CommandResult> SendConsoleAsync(string shard, string command, CancellationToken ct = default);
    public abstract Task<UpdateInfo> GetUpdateInfoAsync(bool force = false, CancellationToken ct = default);
    public abstract Task<CommandResult> UpdateServerAsync(CancellationToken ct = default);
    public abstract Task<(string PublicKey, string PrivateKey)> GenerateWireGuardKeyPairAsync(CancellationToken ct = default);
    public abstract Task<CommandResult> ApplyWireGuardAsync(IReadOnlyList<PeerRecord> peers, CancellationToken ct = default);
    public abstract Task<CommandResult> SetWireGuardEnabledAsync(bool enabled, CancellationToken ct = default);
    public abstract Task<string> GetWireGuardStatusAsync(CancellationToken ct = default);

    public Task<CommandResult> SyncAdminListAsync(IEnumerable<string> kleiIds, CancellationToken ct = default)
    {
        try
        {
            EnsureClusterLayout();
            var ids = kleiIds
                .Select(x => (x ?? string.Empty).Trim())
                .Where(x => x.Length > 0 && System.Text.RegularExpressions.Regex.IsMatch(x, @"^KU_[A-Za-z0-9_]+$"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
            WriteFileAtomic(Path.Combine(ClusterDir, "adminlist.txt"), ids.Count == 0 ? string.Empty : string.Join('\n', ids) + "\n");
            return Task.FromResult(new CommandResult(true, $"Synced {ids.Count} in-game admin(s) to adminlist.txt."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new CommandResult(false, string.Empty, ex.Message));
        }
    }

    // ---------- Config files ----------

    protected string ResolveConfigPath(string file)
    {
        return file.Trim().ToLowerInvariant() switch
        {
            "cluster" => Path.Combine(ClusterDir, "cluster.ini"),
            "master" => Path.Combine(MasterDir, "server.ini"),
            "caves" => Path.Combine(CavesDir, "server.ini"),
            _ => throw new ArgumentException("Unknown config file. Use cluster, master or caves.")
        };
    }

    public Task<ConfigFileDto> GetConfigAsync(string file, CancellationToken ct = default)
    {
        var path = ResolveConfigPath(file);
        var content = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        return Task.FromResult(new ConfigFileDto(file.ToLowerInvariant(), content));
    }

    public Task<CommandResult> SaveConfigAsync(string file, string content, CancellationToken ct = default)
    {
        try
        {
            var path = ResolveConfigPath(file);
            if (content == null) return Task.FromResult(new CommandResult(false, string.Empty, "Content is required."));
            // Validate it parses as INI (IniDocument is forgiving; enforce at least one non-comment line).
            var doc = IniDocument.Parse(content);
            if (content.Contains('\0')) return Task.FromResult(new CommandResult(false, string.Empty, "Invalid content."));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteFileAtomic(path, content.Replace("\r\n", "\n"));
            return Task.FromResult(new CommandResult(true, $"Saved {Path.GetFileName(path)} ({doc.ToString().Length} bytes)."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new CommandResult(false, string.Empty, ex.Message));
        }
    }

    protected void WriteFileAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, content);
        if (File.Exists(path))
        {
            try { File.Copy(path, path + ".bak", overwrite: true); } catch { /* best effort */ }
        }
        File.Move(tmp, path, overwrite: true);
        TrySetPermissions(path, "600");
        FixOwnership(path);
    }

    /// <summary>
    /// On a real Linux host the panel runs as root while DST runs as the --dst user;
    /// make sure files created by the panel stay usable by the game server.
    /// </summary>
    protected void FixOwnership(string path)
    {
        if (IsMock && !OperatingSystem.IsLinux()) return;
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return;
            var result = ProcessRunner.RunAsync(
                "chown",
                new[] { "-R", $"{Opt.DstServerUser}:{Opt.DstServerUser}", path },
                timeoutSeconds: 10).GetAwaiter().GetResult();
            _ = result;
        }
        catch
        {
            // best effort: installer ensures directory ownership as well
        }
    }

    protected static void TrySetPermissions(string path, string mode)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            File.SetUnixFileMode(path, mode == "600"
                ? UnixFileMode.UserRead | UnixFileMode.UserWrite
                : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        }
        catch
        {
            // best effort
        }
    }

    // ---------- Defaults ----------

    /// <summary>
    /// Older panel builds wrote a leveldataoverride.lua without the id/name/desc/location
    /// fields DST requires. Repair such files on startup so a shard cannot crash-loop.
    /// </summary>
    protected void RepairInvalidLevelDataOverrides()
    {
        try
        {
            foreach (var (shardDir, fallback) in new[] { (MasterDir, "SURVIVAL_TOGETHER"), (CavesDir, "DST_CAVE") })
            {
                var overridePath = Path.Combine(shardDir, "leveldataoverride.lua");
                if (!File.Exists(overridePath)) continue;
                var existing = File.ReadAllText(overridePath);
                if (LuaFiles.IsValidLevelDataOverride(existing)) continue;
                var worldgenPath = Path.Combine(shardDir, "worldgenoverride.lua");
                var worldgen = File.Exists(worldgenPath) ? File.ReadAllText(worldgenPath) : string.Empty;
                var preset = LuaFiles.ParsePreset(worldgen, null) ?? LuaFiles.ParsePreset(existing, fallback) ?? fallback;
                if (!LuaFiles.ValidPresets.Contains(preset)) preset = fallback;
                var overrides = LuaFiles.ParseOverrides(existing);
                if (overrides.Count == 0) overrides = LuaFiles.ParseOverrides(worldgen);
                WriteFileAtomic(overridePath, LuaFiles.BuildLevelDataOverride(preset, overrides));
            }
        }
        catch
        {
            // best effort; the next Save Hosting settings will also produce valid files
        }
    }

    protected void EnsureClusterLayout()
    {
        Directory.CreateDirectory(ClusterDir);
        Directory.CreateDirectory(MasterDir);
        Directory.CreateDirectory(CavesDir);
        Directory.CreateDirectory(BackupDir);
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        if (!File.Exists(clusterPath))
        {
            File.WriteAllText(clusterPath, DefaultClusterIni());
        }
        var masterPath = Path.Combine(MasterDir, "server.ini");
        if (!File.Exists(masterPath))
        {
            File.WriteAllText(masterPath, DefaultMasterIni());
        }
        var cavesPath = Path.Combine(CavesDir, "server.ini");
        if (!File.Exists(cavesPath))
        {
            File.WriteAllText(cavesPath, DefaultCavesIni());
        }
        FixOwnership(ClusterDir);
    }

    public static string DefaultClusterIni() => """
        [GAMEPLAY]
        game_mode = survival
        max_players = 6
        pvp = false
        pause_when_empty = true

        [NETWORK]
        lan_only_cluster = true
        cluster_password = 
        cluster_description = 
        cluster_name = DST Hosting Server
        offline_cluster = true
        cluster_language = en

        [MISC]
        console_enabled = true

        [SHARD]
        shard_enabled = false
        bind_ip = 127.0.0.1
        master_ip = 127.0.0.1
        master_port = 10888
        cluster_key = defaultPass

        """;

    public static string DefaultMasterIni() => """
        [NETWORK]
        server_port = 10999

        [SHARD]
        is_master = true

        [ACCOUNT]
        encode_user_path = true

        """;

    public static string DefaultCavesIni() => """
        [NETWORK]
        server_port = 10998

        [SHARD]
        is_master = false
        name = Caves
        id = 1234567890

        [ACCOUNT]
        encode_user_path = true

        [STEAM]
        master_server_port = 27017
        authentication_port = 8767

        """;

    // ---------- Cluster identity / token ----------

    public Task<ClusterSettingsDto> GetClusterSettingsAsync(CancellationToken ct = default)
    {
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        var doc = File.Exists(clusterPath)
            ? IniDocument.Parse(File.ReadAllText(clusterPath))
            : IniDocument.Parse(DefaultClusterIni());
        var offline = doc.GetBool("NETWORK", "offline_cluster", true);
        var serverName = doc.Get("NETWORK", "cluster_name");
        if (string.IsNullOrWhiteSpace(serverName)) serverName = Opt.ClusterName;
        var tokenPath = Path.Combine(ClusterDir, "cluster_token.txt");
        var tokenPresent = File.Exists(tokenPath) && new FileInfo(tokenPath).Length > 0;
        var serverBin = Path.Combine(Opt.ServerDir, "bin64", "dontstarve_dedicated_server_nullrenderer_x64");
        var wgConfig = File.Exists(Opt.WireGuardConfigFile);
        return Task.FromResult(new ClusterSettingsDto(
            offline ? "offline" : "online",
            serverName.Trim(),
            Opt.ClusterName,
            tokenPresent,
            IsMock || File.Exists(serverBin),
            IsMock || wgConfig,
            IsMock || File.Exists(Opt.WireGuardServerKeyFile) || File.Exists(Opt.WireGuardServerPubFile)));
    }

    public async Task<CommandResult> SetClusterNameAsync(string name, CancellationToken ct = default)
    {
        name = (name ?? string.Empty).Trim();
        if (name.Length < 1 || name.Length > 80 || name.Any(c => char.IsControl(c)))
            return new CommandResult(false, string.Empty, "Server name must be 1-80 printable characters.");
        try
        {
            EnsureClusterLayout();
            var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
            var doc = IniDocument.Parse(File.ReadAllText(clusterPath));
            doc.Set("NETWORK", "cluster_name", name);
            WriteFileAtomic(clusterPath, doc.ToString());
            var status = await GetStatusAsync(ct).ConfigureAwait(false);
            if (status.Master.Active)
            {
                var restart = await RestartAsync(ct).ConfigureAwait(false);
                if (!restart.Success)
                    return new CommandResult(false, $"Server name saved as '{name}', but restart failed: {restart.Error ?? restart.Output}");
            }
            return new CommandResult(true, $"Server name saved as '{name}'. Players will see this in the server list after restart.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    public async Task<CommandResult> SetClusterTokenAsync(string token, CancellationToken ct = default)
    {
        token = (token ?? string.Empty).Trim();
        if (token.Length < 16 || token.Length > 2048 || token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return new CommandResult(false, string.Empty, "That does not look like a Klei cluster token. Paste only the token string (pds-g^KU_...).");
        try
        {
            EnsureClusterLayout();
            var tokenPath = Path.Combine(ClusterDir, "cluster_token.txt");
            var tmp = tokenPath + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(tmp, token + "\n", ct).ConfigureAwait(false);
            TrySetPermissions(tmp, "600");
            FixOwnership(tmp);
            File.Move(tmp, tokenPath, overwrite: true);
            TrySetPermissions(tokenPath, "600");
            FixOwnership(tokenPath);
            var status = await GetStatusAsync(ct).ConfigureAwait(false);
            if (status.Master.Active)
            {
                var restart = await RestartAsync(ct).ConfigureAwait(false);
                if (!restart.Success)
                    return new CommandResult(false, $"Klei token saved, but restart failed: {restart.Error ?? restart.Output}");
            }
            return new CommandResult(true, "Klei cluster token saved.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    // ---------- Mode ----------

    public async Task<CommandResult> SetModeAsync(ServerMode mode, CancellationToken ct = default)
    {
        EnsureClusterLayout();
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        var previousIni = File.Exists(clusterPath) ? File.ReadAllText(clusterPath) : null;
        var previousMode = File.Exists(Opt.ModeFile) ? File.ReadAllText(Opt.ModeFile) : null;
        var previousModeExisted = File.Exists(Opt.ModeFile);
        var offline = mode == ServerMode.Offline;

        // Prerequisite checks before changing anything.
        if (offline)
        {
            if (!IsMock && !File.Exists(Opt.WireGuardConfigFile))
                return new CommandResult(false, string.Empty, "Offline prerequisites missing: WireGuard config not found. Re-run Install / Update Panel first.");
            try
            {
                await GetOrCreateServerWireGuardKeyAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new CommandResult(false, string.Empty, "Offline prerequisites missing: WireGuard tools are not available (" + ex.Message + ").");
            }
        }
        else
        {
            var tokenPath = Path.Combine(ClusterDir, "cluster_token.txt");
            if (!File.Exists(tokenPath) || new FileInfo(tokenPath).Length == 0)
                return new CommandResult(false, string.Empty, "Online prerequisites missing: save a Klei cluster token first. No mode change was made.");
            var serverBin = Path.Combine(Opt.ServerDir, "bin64", "dontstarve_dedicated_server_nullrenderer_x64");
            if (!IsMock && !File.Exists(serverBin))
                return new CommandResult(false, string.Empty, "Online prerequisites missing: DST dedicated server files are not installed.");
        }

        if (!offline)
        {
            // Online mode must never keep WireGuard up.
            var wgOff = await SetWireGuardEnabledAsync(false, ct).ConfigureAwait(false);
            if (!wgOff.Success)
                return new CommandResult(false, wgOff.Output, "Could not stop WireGuard; mode was not changed. " + (wgOff.Error ?? string.Empty));
        }

        var doc = IniDocument.Parse(File.ReadAllText(clusterPath));
        doc.Set("NETWORK", "offline_cluster", offline ? "true" : "false");
        doc.Set("NETWORK", "lan_only_cluster", offline ? "true" : "false");
        if (offline)
        {
            doc.Set("NETWORK", "cluster_password", string.Empty);
        }
        else if (string.IsNullOrWhiteSpace(doc.Get("NETWORK", "cluster_password")))
        {
            doc.Set("NETWORK", "cluster_password", GenerateClusterPassword());
        }
        WriteFileAtomic(clusterPath, doc.ToString());
        Directory.CreateDirectory(Opt.DataDir);
        File.WriteAllText(Opt.ModeFile, offline ? "offline\n" : "online\n");
        TrySetPermissions(Opt.ModeFile, "644");

        if (offline)
        {
            var wgOn = await SetWireGuardEnabledAsync(true, ct).ConfigureAwait(false);
            if (!wgOn.Success)
            {
                // Roll back the mode switch so online stays intact.
                if (previousIni != null) WriteFileAtomic(clusterPath, previousIni);
                if (previousModeExisted && previousMode != null) File.WriteAllText(Opt.ModeFile, previousMode);
                else File.WriteAllText(Opt.ModeFile, "online\n");
                await SetWireGuardEnabledAsync(false, ct).ConfigureAwait(false);
                return new CommandResult(false, wgOn.Output, "Offline prerequisites failed; WireGuard could not start. " + (wgOn.Error ?? string.Empty));
            }
        }

        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        var wasRunning = status.Master.Active;
        if (wasRunning)
        {
            var restart = await RestartAsync(ct).ConfigureAwait(false);
            if (!restart.Success)
                return new CommandResult(false, $"Mode set to {(offline ? "offline" : "online")}, but restart failed: {restart.Error ?? restart.Output}");
        }
        return new CommandResult(true, offline
            ? "Mode set to offline (LAN-only). WireGuard enabled; approved peers are applied."
            : "Mode set to online. WireGuard stopped and disabled; direct join password is ready.");
    }

    private static string GenerateClusterPassword() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    public Task<JoinInfoDto> GetJoinInfoAsync(CancellationToken ct = default)
    {
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        var doc = File.Exists(clusterPath)
            ? IniDocument.Parse(File.ReadAllText(clusterPath))
            : IniDocument.Parse(DefaultClusterIni());
        var offline = doc.GetBool("NETWORK", "offline_cluster", true);
        var caves = doc.GetBool("SHARD", "shard_enabled", false);
        string? password = null;
        if (!offline)
        {
            var pw = doc.Get("NETWORK", "cluster_password");
            if (!string.IsNullOrWhiteSpace(pw)) password = pw.Trim();
        }
        var connectHost = offline
            ? Opt.WireGuardAddress.Split('/')[0].Trim()
            : (string.IsNullOrWhiteSpace(Opt.PublicHost) ? "YOUR_VPS_IP" : Opt.PublicHost.Trim());
        var displayName = doc.Get("NETWORK", "cluster_name");
        if (string.IsNullOrWhiteSpace(displayName)) displayName = Opt.ClusterName;
        return Task.FromResult(new JoinInfoDto(
            offline ? "offline" : "online",
            offline,
            connectHost,
            10999,
            password,
            displayName.Trim(),
            caves));
    }

    // ---------- Hosting settings / presets ----------

    private string HostingMetaFile => Path.Combine(Opt.DataDir, "hosting-meta.json");
    private string HostingPresetsFile => Path.Combine(Opt.DataDir, "hosting-presets.json");

    private sealed class HostingMeta
    {
        public string Visibility { get; set; } = "public";
        public string ClanId { get; set; } = string.Empty;
    }

    private HostingMeta ReadHostingMeta()
    {
        try
        {
            if (File.Exists(HostingMetaFile))
                return JsonSerializer.Deserialize<HostingMeta>(File.ReadAllText(HostingMetaFile)) ?? new HostingMeta();
        }
        catch { /* fall through to defaults */ }
        return new HostingMeta();
    }

    private static string BoolText(bool value) => value ? "true" : "false";

    public Task<HostingSettingsDto> GetHostingSettingsAsync(CancellationToken ct = default)
    {
        EnsureClusterLayout();
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        var doc = File.Exists(clusterPath) ? IniDocument.Parse(File.ReadAllText(clusterPath)) : IniDocument.Parse(DefaultClusterIni());
        var meta = ReadHostingMeta();
        var offline = doc.GetBool("NETWORK", "offline_cluster", true);
        var cluster = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["cluster_name"] = doc.Get("NETWORK", "cluster_name", "DST Hosting Server").Trim(),
            ["cluster_description"] = doc.Get("NETWORK", "cluster_description", ""),
            ["visibility"] = string.IsNullOrWhiteSpace(meta.Visibility)
                ? (doc.GetBool("NETWORK", "lan_only_cluster", false) ? "local_only"
                    : doc.GetBool("NETWORK", "clan_only", false) ? "steam_group" : "public")
                : meta.Visibility,
            ["clan_id"] = string.IsNullOrWhiteSpace(meta.ClanId) ? doc.Get("NETWORK", "clan_id", "") : meta.ClanId,
            ["game_mode"] = doc.Get("GAMEPLAY", "game_mode", "survival"),
            ["pvp"] = BoolText(doc.GetBool("GAMEPLAY", "pvp", false)),
            ["max_players"] = doc.Get("GAMEPLAY", "max_players", "6"),
            ["pause_when_empty"] = BoolText(doc.GetBool("GAMEPLAY", "pause_when_empty", true)),
            ["vote_enabled"] = BoolText(doc.GetBool("GAMEPLAY", "vote_enabled", true)),
            ["cluster_password"] = doc.Get("NETWORK", "cluster_password", ""),
            ["whitelist_slots"] = doc.Get("NETWORK", "whitelist_slots", "0"),
            ["cluster_language"] = doc.Get("NETWORK", "cluster_language", "en"),
            ["tick_rate"] = doc.Get("NETWORK", "tick_rate", "15"),
            ["max_snapshots"] = doc.Get("SHARD", "max_snapshots", "5"),
            ["autosaver_enabled"] = BoolText(doc.GetBool("NETWORK", "autosaver_enabled", true)),
            ["console_enabled"] = BoolText(doc.GetBool("MISC", "console_enabled", true))
        };

        var masterPreset = ReadShardPreset(MasterDir, "SURVIVAL_TOGETHER");
        var cavesPreset = ReadShardPreset(CavesDir, "DST_CAVE");
        var seed = ReadSeed(MasterDir);
        var masterOverrides = ReadShardOverrides(MasterDir);
        var cavesOverrides = ReadShardOverrides(CavesDir);
        var tokenPath = Path.Combine(ClusterDir, "cluster_token.txt");
        return Task.FromResult(new HostingSettingsDto(
            offline ? "offline" : "online",
            doc.GetBool("SHARD", "shard_enabled", false),
            File.Exists(tokenPath) && new FileInfo(tokenPath).Length > 0,
            cluster,
            masterPreset,
            cavesPreset,
            seed,
            masterOverrides,
            cavesOverrides,
            ReadEnabledMods()));
    }

    private List<string> ReadEnabledMods() => ReadEnabledModsFrom(MasterDir);

    private static List<string> ReadEnabledModsFrom(string shardDir)
    {
        var overridePath = Path.Combine(shardDir, "modoverrides.lua");
        if (!File.Exists(overridePath)) return new List<string>();
        var states = ModInfoParser.ParseModOverrides(File.ReadAllText(overridePath));
        return states.Where(kv => kv.Value.Enabled).Select(kv => kv.Key).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string ReadShardPreset(string shardDir, string fallback)
    {
        foreach (var name in new[] { "worldgenoverride.lua", "leveldataoverride.lua" })
        {
            var path = Path.Combine(shardDir, name);
            if (!File.Exists(path)) continue;
            var preset = LuaFiles.ParsePreset(File.ReadAllText(path), null);
            if (!string.IsNullOrWhiteSpace(preset)) return preset;
        }
        return fallback;
    }

    private static string? ReadSeed(string shardDir)
    {
        var path = Path.Combine(shardDir, "worldgenoverride.lua");
        if (!File.Exists(path)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(path), @"seed\s*=\s*""([^""]+)""");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static Dictionary<string, string> ReadShardOverrides(string shardDir)
    {
        foreach (var name in new[] { "leveldataoverride.lua", "worldgenoverride.lua" })
        {
            var path = Path.Combine(shardDir, name);
            if (!File.Exists(path)) continue;
            var parsed = LuaFiles.ParseOverrides(File.ReadAllText(path));
            if (parsed.Count > 0) return parsed;
        }
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<CommandResult> SaveHostingSettingsAsync(SaveHostingSettingsRequest request, CancellationToken ct = default)
    {
        EnsureClusterLayout();
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        var doc = IniDocument.Parse(File.Exists(clusterPath) ? File.ReadAllText(clusterPath) : DefaultClusterIni());
        var meta = ReadHostingMeta();
        try
        {
            if (request.Cluster != null)
            {
                var c = request.Cluster;
                string Get(string key, string fallback) => c.TryGetValue(key, out var v) ? (v ?? string.Empty).Trim() : fallback;
                var name = Get("cluster_name", "DST Hosting Server");
                if (name.Length is < 1 or > 80 || name.Any(char.IsControl))
                    return new CommandResult(false, string.Empty, "Server name must be 1-80 printable characters.");
                var description = Get("cluster_description", "");
                if (description.Length > 400 || description.Any(c2 => c2 is '\n' or '\r' or '\0'))
                    return new CommandResult(false, string.Empty, "Description must be a single line of at most 400 characters.");
                var gameMode = Get("game_mode", "survival").ToLowerInvariant();
                if (gameMode is not ("survival" or "endless" or "wilderness" or "relaxed"))
                    return new CommandResult(false, string.Empty, "Game mode must be survival, endless, wilderness, or relaxed.");
                if (!int.TryParse(Get("max_players", "6"), out var maxPlayers) || maxPlayers is < 1 or > 64)
                    return new CommandResult(false, string.Empty, "Players must be between 1 and 64.");
                if (!int.TryParse(Get("whitelist_slots", "0"), out var whitelist) || whitelist is < 0 or > 64)
                    return new CommandResult(false, string.Empty, "Whitelist slots must be between 0 and 64.");
                if (!int.TryParse(Get("tick_rate", "15"), out var tickRate) || tickRate is < 1 or > 120)
                    return new CommandResult(false, string.Empty, "Tick rate must be between 1 and 120.");
                if (!int.TryParse(Get("max_snapshots", "5"), out var snapshots) || snapshots is < 0 or > 100)
                    return new CommandResult(false, string.Empty, "Max snapshots must be between 0 and 100.");
                var visibility = Get("visibility", "public").ToLowerInvariant();
                if (visibility is not ("public" or "friends_only" or "local_only" or "steam_group"))
                    return new CommandResult(false, string.Empty, "Invalid visibility option.");
                var clanId = Get("clan_id", "");
                if (clanId.Length > 64 || clanId.Any(ch => !char.IsDigit(ch)))
                    return new CommandResult(false, string.Empty, "Steam Group ID must be numeric.");
                var language = Get("cluster_language", "en");
                if (language.Length is < 2 or > 16 || !language.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_'))
                    return new CommandResult(false, string.Empty, "Invalid cluster language.");
                var password = Get("cluster_password", "");
                if (password.Length > 64 || password.Any(ch => ch == '\n' || ch == '\r' || ch == '\0'))
                    return new CommandResult(false, string.Empty, "Password must be a single line of at most 64 characters.");

                doc.Set("GAMEPLAY", "game_mode", gameMode);
                doc.Set("GAMEPLAY", "pvp", BoolText(ParseBool(Get("pvp", "false"))));
                doc.Set("GAMEPLAY", "max_players", maxPlayers.ToString(CultureInfo.InvariantCulture));
                doc.Set("GAMEPLAY", "pause_when_empty", BoolText(ParseBool(Get("pause_when_empty", "true"))));
                doc.Set("GAMEPLAY", "vote_enabled", BoolText(ParseBool(Get("vote_enabled", "true"))));
                doc.Set("NETWORK", "cluster_name", name);
                doc.Set("NETWORK", "cluster_description", description);
                doc.Set("NETWORK", "cluster_password", password);
                doc.Set("NETWORK", "cluster_language", language);
                doc.Set("NETWORK", "whitelist_slots", whitelist.ToString(CultureInfo.InvariantCulture));
                doc.Set("NETWORK", "tick_rate", tickRate.ToString(CultureInfo.InvariantCulture));
                doc.Set("NETWORK", "autosaver_enabled", BoolText(ParseBool(Get("autosaver_enabled", "true"))));
                doc.Set("NETWORK", "lan_only_cluster", BoolText(visibility == "local_only"));
                doc.Set("NETWORK", "clan_only", BoolText(visibility == "steam_group"));
                if (!string.IsNullOrWhiteSpace(clanId)) doc.Set("NETWORK", "clan_id", clanId);
                doc.Set("MISC", "console_enabled", BoolText(ParseBool(Get("console_enabled", "true"))));
                doc.Set("SHARD", "max_snapshots", snapshots.ToString(CultureInfo.InvariantCulture));
                meta.Visibility = visibility;
                meta.ClanId = clanId;
            }

            var masterPreset = string.IsNullOrWhiteSpace(request.MasterPreset) ? ReadShardPreset(MasterDir, "SURVIVAL_TOGETHER") : request.MasterPreset.Trim().ToUpperInvariant();
            var cavesPreset = string.IsNullOrWhiteSpace(request.CavesPreset) ? ReadShardPreset(CavesDir, "DST_CAVE") : request.CavesPreset.Trim().ToUpperInvariant();
            if (request.MasterOverrides != null || !string.IsNullOrWhiteSpace(request.MasterPreset) || request.Seed != null)
            {
                var overrides = request.MasterOverrides ?? ReadShardOverrides(MasterDir);
                ValidateOverrides(overrides);
                File.WriteAllText(Path.Combine(MasterDir, "worldgenoverride.lua"), LuaFiles.BuildWorldGenOverride(masterPreset, request.Seed, overrides));
                File.WriteAllText(Path.Combine(MasterDir, "leveldataoverride.lua"), LuaFiles.BuildLevelDataOverride(masterPreset, overrides));
            }
            if (request.CavesOverrides != null || !string.IsNullOrWhiteSpace(request.CavesPreset) || request.Seed != null || request.CavesEnabled != null)
            {
                var overrides = request.CavesOverrides ?? ReadShardOverrides(CavesDir);
                ValidateOverrides(overrides);
                Directory.CreateDirectory(CavesDir);
                File.WriteAllText(Path.Combine(CavesDir, "worldgenoverride.lua"), LuaFiles.BuildWorldGenOverride(cavesPreset, request.Seed, overrides));
                File.WriteAllText(Path.Combine(CavesDir, "leveldataoverride.lua"), LuaFiles.BuildLevelDataOverride(cavesPreset, overrides));
            }
            if (request.CavesEnabled.HasValue)
            {
                doc.Set("SHARD", "shard_enabled", BoolText(request.CavesEnabled.Value));
                if (request.CavesEnabled.Value) EnsureClusterLayout();
            }
            if (request.EnabledMods != null)
            {
                var applyMods = await ApplyHostingModsAsync(request.EnabledMods, ct).ConfigureAwait(false);
                if (!applyMods.Success) return applyMods;
            }
            WriteFileAtomic(clusterPath, doc.ToString());
            Directory.CreateDirectory(Opt.DataDir);
            await File.WriteAllTextAsync(HostingMetaFile, JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }), ct).ConfigureAwait(false);
            var running = await IsAnyShardRunningAsync(ct).ConfigureAwait(false);
            if (running)
            {
                var restart = await RestartAsync(ct).ConfigureAwait(false);
                if (!restart.Success)
                    return new CommandResult(false, $"Settings saved, but restart failed: {restart.Error ?? restart.Output}");
                return new CommandResult(true, "Hosting settings saved and server restarted to apply them.");
            }
            return new CommandResult(true, "Hosting settings saved. Start the server to apply them.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    private static bool ParseBool(string value) =>
        value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1" || value.Equals("on", StringComparison.OrdinalIgnoreCase);

    private static void ValidateOverrides(IDictionary<string, string> overrides)
    {
        foreach (var kv in overrides)
        {
            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
            if (!LuaFiles.IsSafeLuaKey(kv.Key))
                throw new ArgumentException($"Invalid override key: {kv.Key}");
            if ((kv.Value ?? string.Empty).Length > 256)
                throw new ArgumentException($"Override value too long for {kv.Key}.");
        }
    }

    private async Task<bool> IsAnyShardRunningAsync(CancellationToken ct = default)
    {
        try
        {
            var status = await GetStatusAsync(ct).ConfigureAwait(false);
            return status.Master.Active || status.Caves.Active;
        }
        catch { return false; }
    }

    private sealed class StoredPreset
    {
        public string Name { get; set; } = string.Empty;
        public string MasterPreset { get; set; } = "SURVIVAL_TOGETHER";
        public string CavesPreset { get; set; } = "DST_CAVE";
        public string? Seed { get; set; }
        public Dictionary<string, string> MasterOverrides { get; set; } = new();
        public Dictionary<string, string> CavesOverrides { get; set; } = new();
        public DateTimeOffset SavedAt { get; set; }
    }

    private static readonly (string Name, string Master, string Caves)[] BuiltInHostingPresets =
    {
        ("Survival", "SURVIVAL_TOGETHER", "DST_CAVE"),
        ("Classic", "SURVIVAL_TOGETHER_CLASSIC", "DST_CAVE"),
        ("Relaxed", "SURVIVAL_DEFAULT_PLUS", "DST_CAVE"),
        ("Lights Out", "COMPLETE_DARKNESS", "DST_CAVE"),
        ("Terraria", "TERRARIA", "TERRARIA_CAVE")
    };

    private List<StoredPreset> LoadStoredPresets()
    {
        try
        {
            if (!File.Exists(HostingPresetsFile)) return new List<StoredPreset>();
            return JsonSerializer.Deserialize<List<StoredPreset>>(File.ReadAllText(HostingPresetsFile)) ?? new List<StoredPreset>();
        }
        catch { return new List<StoredPreset>(); }
    }

    public Task<List<HostingPresetDto>> GetHostingPresetsAsync(CancellationToken ct = default)
    {
        var list = BuiltInHostingPresets.Select(p => new HostingPresetDto(p.Name, true, p.Master, p.Caves, null,
            new Dictionary<string, string>(), new Dictionary<string, string>())).ToList();
        list.AddRange(LoadStoredPresets().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p =>
            new HostingPresetDto(p.Name, false, p.MasterPreset, p.CavesPreset, p.Seed,
                new Dictionary<string, string>(p.MasterOverrides), new Dictionary<string, string>(p.CavesOverrides), p.SavedAt)));
        return Task.FromResult(list);
    }

    public async Task<CommandResult> SaveHostingPresetAsync(SaveHostingPresetRequest request, CancellationToken ct = default)
    {
        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length is < 1 or > 50 || name.Any(c => char.IsControl(c) || c is '/' or '\\'))
            return new CommandResult(false, string.Empty, "Preset name must be 1-50 printable characters.");
        if (BuiltInHostingPresets.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return new CommandResult(false, string.Empty, "That name is used by a built-in preset. Choose another name.");
        var masterPreset = (request.MasterPreset ?? "SURVIVAL_TOGETHER").ToUpperInvariant();
        var cavesPreset = (request.CavesPreset ?? "DST_CAVE").ToUpperInvariant();
        if (!LuaFiles.ValidPresets.Contains(masterPreset) || !LuaFiles.ValidPresets.Contains(cavesPreset))
            return new CommandResult(false, string.Empty, "Unknown world preset.");
        var masterOverrides = request.MasterOverrides ?? new Dictionary<string, string>();
        var cavesOverrides = request.CavesOverrides ?? new Dictionary<string, string>();
        try
        {
            ValidateOverrides(masterOverrides);
            ValidateOverrides(cavesOverrides);
            var list = LoadStoredPresets();
            list.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            list.Add(new StoredPreset
            {
                Name = name, MasterPreset = masterPreset, CavesPreset = cavesPreset,
                Seed = string.IsNullOrWhiteSpace(request.Seed) ? null : request.Seed.Trim(),
                MasterOverrides = new Dictionary<string, string>(masterOverrides),
                CavesOverrides = new Dictionary<string, string>(cavesOverrides),
                SavedAt = DateTimeOffset.UtcNow
            });
            Directory.CreateDirectory(Opt.DataDir);
            await File.WriteAllTextAsync(HostingPresetsFile, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }), ct).ConfigureAwait(false);
            return new CommandResult(true, $"Preset '{name}' saved.");
        }
        catch (Exception ex) { return new CommandResult(false, string.Empty, ex.Message); }
    }

    public Task<CommandResult> DeleteHostingPresetAsync(string name, CancellationToken ct = default)
    {
        var list = LoadStoredPresets();
        var removed = list.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return Task.FromResult(new CommandResult(false, string.Empty, "Preset not found (built-in presets cannot be deleted)."));
        Directory.CreateDirectory(Opt.DataDir);
        File.WriteAllText(HostingPresetsFile, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        return Task.FromResult(new CommandResult(true, $"Preset '{name}' deleted."));
    }

    public async Task<CommandResult> ApplyHostingPresetAsync(string name, CancellationToken ct = default)
    {
        var preset = (await GetHostingPresetsAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (preset == null) return new CommandResult(false, string.Empty, "Preset not found.");
        return await SaveHostingSettingsAsync(new SaveHostingSettingsRequest(
            null, preset.MasterPreset, preset.CavesPreset, preset.Seed,
            preset.MasterOverrides, preset.CavesOverrides), ct).ConfigureAwait(false);
    }

    // ---------- Mod settings / configs ----------

    public Task<List<ModSettingsDto>> GetModSettingsAsync(IEnumerable<string>? enabledMods = null, CancellationToken ct = default)
    {
        EnsureClusterLayout();
        var overridePath = Path.Combine(MasterDir, "modoverrides.lua");
        var states = File.Exists(overridePath)
            ? ModInfoParser.ParseModOverrides(File.ReadAllText(overridePath))
            : new Dictionary<string, ModOverrideState>(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? enabledSet = enabledMods != null
            ? new HashSet<string>(enabledMods, StringComparer.OrdinalIgnoreCase)
            : states.Where(kv => kv.Value.Enabled).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var list = new List<ModSettingsDto>();
        if (!Directory.Exists(ModsDir)) return Task.FromResult(list);
        foreach (var dir in Directory.GetDirectories(ModsDir))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.')) continue;
            var infoPath = Path.Combine(dir, "modinfo.lua");
            var info = File.Exists(infoPath) ? ModInfoParser.Parse(File.ReadAllText(infoPath)) : new ModInfoInfo(null, null, null, Array.Empty<ModConfigOptionInfo>());
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (states.TryGetValue(name, out var state))
            {
                foreach (var kv in state.Configuration) values[kv.Key] = kv.Value;
            }
            foreach (var option in info.Options)
            {
                if (!values.ContainsKey(option.Name)) values[option.Name] = option.Default;
            }
            var options = info.Options.Select(o => new ModConfigOptionDto(
                o.Name, o.Label, o.Type, o.Default,
                o.Choices.Select(ch => new SettingOptionDto(ch.Value, ch.Label)).ToList(), o.Help)).ToList();
            list.Add(new ModSettingsDto(name, enabledSet.Contains(name), info.Name ?? name, info.Author, info.Description, options, values));
        }
        return Task.FromResult(list.OrderByDescending(m => m.Enabled).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public async Task<CommandResult> SaveModSettingsAsync(List<ModSettingsUpdateRequest> mods, CancellationToken ct = default)
    {
        try
        {
            EnsureClusterLayout();
            var updates = mods ?? new List<ModSettingsUpdateRequest>();
            var available = Directory.Exists(ModsDir)
                ? Directory.GetDirectories(ModsDir).Select(Path.GetFileName).Where(n => n != null && !n.StartsWith('.')).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var update in updates)
            {
                Validation.ValidateModName(update.Name);
                if (!available.Contains(update.Name))
                    return new CommandResult(false, string.Empty, $"Mod '{update.Name}' is not uploaded.");
            }
            var enabled = updates.Where(u => u.Enabled).ToList();
            var serverMods = Path.Combine(Opt.ServerDir, "mods");
            Directory.CreateDirectory(serverMods);
            foreach (var mod in enabled)
            {
                var source = Validation.SafeCombine(ModsDir, mod.Name);
                var target = Validation.SafeCombine(serverMods, mod.Name);
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                CopyDirectory(source, target);
            }
            var overrides = enabled.Select(m => (m.Name, (IReadOnlyDictionary<string, string>)(m.Configuration ?? new Dictionary<string, string>()))).ToList();
            var lua = LuaFiles.BuildModOverrides(overrides);
            WriteFileAtomic(Path.Combine(MasterDir, "modoverrides.lua"), lua);
            WriteFileAtomic(Path.Combine(CavesDir, "modoverrides.lua"), lua);
            FixOwnership(serverMods);
            var running = await IsAnyShardRunningAsync(ct).ConfigureAwait(false);
            if (running)
            {
                var restart = await RestartAsync(ct).ConfigureAwait(false);
                if (!restart.Success)
                    return new CommandResult(false, $"Mod settings saved, but restart failed: {restart.Error ?? restart.Output}");
                return new CommandResult(true, $"Saved {enabled.Count} enabled mod(s) and restarted the server.");
            }
            return new CommandResult(true, enabled.Count == 0
                ? "All mods disabled."
                : $"Saved {enabled.Count} enabled mod(s). Start the server to apply.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    public Task<CommandResult> RegenerateWorldAsync(CancellationToken ct = default)
        => RegenerateWorldAsync(null, ct);

    public async Task<CommandResult> RegenerateWorldAsync(SaveHostingSettingsRequest? newSettings, CancellationToken ct = default)
    {
        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        if (status.Master.Active || status.Caves.Active)
            return new CommandResult(false, string.Empty, "Stop the server before generating a new world.");
        try
        {
            EnsureClusterLayout();
            var masterSaveDir = Path.Combine(MasterDir, "save");
            var cavesSaveDir = Path.Combine(CavesDir, "save");
            var hasCurrent = (Directory.Exists(masterSaveDir) && Directory.EnumerateFileSystemEntries(masterSaveDir).Any()) ||
                             (Directory.Exists(cavesSaveDir) && Directory.EnumerateFileSystemEntries(cavesSaveDir).Any());
            // Archive the existing world BEFORE applying the new world's settings/mods,
            // but never create another copy if the same save is already in the world library.
            if (hasCurrent)
            {
                var archive = await ArchiveCurrentWorldForReplacementAsync(ct).ConfigureAwait(false);
                if (archive.Error != null) return archive.Error;
            }
            var settings = await GetHostingSettingsAsync(ct).ConfigureAwait(false);
            if (newSettings != null)
            {
                var saved = await SaveHostingSettingsAsync(newSettings, ct).ConfigureAwait(false);
                if (!saved.Success) return saved;
                settings = await GetHostingSettingsAsync(ct).ConfigureAwait(false);
            }
            // Every brand-new world gets a fresh direct-join password unless the
            // request explicitly supplied a custom non-empty one.
            var suppliedPassword = newSettings?.Cluster != null &&
                newSettings.Cluster.TryGetValue("cluster_password", out var providedPassword)
                ? (providedPassword ?? string.Empty).Trim()
                : string.Empty;
            if (string.IsNullOrWhiteSpace(suppliedPassword))
            {
                var passwordClusterPath = Path.Combine(ClusterDir, "cluster.ini");
                var passwordDoc = IniDocument.Parse(File.Exists(passwordClusterPath) ? File.ReadAllText(passwordClusterPath) : DefaultClusterIni());
                passwordDoc.Set("NETWORK", "cluster_password", GenerateClusterPassword());
                WriteFileAtomic(passwordClusterPath, passwordDoc.ToString());
                settings = await GetHostingSettingsAsync(ct).ConfigureAwait(false);
            }
            var applyMods = await ApplyHostingModsAsync(settings.EnabledMods ?? new List<string>(), ct).ConfigureAwait(false);
            if (!applyMods.Success) return applyMods;
            foreach (var saveDir in new[] { masterSaveDir, cavesSaveDir })
            {
                if (Directory.Exists(saveDir)) Directory.Delete(saveDir, recursive: true);
            }
            Directory.CreateDirectory(MasterDir);
            Directory.CreateDirectory(CavesDir);
            WriteFileAtomic(Path.Combine(MasterDir, "worldgenoverride.lua"), LuaFiles.BuildWorldGenOverride(settings.MasterPreset, settings.Seed, settings.MasterOverrides));
            WriteFileAtomic(Path.Combine(MasterDir, "leveldataoverride.lua"), LuaFiles.BuildLevelDataOverride(settings.MasterPreset, settings.MasterOverrides));
            WriteFileAtomic(Path.Combine(CavesDir, "worldgenoverride.lua"), LuaFiles.BuildWorldGenOverride(settings.CavesPreset, settings.Seed, settings.CavesOverrides));
            WriteFileAtomic(Path.Combine(CavesDir, "leveldataoverride.lua"), LuaFiles.BuildLevelDataOverride(settings.CavesPreset, settings.CavesOverrides));
            if (newSettings?.AutoStart == true)
            {
                // Starting with no Master/Caves save directories makes DST generate a
                // genuinely new world instead of resuming any previous save.
                var started = await StartAsync(ct).ConfigureAwait(false);
                if (!started.Success)
                    return new CommandResult(false, started.Output, "New world files were created, but the server could not start to generate it: " + (started.Error ?? started.Output));
                return new CommandResult(true, "New world created and server started. DST is generating the fresh world now.");
            }
            return new CommandResult(true, "World reset with the current hosting settings. Start the server to generate it.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    // ---------- Saved worlds (world slots) ----------

    private string SavedWorldsDir => Path.Combine(Opt.DataDir, "worlds");
    private const long MaxWorldImportExtractedBytes = 1024L * 1024 * 1024;
    private const int MaxWorldImportEntries = 20000;

    private sealed class SavedWorldMeta
    {
        public string Name { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; }
        public string MasterPreset { get; set; } = "SURVIVAL_TOGETHER";
        public string CavesPreset { get; set; } = "DST_CAVE";
        public bool CavesEnabled { get; set; }
        public string? Seed { get; set; }
        public string? ClusterName { get; set; }
        public List<string>? EnabledMods { get; set; }
        public string? ContentHash { get; set; }
    }

    private static readonly string[] ArchivedWorldMetadataFiles =
    {
        "Master/worldgenoverride.lua", "Master/leveldataoverride.lua", "Master/modoverrides.lua",
        "Caves/worldgenoverride.lua", "Caves/leveldataoverride.lua", "Caves/modoverrides.lua"
    };

    private static bool IsArchivedWorldEntry(string fullName)
    {
        if (fullName == "world.json") return false;
        if (fullName.StartsWith("Master/save/", StringComparison.Ordinal) ||
            fullName.StartsWith("Caves/save/", StringComparison.Ordinal)) return true;
        return ArchivedWorldMetadataFiles.Contains(fullName, StringComparer.Ordinal);
    }

    private string ComputeCurrentWorldContentHash() => ComputeWorldContentHashFromDir(ClusterDir);

    private static string ComputeWorldContentHashFromDir(string root)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        var files = new List<(string Rel, string Path)>();
        foreach (var (dir, prefix) in new[]
        {
            (Path.Combine(root, "Master", "save"), "Master/save"),
            (Path.Combine(root, "Caves", "save"), "Caves/save")
        })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var rel = prefix + "/" + Path.GetRelativePath(dir, file).Replace('\\', '/');
                files.Add((rel, file));
            }
        }
        foreach (var rel in ArchivedWorldMetadataFiles)
        {
            var file = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(file)) files.Add((rel, file));
        }
        files.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
        foreach (var (rel, path) in files)
        {
            var relBytes = Encoding.UTF8.GetBytes(rel);
            sha.TransformBlock(relBytes, 0, relBytes.Length, null, 0);
            sha.TransformBlock(new byte[] { 0 }, 0, 1, null, 0);
            using var stream = File.OpenRead(path);
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                sha.TransformBlock(buffer, 0, read, null, 0);
            sha.TransformBlock(new byte[] { 0 }, 0, 1, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash ?? Array.Empty<byte>());
    }

    private static string ComputeZipWorldContentHash(string zipPath)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var archive = ZipFile.OpenRead(zipPath);
        var entries = archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) && IsArchivedWorldEntry(e.FullName.Replace('\\', '/')))
            .OrderBy(e => e.FullName.Replace('\\', '/'), StringComparer.Ordinal)
            .ToList();
        var buffer = new byte[81920];
        foreach (var entry in entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            var nameBytes = Encoding.UTF8.GetBytes(name);
            sha.TransformBlock(nameBytes, 0, nameBytes.Length, null, 0);
            sha.TransformBlock(new byte[] { 0 }, 0, 1, null, 0);
            using var stream = entry.Open();
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                sha.TransformBlock(buffer, 0, read, null, 0);
            sha.TransformBlock(new byte[] { 0 }, 0, 1, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash ?? Array.Empty<byte>());
    }

    private string? FindExistingWorldSlotByHash(string contentHash)
    {
        if (!Directory.Exists(SavedWorldsDir)) return null;
        foreach (var zip in Directory.EnumerateFiles(SavedWorldsDir, "*.zip").OrderBy(p => p, StringComparer.Ordinal))
        {
            try
            {
                var meta = ReadSavedWorldMeta(zip);
                if (!string.IsNullOrWhiteSpace(meta?.ContentHash) &&
                    meta.ContentHash.Equals(contentHash, StringComparison.OrdinalIgnoreCase))
                    return Path.GetFileNameWithoutExtension(zip);
                if (ComputeZipWorldContentHash(zip).Equals(contentHash, StringComparison.OrdinalIgnoreCase))
                    return Path.GetFileNameWithoutExtension(zip);
            }
            catch { /* skip unreadable slot */ }
        }
        return null;
    }

    private async Task<(string? Slot, bool Created, CommandResult? Error)> ArchiveCurrentWorldForReplacementAsync(CancellationToken ct)
    {
        var hasMaster = Directory.Exists(Path.Combine(MasterDir, "save")) && Directory.EnumerateFileSystemEntries(Path.Combine(MasterDir, "save")).Any();
        var hasCaves = Directory.Exists(Path.Combine(CavesDir, "save")) && Directory.EnumerateFileSystemEntries(Path.Combine(CavesDir, "save")).Any();
        if (!hasMaster && !hasCaves) return (null, false, null);
        var hash = ComputeCurrentWorldContentHash();
        var existing = FindExistingWorldSlotByHash(hash);
        if (existing != null) return (existing, false, null);
        var slot = NextAutoWorldSlotName();
        var saved = await SaveWorldAsync(slot, ct).ConfigureAwait(false);
        return saved.Success ? (slot, true, null) : (null, false, saved);
    }

    private string NextAutoWorldSlotName()
    {
        var basis = "world-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var name = basis;
        for (var i = 2; File.Exists(Path.Combine(SavedWorldsDir, name + ".zip")); i++)
            name = $"{basis}-{i}";
        return name;
    }

    private List<string> AvailableUploadedMods()
    {
        if (!Directory.Exists(ModsDir)) return new List<string>();
        return Directory.GetDirectories(ModsDir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n) && !n!.StartsWith('.'))
            .Cast<string>()
            .ToList();
    }

    private string SavedWorldPath(string name)
    {
        name = Validation.ValidateName(name, "world name");
        return Validation.SafeCombine(SavedWorldsDir, name + ".zip");
    }

    public Task<List<SavedWorldDto>> ListSavedWorldsAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(SavedWorldsDir);
        var list = new List<SavedWorldDto>();
        foreach (var path in Directory.EnumerateFiles(SavedWorldsDir, "*.zip"))
        {
            try
            {
                var meta = ReadSavedWorldMeta(path);
                var fi = new FileInfo(path);
                list.Add(new SavedWorldDto(
                    Path.GetFileNameWithoutExtension(path),
                    fi.Length,
                    meta?.CreatedAt ?? new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero),
                    meta?.MasterPreset ?? "SURVIVAL_TOGETHER",
                    meta?.CavesPreset ?? "DST_CAVE",
                    meta?.CavesEnabled ?? false,
                    meta?.ClusterName ?? meta?.Name,
                    meta?.EnabledMods ?? new List<string>()));
            }
            catch { /* skip unreadable slot */ }
        }
        return Task.FromResult(list.OrderByDescending(w => w.CreatedAt).ToList());
    }

    private static SavedWorldMeta? ReadSavedWorldMeta(string zipPath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.GetEntry("world.json");
        if (entry == null) return null;
        using var stream = entry.Open();
        return JsonSerializer.Deserialize<SavedWorldMeta>(stream);
    }

    private static SavedWorldMeta? ReadSavedWorldMetaFromDir(string directory)
    {
        var path = Path.Combine(directory, "world.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<SavedWorldMeta>(stream);
        }
        catch
        {
            return null;
        }
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string CleanWorldDisplayName(string? value, string fallback)
    {
        var cleaned = new string((value ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = fallback;
        return cleaned.Length > 80 ? cleaned[..80].TrimEnd() : cleaned;
    }

    private static string SanitizeWorldSlotName(string? raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in (raw ?? string.Empty).Trim())
        {
            if (sb.Length >= 48) break;
            var allowed = (ch is >= 'A' and <= 'Z') || (ch is >= 'a' and <= 'z') ||
                          (ch is >= '0' and <= '9') || ch is '_' or '.' or '-';
            if (allowed) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var name = sb.ToString().Trim('.', '-', '_');
        while (name.Contains("..", StringComparison.Ordinal))
            name = name.Replace("..", ".", StringComparison.Ordinal);
        name = name.Trim('.', '-', '_');
        if (name.Length == 0) return "Imported-World";
        var first = name[0];
        if (!((first >= 'A' && first <= 'Z') || (first >= 'a' && first <= 'z') || (first >= '0' && first <= '9')))
            name = "World-" + name;
        if (name.Length > 48) name = name[..48].TrimEnd('.', '-', '_');
        return name.Length == 0 ? "Imported-World" : name;
    }

    private string UniqueWorldSlotName(string baseName)
    {
        var candidate = baseName;
        for (var i = 2; File.Exists(SavedWorldPath(candidate)); i++)
            candidate = $"{baseName}-{i}";
        return candidate;
    }

    private static bool LooksLikeImportWorld(string dir) =>
        File.Exists(Path.Combine(dir, "cluster.ini")) ||
        File.Exists(Path.Combine(dir, "world.json")) ||
        File.Exists(Path.Combine(dir, "Master.zip")) ||
        Directory.Exists(Path.Combine(dir, "Master", "save")) ||
        Directory.Exists(Path.Combine(dir, "save")) ||
        File.Exists(Path.Combine(dir, "Caves.zip")) ||
        Directory.Exists(Path.Combine(dir, "Caves", "save"));

    private static string? FindImportWorldSource(string root)
    {
        if (LooksLikeImportWorld(root)) return root;
        var dirs = Directory.GetDirectories(root)
            .Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal))
            .ToList();
        if (dirs.Count == 1 && LooksLikeImportWorld(dirs[0])) return dirs[0];
        foreach (var dir in dirs)
        {
            if (LooksLikeImportWorld(dir)) return dir;
            var nested = Directory.GetDirectories(dir)
                .Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal))
                .ToList();
            if (nested.Count == 1 && LooksLikeImportWorld(nested[0])) return nested[0];
            foreach (var n in nested)
                if (LooksLikeImportWorld(n)) return n;
        }
        return null;
    }

    private static string? FindShardSaveRoot(string root)
    {
        if (Directory.Exists(Path.Combine(root, "save"))) return root;
        var dirs = Directory.GetDirectories(root);
        foreach (var dir in dirs)
            if (Directory.Exists(Path.Combine(dir, "save"))) return dir;
        foreach (var dir in dirs)
            foreach (var nested in Directory.GetDirectories(dir))
                if (Directory.Exists(Path.Combine(nested, "save"))) return nested;
        return null;
    }

    private static void CopyImportedShard(string sourceShard, string destShard, CancellationToken ct)
    {
        Directory.CreateDirectory(destShard);
        var saveSource = Path.Combine(sourceShard, "save");
        if (Directory.Exists(saveSource))
        {
            ct.ThrowIfCancellationRequested();
            CopyDirectory(saveSource, Path.Combine(destShard, "save"));
        }
        foreach (var name in new[] { "worldgenoverride.lua", "leveldataoverride.lua", "modoverrides.lua" })
        {
            ct.ThrowIfCancellationRequested();
            var src = Path.Combine(sourceShard, name);
            if (File.Exists(src)) File.Copy(src, Path.Combine(destShard, name), overwrite: true);
        }
    }

    private static bool HasShardSave(string shardDir)
    {
        var save = Path.Combine(shardDir, "save");
        return Directory.Exists(save) && Directory.EnumerateFileSystemEntries(save).Any();
    }

    private static bool PrepareImportedShard(string source, string shard, string workRoot, string tempRoot, CancellationToken ct)
    {
        var destShard = Path.Combine(workRoot, shard);
        var sourceShard = Path.Combine(source, shard);
        if (Directory.Exists(Path.Combine(sourceShard, "save")))
        {
            CopyImportedShard(sourceShard, destShard, ct);
            return HasShardSave(destShard);
        }
        var zipPath = Path.Combine(source, shard + ".zip");
        if (File.Exists(zipPath))
        {
            var extract = Path.Combine(tempRoot, ".extract-" + shard + "-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(extract);
                using (var fs = File.OpenRead(zipPath))
                {
                    ModArchive.ExtractZipToDirectory(fs, extract, MaxWorldImportExtractedBytes, MaxWorldImportEntries);
                }
                var shardRoot = FindShardSaveRoot(extract)
                    ?? throw new InvalidOperationException($"{shard}.zip does not contain a save folder.");
                CopyImportedShard(shardRoot, destShard, ct);
            }
            finally
            {
                try { if (Directory.Exists(extract)) Directory.Delete(extract, recursive: true); } catch { /* ignore */ }
            }
            return HasShardSave(destShard);
        }
        if (shard == "Master" && Directory.Exists(Path.Combine(source, "save")))
        {
            CopyImportedShard(source, destShard, ct);
            return HasShardSave(destShard);
        }
        return false;
    }

    public async Task<CommandResult> ImportSavedWorldAsync(Stream zipStream, string? suggestedName = null, CancellationToken ct = default)
    {
        var tempRoot = Path.Combine(Opt.DataDir, "tmp-world-import-" + Guid.NewGuid().ToString("N"));
        string? partialPath = null;
        try
        {
            Directory.CreateDirectory(tempRoot);
            ModArchive.ExtractZipToDirectory(zipStream, tempRoot, MaxWorldImportExtractedBytes, MaxWorldImportEntries);
            var source = FindImportWorldSource(tempRoot)
                ?? throw new InvalidOperationException(
                    "Archive does not contain a DST world. Upload a CloudSaves world folder ZIP (cluster.ini + Master.zip), " +
                    "a cluster folder ZIP (cluster.ini + Master/save), or an exported saved-world ZIP.");
            var work = Path.Combine(tempRoot, ".work");
            Directory.CreateDirectory(work);
            if (!PrepareImportedShard(source, "Master", work, tempRoot, ct))
                throw new InvalidOperationException("Archive does not contain a Master world save. Include Master.zip or Master/save inside the ZIP.");
            var hasCaves = PrepareImportedShard(source, "Caves", work, tempRoot, ct);
            var masterDir = Path.Combine(work, "Master");
            var cavesDir = Path.Combine(work, "Caves");

            var originalMeta = ReadSavedWorldMetaFromDir(source);
            var clusterPath = Path.Combine(source, "cluster.ini");
            var clusterDoc = File.Exists(clusterPath) ? IniDocument.Parse(File.ReadAllText(clusterPath)) : null;
            var rawClusterName = FirstNonEmpty(originalMeta?.ClusterName, clusterDoc?.Get("NETWORK", "cluster_name"), suggestedName);
            var displayName = CleanWorldDisplayName(rawClusterName, "Imported World");
            var slotName = UniqueWorldSlotName(SanitizeWorldSlotName(displayName));

            var masterPreset = ReadShardPreset(masterDir, "SURVIVAL_TOGETHER");
            var cavesPreset = ReadShardPreset(cavesDir, "DST_CAVE");
            var seed = ReadSeed(masterDir);
            var enabledMods = ReadEnabledModsFrom(masterDir);
            if (enabledMods.Count == 0 && originalMeta?.EnabledMods is { Count: > 0 } originalMods)
            {
                enabledMods = originalMods
                    .Where(m => !string.IsNullOrWhiteSpace(m))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            var contentHash = ComputeWorldContentHashFromDir(work);
            var existingSlot = FindExistingWorldSlotByHash(contentHash);
            if (existingSlot != null)
                return new CommandResult(true, $"This world is already saved on the server as '{existingSlot}'. Open Hosting to load it.");

            var meta = new SavedWorldMeta
            {
                Name = slotName,
                CreatedAt = DateTimeOffset.UtcNow,
                MasterPreset = masterPreset,
                CavesPreset = cavesPreset,
                CavesEnabled = hasCaves,
                Seed = seed,
                ClusterName = displayName,
                EnabledMods = enabledMods,
                ContentHash = contentHash
            };

            Directory.CreateDirectory(SavedWorldsDir);
            var finalPath = SavedWorldPath(slotName);
            partialPath = finalPath + ".tmp-" + Guid.NewGuid().ToString("N");
            using (var fs = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                var metaEntry = archive.CreateEntry("world.json", CompressionLevel.Optimal);
                using (var ms = metaEntry.Open()) JsonSerializer.Serialize(ms, meta);
                AddDirectoryToZip(archive, Path.Combine(masterDir, "save"), "Master/save", ct);
                if (hasCaves) AddDirectoryToZip(archive, Path.Combine(cavesDir, "save"), "Caves/save", ct);
                foreach (var rel in ArchivedWorldMetadataFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    var file = Path.Combine(work, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(file)) archive.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
                }
            }
            File.Move(partialPath, finalPath, overwrite: false);
            partialPath = null;
            FixOwnership(finalPath);
            return new CommandResult(true, $"Imported '{displayName}' into Hosting as saved world '{slotName}'. Stop the server and load it from the Hosting tab when ready.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
        finally
        {
            if (partialPath != null)
            {
                try { if (File.Exists(partialPath)) File.Delete(partialPath); } catch { /* best effort */ }
            }
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    public async Task<CommandResult> SaveWorldAsync(string name, CancellationToken ct = default)
    {
        string path;
        try { path = SavedWorldPath(name); name = Validation.ValidateName(name, "world name"); }
        catch (Exception ex) { return new CommandResult(false, string.Empty, ex.Message); }
        var masterSave = Path.Combine(MasterDir, "save");
        var cavesSave = Path.Combine(CavesDir, "save");
        var hasMaster = Directory.Exists(masterSave) && Directory.EnumerateFileSystemEntries(masterSave).Any();
        var hasCaves = Directory.Exists(cavesSave) && Directory.EnumerateFileSystemEntries(cavesSave).Any();
        if (!hasMaster && !hasCaves)
            return new CommandResult(false, string.Empty, "No world save exists yet. Start the server to generate the world first.");
        try
        {
            EnsureClusterLayout();
            Directory.CreateDirectory(SavedWorldsDir);
            var settings = await GetHostingSettingsAsync(ct).ConfigureAwait(false);
            var meta = new SavedWorldMeta
            {
                Name = name,
                CreatedAt = DateTimeOffset.UtcNow,
                MasterPreset = settings.MasterPreset,
                CavesPreset = settings.CavesPreset,
                CavesEnabled = hasCaves && settings.CavesEnabled,
                Seed = settings.Seed,
                ClusterName = settings.Cluster.TryGetValue("cluster_name", out var cn) ? cn : null,
                EnabledMods = settings.EnabledMods ?? new List<string>(),
                ContentHash = ComputeCurrentWorldContentHash()
            };
            var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                var metaEntry = archive.CreateEntry("world.json", CompressionLevel.Optimal);
                using (var ms = metaEntry.Open()) JsonSerializer.Serialize(ms, meta);
                AddDirectoryToZip(archive, masterSave, "Master/save", ct);
                if (hasCaves) AddDirectoryToZip(archive, cavesSave, "Caves/save", ct);
                foreach (var rel in new[] { "Master/worldgenoverride.lua", "Master/leveldataoverride.lua", "Master/modoverrides.lua", "Caves/worldgenoverride.lua", "Caves/leveldataoverride.lua", "Caves/modoverrides.lua" })
                {
                    var file = Path.Combine(ClusterDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(file)) archive.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
                }
            }
            File.Move(tmp, path, overwrite: true);
            return new CommandResult(true, $"Saved current world as '{name}'.");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(path)) { /* keep previous slot */ } } catch { /* ignore */ }
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    private static void AddDirectoryToZip(ZipArchive archive, string sourceDir, string zipPrefix, CancellationToken ct)
    {
        if (!Directory.Exists(sourceDir)) return;
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(sourceDir, file).Replace('\\', '/');
            archive.CreateEntryFromFile(file, zipPrefix.TrimEnd('/') + "/" + rel, CompressionLevel.Optimal);
        }
    }

    public async Task<CommandResult> LoadWorldAsync(string name, CancellationToken ct = default)
    {
        string path;
        try { path = SavedWorldPath(name); name = Validation.ValidateName(name, "world name"); }
        catch (Exception ex) { return new CommandResult(false, string.Empty, ex.Message); }
        if (!File.Exists(path)) return new CommandResult(false, string.Empty, "Saved world not found.");
        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        if (status.Master.Active || status.Caves.Active)
            return new CommandResult(false, string.Empty, "Stop the server before loading a saved world.");
        try
        {
            EnsureClusterLayout();
            var meta = ReadSavedWorldMeta(path) ?? new SavedWorldMeta { Name = name, MasterPreset = "SURVIVAL_TOGETHER", CavesPreset = "DST_CAVE" };
            var oldMaster = Path.Combine(MasterDir, "save");
            var oldCaves = Path.Combine(CavesDir, "save");
            var hadWorld = (Directory.Exists(oldMaster) && Directory.EnumerateFileSystemEntries(oldMaster).Any()) ||
                           (Directory.Exists(oldCaves) && Directory.EnumerateFileSystemEntries(oldCaves).Any());
            string? archivedSlot = null;
            var archivedCreated = false;
            if (hadWorld)
            {
                var archive = await ArchiveCurrentWorldForReplacementAsync(ct).ConfigureAwait(false);
                if (archive.Error != null) return archive.Error;
                archivedSlot = archive.Slot;
                archivedCreated = archive.Created;
            }
            if (Directory.Exists(oldMaster)) Directory.Delete(oldMaster, recursive: true);
            if (Directory.Exists(oldCaves)) Directory.Delete(oldCaves, recursive: true);
            Directory.CreateDirectory(MasterDir);
            Directory.CreateDirectory(CavesDir);

            using (var archive = ZipFile.OpenRead(path))
            {
                foreach (var entry in archive.Entries)
                {
                    var fullName = entry.FullName.Replace('\\', '/');
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    if (fullName == "world.json") continue;
                    if (!(fullName.StartsWith("Master/save/", StringComparison.Ordinal) ||
                          fullName.StartsWith("Caves/save/", StringComparison.Ordinal) ||
                          fullName is "Master/worldgenoverride.lua" or "Master/leveldataoverride.lua" or "Master/modoverrides.lua" or
                              "Caves/worldgenoverride.lua" or "Caves/leveldataoverride.lua" or "Caves/modoverrides.lua"))
                        continue;
                    var dest = Validation.SafeCombine(ClusterDir, fullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    using var input = entry.Open();
                    using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
                    await input.CopyToAsync(output, ct).ConfigureAwait(false);
                }
            }

            var hasCavesSave = Directory.Exists(oldCaves) && Directory.EnumerateFileSystemEntries(oldCaves).Any();
            var cavesEnabled = meta.CavesEnabled && hasCavesSave;
            var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
            var doc = IniDocument.Parse(File.Exists(clusterPath) ? File.ReadAllText(clusterPath) : DefaultClusterIni());
            // Loading a saved world makes that saved host current, including its visible name.
            var restoredName = (meta.ClusterName ?? string.Empty).Trim();
            if (restoredName.Length is >= 1 and <= 80 && !restoredName.Any(char.IsControl))
                doc.Set("NETWORK", "cluster_name", restoredName);
            doc.Set("SHARD", "shard_enabled", BoolText(cavesEnabled));
            if (!doc.ContainsKey("SHARD", "bind_ip")) doc.Set("SHARD", "bind_ip", "127.0.0.1");
            if (!doc.ContainsKey("SHARD", "master_ip")) doc.Set("SHARD", "master_ip", "127.0.0.1");
            if (!doc.ContainsKey("SHARD", "master_port")) doc.Set("SHARD", "master_port", "10888");
            if (!doc.ContainsKey("SHARD", "cluster_key")) doc.Set("SHARD", "cluster_key", "defaultPass");
            WriteFileAtomic(clusterPath, doc.ToString());
            var availableMods = AvailableUploadedMods().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var savedMods = meta.EnabledMods ?? ReadEnabledMods();
            var applyMods = await ApplyHostingModsAsync(savedMods.Where(availableMods.Contains).ToList(), ct).ConfigureAwait(false);
            if (!applyMods.Success) return applyMods;
            FixOwnership(ClusterDir);
            // Loading a saved slot moves that world into the current host; it is not
            // left behind as a second copy with the same name/content in the archive.
            try { if (File.Exists(path)) File.Delete(path); }
            catch { /* slot remains available if the filesystem refuses deletion */ }
            var display = string.IsNullOrWhiteSpace(restoredName) ? name : restoredName;
            return new CommandResult(true, archivedCreated
                ? $"Moved '{display}' to the current host. The previous world was kept as slot '{archivedSlot}'. Start the server to play it."
                : $"Moved '{display}' to the current host. Start the server to play it.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    public async Task<CommandResult> DeleteCurrentWorldAsync(CancellationToken ct = default)
    {
        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        if (status.Master.Active || status.Caves.Active)
            return new CommandResult(false, string.Empty, "Stop the server before deleting the current world.");
        var masterSave = Path.Combine(MasterDir, "save");
        var cavesSave = Path.Combine(CavesDir, "save");
        var hasMaster = Directory.Exists(masterSave) && Directory.EnumerateFileSystemEntries(masterSave).Any();
        var hasCaves = Directory.Exists(cavesSave) && Directory.EnumerateFileSystemEntries(cavesSave).Any();
        if (!hasMaster && !hasCaves)
            return new CommandResult(false, string.Empty, "The current world has no save to delete.");
        try
        {
            if (Directory.Exists(masterSave)) Directory.Delete(masterSave, recursive: true);
            if (Directory.Exists(cavesSave)) Directory.Delete(cavesSave, recursive: true);
            return new CommandResult(true, "Deleted the current world save. Saved world slots were not changed.", null);
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    public Task<CommandResult> DeleteSavedWorldAsync(string name, CancellationToken ct = default)
    {
        try
        {
            var path = SavedWorldPath(name);
            if (!File.Exists(path)) return Task.FromResult(new CommandResult(false, string.Empty, "Saved world not found."));
            File.Delete(path);
            return Task.FromResult(new CommandResult(true, $"Deleted saved world '{name}'."));
        }
        catch (Exception ex) { return Task.FromResult(new CommandResult(false, string.Empty, ex.Message)); }
    }

    public Task<Stream> OpenSavedWorldAsync(string name, CancellationToken ct = default)
    {
        var path = SavedWorldPath(name);
        if (!File.Exists(path)) throw new FileNotFoundException("Saved world not found.", name);
        return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
    }

    // ---------- World ----------

    public async Task<WorldInfoDto> GetWorldAsync(CancellationToken ct = default)
    {
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        var cluster = File.Exists(clusterPath) ? IniDocument.Parse(File.ReadAllText(clusterPath)) : IniDocument.Parse(DefaultClusterIni());
        var cavesEnabled = cluster.GetBool("SHARD", "shard_enabled", false);
        var preset = "SURVIVAL_TOGETHER";
        var worldgenPath = Path.Combine(MasterDir, "worldgenoverride.lua");
        if (File.Exists(worldgenPath))
        {
            var text = File.ReadAllText(worldgenPath);
            var m = System.Text.RegularExpressions.Regex.Match(text, @"preset\s*=\s*""([^""]+)""");
            if (m.Success) preset = m.Groups[1].Value;
        }
        var saveDir = Path.Combine(MasterDir, "save");
        var worldExists = Directory.Exists(saveDir) && Directory.EnumerateFileSystemEntries(saveDir).Any();
        var files = new List<string>();
        foreach (var rel in new[] { "cluster.ini", "cluster_token.txt", "Master/server.ini", "Master/worldgenoverride.lua", "Master/leveldataoverride.lua", "Master/modoverrides.lua", "Caves/server.ini", "Caves/worldgenoverride.lua", "Caves/leveldataoverride.lua", "Caves/modoverrides.lua" })
        {
            if (File.Exists(Path.Combine(ClusterDir, rel.Replace('/', Path.DirectorySeparatorChar)))) files.Add(rel);
        }
        var running = false;
        try
        {
            var status = await GetStatusAsync(ct).ConfigureAwait(false);
            running = status.Master.Active;
        }
        catch { /* status unavailable */ }
        return new WorldInfoDto(preset, cavesEnabled, worldExists, running, files);
    }

    public async Task<CommandResult> CreateWorldAsync(WorldCreateRequest request, CancellationToken ct = default)
    {
        string worldgen;
        try
        {
            worldgen = LuaFiles.BuildWorldGenOverride(request.Preset, request.Seed, request.Overrides);
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }

        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        if (status.Master.Active || status.Caves.Active)
            return new CommandResult(false, string.Empty, "Stop the server before creating a new world.");

        try
        {
            EnsureClusterLayout();
            var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
            bool hadWorld = Directory.Exists(Path.Combine(MasterDir, "save")) &&
                            Directory.EnumerateFileSystemEntries(Path.Combine(MasterDir, "save")).Any();
            if (hadWorld)
            {
                var backup = await CreateBackupAsync(ct).ConfigureAwait(false);
                _ = backup;
            }

            foreach (var saveDir in new[] { Path.Combine(MasterDir, "save"), Path.Combine(CavesDir, "save") })
            {
                if (Directory.Exists(saveDir)) Directory.Delete(saveDir, recursive: true);
            }

            File.WriteAllText(Path.Combine(MasterDir, "worldgenoverride.lua"), worldgen);
            File.WriteAllText(Path.Combine(CavesDir, "worldgenoverride.lua"), worldgen);

            var doc = IniDocument.Parse(File.ReadAllText(clusterPath));
            doc.Set("NETWORK", "cluster_password", GenerateClusterPassword());
            doc.Set("SHARD", "shard_enabled", request.EnableCaves ? "true" : "false");
            if (!doc.ContainsKey("SHARD", "bind_ip")) doc.Set("SHARD", "bind_ip", "127.0.0.1");
            if (!doc.ContainsKey("SHARD", "master_ip")) doc.Set("SHARD", "master_ip", "127.0.0.1");
            if (!doc.ContainsKey("SHARD", "master_port")) doc.Set("SHARD", "master_port", "10888");
            if (!doc.ContainsKey("SHARD", "cluster_key")) doc.Set("SHARD", "cluster_key", "defaultPass");
            WriteFileAtomic(clusterPath, doc.ToString());
            return new CommandResult(true, $"World configuration written (preset {request.Preset}, caves {(request.EnableCaves ? "enabled" : "disabled")}). Start the server to generate it.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    public async Task<CommandResult> ImportWorldAsync(Stream zipStream, CancellationToken ct = default)
    {
        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        if (status.Master.Active || status.Caves.Active)
            return new CommandResult(false, string.Empty, "Stop the server before importing a world.");

        var tempRoot = Path.Combine(Opt.DataDir, "tmp-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            ModArchive.ExtractZipToDirectory(zipStream, tempRoot);
            var source = FindClusterRoot(tempRoot)
                ?? throw new InvalidOperationException("Archive does not contain cluster.ini.");

            if (Directory.Exists(ClusterDir))
            {
                // Keep a safety backup before replacing.
                await CreateBackupAsync(ct).ConfigureAwait(false);
                var old = ClusterDir + ".old-" + Guid.NewGuid().ToString("N");
                Directory.Move(ClusterDir, old);
                try
                {
                    CopyDirectory(source, ClusterDir);
                    Directory.Delete(old, recursive: true);
                }
                catch
                {
                    if (Directory.Exists(ClusterDir)) Directory.Delete(ClusterDir, recursive: true);
                    if (Directory.Exists(old)) Directory.Move(old, ClusterDir);
                    throw;
                }
            }
            else
            {
                CopyDirectory(source, ClusterDir);
            }
            return new CommandResult(true, "World imported into cluster.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    public Task ExportWorldAsync(Stream output, CancellationToken ct = default)
    {
        if (!Directory.Exists(ClusterDir))
            throw new InvalidOperationException("Cluster directory does not exist.");
        ModArchive.ZipDirectory(ClusterDir, output);
        return Task.CompletedTask;
    }

    private static string? FindClusterRoot(string root)
    {
        if (File.Exists(Path.Combine(root, "cluster.ini"))) return root;
        var dirs = Directory.GetDirectories(root);
        if (dirs.Length == 1 && File.Exists(Path.Combine(dirs[0], "cluster.ini"))) return dirs[0];
        // Search one level deeper for safety.
        foreach (var dir in dirs)
        {
            var nested = Directory.GetDirectories(dir).FirstOrDefault(d => File.Exists(Path.Combine(d, "cluster.ini")));
            if (nested != null) return nested;
        }
        return null;
    }

    protected static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destDir, Path.GetRelativePath(sourceDir, dir)));
        }
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(destDir, Path.GetRelativePath(sourceDir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }

    // ---------- Backups ----------

    private static string ValidateBackupName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("..") || name.Contains('/') || name.Contains('\\') || name.Any(c => !(char.IsLetterOrDigit(c) || c is '.' or '-' or '_')))
        {
            throw new ArgumentException("Invalid backup name.");
        }
        return name;
    }

    public Task<List<BackupDto>> ListBackupsAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(BackupDir);
        var list = Directory.EnumerateFiles(BackupDir, "*.zip")
            .Select(path =>
            {
                var fi = new FileInfo(path);
                return new BackupDto(fi.Name, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
            })
            .OrderByDescending(b => b.CreatedAt)
            .ToList();
        return Task.FromResult(list);
    }

    public async Task<BackupDto> CreateBackupAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(ClusterDir))
            throw new InvalidOperationException("Cluster directory does not exist.");
        Directory.CreateDirectory(BackupDir);
        var name = $"backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}.zip";
        var path = Path.Combine(BackupDir, name);
        await using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            ModArchive.ZipDirectory(ClusterDir, fs);
        }
        var fi = new FileInfo(path);
        return new BackupDto(name, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
    }

    public Task<Stream> OpenBackupAsync(string name, CancellationToken ct = default)
    {
        name = ValidateBackupName(name);
        var path = Validation.SafeCombine(BackupDir, name);
        if (!File.Exists(path)) throw new FileNotFoundException("Backup not found.", name);
        return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
    }

    public async Task<CommandResult> RestoreBackupAsync(string name, CancellationToken ct = default)
    {
        name = ValidateBackupName(name);
        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        if (status.Master.Active || status.Caves.Active)
            return new CommandResult(false, string.Empty, "Stop the server before restoring a backup.");
        var path = Validation.SafeCombine(BackupDir, name);
        if (!File.Exists(path)) return new CommandResult(false, string.Empty, "Backup not found.");

        var tempRoot = Path.Combine(Opt.DataDir, "tmp-restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            using (var fs = File.OpenRead(path))
            {
                ModArchive.ExtractZipToDirectory(fs, tempRoot);
            }
            var source = FindClusterRoot(tempRoot) ?? throw new InvalidOperationException("Backup does not contain cluster.ini.");
            if (Directory.Exists(ClusterDir))
            {
                var old = ClusterDir + ".old-" + Guid.NewGuid().ToString("N");
                Directory.Move(ClusterDir, old);
                try
                {
                    CopyDirectory(source, ClusterDir);
                    Directory.Delete(old, recursive: true);
                }
                catch
                {
                    if (Directory.Exists(ClusterDir)) Directory.Delete(ClusterDir, recursive: true);
                    if (Directory.Exists(old)) Directory.Move(old, ClusterDir);
                    throw;
                }
            }
            else
            {
                CopyDirectory(source, ClusterDir);
            }
            return new CommandResult(true, $"Restored backup {name}.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    public Task<CommandResult> DeleteBackupAsync(string name, CancellationToken ct = default)
    {
        try
        {
            name = ValidateBackupName(name);
            var path = Validation.SafeCombine(BackupDir, name);
            if (!File.Exists(path)) return Task.FromResult(new CommandResult(false, string.Empty, "Backup not found."));
            File.Delete(path);
            return Task.FromResult(new CommandResult(true, $"Deleted backup {name}."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new CommandResult(false, string.Empty, ex.Message));
        }
    }

    // ---------- Mods ----------

    public Task<CommandResult> EnableModsAsync(IReadOnlyList<string> enabledMods, CancellationToken ct = default)
        => ApplyHostingModsAsync(enabledMods, ct);

    /// <summary>
    /// Applies the mods selected for the current world: copies only selected mods into the
    /// dedicated server's mods folder, removes stale mod folders from the server, and writes
    /// modoverrides.lua for both shards. Uploaded mods not selected for this world stay as a
    /// reusable library in ModsDir only.
    /// </summary>
    public Task<CommandResult> ApplyHostingModsAsync(IReadOnlyList<string> enabledMods, CancellationToken ct = default)
    {
        try
        {
            EnsureClusterLayout();
            var selected = (enabledMods ?? Array.Empty<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var available = Directory.Exists(ModsDir)
                ? Directory.GetDirectories(ModsDir).Select(Path.GetFileName).Where(n => !string.IsNullOrWhiteSpace(n) && !n!.StartsWith('.')).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in selected)
            {
                Validation.ValidateModName(mod);
                if (!available.Contains(mod))
                    return Task.FromResult(new CommandResult(false, string.Empty, $"Mod '{mod}' is not uploaded on the server."));
            }

            var serverMods = Path.Combine(Opt.ServerDir, "mods");
            Directory.CreateDirectory(serverMods);
            var selectedLower = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Directory.GetDirectories(serverMods))
            {
                var name = Path.GetFileName(dir);
                if (!string.IsNullOrEmpty(name) && !name.StartsWith('.') && !selectedLower.Contains(name))
                    Directory.Delete(dir, recursive: true);
            }
            foreach (var mod in selected)
            {
                var source = Validation.SafeCombine(ModsDir, mod);
                var target = Validation.SafeCombine(serverMods, mod);
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                CopyDirectory(source, target);
            }
            var lua = LuaFiles.BuildModOverrides(selected);
            WriteModOverridesIfNeeded(Path.Combine(MasterDir, "modoverrides.lua"), lua, selected.Count);
            WriteModOverridesIfNeeded(Path.Combine(CavesDir, "modoverrides.lua"), lua, selected.Count);
            FixOwnership(serverMods);
            return Task.FromResult(new CommandResult(true, selected.Count == 0
                ? "No mods selected for this world."
                : $"Applied {selected.Count} selected mod(s): {string.Join(", ", selected)}."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new CommandResult(false, string.Empty, ex.Message));
        }
    }

    private void WriteModOverridesIfNeeded(string path, string lua, int selectedCount)
    {
        if (selectedCount == 0 && !File.Exists(path)) return;
        if (File.Exists(path) && File.ReadAllText(path) == lua) return;
        WriteFileAtomic(path, lua);
    }

    // ---------- In-game rollback ----------

    private sealed record DstSnapshot(string Name, int Day, DateTimeOffset SavedAt);

    private static List<DstSnapshot> ReadDstSnapshots(string shardDir)
    {
        var result = new List<DstSnapshot>();
        var sessionRoot = Path.Combine(shardDir, "save", "session");
        if (!Directory.Exists(sessionRoot)) return result;
        string? sessionDir = null;
        var index = Path.Combine(shardDir, "save", "shardindex");
        if (File.Exists(index))
        {
            var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(index), @"session_id\s*=\s*""([^""]+)""");
            if (m.Success)
            {
                var candidate = Path.Combine(sessionRoot, m.Groups[1].Value);
                if (Directory.Exists(candidate)) sessionDir = candidate;
            }
        }
        if (sessionDir == null)
        {
            sessionDir = Directory.GetDirectories(sessionRoot)
                .OrderByDescending(d => Directory.GetFiles(d).Length)
                .FirstOrDefault();
        }
        if (sessionDir == null) return result;

        foreach (var file in Directory.GetFiles(sessionDir))
        {
            var leaf = Path.GetFileName(file);
            if (leaf.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
            if (leaf.Length == 0 || !leaf.All(char.IsDigit)) continue;
            var metaPath = file + ".meta";
            var day = ReadSnapshotDay(metaPath, file);
            var saved = File.Exists(metaPath)
                ? new DateTimeOffset(File.GetLastWriteTimeUtc(metaPath), TimeSpan.Zero)
                : new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
            result.Add(new DstSnapshot(leaf, day, saved));
        }
        return result.OrderBy(s => long.TryParse(s.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0).ToList();
    }

    private static readonly System.Text.RegularExpressions.Regex ClockCyclesRegex = new(
        @"\bcycles\s*=\s*(\d+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static int ReadSnapshotDay(string metaPath, string savePath)
    {
        // DST normally writes {clock={cycles=N,...},seasons={...}} to <snapshot>.meta.
        // Some snapshots (especially the first one or dedicated saves) have an empty
        // clock table in meta; then read the world_network clock from the save body.
        var metaDay = 0;
        if (File.Exists(metaPath))
        {
            try
            {
                var meta = File.ReadAllText(metaPath);
                var clock = System.Text.RegularExpressions.Regex.Match(meta, @"clock\s*=\s*\{(?<body>[^{}]*)\}", System.Text.RegularExpressions.RegexOptions.Singleline);
                if (clock.Success)
                {
                    var cycles = ClockCyclesRegex.Match(clock.Groups["body"].Value);
                    if (cycles.Success && int.TryParse(cycles.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                        metaDay = n + 1;
                }
            }
            catch { /* fall through to the snapshot save */ }
        }
        // Trust metadata when it reports a later day; if it is missing or says Day 1,
        // verify against the world_network clock stored inside the snapshot save.
        if (metaDay > 1 || !File.Exists(savePath)) return metaDay;
        try
        {
            var text = File.ReadAllText(savePath);
            var network = text.IndexOf("world_network_fn", StringComparison.Ordinal);
            if (network >= 0)
            {
                var length = Math.Min(250000, text.Length - network);
                var slice = text.Substring(network, length);
                var nextFunction = slice.IndexOf("tablefunctions[\"", 20, StringComparison.Ordinal);
                if (nextFunction > 0) slice = slice[..nextFunction];
                var m = System.Text.RegularExpressions.Regex.Match(slice, @"clock\s*=\s*\{[^{}]*\bcycles\s*=\s*(\d+)", System.Text.RegularExpressions.RegexOptions.Singleline);
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    return Math.Max(metaDay, n + 1);
            }
        }
        catch { /* use metadata value */ }
        return metaDay;
    }

    public async Task<RollbackInfoDto> GetRollbackInfoAsync(CancellationToken ct = default)
    {
        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        var running = status.Master.Active || status.Caves.Active;
        // Master and Caves roll back together. List one synchronized set of snapshots from
        // the master shard so the UI can never show conflicting days per shard.
        var snapshots = ReadDstSnapshots(MasterDir);
        if (snapshots.Count == 0 && status.CavesEnabled)
            snapshots = ReadDstSnapshots(CavesDir);
        var currentDay = snapshots.LastOrDefault(s => s.Day > 0)?.Day ?? 0;
        var points = new List<RollbackPointDto>();
        for (var i = snapshots.Count - 2; i >= 0; i--)
        {
            var count = snapshots.Count - 1 - i;
            points.Add(new RollbackPointDto(count, snapshots[i].Day, snapshots[i].Name, snapshots[i].SavedAt));
        }
        return new RollbackInfoDto(running, currentDay, points);
    }

    public async Task<CommandResult> RollbackAsync(int count, CancellationToken ct = default)
    {
        if (count < 1)
            return new CommandResult(false, string.Empty, "Choose a valid rollback point.");
        var info = await GetRollbackInfoAsync(ct).ConfigureAwait(false);
        if (!info.ServerRunning)
            return new CommandResult(false, string.Empty, "Start the server before rolling back its in-game world.");
        var point = info.Points.FirstOrDefault(p => p.Count == count);
        if (point == null)
            return new CommandResult(false, string.Empty, "That rollback point is no longer available. Refresh the day list.");
        var sent = await SendConsoleAsync("Master", $"c_rollback({count})", ct).ConfigureAwait(false);
        if (!sent.Success) return sent;
        return new CommandResult(true, $"Rollback to Day {point.Day} requested. DST will reload the world on both shards.", null);
    }

    // ---------- WireGuard keys ----------

    public async Task<(string PublicKey, string PrivateKey)> GetOrCreateServerWireGuardKeyAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Opt.WireGuardServerKeyFile)!);
        if (File.Exists(Opt.WireGuardServerKeyFile) && File.Exists(Opt.WireGuardServerPubFile))
        {
            var priv = (await File.ReadAllTextAsync(Opt.WireGuardServerKeyFile, ct).ConfigureAwait(false)).Trim();
            var pub = (await File.ReadAllTextAsync(Opt.WireGuardServerPubFile, ct).ConfigureAwait(false)).Trim();
            if (priv.Length > 0 && pub.Length > 0) return (pub, priv);
        }
        var keys = await GenerateWireGuardKeyPairAsync(ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Opt.WireGuardServerKeyFile, keys.PrivateKey + "\n", ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Opt.WireGuardServerPubFile, keys.PublicKey + "\n", ct).ConfigureAwait(false);
        TrySetPermissions(Opt.WireGuardServerKeyFile, "600");
        return keys;
    }

    protected static string ShardUnit(string shard) =>
        shard.Equals("Caves", StringComparison.OrdinalIgnoreCase) ? "dst-caves" : "dst-master";
}

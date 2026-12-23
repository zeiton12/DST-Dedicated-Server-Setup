using System.Security.Cryptography;
using DSTHosting.Core;

namespace DSTHosting.Panel;

/// <summary>
/// Windows/dev implementation. Config, worlds, mods, backups and peers are real files/DB;
/// process control, service state, logs and WireGuard are simulated.
/// </summary>
public sealed class MockServerControl : ServerControlBase
{
    private readonly object _lock = new();
    private readonly List<string> _logs = new();
    private bool _masterActive;
    private bool _cavesActive;
    private bool _wgActive = true;
    private DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    public override bool IsMock => true;

    public MockServerControl(PanelOptions options) : base(options)
    {
        _logs.Add("[00:00:00]: Starting Don't Starve Together mock server...");
        _logs.Add("[00:00:01]: Sim paused");
    }

    public override async Task<StatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        var cluster = File.Exists(clusterPath) ? IniDocument.Parse(File.ReadAllText(clusterPath)) : IniDocument.Parse(DefaultClusterIni());
        var cavesEnabled = cluster.GetBool("SHARD", "shard_enabled", false);
        var offline = cluster.GetBool("NETWORK", "offline_cluster", true);
        bool master, caves;
        lock (_lock)
        {
            master = _masterActive;
            caves = _cavesActive && cavesEnabled;
        }
        var ports = new List<PortStatus>
        {
            new("udp", 10999, master),
            new("udp", 27016, master),
            new("udp", 8766, master)
        };
        if (offline) ports.Add(new PortStatus("udp", Opt.WireGuardPort, _wgActive));
        if (cavesEnabled)
        {
            ports.Add(new PortStatus("udp", 10998, caves));
            ports.Add(new PortStatus("udp", 27017, caves));
            ports.Add(new PortStatus("udp", 8767, caves));
        }
        var notes = new List<string> { "Mock mode: process control and WireGuard are simulated." };
        var lastLog = _logs.Count > 0 ? _logs[^1] : null;
        return new StatusDto(
            Opt.Version,
            true,
            offline ? "Offline" : "Online",
            cavesEnabled,
            Opt.ClusterName,
            new ServiceStatus("dst-master", master, master ? "active" : "inactive", master ? "running" : "dead", master ? 1000 : null, master ? 256L * 1024 * 1024 : null),
            new ServiceStatus("dst-caves", caves, caves ? "active" : "inactive", caves ? "running" : "dead", caves ? 1001 : null, caves ? 192L * 1024 * 1024 : null),
            ports,
            new SystemMetrics(1.5, 4096, 1024, 40, 8, 0.12, 0.10, 0.08),
            "mock-1.0.0",
            lastLog,
            DateTimeOffset.UtcNow,
            notes);
    }

    public override Task<CommandResult> StartAsync(CancellationToken ct = default)
    {
        EnsureClusterLayout();
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        var doc = File.Exists(clusterPath) ? IniDocument.Parse(File.ReadAllText(clusterPath)) : IniDocument.Parse(DefaultClusterIni());
        var cavesEnabled = doc.GetBool("SHARD", "shard_enabled", false);
        Directory.CreateDirectory(Path.Combine(MasterDir, "save"));
        File.WriteAllText(Path.Combine(MasterDir, "save", "saveindex"), "mock-world");
        if (cavesEnabled)
        {
            Directory.CreateDirectory(Path.Combine(CavesDir, "save"));
            File.WriteAllText(Path.Combine(CavesDir, "save", "saveindex"), "mock-caves");
        }
        lock (_lock)
        {
            _masterActive = true;
            _cavesActive = cavesEnabled;
            _startedAt = DateTimeOffset.UtcNow;
            _logs.Add($"[{DateTime.Now:HH:mm:ss}]: Server started (mock). Master listening on 10999.");
            if (cavesEnabled) _logs.Add($"[{DateTime.Now:HH:mm:ss}]: Caves shard started on 10998.");
        }
        return Task.FromResult(new CommandResult(true, "Mock server started."));
    }

    public override Task<CommandResult> StopAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            _masterActive = false;
            _cavesActive = false;
            _logs.Add($"[{DateTime.Now:HH:mm:ss}]: Server stopped (mock).");
        }
        return Task.FromResult(new CommandResult(true, "Mock server stopped."));
    }

    public override async Task<CommandResult> RestartAsync(CancellationToken ct = default)
    {
        await StopAsync(ct).ConfigureAwait(false);
        return await StartAsync(ct).ConfigureAwait(false);
    }

    public override Task<string> GetLogsAsync(string shard, int lines, CancellationToken ct = default)
    {
        if (!shard.Equals("Master", StringComparison.OrdinalIgnoreCase) && !shard.Equals("Caves", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Shard must be Master or Caves.");
        lock (_lock)
        {
            var take = Math.Clamp(lines, 1, 2000);
            var result = string.Join('\n', _logs.TakeLast(take));
            return Task.FromResult(result);
        }
    }

    public override Task<CommandResult> SendConsoleAsync(string shard, string command, CancellationToken ct = default)
    {
        if (!shard.Equals("Master", StringComparison.OrdinalIgnoreCase) && !shard.Equals("Caves", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(new CommandResult(false, string.Empty, "Shard must be Master or Caves."));
        if (string.IsNullOrWhiteSpace(command) || command.Length > 1000 || command.Contains('\n') || command.Contains('\r'))
            return Task.FromResult(new CommandResult(false, string.Empty, "Invalid console command."));
        lock (_lock)
        {
            _logs.Add($"[{DateTime.Now:HH:mm:ss}]: [console:{shard}] {command}");
        }
        return Task.FromResult(new CommandResult(true, $"Command sent to {shard} (mock)."));
    }

    public override Task<UpdateInfo> GetUpdateInfoAsync(bool force = false, CancellationToken ct = default)
    {
        return Task.FromResult(new UpdateInfo(
            Opt.Version,
            "mock-1.0.0",
            "mock-build",
            "mock-build",
            false,
            true,
            "Mock mode: update checks are simulated."));
    }

    public override Task<CommandResult> UpdateServerAsync(CancellationToken ct = default)
    {
        return Task.FromResult(new CommandResult(true, "Mock server update completed."));
    }

    public override Task<(string PublicKey, string PrivateKey)> GenerateWireGuardKeyPairAsync(CancellationToken ct = default)
    {
        var priv = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var pub = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        return Task.FromResult((pub, priv));
    }

    public override async Task<CommandResult> ApplyWireGuardAsync(IReadOnlyList<PeerRecord> peers, CancellationToken ct = default)
    {
        try
        {
            var serverKeys = await GetOrCreateServerWireGuardKeyAsync(ct).ConfigureAwait(false);
            var privateKey = File.Exists(Opt.WireGuardServerKeyFile)
                ? (await File.ReadAllTextAsync(Opt.WireGuardServerKeyFile, ct).ConfigureAwait(false)).Trim()
                : serverKeys.PrivateKey;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[Interface]");
            sb.AppendLine($"Address = {Opt.WireGuardAddress}");
            sb.AppendLine($"ListenPort = {Opt.WireGuardPort}");
            sb.AppendLine($"PrivateKey = {privateKey}");
            foreach (var peer in peers.Where(p => p.Enabled))
            {
                sb.AppendLine();
                sb.AppendLine($"[Peer] # {peer.Name}");
                sb.AppendLine($"PublicKey = {peer.PublicKey}");
                sb.AppendLine($"AllowedIPs = {peer.Address}/32");
            }
            var path = Path.Combine(Opt.DataDir, "mock-wg0.conf");
            Directory.CreateDirectory(Opt.DataDir);
            await File.WriteAllTextAsync(path, sb.ToString(), ct).ConfigureAwait(false);
            return new CommandResult(true, $"Mock WireGuard config written ({peers.Count} peers).");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    public override Task<CommandResult> SetWireGuardEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _wgActive = enabled;
            _logs.Add($"[{DateTime.Now:HH:mm:ss}]: WireGuard {(enabled ? "enabled" : "stopped")} (mock).");
        }
        return Task.FromResult(new CommandResult(true, $"Mock WireGuard {(enabled ? "enabled" : "stopped")}."));
    }

    public override Task<string> GetWireGuardStatusAsync(CancellationToken ct = default)
    {
        return Task.FromResult(_wgActive ? "Mock WireGuard interface: up (simulated)" : "Mock WireGuard interface: stopped (simulated)");
    }
}

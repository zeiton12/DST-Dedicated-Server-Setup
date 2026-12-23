using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DSTHosting.Core;

namespace DSTHosting.Panel;

/// <summary>
/// Real Linux control layer. Requires root (or equivalent privileges) for systemd, WireGuard and file ownership.
/// </summary>
public sealed class LinuxServerControl : ServerControlBase
{
    private static readonly SemaphoreSlim UpdateInfoLock = new(1, 1);
    private static DateTimeOffset _latestCheckAt;
    private static string? _latestBuildId;

    public override bool IsMock => false;

    public LinuxServerControl(PanelOptions options) : base(options)
    {
        RepairInvalidLevelDataOverrides();
    }

    public override async Task<StatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        var clusterPath = Path.Combine(ClusterDir, "cluster.ini");
        var cluster = File.Exists(clusterPath) ? IniDocument.Parse(File.ReadAllText(clusterPath)) : IniDocument.Parse(DefaultClusterIni());
        var cavesEnabled = cluster.GetBool("SHARD", "shard_enabled", false);
        var offline = cluster.GetBool("NETWORK", "offline_cluster", true);

        var masterTask = ShowServiceAsync("dst-master", ct);
        var cavesTask = ShowServiceAsync("dst-caves", ct);
        var portsTask = GetListeningUdpPortsAsync(ct);
        var logTask = TryGetLastLogLineAsync(ct);
        var metricsTask = GetMetricsAsync(ct);
        await Task.WhenAll(masterTask, cavesTask, portsTask, logTask, metricsTask).ConfigureAwait(false);

        var master = masterTask.Result;
        var caves = cavesTask.Result;
        var listening = portsTask.Result;
        var ports = new List<PortStatus>
        {
            new("udp", 10999, listening.Contains(10999)),
            new("udp", 27016, listening.Contains(27016)),
            new("udp", 8766, listening.Contains(8766))
        };
        if (offline) ports.Add(new PortStatus("udp", Opt.WireGuardPort, listening.Contains(Opt.WireGuardPort)));
        if (cavesEnabled)
        {
            ports.Add(new PortStatus("udp", 10998, listening.Contains(10998)));
            ports.Add(new PortStatus("udp", 27017, listening.Contains(27017)));
            ports.Add(new PortStatus("udp", 8767, listening.Contains(8767)));
        }

        var notes = new List<string>();
        if (!cavesEnabled) notes.Add("Caves shard is disabled (Master only).");
        if (!File.Exists(Path.Combine(ClusterDir, "cluster_token.txt")) && !offline)
            notes.Add("Online mode requires cluster_token.txt.");

        return new StatusDto(
            Opt.Version,
            false,
            offline ? "Offline" : "Online",
            cavesEnabled,
            Opt.ClusterName,
            master,
            caves,
            ports,
            metricsTask.Result,
            ReadDstVersion(),
            logTask.Result,
            DateTimeOffset.UtcNow,
            notes);
    }

    private static async Task<ServiceStatus> ShowServiceAsync(string unit, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync("systemctl", new[] { "show", unit, "-p", "ActiveState", "-p", "SubState", "-p", "MainPID", "-p", "MemoryCurrent" }, timeoutSeconds: 10, ct: ct).ConfigureAwait(false);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = line.IndexOf('=');
            if (idx > 0) values[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }
        var state = values.GetValueOrDefault("ActiveState", result.Success ? "unknown" : "unavailable");
        var sub = values.GetValueOrDefault("SubState", "");
        int? pid = int.TryParse(values.GetValueOrDefault("MainPID", "0"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p > 0 ? p : null;
        long? mem = long.TryParse(values.GetValueOrDefault("MemoryCurrent", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) && m >= 0 ? m : null;
        return new ServiceStatus(unit, state == "active", state, sub, pid, mem);
    }

    private static async Task<HashSet<int>> GetListeningUdpPortsAsync(CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync("ss", new[] { "-lunH" }, timeoutSeconds: 10, ct: ct).ConfigureAwait(false);
        var ports = new HashSet<int>();
        foreach (var line in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (Match m in Regex.Matches(line, @":(\d{1,5})\s"))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
                    ports.Add(port);
            }
        }
        return ports;
    }

    private async Task<string?> TryGetLastLogLineAsync(CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync("journalctl", new[] { "-u", "dst-master", "-n", "15", "--no-pager", "-o", "cat" }, timeoutSeconds: 8, ct: ct).ConfigureAwait(false);
        if (!result.Success) return null;
        return result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
    }

    private async Task<SystemMetrics> GetMetricsAsync(CancellationToken ct)
    {
        double cpu = 0;
        try
        {
            var first = ReadCpuTimes();
            await Task.Delay(120, ct).ConfigureAwait(false);
            var second = ReadCpuTimes();
            var total = second.Total - first.Total;
            var idle = second.Idle - first.Idle;
            if (total > 0) cpu = Math.Round(Math.Clamp((total - idle) / (double)total * 100.0, 0, 100), 1);
        }
        catch { /* ignore */ }

        long memTotalMb = 0, memUsedMb = 0;
        try
        {
            var lines = await File.ReadAllLinesAsync("/proc/meminfo", ct).ConfigureAwait(false);
            var totalKb = ParseMemInfo(lines, "MemTotal:");
            var availKb = ParseMemInfo(lines, "MemAvailable:");
            memTotalMb = totalKb / 1024;
            memUsedMb = Math.Max(0, totalKb - availKb) / 1024;
        }
        catch { /* ignore */ }

        double load1 = 0, load5 = 0, load15 = 0;
        try
        {
            var parts = (await File.ReadAllTextAsync("/proc/loadavg", ct).ConfigureAwait(false)).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            double.TryParse(parts.ElementAtOrDefault(0), NumberStyles.Float, CultureInfo.InvariantCulture, out load1);
            double.TryParse(parts.ElementAtOrDefault(1), NumberStyles.Float, CultureInfo.InvariantCulture, out load5);
            double.TryParse(parts.ElementAtOrDefault(2), NumberStyles.Float, CultureInfo.InvariantCulture, out load15);
        }
        catch { /* ignore */ }

        long diskTotalGb = 0, diskUsedGb = 0;
        try
        {
            var drive = new DriveInfo("/");
            diskTotalGb = (long)(drive.TotalSize / 1024d / 1024d / 1024d);
            diskUsedGb = (long)((drive.TotalSize - drive.AvailableFreeSpace) / 1024d / 1024d / 1024d);
        }
        catch { /* ignore */ }

        return new SystemMetrics(cpu, memTotalMb, memUsedMb, diskTotalGb, diskUsedGb, load1, load5, load15);
    }

    private static (long Total, long Idle) ReadCpuTimes()
    {
        var line = File.ReadLines("/proc/stat").First();
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        long total = 0;
        for (int i = 1; i < parts.Length && i <= 8; i++) total += long.Parse(parts[i], CultureInfo.InvariantCulture);
        long idle = long.Parse(parts[4], CultureInfo.InvariantCulture) + (parts.Length > 5 ? long.Parse(parts[5], CultureInfo.InvariantCulture) : 0);
        return (total, idle);
    }

    private static long ParseMemInfo(IEnumerable<string> lines, string key)
    {
        foreach (var line in lines)
        {
            if (!line.StartsWith(key, StringComparison.Ordinal)) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && long.TryParse(parts[1], CultureInfo.InvariantCulture, out var kb)) return kb;
        }
        return 0;
    }

    private string? ReadDstVersion()
    {
        var path = Path.Combine(Opt.ServerDir, "version.txt");
        if (!File.Exists(path)) return null;
        try { return File.ReadAllText(path).Trim(); } catch { return null; }
    }

    private async Task<bool> IsActiveAsync(string unit, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync("systemctl", new[] { "is-active", unit }, timeoutSeconds: 8, ct: ct).ConfigureAwait(false);
        return result.StdOut.Trim() == "active";
    }

    private async Task<bool> CavesEnabledAsync(CancellationToken ct)
    {
        var path = Path.Combine(ClusterDir, "cluster.ini");
        if (!File.Exists(path)) return false;
        var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        return IniDocument.Parse(text).GetBool("SHARD", "shard_enabled", false);
    }

    private static void EnsureOwnership(string user, string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path)) return;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("chown")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-R");
            psi.ArgumentList.Add($"{user}:{user}");
            psi.ArgumentList.Add(path);
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch { /* best effort */ }
    }

    public override async Task<CommandResult> StartAsync(CancellationToken ct = default)
    {
        EnsureClusterLayout();
        EnsureOwnership(Opt.DstServerUser, ClusterDir);
        var outputs = new List<string>();
        var master = await ProcessRunner.RunAsync("systemctl", new[] { "start", "dst-master" }, timeoutSeconds: 60, ct: ct).ConfigureAwait(false);
        outputs.Add(master.Combined.Trim());
        if (!master.Success) return new CommandResult(false, string.Join('\n', outputs), "Failed to start dst-master.");
        if (await CavesEnabledAsync(ct).ConfigureAwait(false))
        {
            var caves = await ProcessRunner.RunAsync("systemctl", new[] { "start", "dst-caves" }, timeoutSeconds: 60, ct: ct).ConfigureAwait(false);
            outputs.Add(caves.Combined.Trim());
            if (!caves.Success) return new CommandResult(false, string.Join('\n', outputs), "Failed to start dst-caves.");
        }
        await Task.Delay(800, ct).ConfigureAwait(false);
        return new CommandResult(true, string.Join('\n', outputs.Where(x => x.Length > 0)) is { Length: > 0 } s ? s : "Server started.");
    }

    public override async Task<CommandResult> StopAsync(CancellationToken ct = default)
    {
        var outputs = new List<string>();
        if (await CavesEnabledAsync(ct).ConfigureAwait(false))
        {
            var caves = await ProcessRunner.RunAsync("systemctl", new[] { "stop", "dst-caves" }, timeoutSeconds: 60, ct: ct).ConfigureAwait(false);
            outputs.Add(caves.Combined.Trim());
        }
        var master = await ProcessRunner.RunAsync("systemctl", new[] { "stop", "dst-master" }, timeoutSeconds: 60, ct: ct).ConfigureAwait(false);
        outputs.Add(master.Combined.Trim());
        var ok = master.Success;
        return new CommandResult(ok, string.Join('\n', outputs.Where(x => x.Length > 0)) is { Length: > 0 } s ? s : "Server stopped.", ok ? null : "Failed to stop dst-master.");
    }

    public override async Task<CommandResult> RestartAsync(CancellationToken ct = default)
    {
        var stop = await StopAsync(ct).ConfigureAwait(false);
        if (!stop.Success) return stop;
        return await StartAsync(ct).ConfigureAwait(false);
    }

    public override async Task<string> GetLogsAsync(string shard, int lines, CancellationToken ct = default)
    {
        var unit = ShardUnit(shard);
        var result = await ProcessRunner.RunAsync("journalctl", new[] { "-u", unit, "-n", lines.ToString(CultureInfo.InvariantCulture), "--no-pager", "-o", "cat" }, timeoutSeconds: 15, ct: ct).ConfigureAwait(false);
        return result.Success ? result.StdOut : result.Combined;
    }

    public override async Task<CommandResult> SendConsoleAsync(string shard, string command, CancellationToken ct = default)
    {
        var normalized = shard.Equals("Caves", StringComparison.OrdinalIgnoreCase) ? "Caves" : "Master";
        if (!shard.Equals("Master", StringComparison.OrdinalIgnoreCase) && !shard.Equals("Caves", StringComparison.OrdinalIgnoreCase))
            return new CommandResult(false, string.Empty, "Shard must be Master or Caves.");
        if (string.IsNullOrWhiteSpace(command) || command.Length > 1000 || command.Contains('\n') || command.Contains('\r'))
            return new CommandResult(false, string.Empty, "Invalid console command.");

        var unit = ShardUnit(normalized);
        if (!await IsActiveAsync(unit, ct).ConfigureAwait(false))
            return new CommandResult(false, string.Empty, $"{unit} is not running.");

        try
        {
            var dir = "/run/dst-host";
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, normalized.ToLowerInvariant() + ".commands");
            if (!File.Exists(file))
                return new CommandResult(false, string.Empty, "Command channel not found (server may still be starting).");
            await File.AppendAllTextAsync(file, command + "\n", ct).ConfigureAwait(false);
            return new CommandResult(true, $"Command sent to {normalized}.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    public override async Task<UpdateInfo> GetUpdateInfoAsync(bool force = false, CancellationToken ct = default)
    {
        var installedVersion = ReadDstVersion();
        var installedBuild = ReadInstalledBuildId();
        var steamCmdAvailable = await IsSteamCmdAvailableAsync(ct).ConfigureAwait(false);
        string? latest = null;
        string? notes = null;
        if (!steamCmdAvailable)
        {
            notes = "steamcmd was not found on the VPS; server updates are unavailable.";
        }
        else
        {
            await UpdateInfoLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var cacheExpired = _latestCheckAt == DateTimeOffset.MinValue ||
                    DateTimeOffset.UtcNow - _latestCheckAt > TimeSpan.FromMinutes(10);
                if (force || cacheExpired)
                {
                    var result = await RunSteamCmdAsync(
                        new[] { "+login", "anonymous", "+app_info_update", "1", "+app_info_print", "343050", "+quit" },
                        timeoutSeconds: 180, ct).ConfigureAwait(false);
                    var latestBuild = ParseBuildId(result.Combined);
                    _latestCheckAt = DateTimeOffset.UtcNow;
                    if (latestBuild != null)
                    {
                        _latestBuildId = latestBuild;
                    }
                    else
                    {
                        // Do not keep serving a stale "update available" result after a failed real check.
                        _latestBuildId = null;
                        var reason = result.ExitCode == 124
                            ? "SteamCMD timed out"
                            : result.ExitCode == 127
                                ? "SteamCMD could not be started"
                                : $"SteamCMD exited {result.ExitCode}";
                        var detail = FirstMeaningfulLine(result.Combined);
                        notes = detail == null
                            ? $"Could not query Steam for the latest build id ({reason})."
                            : $"Could not query Steam for the latest build id ({reason}: {detail}).";
                    }
                }
                latest = _latestBuildId;
            }
            finally
            {
                UpdateInfoLock.Release();
            }
        }
        var available = steamCmdAvailable && installedBuild != null && latest != null && installedBuild != latest;
        return new UpdateInfo(Opt.Version, installedVersion, installedBuild, latest, available, steamCmdAvailable, notes);
    }

    private string? ReadInstalledBuildId()
    {
        var candidates = new[]
        {
            Path.Combine(Opt.ServerDir, "steamapps", "appmanifest_343050.acf"),
            Path.Combine(Opt.ServerDir, "appmanifest_343050.acf")
        };
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var m = Regex.Match(File.ReadAllText(path), @"""buildid""\s+""(\d+)""");
                if (m.Success) return m.Groups[1].Value;
            }
            catch { /* ignore */ }
        }
        return null;
    }

    public static string? ParseBuildId(string output)
    {
        var events = Regex.Matches(output, @"""buildid""\s+""(\d+)""");
        if (events.Count > 0) return events[0].Groups[1].Value;
        var loose = Regex.Match(output, @"\bbuildid\b[^0-9]{0,20}(\d{5,})", RegexOptions.IgnoreCase);
        return loose.Success ? loose.Groups[1].Value : null;
    }

    private static string? FirstMeaningfulLine(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("Steam Console Client", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("SteamCMD ", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("Loading Steam API", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("Logging in user", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("Waiting for user info", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("Connecting anonymously", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("Checking for available updates", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("[", StringComparison.Ordinal) && line.Contains("%]", StringComparison.Ordinal)) continue;
            if (line.StartsWith("Redirecting stderr", StringComparison.OrdinalIgnoreCase)) continue;
            return line.Length <= 220 ? line : line[..220] + "...";
        }
        return null;
    }

    private async Task<ProcessResult> RunSteamCmdAsync(IEnumerable<string> steamArgs, int timeoutSeconds, CancellationToken ct)
    {
        var args = steamArgs.ToArray();
        if (OperatingSystem.IsLinux() && Environment.UserName == "root")
        {
            var dstHome = $"/home/{Opt.DstServerUser}";
            var wrapperArgs = new[] { "-u", Opt.DstServerUser, "--", "env", $"HOME={dstHome}", Opt.SteamCmdPath }.Concat(args).ToArray();
            var result = await ProcessRunner.RunAsync("runuser", wrapperArgs, timeoutSeconds: timeoutSeconds, ct: ct).ConfigureAwait(false);
            if (result.ExitCode != 127) return result;
            var shell = Validation.ShellSingleQuote(Opt.SteamCmdPath) + " " + string.Join(' ', args.Select(Validation.ShellSingleQuote));
            return await ProcessRunner.RunAsync("su", new[] { "-s", "/bin/sh", Opt.DstServerUser, "-c", shell }, timeoutSeconds: timeoutSeconds, ct: ct).ConfigureAwait(false);
        }
        return await ProcessRunner.RunAsync(Opt.SteamCmdPath, args, timeoutSeconds: timeoutSeconds, ct: ct).ConfigureAwait(false);
    }

    private async Task<bool> IsSteamCmdAvailableAsync(CancellationToken ct)
    {
        if (Path.IsPathRooted(Opt.SteamCmdPath)) return File.Exists(Opt.SteamCmdPath);
        var r = await ProcessRunner.RunAsync("which", new[] { Opt.SteamCmdPath }, timeoutSeconds: 5, ct: ct).ConfigureAwait(false);
        return r.Success && r.StdOut.Trim().Length > 0;
    }

    public override async Task<CommandResult> UpdateServerAsync(CancellationToken ct = default)
    {
        if (!await IsSteamCmdAvailableAsync(ct).ConfigureAwait(false))
            return new CommandResult(false, string.Empty, "steamcmd is not installed on the VPS.");
        var wasMaster = await IsActiveAsync("dst-master", ct).ConfigureAwait(false);
        var wasCaves = await IsActiveAsync("dst-caves", ct).ConfigureAwait(false);
        var stop = await StopAsync(ct).ConfigureAwait(false);
        if (!stop.Success) return stop;

        var update = await RunSteamCmdAsync(new[]
        {
            "+force_install_dir", Opt.ServerDir,
            "+login", "anonymous",
            "+app_update", "343050", "validate",
            "+quit"
        }, timeoutSeconds: 1800, ct).ConfigureAwait(false);

        if (wasMaster || wasCaves)
        {
            await StartAsync(ct).ConfigureAwait(false);
        }
        var output = update.Combined;
        if (output.Length > 3000) output = output[^3000..];
        return new CommandResult(update.Success, output, update.Success ? null : "SteamCMD update failed.");
    }

    public override async Task<(string PublicKey, string PrivateKey)> GenerateWireGuardKeyPairAsync(CancellationToken ct = default)
    {
        var gen = await ProcessRunner.RunAsync("wg", new[] { "genkey" }, timeoutSeconds: 10, ct: ct).ConfigureAwait(false);
        if (!gen.Success) throw new InvalidOperationException("wg genkey failed: " + gen.Combined.Trim());
        var priv = gen.StdOut.Trim();
        var pub = await ProcessRunner.RunAsync("wg", new[] { "pubkey" }, stdin: priv + "\n", timeoutSeconds: 10, ct: ct).ConfigureAwait(false);
        if (!pub.Success) throw new InvalidOperationException("wg pubkey failed: " + pub.Combined.Trim());
        return (pub.StdOut.Trim(), priv);
    }

    public override async Task<CommandResult> ApplyWireGuardAsync(IReadOnlyList<PeerRecord> peers, CancellationToken ct = default)
    {
        try
        {
            var serverKeys = await GetOrCreateServerWireGuardKeyAsync(ct).ConfigureAwait(false);
            var privateKey = (await File.ReadAllTextAsync(Opt.WireGuardServerKeyFile, ct).ConfigureAwait(false)).Trim();
            var sb = new StringBuilder();
            sb.AppendLine("[Interface]");
            sb.AppendLine($"Address = {Opt.WireGuardAddress}");
            sb.AppendLine($"ListenPort = {Opt.WireGuardPort}");
            sb.AppendLine($"PrivateKey = {privateKey}");
            sb.AppendLine($"PostUp = sysctl -w net.ipv4.ip_forward=1; iptables -A FORWARD -i {Opt.WireGuardInterface} -o {Opt.WireGuardInterface} -j ACCEPT");
            sb.AppendLine($"PostDown = iptables -D FORWARD -i {Opt.WireGuardInterface} -o {Opt.WireGuardInterface} -j ACCEPT");
            foreach (var peer in peers.Where(p => p.Enabled))
            {
                sb.AppendLine();
                sb.AppendLine($"[Peer] # {peer.Name}");
                sb.AppendLine($"PublicKey = {peer.PublicKey}");
                sb.AppendLine($"AllowedIPs = {peer.Address}/32");
            }
            var iface = Opt.WireGuardInterface;
            Directory.CreateDirectory(Path.GetDirectoryName(Opt.WireGuardConfigFile)!);
            var tmp = Opt.WireGuardConfigFile + ".tmp";
            await File.WriteAllTextAsync(tmp, sb.ToString(), ct).ConfigureAwait(false);
            TrySetPermissions(tmp, "600");
            File.Move(tmp, Opt.WireGuardConfigFile, overwrite: true);
            TrySetPermissions(Opt.WireGuardConfigFile, "600");

            var linkCheck = await ProcessRunner.RunAsync("ip", new[] { "link", "show", iface }, timeoutSeconds: 5, ct: ct).ConfigureAwait(false);
            ProcessResult apply;
            if (linkCheck.Success)
            {
                apply = await ProcessRunner.BashAsync($"wg syncconf {iface} <(wg-quick strip {iface})", timeoutSeconds: 20, ct: ct).ConfigureAwait(false);
            }
            else
            {
                apply = await ProcessRunner.RunAsync("wg-quick", new[] { "up", iface }, timeoutSeconds: 30, ct: ct).ConfigureAwait(false);
            }
            if (!apply.Success)
            {
                // Try to bring interface up cleanly if syncconf failed.
                if (linkCheck.Success)
                {
                    await ProcessRunner.RunAsync("wg-quick", new[] { "down", iface }, timeoutSeconds: 20, ct: ct).ConfigureAwait(false);
                    apply = await ProcessRunner.RunAsync("wg-quick", new[] { "up", iface }, timeoutSeconds: 30, ct: ct).ConfigureAwait(false);
                }
            }
            return new CommandResult(apply.Success, $"WireGuard applied ({peers.Count(p => p.Enabled)} peers).\n{apply.Combined.Trim()}", apply.Success ? null : "WireGuard apply failed.");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Empty, ex.Message);
        }
    }

    public override async Task<CommandResult> SetWireGuardEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        var iface = Opt.WireGuardInterface;
        var unit = $"wg-quick@{iface}.service";
        if (enabled)
        {
            if (!File.Exists(Opt.WireGuardConfigFile))
                return new CommandResult(false, string.Empty, $"WireGuard config missing: {Opt.WireGuardConfigFile}");
            // Offline mode needs the WireGuard UDP port open. Online mode removes this rule.
            await ProcessRunner.RunAsync("ufw", new[] { "allow", $"{Opt.WireGuardPort}/udp" }, timeoutSeconds: 15, ct: ct).ConfigureAwait(false);
            var enable = await ProcessRunner.RunAsync("systemctl", new[] { "enable", unit }, timeoutSeconds: 15, ct: ct).ConfigureAwait(false);
            if (!enable.Success)
                return new CommandResult(false, enable.Combined, $"Could not enable {unit}.");
            var start = await ProcessRunner.RunAsync("systemctl", new[] { "restart", unit }, timeoutSeconds: 30, ct: ct).ConfigureAwait(false);
            if (!start.Success)
            {
                var fallback = await ProcessRunner.RunAsync("wg-quick", new[] { "up", iface }, timeoutSeconds: 30, ct: ct).ConfigureAwait(false);
                if (!fallback.Success)
                    return new CommandResult(false, (start.Combined + "\n" + fallback.Combined).Trim(), "WireGuard interface failed to start.");
                return new CommandResult(true, fallback.Combined.Trim());
            }
            return new CommandResult(true, start.Combined.Trim());
        }

        var disable = await ProcessRunner.RunAsync("systemctl", new[] { "disable", "--now", unit }, timeoutSeconds: 25, ct: ct).ConfigureAwait(false);
        var link = await ProcessRunner.RunAsync("ip", new[] { "link", "show", iface }, timeoutSeconds: 5, ct: ct).ConfigureAwait(false);
        if (link.Success)
        {
            await ProcessRunner.RunAsync("wg-quick", new[] { "down", iface }, timeoutSeconds: 20, ct: ct).ConfigureAwait(false);
            link = await ProcessRunner.RunAsync("ip", new[] { "link", "show", iface }, timeoutSeconds: 5, ct: ct).ConfigureAwait(false);
        }
        if (link.Success)
            return new CommandResult(false, disable.Combined, $"WireGuard interface {iface} is still up.");
        // Online mode closes the WireGuard port again.
        await ProcessRunner.RunAsync("ufw", new[] { "delete", "allow", $"{Opt.WireGuardPort}/udp" }, timeoutSeconds: 15, ct: ct).ConfigureAwait(false);
        return new CommandResult(true, "WireGuard stopped and disabled; firewall port closed.");
    }

    public override async Task<string> GetWireGuardStatusAsync(CancellationToken ct = default)
    {
        var result = await ProcessRunner.RunAsync("wg", new[] { "show", Opt.WireGuardInterface }, timeoutSeconds: 10, ct: ct).ConfigureAwait(false);
        return result.Success ? result.StdOut : (string.IsNullOrWhiteSpace(result.Combined) ? "WireGuard interface not running." : result.Combined);
    }
}

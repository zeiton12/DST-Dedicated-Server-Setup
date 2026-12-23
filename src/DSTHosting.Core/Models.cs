namespace DSTHosting.Core;

public static class AppInfo
{
    public const string Version = "1.0.0";
    public const string ProductName = "DST Hosting";
}

public static class Roles
{
    public const string Mod = "mod";
    public const string User = "user";
}

public static class UserStatus
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Disabled = "disabled";
}

public enum ServerMode
{
    Online,
    Offline
}

public record LoginRequest(string Username, string Password);

public record LoginResponse(string Token, UserDto User);

public record UserDto(
    int Id,
    string Username,
    string Role,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ApprovedAt,
    bool IsOwner = false,
    string? KleiId = null);

public record CreateUserRequest(string Username, string Password, string? Role);

public record ChangeRoleRequest(string Role);

public record SetKleiIdRequest(string? KleiId);

public record PresenceHeartbeatRequest(
    string? LocalIp = null,
    string? SteamPlaying = null,
    bool? DstRunning = null,
    string? KleiId = null);

public record PresenceDto(
    int UserId,
    string? Ip,
    string? LocalIp,
    DateTimeOffset? LastSeen,
    bool AppOpen,
    string? SteamPlaying,
    bool DstRunning,
    bool InGame,
    string? WireGuardIp);

public record RegisterRequest(string Username, string Password);

public record RegistrationConfig(bool Open);

public record RegistrationSettingsRequest(bool Open);

public record ChangePasswordRequest(string? CurrentPassword, string NewPassword);

public record ResetPasswordRequest(string NewPassword);

public record ServiceStatus(
    string Name,
    bool Active,
    string State,
    string SubState,
    int? MainPid,
    long? MemoryBytes);

public record PortStatus(string Protocol, int Port, bool Listening);

public record SystemMetrics(
    double CpuPercent,
    long MemoryTotalMb,
    long MemoryUsedMb,
    long DiskTotalGb,
    long DiskUsedGb,
    double Load1,
    double Load5,
    double Load15);

public record StatusDto(
    string PanelVersion,
    bool Mock,
    string Mode,
    bool CavesEnabled,
    string ClusterName,
    ServiceStatus Master,
    ServiceStatus Caves,
    IReadOnlyList<PortStatus> Ports,
    SystemMetrics Metrics,
    string? DstVersion,
    string? LastLogLine,
    DateTimeOffset CheckedAt,
    IReadOnlyList<string> Notes);

public record HealthDto(
    string Status,
    string Version,
    bool Mock,
    bool GameServerActive,
    string Mode,
    string ClusterName,
    int ModsCount,
    string? PublicUrl);

public record JoinInfoDto(
    string Mode,
    bool RequiresTunnel,
    string ConnectHost,
    int Port,
    string? Password,
    string ClusterName,
    bool CavesEnabled);

public record CommandResult(bool Success, string Output, string? Error = null);

public record ConfigFileDto(string Name, string Content);

public record SaveConfigRequest(string Content);

public record ModDto(
    string Name,
    string Sha256,
    long SizeBytes,
    DateTimeOffset UploadedAt,
    bool Enabled,
    bool HasModInfo,
    string DownloadUrl,
    string? Version = null,
    string? Author = null,
    string? WorkshopId = null,
    string? DisplayName = null,
    string? Description = null);

public record EnableModsRequest(List<string> Enabled);

public record WorldCreateRequest(
    string Preset,
    bool EnableCaves,
    string? Seed = null,
    Dictionary<string, string>? Overrides = null);

public record WorldInfoDto(
    string Preset,
    bool CavesEnabled,
    bool WorldExists,
    bool ServerRunning,
    IReadOnlyList<string> Files);

public record PeerDto(
    int Id,
    string Name,
    string AssignedIp,
    string PublicKey,
    bool Enabled,
    DateTimeOffset CreatedAt,
    int? UserId = null,
    bool? UserApproved = null);

public record PeerConfigDto(string Name, string Address, string Config);

public record CreatePeerRequest(string Name);

public record BackupDto(string Name, long SizeBytes, DateTimeOffset CreatedAt);

public record UpdateInfo(
    string PanelVersion,
    string? InstalledDstVersion,
    string? InstalledBuildId,
    string? LatestBuildId,
    bool UpdateAvailable,
    bool SteamCmdAvailable,
    string? Notes);

public record ConsoleRequest(string Shard, string Command);

public record ModeRequest(string Mode);

public record ClusterSettingsDto(
    string Mode,
    string ServerName,
    string ClusterName,
    bool TokenPresent,
    bool ServerInstalled,
    bool WireGuardConfigPresent,
    bool WireGuardKeyPresent);

public record ClusterNameRequest(string Name);

public record ClusterTokenRequest(string Token);

public record SettingOptionDto(string Value, string Label);

public record HostingSettingsDto(
    string Mode,
    bool CavesEnabled,
    bool TokenPresent,
    Dictionary<string, string> Cluster,
    string MasterPreset,
    string CavesPreset,
    string? Seed,
    Dictionary<string, string> MasterOverrides,
    Dictionary<string, string> CavesOverrides,
    List<string>? EnabledMods = null);

public record SaveHostingSettingsRequest(
    Dictionary<string, string>? Cluster,
    string? MasterPreset,
    string? CavesPreset,
    string? Seed,
    Dictionary<string, string>? MasterOverrides,
    Dictionary<string, string>? CavesOverrides,
    bool? CavesEnabled = null,
    bool Restart = false,
    List<string>? EnabledMods = null,
    bool AutoStart = false);

public record HostingPresetDto(
    string Name,
    bool BuiltIn,
    string MasterPreset,
    string CavesPreset,
    string? Seed,
    Dictionary<string, string> MasterOverrides,
    Dictionary<string, string> CavesOverrides,
    DateTimeOffset? SavedAt = null);

public record SaveHostingPresetRequest(
    string Name,
    string MasterPreset,
    string CavesPreset,
    string? Seed,
    Dictionary<string, string>? MasterOverrides,
    Dictionary<string, string>? CavesOverrides);

public record ModConfigOptionDto(
    string Name,
    string Label,
    string Type,
    string Default,
    IReadOnlyList<SettingOptionDto> Choices,
    string? Help = null);

public record ModSettingsDto(
    string Name,
    bool Enabled,
    string DisplayName,
    string? Author,
    string? Description,
    IReadOnlyList<ModConfigOptionDto> Options,
    Dictionary<string, string> Values);

public record SaveModSettingsRequest(List<ModSettingsUpdateRequest> Mods);

public record ModSettingsUpdateRequest(
    string Name,
    bool Enabled,
    Dictionary<string, string>? Configuration = null);

public record SaveWorldRequest(string Name);

public record SavedWorldDto(
    string Name,
    long SizeBytes,
    DateTimeOffset CreatedAt,
    string MasterPreset,
    string CavesPreset,
    bool CavesEnabled,
    string? ClusterName = null,
    List<string>? EnabledMods = null)
{
    public int ModCount => EnabledMods?.Count ?? 0;
}

public record RollbackPointDto(int Count, int Day, string Snapshot, DateTimeOffset SavedAt);

public record RollbackInfoDto(bool ServerRunning, int CurrentDay, List<RollbackPointDto> Points);

public record RollbackRequest(int Count);

public record ApiError(string Error);

public class PanelApiException : Exception
{
    public int StatusCode { get; }

    public PanelApiException(int statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }
}

using DSTHosting.Core;

namespace DSTHosting.Panel;

public interface IServerControl
{
    bool IsMock { get; }
    PanelOptions Options { get; }

    Task<StatusDto> GetStatusAsync(CancellationToken ct = default);
    Task<CommandResult> StartAsync(CancellationToken ct = default);
    Task<CommandResult> StopAsync(CancellationToken ct = default);
    Task<CommandResult> RestartAsync(CancellationToken ct = default);
    Task<CommandResult> SetModeAsync(ServerMode mode, CancellationToken ct = default);
    Task<JoinInfoDto> GetJoinInfoAsync(CancellationToken ct = default);
    Task<ClusterSettingsDto> GetClusterSettingsAsync(CancellationToken ct = default);
    Task<CommandResult> SetClusterNameAsync(string name, CancellationToken ct = default);
    Task<CommandResult> SetClusterTokenAsync(string token, CancellationToken ct = default);
    Task<CommandResult> SetWireGuardEnabledAsync(bool enabled, CancellationToken ct = default);
    Task<string> GetLogsAsync(string shard, int lines, CancellationToken ct = default);
    Task<CommandResult> SendConsoleAsync(string shard, string command, CancellationToken ct = default);
    Task<CommandResult> EnableModsAsync(IReadOnlyList<string> enabledMods, CancellationToken ct = default);
    Task<CommandResult> ApplyHostingModsAsync(IReadOnlyList<string> enabledMods, CancellationToken ct = default);

    Task<ConfigFileDto> GetConfigAsync(string file, CancellationToken ct = default);
    Task<CommandResult> SaveConfigAsync(string file, string content, CancellationToken ct = default);

    Task<HostingSettingsDto> GetHostingSettingsAsync(CancellationToken ct = default);
    Task<CommandResult> SaveHostingSettingsAsync(SaveHostingSettingsRequest request, CancellationToken ct = default);
    Task<List<HostingPresetDto>> GetHostingPresetsAsync(CancellationToken ct = default);
    Task<CommandResult> SaveHostingPresetAsync(SaveHostingPresetRequest request, CancellationToken ct = default);
    Task<CommandResult> DeleteHostingPresetAsync(string name, CancellationToken ct = default);
    Task<CommandResult> ApplyHostingPresetAsync(string name, CancellationToken ct = default);
    Task<CommandResult> RegenerateWorldAsync(CancellationToken ct = default);
    Task<CommandResult> RegenerateWorldAsync(SaveHostingSettingsRequest? newSettings, CancellationToken ct = default);
    Task<RollbackInfoDto> GetRollbackInfoAsync(CancellationToken ct = default);
    Task<CommandResult> RollbackAsync(int count, CancellationToken ct = default);
    Task<List<SavedWorldDto>> ListSavedWorldsAsync(CancellationToken ct = default);
    Task<CommandResult> ImportSavedWorldAsync(Stream zipStream, string? suggestedName = null, CancellationToken ct = default);
    Task<CommandResult> SaveWorldAsync(string name, CancellationToken ct = default);
    Task<CommandResult> LoadWorldAsync(string name, CancellationToken ct = default);
    Task<CommandResult> DeleteCurrentWorldAsync(CancellationToken ct = default);
    Task<CommandResult> DeleteSavedWorldAsync(string name, CancellationToken ct = default);
    Task<Stream> OpenSavedWorldAsync(string name, CancellationToken ct = default);
    Task<List<ModSettingsDto>> GetModSettingsAsync(IEnumerable<string>? enabledMods = null, CancellationToken ct = default);
    Task<CommandResult> SaveModSettingsAsync(List<ModSettingsUpdateRequest> mods, CancellationToken ct = default);

    Task<WorldInfoDto> GetWorldAsync(CancellationToken ct = default);
    Task<CommandResult> CreateWorldAsync(WorldCreateRequest request, CancellationToken ct = default);
    Task<CommandResult> ImportWorldAsync(Stream zipStream, CancellationToken ct = default);
    Task ExportWorldAsync(Stream output, CancellationToken ct = default);

    Task<List<BackupDto>> ListBackupsAsync(CancellationToken ct = default);
    Task<BackupDto> CreateBackupAsync(CancellationToken ct = default);
    Task<Stream> OpenBackupAsync(string name, CancellationToken ct = default);
    Task<CommandResult> RestoreBackupAsync(string name, CancellationToken ct = default);
    Task<CommandResult> DeleteBackupAsync(string name, CancellationToken ct = default);

    Task<UpdateInfo> GetUpdateInfoAsync(bool force = false, CancellationToken ct = default);
    Task<CommandResult> UpdateServerAsync(CancellationToken ct = default);

    Task<(string PublicKey, string PrivateKey)> GenerateWireGuardKeyPairAsync(CancellationToken ct = default);
    Task<(string PublicKey, string PrivateKey)> GetOrCreateServerWireGuardKeyAsync(CancellationToken ct = default);
    Task<CommandResult> ApplyWireGuardAsync(IReadOnlyList<PeerRecord> peers, CancellationToken ct = default);
    Task<string> GetWireGuardStatusAsync(CancellationToken ct = default);
    Task<CommandResult> SyncAdminListAsync(IEnumerable<string> kleiIds, CancellationToken ct = default);
}

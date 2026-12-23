using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DSTHosting.Core;

/// <summary>
/// Typed HTTP client for the DST Hosting web panel, shared by the Windows app and tests.
/// </summary>
public sealed class PanelApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    public string BaseUrl { get; }
    public string? Token { get; private set; }
    public UserDto? CurrentUser { get; private set; }

    public PanelApiClient(string baseUrl, HttpClient? httpClient = null)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("Panel URL is required.", nameof(baseUrl));
        BaseUrl = baseUrl.TrimEnd('/') + "/";
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        _ownsHttpClient = httpClient == null;
        _http.BaseAddress = new Uri(BaseUrl);
    }

    public void SetSession(string? token, UserDto? user)
    {
        Token = token;
        CurrentUser = user;
    }

    public async Task<LoginResponse> LoginAsync(string username, string password, CancellationToken ct = default)
    {
        var result = await SendAsync<LoginResponse>(HttpMethod.Post, "api/auth/login",
            new LoginRequest(username, password), ct, requireAuth: false).ConfigureAwait(false);
        Token = result.Token;
        CurrentUser = result.User;
        return result;
    }

    public async Task<UserDto> RegisterAsync(string username, string password, CancellationToken ct = default)
    {
        return await SendAsync<UserDto>(HttpMethod.Post, "api/auth/register",
            new RegisterRequest(username, password), ct, requireAuth: false).ConfigureAwait(false);
    }

    public Task<RegistrationConfig> GetAuthConfigAsync(CancellationToken ct = default) =>
        SendAsync<RegistrationConfig>(HttpMethod.Get, "api/auth/config", null, ct, requireAuth: false);

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try
        {
            await SendAsync<object>(HttpMethod.Post, "api/auth/logout", null, ct).ConfigureAwait(false);
        }
        catch (PanelApiException)
        {
            // Token may already be invalid; clearing local session is enough.
        }
        finally
        {
            Token = null;
            CurrentUser = null;
        }
    }

    public Task<UserDto> GetMeAsync(CancellationToken ct = default) =>
        SendAsync<UserDto>(HttpMethod.Get, "api/auth/me", null, ct);

    public Task ChangePasswordAsync(string? currentPassword, string newPassword, CancellationToken ct = default) =>
        SendAsync<object>(HttpMethod.Post, "api/auth/change-password",
            new ChangePasswordRequest(currentPassword, newPassword), ct);

    public Task<HealthDto> GetHealthAsync(CancellationToken ct = default) =>
        SendAsync<HealthDto>(HttpMethod.Get, "api/health", null, ct, requireAuth: false);

    public Task<StatusDto> GetStatusAsync(CancellationToken ct = default) =>
        SendAsync<StatusDto>(HttpMethod.Get, "api/status", null, ct);

    public Task<CommandResult> StartServerAsync(CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, "api/server/start", null, ct);

    public Task<CommandResult> StopServerAsync(CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, "api/server/stop", null, ct);

    public Task<CommandResult> RestartServerAsync(CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, "api/server/restart", null, ct);

    public Task<CommandResult> SetModeAsync(string mode, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, "api/server/mode", new ModeRequest(mode), ct);

    public async Task<string> GetLogsAsync(string shard = "Master", int lines = 200, CancellationToken ct = default)
    {
        var path = $"api/logs?shard={Uri.EscapeDataString(shard)}&lines={Math.Clamp(lines, 1, 2000)}";
        using var req = CreateRequest(HttpMethod.Get, path);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw MakeError(resp, text);
        return text;
    }

    public Task<CommandResult> SendConsoleAsync(string shard, string command, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, "api/console", new ConsoleRequest(shard, command), ct);

    public Task<ConfigFileDto> GetConfigAsync(string file, CancellationToken ct = default) =>
        SendAsync<ConfigFileDto>(HttpMethod.Get, $"api/config/{Uri.EscapeDataString(file)}", null, ct);

    public Task<CommandResult> SaveConfigAsync(string file, string content, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Put, $"api/config/{Uri.EscapeDataString(file)}",
            new SaveConfigRequest(content), ct);

    public Task<List<ModDto>> GetModsAsync(CancellationToken ct = default) =>
        SendAsync<List<ModDto>>(HttpMethod.Get, "api/mods", null, ct);

    public Task<List<ModDto>> GetPublicModsAsync(CancellationToken ct = default) =>
        SendAsync<List<ModDto>>(HttpMethod.Get, "api/public/mods", null, ct, requireAuth: false);

    public async Task<ModDto> UploadModAsync(string filePath, string? name = null, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(filePath);
        using var form = new MultipartFormDataContent();
        var fileContent = new StreamContent(fs);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(fileContent, "file", Path.GetFileName(filePath));
        if (!string.IsNullOrWhiteSpace(name)) form.Add(new StringContent(name), "name");
        using var req = CreateRequest(HttpMethod.Post, "api/mods/upload");
        req.Content = form;
        return await ReadJsonAsync<ModDto>(req, ct).ConfigureAwait(false);
    }

    public async Task<ModDto> UploadModAsync(Stream zipStream, string fileName, string? name = null, CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        var fileContent = new StreamContent(zipStream);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(fileContent, "file", fileName);
        if (!string.IsNullOrWhiteSpace(name)) form.Add(new StringContent(name), "name");
        using var req = CreateRequest(HttpMethod.Post, "api/mods/upload");
        req.Content = form;
        return await ReadJsonAsync<ModDto>(req, ct).ConfigureAwait(false);
    }

    public Task<CommandResult> EnableModsAsync(IEnumerable<string> enabled, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, "api/mods/enable",
            new EnableModsRequest(enabled.ToList()), ct);

    public Task<CommandResult> DeleteModAsync(string name, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Delete, $"api/mods/{Uri.EscapeDataString(name)}", null, ct);

    public async Task DownloadModAsync(string name, Stream destination, bool usePublicEndpoint = false, CancellationToken ct = default)
    {
        var path = usePublicEndpoint
            ? $"api/public/mods/{Uri.EscapeDataString(name)}/download"
            : $"api/mods/{Uri.EscapeDataString(name)}/download";
        using var req = CreateRequest(HttpMethod.Get, path, requireAuth: !usePublicEndpoint);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw MakeError(resp, text);
        }
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await stream.CopyToAsync(destination, ct).ConfigureAwait(false);
    }

    public Task<WorldInfoDto> GetWorldAsync(CancellationToken ct = default) =>
        SendAsync<WorldInfoDto>(HttpMethod.Get, "api/world", null, ct);

    public Task<CommandResult> CreateWorldAsync(WorldCreateRequest request, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, "api/world/new", request, ct);

    public async Task ImportWorldAsync(string zipPath, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(zipPath);
        using var form = new MultipartFormDataContent();
        var fileContent = new StreamContent(fs);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(fileContent, "file", Path.GetFileName(zipPath));
        using var req = CreateRequest(HttpMethod.Post, "api/world/import");
        req.Content = form;
        await ReadJsonAsync<CommandResult>(req, ct).ConfigureAwait(false);
    }

    public async Task ExportWorldAsync(Stream destination, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, "api/world/export");
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw MakeError(resp, text);
        }
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await stream.CopyToAsync(destination, ct).ConfigureAwait(false);
    }

    public Task<List<BackupDto>> GetBackupsAsync(CancellationToken ct = default) =>
        SendAsync<List<BackupDto>>(HttpMethod.Get, "api/backups", null, ct);

    public Task<BackupDto> CreateBackupAsync(CancellationToken ct = default) =>
        SendAsync<BackupDto>(HttpMethod.Post, "api/backups", null, ct);

    public async Task DownloadBackupAsync(string name, Stream destination, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, $"api/backups/{Uri.EscapeDataString(name)}/download");
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw MakeError(resp, text);
        }
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await stream.CopyToAsync(destination, ct).ConfigureAwait(false);
    }

    public Task<CommandResult> RestoreBackupAsync(string name, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, $"api/backups/{Uri.EscapeDataString(name)}/restore", null, ct);

    public Task<CommandResult> DeleteBackupAsync(string name, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Delete, $"api/backups/{Uri.EscapeDataString(name)}", null, ct);

    public Task<List<PeerDto>> GetPeersAsync(CancellationToken ct = default) =>
        SendAsync<List<PeerDto>>(HttpMethod.Get, "api/peers", null, ct);

    public Task<PeerConfigDto> CreatePeerAsync(string name, CancellationToken ct = default) =>
        SendAsync<PeerConfigDto>(HttpMethod.Post, "api/peers", new CreatePeerRequest(name), ct);

    public Task<PeerConfigDto> GetPeerConfigAsync(int id, CancellationToken ct = default) =>
        SendAsync<PeerConfigDto>(HttpMethod.Get, $"api/peers/{id}/config", null, ct);

    public async Task<PeerConfigDto?> GetSelfPeerConfigAsync(CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<PeerConfigDto>(HttpMethod.Get, "api/peers/self", null, ct).ConfigureAwait(false);
        }
        catch (PanelApiException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
    }

    public Task<CommandResult> DeletePeerAsync(int id, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Delete, $"api/peers/{id}", null, ct);

    public Task<List<UserDto>> GetUsersAsync(CancellationToken ct = default) =>
        SendAsync<List<UserDto>>(HttpMethod.Get, "api/users", null, ct);

    public Task<UserDto> CreateUserAsync(string username, string password, string role = Roles.User, CancellationToken ct = default) =>
        SendAsync<UserDto>(HttpMethod.Post, "api/users", new CreateUserRequest(username, password, role), ct);

    public Task<CommandResult> DeleteUserAsync(int id, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Delete, $"api/users/{id}", null, ct);

    public Task<CommandResult> ResetUserPasswordAsync(int id, string newPassword, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, $"api/users/{id}/password",
            new ResetPasswordRequest(newPassword), ct);

    public Task<UserDto> ApproveUserAsync(int id, CancellationToken ct = default) =>
        SendAsync<UserDto>(HttpMethod.Post, $"api/users/{id}/approve", null, ct);

    public Task<CommandResult> RevokeUserAsync(int id, CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, $"api/users/{id}/revoke", null, ct);

    public Task<RegistrationConfig> SetRegistrationOpenAsync(bool open, CancellationToken ct = default) =>
        SendAsync<RegistrationConfig>(HttpMethod.Post, "api/settings/registration",
            new RegistrationSettingsRequest(open), ct);

    public Task<UpdateInfo> GetUpdatesAsync(CancellationToken ct = default) =>
        SendAsync<UpdateInfo>(HttpMethod.Get, "api/updates", null, ct);

    public Task<CommandResult> UpdateServerAsync(CancellationToken ct = default) =>
        SendAsync<CommandResult>(HttpMethod.Post, "api/server/update", null, ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct, bool requireAuth = true)
    {
        using var req = CreateRequest(method, path, requireAuth);
        if (body != null)
        {
            req.Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");
        }
        return await ReadJsonAsync<T>(req, ct).ConfigureAwait(false);
    }

    private async Task<T> ReadJsonAsync<T>(HttpRequestMessage req, CancellationToken ct)
    {
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw MakeError(resp, text);
        if (typeof(T) == typeof(object)) return default!;
        var result = JsonSerializer.Deserialize<T>(text, JsonOptions);
        if (result is null) throw new PanelApiException((int)resp.StatusCode, "Panel returned an empty response.");
        return result;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, bool requireAuth = true)
    {
        var req = new HttpRequestMessage(method, path.TrimStart('/'));
        if (requireAuth)
        {
            if (string.IsNullOrEmpty(Token))
                throw new InvalidOperationException("Not logged in to the panel.");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        }
        return req;
    }

    private static PanelApiException MakeError(HttpResponseMessage resp, string text)
    {
        string message = $"HTTP {(int)resp.StatusCode}";
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                message = err.GetString() ?? message;
            else if (doc.RootElement.TryGetProperty("title", out var title))
                message = title.GetString() ?? message;
        }
        catch (JsonException)
        {
            if (!string.IsNullOrWhiteSpace(text)) message = text.Length > 300 ? text[..300] : text;
        }
        return new PanelApiException((int)resp.StatusCode, message);
    }

    public void Dispose()
    {
        if (_ownsHttpClient) _http.Dispose();
    }
}

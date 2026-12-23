using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using DSTHosting.Core;
using Microsoft.Data.Sqlite;

namespace DSTHosting.Panel;

public static class Endpoints
{
    private static readonly JsonSerializerOptions UploadJson = new(JsonSerializerDefaults.Web);

    private static IResult Err(string message, int status = 400) =>
        Results.Json(new ApiError(message), statusCode: status);

    private static IResult Ok(object value) => Results.Json(value);

    private static IResult Command(CommandResult result) =>
        Results.Json(result, statusCode: result.Success ? 200 : 400);

    public static void MapUi(WebApplication app)
    {
        app.MapGet("/", () => Results.Content(ReadUi("index.html"), "text/html; charset=utf-8"));
        app.MapGet("/styles.css", () => Results.Content(ReadUi("styles.css"), "text/css; charset=utf-8"));
        app.MapGet("/app.js", () => Results.Content(ReadUi("app.js"), "application/javascript; charset=utf-8"));
        app.MapGet("/hosting-schema.json", () => Results.Content(ReadUi("hosting-schema.json"), "application/json; charset=utf-8"));
        app.MapGet("/favicon.ico", () => Results.StatusCode(204));
    }

    private static string ReadUi(string name)
    {
        var asm = Assembly.GetExecutingAssembly();
        var resource = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(".wwwroot." + name, StringComparison.OrdinalIgnoreCase));
        if (resource == null) return $"/* missing UI resource: {name} */";
        using var stream = asm.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static void MapApi(WebApplication app)
    {
        // ---- Public / auth ----
        app.MapGet("/api/health", Health);
        app.MapGet("/api/join", GetJoinInfo);
        app.MapPost("/api/auth/login", Login);
        app.MapPost("/api/auth/register", Register);
        app.MapGet("/api/auth/config", AuthConfig);
        app.MapPost("/api/auth/logout", Logout);
        app.MapGet("/api/auth/me", Me);
        app.MapPost("/api/auth/change-password", ChangePassword);
        app.MapPost("/api/auth/klei-id", SetOwnKleiId);
        app.MapPost("/api/presence", HeartbeatPresence);
        app.MapGet("/api/presence", GetPresence);

        // ---- Users / approvals ----
        app.MapGet("/api/users", GetUsers);
        app.MapPost("/api/users", CreateUser);
        app.MapDelete("/api/users/{id:int}", DeleteUser);
        app.MapPost("/api/users/{id:int}/password", ResetPassword);
        app.MapPost("/api/users/{id:int}/approve", ApproveUser);
        app.MapPost("/api/users/{id:int}/revoke", RevokeUser);
        app.MapPost("/api/users/{id:int}/role", ChangeUserRole);
        app.MapPost("/api/users/{id:int}/klei-id", SetUserKleiId);
        app.MapPost("/api/settings/registration", SetRegistration);

        // ---- Server status / control ----
        app.MapGet("/api/status", GetStatus);
        app.MapPost("/api/server/start", Start);
        app.MapPost("/api/server/stop", Stop);
        app.MapPost("/api/server/restart", Restart);
        app.MapPost("/api/server/mode", SetMode);
        app.MapGet("/api/cluster/settings", GetClusterSettings);
        app.MapPost("/api/cluster/name", SaveClusterName);
        app.MapPost("/api/cluster/token", SaveClusterToken);
        app.MapGet("/api/logs", GetLogs);
        app.MapPost("/api/console", Console);
        app.MapGet("/api/updates", GetUpdates);
        app.MapPost("/api/server/update", UpdateServer);

        // ---- Hosting settings / presets / mod configs ----
        app.MapGet("/api/hosting/settings", GetHostingSettings);
        app.MapPut("/api/hosting/settings", SaveHostingSettings);
        app.MapGet("/api/hosting/presets", GetHostingPresets);
        app.MapPost("/api/hosting/presets", SaveHostingPreset);
        app.MapDelete("/api/hosting/presets/{name}", DeleteHostingPreset);
        app.MapPost("/api/hosting/presets/{name}/apply", ApplyHostingPreset);
        app.MapPost("/api/hosting/world/generate", GenerateHostingWorld);
        app.MapGet("/api/hosting/mods", GetHostingMods);
        app.MapPut("/api/hosting/mods", SaveHostingMods);
        app.MapGet("/api/hosting/rollback", GetRollbackInfo);
        app.MapPost("/api/hosting/rollback", RollbackWorld);

        // ---- Config ----
        app.MapGet("/api/config/{file}", GetConfig);
        app.MapPut("/api/config/{file}", SaveConfig);

        // ---- Mods ----
        app.MapGet("/api/mods", GetMods);
        app.MapPost("/api/mods/upload", UploadMod);
        app.MapPost("/api/mods/enable", EnableMods);
        app.MapDelete("/api/mods/{name}", DeleteMod);
        app.MapGet("/api/mods/{name}/download", DownloadMod);
        app.MapGet("/api/public/mods", GetPublicMods);
        app.MapGet("/api/public/mods/{name}/download", DownloadPublicMod);
        app.MapGet("/api/public/client/info", GetPublicClientInfo);
        app.MapGet("/api/public/client/download", DownloadPublicClient);

        // ---- World / backups ----
        app.MapGet("/api/world", GetWorld);
        app.MapPost("/api/world/new", CreateWorld);
        app.MapGet("/api/worlds", GetSavedWorlds);
        app.MapPost("/api/worlds", SaveWorld);
        app.MapPost("/api/worlds/import", ImportSavedWorld);
        app.MapDelete("/api/world/current", DeleteCurrentWorld);
        app.MapPost("/api/worlds/{name}/load", LoadSavedWorld);
        app.MapGet("/api/worlds/{name}/download", DownloadSavedWorld);
        app.MapDelete("/api/worlds/{name}", DeleteSavedWorld);
        app.MapPost("/api/world/import", ImportWorld);
        app.MapGet("/api/world/export", ExportWorld);
        app.MapGet("/api/backups", GetBackups);
        app.MapPost("/api/backups", CreateBackup);
        app.MapGet("/api/backups/{name}/download", DownloadBackup);
        app.MapPost("/api/backups/{name}/restore", RestoreBackup);
        app.MapDelete("/api/backups/{name}", DeleteBackup);

        // ---- WireGuard peers ----
        app.MapGet("/api/peers", GetPeers);
        app.MapGet("/api/peers/status", GetWireGuardStatus);
        app.MapPost("/api/peers", CreatePeer);
        app.MapGet("/api/peers/self", GetSelfPeer);
        app.MapGet("/api/peers/{id:int}/config", GetPeerConfig);
        app.MapDelete("/api/peers/{id:int}", DeletePeer);
    }

    // ---------- Auth ----------

    private static IResult Login(LoginRequest req, PanelStore store)
    {
        if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrEmpty(req.Password))
            return Err("Username and password are required.", 400);
        var found = store.GetUserWithHashByUsername(req.Username.Trim());
        if (found == null || !PasswordHasher.Verify(req.Password, found.Value.PasswordHash))
            return Err("Invalid username or password.", 401);
        if (found.Value.User.Status == UserStatus.Disabled)
            return Err("Account access has been revoked by the server admin.", 403);
        var token = store.CreateSession(found.Value.User.Id);
        return Ok(new LoginResponse(token, found.Value.User));
    }

    private static IResult Register(RegisterRequest req, PanelStore store)
    {
        if (!store.GetRegistrationOpen())
            return Err("Registration is currently closed by the server admin.", 403);
        if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrEmpty(req.Password))
            return Err("Username and password are required.");
        try
        {
            var user = store.CreateUser(req.Username, req.Password, Roles.User, UserStatus.Pending);
            return Results.Json(user, statusCode: StatusCodes.Status201Created);
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return Err("Username already exists.", 409);
        }
    }

    private static IResult AuthConfig(PanelStore store)
    {
        return Ok(new RegistrationConfig(store.GetRegistrationOpen()));
    }

    private static IResult SetRegistration(HttpContext ctx, RegistrationSettingsRequest req, PanelStore store)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        store.SetRegistrationOpen(req.Open);
        return Ok(new RegistrationConfig(req.Open));
    }

    private static IResult Logout(HttpContext ctx, PanelStore store)
    {
        var token = ApiAuth.GetToken(ctx);
        if (!string.IsNullOrEmpty(token)) store.DeleteSession(token);
        return Ok(new CommandResult(true, "Logged out."));
    }

    private static IResult Me(HttpContext ctx, PanelStore store)
    {
        if (ApiAuth.Authorize(ctx, store, false, out var user) is { } err) return err;
        return Ok(user);
    }

    private static IResult ChangePassword(HttpContext ctx, ChangePasswordRequest req, PanelStore store)
    {
        if (ApiAuth.Authorize(ctx, store, false, out var user) is { } err) return err;
        var hash = store.GetPasswordHash(user.Id);
        if (hash == null || string.IsNullOrEmpty(req.CurrentPassword) || !PasswordHasher.Verify(req.CurrentPassword, hash))
            return Err("Current password is incorrect.", 400);
        try
        {
            store.SetPassword(user.Id, req.NewPassword);
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
        return Ok(new CommandResult(true, "Password changed. Please log in again."));
    }

    // ---------- Users ----------

    private static IResult GetUsers(HttpContext ctx, PanelStore store)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Ok(store.GetUsers());
    }

    private static async Task<IResult> SetOwnKleiId(HttpContext ctx, SetKleiIdRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out var user) is { } err) return err;
        try { store.SetUserKleiId(user.Id, req.KleiId); }
        catch (ArgumentException ex) { return Err(ex.Message); }
        await SyncAdminListAsync(store, control, ct).ConfigureAwait(false);
        return Ok(store.GetUserById(user.Id));
    }

    private static IResult HeartbeatPresence(HttpContext ctx, PresenceHeartbeatRequest req, PanelStore store)
    {
        if (ApiAuth.Authorize(ctx, store, false, out var user) is { } err) return err;
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote != null && remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        var ip = remote?.ToString();
        var localIp = string.IsNullOrWhiteSpace(req.LocalIp) ? null : req.LocalIp.Trim();
        if (localIp is { Length: > 64 }) localIp = localIp[..64];
        var steam = string.IsNullOrWhiteSpace(req.SteamPlaying) ? null : req.SteamPlaying.Trim();
        if (steam is { Length: > 120 }) steam = steam[..120];
        if (user.KleiId == null && !string.IsNullOrWhiteSpace(req.KleiId))
        {
            try { store.SetUserKleiId(user.Id, req.KleiId); } catch { /* ignore invalid client value */ }
        }
        store.UpsertPresence(user.Id, ip ?? string.Empty, localIp, steam, req.DstRunning ?? false);
        return Ok(new CommandResult(true, "Presence updated."));
    }

    private static IResult GetPresence(HttpContext ctx, PanelStore store)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        var now = DateTimeOffset.UtcNow;
        var presences = store.GetPresences();
        var peers = store.GetPeers().Where(p => p.UserId.HasValue).GroupBy(p => p.UserId!.Value).ToDictionary(g => g.Key, g => g.First());
        var list = new List<PresenceDto>();
        foreach (var user in store.GetUsers())
        {
            presences.TryGetValue(user.Id, out var p);
            var has = p.LastSeen != default;
            peers.TryGetValue(user.Id, out var peer);
            var appOpen = has && (now - p.LastSeen).TotalSeconds <= 45;
            list.Add(new PresenceDto(
                user.Id,
                has ? p.Ip : null,
                has ? p.LocalIp : null,
                has ? p.LastSeen : null,
                appOpen,
                has ? p.SteamPlaying : null,
                has && p.DstRunning,
                has && p.DstRunning,
                peer?.Address));
        }
        return Ok(list);
    }

    private static async Task<IResult> CreateUser(HttpContext ctx, CreateUserRequest req, PanelStore store, IServerControl control, PanelOptions opt, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out var caller) is { } err) return err;
        UserDto created;
        try
        {
            var role = Validation.NormalizeRole(req.Role);
            created = store.CreateUser(req.Username, req.Password, role, UserStatus.Approved, caller.Username);
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return Err("Username already exists.", 409);
        }

        // Mod-created accounts are approved immediately and get their WireGuard peer provisioned
        // in offline mode (including Mods and the Main mod).
        var (error, approved, _) = await ApproveUserCore(created.Id, store, control, opt, caller, ct).ConfigureAwait(false);
        if (error != null)
        {
            foreach (var p in store.GetPeers().Where(p => p.UserId == created.Id)) store.DeletePeer(p.Id);
            store.DeleteUser(created.Id);
            try { await control.ApplyWireGuardAsync(store.GetPeers(), ct).ConfigureAwait(false); } catch { /* best effort */ }
            return error;
        }
        return Results.Json(approved ?? created, statusCode: 201);
    }

    private static async Task<IResult> ApproveUser(HttpContext ctx, int id, PanelStore store, IServerControl control, PanelOptions opt, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out var caller) is { } err) return err;
        var target = store.GetUserById(id);
        if (target == null) return Err("User not found.", 404);
        if (target.IsOwner && caller.Id != target.Id) return Err("The main mod account cannot be modified by another account.");
        var (error, approved, _) = await ApproveUserCore(id, store, control, opt, caller, ct).ConfigureAwait(false);
        if (error != null) return error;
        await SyncAdminListAsync(store, control, ct).ConfigureAwait(false);
        return Ok(approved);
    }

    private static async Task<IResult> ChangeUserRole(HttpContext ctx, int id, ChangeRoleRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out var caller) is { } err) return err;
        if (caller.Id == id) return Err("You cannot change your own role.");
        var target = store.GetUserById(id);
        if (target == null) return Err("User not found.", 404);
        if (target.IsOwner) return Err("The main mod role cannot be changed.");
        string role;
        try { role = Validation.NormalizeRole(req.Role); }
        catch (ArgumentException ex) { return Err(ex.Message); }
        store.SetUserRole(id, role);
        await SyncAdminListAsync(store, control, ct).ConfigureAwait(false);
        return Ok(store.GetUserById(id));
    }

    private static async Task<IResult> SetUserKleiId(HttpContext ctx, int id, SetKleiIdRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out var caller) is { } err) return err;
        var target = store.GetUserById(id);
        if (target == null) return Err("User not found.", 404);
        if (target.IsOwner && caller.Id != target.Id) return Err("The main mod account cannot be modified by another account.");
        try { store.SetUserKleiId(id, req.KleiId); }
        catch (ArgumentException ex) { return Err(ex.Message); }
        await SyncAdminListAsync(store, control, ct).ConfigureAwait(false);
        return Ok(store.GetUserById(id));
    }

    private static async Task<IResult> RevokeUser(HttpContext ctx, int id, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out var caller) is { } err) return err;
        if (caller.Id == id) return Err("You cannot revoke your own account.");
        var target = store.GetUserById(id);
        if (target == null) return Err("User not found.", 404);
        if (target.IsOwner) return Err("The main mod account cannot be revoked.");

        var peers = store.GetPeers().Where(p => p.UserId == id).ToList();
        foreach (var p in peers) store.DeletePeer(p.Id);
        store.SetUserStatus(id, UserStatus.Disabled);
        await SyncAdminListAsync(store, control, ct).ConfigureAwait(false);
        var offline = (await control.GetJoinInfoAsync(ct).ConfigureAwait(false)).RequiresTunnel;
        if (offline)
        {
            var applied = await control.ApplyWireGuardAsync(store.GetPeers(), ct).ConfigureAwait(false);
            if (!applied.Success)
                return Command(new CommandResult(false, applied.Output, $"Account {target.Username} revoked, but WireGuard apply failed: {applied.Error ?? applied.Output}"));
        }
        return Ok(new CommandResult(true, offline
            ? $"Approval revoked for {target.Username}. WireGuard peer removed ({peers.Count})."
            : $"Approval revoked for {target.Username}."));
    }

    private static async Task<IResult> DeleteUser(HttpContext ctx, int id, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out var caller) is { } err) return err;
        if (caller.Id == id) return Err("You cannot delete your own account.");
        var target = store.GetUserById(id);
        if (target == null) return Err("User not found.", 404);
        if (target.IsOwner) return Err("The main mod account cannot be deleted.");

        var peers = store.GetPeers().Where(p => p.UserId == id).ToList();
        foreach (var p in peers) store.DeletePeer(p.Id);
        store.DeleteUser(id);
        await SyncAdminListAsync(store, control, ct).ConfigureAwait(false);
        if ((await control.GetJoinInfoAsync(ct).ConfigureAwait(false)).RequiresTunnel)
        {
            var applied = await control.ApplyWireGuardAsync(store.GetPeers(), ct).ConfigureAwait(false);
            if (!applied.Success)
                return Command(new CommandResult(false, applied.Output, $"User deleted, but WireGuard apply failed: {applied.Error ?? applied.Output}"));
        }
        return Ok(new CommandResult(true, $"Deleted user {target.Username}."));
    }

    private static IResult ResetPassword(HttpContext ctx, int id, ResetPasswordRequest req, PanelStore store)
    {
        if (ApiAuth.Authorize(ctx, store, true, out var caller) is { } err) return err;
        var target = store.GetUserById(id);
        if (target == null) return Err("User not found.", 404);
        if (target.IsOwner && caller.Id != target.Id) return Err("The main mod account cannot be modified by another account.");
        try
        {
            store.SetPassword(id, req.NewPassword);
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
        return Ok(new CommandResult(true, $"Password reset for {target.Username}."));
    }

    // ---------- Health / status ----------

    private static async Task<IResult> GetJoinInfo(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out var user) is { } err) return err;
        if (user.Status == UserStatus.Pending)
            return Err("Your account is pending admin approval. Server details unlock after the admin approves you.", 403);
        if (user.Status != UserStatus.Approved)
            return Err("Account is not approved.", 403);
        return Ok(await control.GetJoinInfoAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> Health(PanelOptions opt, PanelStore store, IServerControl control, CancellationToken ct)
    {
        try
        {
            var status = await control.GetStatusAsync(ct).ConfigureAwait(false);
            var join = await control.GetJoinInfoAsync(ct).ConfigureAwait(false);
            var health = new HealthDto(
                "ok",
                opt.Version,
                opt.Mock,
                status.Master.Active,
                status.Mode,
                join.ClusterName,
                store.GetMods().Count,
                string.IsNullOrWhiteSpace(opt.PublicUrl) ? null : opt.PublicUrl);
            return Ok(health);
        }
        catch
        {
            return Ok(new HealthDto("degraded", opt.Version, opt.Mock, false, "Unknown", opt.ClusterName, store.GetMods().Count, null));
        }
    }

    private static async Task<IResult> GetStatus(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        return Ok(await control.GetStatusAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> Start(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        await SyncAdminListAsync(store, control, ct).ConfigureAwait(false);
        return Command(await control.StartAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> Stop(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.StopAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> Restart(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.RestartAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SetMode(HttpContext ctx, ModeRequest req, PanelStore store, IServerControl control, PanelOptions opt, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out var caller) is { } err) return err;
        if (string.IsNullOrWhiteSpace(req.Mode) ||
            !Enum.TryParse<ServerMode>(req.Mode, ignoreCase: true, out var mode))
            return Err("Mode must be 'online' or 'offline'.");
        var result = await control.SetModeAsync(mode, ct).ConfigureAwait(false);
        await SyncAdminListAsync(store, control, ct).ConfigureAwait(false);
        if (!result.Success || mode != ServerMode.Offline) return Command(result);
        foreach (var account in store.GetUsers().Where(u =>
                     u.Status == UserStatus.Approved &&
                     store.GetPeerByUserId(u.Id) == null &&
                     store.GetPeerByName(u.Username) == null))
        {
            var (approveError, _, _) = await ApproveUserCore(account.Id, store, control, opt, caller, ct).ConfigureAwait(false);
            if (approveError != null)
                return Command(new CommandResult(false, result.Output, $"Mode set to offline, but provisioning peer for {account.Username} failed: {approveError}"));
        }
        var applied = await control.ApplyWireGuardAsync(store.GetPeers(), ct).ConfigureAwait(false);
        if (!applied.Success)
            return Command(new CommandResult(false, applied.Output, "Mode set to offline, but applying approved peers to WireGuard failed: " + (applied.Error ?? applied.Output)));
        return Command(new CommandResult(true, result.Output));
    }

    private static async Task<IResult> GetClusterSettings(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Ok(await control.GetClusterSettingsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SaveClusterName(HttpContext ctx, ClusterNameRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        var name = (req.Name ?? string.Empty).Trim();
        if (name.Length < 1 || name.Length > 80 || name.Any(char.IsControl))
            return Err("Server name must be 1-80 printable characters.");
        var result = await control.SetClusterNameAsync(name, ct).ConfigureAwait(false);
        return Command(result);
    }

    private static async Task<IResult> SaveClusterToken(HttpContext ctx, ClusterTokenRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        var token = (req.Token ?? string.Empty).Trim();
        if (token.Length < 16 || token.Length > 2048 || token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return Err("That does not look like a Klei cluster token. Paste only the token string.");
        var result = await control.SetClusterTokenAsync(token, ct).ConfigureAwait(false);
        return Command(result);
    }

    private static async Task<IResult> GetLogs(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        var shard = ctx.Request.Query["shard"].ToString();
        if (string.IsNullOrWhiteSpace(shard)) shard = "Master";
        if (!shard.Equals("Master", StringComparison.OrdinalIgnoreCase) && !shard.Equals("Caves", StringComparison.OrdinalIgnoreCase))
            return Err("Shard must be Master or Caves.");
        if (!int.TryParse(ctx.Request.Query["lines"], out var lines)) lines = 200;
        var text = await control.GetLogsAsync(shard, Math.Clamp(lines, 1, 2000), ct).ConfigureAwait(false);
        return Results.Text(text ?? string.Empty, "text/plain; charset=utf-8");
    }

    private static async Task<IResult> Console(HttpContext ctx, ConsoleRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out var caller) is { } err) return err;
        if (string.IsNullOrWhiteSpace(req.Shard) ||
            (!req.Shard.Equals("Master", StringComparison.OrdinalIgnoreCase) && !req.Shard.Equals("Caves", StringComparison.OrdinalIgnoreCase)))
            return Err("Shard must be Master or Caves.");
        if (string.IsNullOrWhiteSpace(req.Command) || req.Command.Length > 1000 || req.Command.Contains('\n') || req.Command.Contains('\r'))
            return Err("Invalid console command.");
        if (!ApiAuth.IsOwner(caller) && !ModConsoleCommandAllowed(req.Command))
            return Err("That command is only allowed for the main mod. Regular mods can use the curated c_* list.", 403);
        return Command(await control.SendConsoleAsync(req.Shard, req.Command, ct).ConfigureAwait(false));
    }

    private static bool ModConsoleCommandAllowed(string command)
    {
        var cmd = command.Trim();
        if (cmd.StartsWith("c_", StringComparison.OrdinalIgnoreCase))
        {
            // Regular Mods can run curated gameplay/server console commands but not raw Lua escapes.
            if (System.Text.RegularExpressions.Regex.IsMatch(cmd, @"\b(os|io|package|debug|load|loadstring|dofile|require|setfenv|getfenv|rawset|rawget)\b|;|`|\bTheSim\b|\b_?G\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return false;
            return System.Text.RegularExpressions.Regex.IsMatch(cmd, @"^c_[A-Za-z0-9_]+\s*\(");
        }
        return false;
    }

    private static async Task<IResult> GetUpdates(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        var force = bool.TryParse(ctx.Request.Query["force"], out var parsedForce) && parsedForce
            || ctx.Request.Query["force"] == "1";
        return Ok(await control.GetUpdateInfoAsync(force, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> UpdateServer(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.UpdateServerAsync(ct).ConfigureAwait(false));
    }

    // ---------- Saved worlds ----------

    private static async Task<IResult> GetSavedWorlds(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        return Ok(await control.ListSavedWorldsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> ImportSavedWorld(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out var user) is { } err) return err;
        if (user.Status != UserStatus.Approved)
            return Err("An approved player account is required to import worlds.", 403);
        if (!ctx.Request.HasFormContentType) return Err("Expected multipart/form-data upload.");
        var form = await ctx.Request.ReadFormAsync(ct).ConfigureAwait(false);
        var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
        if (file == null) return Err("No file uploaded (field name 'file').");
        if (file.Length == 0) return Err("Uploaded world archive is empty.");
        if (file.Length > 300L * 1024 * 1024) return Err("World archive is larger than 300 MB.");
        var suggestedName = form["name"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(suggestedName)) suggestedName = Path.GetFileNameWithoutExtension(file.FileName);
        await using var stream = file.OpenReadStream();
        return Command(await control.ImportSavedWorldAsync(stream, suggestedName, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SaveWorld(HttpContext ctx, SaveWorldRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        try { Validation.ValidateName(req.Name, "world name"); }
        catch (ArgumentException ex) { return Err(ex.Message); }
        return Command(await control.SaveWorldAsync(req.Name, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> DeleteCurrentWorld(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.DeleteCurrentWorldAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> LoadSavedWorld(HttpContext ctx, string name, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        var result = await control.LoadWorldAsync(name, ct).ConfigureAwait(false);
        if (result.Success) await SyncEnabledModsAsync(control, store, ct).ConfigureAwait(false);
        return Command(result);
    }

    private static async Task<IResult> DownloadSavedWorld(HttpContext ctx, string name, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        try
        {
            var stream = await control.OpenSavedWorldAsync(name, ct).ConfigureAwait(false);
            return Results.Stream(stream, "application/zip", name + ".zip");
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidOperationException)
        {
            return Err(ex.Message, ex is FileNotFoundException ? 404 : 400);
        }
    }

    private static async Task<IResult> DeleteSavedWorld(HttpContext ctx, string name, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.DeleteSavedWorldAsync(name, ct).ConfigureAwait(false));
    }

    // ---------- Hosting settings / presets / mods ----------

    private static async Task<IResult> GetHostingSettings(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        return Ok(await control.GetHostingSettingsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SaveHostingSettings(HttpContext ctx, SaveHostingSettingsRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        var result = await control.SaveHostingSettingsAsync(req, ct).ConfigureAwait(false);
        if (result.Success) await SyncEnabledModsAsync(control, store, ct).ConfigureAwait(false);
        return Command(result);
    }

    public static async Task SyncEnabledModsAsync(IServerControl control, PanelStore store, CancellationToken ct = default)
    {
        try
        {
            var settings = await control.GetHostingSettingsAsync(ct).ConfigureAwait(false);
            var available = store.GetMods().Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var enabled = (settings.EnabledMods ?? new List<string>())
                .Where(available.Contains)
                .ToList();
            store.SetEnabledMods(enabled);
        }
        catch
        {
            // Best effort: the DB mirror is only used for public/player mod listings.
        }
    }

    private static async Task<IResult> GetHostingPresets(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        return Ok(await control.GetHostingPresetsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SaveHostingPreset(HttpContext ctx, SaveHostingPresetRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.SaveHostingPresetAsync(req, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> DeleteHostingPreset(HttpContext ctx, string name, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.DeleteHostingPresetAsync(name, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> ApplyHostingPreset(HttpContext ctx, string name, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        var result = await control.ApplyHostingPresetAsync(name, ct).ConfigureAwait(false);
        if (result.Success) await SyncEnabledModsAsync(control, store, ct).ConfigureAwait(false);
        return Command(result);
    }

    private static async Task<IResult> GenerateHostingWorld(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        SaveHostingSettingsRequest? settings = null;
        if (ctx.Request.ContentLength is > 0)
        {
            try { settings = await ctx.Request.ReadFromJsonAsync<SaveHostingSettingsRequest>(ct).ConfigureAwait(false); }
            catch { return Err("Invalid hosting settings payload."); }
        }
        var result = await control.RegenerateWorldAsync(settings, ct).ConfigureAwait(false);
        if (result.Success) await SyncEnabledModsAsync(control, store, ct).ConfigureAwait(false);
        return Command(result);
    }

    private static async Task<IResult> GetRollbackInfo(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        return Ok(await control.GetRollbackInfoAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> RollbackWorld(HttpContext ctx, RollbackRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.RollbackAsync(req.Count, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetHostingMods(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        var enabled = store.GetMods().Where(m => m.Enabled).Select(m => m.Name).ToList();
        return Ok(await control.GetModSettingsAsync(enabled, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SaveHostingMods(HttpContext ctx, SaveModSettingsRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        var updates = req.Mods ?? new List<ModSettingsUpdateRequest>();
        try
        {
            foreach (var update in updates) Validation.ValidateModName(update.Name);
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
        var result = await control.SaveModSettingsAsync(updates, ct).ConfigureAwait(false);
        if (result.Success)
        {
            var enabled = updates.Where(u => u.Enabled).Select(u => u.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            store.SetEnabledMods(enabled);
        }
        return Command(result);
    }

    // ---------- Config ----------

    private static async Task<IResult> GetConfig(HttpContext ctx, string file, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        try
        {
            return Ok(await control.GetConfigAsync(file, ct).ConfigureAwait(false));
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
    }

    private static async Task<IResult> SaveConfig(HttpContext ctx, string file, SaveConfigRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        try
        {
            return Command(await control.SaveConfigAsync(file, req.Content, ct).ConfigureAwait(false));
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
    }

    // ---------- Mods ----------

    private static IResult GetMods(HttpContext ctx, PanelStore store)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        return Ok(store.GetMods());
    }

    private static IResult GetPublicMods(PanelStore store)
    {
        return Ok(store.GetMods());
    }

    private static IResult GetPublicClientInfo(PanelOptions opt)
    {
        var path = opt.ClientAppPath;
        var available = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        long size = 0;
        if (available)
        {
            try { size = new FileInfo(path).Length; } catch { available = false; }
        }
        return Ok(new
        {
            available,
            fileName = "DST Hosting Player.exe",
            sizeBytes = size,
            version = opt.Version,
            downloadUrl = "/api/public/client/download"
        });
    }

    private static IResult DownloadPublicClient(PanelOptions opt)
    {
        var path = opt.ClientAppPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Results.NotFound(new ApiError("Player client app is not uploaded on this server. Run Install/Update Panel from the latest Admin app."));
        return Results.File(path, "application/octet-stream", "DST Hosting Player.exe", enableRangeProcessing: true);
    }

    public static void BackfillModMetadata(PanelStore store, PanelOptions opt)
    {
        if (!Directory.Exists(opt.ModsDir)) return;
        foreach (var dir in Directory.GetDirectories(opt.ModsDir))
        {
            var name = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.')) continue;
            var infoPath = Path.Combine(dir, "modinfo.lua");
            if (!File.Exists(infoPath)) continue;
            try
            {
                var info = ModInfoParser.Parse(File.ReadAllText(infoPath));
                var workshopId = name.StartsWith("workshop-", StringComparison.OrdinalIgnoreCase) && name.Length > 9 && name[9..].All(char.IsDigit)
                    ? name[9..]
                    : null;
                store.BackfillModMetadata(name, info.Version, info.Author, workshopId, info.Name, info.Description);
            }
            catch { /* keep existing metadata for this mod */ }
        }
    }

    private static async Task<IResult> UploadMod(HttpContext ctx, PanelStore store, PanelOptions opt, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        if (!ctx.Request.HasFormContentType) return Err("Expected multipart/form-data upload.");
        var form = await ctx.Request.ReadFormAsync(ct).ConfigureAwait(false);
        var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
        if (file == null) return Err("No file uploaded (field name 'file').");
        var suggestedName = form["name"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(suggestedName)) suggestedName = file.FileName;
        try
        {
            await using var stream = file.OpenReadStream();
            var imported = ModArchive.ImportModZip(stream, suggestedName, opt.ModsDir);
            var mod = store.UpsertMod(imported.Name, imported.Sha256, imported.SizeBytes, imported.HasModInfo,
                imported.Version, imported.Author, imported.WorkshopId, imported.DisplayName, imported.Description);
            // Uploading adds/replaces the mod in the server library. It only touches the
            // active world when that world already selected this mod (an update).
            try
            {
                var settings = await control.GetHostingSettingsAsync(ct).ConfigureAwait(false);
                if ((settings.EnabledMods ?? new List<string>()).Any(n => n.Equals(imported.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    var applied = await control.ApplyHostingModsAsync(settings.EnabledMods!, ct).ConfigureAwait(false);
                    if (applied.Success)
                    {
                        var status = await control.GetStatusAsync(ct).ConfigureAwait(false);
                        if (status.Master.Active || status.Caves.Active)
                            await control.RestartAsync(ct).ConfigureAwait(false);
                    }
                }
            }
            catch { /* library upload still succeeds even if syncing the active world fails */ }
            return Results.Json(mod, statusCode: 201);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        {
            return Err(ex.Message);
        }
    }

    private static async Task<IResult> EnableMods(HttpContext ctx, EnableModsRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        var enabled = (req.Enabled ?? new List<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var existing = store.GetMods();
        foreach (var name in enabled)
        {
            if (!existing.Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return Err($"Unknown mod '{name}'.");
        }
        var result = await control.EnableModsAsync(enabled, ct).ConfigureAwait(false);
        if (result.Success) store.SetEnabledMods(enabled);
        return Command(result);
    }

    private static async Task<IResult> DeleteMod(HttpContext ctx, string name, PanelStore store, IServerControl control, PanelOptions opt, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        try
        {
            Validation.ValidateModName(name);
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
        var mod = store.GetMod(name);
        if (mod == null) return Err("Mod not found.", 404);
        var settings = await control.GetHostingSettingsAsync(ct).ConfigureAwait(false);
        var remaining = (settings.EnabledMods ?? new List<string>())
            .Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var result = await control.ApplyHostingModsAsync(remaining, ct).ConfigureAwait(false);
        if (!result.Success) return Command(result);
        store.SetEnabledMods(remaining);

        try
        {
            var dir = Validation.SafeCombine(opt.ModsDir, mod.Name);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            var zip = Path.Combine(opt.ModsDir, mod.Name + ".zip");
            if (File.Exists(zip)) File.Delete(zip);
            var serverDir = Path.Combine(opt.ServerDir, "mods", mod.Name);
            if (Directory.Exists(serverDir)) Directory.Delete(serverDir, recursive: true);
            store.DeleteModRecord(mod.Name);
        }
        catch (Exception ex)
        {
            return Err("Mod removed from config but file cleanup failed: " + ex.Message, 500);
        }
        try
        {
            var status = await control.GetStatusAsync(ct).ConfigureAwait(false);
            if (status.Master.Active || status.Caves.Active)
            {
                var restart = await control.RestartAsync(ct).ConfigureAwait(false);
                if (!restart.Success)
                    return Command(new CommandResult(false, $"Mod {mod.Name} deleted, but restart failed: {restart.Error ?? restart.Output}"));
            }
        }
        catch { /* file deletion already succeeded */ }
        return Ok(new CommandResult(true, $"Deleted mod {mod.Name} from the server library and current world selection."));
    }

    private static IResult DownloadMod(string name, HttpContext ctx, PanelStore store, PanelOptions opt)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        return DownloadModCore(name, store, opt);
    }

    private static IResult DownloadPublicMod(string name, HttpContext ctx, PanelStore store, PanelOptions opt)
    {
        var inline = ctx.Request.Query.ContainsKey("inline");
        return DownloadModCore(name, store, opt, inline);
    }

    private static IResult DownloadModCore(string name, PanelStore store, PanelOptions opt, bool inline = false)
    {
        try
        {
            Validation.ValidateModName(name);
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
        var mod = store.GetMod(name);
        if (mod == null) return Err("Mod not found.", 404);
        var zip = Validation.SafeCombine(opt.ModsDir, mod.Name + ".zip");
        if (!File.Exists(zip)) return Err("Mod archive not found.", 404);
        return inline
            ? Results.File(zip, "application/zip")
            : Results.File(zip, "application/zip", mod.Name + ".zip");
    }

    // ---------- World ----------

    private static async Task<IResult> GetWorld(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        return Ok(await control.GetWorldAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> CreateWorld(HttpContext ctx, WorldCreateRequest req, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.CreateWorldAsync(req, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> ImportWorld(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        if (!ctx.Request.HasFormContentType) return Err("Expected multipart/form-data upload.");
        var form = await ctx.Request.ReadFormAsync(ct).ConfigureAwait(false);
        var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
        if (file == null) return Err("No file uploaded (field name 'file').");
        await using var stream = file.OpenReadStream();
        return Command(await control.ImportWorldAsync(stream, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> ExportWorld(HttpContext ctx, PanelStore store, IServerControl control, PanelOptions opt, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        try
        {
            ctx.Response.ContentType = "application/zip";
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"world-{opt.ClusterName}.zip\"";
            await control.ExportWorldAsync(ctx.Response.Body, ct).ConfigureAwait(false);
            return Results.Empty;
        }
        catch (Exception ex)
        {
            if (!ctx.Response.HasStarted) return Err(ex.Message, 500);
            throw;
        }
    }

    // ---------- Backups ----------

    private static async Task<IResult> GetBackups(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        return Ok(await control.ListBackupsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> CreateBackup(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        try
        {
            return Ok(await control.CreateBackupAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            return Err(ex.Message, 500);
        }
    }

    private static async Task<IResult> DownloadBackup(HttpContext ctx, string name, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out _) is { } err) return err;
        try
        {
            var stream = await control.OpenBackupAsync(name, ct).ConfigureAwait(false);
            return Results.Stream(stream, "application/zip", name);
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidOperationException)
        {
            return Err(ex.Message, ex is FileNotFoundException ? 404 : 400);
        }
    }

    private static async Task<IResult> RestoreBackup(HttpContext ctx, string name, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.RestoreBackupAsync(name, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> DeleteBackup(HttpContext ctx, string name, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, true, out _) is { } err) return err;
        return Command(await control.DeleteBackupAsync(name, ct).ConfigureAwait(false));
    }

    // ---------- WireGuard peers ----------

    private static IResult GetPeers(HttpContext ctx, PanelStore store, PanelOptions opt)
    {
        if (ApiAuth.AuthorizeOwner(ctx, store, out _) is { } err) return err;
        return Ok(ToPeerDtos(store, opt));
    }

    private static List<PeerDto> ToPeerDtos(PanelStore store, PanelOptions opt)
    {
        var users = store.GetUsers().ToDictionary(u => u.Id);
        return store.GetPeers().Select(p =>
        {
            bool? approved = null;
            if (p.UserId.HasValue && users.TryGetValue(p.UserId.Value, out var u))
                approved = u.Status == UserStatus.Approved;
            return new PeerDto(p.Id, p.Name, p.Address, p.PublicKey, p.Enabled, p.CreatedAt, p.UserId, approved);
        }).ToList();
    }

    private static async Task<IResult> GetWireGuardStatus(HttpContext ctx, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.AuthorizeOwner(ctx, store, out _) is { } err) return err;
        return Results.Text(await control.GetWireGuardStatusAsync(ct).ConfigureAwait(false) ?? string.Empty, "text/plain; charset=utf-8");
    }

    private static async Task<IResult> CreatePeer(HttpContext ctx, CreatePeerRequest req, PanelStore store, IServerControl control, PanelOptions opt, CancellationToken ct)
    {
        if (ApiAuth.AuthorizeOwner(ctx, store, out _) is { } err) return err;
        string name;
        try
        {
            name = Validation.ValidateName(req.Name?.Trim(), "peer name");
        }
        catch (ArgumentException ex)
        {
            return Err(ex.Message);
        }
        var existing = store.GetPeers();
        if (existing.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return Err("A peer with that name already exists.", 409);

        string address;
        try
        {
            address = AllocatePeerAddress(opt, existing);
        }
        catch (Exception ex)
        {
            return Err(ex.Message, 409);
        }

        try
        {
            var serverKeys = await control.GetOrCreateServerWireGuardKeyAsync(ct).ConfigureAwait(false);
            var peerKeys = await control.GenerateWireGuardKeyPairAsync(ct).ConfigureAwait(false);
            var linkedUser = store.GetUsers().FirstOrDefault(u => u.Username.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (linkedUser != null && store.GetPeerByUserId(linkedUser.Id) != null)
                return Err("That user already has a WireGuard peer.", 409);
            var added = store.AddPeer(name, address, peerKeys.PublicKey, peerKeys.PrivateKey, linkedUser?.Id);
            var peers = store.GetPeers();
            var applied = await control.ApplyWireGuardAsync(peers, ct).ConfigureAwait(false);
            if (!applied.Success)
            {
                store.DeletePeer(added.Id);
                await control.ApplyWireGuardAsync(store.GetPeers(), ct).ConfigureAwait(false);
                return Command(new CommandResult(false, applied.Output, "WireGuard apply failed: " + (applied.Error ?? applied.Output)));
            }
            var config = BuildPeerConfig(added, serverKeys.PublicKey, opt);
            return Results.Json(new PeerConfigDto(added.Name, added.Address + "/24", config), statusCode: 201);
        }
        catch (Exception ex)
        {
            return Err(ex.Message, 500);
        }
    }

    private static string AllocatePeerAddress(PanelOptions opt, List<PeerRecord> existing)
    {
        var serverIp = opt.WireGuardAddress.Split('/')[0];
        var parts = serverIp.Split('.');
        if (parts.Length != 4) throw new InvalidOperationException("WireGuard address is invalid.");
        var prefix = $"{parts[0]}.{parts[1]}.{parts[2]}.";
        var used = existing.Select(p => p.Address.Split('/')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 2; i <= 254; i++)
        {
            var candidate = prefix + i;
            if (!used.Contains(candidate)) return candidate;
        }
        throw new InvalidOperationException("No free WireGuard peer addresses in the /24.");
    }

    private static string BuildPeerConfig(PeerRecord peer, string serverPublicKey, PanelOptions opt)
    {
        var host = ResolvePublicHost(opt);
        var serverAddress = opt.WireGuardAddress.Split('/')[0];
        var parts = serverAddress.Split('.');
        var subnet = parts.Length == 4 ? $"{parts[0]}.{parts[1]}.{parts[2]}.0/24" : $"{serverAddress}/24";
        return $"""
            [Interface]
            PrivateKey = {peer.PrivateKey}
            Address = {peer.Address}/24

            [Peer]
            PublicKey = {serverPublicKey}
            Endpoint = {host}:{opt.WireGuardPort}
            AllowedIPs = {subnet}
            PersistentKeepalive = 25

            """;
    }

    private static string ResolvePublicHost(PanelOptions opt)
    {
        if (!string.IsNullOrWhiteSpace(opt.PublicHost)) return opt.PublicHost;
        if (!string.IsNullOrWhiteSpace(opt.PublicUrl) && Uri.TryCreate(opt.PublicUrl, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return uri.Host;
        return "YOUR_VPS_IP";
    }

    private static async Task<IResult> GetPeerConfig(HttpContext ctx, int id, PanelStore store, IServerControl control, PanelOptions opt, CancellationToken ct)
    {
        if (ApiAuth.AuthorizeOwner(ctx, store, out _) is { } err) return err;
        var peer = store.GetPeer(id);
        if (peer == null) return Err("Peer not found.", 404);
        var serverKeys = await control.GetOrCreateServerWireGuardKeyAsync(ct).ConfigureAwait(false);
        return Ok(new PeerConfigDto(peer.Name, peer.Address + "/24", BuildPeerConfig(peer, serverKeys.PublicKey, opt)));
    }

    private static async Task<IResult> GetSelfPeer(HttpContext ctx, PanelStore store, IServerControl control, PanelOptions opt, CancellationToken ct)
    {
        if (ApiAuth.Authorize(ctx, store, false, out var user) is { } err) return err;
        if (user.Status == UserStatus.Pending)
            return Err("Your account is pending admin approval. WireGuard access is locked until the admin approves you.", 403);
        if (user.Status == UserStatus.Disabled)
            return Err("Your account access has been revoked by the server admin.", 403);
        if (user.Status != UserStatus.Approved)
            return Err("Account is not approved.", 403);
        var joinInfo = await control.GetJoinInfoAsync(ct).ConfigureAwait(false);
        if (!joinInfo.RequiresTunnel)
            return Err("WireGuard is only used in offline mode. This server is online: join directly with the server password.", 409);
        var peer = store.GetPeerByUserId(user.Id) ?? store.GetPeerByName(user.Username);
        if (peer == null) return Err("No WireGuard peer is assigned to your account yet.", 404);
        var serverKeys = await control.GetOrCreateServerWireGuardKeyAsync(ct).ConfigureAwait(false);
        return Ok(new PeerConfigDto(peer.Name, peer.Address + "/24", BuildPeerConfig(peer, serverKeys.PublicKey, opt)));
    }

    private static async Task<(IResult? Error, UserDto? User, PeerRecord? Peer)> ApproveUserCore(
        int id, PanelStore store, IServerControl control, PanelOptions opt, UserDto caller, CancellationToken ct)
    {
        var target = store.GetUserById(id);
        if (target == null) return (Err("User not found.", 404), null, null);

        var joinInfo = await control.GetJoinInfoAsync(ct).ConfigureAwait(false);
        if (!joinInfo.RequiresTunnel)
        {
            store.SetUserStatus(id, UserStatus.Approved, caller.Username);
            return (null, store.GetUserById(id), null);
        }

        PeerRecord? peer = store.GetPeerByUserId(id);
        var created = false;
        var attached = false;
        try
        {
            if (peer == null)
            {
                var unlinked = store.GetPeers().FirstOrDefault(p =>
                    p.UserId == null && p.Name.Equals(target.Username, StringComparison.OrdinalIgnoreCase));
                if (unlinked != null)
                {
                    store.AttachPeerToUser(unlinked.Id, id);
                    peer = store.GetPeer(unlinked.Id);
                    attached = true;
                }
                else
                {
                    if (store.GetPeers().Any(p => p.Name.Equals(target.Username, StringComparison.OrdinalIgnoreCase)))
                        return (Err("A peer with the same name already exists and is linked to another account.", 409), null, null);
                    await control.GetOrCreateServerWireGuardKeyAsync(ct).ConfigureAwait(false);
                    var keys = await control.GenerateWireGuardKeyPairAsync(ct).ConfigureAwait(false);
                    var address = AllocatePeerAddress(opt, store.GetPeers());
                    peer = store.AddPeer(target.Username, address, keys.PublicKey, keys.PrivateKey, id);
                    created = true;
                }
            }

            var applied = await control.ApplyWireGuardAsync(store.GetPeers(), ct).ConfigureAwait(false);
            if (!applied.Success)
            {
                if (created && peer != null) store.DeletePeer(peer.Id);
                else if (attached && peer != null) store.DetachPeerFromUser(peer.Id);
                await control.ApplyWireGuardAsync(store.GetPeers(), ct).ConfigureAwait(false);
                return (Command(new CommandResult(false, applied.Output, "WireGuard apply failed: " + (applied.Error ?? applied.Output))), null, null);
            }

            store.SetUserStatus(id, UserStatus.Approved, caller.Username);
            return (null, store.GetUserById(id), peer);
        }
        catch (Exception ex)
        {
            if (created && peer != null) { try { store.DeletePeer(peer.Id); } catch { /* ignore */ } }
            else if (attached && peer != null) { try { store.DetachPeerFromUser(peer.Id); } catch { /* ignore */ } }
            try { await control.ApplyWireGuardAsync(store.GetPeers(), ct).ConfigureAwait(false); } catch { /* ignore */ }
            return (Err(ex.Message, 500), null, null);
        }
    }

    public static async Task EnsureApprovedPeersAsync(PanelStore store, IServerControl control, PanelOptions opt, CancellationToken ct = default)
    {
        try
        {
            var join = await control.GetJoinInfoAsync(ct).ConfigureAwait(false);
            if (!join.RequiresTunnel) return;
            var users = store.GetUsers();
            var caller = users.FirstOrDefault(u => u.IsOwner) ?? users.FirstOrDefault(u => u.Role.Equals(Roles.Mod, StringComparison.OrdinalIgnoreCase));
            if (caller == null) return;
            foreach (var user in users.Where(u => u.Status == UserStatus.Approved))
            {
                if (store.GetPeerByUserId(user.Id) != null || store.GetPeerByName(user.Username) != null) continue;
                await ApproveUserCore(user.Id, store, control, opt, caller, ct).ConfigureAwait(false);
            }
        }
        catch { /* peer provisioning is best effort; mode switch and approvals retry it */ }
    }

    public static async Task SyncAdminListAsync(PanelStore store, IServerControl control, CancellationToken ct = default)
    {
        try { await control.SyncAdminListAsync(store.GetGameAdminKleiIds(), ct).ConfigureAwait(false); }
        catch { /* adminlist sync is best effort */ }
    }

    private static async Task<IResult> DeletePeer(HttpContext ctx, int id, PanelStore store, IServerControl control, CancellationToken ct)
    {
        if (ApiAuth.AuthorizeOwner(ctx, store, out _) is { } err) return err;
        var peer = store.GetPeer(id);
        if (peer == null) return Err("Peer not found.", 404);
        store.DeletePeer(id);
        if ((await control.GetJoinInfoAsync(ct).ConfigureAwait(false)).RequiresTunnel)
        {
            var applied = await control.ApplyWireGuardAsync(store.GetPeers(), ct).ConfigureAwait(false);
            if (!applied.Success)
                return Command(new CommandResult(false, applied.Output, "Peer deleted from panel, but WireGuard apply failed: " + (applied.Error ?? applied.Output)));
        }
        return Ok(new CommandResult(true, $"Deleted peer {peer.Name}."));
    }
}

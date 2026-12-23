using System.Globalization;
using Microsoft.Data.Sqlite;
using DSTHosting.Core;

namespace DSTHosting.Panel;

public sealed class PanelStore
{
    private readonly string _connectionString;

    public string DbPath { get; }

    public PanelStore(PanelOptions options)
    {
        Directory.CreateDirectory(options.DataDir);
        DbPath = Path.Combine(options.DataDir, "panel.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();
        Initialize();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void Initialize()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS users (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                username TEXT NOT NULL UNIQUE COLLATE NOCASE,
                password_hash TEXT NOT NULL,
                role TEXT NOT NULL,
                status TEXT NOT NULL DEFAULT 'approved',
                approved_by TEXT NULL,
                approved_at TEXT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS sessions (
                token_hash TEXT PRIMARY KEY,
                user_id INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS peers (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                address TEXT NOT NULL UNIQUE,
                public_key TEXT NOT NULL,
                private_key TEXT NOT NULL,
                enabled INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL,
                user_id INTEGER NULL
            );
            CREATE TABLE IF NOT EXISTS mods (
                name TEXT PRIMARY KEY COLLATE NOCASE,
                sha256 TEXT NOT NULL,
                size_bytes INTEGER NOT NULL,
                uploaded_at TEXT NOT NULL,
                enabled INTEGER NOT NULL DEFAULT 0,
                has_modinfo INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS presence (
                user_id INTEGER PRIMARY KEY,
                last_seen TEXT NOT NULL,
                ip TEXT NULL,
                local_ip TEXT NULL,
                steam_playing TEXT NULL,
                dst_running INTEGER NOT NULL DEFAULT 0,
                FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE
            );
            """;
        cmd.ExecuteNonQuery();

        // Migrate databases created by v1.
        EnsureColumn(conn, "users", "status", "TEXT NOT NULL DEFAULT 'approved'");
        EnsureColumn(conn, "users", "approved_by", "TEXT NULL");
        EnsureColumn(conn, "users", "approved_at", "TEXT NULL");
        EnsureColumn(conn, "peers", "user_id", "INTEGER NULL");
        EnsureColumn(conn, "mods", "version", "TEXT NULL");
        EnsureColumn(conn, "mods", "author", "TEXT NULL");
        EnsureColumn(conn, "mods", "workshop_id", "TEXT NULL");
        EnsureColumn(conn, "mods", "display_name", "TEXT NULL");
        EnsureColumn(conn, "mods", "description", "TEXT NULL");
        EnsureColumn(conn, "users", "is_owner", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(conn, "users", "klei_id", "TEXT NULL");

        using (var index = conn.CreateCommand())
        {
            // One staff role only: legacy 'admin' and 'moderator' accounts become 'mod'.
            index.CommandText = "UPDATE users SET role = 'mod' WHERE lower(role) IN ('admin','administrator','moderator','moderators','mods');";
            index.ExecuteNonQuery();
            index.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS idx_peers_user ON peers(user_id) WHERE user_id IS NOT NULL;";
            index.ExecuteNonQuery();
            // Link pre-approval peers to matching usernames once.
            index.CommandText = """
                UPDATE peers
                SET user_id = (
                    SELECT users.id FROM users
                    WHERE users.username = peers.name COLLATE NOCASE
                    LIMIT 1
                )
                WHERE user_id IS NULL
                  AND EXISTS (SELECT 1 FROM users WHERE users.username = peers.name COLLATE NOCASE);
                """;
            index.ExecuteNonQuery();
            index.CommandText = "INSERT OR IGNORE INTO settings(key, value) VALUES ('registration_open', 'true');";
            index.ExecuteNonQuery();
            // The first mod account is the protected main mod/owner.
            index.CommandText = """
                UPDATE users SET is_owner = 1
                WHERE id = (SELECT MIN(id) FROM users WHERE role = 'mod')
                  AND NOT EXISTS (SELECT 1 FROM users WHERE is_owner = 1);
                """;
            index.ExecuteNonQuery();
        }
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string column, string definition)
    {
        using (var check = conn.CreateCommand())
        {
            check.CommandText = $"PRAGMA table_info({table});";
            using var reader = check.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase)) return;
            }
        }
        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        alter.ExecuteNonQuery();
    }

    // ---------- Settings ----------

    public string GetSetting(string key, string defaultValue)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = @k;";
        cmd.Parameters.AddWithValue("@k", key);
        return cmd.ExecuteScalar() as string ?? defaultValue;
    }

    public void SetSetting(string key, string value)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO settings(key, value) VALUES (@k, @v) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        cmd.Parameters.AddWithValue("@k", key);
        cmd.Parameters.AddWithValue("@v", value);
        cmd.ExecuteNonQuery();
    }

    public bool GetRegistrationOpen() =>
        !GetSetting("registration_open", "true").Equals("false", StringComparison.OrdinalIgnoreCase);

    public void SetRegistrationOpen(bool open) => SetSetting("registration_open", open ? "true" : "false");

    // ---------- Users / auth ----------

    public (string Username, string? GeneratedPassword) EnsureBootstrapAdmin(PanelOptions options)
    {
        if (CountUsers() > 0) return (string.Empty, null);
        var username = string.IsNullOrWhiteSpace(options.BootstrapAdminUser) ? "admin" : options.BootstrapAdminUser;
        var password = options.BootstrapAdminPassword;
        string? generated = null;
        if (string.IsNullOrWhiteSpace(password))
        {
            password = TokenGenerator.CreateToken(12).Replace("-", "").Replace("_", "")[..16];
            generated = password;
        }
        Validation.ValidateUsername(username);
        Validation.ValidatePassword(password);
        var owner = CreateUser(username, password, Roles.Mod);
        SetUserOwner(owner.Id, true);
        return (username, generated);
    }

    public int CountUsers()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM users;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public int CountMods()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM users WHERE role = @role AND status = 'approved';";
        cmd.Parameters.AddWithValue("@role", Roles.Mod);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private const string UserSelect = "SELECT id, username, role, status, created_at, approved_at, is_owner, klei_id FROM users";

    public List<UserDto> GetUsers()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = UserSelect + " ORDER BY id;";
        var list = new List<UserDto>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadUser(reader));
        return list;
    }

    public UserDto? GetUserById(int id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = UserSelect + " WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadUser(reader) : null;
    }

    public UserDto? GetUserByUsername(string username)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = UserSelect + " WHERE username = @u;";
        cmd.Parameters.AddWithValue("@u", username);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadUser(reader) : null;
    }

    public (UserDto User, string PasswordHash)? GetUserWithHashByUsername(string username)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, username, role, status, created_at, approved_at, is_owner, klei_id, password_hash FROM users WHERE username = @u;";
        cmd.Parameters.AddWithValue("@u", username);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var user = ReadUser(reader);
        return (user, reader.GetString(8));
    }

    public string? GetPasswordHash(int userId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT password_hash FROM users WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", userId);
        return cmd.ExecuteScalar() as string;
    }

    public UserDto CreateUser(string username, string password, string role, string status = UserStatus.Approved, string? approvedBy = null)
    {
        username = Validation.ValidateUsername(username);
        Validation.ValidatePassword(password);
        role = Validation.NormalizeRole(role);
        var validStatus = status is UserStatus.Pending or UserStatus.Approved or UserStatus.Disabled ? status : UserStatus.Pending;
        var now = DateTimeOffset.UtcNow;
        var approvedAt = validStatus == UserStatus.Approved ? now : (DateTimeOffset?)null;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO users(username, password_hash, role, status, approved_by, approved_at, created_at)
            VALUES (@u, @p, @r, @s, @ab, @aa, @c);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("@u", username);
        cmd.Parameters.AddWithValue("@p", PasswordHasher.Hash(password));
        cmd.Parameters.AddWithValue("@r", role);
        cmd.Parameters.AddWithValue("@s", validStatus);
        cmd.Parameters.AddWithValue("@ab", (object?)approvedBy ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@aa", approvedAt.HasValue ? approvedAt.Value.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
        cmd.Parameters.AddWithValue("@c", now.ToString("O", CultureInfo.InvariantCulture));
        var id = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        return new UserDto(id, username, role, validStatus, now, approvedAt);
    }

    public void SetUserOwner(int id, bool owner)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE users SET is_owner = @o WHERE id = @id;";
        cmd.Parameters.AddWithValue("@o", owner ? 1 : 0);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void SetUserRole(int id, string role)
    {
        role = Validation.NormalizeRole(role);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE users SET role = @r WHERE id = @id;";
        cmd.Parameters.AddWithValue("@r", role);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void SetUserKleiId(int id, string? kleiId)
    {
        var normalized = string.IsNullOrWhiteSpace(kleiId) ? null : kleiId.Trim();
        if (normalized != null && !System.Text.RegularExpressions.Regex.IsMatch(normalized, @"^KU_[A-Za-z0-9_]+$"))
            throw new ArgumentException("Klei ID must look like KU_xxxxxxxx.");
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE users SET klei_id = @k WHERE id = @id;";
        cmd.Parameters.AddWithValue("@k", (object?)normalized ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public List<string> GetGameAdminKleiIds()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT klei_id FROM users WHERE status = 'approved' AND role = 'mod' AND klei_id IS NOT NULL AND klei_id <> '' ORDER BY id;";
        var ids = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetString(0));
        return ids;
    }

    public void UpsertPresence(int userId, string ip, string? localIp, string? steamPlaying, bool dstRunning)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO presence(user_id, last_seen, ip, local_ip, steam_playing, dst_running)
            VALUES (@u, @t, @ip, @lip, @sp, @d)
            ON CONFLICT(user_id) DO UPDATE SET
                last_seen = excluded.last_seen,
                ip = excluded.ip,
                local_ip = excluded.local_ip,
                steam_playing = excluded.steam_playing,
                dst_running = excluded.dst_running;
            """;
        cmd.Parameters.AddWithValue("@u", userId);
        cmd.Parameters.AddWithValue("@t", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@ip", (object?)ip ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@lip", (object?)localIp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@sp", (object?)steamPlaying ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@d", dstRunning ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public Dictionary<int, (string? Ip, string? LocalIp, DateTimeOffset LastSeen, string? SteamPlaying, bool DstRunning)> GetPresences()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT user_id, ip, local_ip, last_seen, steam_playing, dst_running FROM presence;";
        var map = new Dictionary<int, (string? Ip, string? LocalIp, DateTimeOffset LastSeen, string? SteamPlaying, bool DstRunning)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetInt32(0)] = (
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt32(5) != 0);
        }
        return map;
    }

    public void SetUserStatus(int id, string status, string? approvedBy = null)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        if (status == UserStatus.Approved)
        {
            cmd.CommandText = "UPDATE users SET status = @s, approved_by = @ab, approved_at = @aa WHERE id = @id;";
            cmd.Parameters.AddWithValue("@ab", (object?)approvedBy ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@aa", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
        else
        {
            cmd.CommandText = "UPDATE users SET status = @s, approved_by = NULL, approved_at = NULL WHERE id = @id;";
        }
        cmd.Parameters.AddWithValue("@s", status);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void DeleteUser(int id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM users WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void SetPassword(int userId, string newPassword)
    {
        Validation.ValidatePassword(newPassword);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE users SET password_hash = @p WHERE id = @id;";
        cmd.Parameters.AddWithValue("@p", PasswordHasher.Hash(newPassword));
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
        DeleteSessionsForUser(userId);
    }

    public string CreateSession(int userId, int days = 30)
    {
        var token = TokenGenerator.CreateToken(32);
        var hash = Validation.ToSha256Hex(token);
        var now = DateTimeOffset.UtcNow;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO sessions(token_hash, user_id, created_at, expires_at) VALUES (@t, @u, @c, @e);";
        cmd.Parameters.AddWithValue("@t", hash);
        cmd.Parameters.AddWithValue("@u", userId);
        cmd.Parameters.AddWithValue("@c", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@e", now.AddDays(days).ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        return token;
    }

    public UserDto? GetUserByToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var hash = Validation.ToSha256Hex(token);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT u.id, u.username, u.role, u.status, u.created_at, u.approved_at, u.is_owner, u.klei_id, s.expires_at
            FROM sessions s JOIN users u ON u.id = s.user_id
            WHERE s.token_hash = @t;
            """;
        cmd.Parameters.AddWithValue("@t", hash);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var expires = DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture);
        if (expires <= DateTimeOffset.UtcNow)
        {
            reader.Close();
            DeleteSessionByHash(hash);
            return null;
        }
        return ReadUser(reader);
    }

    public void DeleteSession(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        DeleteSessionByHash(Validation.ToSha256Hex(token));
    }

    private void DeleteSessionByHash(string hash)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM sessions WHERE token_hash = @t;";
        cmd.Parameters.AddWithValue("@t", hash);
        cmd.ExecuteNonQuery();
    }

    public void DeleteSessionsForUser(int userId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM sessions WHERE user_id = @id;";
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
    }

    // ---------- Peers ----------

    private const string PeerSelect = "SELECT id, name, address, public_key, private_key, enabled, created_at, user_id FROM peers";

    public List<PeerRecord> GetPeers()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = PeerSelect + " ORDER BY id;";
        var list = new List<PeerRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadPeer(reader));
        return list;
    }

    public PeerRecord? GetPeer(int id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = PeerSelect + " WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadPeer(reader) : null;
    }

    public PeerRecord? GetPeerByName(string name)
    {
        return GetPeers().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Enabled);
    }

    public PeerRecord? GetPeerByUserId(int userId)
    {
        return GetPeers().FirstOrDefault(p => p.UserId == userId);
    }

    public PeerRecord AddPeer(string name, string address, string publicKey, string privateKey, int? userId = null)
    {
        var now = DateTimeOffset.UtcNow;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO peers(name, address, public_key, private_key, enabled, created_at, user_id)
            VALUES (@n, @a, @pub, @priv, 1, @c, @u);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("@n", name);
        cmd.Parameters.AddWithValue("@a", address);
        cmd.Parameters.AddWithValue("@pub", publicKey);
        cmd.Parameters.AddWithValue("@priv", privateKey);
        cmd.Parameters.AddWithValue("@c", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@u", (object?)userId ?? DBNull.Value);
        var id = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        return new PeerRecord(id, name, address, publicKey, privateKey, true, now, userId);
    }

    public void DeletePeer(int id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM peers WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void AttachPeerToUser(int peerId, int userId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE peers SET user_id = @u WHERE id = @p;";
        cmd.Parameters.AddWithValue("@u", userId);
        cmd.Parameters.AddWithValue("@p", peerId);
        cmd.ExecuteNonQuery();
    }

    public void DetachPeerFromUser(int peerId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE peers SET user_id = NULL WHERE id = @p;";
        cmd.Parameters.AddWithValue("@p", peerId);
        cmd.ExecuteNonQuery();
    }

    private static PeerRecord ReadPeer(SqliteDataReader reader)
    {
        return new PeerRecord(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetInt32(5) != 0,
            DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
            reader.IsDBNull(7) ? null : reader.GetInt32(7));
    }

    // ---------- Mods ----------

    public List<ModDto> GetMods()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, sha256, size_bytes, uploaded_at, enabled, has_modinfo, version, author, workshop_id, display_name, description FROM mods ORDER BY name;";
        var list = new List<ModDto>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var name = reader.GetString(0);
            list.Add(new ModDto(
                name,
                reader.GetString(1),
                reader.GetInt64(2),
                DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                reader.GetInt32(4) != 0,
                reader.GetInt32(5) != 0,
                $"/api/public/mods/{Uri.EscapeDataString(name)}/download",
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10)));
        }
        return list;
    }

    public ModDto? GetMod(string name)
    {
        return GetMods().FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public ModDto UpsertMod(string name, string sha256, long sizeBytes, bool hasModInfo,
        string? version = null, string? author = null, string? workshopId = null, string? displayName = null, string? description = null)
    {
        var now = DateTimeOffset.UtcNow;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO mods(name, sha256, size_bytes, uploaded_at, enabled, has_modinfo, version, author, workshop_id, display_name, description)
            VALUES (@n, @s, @z, @c, 0, @h, @v, @a, @w, @d, @desc)
            ON CONFLICT(name) DO UPDATE SET
                sha256 = excluded.sha256,
                size_bytes = excluded.size_bytes,
                uploaded_at = excluded.uploaded_at,
                has_modinfo = excluded.has_modinfo,
                version = excluded.version,
                author = excluded.author,
                workshop_id = excluded.workshop_id,
                display_name = excluded.display_name,
                description = excluded.description;
            """;
        cmd.Parameters.AddWithValue("@n", name);
        cmd.Parameters.AddWithValue("@s", sha256);
        cmd.Parameters.AddWithValue("@z", sizeBytes);
        cmd.Parameters.AddWithValue("@c", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@h", hasModInfo ? 1 : 0);
        cmd.Parameters.AddWithValue("@v", (object?)version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@a", (object?)author ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@w", (object?)workshopId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@d", (object?)displayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@desc", (object?)description ?? DBNull.Value);
        cmd.ExecuteNonQuery();
        return GetMod(name)!;
    }

    public void BackfillModMetadata(string name, string? version, string? author, string? workshopId, string? displayName, string? description)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE mods SET
                version = COALESCE(@v, version),
                author = COALESCE(@a, author),
                workshop_id = COALESCE(@w, workshop_id),
                display_name = COALESCE(@d, display_name),
                description = COALESCE(@desc, description)
            WHERE name = @n;
            """;
        cmd.Parameters.AddWithValue("@n", name);
        cmd.Parameters.AddWithValue("@v", (object?)version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@a", (object?)author ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@w", (object?)workshopId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@d", (object?)displayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@desc", (object?)description ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void SetModEnabled(string name, bool enabled)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE mods SET enabled = @e WHERE name = @n;";
        cmd.Parameters.AddWithValue("@e", enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@n", name);
        cmd.ExecuteNonQuery();
    }

    public void SetEnabledMods(IReadOnlyCollection<string> enabledNames)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using (var reset = conn.CreateCommand())
        {
            reset.Transaction = tx;
            reset.CommandText = "UPDATE mods SET enabled = 0;";
            reset.ExecuteNonQuery();
        }
        foreach (var name in enabledNames)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE mods SET enabled = 1 WHERE name = @n;";
            cmd.Parameters.AddWithValue("@n", name);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void DeleteModRecord(string name)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM mods WHERE name = @n;";
        cmd.Parameters.AddWithValue("@n", name);
        cmd.ExecuteNonQuery();
    }

    private static UserDto ReadUser(SqliteDataReader reader)
    {
        return new UserDto(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
            reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
            !reader.IsDBNull(6) && reader.GetInt32(6) != 0,
            reader.FieldCount > 7 && !reader.IsDBNull(7) ? reader.GetString(7) : null);
    }
}

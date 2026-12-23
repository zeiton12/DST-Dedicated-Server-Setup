using System.IO.Compression;
using DSTHosting.Core;
using Microsoft.Data.Sqlite;
using DSTHosting.Panel;
using Xunit;

namespace DSTHosting.Tests;

public class PanelTests
{
    private static PanelOptions MakeOptions(string root) => new()
    {
        DataDir = Path.Combine(root, "data"),
        ServerDir = Path.Combine(root, "server"),
        KleiDir = Path.Combine(root, "klei"),
        ClusterName = "Cluster_1",
        Mock = true,
        BootstrapAdminUser = "admin",
        BootstrapAdminPassword = "secret123",
        WireGuardAddress = "10.8.0.1/24",
        WireGuardPort = 51820,
        PublicHost = "203.0.113.10"
    };

    [Fact]
    public void Store_BootstrapAdmin_Users_And_Sessions()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var store = new PanelStore(options);
            var boot = store.EnsureBootstrapAdmin(options);
            Assert.Equal("admin", boot.Username);
            Assert.Null(boot.GeneratedPassword);

            var found = store.GetUserWithHashByUsername("admin");
            Assert.NotNull(found);
            Assert.True(PasswordHasher.Verify("secret123", found!.Value.PasswordHash));

            var user = store.CreateUser("player1", "hunter22", Roles.User);
            Assert.Equal(Roles.User, user.Role);
            Assert.ThrowsAny<Exception>(() => store.CreateUser("player1", "another1", Roles.User));

            var token = store.CreateSession(user.Id);
            var sessionUser = store.GetUserByToken(token);
            Assert.NotNull(sessionUser);
            Assert.Equal("player1", sessionUser!.Username);

            store.DeleteSession(token);
            Assert.Null(store.GetUserByToken(token));

            store.SetPassword(user.Id, "newpass1");
            var updated = store.GetUserWithHashByUsername("player1");
            Assert.True(PasswordHasher.Verify("newpass1", updated!.Value.PasswordHash));

            store.DeleteUser(user.Id);
            Assert.Null(store.GetUserById(user.Id));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Store_Registration_Status_And_Peer_Linkage()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var store = new PanelStore(options);
            store.EnsureBootstrapAdmin(options);
            Assert.True(store.GetRegistrationOpen());
            store.SetRegistrationOpen(false);
            Assert.False(store.GetRegistrationOpen());
            store.SetRegistrationOpen(true);

            var pending = store.CreateUser("pending1", "secret1", Roles.User, UserStatus.Pending);
            Assert.Equal(UserStatus.Pending, pending.Status);
            Assert.Null(pending.ApprovedAt);
            Assert.Equal(UserStatus.Pending, store.GetUserByUsername("pending1")!.Status);

            var peer = store.AddPeer("pending1", "10.8.0.2", "pub", "priv", pending.Id);
            Assert.Equal(pending.Id, store.GetPeerByUserId(pending.Id)!.UserId);

            store.SetUserStatus(pending.Id, UserStatus.Approved, "admin");
            var approved = store.GetUserById(pending.Id)!;
            Assert.Equal(UserStatus.Approved, approved.Status);
            Assert.NotNull(approved.ApprovedAt);

            store.DetachPeerFromUser(peer.Id);
            Assert.Null(store.GetPeerByUserId(pending.Id));
            store.DeletePeer(peer.Id);

            store.SetUserStatus(pending.Id, UserStatus.Disabled);
            var disabled = store.GetUserById(pending.Id)!;
            Assert.Equal(UserStatus.Disabled, disabled.Status);
            Assert.Null(disabled.ApprovedAt);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Store_Peers_And_Mods()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var store = new PanelStore(options);
            store.EnsureBootstrapAdmin(options);
            var p1 = store.AddPeer("alice", "10.8.0.2", "pub1", "priv1");
            var p2 = store.AddPeer("bob", "10.8.0.3", "pub2", "priv2");
            Assert.Equal(2, store.GetPeers().Count);
            Assert.Equal("bob", store.GetPeerByName("BOB")!.Name);
            store.DeletePeer(p1.Id);
            Assert.Single(store.GetPeers());
            Assert.Equal(p2.Id, store.GetPeer(p2.Id)!.Id);

            store.UpsertMod("coolmod", "abc123", 100, true);
            store.UpsertMod("other", "def456", 200, true);
            store.SetEnabledMods(new[] { "coolmod" });
            var mods = store.GetMods();
            Assert.True(mods.Single(m => m.Name == "coolmod").Enabled);
            Assert.False(mods.Single(m => m.Name == "other").Enabled);
            store.DeleteModRecord("other");
            Assert.Single(store.GetMods());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_World_Backup_Mods_And_Status()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);

            var initial = await control.GetStatusAsync();
            Assert.True(initial.Mock);
            Assert.False(initial.Master.Active);

            var started = await control.StartAsync();
            Assert.True(started.Success);
            var status = await control.GetStatusAsync();
            Assert.True(status.Master.Active);
            Assert.Contains(status.Ports, p => p.Port == 10999 && p.Listening);

            var stopped = await control.StopAsync();
            Assert.True(stopped.Success);

            var world = await control.CreateWorldAsync(new WorldCreateRequest("SURVIVAL_TOGETHER", EnableCaves: true, Seed: "s1"));
            Assert.True(world.Success, world.Error);
            Assert.True(File.Exists(Path.Combine(options.MasterDir, "worldgenoverride.lua")));
            Assert.True(File.Exists(Path.Combine(options.CavesDir, "worldgenoverride.lua")));
            var worldInfo = await control.GetWorldAsync();
            Assert.Equal("SURVIVAL_TOGETHER", worldInfo.Preset);
            Assert.True(worldInfo.CavesEnabled);

            // Create a mod in the store then enable it.
            Directory.CreateDirectory(options.ModsDir);
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var e = zip.CreateEntry("mymod/modinfo.lua");
                    using var s = e.Open();
                    var b = System.Text.Encoding.UTF8.GetBytes("name = 'mymod'");
                    s.Write(b);
                }
                ms.Position = 0;
                ModArchive.ImportModZip(ms, "mymod.zip", options.ModsDir);
            }
            var enabled = await control.EnableModsAsync(new[] { "mymod" });
            Assert.True(enabled.Success, enabled.Error);
            var ov = Path.Combine(options.MasterDir, "modoverrides.lua");
            Assert.True(File.Exists(ov));
            Assert.Contains("mymod", File.ReadAllText(ov));
            Assert.True(Directory.Exists(Path.Combine(options.ServerDir, "mods", "mymod")));

            var backup = await control.CreateBackupAsync();
            var backups = await control.ListBackupsAsync();
            Assert.Contains(backups, b => b.Name == backup.Name);
            var restored = await control.RestoreBackupAsync(backup.Name);
            Assert.True(restored.Success, restored.Error);

            var mode = await control.SetModeAsync(ServerMode.Offline);
            Assert.True(mode.Success, mode.Error);
            Assert.Contains("offline_cluster = true", File.ReadAllText(Path.Combine(options.ClusterDir, "cluster.ini")));

            var console = await control.SendConsoleAsync("Master", "c_announce(\"hi\")");
            Assert.True(console.Success, console.Error);
            var logs = await control.GetLogsAsync("Master", 50);
            Assert.Contains("c_announce", logs);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Store_MigratesLegacyAdminAndModeratorRowsToMod()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            Directory.CreateDirectory(options.DataDir);
            using (var conn = new SqliteConnection($"Data Source={Path.Combine(options.DataDir, "panel.db")};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE users (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        username TEXT NOT NULL UNIQUE COLLATE NOCASE,
                        password_hash TEXT NOT NULL,
                        role TEXT NOT NULL,
                        created_at TEXT NOT NULL
                    );
                    INSERT INTO users(username, password_hash, role, created_at) VALUES ('oldadmin', 'h', 'admin', '2026-01-01T00:00:00Z');
                    INSERT INTO users(username, password_hash, role, created_at) VALUES ('oldmod', 'h', 'moderator', '2026-01-01T00:00:00Z');
                    INSERT INTO users(username, password_hash, role, created_at) VALUES ('oldplayer', 'h', 'user', '2026-01-01T00:00:00Z');
                    """;
                cmd.ExecuteNonQuery();
            }

            var store = new PanelStore(options);
            var oldAdmin = store.GetUserByUsername("oldadmin")!;
            var oldMod = store.GetUserByUsername("oldmod")!;
            var oldPlayer = store.GetUserByUsername("oldplayer")!;
            Assert.Equal(Roles.Mod, oldAdmin.Role);
            Assert.True(oldAdmin.IsOwner);
            Assert.Equal(Roles.Mod, oldMod.Role);
            Assert.False(oldMod.IsOwner);
            Assert.Equal(Roles.User, oldPlayer.Role);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Store_Roles_Owner_KleiId_AdminList_And_Presence()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var store = new PanelStore(options);
            store.EnsureBootstrapAdmin(options);
            var owner = store.GetUserByUsername("admin")!;
            Assert.True(owner.IsOwner);
            Assert.Equal(Roles.Mod, owner.Role);

            var mod = store.CreateUser("mod1", "secret1", Roles.Mod);
            Assert.Equal(Roles.Mod, mod.Role);
            Assert.Equal(Roles.Mod, store.CreateUser("mod2", "secret1", "admin").Role);
            Assert.Equal(Roles.Mod, store.CreateUser("mod3", "secret1", "moderator").Role);
            Assert.False(mod.IsOwner);
            store.SetUserKleiId(mod.Id, "KU_mod123");
            store.SetUserKleiId(owner.Id, "KU_owner123");
            var player = store.CreateUser("player1", "secret1", Roles.User);
            store.SetUserKleiId(player.Id, "KU_player123");
            Assert.Throws<ArgumentException>(() => store.SetUserKleiId(player.Id, "bad-id"));

            var admins = store.GetGameAdminKleiIds();
            Assert.Contains("KU_owner123", admins);
            Assert.Contains("KU_mod123", admins);
            Assert.DoesNotContain("KU_player123", admins);

            var control = new MockServerControl(options);
            var synced = await control.SyncAdminListAsync(admins);
            Assert.True(synced.Success, synced.Error);
            var lines = File.ReadAllLines(Path.Combine(options.ClusterDir, "adminlist.txt"));
            Assert.Contains("KU_owner123", lines);
            Assert.Contains("KU_mod123", lines);

            store.UpsertPresence(mod.Id, "203.0.113.5", "10.8.0.2", "Don't Starve Together", true);
            var presence = store.GetPresences();
            Assert.True(presence.TryGetValue(mod.Id, out var p));
            Assert.Equal("203.0.113.5", p.Ip);
            Assert.Equal("10.8.0.2", p.LocalIp);
            Assert.Equal("Don't Starve Together", p.SteamPlaying);
            Assert.True(p.DstRunning);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void SteamCmdBuildIdParser_HandlesVdfOutputAndErrors()
    {
        var vdf = """
                  Steam Console Client (c) Valve Corporation - version 01/01/2026
                  Loading Steam API...OK
                  Logging in user 'anonymous' to Steam Public...OK
                  Waiting for user info...OK
                  "343050"
                  {
                      "common"
                      {
                          "name" "Don't Starve Together Dedicated Server"
                      }
                      "depots"
                      {
                          "branches"
                          {
                              "public"
                              {
                                  "buildid"    "27588022"
                                  "timeupdated" "1760000000"
                              }
                          }
                      }
                  }
                  """;
        Assert.Equal("27588022", LinuxServerControl.ParseBuildId(vdf));
        Assert.Equal("33221100", LinuxServerControl.ParseBuildId("buildid=33221100\n"));
        Assert.Null(LinuxServerControl.ParseBuildId("ERROR! Failed to request app info (No connection)"));
    }

    [Fact]
    public async Task MockControl_ImportExportWorld()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            await control.CreateWorldAsync(new WorldCreateRequest("COMPLETE_DARKNESS", false));
            using var export = new MemoryStream();
            await control.ExportWorldAsync(export);
            export.Position = 0;

            // Import into a cluster with different options/paths.
            var options2 = MakeOptions(Path.Combine(root, "second"));
            var control2 = new MockServerControl(options2);
            var imported = await control2.ImportWorldAsync(export);
            Assert.True(imported.Success, imported.Error);
            Assert.True(File.Exists(Path.Combine(options2.ClusterDir, "cluster.ini")));
            var info = await control2.GetWorldAsync();
            Assert.Equal("COMPLETE_DARKNESS", info.Preset);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}

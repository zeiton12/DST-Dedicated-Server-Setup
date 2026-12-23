using System.IO.Compression;
using System.Text;
using DSTHosting.Core;
using DSTHosting.Panel;
using Xunit;

namespace DSTHosting.Tests;

public class HostingTests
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
    public void LuaFiles_ParseAndBuildOverrides()
    {
        var lua = LuaFiles.BuildLevelDataOverride("SURVIVAL_TOGETHER", new Dictionary<string, string>
        {
            ["season_start"] = "winter",
            ["rifts_enabled"] = "always",
            ["extrastartingitems"] = "5"
        });
        Assert.Contains("settings_id = \"SURVIVAL_TOGETHER\"", lua);
        Assert.Contains("id = \"SURVIVAL_TOGETHER\"", lua);
        Assert.Contains("name = \"Survival\"", lua);
        Assert.Contains("desc = \"", lua);
        Assert.Contains("location = \"forest\"", lua);
        Assert.True(LuaFiles.IsValidLevelDataOverride(lua));
        Assert.False(LuaFiles.IsValidLevelDataOverride("return { settings_id = \"SURVIVAL_TOGETHER\", overrides = {} }"));
        Assert.Equal("SURVIVAL_TOGETHER", LuaFiles.ParsePreset(lua));
        var parsed = LuaFiles.ParseOverrides(lua);
        Assert.Equal("winter", parsed["season_start"]);
        Assert.Equal("always", parsed["rifts_enabled"]);
        Assert.Equal("5", parsed["extrastartingitems"]);
    }

    [Fact]
    public void ModInfoParser_ReadsOptionsAndOverrides()
    {
        var modinfo = """
            name = "Tuning Example"
            author = "Tester"
            description = "Example config"
            version = '1.2.3'
            configuration_options =
            {
                {
                    name = "damage",
                    label = "Damage Scale",
                    hover = "How hard hits land",
                    options = {
                        { description = "Normal", data = 1 },
                        { description = "Hard", data = 2 },
                    },
                    default = 1,
                },
                {
                    name = "announce",
                    label = "Announce",
                    options = {
                        { description = "Off", data = false },
                        { description = "On", data = true },
                    },
                    default = false,
                },
                {
                    name = "prefix",
                    label = "Prefix",
                    default = "hello",
                },
            }
            """;
        var info = ModInfoParser.Parse(modinfo);
        Assert.Equal("Tuning Example", info.Name);
        Assert.Equal("Tester", info.Author);
        Assert.Equal("1.2.3", info.Version);
        Assert.Equal(3, info.Options.Count);
        var damage = info.Options[0];
        Assert.Equal("select", damage.Type);
        Assert.Equal("1", damage.Default);
        Assert.Equal(2, damage.Choices.Count);
        Assert.Equal("Normal", damage.Choices[0].Label);
        Assert.Equal("2", damage.Choices[1].Value);
        Assert.Equal("select", info.Options[1].Type);
        Assert.Equal("false", info.Options[1].Default);
        Assert.Equal("text", info.Options[2].Type);
        Assert.Equal("hello", info.Options[2].Default);

        var overrides = ModInfoParser.ParseModOverrides("""
            return {
                ["Tuning Example"] = {
                    enabled = true,
                    configuration_options = {
                        ["damage"] = 2,
                        ["announce"] = true,
                        ["prefix"] = "custom",
                    },
                },
            }
            """);
        var state = overrides["Tuning Example"];
        Assert.True(state.Enabled);
        Assert.Equal("2", state.Configuration["damage"]);
        Assert.Equal("true", state.Configuration["announce"]);
        Assert.Equal("custom", state.Configuration["prefix"]);
    }

    [Fact]
    public async Task MockControl_RegenerateWorld_RotatesRandomPasswordWhenBlank()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-world-pass-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            var cluster = new Dictionary<string, string>
            {
                ["cluster_name"] = "Password World", ["cluster_description"] = "", ["visibility"] = "public",
                ["clan_id"] = "", ["game_mode"] = "survival", ["pvp"] = "false", ["max_players"] = "6",
                ["pause_when_empty"] = "true", ["vote_enabled"] = "true", ["cluster_password"] = "old-password",
                ["whitelist_slots"] = "0", ["cluster_language"] = "en", ["tick_rate"] = "15",
                ["max_snapshots"] = "5", ["autosaver_enabled"] = "true", ["console_enabled"] = "true"
            };
            Assert.True((await control.SaveHostingSettingsAsync(new SaveHostingSettingsRequest(cluster, null, null, null, null, null))).Success);
            var blankCluster = new Dictionary<string, string>(cluster) { ["cluster_password"] = "" };
            Assert.True((await control.RegenerateWorldAsync(new SaveHostingSettingsRequest(blankCluster, null, null, null, null, null))).Success);
            var fresh = await control.GetHostingSettingsAsync();
            var generated = fresh.Cluster["cluster_password"];
            Assert.False(string.IsNullOrWhiteSpace(generated));
            Assert.NotEqual("old-password", generated);
            Assert.True(generated.Length >= 8);

            var customCluster = new Dictionary<string, string>(cluster) { ["cluster_password"] = "custom-pass-123" };
            Assert.True((await control.RegenerateWorldAsync(new SaveHostingSettingsRequest(customCluster, null, null, null, null, null))).Success);
            var custom = await control.GetHostingSettingsAsync();
            Assert.Equal("custom-pass-123", custom.Cluster["cluster_password"]);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_SavesAndLoadsWorldSlots()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-world-slots-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            await control.CreateWorldAsync(new WorldCreateRequest("SURVIVAL_TOGETHER", true, "slot-seed"));
            await control.SaveHostingSettingsAsync(new SaveHostingSettingsRequest(
                new Dictionary<string, string> { ["cluster_name"] = "Slot Host", ["visibility"] = "public", ["game_mode"] = "survival", ["pvp"] = "false", ["max_players"] = "6", ["pause_when_empty"] = "true", ["vote_enabled"] = "true", ["cluster_password"] = "", ["whitelist_slots"] = "0", ["cluster_language"] = "en", ["tick_rate"] = "15", ["max_snapshots"] = "5", ["autosaver_enabled"] = "true", ["console_enabled"] = "true", ["cluster_description"] = "", ["clan_id"] = "" },
                "SURVIVAL_TOGETHER", "DST_CAVE", "slot-seed",
                new Dictionary<string, string> { ["krampus"] = "often" },
                new Dictionary<string, string> { ["acidrain_enabled"] = "always" },
                CavesEnabled: true));
            Directory.CreateDirectory(Path.Combine(options.MasterDir, "save"));
            Directory.CreateDirectory(Path.Combine(options.CavesDir, "save"));
            File.WriteAllText(Path.Combine(options.MasterDir, "save", "saveindex"), "world-A");
            File.WriteAllText(Path.Combine(options.CavesDir, "save", "saveindex"), "caves-A");

            var saved = await control.SaveWorldAsync("world-a");
            Assert.True(saved.Success, saved.Error);
            var worlds = await control.ListSavedWorldsAsync();
            var slot = Assert.Single(worlds);
            Assert.Equal("world-a", slot.Name);
            Assert.Equal("SURVIVAL_TOGETHER", slot.MasterPreset);
            Assert.True(slot.CavesEnabled);
            Assert.True(slot.SizeBytes > 0);

            // Change current world, then load slot A back.
            File.WriteAllText(Path.Combine(options.MasterDir, "save", "saveindex"), "world-B");
            File.WriteAllText(Path.Combine(options.CavesDir, "save", "saveindex"), "caves-B");
            var loaded = await control.LoadWorldAsync("world-a");
            Assert.True(loaded.Success, loaded.Error);
            Assert.Equal("world-A", File.ReadAllText(Path.Combine(options.MasterDir, "save", "saveindex")));
            Assert.Equal("caves-A", File.ReadAllText(Path.Combine(options.CavesDir, "save", "saveindex")));
            var after = await control.GetHostingSettingsAsync();
            Assert.Equal("often", after.MasterOverrides["krampus"]);
            Assert.Equal("always", after.CavesOverrides["acidrain_enabled"]);
            Assert.True(after.CavesEnabled);
            Assert.Equal("Slot Host", after.Cluster["cluster_name"]);
            // Loading moves the saved slot to current and archives the replaced world once.
            var slotsAfterLoad = await control.ListSavedWorldsAsync();
            var autoSlot = Assert.Single(slotsAfterLoad);
            Assert.NotEqual("world-a", autoSlot.Name);
            using (var zip = ZipFile.OpenRead(Path.Combine(options.DataDir, "worlds", autoSlot.Name + ".zip")))
            using (var reader = new StreamReader(zip.GetEntry("Master/save/saveindex")!.Open()))
                Assert.Equal("world-B", reader.ReadToEnd());

            // Loading the archived world back moves it too: no duplicate of current remains.
            var loadedAgain = await control.LoadWorldAsync(autoSlot.Name);
            Assert.True(loadedAgain.Success, loadedAgain.Error);
            Assert.Equal("world-B", File.ReadAllText(Path.Combine(options.MasterDir, "save", "saveindex")));
            var slotsAfterSecond = await control.ListSavedWorldsAsync();
            var secondSlot = Assert.Single(slotsAfterSecond);
            Assert.NotEqual(autoSlot.Name, secondSlot.Name);
            using (var zip2 = ZipFile.OpenRead(Path.Combine(options.DataDir, "worlds", secondSlot.Name + ".zip")))
            using (var reader2 = new StreamReader(zip2.GetEntry("Master/save/saveindex")!.Open()))
                Assert.Equal("world-A", reader2.ReadToEnd());

            Assert.True((await control.DeleteSavedWorldAsync(secondSlot.Name)).Success);
            Assert.Empty(await control.ListSavedWorldsAsync());
            var missing = await control.LoadWorldAsync("world-a");
            Assert.False(missing.Success);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_DeleteCurrentWorldRequiresStopAndPreservesSavedSlots()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-delete-current-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            await control.SaveHostingSettingsAsync(new SaveHostingSettingsRequest(
                new Dictionary<string, string> { ["cluster_name"] = "Current Host" }, null, null, null, null, null, CavesEnabled: true));
            var started = await control.StartAsync();
            Assert.True(started.Success, started.Error);
            var saved = await control.SaveWorldAsync("keep-me");
            Assert.True(saved.Success, saved.Error);

            var running = await control.DeleteCurrentWorldAsync();
            Assert.False(running.Success);
            Assert.Contains("Stop the server", running.Error);

            var stopped = await control.StopAsync();
            Assert.True(stopped.Success, stopped.Error);
            var deleted = await control.DeleteCurrentWorldAsync();
            Assert.True(deleted.Success, deleted.Error);
            Assert.False((await control.GetWorldAsync()).WorldExists);
            Assert.False(Directory.Exists(Path.Combine(options.MasterDir, "save")));
            Assert.False(Directory.Exists(Path.Combine(options.CavesDir, "save")));
            var slots = await control.ListSavedWorldsAsync();
            var slot = Assert.Single(slots);
            Assert.Equal("keep-me", slot.Name);

            var deletedAgain = await control.DeleteCurrentWorldAsync();
            Assert.False(deletedAgain.Success);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_SavesHostingSettings_Presets_AndModConfigs()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-hosting-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            var save = await control.SaveHostingSettingsAsync(new SaveHostingSettingsRequest(
                new Dictionary<string, string>
                {
                    ["cluster_name"] = "My Hosted World",
                    ["cluster_description"] = "Testing settings",
                    ["visibility"] = "local_only",
                    ["game_mode"] = "endless",
                    ["pvp"] = "true",
                    ["max_players"] = "12",
                    ["pause_when_empty"] = "false",
                    ["vote_enabled"] = "false",
                    ["cluster_password"] = "pw123",
                    ["whitelist_slots"] = "2",
                    ["cluster_language"] = "en",
                    ["tick_rate"] = "30",
                    ["max_snapshots"] = "8",
                    ["autosaver_enabled"] = "false",
                    ["console_enabled"] = "true",
                    ["clan_id"] = "12345"
                },
                "SURVIVAL_TOGETHER",
                "DST_CAVE",
                "seed-1",
                new Dictionary<string, string> { ["season_start"] = "autumn", ["krampus"] = "often" },
                new Dictionary<string, string> { ["acidrain_enabled"] = "always" },
                CavesEnabled: true));
            Assert.True(save.Success, save.Error);

            var settings = await control.GetHostingSettingsAsync();
            Assert.Equal("My Hosted World", settings.Cluster["cluster_name"]);
            Assert.Equal("local_only", settings.Cluster["visibility"]);
            Assert.Equal("12", settings.Cluster["max_players"]);
            Assert.True(settings.CavesEnabled);
            Assert.Equal("seed-1", settings.Seed);
            Assert.Equal("autumn", settings.MasterOverrides["season_start"]);
            Assert.Equal("often", settings.MasterOverrides["krampus"]);
            Assert.Equal("always", settings.CavesOverrides["acidrain_enabled"]);
            var clusterIni = File.ReadAllText(Path.Combine(options.ClusterDir, "cluster.ini"));
            Assert.Contains("cluster_name = My Hosted World", clusterIni);
            Assert.Contains("lan_only_cluster = true", clusterIni);
            Assert.Contains("shard_enabled = true", clusterIni);
            Assert.Contains("pause_when_empty = false", clusterIni);
        Assert.True(File.Exists(Path.Combine(options.MasterDir, "leveldataoverride.lua")));
        Assert.True(File.Exists(Path.Combine(options.CavesDir, "worldgenoverride.lua")));
        Assert.True(LuaFiles.IsValidLevelDataOverride(File.ReadAllText(Path.Combine(options.MasterDir, "leveldataoverride.lua"))));
        Assert.Contains("location = \"cave\"", File.ReadAllText(Path.Combine(options.CavesDir, "leveldataoverride.lua")));

            var presetSave = await control.SaveHostingPresetAsync(new SaveHostingPresetRequest(
                "Testing Preset", "SURVIVAL_TOGETHER", "DST_CAVE", null,
                new Dictionary<string, string> { ["krampus"] = "never" },
                new Dictionary<string, string> { ["acidrain_enabled"] = "none" }));
            Assert.True(presetSave.Success, presetSave.Error);
            var presets = await control.GetHostingPresetsAsync();
            Assert.Contains(presets, p => p.Name == "Testing Preset" && !p.BuiltIn);
            var applied = await control.ApplyHostingPresetAsync("Testing Preset");
            Assert.True(applied.Success, applied.Error);
            settings = await control.GetHostingSettingsAsync();
            Assert.Equal("never", settings.MasterOverrides["krampus"]);
            Assert.Equal("none", settings.CavesOverrides["acidrain_enabled"]);
            var deleted = await control.DeleteHostingPresetAsync("Testing Preset");
            Assert.True(deleted.Success, deleted.Error);
            Assert.DoesNotContain(await control.GetHostingPresetsAsync(), p => p.Name == "Testing Preset");

            // Build a mod folder with modinfo and save configuration.
            var modDir = Path.Combine(options.ModsDir, "tuningmod");
            Directory.CreateDirectory(modDir);
            File.WriteAllText(Path.Combine(modDir, "modinfo.lua"), """
                name = "Tuning Mod"
                author = "Tester"
                configuration_options =
                {
                    {
                        name = "damage",
                        label = "Damage",
                        options = { { description = "One", data = 1 }, { description = "Two", data = 2 } },
                        default = 1,
                    },
                }
                """);
            var mods = await control.GetModSettingsAsync(new[] { "tuningmod" });
            var mod = Assert.Single(mods);
            Assert.True(mod.Enabled);
            Assert.Equal("Tuning Mod", mod.DisplayName);
            Assert.Equal("1", mod.Values["damage"]);
            var savedMods = await control.SaveModSettingsAsync(new List<ModSettingsUpdateRequest>
            {
                new("tuningmod", true, new Dictionary<string, string> { ["damage"] = "2" })
            });
            Assert.True(savedMods.Success, savedMods.Error);
            var overrides = File.ReadAllText(Path.Combine(options.MasterDir, "modoverrides.lua"));
            Assert.Contains("tuningmod", overrides);
            Assert.Contains("[\"damage\"] = 2", overrides);
            var modsAfter = await control.GetModSettingsAsync(new[] { "tuningmod" });
            Assert.Equal("2", Assert.Single(modsAfter).Values["damage"]);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_ModSelectionIsPerWorldAndRestoredWithOldWorld()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-mod-world-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            foreach (var name in new[] { "mod_a", "mod_b" })
            {
                var dir = Path.Combine(options.ModsDir, name);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "modinfo.lua"), $"name = \"{name}\"");
            }
            await control.CreateWorldAsync(new WorldCreateRequest("SURVIVAL_TOGETHER", true));
            var saveA = await control.SaveHostingSettingsAsync(new SaveHostingSettingsRequest(
                null, null, null, null, null, null, EnabledMods: new List<string> { "mod_a" }));
            Assert.True(saveA.Success, saveA.Error);
            Assert.True(Directory.Exists(Path.Combine(options.ServerDir, "mods", "mod_a")));
            Assert.False(Directory.Exists(Path.Combine(options.ServerDir, "mods", "mod_b")));
            var selected = await control.GetHostingSettingsAsync();
            Assert.Equal(new[] { "mod_a" }, selected.EnabledMods);

            Directory.CreateDirectory(Path.Combine(options.MasterDir, "save"));
            File.WriteAllText(Path.Combine(options.MasterDir, "save", "saveindex"), "old-world");

            // Creating a new world with no mods archives the old world (with mod_a) as a slot.
            var generated = await control.RegenerateWorldAsync(new SaveHostingSettingsRequest(
                null, null, null, null, null, null, EnabledMods: new List<string>()));
            Assert.True(generated.Success, generated.Error);
            var current = await control.GetHostingSettingsAsync();
            Assert.Empty(current.EnabledMods ?? new List<string>());
            var slots = await control.ListSavedWorldsAsync();
            var oldSlot = Assert.Single(slots);
            Assert.Equal(new[] { "mod_a" }, oldSlot.EnabledMods);

            var loaded = await control.LoadWorldAsync(oldSlot.Name);
            Assert.True(loaded.Success, loaded.Error);
            var restored = await control.GetHostingSettingsAsync();
            Assert.Equal(new[] { "mod_a" }, restored.EnabledMods);
            Assert.True(Directory.Exists(Path.Combine(options.ServerDir, "mods", "mod_a")));
            Assert.False(Directory.Exists(Path.Combine(options.ServerDir, "mods", "mod_b")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_NewWorldAutoStartRemovesOldSaveAndStartsFreshWorld()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-new-world-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            await control.SaveHostingSettingsAsync(new SaveHostingSettingsRequest(
                new Dictionary<string, string> { ["cluster_name"] = "Old Host" }, null, null, null, null, null, CavesEnabled: true));
            Directory.CreateDirectory(Path.Combine(options.MasterDir, "save"));
            File.WriteAllText(Path.Combine(options.MasterDir, "save", "saveindex"), "old-save");
            Directory.CreateDirectory(Path.Combine(options.CavesDir, "save"));
            File.WriteAllText(Path.Combine(options.CavesDir, "save", "saveindex"), "old-caves");

            var created = await control.RegenerateWorldAsync(new SaveHostingSettingsRequest(
                new Dictionary<string, string> { ["cluster_name"] = "Fresh World" },
                "SURVIVAL_TOGETHER", "DST_CAVE", null,
                new Dictionary<string, string>(), new Dictionary<string, string>(),
                CavesEnabled: true, EnabledMods: new List<string>(), AutoStart: true));
            Assert.True(created.Success, created.Error);

            // Mock StartAsync writes a new save, proving the old Master/Caves saves were removed first.
            Assert.Equal("mock-world", File.ReadAllText(Path.Combine(options.MasterDir, "save", "saveindex")));
            Assert.Equal("mock-caves", File.ReadAllText(Path.Combine(options.CavesDir, "save", "saveindex")));
            var status = await control.GetStatusAsync();
            Assert.True(status.Master.Active);
            var settings = await control.GetHostingSettingsAsync();
            Assert.Equal("Fresh World", settings.Cluster["cluster_name"]);
            Assert.Empty(settings.EnabledMods ?? new List<string>());

            // The replaced world was kept once as a saved item and is loadable again.
            var slots = await control.ListSavedWorldsAsync();
            var oldSlot = Assert.Single(slots);
            await control.StopAsync();
            var loaded = await control.LoadWorldAsync(oldSlot.Name);
            Assert.True(loaded.Success, loaded.Error);
            Assert.Equal("old-save", File.ReadAllText(Path.Combine(options.MasterDir, "save", "saveindex")));
            Assert.Equal("Old Host", (await control.GetHostingSettingsAsync()).Cluster["cluster_name"]);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_RollbackFallsBackToSaveBodyWhenMetaClockIsEmpty()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-rollback-fallback-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            await control.SaveHostingSettingsAsync(new SaveHostingSettingsRequest(
                new Dictionary<string, string> { ["cluster_name"] = "Fallback Host" }, null, null, null, null, null, CavesEnabled: false));
            var session = Path.Combine(options.MasterDir, "save", "session", "FALLBACKSESSION");
            Directory.CreateDirectory(session);
            File.WriteAllText(Path.Combine(options.MasterDir, "save", "shardindex"), "return { session_id=\"FALLBACKSESSION\" }");
            for (var i = 0; i < 3; i++)
            {
                var savePath = Path.Combine(session, $"000000000{i + 2}");
                // Meta claims Day 1 (empty/zero clock), but the world_network save body holds the real day.
                File.WriteAllText(savePath,
                    $"local savedata = {{}}\ntablefunctions[\"world_network_fn\"] = function() return {{persistdata={{worldtemperature={{season=\"autumn\"}},clock={{totaltimeinphase=240,cycles={i * 2},phase=\"day\"}}}}}} end\nend\nnext");
                File.WriteAllText(savePath + ".meta", i == 0 ? "return {clock={},seasons={}}" : "return {clock={cycles=0},seasons={}}");
            }
            var info = await control.GetRollbackInfoAsync();
            Assert.Equal(5, info.CurrentDay);
            Assert.Equal(new[] { 3, 1 }, info.Points.Select(p => p.Day).ToArray());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_ImportSavedWorldFromCloudSaveZip()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-import-cloud-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            Directory.CreateDirectory(Path.Combine(options.ModsDir, "coolmod"));
            var masterZip = ZipBytes(
                ("save/saveindex", Encoding.UTF8.GetBytes("master-data")),
                ("save/session/S1/data", Encoding.UTF8.GetBytes("session-data")),
                ("leveldataoverride.lua", Encoding.UTF8.GetBytes("return {\n  desc=\"Dark\",\n  id=\"COMPLETE_DARKNESS\",\n  location=\"forest\",\n  name=\"Darkness\",\n  overrides={}\n}\n")),
                ("modoverrides.lua", Encoding.UTF8.GetBytes("return {\n  [\"coolmod\"] = { enabled = true, configuration_options = {} },\n}\n")),
                ("server_log.txt", Encoding.UTF8.GetBytes("ignore this log")));
            var cavesZip = ZipBytes(
                ("save/saveindex", Encoding.UTF8.GetBytes("caves-data")),
                ("leveldataoverride.lua", Encoding.UTF8.GetBytes("return {\n  desc=\"Caves\",\n  id=\"DST_CAVE\",\n  location=\"cave\",\n  name=\"Caves\",\n  overrides={}\n}\n")));

            using var outer = OuterZip(
                ("cluster.ini", Encoding.UTF8.GetBytes("[GAMEPLAY]\ngame_mode = survival\n[NETWORK]\ncluster_name = Imported Host\n[SHARD]\nshard_enabled = true\n")),
                ("Master.zip", masterZip),
                ("Caves.zip", cavesZip));
            var imported = await control.ImportSavedWorldAsync(outer, "irrelevant-file-name");
            Assert.True(imported.Success, imported.Error);
            Assert.Contains("Imported-Host", imported.Output);

            var slot = Assert.Single(await control.ListSavedWorldsAsync());
            Assert.Equal("Imported-Host", slot.Name);
            Assert.Equal("Imported Host", slot.ClusterName);
            Assert.True(slot.CavesEnabled);
            Assert.Equal("COMPLETE_DARKNESS", slot.MasterPreset);
            Assert.Equal("DST_CAVE", slot.CavesPreset);
            Assert.Contains("coolmod", slot.EnabledMods ?? new List<string>());

            // Same content upload is recognized instead of creating a duplicate slot.
            using var duplicateStream = OuterZip(
                ("cluster.ini", Encoding.UTF8.GetBytes("[NETWORK]\ncluster_name = Imported Host\n")),
                ("Master.zip", masterZip),
                ("Caves.zip", cavesZip));
            var duplicate = await control.ImportSavedWorldAsync(duplicateStream, "Imported Host");
            Assert.True(duplicate.Success, duplicate.Error);
            Assert.Contains("Imported-Host", duplicate.Output);
            Assert.Single(await control.ListSavedWorldsAsync());

            using (var saved = ZipFile.OpenRead(Path.Combine(options.DataDir, "worlds", slot.Name + ".zip")))
            {
                Assert.Null(saved.GetEntry("Master/server_log.txt"));
                Assert.NotNull(saved.GetEntry("Master/save/saveindex"));
                Assert.NotNull(saved.GetEntry("Caves/save/saveindex"));
                Assert.NotNull(saved.GetEntry("Master/modoverrides.lua"));
            }

            var loaded = await control.LoadWorldAsync(slot.Name);
            Assert.True(loaded.Success, loaded.Error);
            Assert.Equal("master-data", File.ReadAllText(Path.Combine(options.MasterDir, "save", "saveindex")));
            Assert.Equal("caves-data", File.ReadAllText(Path.Combine(options.CavesDir, "save", "saveindex")));
            var cluster = IniDocument.Parse(File.ReadAllText(Path.Combine(options.ClusterDir, "cluster.ini")));
            Assert.Equal("Imported Host", cluster.Get("NETWORK", "cluster_name"));
            Assert.True(cluster.GetBool("SHARD", "shard_enabled"));
            Assert.Contains("coolmod", File.ReadAllText(Path.Combine(options.MasterDir, "modoverrides.lua")));
            Assert.True(Directory.Exists(Path.Combine(options.ServerDir, "mods", "coolmod")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_ImportSavedWorldFromDedicatedClusterLayoutAndRejectsMissingSave()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-import-local-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            using var outer = OuterZip(
                ("Cluster_1/cluster.ini", Encoding.UTF8.GetBytes("[NETWORK]\ncluster_name = My World! 2026\n[SHARD]\nshard_enabled = false\n")),
                ("Cluster_1/Master/save/saveindex", Encoding.UTF8.GetBytes("local-master")),
                ("Cluster_1/Master/leveldataoverride.lua", Encoding.UTF8.GetBytes("return {\n  desc=\"Survival\",\n  id=\"SURVIVAL_TOGETHER\",\n  location=\"forest\",\n  name=\"Survival\",\n  overrides={}\n}\n")),
                ("Cluster_1/Master/worldgenoverride.lua", Encoding.UTF8.GetBytes("return { preset = \"SURVIVAL_TOGETHER\", seed = \"seed-55\" }\n")),
                ("Cluster_1/Master/server_log.txt", Encoding.UTF8.GetBytes("ignore this log")));
            var imported = await control.ImportSavedWorldAsync(outer, "zip-name");
            Assert.True(imported.Success, imported.Error);
            var slot = Assert.Single(await control.ListSavedWorldsAsync());
            Assert.Equal("My-World-2026", slot.Name);
            Assert.Equal("My World! 2026", slot.ClusterName);
            Assert.False(slot.CavesEnabled);
            Assert.Equal("SURVIVAL_TOGETHER", slot.MasterPreset);
            using (var saved = ZipFile.OpenRead(Path.Combine(options.DataDir, "worlds", slot.Name + ".zip")))
            {
                Assert.Null(saved.GetEntry("Master/server_log.txt"));
                Assert.NotNull(saved.GetEntry("Master/worldgenoverride.lua"));
                using var reader = new StreamReader(saved.GetEntry("world.json")!.Open());
                Assert.Contains("\"Seed\":\"seed-55\"", reader.ReadToEnd());
            }

            // Different content with the same cluster name gets a unique slot suffix.
            using var second = OuterZip(
                ("Cluster_1/cluster.ini", Encoding.UTF8.GetBytes("[NETWORK]\ncluster_name = My World! 2026\n")),
                ("Cluster_1/Master/save/saveindex", Encoding.UTF8.GetBytes("different-master")));
            var importedSecond = await control.ImportSavedWorldAsync(second, "zip-name");
            Assert.True(importedSecond.Success, importedSecond.Error);
            var slots = await control.ListSavedWorldsAsync();
            Assert.Equal(2, slots.Count);
            Assert.Contains(slots, s => s.Name == "My-World-2026-2");

            using var missingSave = OuterZip(
                ("cluster.ini", Encoding.UTF8.GetBytes("[NETWORK]\ncluster_name = Empty World\n")),
                ("readme.txt", Encoding.UTF8.GetBytes("no save here")));
            var rejected = await control.ImportSavedWorldAsync(missingSave, "empty");
            Assert.False(rejected.Success);
            Assert.Contains("Master", rejected.Error ?? rejected.Output);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MockControl_RollbackListsSynchronizedMasterDaysAndSendsCommand()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-rollback-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = MakeOptions(root);
            var control = new MockServerControl(options);
            await control.SaveHostingSettingsAsync(new SaveHostingSettingsRequest(
                new Dictionary<string, string> { ["cluster_name"] = "Rollback Host" }, null, null, null, null, null, CavesEnabled: true));
            var masterSession = Path.Combine(options.MasterDir, "save", "session", "MASTERSESSION");
            var cavesSession = Path.Combine(options.CavesDir, "save", "session", "CAVESESSION");
            Directory.CreateDirectory(masterSession);
            Directory.CreateDirectory(cavesSession);
            File.WriteAllText(Path.Combine(options.MasterDir, "save", "shardindex"), "return { session_id=\"MASTERSESSION\" }");
            File.WriteAllText(Path.Combine(options.CavesDir, "save", "shardindex"), "return { session_id=\"CAVESESSION\" }");
            for (var i = 0; i < 3; i++)
            {
                var masterSnapshot = Path.Combine(masterSession, $"000000000{i + 2}");
                File.WriteAllText(masterSnapshot, "save");
                File.WriteAllText(masterSnapshot + ".meta", $"return {{clock={{cycles={i},phase=\"day\"}}}}");
                var cavesSnapshot = Path.Combine(cavesSession, $"000000000{i + 2}");
                File.WriteAllText(cavesSnapshot, "save");
                // Deliberately different caves numbers prove the API exposes one synchronized Master list.
                File.WriteAllText(cavesSnapshot + ".meta", "return {clock={cycles=50}}");
            }

            var info = await control.GetRollbackInfoAsync();
            Assert.Equal(3, info.CurrentDay);
            Assert.Equal(new[] { 2, 1 }, info.Points.Select(p => p.Day).ToArray());
            Assert.Equal(new[] { 1, 2 }, info.Points.Select(p => p.Count).ToArray());
            Assert.False((await control.RollbackAsync(1)).Success);

            await control.StartAsync();
            var rolled = await control.RollbackAsync(1);
            Assert.True(rolled.Success, rolled.Error);
            Assert.Contains("c_rollback(1)", await control.GetLogsAsync("Master", 50));
            Assert.False((await control.RollbackAsync(99)).Success);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static byte[] ZipBytes(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var output = entry.Open();
                output.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    private static MemoryStream OuterZip(params (string Name, byte[] Data)[] entries)
    {
        var ms = new MemoryStream(ZipBytes(entries));
        ms.Position = 0;
        return ms;
    }
}

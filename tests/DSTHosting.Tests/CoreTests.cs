using System.IO.Compression;
using System.Text;
using DSTHosting.Core;
using Xunit;

namespace DSTHosting.Tests;

public class CoreTests
{
    [Fact]
    public void Ini_PreservesComments_And_UpdatesKeys()
    {
        var text = "; top comment\n[NETWORK]\nlan_only_cluster = true\ncluster_name = Old\n\n[SHARD]\nshard_enabled = false\n";
        var doc = IniDocument.Parse(text);
        Assert.Equal("Old", doc.Get("network", "cluster_name"));
        Assert.True(doc.GetBool("NETWORK", "lan_only_cluster"));
        Assert.False(doc.GetBool("SHARD", "shard_enabled"));

        doc.Set("NETWORK", "cluster_name", "New Name");
        doc.Set("NETWORK", "offline_cluster", "true");
        doc.Set("SHARD", "shard_enabled", "true");
        var output = doc.ToString();
        Assert.Contains("; top comment", output);
        Assert.Contains("cluster_name = New Name", output);
        Assert.Contains("offline_cluster = true", output);
        Assert.True(IniDocument.Parse(output).GetBool("SHARD", "shard_enabled"));
        Assert.True(IniDocument.Parse(output).GetBool("NETWORK", "offline_cluster"));
    }

    [Fact]
    public void Ini_AppendsMissingSection()
    {
        var doc = IniDocument.Parse("[A]\nx = 1\n");
        doc.Set("B", "y", "2");
        var parsed = IniDocument.Parse(doc.ToString());
        Assert.Equal("1", parsed.Get("A", "x"));
        Assert.Equal("2", parsed.Get("B", "y"));
    }

    [Fact]
    public void Lua_ModOverrides_EscapesAndValidates()
    {
        Assert.Equal("return {\n}\n", LuaFiles.BuildModOverrides(Array.Empty<string>()));
        var lua = LuaFiles.BuildModOverrides(new[] { "my_mod", "workshop-123" });
        Assert.Contains("[\"my_mod\"] = { enabled = true, configuration_options = {} },", lua);
        Assert.Contains("[\"workshop-123\"]", lua);
        Assert.Throws<ArgumentException>(() => LuaFiles.BuildModOverrides(new[] { "../evil" }));
    }

    [Fact]
    public void Lua_WorldGenOverride_FormatsValues()
    {
        var lua = LuaFiles.BuildWorldGenOverride("SURVIVAL_TOGETHER", "abc", new Dictionary<string, string>
        {
            ["world_size"] = "large",
            ["pvp"] = "false",
            ["spawnrate"] = "0.5"
        });
        Assert.Contains("preset = \"SURVIVAL_TOGETHER\"", lua);
        Assert.Contains("seed = \"abc\"", lua);
        Assert.Contains("[\"pvp\"] = false", lua);
        Assert.Contains("[\"spawnrate\"] = 0.5", lua);
        Assert.Throws<ArgumentException>(() => LuaFiles.BuildWorldGenOverride("NOT_A_PRESET"));
    }

    [Fact]
    public void PasswordHasher_RoundTrip()
    {
        var hash = PasswordHasher.Hash("correct horse battery");
        Assert.True(PasswordHasher.Verify("correct horse battery", hash));
        Assert.False(PasswordHasher.Verify("wrong password", hash));
        Assert.NotEqual(hash, PasswordHasher.Hash("correct horse battery"));
    }

    [Fact]
    public void Validation_RejectsUnsafeNames()
    {
        Assert.Equal("My_cluster-1.0", Validation.ValidateClusterName("My_cluster-1.0"));
        Assert.Throws<ArgumentException>(() => Validation.ValidateClusterName("../etc"));
        Assert.Throws<ArgumentException>(() => Validation.ValidateUsername("a"));
        Assert.Throws<ArgumentException>(() => Validation.ValidatePassword("123"));
        Assert.Throws<InvalidOperationException>(() => Validation.SafeCombine("/tmp/root", "../outside"));
        Assert.Equal("'a'\"'\"'b'", Validation.ShellSingleQuote("a'b"));
    }

    [Fact]
    public void ModArchive_ImportsZip_And_RejectsTraversal()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var modsRoot = Path.Combine(root, "mods");
            Directory.CreateDirectory(modsRoot);

            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    AddEntry(zip, "coolmod/modinfo.lua", "name = \"coolmod\"");
                    AddEntry(zip, "coolmod/modmain.lua", "-- main");
                    AddEntry(zip, "coolmod/scripts/foo.lua", "return 1");
                }
                ms.Position = 0;
                var imported = ModArchive.ImportModZip(ms, "ignored.zip", modsRoot);
                Assert.Equal("coolmod", imported.Name);
                Assert.True(imported.HasModInfo);
                Assert.True(File.Exists(Path.Combine(modsRoot, "coolmod", "modinfo.lua")));
                Assert.True(File.Exists(Path.Combine(modsRoot, "coolmod", "scripts", "foo.lua")));
                Assert.True(File.Exists(Path.Combine(modsRoot, "coolmod.zip")));
            }

            using (var bad = new MemoryStream())
            {
                using (var zip = new ZipArchive(bad, ZipArchiveMode.Create, leaveOpen: true))
                {
                    AddEntry(zip, "evil/modinfo.lua", "x");
                    AddEntry(zip, "evil/../../escape.txt", "bad");
                }
                bad.Position = 0;
                Assert.Throws<InvalidOperationException>(() => ModArchive.ImportModZip(bad, "evil.zip", modsRoot));
            }
            Assert.False(File.Exists(Path.Combine(root, "escape.txt")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ModArchive_RootModInfo_UsesSuggestedName()
    {
        var root = Path.Combine(Path.GetTempPath(), "dst-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var modsRoot = Path.Combine(root, "mods");
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                AddEntry(zip, "modinfo.lua", "name = \"rootmod\"");
                AddEntry(zip, "modmain.lua", "return");
            }
            ms.Position = 0;
            var imported = ModArchive.ImportModZip(ms, "rootmod.zip", modsRoot);
            Assert.Equal("rootmod", imported.Name);
            Assert.True(File.Exists(Path.Combine(modsRoot, "rootmod", "modmain.lua")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void AddEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var s = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(content);
        s.Write(bytes);
    }
}

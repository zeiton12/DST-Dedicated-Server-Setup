using System.IO.Compression;

namespace DSTHosting.Core;

public sealed record ImportedMod(
    string Name,
    string Sha256,
    long SizeBytes,
    bool HasModInfo,
    string? Version = null,
    string? Author = null,
    string? DisplayName = null,
    string? WorkshopId = null,
    string? Description = null);

public static class ModArchive
{
    private const long MaxZipBytes = 256L * 1024 * 1024;
    private const long MaxExtractedBytes = 512L * 1024 * 1024;
    private const int MaxEntries = 5000;

    /// <summary>
    /// Validates a mod zip, stores a copy as &lt;modsRoot&gt;/&lt;name&gt;.zip and extracts the mod into
    /// &lt;modsRoot&gt;/&lt;name&gt;/ (stripping the zip's top-level folder). Any existing mod with the name is replaced.
    /// </summary>
    public static ImportedMod ImportModZip(Stream zipStream, string suggestedName, string modsRoot)
    {
        Directory.CreateDirectory(modsRoot);
        var tempZip = Path.Combine(Path.GetTempPath(), $"dstmod-{Guid.NewGuid():N}.zip");
        try
        {
            long total = 0;
            using (var fs = new FileStream(tempZip, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = zipStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > MaxZipBytes) throw new InvalidOperationException("Mod zip is larger than 256 MB.");
                    fs.Write(buffer, 0, read);
                }
            }
            if (total == 0) throw new InvalidOperationException("Mod zip is empty.");

            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(tempZip))).ToLowerInvariant();
            string name;
            string prefix;
            using (var archive = ZipFile.OpenRead(tempZip))
            {
                if (archive.Entries.Count > MaxEntries) throw new InvalidOperationException("Mod zip has too many files.");
                ValidateEntries(archive);

                var modInfo = archive.Entries.FirstOrDefault(e =>
                    e.FullName.Replace('\\', '/').EndsWith("modinfo.lua", StringComparison.OrdinalIgnoreCase));
                if (modInfo == null) throw new InvalidOperationException("Mod zip does not contain modinfo.lua.");

                var modInfoPath = modInfo.FullName.Replace('\\', '/').TrimStart('/');
                var slash = modInfoPath.LastIndexOf('/');
                prefix = slash >= 0 ? modInfoPath[..(slash + 1)] : string.Empty;
                if (prefix.Length > 0)
                {
                    var segments = prefix.TrimEnd('/').Split('/');
                    name = Validation.ValidateModName(segments[^1]);
                }
                else
                {
                    name = Validation.ValidateModName(SanitizeSuggestedName(suggestedName));
                }
            }

            // Refuse ambiguous names when the requested name differs from an explicit folder and user supplied one.
            var finalDir = Validation.SafeCombine(modsRoot, name);
            var finalZip = Path.Combine(modsRoot, name + ".zip");
            var tempExtract = Path.Combine(modsRoot, ".extract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempExtract);
            try
            {
                long extracted = 0;
                using (var archive = ZipFile.OpenRead(tempZip))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue; // directory
                        var entryPath = entry.FullName.Replace('\\', '/').TrimStart('/');
                        if (!entryPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Mod zip contains files outside the mod folder.");
                        var relative = entryPath[prefix.Length..];
                        if (string.IsNullOrWhiteSpace(relative)) continue;
                        var dest = Validation.SafeCombine(tempExtract, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        using var input = entry.Open();
                        using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
                        var buffer = new byte[81920];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            extracted += read;
                            if (extracted > MaxExtractedBytes) throw new InvalidOperationException("Extracted mod is larger than 512 MB.");
                            output.Write(buffer, 0, read);
                        }
                    }
                }

                if (Directory.Exists(finalDir)) Directory.Delete(finalDir, recursive: true);
                Directory.Move(tempExtract, finalDir);
                File.Copy(tempZip, finalZip, overwrite: true);
            }
            finally
            {
                if (Directory.Exists(tempExtract))
                {
                    try { Directory.Delete(tempExtract, recursive: true); } catch { /* best effort */ }
                }
            }

            var infoPath = Path.Combine(finalDir, "modinfo.lua");
            var info = File.Exists(infoPath) ? ModInfoParser.Parse(File.ReadAllText(infoPath)) : new ModInfoInfo(null, null, null, Array.Empty<ModConfigOptionInfo>());
            var workshopId = name.StartsWith("workshop-", StringComparison.OrdinalIgnoreCase) && name.Length > 9 && name[9..].All(char.IsDigit)
                ? name[9..]
                : null;
            return new ImportedMod(name, sha, total, true, info.Version, info.Author, info.Name, workshopId, info.Description);
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { /* best effort */ }
        }
    }

    public static void ZipDirectory(string sourceDir, Stream output)
    {
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var root = Path.GetFullPath(sourceDir);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            var entry = archive.CreateEntry(rel, CompressionLevel.Optimal);
            using var es = entry.Open();
            using var fs = File.OpenRead(file);
            fs.CopyTo(es);
        }
    }

    public static void ExtractZipToDirectory(
        Stream zipStream,
        string destinationRoot,
        long maxExtractedBytes = MaxExtractedBytes,
        int maxEntries = MaxEntries)
    {
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > maxEntries) throw new InvalidOperationException("Zip has too many files.");
        ValidateEntries(archive);
        Directory.CreateDirectory(destinationRoot);
        long extracted = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(name)) continue;
            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(Validation.SafeCombine(destinationRoot, name.TrimEnd('/')));
                continue;
            }
            var dest = Validation.SafeCombine(destinationRoot, name);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var input = entry.Open();
            using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                extracted += read;
                if (extracted > maxExtractedBytes)
                    throw new InvalidOperationException($"Extracted archive is larger than {maxExtractedBytes / (1024 * 1024)} MB.");
                output.Write(buffer, 0, read);
            }
        }
    }

    private static void ValidateEntries(ZipArchive archive)
    {
        foreach (var entry in archive.Entries)
        {
            var full = entry.FullName.Replace('\\', '/');
            if (full.StartsWith('/') || full.Contains("..", StringComparison.Ordinal))
                throw new InvalidOperationException("Zip contains an unsafe path.");
            // Reject symlink entries (unix mode S_IFLNK = 0120000).
            var mode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (mode == 0xA000) throw new InvalidOperationException("Zip contains a symlink.");
        }
    }

    private static string SanitizeSuggestedName(string suggestedName)
    {
        var name = Path.GetFileNameWithoutExtension(suggestedName ?? string.Empty);
        return Validation.ValidateModName(name);
    }
}

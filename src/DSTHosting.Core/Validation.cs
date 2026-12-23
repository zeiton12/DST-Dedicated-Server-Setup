using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DSTHosting.Core;

public static partial class Validation
{
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$")]
    private static partial Regex NameRegex();

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_.-]{2,31}$")]
    private static partial Regex UsernameRegex();

    public static string ValidateName(string? value, string what = "name")
    {
        if (string.IsNullOrWhiteSpace(value) || !NameRegex().IsMatch(value) || value.Contains(".."))
            throw new ArgumentException($"Invalid {what}. Use letters, digits, '_', '.', '-' (max 64 chars).");
        return value;
    }

    public static string ValidateModName(string? value) => ValidateName(value, "mod name");

    public static string ValidateClusterName(string? value) => ValidateName(value, "cluster name");

    public static string ValidateUsername(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !UsernameRegex().IsMatch(value))
            throw new ArgumentException("Invalid username. Use 3-32 chars: letters, digits, '_', '.', '-'.");
        return value;
    }

    public static void ValidatePassword(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length < 6 || value.Length > 128)
            throw new ArgumentException("Password must be between 6 and 128 characters.");
    }

    public static string NormalizeRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return Roles.User;
        var normalized = role.Trim().ToLowerInvariant();
        if (normalized is "mods" or "moderator" or "moderators" or "admin" or "admins" or "administrator")
            normalized = Roles.Mod;
        if (normalized is Roles.Mod or Roles.User) return normalized;
        throw new ArgumentException("Role must be 'mod' or 'user'.");
    }

    public static string SafeCombine(string root, string relative)
    {
        var fullRoot = Path.GetFullPath(root);
        var combined = Path.GetFullPath(Path.Combine(fullRoot, relative));
        var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            !combined.Equals(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Path escapes the allowed root directory.");
        }
        return combined;
    }

    public static string ShellSingleQuote(string value)
    {
        return "'" + value.Replace("'", "'\"'\"'") + "'";
    }

    public static string ToSha256Hex(byte[] data)
    {
        return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }

    public static string ToSha256Hex(string text) => ToSha256Hex(Encoding.UTF8.GetBytes(text));
}

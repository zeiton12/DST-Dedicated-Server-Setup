using System.Text;

namespace DSTHosting.Core;

/// <summary>
/// Minimal INI reader/writer that preserves unrelated lines and comments.
/// Section and key lookups are case-insensitive.
/// </summary>
public sealed class IniDocument
{
    private readonly List<string> _lines;

    private IniDocument(List<string> lines)
    {
        _lines = lines;
    }

    public static IniDocument Parse(string text)
    {
        var normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }
        return new IniDocument(lines);
    }

    public string Get(string section, string key, string? defaultValue = null)
    {
        var idx = FindKey(section, key);
        if (idx < 0) return defaultValue ?? string.Empty;
        return ParseLine(_lines[idx]).Value;
    }

    public bool GetBool(string section, string key, bool defaultValue = false)
    {
        var raw = Get(section, key, defaultValue ? "true" : "false").Trim();
        if (raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1") return true;
        if (raw.Equals("false", StringComparison.OrdinalIgnoreCase) || raw == "0") return false;
        return defaultValue;
    }

    public int GetInt(string section, string key, int defaultValue = 0)
    {
        var raw = Get(section, key, defaultValue.ToString());
        return int.TryParse(raw, out var value) ? value : defaultValue;
    }

    public bool ContainsKey(string section, string key) => FindKey(section, key) >= 0;

    public bool ContainsSection(string section)
    {
        for (int i = 0; i < _lines.Count; i++)
        {
            var parsed = ParseLine(_lines[i]);
            if (parsed.Kind == LineKind.Section && parsed.Key.Equals(section, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public void Set(string section, string key, string value)
    {
        var idx = FindKey(section, key);
        if (idx >= 0)
        {
            var parsed = ParseLine(_lines[idx]);
            var indent = parsed.Indent;
            _lines[idx] = $"{indent}{key} = {value}";
            return;
        }

        var sectionEnd = FindSectionEnd(section);
        if (sectionEnd >= 0)
        {
            // Insert at the end of the section, before trailing blank lines.
            var insert = sectionEnd;
            while (insert > 0 && _lines[insert - 1].Trim().Length == 0)
                insert--;
            _lines.Insert(insert, $"{key} = {value}");
            return;
        }

        if (_lines.Count > 0 && _lines[^1].Trim().Length != 0)
            _lines.Add(string.Empty);
        _lines.Add($"[{section}]");
        _lines.Add($"{key} = {value}");
    }

    public bool Remove(string section, string key)
    {
        var idx = FindKey(section, key);
        if (idx < 0) return false;
        _lines.RemoveAt(idx);
        return true;
    }

    public override string ToString()
    {
        if (_lines.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        foreach (var line in _lines)
        {
            sb.Append(line);
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static (LineKind Kind, string Indent, string Key, string Value) ParseLine(string line)
    {
        var trimmedStart = line.TrimStart();
        var indent = line[..(line.Length - trimmedStart.Length)];
        if (trimmedStart.Length == 0 || trimmedStart.StartsWith(';') || trimmedStart.StartsWith('#'))
            return (LineKind.Other, indent, string.Empty, string.Empty);

        if (trimmedStart.StartsWith('[') && trimmedStart.EndsWith(']'))
        {
            var name = trimmedStart[1..^1].Trim();
            return (LineKind.Section, indent, name, string.Empty);
        }

        var eq = trimmedStart.IndexOf('=');
        if (eq > 0)
        {
            var key = trimmedStart[..eq].Trim();
            var value = trimmedStart[(eq + 1)..].Trim();
            return (LineKind.KeyValue, indent, key, value);
        }

        return (LineKind.Other, indent, string.Empty, string.Empty);
    }

    private int FindKey(string section, string key)
    {
        string? current = null;
        for (int i = 0; i < _lines.Count; i++)
        {
            var parsed = ParseLine(_lines[i]);
            if (parsed.Kind == LineKind.Section)
            {
                current = parsed.Key;
                continue;
            }
            if (parsed.Kind == LineKind.KeyValue
                && string.Equals(current, section, StringComparison.OrdinalIgnoreCase)
                && string.Equals(parsed.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private int FindSectionEnd(string section)
    {
        int sectionHeader = -1;
        for (int i = 0; i < _lines.Count; i++)
        {
            var parsed = ParseLine(_lines[i]);
            if (parsed.Kind == LineKind.Section)
            {
                if (sectionHeader >= 0) return i; // next section starts
                if (parsed.Key.Equals(section, StringComparison.OrdinalIgnoreCase))
                    sectionHeader = i;
            }
        }
        return sectionHeader >= 0 ? _lines.Count : -1;
    }

    private enum LineKind
    {
        Other,
        Section,
        KeyValue
    }
}

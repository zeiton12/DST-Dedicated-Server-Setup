using System.Globalization;
using System.Text;

namespace DSTHosting.Core;

public sealed record ModConfigChoiceInfo(string Label, string Value);

public sealed record ModConfigOptionInfo(
    string Name,
    string Label,
    string Type,
    string Default,
    IReadOnlyList<ModConfigChoiceInfo> Choices,
    string? Help);

public sealed record ModInfoInfo(
    string? Name,
    string? Author,
    string? Description,
    IReadOnlyList<ModConfigOptionInfo> Options,
    string? Version = null);

public sealed record ModOverrideState(bool Enabled, Dictionary<string, string> Configuration);

public static class ModInfoParser
{
    private enum Kind { Identifier, String, Number, Symbol, Eof }

    private sealed record Token(Kind Kind, string Text);

    private sealed class LuaTable
    {
        public Dictionary<string, object?> Fields { get; } = new(StringComparer.Ordinal);
        public List<object?> Items { get; } = new();
    }

    public static ModInfoInfo Parse(string? lua)
    {
        if (string.IsNullOrWhiteSpace(lua)) return new ModInfoInfo(null, null, null, Array.Empty<ModConfigOptionInfo>());
        var name = RegexString(lua, "name");
        var author = RegexString(lua, "author");
        var description = RegexString(lua, "description");
        var version = RegexString(lua, "version");
        var options = new List<ModConfigOptionInfo>();
        try
        {
            var tokens = Tokenize(lua);
            var table = FindAssignedTable(tokens, "configuration_options");
            if (table != null)
            {
                foreach (var item in table.Items.OfType<LuaTable>())
                {
                    var optName = AsString(item.Fields.GetValueOrDefault("name"));
                    if (string.IsNullOrWhiteSpace(optName)) continue;
                    var label = AsString(item.Fields.GetValueOrDefault("label")) ?? optName;
                    var help = AsString(item.Fields.GetValueOrDefault("hover")) ?? AsString(item.Fields.GetValueOrDefault("help"));
                    var choices = new List<ModConfigChoiceInfo>();
                    if (item.Fields.GetValueOrDefault("options") is LuaTable optTable)
                    {
                        foreach (var choice in optTable.Items.OfType<LuaTable>())
                        {
                            var data = choice.Fields.GetValueOrDefault("data");
                            var value = Stringify(data) ?? string.Empty;
                            var choiceLabel = AsString(choice.Fields.GetValueOrDefault("description")) ?? value;
                            choices.Add(new ModConfigChoiceInfo(choiceLabel, value));
                        }
                    }
                    var defaultRaw = item.Fields.GetValueOrDefault("default");
                    var defaultText = Stringify(defaultRaw) ?? (choices.Count > 0 ? choices[0].Value : string.Empty);
                    var typeText = AsString(item.Fields.GetValueOrDefault("type"));
                    string type;
                    if (choices.Count > 0) type = "select";
                    else if (defaultRaw is bool || string.Equals(typeText, "bool", StringComparison.OrdinalIgnoreCase) || string.Equals(typeText, "boolean", StringComparison.OrdinalIgnoreCase)) type = "bool";
                    else if (defaultRaw is double || defaultRaw is long || string.Equals(typeText, "number", StringComparison.OrdinalIgnoreCase) || string.Equals(typeText, "int", StringComparison.OrdinalIgnoreCase)) type = "number";
                    else type = "text";
                    options.Add(new ModConfigOptionInfo(optName, label, type, defaultText, choices, help));
                }
            }
        }
        catch
        {
            // A malformed modinfo should not break the whole mods page.
        }
        return new ModInfoInfo(name, author, description, options, version);
    }

    public static Dictionary<string, ModOverrideState> ParseModOverrides(string? lua)
    {
        var result = new Dictionary<string, ModOverrideState>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(lua)) return result;
        try
        {
            var tokens = Tokenize(lua);
            LuaTable? root = null;
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Kind == Kind.Identifier && tokens[i].Text == "return")
                {
                    var pos = i + 1;
                    if (pos < tokens.Count && tokens[pos].Text == "{")
                    {
                        root = (LuaTable?)ParseValue(tokens, ref pos);
                    }
                    break;
                }
            }
            if (root == null) return result;
            foreach (var (modName, raw) in root.Fields)
            {
                if (raw is not LuaTable table) continue;
                var enabled = table.Fields.GetValueOrDefault("enabled") is bool b ? b : true;
                var config = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (table.Fields.GetValueOrDefault("configuration_options") is LuaTable cfg)
                {
                    foreach (var (key, value) in cfg.Fields)
                    {
                        var text = Stringify(value);
                        if (text != null) config[key] = text;
                    }
                }
                result[modName] = new ModOverrideState(enabled, config);
            }
        }
        catch
        {
            // keep whatever was parsed
        }
        return result;
    }

    private static string? RegexString(string lua, string key)
    {
        var m = System.Text.RegularExpressions.Regex.Match(lua,
            "(?m)^\\s*" + System.Text.RegularExpressions.Regex.Escape(key) +
            "\\s*=\\s*(?:\"((?:[^\"\\\\]|\\\\.)*)\"|'((?:[^'\\\\]|\\\\.)*)'|([0-9]+(?:\\.[0-9]+)?))");
        if (!m.Success) return null;
        var value = m.Groups[1].Success ? m.Groups[1].Value
            : m.Groups[2].Success ? m.Groups[2].Value
            : m.Groups[3].Value;
        return value.Replace("\\\"", "\"").Replace("\\'", "'").Replace("\\\\", "\\").Replace("\\n", "\n");
    }

    private static LuaTable? FindAssignedTable(List<Token> tokens, string identifier)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != Kind.Identifier || tokens[i].Text != identifier) continue;
            if (i + 2 >= tokens.Count || tokens[i + 1].Text != "=" || tokens[i + 2].Text != "{") continue;
            var pos = i + 2;
            return ParseValue(tokens, ref pos) as LuaTable;
        }
        return null;
    }

    private static object? ParseValue(List<Token> tokens, ref int pos)
    {
        if (pos >= tokens.Count) return null;
        var token = tokens[pos];
        if (token.Text == "{")
        {
            pos++;
            var table = new LuaTable();
            while (pos < tokens.Count && tokens[pos].Text != "}")
            {
                if (tokens[pos].Text is "," or ";") { pos++; continue; }
                if (tokens[pos].Text == "[")
                {
                    pos++;
                    var key = ParseValue(tokens, ref pos);
                    if (pos < tokens.Count && tokens[pos].Text == "]") pos++;
                    if (pos < tokens.Count && tokens[pos].Text == "=") pos++;
                    var value = ParseValue(tokens, ref pos);
                    table.Fields[Stringify(key) ?? string.Empty] = value;
                    continue;
                }
                if (pos + 1 < tokens.Count && tokens[pos].Kind == Kind.Identifier && tokens[pos + 1].Text == "=")
                {
                    var key = tokens[pos].Text;
                    pos += 2;
                    table.Fields[key] = ParseValue(tokens, ref pos);
                    continue;
                }
                var item = ParseValue(tokens, ref pos);
                table.Items.Add(item);
                if (pos < tokens.Count && tokens[pos].Text is "," or ";") pos++;
            }
            if (pos < tokens.Count && tokens[pos].Text == "}") pos++;
            return table;
        }
        if (token.Kind == Kind.String) { pos++; return token.Text; }
        if (token.Kind == Kind.Number)
        {
            pos++;
            return double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
        }
        if (token.Kind == Kind.Identifier)
        {
            if (token.Text == "true") { pos++; return true; }
            if (token.Text == "false") { pos++; return false; }
            if (token.Text == "nil") { pos++; return null; }
            // Unknown expression/constant: consume until a table separator at this level.
            pos++;
            var depth = 0;
            while (pos < tokens.Count)
            {
                var t = tokens[pos].Text;
                if (t is "(" or "[" or "{") depth++;
                else if (t is ")" or "]" or "}")
                {
                    if (depth == 0) break;
                    depth--;
                }
                else if (depth == 0 && t is "," or ";" or "}") break;
                pos++;
            }
            return null;
        }
        pos++;
        return null;
    }

    private static string? AsString(object? value) => value as string;

    private static string? Stringify(object? value) => value switch
    {
        null => null,
        bool b => b ? "true" : "false",
        double d => d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture),
        string s => s,
        _ => null
    };

    private static List<Token> Tokenize(string lua)
    {
        var list = new List<Token>();
        int i = 0;
        while (i < lua.Length)
        {
            var c = lua[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '-' && i + 1 < lua.Length && lua[i + 1] == '-')
            {
                i += 2;
                if (i + 1 < lua.Length && lua[i] == '[' && lua[i + 1] == '[')
                {
                    i += 2;
                    var end = lua.IndexOf("]]", i, StringComparison.Ordinal);
                    i = end >= 0 ? end + 2 : lua.Length;
                }
                else
                {
                    while (i < lua.Length && lua[i] != '\n') i++;
                }
                continue;
            }
            if (c is '"' or '\'')
            {
                var quote = c;
                i++;
                var sb = new StringBuilder();
                while (i < lua.Length)
                {
                    var ch = lua[i++];
                    if (ch == quote) break;
                    if (ch == '\\' && i < lua.Length)
                    {
                        var esc = lua[i++];
                        sb.Append(esc switch
                        {
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            '\\' => '\\',
                            '"' => '"',
                            '\'' => '\'',
                            _ => esc
                        });
                    }
                    else sb.Append(ch);
                }
                list.Add(new Token(Kind.String, sb.ToString()));
                continue;
            }
            if (char.IsDigit(c) || (c == '-' && i + 1 < lua.Length && (char.IsDigit(lua[i + 1]) || lua[i + 1] == '.')))
            {
                var start = i;
                if (c == '-') i++;
                while (i < lua.Length && (char.IsDigit(lua[i]) || lua[i] == '.' || lua[i] is 'e' or 'E' or '+' or '-')) i++;
                list.Add(new Token(Kind.Number, lua[start..i]));
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < lua.Length && (char.IsLetterOrDigit(lua[i]) || lua[i] == '_')) i++;
                list.Add(new Token(Kind.Identifier, lua[start..i]));
                continue;
            }
            list.Add(new Token(Kind.Symbol, c.ToString()));
            i++;
        }
        return list;
    }
}

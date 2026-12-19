namespace FileMaster.Keys;

/// <summary>Loads <c>%USERPROFILE%\.config\filemaster\keymap.toml</c> (docs/KEYBINDINGS.md), the same file format as the macOS
/// version. Only the TOML subset the keymap needs: <c>[[manager.keymap]]</c> / <c>[[manager.prepend_keymap]]</c> /
/// <c>[[manager.append_keymap]]</c> tables with <c>on</c> (string or array), <c>run</c> (string or array; first entry used) and
/// <c>desc</c>.</summary>
public static class KeymapConfig
{
    public sealed record Result(List<KeyBinding> Bindings, List<string> Errors);

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "filemaster", "keymap.toml");

    /// <summary>Defaults merged with the user's file. Later bindings win in the trie, so the order is append → defaults →
    /// prepend (or only the user's <c>keymap</c> tables when present).</summary>
    public static Result Load(string? path = null, IReadOnlyList<KeyBinding>? defaults = null)
    {
        defaults ??= DefaultKeymap.Manager;
        string text;
        try { text = File.ReadAllText(path ?? DefaultPath); }
        catch { return new Result(defaults.ToList(), new()); }
        var (tables, errors) = Parse(text);
        if (tables.TryGetValue("manager.keymap", out var replace) && replace.Count > 0) return new Result(replace, errors);
        var all = new List<KeyBinding>();
        if (tables.TryGetValue("manager.append_keymap", out var append)) all.AddRange(append);
        all.AddRange(defaults);
        if (tables.TryGetValue("manager.prepend_keymap", out var prepend)) all.AddRange(prepend);
        return new Result(all, errors);
    }

    public static (Dictionary<string, List<KeyBinding>> Tables, List<string> Errors) Parse(string text)
    {
        var tables = new Dictionary<string, List<KeyBinding>>();
        var errors = new List<string>();
        string? table = null;
        var fields = new Dictionary<string, List<string>>();
        int tableLine = 0;

        void Flush()
        {
            if (table is null) return;
            try
            {
                if (!fields.TryGetValue("on", out var on) || on.Count == 0 || !fields.TryGetValue("run", out var run) || run.Count == 0)
                {
                    errors.Add($"line {tableLine}: [[{table}]] needs `on` and `run`");
                    return;
                }
                // on = "g p" is accepted as a sequence too
                var keys = on.Count == 1 ? on[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList() : on;
                var action = KeyAction.Parse(run[0]);
                if (action is null) { errors.Add($"line {tableLine}: unknown command `{run[0]}`"); return; }
                if (!tables.TryGetValue(table, out var list)) tables[table] = list = new();
                list.Add(new KeyBinding(keys.Select(NormalizeKey).ToList(), action,
                    fields.TryGetValue("desc", out var d) && d.Count > 0 ? d[0] : run[0]));
            }
            finally { fields.Clear(); }
        }

        var lines = text.Split('\n');
        for (int n = 0; n < lines.Length; n++)
        {
            var line = StripComment(lines[n]).Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("[[") && line.EndsWith("]]"))
            {
                Flush();
                table = line[2..^2].Trim();
                tableLine = n + 1;
                continue;
            }
            if (line.StartsWith('[')) { Flush(); table = null; continue; }
            int eq = line.IndexOf('=');
            if (table is null || eq < 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (Strings(value) is not { } strings) { errors.Add($"line {n + 1}: can't parse `{value}`"); continue; }
            fields[key] = strings;
        }
        Flush();
        return (tables, errors);
    }

    /// <summary>macOS files use <c>&lt;D-x&gt;</c> (⌘); on Windows that is Ctrl, so a shared keymap.toml works on both.</summary>
    private static string NormalizeKey(string k) =>
        k.StartsWith("<") && k.Contains("D-") ? k.Replace("D-", k.Contains("C-") ? "" : "C-") : k;

    /// <summary><c>"a"</c> → [a]; <c>["a", "b"]</c> → [a, b]. Basic and literal strings, <c>\"</c> and <c>\\</c> escapes.</summary>
    private static List<string>? Strings(string value)
    {
        var output = new List<string>();
        bool isArray = value.StartsWith('[');
        int i = isArray ? 1 : 0;
        while (i < value.Length)
        {
            char c = value[i];
            if (c is '"' or '\'')
            {
                var s = new System.Text.StringBuilder();
                int j = i + 1;
                while (j < value.Length && value[j] != c)
                {
                    if (c == '"' && value[j] == '\\' && j + 1 < value.Length) j++;
                    s.Append(value[j]);
                    j++;
                }
                if (j >= value.Length) return null;
                output.Add(s.ToString());
                i = j + 1;
                if (!isArray) break;
            }
            else i++;
        }
        return output.Count == 0 ? null : output;
    }

    private static string StripComment(string line)
    {
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'') quote = c;
            else if (c == '#') return line[..i];
        }
        return line;
    }
}

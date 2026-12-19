using System.Text.Json;
using FileMaster.Keys;

namespace FileMaster.Services;

/// <summary>Persisted preferences and session state in <c>%LOCALAPPDATA%\FileMaster\state.json</c> (the macOS version keeps
/// the same values in UserDefaults): view options, last folder, bookmarks, frecency, column ratio, function bar, preview size.
/// Writes are coalesced (one write at most every 400 ms) so key presses never wait on the disk.</summary>
public static class Prefs
{
    public sealed class Data
    {
        public bool ShowHidden { get; set; }
        public string SortBy { get; set; } = "natural";
        public bool SortReverse { get; set; }
        public bool DirsFirst { get; set; } = true;
        public string Linemode { get; set; } = "size";
        public bool RestoreLastFolder { get; set; } = true;
        public string? LastFolder { get; set; }
        public bool ShowGitStatus { get; set; } = true;
        public bool ShowFunctionBar { get; set; } = true;
        public double[] ColumnRatio { get; set; } = [1, 4, 3];
        public double PreviewFontSize { get; set; } = 14;
        public string PreviewView { get; set; } = "Large";
        public Dictionary<string, string> Bookmarks { get; set; } = new();
        /// <summary>path → [visits, last visit (unix seconds)]</summary>
        public Dictionary<string, double[]> Frecency { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static Data D { get; private set; } = new();
    public static event Action? Changed;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileMaster", "state.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static Timer? _saveTimer;

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath)) D = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) ?? new();
            else
            {
                // first run of this version: keep the preview view chosen with the old settings.json
                AppSettings.Load();
                D.PreviewView = AppSettings.PreviewView;
            }
        }
        catch { D = new(); }
        D.Frecency = new Dictionary<string, double[]>(D.Frecency, StringComparer.OrdinalIgnoreCase);
        if (D.ColumnRatio is not { Length: 3 } r || r.Any(v => v <= 0)) D.ColumnRatio = [1, 4, 3];
    }

    public static void Save(bool notify = true)
    {
        if (notify) Changed?.Invoke();
        _saveTimer ??= new Timer(_ => WriteNow(), null, Timeout.Infinite, Timeout.Infinite);
        _saveTimer.Change(400, Timeout.Infinite);
    }

    public static void WriteNow()
    {
        try
        {
            string text;
            lock (D) text = JsonSerializer.Serialize(D, Json);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, FilePath, true);
        }
        catch
        {
            // preferences are a convenience, never fail an action because of them
        }
    }

    public static SortBy Sort => KeyAction.ParseSort(D.SortBy) ?? Keys.SortBy.Natural;
    public static Linemode Line => Enum.TryParse<Linemode>(D.Linemode, true, out var m) ? m : Keys.Linemode.Size;

    public static string SortName(SortBy by) => by switch
    {
        Keys.SortBy.Alphabetical => "alphabetical",
        Keys.SortBy.Modified => "modified",
        Keys.SortBy.Created => "created",
        Keys.SortBy.Extension => "extension",
        Keys.SortBy.Size => "size",
        _ => "natural",
    };

    // ---------------------------------------------------------------- frecency (z), zoxide-style

    public static void RecordVisit(string path)
    {
        double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (D)
        {
            var f = D.Frecency;
            f[path] = f.TryGetValue(path, out var old) ? [old[0] + 1, now] : [1, now];
            if (f.Count > 1000)
            {
                // age out the weakest
                var keep = f.OrderByDescending(kv => Score(kv.Value, now)).Take(800).ToList();
                f.Clear();
                foreach (var kv in keep) f[kv.Key] = kv.Value;
            }
        }
        Save(notify: false);
    }

    public static List<string> FrecentFolders()
    {
        double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (D) return D.Frecency.OrderByDescending(kv => Score(kv.Value, now)).Select(kv => kv.Key).ToList();
    }

    private static double Score(double[] v, double now)
    {
        double age = now - (v.Length > 1 ? v[1] : 0);
        double weight = age < 3600 ? 4 : age < 86400 ? 2 : age < 604_800 ? 0.5 : 0.25;
        return v[0] * weight;
    }
}

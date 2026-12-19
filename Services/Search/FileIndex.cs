using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace FileMaster.Services.Search;

/// <summary>
/// In-memory index of file and folder names for "Search Everywhere" (Rider-style). Covers the user profile (minus
/// AppData, dependency/build folders and most dot-folders), cloud drive folders and the Start-menu shortcut folders.
/// Struct-of-arrays layout so a full scan of ~1M names per keystroke takes a few ms across all cores. Built in
/// parallel with FindFirstFileExW, cached on disk for instant availability at start, refreshed in the background
/// and kept current by FileSystemWatcher.
/// </summary>
public sealed class FileIndex : IDisposable
{
    private static readonly Lazy<FileIndex> LazyShared = new(() => new FileIndex(DefaultRoots(SharedExtraRoots)));
    public static FileIndex Shared => LazyShared.Value;

    /// <summary>Folders outside the profile to index too (e.g. C:\Projeler); set before <see cref="Shared"/> is first used.</summary>
    public static IEnumerable<string>? SharedExtraRoots { get; set; }

    public static string DefaultCachePath { get; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileMaster", "file-index.bin");

    internal const byte FlagDir = 1, FlagRoot = 2, FlagDeleted = 4, FlagIndexed = 8;

    /// <summary>
    /// Immutable index generation. Roots come first (name = absolute path, not searchable). Parents always precede
    /// their children, which the folder filter and subtree deletion rely on. Names are UTF-16, the form Windows
    /// returns them in: no transcoding while building and match positions index the displayed string directly.
    /// </summary>
    public sealed class Snapshot
    {
        internal readonly char[] Names;
        internal readonly int[] NameStart;
        internal readonly ushort[] NameLen;
        internal readonly int[] Parent;
        internal readonly ulong[] Masks;
        internal readonly byte[] Flags;
        internal readonly byte[] Depth;
        public int Count { get; }
        /// <summary>UTC time of the full build this generation descends from.</summary>
        public DateTime BuiltAt { get; }

        internal Snapshot(char[] names, int[] nameStart, ushort[] nameLen, int[] parent, ulong[] masks, byte[] flags,
                          byte[] depth, int count, DateTime builtAt)
        {
            Names = names; NameStart = nameStart; NameLen = nameLen; Parent = parent;
            Masks = masks; Flags = flags; Depth = depth; Count = count; BuiltAt = builtAt;
        }

        public ReadOnlySpan<char> NameSpan(int i) => Names.AsSpan(NameStart[i], NameLen[i]);
        public string Name(int i) => new(NameSpan(i));
        public bool IsDirectory(int i) => (Flags[i] & FlagDir) != 0;
        public bool IsDeleted(int i) => (Flags[i] & FlagDeleted) != 0;
        public int DepthOf(int i) => Depth[i];

        /// <summary>Number of live, searchable entries (roots and deleted entries excluded).</summary>
        public int LiveCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Count; i++) if ((Flags[i] & (FlagRoot | FlagDeleted)) == 0) n++;
                return n;
            }
        }

        public string Path(int i)
        {
            Span<int> chain = stackalloc int[256];
            int k = 0, len = 0;
            for (int j = i; j >= 0 && k < chain.Length; j = Parent[j]) { chain[k++] = j; len += NameLen[j] + 1; }
            var sb = new System.Text.StringBuilder(len);
            for (int c = k - 1; c >= 0; c--)
            {
                if (sb.Length > 0 && sb[^1] != '\\') sb.Append('\\');
                sb.Append(NameSpan(chain[c]));
            }
            return sb.ToString();
        }

        public string ParentPath(int i) => Parent[i] >= 0 ? Path(Parent[i]) : "";
    }

    public readonly record struct Result(int Index, int Score);

    private readonly object _stateLock = new();
    private volatile Snapshot? _snapshot;
    private bool _building;
    private readonly string[] _roots;

    /// <summary>The current generation, or null until the cache or the first build is loaded.</summary>
    public Snapshot? Current => _snapshot;
    public bool IsBuilding { get { lock (_stateLock) return _building; } }
    public IReadOnlyList<string> Roots => _roots;

    /// <summary>Raised on a background thread whenever a new snapshot is published.</summary>
    public event Action? Updated;

    public FileIndex(IEnumerable<string>? roots = null) => _roots = (roots ?? DefaultRoots()).ToArray();

    // MARK: Roots and skip rules

    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// The profile (AppData is skipped), cloud folders wherever they live, and both Start-menu Programs folders
    /// (the Windows counterpart of /Applications). Roots inside another root are dropped unless the outer root
    /// skips them (the per-user Start menu lives under AppData). <paramref name="extra"/>: user-chosen folders
    /// outside the profile (e.g. a projects folder on C:\ or D:\).
    /// </summary>
    public static List<string> DefaultRoots(IEnumerable<string>? extra = null)
    {
        var c = new List<string> { Profile };
        if (extra != null) c.AddRange(extra);
        foreach (var v in new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" })
            if (Environment.GetEnvironmentVariable(v) is { Length: > 0 } p) c.Add(p);
        c.Add(System.IO.Path.Combine(Profile, "iCloudDrive"));
        c.AddRange(DropboxFolders());
        var systemDrive = System.IO.Path.GetPathRoot(Environment.SystemDirectory);
        foreach (var d in DriveInfo.GetDrives())
        {
            // Google Drive for desktop mounts a virtual drive; never touch network/optical drives (they can hang).
            if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || d.Name.Equals(systemDrive, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (d.IsReady && d.VolumeLabel.Equals("Google Drive", StringComparison.OrdinalIgnoreCase)) c.Add(d.Name);
            }
            catch { }
        }
        c.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs"));
        c.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"));

        var roots = new List<string>();
        foreach (var raw in c)
        {
            var r = raw.Length > 3 ? raw.TrimEnd('\\') : raw;
            if (!Directory.Exists(r) || roots.Contains(r, StringComparer.OrdinalIgnoreCase)) continue;
            roots.Add(r);
        }
        return roots.Where(r => !roots.Any(o => !ReferenceEquals(o, r) && IsUnder(r, o) && !SkipPaths.Any(s => IsUnder(r, s) || r.Equals(s, StringComparison.OrdinalIgnoreCase)))).ToList();
    }

    private static bool IsUnder(string path, string dir) =>
        path.Length > dir.Length && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase) &&
        (dir.EndsWith('\\') || path[dir.Length] == '\\');

    private static IEnumerable<string> DropboxFolders()
    {
        var info = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Dropbox\info.json");
        var list = new List<string>();
        try
        {
            if (!File.Exists(info)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(info));
            foreach (var account in doc.RootElement.EnumerateObject())
                if (account.Value.ValueKind == JsonValueKind.Object && account.Value.TryGetProperty("path", out var p) && p.GetString() is { } s)
                    list.Add(s);
        }
        catch { }
        return list;
    }

    /// <summary>Never indexed (not even the name).</summary>
    internal static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".svn", ".hg", ".vs", "__pycache__", ".gradle", ".venv", "venv", ".tox", ".next",
        ".nuxt", ".turbo", ".pnpm-store", "$RECYCLE.BIN",
    };

    /// <summary>
    /// Build output: the folder itself is found, its contents are not. Only below depth 1, so a personal ~\bin of
    /// tools is still indexed.
    /// </summary>
    internal static readonly HashSet<string> NoDescendNames = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "build", "target" };

    /// <summary>Dot/hidden folders that hold user-edited files are still indexed.</summary>
    internal static readonly HashSet<string> HiddenAllow = new(StringComparer.OrdinalIgnoreCase)
        { ".config", ".ssh", ".github", ".vscode", ".idea" };

    internal static readonly HashSet<string> SkipPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        System.IO.Path.Combine(Profile, "AppData"),
        // Installed editor extensions (tens of thousands of files), not user files; repo-level .vscode stays.
        System.IO.Path.Combine(Profile, @".vscode\extensions"),
        // Go module cache: a dependency store like node_modules.
        System.IO.Path.Combine(Profile, @"go\pkg"),
    };

    internal static bool IsHidden(ReadOnlySpan<char> name, FileAttributes a) =>
        (a & FileAttributes.Hidden) != 0 || (name.Length > 0 && name[0] == '.');

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SkipNamesSpan = SkipNames.GetAlternateLookup<ReadOnlySpan<char>>();
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> NoDescendSpan = NoDescendNames.GetAlternateLookup<ReadOnlySpan<char>>();
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> HiddenAllowSpan = HiddenAllow.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Is the entry indexed at all?</summary>
    private static bool Keeps(ListBuffer buf, in RawEntry e) => !e.IsSystem && !SkipNamesSpan.Contains(buf.Name(e));

    /// <summary>
    /// Path of <paramref name="e"/> (a child of <paramref name="dirPath"/> at <paramref name="depth"/>) if it is a
    /// folder whose contents are indexed, else null.
    /// </summary>
    private static string? DescendPath(ListBuffer buf, in RawEntry e, string dirPath, int depth)
    {
        if (!e.IsDirectory || e.IsLink) return null;
        var name = buf.Name(e);
        if (IsHidden(name, e.Attr) && !HiddenAllowSpan.Contains(name)) return null;
        if (depth > 1 && NoDescendSpan.Contains(name)) return null;
        var path = Join(dirPath, name);
        return SkipPaths.Contains(path) ? null : path;
    }

    private static string Join(string dir, ReadOnlySpan<char> name) =>
        dir.EndsWith('\\') ? string.Concat(dir, name) : string.Concat(dir, "\\", name);

    // MARK: Building

    /// <summary>Load the disk cache (if any), start watching for changes, then rebuild; all off the calling thread.</summary>
    public void Start(string? cachePath = null)
    {
        cachePath ??= DefaultCachePath;
        Task.Run(() =>
        {
            if (_snapshot == null && Load(cachePath) is { } s) Publish(s);
            lock (_updateLock)
            {
                _watching = true;
                if (_snapshot is { } cur) SyncWatchers(cur);
            }
            Rebuild(cachePath);
        });
    }

    /// <summary>
    /// Full rebuild if older than <paramref name="maxAge"/> (default 1 h; call when the search opens). Live updates
    /// keep the index current in between; this only repairs anything the watchers missed.
    /// </summary>
    public void RefreshIfStale(string? cachePath = null, TimeSpan? maxAge = null)
    {
        var s = _snapshot;
        if (s == null || DateTime.UtcNow - s.BuiltAt <= (maxAge ?? TimeSpan.FromHours(1))) return;
        cachePath ??= DefaultCachePath;
        Task.Run(() => Rebuild(cachePath));
    }

    /// <summary>Synchronous full build + publish (+ save). Returns immediately if a build is already running.</summary>
    public void Rebuild(string? cachePath)
    {
        lock (_stateLock)
        {
            if (_building) return;
            _building = true;
        }
        lock (_updateLock) _changedDuringBuild.Clear();
        Snapshot built;
        try { built = Build(_roots); }
        catch
        {
            lock (_stateLock) _building = false;
            throw;
        }
        Snapshot pub;
        // Folders that changed while we were walking may be missing from `built`: re-apply them, then publish.
        lock (_updateLock)
        {
            var changed = _changedDuringBuild.ToList();
            _changedDuringBuild.Clear();
            lock (_stateLock) _building = false;
            _dirMap = null;
            pub = changed.Count == 0 ? built : Apply(changed, built) ?? built;
            Publish(pub);
            if (_watching) SyncWatchers(pub);
        }
        if (cachePath != null)
        {
            try { Save(pub, cachePath); }
            catch { /* cache is an optimisation only */ }
        }
    }

    private void Publish(Snapshot s)
    {
        _snapshot = s;
        var handler = Updated;
        if (handler != null) ThreadPool.QueueUserWorkItem(_ => handler());
    }

    /// <summary>
    /// Growable arrays of a generation; the walk shared by the full build and live updates. Everything except Flags is
    /// append-only and a snapshot never reads past its own Count, so a live update shares those arrays with the
    /// snapshot it starts from and only copies Flags (1 byte/entry instead of the whole index). Safe because updates
    /// run one at a time under the update lock, always on the latest generation.
    /// </summary>
    private sealed class Builder
    {
        public char[] Names;
        public int NamesLen;
        public int[] NameStart;
        public ushort[] NameLen;
        public int[] Parent;
        public ulong[] Masks;
        public byte[] Flags;
        public byte[] Depth;
        public int Count;
        public DateTime BuiltAt = DateTime.UtcNow;

        public Builder(int capacity = 1 << 18)
        {
            Names = new char[capacity * 16];
            NameStart = new int[capacity]; NameLen = new ushort[capacity]; Parent = new int[capacity];
            Masks = new ulong[capacity]; Flags = new byte[capacity]; Depth = new byte[capacity];
        }

        public Builder(Snapshot s)
        {
            Names = s.Names; NameStart = s.NameStart; NameLen = s.NameLen; Parent = s.Parent; Masks = s.Masks; Depth = s.Depth;
            NamesLen = s.Count == 0 ? 0 : s.NameStart[s.Count - 1] + s.NameLen[s.Count - 1];
            Flags = new byte[s.NameStart.Length];
            Array.Copy(s.Flags, Flags, s.Count);
            Count = s.Count;
            BuiltAt = s.BuiltAt;
        }

        private void EnsureCapacity(int extra, int chars)
        {
            if (NamesLen + chars > Names.Length) Array.Resize(ref Names, Math.Max(Names.Length * 2, NamesLen + chars));
            if (Count + extra <= NameStart.Length) return;
            int cap = Math.Max(NameStart.Length * 2, Count + extra);
            Array.Resize(ref NameStart, cap); Array.Resize(ref NameLen, cap); Array.Resize(ref Parent, cap);
            Array.Resize(ref Masks, cap); Array.Resize(ref Flags, cap); Array.Resize(ref Depth, cap);
        }

        public int Add(ReadOnlySpan<char> name, int parent, byte flags, int depth, ulong mask)
        {
            if (name.Length > ushort.MaxValue) name = name[..ushort.MaxValue];
            EnsureCapacity(1, name.Length);
            int i = Count++;
            name.CopyTo(Names.AsSpan(NamesLen));
            NameStart[i] = NamesLen;
            NameLen[i] = (ushort)name.Length;
            NamesLen += name.Length;
            Parent[i] = parent;
            Masks[i] = mask;
            Flags[i] = flags;
            Depth[i] = (byte)Math.Min(depth, 255);
            return i;
        }

        public void Reserve(int extra, int chars) => EnsureCapacity(extra, chars);

        public Snapshot ToSnapshot() => new(Names, NameStart, NameLen, Parent, Masks, Flags, Depth, Count, BuiltAt);

        /// <summary>
        /// Walks from already-added folders on all cores. Listing runs outside the lock; only the append is serialized.
        /// <paramref name="onDir"/> sees every folder added (under the builder lock).
        /// </summary>
        public void Walk(IEnumerable<(int Index, string Path, int Depth)> start, Action<string, int>? onDir = null,
                         int threads = 0)
        {
            DirLister.ParallelWalk<(int Index, string Path, int Depth)>(start, (dir, buf, enqueue) =>
            {
                if (!DirLister.List(dir.Path, buf)) return;
                int d = dir.Depth + 1;
                var plan = PlanEntries(buf, dir.Path, d);
                List<(int, string, int)>? sub = null;
                lock (this)
                {
                    Reserve(plan.Count, buf.NamesLen);
                    foreach (var (k, mask, childPath) in plan)
                    {
                        ref var e = ref buf.Items[k];
                        bool descend = childPath != null;
                        int i = Add(buf.Name(e), dir.Index, (byte)((e.IsDirectory ? FlagDir : 0) | (descend ? FlagIndexed : 0)), d, mask);
                        if (!descend) continue;
                        (sub ??= []).Add((i, childPath!, d));
                        onDir?.Invoke(childPath!, i);
                    }
                }
                if (sub != null) foreach (var s in sub) enqueue(s);
            }, threads > 0 ? threads : DirLister.DefaultThreads);
        }
    }

    /// <summary>Kept entries of a listing: (item index, char mask, child path if it is walked).</summary>
    private static List<(int K, ulong Mask, string? ChildPath)> PlanEntries(ListBuffer buf, string dirPath, int depth)
    {
        var plan = new List<(int, ulong, string?)>(buf.Count);
        for (int k = 0; k < buf.Count; k++)
        {
            ref var e = ref buf.Items[k];
            if (!Keeps(buf, e)) continue;
            plan.Add((k, Matcher.Mask(buf.Name(e)), DescendPath(buf, e, dirPath, depth)));
        }
        return plan;
    }

    public static Snapshot Build(IEnumerable<string> roots)
    {
        var b = new Builder();
        var level = new List<(int, string, int)>();
        foreach (var r in roots)
        {
            if (!Directory.Exists(r)) continue;
            int i = b.Add(r, -1, FlagDir | FlagRoot | FlagIndexed, 0, 0);
            level.Add((i, r, 0));
        }
        b.Walk(level);
        return b.ToSnapshot();
    }

    // MARK: Live updates (FileSystemWatcher)

    /// <summary>Serializes live updates, watcher changes and the hand-over at the end of a rebuild.</summary>
    private readonly object _updateLock = new();
    private readonly object _pendingLock = new();
    private HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private bool _flushScheduled;
    private Timer? _flushTimer;
    // The rest is touched only under _updateLock.
    private readonly HashSet<string> _changedDuringBuild = new(StringComparer.OrdinalIgnoreCase);
    private bool _watching;
    private bool _disposed;
    /// <summary>Indexed folder path → entry index for <see cref="_dirMapOwner"/> (built lazily, extended by Apply).</summary>
    private Dictionary<string, int>? _dirMap;
    private Snapshot? _dirMapOwner;
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastOverflowRebuild;

    /// <summary>Start watching without a cache/rebuild (tests). <see cref="Start"/> does this itself.</summary>
    public void StartWatching()
    {
        lock (_updateLock)
        {
            _watching = true;
            if (_snapshot is { } s) SyncWatchers(s);
        }
    }

    /// <summary>
    /// Roots are watched non-recursively and each indexed top-level folder recursively, so the churn in AppData and
    /// unindexed dot-folders of the profile never reaches us (and cannot overflow the watcher buffers).
    /// </summary>
    private void SyncWatchers(Snapshot s)
    {
        if (_disposed) return;
        var want = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var rootPath = new Dictionary<int, string>();
        for (int i = 0; i < s.Count; i++)
        {
            byte f = s.Flags[i];
            if ((f & FlagDeleted) != 0 || (f & FlagIndexed) == 0) continue;
            if (s.Depth[i] == 0) { var p = s.Name(i); rootPath[i] = p; want[p] = false; }
            else if (s.Depth[i] == 1 && rootPath.TryGetValue(s.Parent[i], out var rp)) want[Join(rp, s.NameSpan(i))] = true;
        }
        foreach (var (path, w) in _watchers.ToList())
        {
            if (want.TryGetValue(path, out var rec) && rec == w.IncludeSubdirectories) continue;
            w.Dispose();
            _watchers.Remove(path);
        }
        foreach (var (path, recursive) in want)
        {
            if (_watchers.ContainsKey(path)) continue;
            try
            {
                var w = new FileSystemWatcher(path)
                {
                    IncludeSubdirectories = recursive,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    InternalBufferSize = 64 * 1024,
                };
                w.Created += (_, e) => Enqueue(e.FullPath);
                w.Deleted += (_, e) => Enqueue(e.FullPath);
                w.Renamed += (_, e) => { Enqueue(e.OldFullPath); Enqueue(e.FullPath); };
                w.Error += (_, _) => OnOverflow();
                w.EnableRaisingEvents = true;
                _watchers[path] = w;
                // Anything created between the walk and this watcher starting would be missed: re-list once.
                if (recursive) EnqueueDir(path);
            }
            catch { /* vanished or inaccessible: the next rebuild repairs it */ }
        }
    }

    private void Enqueue(string changedPath)
    {
        var dir = System.IO.Path.GetDirectoryName(changedPath);
        if (dir != null) EnqueueDir(dir);
    }

    private void EnqueueDir(string dir)
    {
        lock (_pendingLock)
        {
            _pending.Add(dir);
            if (_flushScheduled) return;
            _flushScheduled = true;
            // Coalesce bursts (copies, git checkouts, builds) into one update.
            _flushTimer ??= new Timer(_ => Flush());
            _flushTimer.Change(300, Timeout.Infinite);
        }
    }

    private void OnOverflow()
    {
        // Lost events: a full rebuild repairs them, at most every 5 minutes.
        if (DateTime.UtcNow - _lastOverflowRebuild < TimeSpan.FromMinutes(5)) return;
        _lastOverflowRebuild = DateTime.UtcNow;
        Task.Run(() => Rebuild(DefaultCachePathFor(this)));
    }

    private static string? DefaultCachePathFor(FileIndex index) => ReferenceEquals(index, Shared) ? DefaultCachePath : null;

    private void Flush()
    {
        HashSet<string> changed;
        lock (_pendingLock)
        {
            changed = _pending;
            _pending = new(StringComparer.OrdinalIgnoreCase);
            _flushScheduled = false;
        }
        if (changed.Count == 0) return;
        lock (_updateLock)
        {
            if (_disposed) return;
            if (IsBuilding) _changedDuringBuild.UnionWith(changed);
            if (_snapshot is not { } s) return;
            try
            {
                if (Apply(changed.ToList(), s) is not { } updated) return;
                Publish(updated);
                SyncWatchers(updated);
            }
            catch { /* a folder vanishing mid-update is repaired by the next event or rebuild */ }
        }
    }

    /// <summary>
    /// Re-list the changed folders the index descends into, append what's new (walking new folders), flag what's
    /// gone (with its subtree). Returns null when nothing changed. Runs under <see cref="_updateLock"/>.
    /// </summary>
    private Snapshot? Apply(List<string> changed, Snapshot s)
    {
        var map = DirMap(s);
        // Parents first, so a new folder is walked once from its parent and then skipped as its own event.
        var dirs = changed.Select(p => (Path: p.Length > 3 ? p.TrimEnd('\\') : p, Index: map.TryGetValue(p.Length > 3 ? p.TrimEnd('\\') : p, out var i) ? i : -1))
                          .Where(x => x.Index >= 0).OrderBy(x => x.Path.Length).ToList();
        if (dirs.Count == 0) return null;
        var b = new Builder(s);
        var walked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool removedDir = false, dirty = false;

        // Children of each changed folder (one pass over the parent array).
        var wanted = dirs.Select(d => d.Index).ToHashSet();
        var children = new Dictionary<int, Dictionary<string, int>>();
        for (int i = 0; i < s.Count; i++)
        {
            int p = s.Parent[i];
            if (p < 0 || (s.Flags[i] & FlagDeleted) != 0 || !wanted.Contains(p)) continue;
            if (!children.TryGetValue(p, out var m)) children[p] = m = new Dictionary<string, int>(StringComparer.Ordinal);
            m[s.Name(i)] = i;
        }

        var buf = new ListBuffer();
        foreach (var (path, idx) in dirs)
        {
            if (walked.Contains(path)) continue;
            if (!DirLister.List(path, buf)) { buf.Clear(); if (Directory.Exists(path)) continue; }
            var existing = children.GetValueOrDefault(idx) ?? new Dictionary<string, int>(StringComparer.Ordinal);
            int d = b.Depth[idx] + 1;
            var newDirs = new List<(int, string, int)>();
            foreach (var (k, mask, childPath) in PlanEntries(buf, path, d))
            {
                ref var e = ref buf.Items[k];
                if (existing.Remove(new string(buf.Name(e)))) continue;
                bool descend = childPath != null;
                int i = b.Add(buf.Name(e), idx, (byte)((e.IsDirectory ? FlagDir : 0) | (descend ? FlagIndexed : 0)), d, mask);
                dirty = true;
                if (!descend) continue;
                newDirs.Add((i, childPath!, d));
                map[childPath!] = i;
                walked.Add(childPath!);
            }
            b.Walk(newDirs, (p, i) => { map[p] = i; walked.Add(p); }, threads: 4);
            foreach (var i in existing.Values) // gone
            {
                b.Flags[i] |= FlagDeleted;
                if ((b.Flags[i] & FlagDir) != 0) removedDir = true;
                dirty = true;
            }
        }
        if (!dirty) return null;
        if (removedDir)
        {
            // A deleted folder takes its whole subtree with it (parents precede children).
            for (int i = 0; i < b.Count; i++)
            {
                int p = b.Parent[i];
                if (p >= 0 && (b.Flags[p] & FlagDeleted) != 0) b.Flags[i] |= FlagDeleted;
            }
            foreach (var key in map.Where(kv => (b.Flags[kv.Value] & FlagDeleted) != 0).Select(kv => kv.Key).ToList()) map.Remove(key);
        }
        var outSnap = b.ToSnapshot();
        _dirMap = map;
        _dirMapOwner = outSnap;
        return outSnap;
    }

    private Dictionary<string, int> DirMap(Snapshot s)
    {
        if (_dirMap != null && ReferenceEquals(_dirMapOwner, s)) return _dirMap;
        var m = new Dictionary<string, int>(s.Count / 8, StringComparer.OrdinalIgnoreCase);
        // Folder paths built top-down from the parent's path (parents precede children).
        var paths = new string?[s.Count];
        for (int i = 0; i < s.Count; i++)
        {
            byte f = s.Flags[i];
            if ((f & FlagIndexed) == 0 || (f & FlagDeleted) != 0) continue;
            int p = s.Parent[i];
            string path;
            if (p < 0) path = s.Name(i);
            else if (paths[p] is { } pp) path = Join(pp, s.NameSpan(i));
            else continue;
            paths[i] = path;
            m[path] = i;
        }
        _dirMap = m;
        _dirMapOwner = s;
        return m;
    }

    public void Dispose()
    {
        lock (_updateLock)
        {
            _disposed = true;
            foreach (var w in _watchers.Values) w.Dispose();
            _watchers.Clear();
        }
        _flushTimer?.Dispose();
    }

    // MARK: Disk cache (raw arrays, read straight into the final arrays)

    private const uint Magic = 0x464D4957; // "FMIW"
    private const uint Version = 2; // 2: mask bit 40 = raw non-ASCII char

    public static void Save(Snapshot s, string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        int n = s.Count;
        int namesLen = n == 0 ? 0 : s.NameStart[n - 1] + s.NameLen[n - 1];
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            Span<byte> head = stackalloc byte[24];
            BitConverter.TryWriteBytes(head, Magic);
            BitConverter.TryWriteBytes(head[4..], Version);
            BitConverter.TryWriteBytes(head[8..], s.BuiltAt.ToBinary());
            BitConverter.TryWriteBytes(head[16..], n);
            BitConverter.TryWriteBytes(head[20..], namesLen);
            f.Write(head);
            f.Write(MemoryMarshal.AsBytes(s.Names.AsSpan(0, namesLen)));
            f.Write(MemoryMarshal.AsBytes(s.NameStart.AsSpan(0, n)));
            f.Write(MemoryMarshal.AsBytes(s.NameLen.AsSpan(0, n)));
            f.Write(MemoryMarshal.AsBytes(s.Parent.AsSpan(0, n)));
            f.Write(MemoryMarshal.AsBytes(s.Masks.AsSpan(0, n)));
            f.Write(s.Flags.AsSpan(0, n));
            f.Write(s.Depth.AsSpan(0, n));
        }
        File.Move(tmp, path, overwrite: true);
    }

    public static Snapshot? Load(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            Span<byte> head = stackalloc byte[24];
            f.ReadExactly(head);
            if (BitConverter.ToUInt32(head) != Magic || BitConverter.ToUInt32(head[4..]) != Version) return null;
            var builtAt = DateTime.FromBinary(BitConverter.ToInt64(head[8..]));
            int n = BitConverter.ToInt32(head[16..]), namesLen = BitConverter.ToInt32(head[20..]);
            long expect = 24L + namesLen * 2L + n * (4L + 2 + 4 + 8 + 1 + 1);
            if (n < 0 || namesLen < 0 || f.Length != expect) return null;
            var names = new char[namesLen];
            var ns = new int[n];
            var nl = new ushort[n];
            var parent = new int[n];
            var masks = new ulong[n];
            var flags = new byte[n];
            var depth = new byte[n];
            f.ReadExactly(MemoryMarshal.AsBytes(names.AsSpan()));
            f.ReadExactly(MemoryMarshal.AsBytes(ns.AsSpan()));
            f.ReadExactly(MemoryMarshal.AsBytes(nl.AsSpan()));
            f.ReadExactly(MemoryMarshal.AsBytes(parent.AsSpan()));
            f.ReadExactly(MemoryMarshal.AsBytes(masks.AsSpan()));
            f.ReadExactly(flags);
            f.ReadExactly(depth);
            return new Snapshot(names, ns, nl, parent, masks, flags, depth, n, builtAt);
        }
        catch { return null; }
    }

    // MARK: Searching

    /// <summary>
    /// Incremental search state for one snapshot: when the next query extends this one, only the previous matches
    /// are rescanned. One search at a time per session (the UI serializes them).
    /// </summary>
    public sealed class Session(Snapshot snapshot)
    {
        public Snapshot Snapshot { get; } = snapshot;
        internal string LastQuery = "";
        internal string[] LastDirParts = [];
        internal int[]? Candidates;
        private string[] _progressParts = [];
        private byte[]? _progress;

        /// <summary>
        /// For every entry: how many of <paramref name="parts"/> its path (itself included, if a folder) matches in
        /// order, one part per folder name (substring or humps: `fm` → FileMaster). One linear pass, cached.
        /// </summary>
        internal byte[] FolderProgress(string[] parts)
        {
            if (_progress != null && parts.AsSpan().SequenceEqual(_progressParts)) return _progress;
            var s = Snapshot;
            var masks = parts.Select(p => Matcher.Mask(p)).ToArray();
            var prog = new byte[s.Count];
            for (int i = 0; i < s.Count; i++)
            {
                int p = s.Parent[i];
                int k = p >= 0 ? prog[p] : 0;
                byte f = s.Flags[i];
                if (k < parts.Length && (f & FlagDir) != 0)
                {
                    var name = s.NameSpan(i);
                    if ((f & FlagRoot) != 0)
                    {
                        // Root: absolute path, match component by component.
                        foreach (var range in name.SplitAny('\\', '/'))
                            if (k < parts.Length && Matcher.FolderMatches(name[range], parts[k])) k++;
                    }
                    else if ((s.Masks[i] & masks[k]) == masks[k] && Matcher.FolderMatches(name, parts[k], (s.Masks[i] & Matcher.NonAsciiBit) == 0)) k++;
                }
                prog[i] = (byte)k;
            }
            _progressParts = parts;
            _progress = prog;
            return prog;
        }
    }

    private const int Chunk = 4096;

    /// <summary>
    /// Ranked top <paramref name="limit"/> matches plus the total match count. The query may contain `/` (or `\`):
    /// the last part matches the name, earlier parts must match folder names of the path in order, e.g. `fm/docs/road`.
    /// </summary>
    public static (Result[] Results, int Total) Search(Session session, string query, int limit = 300)
    {
        var s = session.Snapshot;
        var parts = query.Split('/', '\\').Select(Matcher.Prepare).Where(p => p.Length > 0).ToArray();
        if (parts.Length == 0) return ([], 0);
        string q = parts[^1];
        var dirParts = parts[..^1];
        ulong qmask = Matcher.Mask(q);

        // Narrow from the previous matches when this query extends the last one (same folder filters or more).
        bool extends = session.Candidates != null && session.LastQuery.Length > 0 && q.StartsWith(session.LastQuery, StringComparison.Ordinal)
                       && dirParts.Length >= session.LastDirParts.Length
                       && dirParts.AsSpan(0, session.LastDirParts.Length).SequenceEqual(session.LastDirParts);
        int[]? source = extends ? session.Candidates : null;
        byte[]? progress = dirParts.Length > 0 ? session.FolderProgress(dirParts) : null;
        int need = dirParts.Length;

        int total = source?.Length ?? s.Count;
        int chunks = (total + Chunk - 1) / Chunk;
        var perChunk = new long[chunks][];
        var counts = new int[chunks];
        char[] names = s.Names;
        int[] starts = s.NameStart, parent = s.Parent;
        ushort[] lens = s.NameLen;
        ulong[] masks = s.Masks;
        byte[] flags = s.Flags, depth = s.Depth;

        void ScanChunk(int c)
        {
            int lo = c * Chunk, hi = Math.Min(total, lo + Chunk);
            long[]? found = null;
            int n = 0;
            for (int k = lo; k < hi; k++)
            {
                int i = source != null ? source[k] : k;
                if ((masks[i] & qmask) != qmask || (flags[i] & (FlagRoot | FlagDeleted)) != 0) continue;
                if (progress != null && progress[parent[i]] != need) continue;
                if (!Matcher.TryScore(names.AsSpan(starts[i], lens[i]), q, (masks[i] & Matcher.NonAsciiBit) == 0, out int score)) continue;
                score -= depth[i] * 3;
                found ??= ArrayPool<long>.Shared.Rent(hi - lo);
                // score high, index low: one long sorts by score desc, then index asc.
                found[n++] = ((long)score << 32) | (uint)(int.MaxValue - i);
            }
            perChunk[c] = found!;
            counts[c] = n;
        }

        if (chunks <= 1) { if (chunks == 1) ScanChunk(0); }
        else Parallel.For(0, chunks, ScanChunk);

        var offsets = new int[chunks + 1];
        for (int c = 0; c < chunks; c++) offsets[c + 1] = offsets[c] + counts[c];
        int matched = offsets[chunks];
        var cands = GC.AllocateUninitializedArray<int>(matched);

        // Per chunk, in parallel: its matches become narrowing candidates, then it keeps only its own top `limit`.
        void FinishChunk(int c)
        {
            if (perChunk[c] is not { } arr) return;
            int n = counts[c], o = offsets[c];
            for (int k = 0; k < n; k++) cands[o + k] = int.MaxValue - (int)(uint)arr[k];
            if (n <= limit) return;
            long kth = Select(arr.AsSpan(0, n), n - limit);
            int m = 0;
            for (int k = 0; k < n; k++) if (arr[k] >= kth) arr[m++] = arr[k];
            counts[c] = m;
        }

        if (chunks <= 1) { if (chunks == 1) FinishChunk(0); }
        else Parallel.For(0, chunks, FinishChunk);

        int survivors = 0;
        foreach (var n in counts) survivors += n;
        var keys = new long[survivors];
        int o2 = 0;
        for (int c = 0; c < chunks; c++)
        {
            if (perChunk[c] is not { } arr) continue;
            arr.AsSpan(0, counts[c]).CopyTo(keys.AsSpan(o2));
            ArrayPool<long>.Shared.Return(arr);
            o2 += counts[c];
        }

        session.LastQuery = q;
        session.LastDirParts = dirParts;
        session.Candidates = cands;

        Span<long> top;
        if (survivors > limit * 4)
        {
            // Top-k without sorting everything: the k-th largest key as a threshold, then sort the survivors.
            long kth = Select(keys, survivors - limit);
            int m = 0;
            for (int k = 0; k < survivors; k++) if (keys[k] >= kth) keys[m++] = keys[k];
            top = keys.AsSpan(0, m);
        }
        else top = keys;
        top.Sort();
        int take = Math.Min(limit, top.Length);
        var results = new Result[take];
        for (int r = 0; r < take; r++)
        {
            long key = top[top.Length - 1 - r];
            results[r] = new Result(int.MaxValue - (int)(uint)key, (int)(key >> 32));
        }
        return (results, matched);
    }

    /// <summary>n-th smallest (0-based) via Hoare quickselect, in place, expected O(n).</summary>
    private static long Select(Span<long> a, int n)
    {
        int lo = 0, hi = a.Length - 1;
        while (lo < hi)
        {
            long pivot = a[(lo + hi) >>> 1];
            int i = lo, j = hi;
            while (i <= j)
            {
                while (a[i] < pivot) i++;
                while (a[j] > pivot) j--;
                if (i <= j) { (a[i], a[j]) = (a[j], a[i]); i++; j--; }
            }
            if (n <= j) hi = j;
            else if (n >= i) lo = i;
            else return a[n];
        }
        return a[n];
    }
}

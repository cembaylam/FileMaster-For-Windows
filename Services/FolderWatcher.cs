namespace FileMaster.Services;

/// <summary>Live updates for the shown folders (the macOS version uses FSEvents): one non-recursive FileSystemWatcher per
/// folder, events coalesced for 150 ms and reported once per folder on the UI thread, so a burst (an unzip, a build) costs one
/// re-list instead of thousands.</summary>
public sealed class FolderWatcher : IDisposable
{
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _queue;
    private readonly Action<HashSet<string>> _onChange;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;

    public FolderWatcher(Microsoft.UI.Dispatching.DispatcherQueue queue, Action<HashSet<string>> onChange)
    {
        _queue = queue;
        _onChange = onChange;
        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(150);
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) =>
        {
            HashSet<string> batch;
            lock (_pending)
            {
                batch = new HashSet<string>(_pending, StringComparer.OrdinalIgnoreCase);
                _pending.Clear();
            }
            if (batch.Count > 0) _onChange(batch);
        };
    }

    /// <summary>Watch exactly these folders (others are dropped).</summary>
    public void Watch(IEnumerable<string?> folders)
    {
        var want = new HashSet<string>(folders.Where(f => !string.IsNullOrEmpty(f)).Select(f => f!.TrimEnd('\\')), StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _watchers.Keys.Where(k => !want.Contains(k)).ToList())
        {
            _watchers[gone].Dispose();
            _watchers.Remove(gone);
        }
        foreach (var dir in want)
        {
            if (_watchers.ContainsKey(dir)) continue;
            try
            {
                var w = new FileSystemWatcher(dir.Length == 2 ? dir + "\\" : dir)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite
                                   | NotifyFilters.Attributes,
                    InternalBufferSize = 64 * 1024,
                };
                w.Created += (_, _) => Post(dir);
                w.Deleted += (_, _) => Post(dir);
                w.Renamed += (_, _) => Post(dir);
                w.Changed += (_, _) => Post(dir);
                w.Error += (_, _) => Post(dir); // buffer overflow: just re-list
                w.EnableRaisingEvents = true;
                _watchers[dir] = w;
            }
            catch
            {
                // drives that are not ready, network paths that refuse watching: the folder simply has no live updates
            }
        }
    }

    private void Post(string dir)
    {
        lock (_pending) _pending.Add(dir);
        _queue.TryEnqueue(() => { if (!_timer.IsRunning) _timer.Start(); });
    }

    public void Dispose()
    {
        foreach (var w in _watchers.Values) w.Dispose();
        _watchers.Clear();
    }
}

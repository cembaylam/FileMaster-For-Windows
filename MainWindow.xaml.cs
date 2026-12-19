using System.Collections.ObjectModel;
using System.Diagnostics;
using FileMaster.Keys;
using FileMaster.Models;
using FileMaster.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.System;

namespace FileMaster;

/// <summary>
/// One window, a yazi-style three-column browser that mirrors the macOS version (github.com/cembaylam/FileMaster).
/// Feature groups live in partial files: Keys (dispatch), Chrome (title bar, tabs, command bar, status, which-key),
/// Rows (row painting), Picker (picker + prompt), Find (find/filter/search/jump/bookmarks), Ops (file operations),
/// Overlays (help, info, tasks, open with), plus the preview and viewer files.
/// </summary>
public sealed partial class MainWindow : Window
{
    private enum Mode { Normal, Prompt, Picker, Confirm, Viewer }

    private Mode _mode = Mode.Normal;
    private string? _cwd;                       // null = "This PC" (drive list)
    private List<FileEntry> _all = new();
    private RangeCollection<FileEntry> _view = new();   // what the middle column shows; edited in place by file ops
    private int _navCount, _refreshCount;
    private int _index = -1;
    private bool _suppressSelection;
    private bool _started;
    private CancellationTokenSource? _navCts;
    private CancellationTokenSource? _iconCts, _parentIconCts;
    private string? _parentPath;               // folder shown in the parent column
    private List<FileEntry> _parentItems = new();

    /// <summary>Cursor position per folder (by path), restored when the folder is shown again.</summary>
    private readonly Dictionary<string, string> _lastSelected = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Selection (yazi's "selected", toggled with Tab/v): full paths, may span folders.</summary>
    private readonly HashSet<string> _marks = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Live filter per folder (f).</summary>
    private readonly Dictionary<string, string> _filters = new(StringComparer.OrdinalIgnoreCase);
    private string _filter => _cwd is not null && _filters.TryGetValue(_cwd, out var f) ? f : "";

    private SortBy _sortBy;
    private bool _sortReverse, _dirsFirst, _showHidden;
    private Linemode _linemode;

    private readonly Stack<string?> _back = new();
    private readonly Stack<string?> _forward = new();

    private sealed class TabState { public string? Cwd; public string? Selected; }
    private readonly List<TabState> _tabs = new() { new TabState() };
    private int _tab;

    private readonly FolderWatcher _watcher;
    private GitStatus.Snapshot? _git;
    private CancellationTokenSource? _gitCts;

    private Palette P => Palette.For(Root.ActualTheme);

    public MainWindow()
    {
        InitializeComponent();
        Prefs.Load();
        Title = "FileMaster";
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "FileMaster.ico")); } catch { }

        _sortBy = Prefs.Sort;
        _sortReverse = Prefs.D.SortReverse;
        _dirsFirst = Prefs.D.DirsFirst;
        _showHidden = Prefs.D.ShowHidden;
        _linemode = Prefs.Line;
        PreviewText.FontSize = Prefs.D.PreviewFontSize;
        ApplyColumnRatio();

        _watcher = new FolderWatcher(DispatcherQueue, OnFoldersChanged);
        InitKeys();
        InitChrome();
        InitViewMode();

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            // below this the three columns become unusable
            try { presenter.PreferredMinimumWidth = 900; presenter.PreferredMinimumHeight = 520; } catch { }
        }

        PreviewHost.SizeChanged += OnPreviewHostSizeChanged;
        AppWindow.Resize(new SizeInt32(1700, 960));

        ViewerHost.SizeChanged += (_, _) =>
        {
            if (_vk == VKind.Image) ApplyFit(widthOnly: false); // keep the picture centred on resize
        };
        Root.PreviewKeyDown += OnPreviewKeyDown;
        Root.CharacterReceived += OnCharacterReceived;
        // Keys only reach Root while focus is inside it: clicking a separator, the preview or empty space would drop the focus and
        // every shortcut would silently stop working, so the file list takes it back after every click.
        Root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (_mode is not (Mode.Normal or Mode.Viewer)) return;
            for (var d = e.OriginalSource as DependencyObject; d is not null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
                if (d == ViewModeButton || d is Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase) return;
            DispatcherQueue.TryEnqueue(() => { if (_mode is Mode.Normal or Mode.Viewer) CurrentList.Focus(FocusState.Programmatic); });
        }), true);
        // mouse back / forward buttons: history, like Explorer
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(async (_, e) =>
        {
            var props = e.GetCurrentPoint(Root).Properties;
            if (_mode != Mode.Normal) return;
            if (props.IsXButton1Pressed) { e.Handled = true; await HistoryAsync(back: true); }
            else if (props.IsXButton2Pressed) { e.Handled = true; await HistoryAsync(back: false); }
        }), true);
        // safety net: whatever swaps or removes the focused element must never leave the window without a focused element,
        // because then no key press reaches the shortcuts at all
        var focusWatch = DispatcherQueue.CreateTimer();
        focusWatch.Interval = TimeSpan.FromMilliseconds(120);
        focusWatch.IsRepeating = true;
        focusWatch.Tick += (_, _) =>
        {
            if (_mode is Mode.Normal or Mode.Viewer && Content?.XamlRoot is { } xr && FocusManager.GetFocusedElement(xr) is null)
                CurrentList.Focus(FocusState.Programmatic);
        };
        focusWatch.Start();
        Activated += (_, a) => { if (a.WindowActivationState != WindowActivationState.Deactivated && _mode is Mode.Normal or Mode.Viewer) CurrentList.Focus(FocusState.Programmatic); };
        Root.ActualThemeChanged += (_, _) => { _cursorBrush = null; RepaintRows(); BuildFunctionBar(); UpdateChrome(); };
        AppWindow.Closing += OnClosing;
        TaskCenter.Changed += UpdateStatus;

        Root.Loaded += async (_, _) =>
        {
            if (await RunBenchModesAsync()) return;

            var args = Environment.GetCommandLineArgs();
            string start = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (args.Length > 1 && Directory.Exists(args[1])) start = args[1];
            else if (Prefs.D.RestoreLastFolder && Prefs.D.LastFolder is { } last && Directory.Exists(last)) start = last;
            await NavigateAsync(start);
            CurrentList.Focus(FocusState.Programmatic);
            if (_keymapErrors.Count > 0) Notify(ToastKind.Warning, "keymap.toml", string.Join("; ", _keymapErrors));
            // the Search Everywhere index loads its cache and refreshes in the background once the window is idle
            var idx = DispatcherQueue.CreateTimer();
            idx.Interval = TimeSpan.FromSeconds(2);
            idx.IsRepeating = false;
            idx.Tick += (_, _) => StartIndex();
            idx.Start();

            if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_STARTUP") is { Length: > 0 })
            {
                // process start -> first folder listing on screen
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-startup.txt"),
                    ((DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds).ToString("0"));
                Close();
                return;
            }
            if (Environment.GetEnvironmentVariable("FILEMASTER_SCRIPT") is { Length: > 0 } script) await RunScriptAsync(script);
        };
    }

    private new FileEntry? Current => _index >= 0 && _index < _view.Count ? _view[_index] : null;

    private static bool IsDown(VirtualKey k) => KeyToken.IsDown(k);

    private string? _flash;

    /// <summary>Transient message in the status line until the cursor moves (the macOS "flash").</summary>
    private void Say(string text)
    {
        _flash = text.Length == 0 ? null : text;
        UpdateStatus();
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        Prefs.WriteNow();
        if (TaskCenter.Running == 0 || _quitConfirmed) return;
        args.Cancel = true;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Quit FileMaster?",
            Content = $"{TaskCenter.Running} file operation(s) are still running and will be stopped.",
            PrimaryButtonText = "Quit",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            _quitConfirmed = true;
            foreach (var t in TaskCenter.Items) t.Cancel.Cancel();
            Close();
        }
    }

    private bool _quitConfirmed;

    // ---------------------------------------------------------------- listing cache
    // Folders seen recently stay in memory, sorted for the current options, so going back to the parent, a sibling or a
    // previous folder shows it at once; the folder watcher keeps the shown ones current.

    private sealed record Listing(List<FileEntry> Items, string Key);
    private readonly Dictionary<string, Listing> _listings = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _listingOrder = new();

    private string OptionsKey => $"{_showHidden}|{_sortBy}|{_sortReverse}|{_dirsFirst}";

    private List<FileEntry>? CachedListing(string path)
    {
        if (!_listings.TryGetValue(path, out var l)) return null;
        if (l.Key != OptionsKey)
        {
            if (!l.Key.StartsWith(_showHidden + "|")) { DropListing(path); return null; }
            DirectoryService.Sort(l.Items, _sortBy, _sortReverse, _dirsFirst);
            _listings[path] = l = l with { Key = OptionsKey };
        }
        return l.Items;
    }

    private void StoreListing(string path, List<FileEntry> items)
    {
        _listings[path] = new Listing(items, OptionsKey);
        _listingOrder.Remove(path);
        _listingOrder.AddFirst(path);
        while (_listingOrder.Count > 48)
        {
            _listings.Remove(_listingOrder.Last!.Value);
            _listingOrder.RemoveLast();
        }
    }

    private void DropListing(string path)
    {
        _listings.Remove(path);
        _listingOrder.Remove(path);
    }

    private async Task<List<FileEntry>> ListAsync(string? path, CancellationToken ct)
    {
        if (path is null) return DirectoryService.Drives();
        if (CachedListing(path) is { } cached) return cached;
        var items = await DirectoryService.ListAsync(path, _showHidden, ct);
        if (_sortBy != SortBy.Natural || _sortReverse || !_dirsFirst)
            await Task.Run(() => DirectoryService.Sort(items, _sortBy, _sortReverse, _dirsFirst), ct);
        StoreListing(path, items);
        return items;
    }

    // ---------------------------------------------------------------- navigation

    private async Task NavigateAsync(string? path, string? selectPath = null, bool record = true)
    {
        _navCount++;
        _navCts?.Cancel();
        var cts = _navCts = new CancellationTokenSource();
        if (path is not null) path = NormalizeDir(path);

        List<FileEntry> items;
        try { items = await ListAsync(path, cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            Notify(ToastKind.Error, "Cannot open folder", ex.Message);
            return;
        }
        if (cts.IsCancellationRequested) return;

        bool changedDir = !string.Equals(path, _cwd, StringComparison.OrdinalIgnoreCase);
        if (_cwd is not null && Current is { } cur) _lastSelected[_cwd] = cur.FullPath;
        if (record && changedDir && _started)
        {
            _back.Push(_cwd);
            _forward.Clear();
        }
        if (changedDir)
        {
            ExitVisual();
            if (path is not null)
            {
                Prefs.D.LastFolder = path;
                Prefs.RecordVisit(path);
            }
        }

        _started = true;
        _flash = null;
        _cwd = path;
        _tabs[_tab].Cwd = path;
        _all = items;
        if (changedDir)
        {
            _index = 0;
            if (selectPath is null && path is not null && _lastSelected.TryGetValue(path, out var remembered))
                selectPath = remembered;
        }

        ApplyFilter(selectPath);
        UpdateChrome();
        _ = LoadParentAsync();
        _watcher.Watch(new[] { _cwd, _parentPath });
        RefreshGit();

        _iconCts?.Cancel();
        _iconCts = new CancellationTokenSource();
        _ = IconService.ApplyAsync(_all, _iconCts.Token);

        // replacing the rows drops the keyboard focus: take it back once the new rows exist, or the next key press goes nowhere
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (_mode == Mode.Normal) CurrentList.Focus(FocusState.Programmatic); });
    }

    private static string NormalizeDir(string path)
    {
        var p = path.Replace('/', '\\');
        if (p.Length == 2 && p[1] == ':') return p + "\\";
        return p.Length > 3 ? p.TrimEnd('\\') : p;
    }

    private void ApplyFilter(string? selectPath = null)
    {
        var keep = selectPath ?? Current?.FullPath;
        var filter = _filter;

        IEnumerable<FileEntry> source = filter.Length == 0
            ? _all
            : _all.Where(e => e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
        var items = source.ToList();
        foreach (var e in items) e.IsMarked = _marks.Contains(e.FullPath);

        _suppressSelection = true;
        _view.ReplaceAll(items);
        if (CurrentList.ItemsSource != _view) CurrentList.ItemsSource = _view;
        _suppressSelection = false;

        ListMessage.Text = _view.Count > 0 ? "" : filter.Length > 0 ? "No matches" : "Empty";
        UpdateFilterHeader();

        int i = keep is null ? -1 : IndexOfPath(_view, keep);
        if (i < 0) i = _index;
        SetIndex(i);
    }

    private static int IndexOfPath(IList<FileEntry> list, string path)
    {
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i].FullPath, path, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    // ---------------------------------------------------------------- in-place list edits
    // Delete / rename / create / paste (and live updates from the folder watcher) edit the loaded listing directly instead of
    // re-reading the folder and rebuilding the columns: no list rebuild, no icon reload, scroll position kept.

    private void RemoveEntries(IEnumerable<string> paths)
    {
        var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (set.Count == 0) return;

        int oldIndex = _index;
        _all.RemoveAll(e => set.Contains(e.FullPath));
        foreach (var p in set) _marks.Remove(p);

        if (set.Count > 100)
        {
            ApplyFilter(); // a bulk removal is cheaper as one rebuild than hundreds of single removals
            return;
        }

        _suppressSelection = true;
        for (int i = _view.Count - 1; i >= 0; i--)
            if (set.Contains(_view[i].FullPath)) _view.RemoveAt(i);
        _suppressSelection = false;

        ListMessage.Text = _view.Count > 0 ? "" : _filter.Length > 0 ? "No matches" : "Empty";
        UpdateFilterHeader();
        SetIndex(Math.Min(oldIndex, _view.Count - 1));
    }

    private void AddEntries(IEnumerable<string> paths, string? select)
    {
        var added = new List<FileEntry>();
        foreach (var p in paths)
        {
            // only entries that live directly in the folder being shown
            if (_cwd is null || !string.Equals(Path.GetDirectoryName(p.TrimEnd('\\')), _cwd.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
            if (_all.Any(e => string.Equals(e.FullPath, p, StringComparison.OrdinalIgnoreCase))) continue;

            FileSystemInfo fi = Directory.Exists(p) ? new DirectoryInfo(p) : new FileInfo(p);
            if (!fi.Exists) continue;
            if (!_showHidden && (fi.Attributes & (System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System)) != 0) continue;
            added.Add(FileEntry.From(fi));
        }
        InsertEntries(added, select);
    }

    private void InsertEntries(List<FileEntry> added, string? select)
    {
        if (added.Count == 0)
        {
            if (select is not null && IndexOfPath(_view, select) is >= 0 and var si) SetIndex(si);
            return;
        }

        _all.AddRange(added);
        DirectoryService.Sort(_all, _sortBy, _sortReverse, _dirsFirst);

        if (_filter.Length > 0 || added.Count > 100)
        {
            ApplyFilter(select);
        }
        else
        {
            // _view mirrors _all when no filter is active; insert in ascending final position so indexes stay right
            var keep = Current;
            _suppressSelection = true;
            foreach (var e in added.OrderBy(x => _all.IndexOf(x)))
                _view.Insert(_all.IndexOf(e), e);
            _suppressSelection = false;

            int i = select is not null ? IndexOfPath(_view, select) : keep is null ? -1 : _view.IndexOf(keep);
            SetIndex(i < 0 ? _index : i);
        }

        ListMessage.Text = _view.Count > 0 ? "" : "Empty";
        UpdateFilterHeader();
        _ = IconService.ApplyAsync(added, CancellationToken.None);
    }

    /// <summary>Folder watcher: re-list the changed folders off the UI thread and merge the difference into what is shown.</summary>
    private async void OnFoldersChanged(HashSet<string> dirs)
    {
        foreach (var d in dirs)
        {
            bool isCwd = _cwd is not null && string.Equals(d, _cwd.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            bool isParent = _parentPath is not null && string.Equals(d, _parentPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            DropListing(NormalizeDir(d));
            if (isCwd) await RefreshCurrentAsync();
            if (isParent) _ = LoadParentAsync();
        }
        if (_git is not null || dirs.Any(d => d.EndsWith("\\.git", StringComparison.OrdinalIgnoreCase))) RefreshGit();
    }

    private async Task RefreshCurrentAsync()
    {
        var dir = _cwd;
        if (dir is null) return;
        _refreshCount++;
        List<FileEntry> fresh;
        try { fresh = await DirectoryService.ListAsync(dir, _showHidden, CancellationToken.None); }
        catch { return; }
        if (!string.Equals(dir, _cwd, StringComparison.OrdinalIgnoreCase)) return;

        var now = fresh.ToDictionary(e => e.FullPath, StringComparer.OrdinalIgnoreCase);
        var had = _all.ToDictionary(e => e.FullPath, StringComparer.OrdinalIgnoreCase);
        var gone = had.Keys.Where(k => !now.ContainsKey(k)).ToList();
        // changed size / date: swap the entry (keeps its icon)
        var changed = now.Values.Where(e => had.TryGetValue(e.FullPath, out var old) && (old.Size != e.Size || old.Modified != e.Modified || old.Attributes != e.Attributes)).ToList();
        var added = now.Values.Where(e => !had.ContainsKey(e.FullPath)).ToList();
        if (gone.Count == 0 && changed.Count == 0 && added.Count == 0) return;

        var cur = Current?.FullPath;
        foreach (var e in changed)
        {
            var old = had[e.FullPath];
            e.Icon = old.Icon;
            e.IsMarked = old.IsMarked;
            int ai = _all.IndexOf(old);
            if (ai >= 0) _all[ai] = e;
            int vi = _view.IndexOf(old);
            if (vi >= 0)
            {
                _suppressSelection = true;
                _view[vi] = e;
                _suppressSelection = false;
            }
        }
        RemoveEntries(gone);
        InsertEntries(added, null);
        if (cur is not null && IndexOfPath(_view, cur) is >= 0 and var ci) SetIndex(ci);
        StoreListing(dir, _all);
    }

    private void SetIndex(int i)
    {
        int old = _index;
        if (_view.Count == 0)
        {
            _index = -1;
        }
        else
        {
            // the cursor is painted by Paint (macOS style), not ListView selection: setting SelectedIndex on a 5,000-item list
            // cost 15-45 ms per jump
            _index = Math.Clamp(i, 0, _view.Count - 1);
            CurrentList.ScrollIntoView(_view[_index]);
        }

        if (old != _index)
        {
            _flash = null;
            RepaintRow(CurrentList, old);
            RepaintRow(CurrentList, _index);
            if (_visual is not null) UpdateVisualSelection();
        }
        UpdateStatus();
        // filtering, re-sorting and live updates keep the cursor on the same item: its preview is already shown
        if (!ReferenceEquals(Current, _previewed)) { _previewed = Current; SchedulePreview(); }
    }

    private FileEntry? _previewed;

    private async Task LoadParentAsync()
    {
        var snapshot = _cwd;
        if (snapshot is null)
        {
            _parentPath = null;
            ParentList.ItemsSource = null;
            return;
        }

        var parent = Directory.GetParent(snapshot)?.FullName;
        List<FileEntry> items;
        try { items = await ListAsync(parent, CancellationToken.None); }
        catch { items = new List<FileEntry>(); }

        if (!string.Equals(snapshot, _cwd, StringComparison.OrdinalIgnoreCase)) return;

        _parentPath = parent;
        _parentItems = items;
        ParentList.ItemsSource = items;
        _watcher.Watch(new[] { _cwd, _parentPath });
        _parentIconCts?.Cancel();
        _parentIconCts = new CancellationTokenSource();
        _ = IconService.ApplyAsync(items, _parentIconCts.Token);
        int i = items.FindIndex(e => string.Equals(e.FullPath.TrimEnd('\\'), snapshot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (i >= 0)
        {
            ParentList.SelectedIndex = i;
            ParentList.ScrollIntoView(items[i]);
        }
    }

    // ---------------------------------------------------------------- git (markers in the lists)

    private void RefreshGit()
    {
        _gitCts?.Cancel();
        if (!Prefs.D.ShowGitStatus || _cwd is null)
        {
            if (_git is not null) { _git = null; ApplyGitMarks(); }
            return;
        }
        var cts = _gitCts = new CancellationTokenSource();
        var dir = _cwd;
        _ = Task.Run(async () =>
        {
            await Task.Delay(30, cts.Token);
            var root = GitStatus.RepoRoot(dir);
            return root is null ? null : GitStatus.Take(root);
        }, cts.Token).ContinueWith(t =>
        {
            if (cts.IsCancellationRequested || t.IsCanceled || t.IsFaulted) return;
            var snap = t.Result;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (cts.IsCancellationRequested || !string.Equals(dir, _cwd, StringComparison.OrdinalIgnoreCase)) return;
                if (snap is null && _git is null) return;
                _git = snap;
                ApplyGitMarks();
            });
        }, TaskScheduler.Default);
    }

    private void ApplyGitMarks()
    {
        void Mark(IEnumerable<FileEntry> items, string? dir)
        {
            var (byName, all) = _git is not null && dir is not null ? _git.MarksIn(dir) : (new Dictionary<string, GitMark>(), null);
            foreach (var e in items) e.Git = all ?? (byName.TryGetValue(e.Name, out var m) ? m : null);
        }
        Mark(_all, _cwd);
        Mark(_parentItems, _parentPath);
        RepaintRows();
    }

    // ---------------------------------------------------------------- history, tabs

    private async Task HistoryAsync(bool back)
    {
        var from = back ? _back : _forward;
        var to = back ? _forward : _back;
        while (from.Count > 0)
        {
            var target = from.Pop();
            if (target is not null && !Directory.Exists(target)) continue;
            to.Push(_cwd);
            await NavigateAsync(target, null, record: false);
            return;
        }
    }

    private void SaveTab()
    {
        _tabs[_tab].Cwd = _cwd;
        _tabs[_tab].Selected = Current?.FullPath;
    }

    private void NewTab()
    {
        SaveTab();
        _tabs.Insert(_tab + 1, new TabState { Cwd = _cwd, Selected = Current?.FullPath });
        _tab++;
        UpdateChrome();
    }

    private async Task SwitchTabAsync(int i)
    {
        if (i < 0 || i >= _tabs.Count || i == _tab) return;
        SaveTab();
        _tab = i;
        var t = _tabs[i];
        UpdateChrome();
        await NavigateAsync(t.Cwd, t.Selected, record: false);
    }

    private void SwapTab(int delta)
    {
        int j = _tab + delta;
        if (j < 0 || j >= _tabs.Count) return;
        (_tabs[_tab], _tabs[j]) = (_tabs[j], _tabs[_tab]);
        _tab = j;
        UpdateChrome();
    }

    private async Task CloseTabAsync(int? index = null)
    {
        int i = index ?? _tab;
        if (_tabs.Count == 1) { Close(); return; }
        _tabs.RemoveAt(i);
        if (i < _tab || _tab >= _tabs.Count) _tab = Math.Max(0, _tab - (i <= _tab ? 1 : 0));
        _tab = Math.Min(_tab, _tabs.Count - 1);
        var t = _tabs[_tab];
        UpdateChrome();
        if (!string.Equals(t.Cwd, _cwd, StringComparison.OrdinalIgnoreCase) || i == _tab)
            await NavigateAsync(t.Cwd, t.Selected, record: false);
    }

    // ---------------------------------------------------------------- basic moves

    private async Task GoUpAsync()
    {
        if (_cwd is null) return;
        var parent = Directory.GetParent(_cwd)?.FullName;
        await NavigateAsync(parent, _cwd);
    }

    /// <summary>l / Right: enter a folder. On a file it does nothing (Enter opens it, Space previews it).</summary>
    private async Task EnterAsync()
    {
        if (Current is { IsDirectory: true } e) await NavigateAsync(e.FullPath);
    }

    /// <summary>F11 (and f in the non-video viewers before the macOS keymap): maximize the window, the next press restores it.</summary>
    private void ToggleMaximize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter p) return;
        if (p.State == OverlappedPresenterState.Maximized) p.Restore();
        else p.Maximize();
    }

    /// <summary>Enter / o / double-click, like Explorer: folders open, files open in their default program.</summary>
    private async Task OpenSelectedAsync()
    {
        if (Current is not { } e) return;
        if (e.IsDirectory) await NavigateAsync(e.FullPath);
        else OpenExternal();
    }

    private Task ReloadAsync()
    {
        if (_cwd is not null) DropListing(_cwd);
        if (_parentPath is not null) DropListing(_parentPath);
        ClearPreviewCache();
        return NavigateAsync(_cwd, Current?.FullPath, record: false);
    }

    /// <summary>Re-sort / re-list everything shown after a view option changed (sort, hidden, folders first).</summary>
    private async Task ReapplyOptionsAsync()
    {
        if (!_listings.Values.All(l => l.Key.StartsWith(_showHidden + "|")))
        {
            foreach (var k in _listings.Where(kv => !kv.Value.Key.StartsWith(_showHidden + "|")).Select(kv => kv.Key).ToList()) DropListing(k);
            ClearPreviewCache(); // cached folder previews depend on the hidden-files setting
        }
        await NavigateAsync(_cwd, Current?.FullPath, record: false);
    }

    private void OpenExternal()
    {
        if (Current is not { } e) return;
        try { Process.Start(new ProcessStartInfo(e.FullPath) { UseShellExecute = true }); }
        catch (Exception ex) { Notify(ToastKind.Error, "Cannot open file", ex.Message); }
    }

    private int PageSize() => Math.Max(3, (int)(CurrentList.ActualHeight / 26) - 1);

    // ---------------------------------------------------------------- mouse

    private void OnCurrentItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FileEntry entry && _view.IndexOf(entry) is >= 0 and var i) SetIndex(i);
    }

    private async void OnCurrentDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => await OpenSelectedAsync();

    private async void OnParentItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FileEntry entry) return;
        if (entry.IsDirectory) await NavigateAsync(entry.FullPath);
        else await NavigateAsync(_parentPath, entry.FullPath);
    }

    // ---------------------------------------------------------------- columns

    private void ApplyColumnRatio()
    {
        var r = Prefs.D.ColumnRatio;
        var cols = Panes.ColumnDefinitions;
        cols[0].Width = new GridLength(r[0], GridUnitType.Star);
        cols[2].Width = new GridLength(r[1], GridUnitType.Star);
        cols[4].Width = new GridLength(r[2], GridUnitType.Star);
    }

    /// <summary>Remember the dragged / nudged column widths (as a ratio, like the macOS fm.columnRatio).</summary>
    private void SaveColumnRatio()
    {
        var cols = Panes.ColumnDefinitions;
        double a = cols[0].ActualWidth, b = cols[2].ActualWidth, c = cols[4].ActualWidth;
        if (a <= 0 || b <= 0 || c <= 0) return;
        Prefs.D.ColumnRatio = [a, b, c];
        Prefs.Save(notify: false);
    }

    private void ResetColumnRatio()
    {
        Prefs.D.ColumnRatio = [1, 4, 3];
        ApplyColumnRatio();
        Prefs.Save(notify: false);
    }
}

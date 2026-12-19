using FileMaster.Models;
using FileMaster.Services;
using FileMaster.Services.Search;

namespace FileMaster;

/// <summary>Find (/ ? n N), filter (f), go to (g Space), name / content / global search, z jump and bookmarks (macOS +Find).</summary>
public sealed partial class MainWindow
{
    private string? _findQuery;
    private bool _findBackward;

    // ---------------------------------------------------------------- find in the folder

    private void BeginFind(bool backward)
    {
        int origin = _index;
        var before = _findQuery;
        BeginPrompt(backward ? "Find ↑:" : "Find:", "", text =>
        {
            _findQuery = text.Length == 0 ? null : text;
            _findBackward = backward;
            UpdateStatus();
            RepaintRows();
            return Task.CompletedTask;
        }, changed: text =>
        {
            // live: jump to the first match from where the find started
            _findQuery = text.Length == 0 ? null : text;
            if (_findQuery is not null && FindFrom(origin, backward, _findQuery, includeStart: true) is int i) SetIndex(i);
            RepaintRows();
        }, cancel: () =>
        {
            _findQuery = before;
            SetIndex(origin);
            RepaintRows();
        });
    }

    private int? FindFrom(int start, bool backward, string q, bool includeStart)
    {
        int n = _view.Count;
        if (n == 0) return null;
        for (int k = includeStart ? 0 : 1; k <= n; k++)
        {
            int i = (((backward ? start - k : start + k) % n) + n) % n;
            if (_view[i].Name.Contains(q, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return null;
    }

    /// <summary>n / Ctrl+N: next match in the find direction, N: the other way.</summary>
    private void FindNext(bool reverse)
    {
        if (_findQuery is not { } q) { Say("No find query: / starts one"); return; }
        bool back = _findBackward ^ reverse;
        if (FindFrom(_index, back, q, includeStart: false) is int i) SetIndex(i);
        else Say($"No match for {q}");
    }

    // ---------------------------------------------------------------- filter

    private void BeginFilter()
    {
        if (_cwd is null) return;
        var before = _filter;
        BeginPrompt("Filter:", before, _ => Task.CompletedTask, changed: SetFilter, cancel: () => SetFilter(before));
    }

    private void SetFilter(string q)
    {
        if (_cwd is null) return;
        if (q.Length == 0) _filters.Remove(_cwd); else _filters[_cwd] = q;
        ApplyFilter(); // the reset repaints the rows (with the new highlight) as they are realized
    }

    // ---------------------------------------------------------------- go to

    private void BeginGoTo()
    {
        var start = _cwd is null ? "" : Abbreviate(_cwd) + "\\";
        BeginPrompt("Go to:", start, async text =>
        {
            if (text.Length == 0) return;
            var p = ExpandPath(text);
            if (Directory.Exists(p)) await NavigateAsync(p);
            else if (File.Exists(p)) await NavigateAsync(Path.GetDirectoryName(p), p);
            else Notify(ToastKind.Warning, "Path not found", p);
        }, pathCompletion: true);
    }

    // ---------------------------------------------------------------- reveal (search results)

    private async Task RevealAsync(string path)
    {
        if (Directory.Exists(path) && !File.Exists(path))
        {
            var parent = Path.GetDirectoryName(path.TrimEnd('\\'));
            await NavigateAsync(parent ?? path, path);
        }
        else await NavigateAsync(Path.GetDirectoryName(path), path);
    }

    // ---------------------------------------------------------------- search names below the folder (s, Z)

    private CancellationTokenSource? _searchCts;

    /// <summary>s: every name below the current folder, walked in parallel once while the picker is open and matched in
    /// memory as you type. Z (fuzzy jump) is the same list, and Enter goes into a folder instead of revealing it.</summary>
    private void SearchNames(bool fuzzy)
    {
        if (_cwd is null) { Say("Open a folder first"); return; }
        var root = _cwd;
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        var hits = new List<WalkHit>();
        bool done = false;
        string query = "";
        var refresh = DispatcherQueue.CreateTimer();
        refresh.Interval = TimeSpan.FromMilliseconds(120);

        void Show()
        {
            if (_picker is null || cts.IsCancellationRequested) return;
            var q = Matcher.Prepare(query);
            var scored = new List<(WalkHit Hit, int Score, string Name)>();
            foreach (var h in hits)
            {
                var name = Path.GetFileName(h.Path);
                if (q.Length == 0) { if (scored.Count < 300) scored.Add((h, 0, name)); continue; }
                if (Matcher.TryScore(name, q, out var s)) scored.Add((h, s, name));
            }
            // walker paths are relative to the root
            var top = scored.OrderByDescending(s => s.Score).ThenBy(s => s.Hit.Path.Length).Take(300).Select(s =>
            {
                var full = Path.Combine(root, s.Hit.Path);
                return new PickerItem
                {
                    Title = s.Name,
                    Detail = Path.GetDirectoryName(s.Hit.Path) ?? "",
                    DetailInline = true,
                    Payload = full,
                    IsPath = true,
                    IconPath = full,
                    Glyph = s.Hit.IsDirectory ? "\uE8B7" : "\uE7C3",
                    Highlights = q.Length == 0 ? new() : Matcher.Runs(Matcher.Positions(s.Name, q)),
                };
            }).ToList();
            SetPickerItems(top, $"{scored.Count:N0} of {hits.Count:N0}{(done ? "" : " …")}");
        }

        refresh.Tick += (_, _) => { Show(); if (done) refresh.Stop(); };
        OpenPicker(new PickerSpec
        {
            Title = fuzzy ? $"Jump below {Abbreviate(root)}" : $"Search in {Abbreviate(root)}",
            Query = q => { query = q; Show(); },
            Accept = async it =>
            {
                if (fuzzy && Directory.Exists(it.Payload)) await NavigateAsync(it.Payload);
                else await RevealAsync(it.Payload);
            },
            Closed = () => { cts.Cancel(); refresh.Stop(); },
        });
        refresh.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var batch in Walker.WalkAsync(root, _showHidden, cts.Token))
                    DispatcherQueue.TryEnqueue(() => { if (!cts.IsCancellationRequested) hits.AddRange(batch); });
            }
            catch (OperationCanceledException) { }
            catch { }
            DispatcherQueue.TryEnqueue(() => { done = true; });
        });
    }

    // ---------------------------------------------------------------- content search (S)

    private void SearchContents()
    {
        if (_cwd is null) { Say("Open a folder first"); return; }
        var root = _cwd;
        CancellationTokenSource? cts = null;
        var debounce = DispatcherQueue.CreateTimer();
        debounce.Interval = TimeSpan.FromMilliseconds(200);
        debounce.IsRepeating = false;
        string query = "";
        
        debounce.Tick += async (_, _) =>
        {
            cts?.Cancel();
            var my = cts = new CancellationTokenSource();
            var q = query;
            if (q.Length == 0) { SetPickerItems(new(), ""); return; }
            var items = new List<PickerItem>();
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            PickerCount.Text = "searching …";
            try
            {
                await foreach (var batch in ContentSearch.SearchAsync(q, root, _showHidden, my.Token, engine: ContentEngine.BuiltIn))
                {
                    if (my.IsCancellationRequested || _picker is null) return;
                    foreach (var h in batch)
                    {
                        files.Add(h.Path);
                        var text = h.Text.Trim();
                        var item = new PickerItem
                        {
                            Title = text.Length == 0 ? " " : text,
                            Detail = $"{h.Path}:{h.Line}",
                            Payload = Path.Combine(root, h.Path),   // hits are relative to the root
                            IsPath = true,
                            IconPath = Path.Combine(root, h.Path),
                            Glyph = "\uE7C3",
                        };
                        int at = 0;
                        while ((at = item.Title.IndexOf(q, at, StringComparison.OrdinalIgnoreCase)) >= 0) { item.Highlights.Add((at, q.Length)); at += q.Length; }
                        items.Add(item);
                    }
                    SetPickerItems(new List<PickerItem>(items), $"{items.Count:N0} lines in {files.Count:N0} files …");
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Notify(ToastKind.Error, "Search failed", ex.Message); }
            if (!my.IsCancellationRequested && _picker is not null)
                SetPickerItems(items, $"{items.Count:N0} lines in {files.Count:N0} files");
        };

        OpenPicker(new PickerSpec
        {
            Title = $"Search contents of {Abbreviate(root)}",
            Query = q => { query = q; debounce.Stop(); debounce.Start(); },
            Accept = async it => await RevealAsync(it.Payload),
            Closed = () => { cts?.Cancel(); debounce.Stop(); },
        });
    }

    // ---------------------------------------------------------------- search everywhere (Ctrl+S)

    private static bool _indexStarted;

    private void StartIndex()
    {
        if (_indexStarted) return;
        _indexStarted = true;
        // the profile is indexed by default; folders outside it that the user works in (C:\\Projeler …) come from the
        // visit history: the top-level folder of every frecent folder that is not under the profile
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        FileIndex.SharedExtraRoots = Prefs.FrecentFolders()
            .Where(p => !p.StartsWith(home, StringComparison.OrdinalIgnoreCase) && p.Length > 3)
            .Select(p => Path.Combine(Path.GetPathRoot(p)!, p[3..].Split('\\')[0]))
            .Where(p => !p.Contains("Windows", StringComparison.OrdinalIgnoreCase) && !p.Contains("Program Files", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).Take(8).ToList();
        FileIndex.Shared.Start();
    }

    private void SearchEverywhere()
    {
        StartIndex();
        var index = FileIndex.Shared;
        index.RefreshIfStale();
        FileIndex.Session? session = index.Current is { } snap ? new FileIndex.Session(snap) : null;
        string query = "";
        int searchTicket = 0;
        var gate = new SemaphoreSlim(1, 1);

        void Show()
        {
            if (_picker is null) return;
            if (index.Current is null)
            {
                SetPickerItems(new(), "building the index …");
                return;
            }
            if (session is null || session.Snapshot != index.Current) session = new FileIndex.Session(index.Current);
            if (query.Trim().Length == 0)
            {
                SetPickerItems(new(), $"{session.Snapshot.LiveCount:N0} items indexed");
                return;
            }
            int ticket = ++searchTicket;
            var sess = session;
            var qText = query;
            // the query runs off the UI thread (tens of ms on a multi-million-entry index); one at a time per session, and a
            // result that is no longer for the current text is dropped
            _ = Task.Run(async () =>
            {
                await gate.WaitAsync();
                try
                {
                    if (ticket != searchTicket) return;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var (results, total) = FileIndex.Search(sess, qText, 300);
                    var s = sess.Snapshot;
                    var q = Matcher.Prepare(qText.Split('/', '\\')[^1]);
                    var rows = results.Select(r => (Name: s.Name(r.Index), Path: s.Path(r.Index), Dir: s.IsDirectory(r.Index))).ToList();
                    double ms = sw.Elapsed.TotalMilliseconds;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ticket != searchTicket || _picker is null) return;
                        var items = rows.Select(r => new PickerItem
                        {
                            Title = r.Name,
                            Detail = Abbreviate(Path.GetDirectoryName(r.Path) ?? ""),
                            DetailInline = true,
                            Payload = r.Path,
                            IsPath = true,
                            IconPath = r.Path,
                            Glyph = r.Dir ? "\uE8B7" : "\uE7C3",
                            Highlights = Matcher.Runs(Matcher.Positions(r.Name, q)),
                        }).ToList();
                        SetPickerItems(items, $"{total:N0} matches · {ms:0} ms");
                    });
                }
                finally { gate.Release(); }
            });
        }

        void OnUpdated() => DispatcherQueue.TryEnqueue(Show);
        index.Updated += OnUpdated;
        OpenPicker(new PickerSpec
        {
            Title = "Search everywhere",
            Query = qq => { query = qq; Show(); },
            Accept = async it => await RevealAsync(it.Payload),
            Closed = () => index.Updated -= OnUpdated,
        });
    }

    // ---------------------------------------------------------------- z: recent folders (frecency)

    private void JumpRecent()
    {
        var items = Prefs.FrecentFolders().Where(Directory.Exists).Select(p => new PickerItem
        {
            Title = Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p,
            Detail = Abbreviate(Path.GetDirectoryName(p.TrimEnd('\\')) ?? ""),
            DetailInline = true,
            MatchText = p,
            Payload = p,
            IsPath = true,
            IconPath = p,
            Glyph = "\uE8B7",
        }).ToList();
        OpenPicker(new PickerSpec { Title = "Jump to a recent folder", Items = items, Accept = async it => await NavigateAsync(it.Payload) });
    }

    // ---------------------------------------------------------------- bookmarks (b<c>, '<c>, '')

    private void SetBookmark(char c)
    {
        if (_cwd is null) return;
        Prefs.D.Bookmarks[c.ToString()] = _cwd;
        Prefs.Save();
        Say($"Bookmark {c} → {Abbreviate(_cwd)}");
    }

    private async Task JumpBookmarkAsync(char c)
    {
        if (!Prefs.D.Bookmarks.TryGetValue(c.ToString(), out var path)) { Say($"No bookmark {c}"); return; }
        if (!Directory.Exists(path)) { Say($"Bookmark {c}: {path} no longer exists"); return; }
        await NavigateAsync(path);
    }

    private void ListBookmarks()
    {
        var items = Prefs.D.Bookmarks.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new PickerItem
        {
            Title = $"{kv.Key}   {(Path.GetFileName(kv.Value.TrimEnd('\\')) is { Length: > 0 } n ? n : kv.Value)}",
            Detail = Abbreviate(kv.Value),
            MatchText = kv.Key + " " + kv.Value,
            Payload = kv.Value,
            IconPath = kv.Value,
            Glyph = "\uE8B7",
        }).ToList();
        if (items.Count == 0) { Say("No bookmarks yet: b then a letter sets one"); return; }
        OpenPicker(new PickerSpec { Title = "Bookmarks", Items = items, Accept = async it => { if (Directory.Exists(it.Payload)) await NavigateAsync(it.Payload); } });
    }
}

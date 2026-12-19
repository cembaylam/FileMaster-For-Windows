using FileMaster.Keys;
using FileMaster.Models;
using FileMaster.Services;
using Windows.ApplicationModel.DataTransfer;

namespace FileMaster;

/// <summary>Selection, yank / paste (background tasks), remove, create, rename, link, path copies (macOS +Ops).</summary>
public sealed partial class MainWindow
{
    private sealed record Yanked(List<string> Paths, bool Cut);
    private Yanked? _yanked;
    /// <summary>Clipboard sequence number when we last yanked: if it changed, files copied elsewhere (Explorer) win.</summary>
    private uint _yankClipboardSeq;
    private bool _permanentDelete;
    private List<string> _pendingDelete = new();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    // ---------------------------------------------------------------- selection

    private void SetMarked(FileEntry e, bool on)
    {
        if (e.Kind == FileKind.Drive) return;
        e.IsMarked = on;
        if (on) _marks.Add(e.FullPath); else _marks.Remove(e.FullPath);
    }

    private void ToggleMark()
    {
        if (Current is not { } e) return;
        SetMarked(e, !e.IsMarked);
        RepaintRow(CurrentList, _index);
        SetIndex(_index + 1);
    }

    private void SelectAll()
    {
        foreach (var e in _view) SetMarked(e, true);
        RepaintRows();
        UpdateStatus();
    }

    private void InvertSelection()
    {
        foreach (var e in _view) SetMarked(e, !e.IsMarked);
        RepaintRows();
        UpdateStatus();
    }

    private void ClearMarks()
    {
        foreach (var e in _all) e.IsMarked = false;
        _marks.Clear();
        RepaintRows();
    }

    // ---------------------------------------------------------------- visual mode (v / V)

    private sealed class VisualState { public int Anchor; public bool Unset; public HashSet<string> Before = new(StringComparer.OrdinalIgnoreCase); }
    private VisualState? _visual;

    private void ToggleVisual(bool unset)
    {
        if (_visual is not null) { ExitVisual(); return; }
        if (Current is null) return;
        _visual = new VisualState { Anchor = _index, Unset = unset, Before = new HashSet<string>(_marks, StringComparer.OrdinalIgnoreCase) };
        UpdateVisualSelection();
        UpdateChrome();
    }

    /// <summary>The marks are "what was selected before" plus (or minus, for V) the range between the anchor and the cursor.</summary>
    private void UpdateVisualSelection()
    {
        if (_visual is not { } v) return;
        int lo = Math.Min(v.Anchor, _index), hi = Math.Max(v.Anchor, _index);
        for (int i = 0; i < _view.Count; i++)
        {
            var e = _view[i];
            bool inRange = i >= lo && i <= hi;
            bool before = v.Before.Contains(e.FullPath);
            bool on = inRange ? !v.Unset : before;
            if (e.IsMarked != on) { SetMarked(e, on); RepaintRow(CurrentList, i); }
        }
        UpdateStatus();
    }

    private void ExitVisual()
    {
        if (_visual is null) return;
        _visual = null;
        UpdateChrome();
        UpdateStatus();
    }

    private List<string> TargetPaths() =>
        _marks.Count > 0
            ? _marks.ToList()
            : Current is { Kind: not FileKind.Drive } c ? new List<string> { c.FullPath } : new List<string>();

    // ---------------------------------------------------------------- yank / paste

    private void Yank(bool cut)
    {
        var paths = TargetPaths();
        if (paths.Count == 0) return;
        _yanked = new Yanked(paths, cut);
        ExitVisual();
        ClearMarks();
        _ = PublishClipboardAsync(paths, cut);
        UpdateStatus();
        Say($"{(cut ? "Cut" : "Yanked")} {paths.Count} item{(paths.Count == 1 ? "" : "s")}  ·  p pastes");
    }

    private void Unyank()
    {
        if (_yanked is null) return;
        _yanked = null;
        Say("Yank cleared");
    }

    /// <summary>Also puts the files on the Windows clipboard so Explorer and other apps can paste them.</summary>
    private async Task PublishClipboardAsync(List<string> paths, bool cut)
    {
        try
        {
            var items = new List<Windows.Storage.IStorageItem>();
            foreach (var p in paths)
            {
                if (Directory.Exists(p)) items.Add(await Windows.Storage.StorageFolder.GetFolderFromPathAsync(p));
                else if (File.Exists(p)) items.Add(await Windows.Storage.StorageFile.GetFileFromPathAsync(p));
            }
            var package = new DataPackage { RequestedOperation = cut ? DataPackageOperation.Move : DataPackageOperation.Copy };
            package.SetStorageItems(items);
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch
        {
            // the in-app register still works without the system clipboard
        }
        _yankClipboardSeq = GetClipboardSequenceNumber();
    }

    /// <summary>The yanked register, unless files were copied to the clipboard elsewhere since (then those).</summary>
    private async Task<Yanked?> PasteSourceAsync()
    {
        if (_yanked is not null && GetClipboardSequenceNumber() == _yankClipboardSeq) return _yanked;
        try
        {
            var view = Clipboard.GetContent();
            if (view.Contains(StandardDataFormats.StorageItems))
            {
                var items = await view.GetStorageItemsAsync();
                var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
                if (paths.Count > 0) return new Yanked(paths, view.RequestedOperation.HasFlag(DataPackageOperation.Move));
            }
        }
        catch { }
        return _yanked;
    }

    private Task PasteAsync() => PasteAsync(false);

    /// <summary>p pastes (clashes become "name (2)"), P overwrites. Runs as a background task (w lists them); the list updates
    /// in place when it finishes.</summary>
    private async Task PasteAsync(bool overwrite)
    {
        if (_cwd is null) { Say("Open a folder first: nothing can be pasted on This PC"); return; }
        var src = await PasteSourceAsync();
        if (src is null || src.Paths.Count == 0) { Say("Nothing to paste: yank with c (cut with x) first"); return; }

        var dest = _cwd;
        var task = TaskCenter.Start($"{(src.Cut ? "Move" : "Copy")} {(src.Paths.Count == 1 ? Path.GetFileName(src.Paths[0].TrimEnd('\\')) : $"{src.Paths.Count} items")} → {Abbreviate(dest)}", src.Paths.Count);
        if (src.Cut) _yanked = null;
        UpdateStatus();
        try
        {
            var created = await FileOps.PasteAsync(src.Paths, dest, src.Cut, overwrite,
                done => DispatcherQueue.TryEnqueue(() => TaskCenter.Progress(task, done)), task.Cancel.Token);
            TaskCenter.Finish(task, null);
            if (src.Cut)
            {
                try { if (GetClipboardSequenceNumber() == _yankClipboardSeq) Clipboard.Clear(); } catch { } // the moved files are gone from there
            }
            DropListing(dest);
            if (string.Equals(dest, _cwd, StringComparison.OrdinalIgnoreCase))
            {
                if (overwrite) RemoveEntries(created);
                AddEntries(created, created.LastOrDefault());
                StoreListing(dest, _all);
            }
            if (src.Cut) foreach (var d in src.Paths.Select(p => Path.GetDirectoryName(p.TrimEnd('\\'))).Distinct()) if (d is not null) DropListing(NormalizeDir(d));
            Notify(ToastKind.Success, src.Cut ? "Moved" : "Pasted", $"{created.Count} item{(created.Count == 1 ? "" : "s")}");
        }
        catch (OperationCanceledException)
        {
            TaskCenter.Finish(task, "Cancelled");
            Notify(ToastKind.Info, "Paste cancelled");
        }
        catch (Exception ex)
        {
            TaskCenter.Finish(task, ex.Message);
            Notify(ToastKind.Error, "Paste failed", ex.Message);
        }
    }

    private async Task LinkAsync()
    {
        if (_cwd is null) return;
        var src = _yanked?.Paths ?? new List<string>();
        if (src.Count == 0) { Say("Yank something first, then - links it here"); return; }
        var made = new List<string>();
        try
        {
            var dir = _cwd;
            made = await Task.Run(() => src.Select(p => FileOps.Link(p, dir)).ToList());
            AddEntries(made, made.LastOrDefault());
            Notify(ToastKind.Success, "Linked", $"{made.Count} item{(made.Count == 1 ? "" : "s")}");
        }
        catch (Exception ex) { Notify(ToastKind.Error, "Link failed", ex.Message); }
    }

    // ---------------------------------------------------------------- remove

    private void AskDelete(bool permanent)
    {
        var paths = TargetPaths();
        if (paths.Count == 0 || _cwd is null) return;
        _permanentDelete = permanent;
        _pendingDelete = paths;
        // Recycle Bin delete is recoverable, so it runs at once; only a permanent delete asks first.
        if (!permanent) { _ = DoDeleteAsync(); return; }
        _mode = Mode.Confirm;
        Say($"PERMANENTLY delete {paths.Count} item{(paths.Count == 1 ? "" : "s")}?   y / Enter = yes, any other key = no");
    }

    private void CancelConfirm()
    {
        _mode = Mode.Normal;
        Say("Cancelled");
    }

    private async Task DoDeleteAsync()
    {
        var paths = _pendingDelete.Count > 0 ? _pendingDelete : TargetPaths();
        _pendingDelete = new();
        bool permanent = _permanentDelete;
        _mode = Mode.Normal;
        ExitVisual();
        Say("");

        string? error = null;
        var deleted = new List<string>();
        await Task.Run(() =>
        {
            // drop handles our own previews may still hold (e.g. a PDF that was just previewed)
            GC.Collect();
            GC.WaitForPendingFinalizers();
            foreach (var p in paths)
            {
                try { FileOps.Delete(p, permanent); }
                catch (Exception ex) { error = ex.Message; }
                if (!File.Exists(p) && !Directory.Exists(p)) deleted.Add(p);
            }
        });

        RemoveEntries(deleted);
        if (_cwd is not null) StoreListing(_cwd, _all);

        // the operation consumed its targets: items that failed must not stay selected, or the next delete would silently
        // target them again while the cursor is somewhere else
        foreach (var p in paths) _marks.Remove(p);
        foreach (var e in _all) if (e.IsMarked && !_marks.Contains(e.FullPath)) e.IsMarked = false;
        RepaintRows();
        UpdateStatus();

        if (error is not null) Notify(ToastKind.Error, "Delete failed", error);
        else Notify(ToastKind.Success, permanent ? "Deleted permanently" : "Moved to Recycle Bin",
            paths.Count == 1 ? Path.GetFileName(paths[0].TrimEnd('\\')) : $"{paths.Count} items");
    }

    // ---------------------------------------------------------------- create, rename

    private FileEntry? _renameTarget;

    private void BeginCreate()
    {
        if (_cwd is null) { Say("Open a folder first"); return; }
        BeginPrompt("Create (end with \\ for a folder):", "", CommitCreateAsync);
    }

    private Task CommitCreateAsync(string text)
    {
        if (text.Length == 0 || _cwd is null) return Task.CompletedTask;
        try
        {
            bool folder = text.EndsWith('\\') || text.EndsWith('/');
            var dest = Path.Combine(_cwd, text.TrimEnd('\\', '/'));
            if (File.Exists(dest) || Directory.Exists(dest)) { Notify(ToastKind.Warning, "Already exists", Path.GetFileName(dest)); return Task.CompletedTask; }
            if (folder) Directory.CreateDirectory(dest);
            else { Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.Create(dest).Dispose(); }
            // "a\b.txt" creates inside a sub-folder: show and select the top-level item
            var top = Path.Combine(_cwd, text.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries)[0]);
            AddEntries(new[] { top }, top);
            if (_cwd is not null) StoreListing(_cwd, _all);
            Say($"Created {Path.GetFileName(dest)}");
        }
        catch (Exception ex) { Notify(ToastKind.Error, "Create failed", ex.Message); }
        return Task.CompletedTask;
    }

    private void BeginRename()
    {
        if (Current is not { Kind: not FileKind.Drive } e) return;
        _renameTarget = e;
        int stem = e.IsDirectory ? e.Name.Length : Path.GetFileNameWithoutExtension(e.Name).Length;
        BeginPrompt("Rename:", e.Name, CommitRenameAsync, 0, stem);
    }

    private Task CommitRenameAsync(string text)
    {
        var target = _renameTarget;
        if (target is null || text.Length == 0 || text == target.Name) return Task.CompletedTask;
        try
        {
            var dest = Path.Combine(Path.GetDirectoryName(target.FullPath.TrimEnd('\\'))!, text);
            bool caseOnly = string.Equals(dest, target.FullPath, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && (File.Exists(dest) || Directory.Exists(dest))) { Notify(ToastKind.Warning, "Already exists", text); return Task.CompletedTask; }
            if (target.IsDirectory) Directory.Move(target.FullPath, dest);
            else File.Move(target.FullPath, dest);
            RemoveEntries(new[] { target.FullPath });
            AddEntries(new[] { dest }, dest);
            if (_cwd is not null) StoreListing(_cwd, _all);
            Say($"Renamed to {text}");
        }
        catch (Exception ex) { Notify(ToastKind.Error, "Rename failed", ex.Message); }
        return Task.CompletedTask;
    }

    // ---------------------------------------------------------------- copy paths (C c / C d / C f / C n)

    private void CopyText(CopyTarget what)
    {
        var entries = _marks.Count > 0 ? _all.Where(e => e.IsMarked).ToList() : Current is { } c ? new List<FileEntry> { c } : new();
        if (entries.Count == 0) return;
        var lines = entries.Select(e => what switch
        {
            CopyTarget.Dir => Path.GetDirectoryName(e.FullPath.TrimEnd('\\')) ?? e.FullPath,
            CopyTarget.Filename => e.Name,
            CopyTarget.NameWithoutExt => e.IsDirectory ? e.Name : Path.GetFileNameWithoutExtension(e.Name),
            _ => e.FullPath,
        }).Distinct().ToList();
        var text = string.Join("\r\n", lines);
        var dp = new DataPackage();
        dp.SetText(text);
        Clipboard.SetContent(dp);
        Say(lines.Count == 1 ? $"Copied {text}" : $"Copied {lines.Count} lines");
    }
}

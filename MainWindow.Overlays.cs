using FileMaster.Keys;
using FileMaster.Models;
using FileMaster.Services;
using FileMaster.Services.Search;

namespace FileMaster;

/// <summary>Pickers over the app's own data: help (every command, runnable), info (Ctrl+I), tasks (w), open with (O).</summary>
public sealed partial class MainWindow
{
    /// <summary>h / F1: every bound command once, with all its keys; Enter runs it (macOS help is a picker, not a sheet).</summary>
    private void ShowHelp()
    {
        var groups = new List<(string Desc, List<string> Keys, KeyAction Action)>();
        bool markSetShown = false, markJumpShown = false;
        foreach (var b in _bindings)
        {
            var keys = string.Join(" ", b.Keys.Select(KeyToken.Display));
            // one row for the 62 bookmark letters each
            if (b.Action.Cmd == Cmd.MarkSet) { if (markSetShown) continue; markSetShown = true; groups.Add(("Set bookmark", new() { "b a–Z 0–9" }, b.Action)); continue; }
            if (b.Action.Cmd == Cmd.MarkJump) { if (markJumpShown) continue; markJumpShown = true; groups.Add(("Jump to bookmark", new() { "' a–Z 0–9" }, b.Action)); continue; }
            var g = groups.FindIndex(x => x.Desc == b.Desc && x.Action == b.Action);
            if (g >= 0) groups[g].Keys.Add(keys);
            else groups.Add((b.Desc, new() { keys }, b.Action));
        }
        var items = groups.Select((g, i) => new PickerItem
        {
            Title = g.Desc,
            Detail = string.Join("   ", g.Keys),
            MatchText = g.Desc + " " + string.Join(" ", g.Keys),
            Payload = i.ToString(),
            Glyph = "\uE765",
        }).ToList();
        OpenPicker(new PickerSpec
        {
            Title = $"Commands · keys from {(File.Exists(KeymapConfig.DefaultPath) ? Abbreviate(KeymapConfig.DefaultPath) : "the defaults")}",
            Items = items,
            Accept = async it =>
            {
                var a = groups[int.Parse(it.Payload)].Action;
                if (a.Cmd is Cmd.MarkSet or Cmd.MarkJump) { HandleToken(a.Cmd == Cmd.MarkSet ? "b" : "'"); ShowWhichKey(); return; }
                await Perform(a);
            },
        });
    }

    /// <summary>Ctrl+I: facts about the item under the cursor; Enter copies the value.</summary>
    private void ShowInfo()
    {
        if (Current is not { } e) return;
        var items = new List<PickerItem>();
        PickerItem Row(string label, string value, string glyph = "\uE946")
        {
            var it = new PickerItem { Title = label, Detail = value, Payload = value, MatchText = label + " " + value, Glyph = glyph };
            items.Add(it);
            return it;
        }
        Row("Name", e.Name, "\uE8AC");
        Row("Kind", e.Kind == FileKind.Directory ? "Folder" : e.Kind == FileKind.Drive ? "Drive" : e.TypeText.Length > 0 ? e.TypeText : Path.GetExtension(e.Name), "\uE8FD");
        var size = Row("Size", e.IsDirectory && e.Kind != FileKind.Drive ? "calculating …" : $"{Fmt.Size(e.Size)}  ({e.Size:N0} bytes)", "\uE9F9");
        Row("Where", Path.GetDirectoryName(e.FullPath.TrimEnd('\\')) ?? e.FullPath, "\uE8B7");
        if (e.Kind != FileKind.Drive)
        {
            Row("Created", e.Created.ToString("yyyy-MM-dd HH:mm:ss"), "\uE787");
            Row("Modified", e.Modified.ToString("yyyy-MM-dd HH:mm:ss"), "\uE787");
            Row("Attributes", $"{e.AttrText}   {e.Attributes}", "\uE72E");
            var owner = Row("Owner", _owners.TryGetValue(e.FullPath, out var o) && o.Length > 0 ? o : "…", "\uE77B");
            if (owner.Detail == "…")
                _ = Task.Run(() => OwnerOf(e.FullPath, e.IsDirectory)).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                {
                    owner.Detail = t.Result;
                    if (_picker is not null) RunPickerQuery(PickerInput.Text);
                }), TaskScheduler.Default);
            if (e.IsLink)
            {
                try
                {
                    FileSystemInfo fi = e.IsDirectory ? new DirectoryInfo(e.FullPath) : new FileInfo(e.FullPath);
                    Row("Link to", fi.LinkTarget ?? "(not a symbolic link)", "\uE71B");
                }
                catch { }
            }
            if (e.Git is { } g) Row("Git", g.ToString(), "\uE8CB");
        }
        Row("Path", e.FullPath, "\uE8B7");

        var cts = new CancellationTokenSource();
        if (e.IsDirectory && e.Kind != FileKind.Drive)
        {
            var path = e.FullPath;
            _ = Task.Run(() => Walker.TotalSize(path, cts.Token), cts.Token).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;
                var (bytes, files) = t.Result;
                DispatcherQueue.TryEnqueue(() =>
                {
                    size.Detail = $"{Fmt.Size(bytes)}  ({bytes:N0} bytes, {files:N0} files)";
                    size.Payload = bytes.ToString();
                    if (_picker is not null) RunPickerQuery(PickerInput.Text);
                });
            }, TaskScheduler.Default);
        }
        else if (e.Kind == FileKind.Drive)
        {
            try
            {
                var d = new DriveInfo(e.FullPath);
                size.Detail = $"{Fmt.Size(d.AvailableFreeSpace)} free of {Fmt.Size(d.TotalSize)}  ·  {d.DriveFormat}";
            }
            catch { }
        }

        OpenPicker(new PickerSpec
        {
            Title = $"Info · {e.Name}",
            Items = items,
            Accept = it =>
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(it.Payload);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                Say($"Copied {it.Title.ToLowerInvariant()}");
                return Task.CompletedTask;
            },
            Closed = () => cts.Cancel(),
        });
    }

    /// <summary>w: background file operations; Enter cancels a running one, the list stays open and updates live.</summary>
    private void ShowTasks()
    {
        List<PickerItem> Build() => TaskCenter.Items.Reverse().Select(t => new PickerItem
        {
            Title = t.Title,
            Detail = t.State switch
            {
                TaskCenter.State.Running => t.Total > 1 ? $"{t.Done}/{t.Total}  ·  Enter cancels" : "running  ·  Enter cancels",
                TaskCenter.State.Failed => $"failed: {t.Error}",
                _ => $"done  {t.Started:HH:mm:ss}",
            },
            Payload = t.Id.ToString(),
            Glyph = t.State switch { TaskCenter.State.Running => "\uE895", TaskCenter.State.Failed => "\uE783", _ => "\uE73E" },
        }).ToList();

        void Refresh()
        {
            if (_picker?.Title != "Tasks") return;
            var items = Build();
            _picker.Items = items;
            RunPickerQuery(PickerInput.Text);
        }
        if (TaskCenter.Items.Count == 0) { Say("No tasks"); return; }
        TaskCenter.Changed += Refresh;
        OpenPicker(new PickerSpec
        {
            Title = "Tasks",
            Items = Build(),
            StayOpen = true,
            Accept = it =>
            {
                var t = TaskCenter.Items.FirstOrDefault(x => x.Id.ToString() == it.Payload);
                if (t is { State: TaskCenter.State.Running }) t.Cancel.Cancel();
                return Task.CompletedTask;
            },
            Closed = () => TaskCenter.Changed -= Refresh,
        });
    }

    /// <summary>O / F4: the apps Windows offers for this file type, then "Choose another app".</summary>
    private async Task OpenWithAsync()
    {
        if (Current is not { IsDirectory: false } e) return;
        var files = _marks.Count > 0 ? _all.Where(x => x.IsMarked && !x.IsDirectory).Select(x => x.FullPath).ToList() : new List<string> { e.FullPath };
        List<OpenWith.Handler> handlers;
        try { handlers = await Task.Run(() => OpenWith.For(e.FullPath)); }
        catch { handlers = new(); }

        var items = handlers.Select((h, i) => new PickerItem
        {
            Title = h.Name,
            Detail = h.Recommended ? "recommended" : "",
            Payload = i.ToString(),
            IconPath = File.Exists(h.Path) ? h.Path : null,
            Glyph = "\uE7AC",
        }).ToList();
        items.Add(new PickerItem { Title = "Choose another app …", Payload = "dialog", Glyph = "\uE712" });
        OpenPicker(new PickerSpec
        {
            Title = files.Count == 1 ? $"Open {e.Name} with" : $"Open {files.Count} files with",
            Items = items,
            Accept = it =>
            {
                try
                {
                    if (it.Payload == "dialog") OpenWith.ShowDialog(e.FullPath, WinRT.Interop.WindowNative.GetWindowHandle(this));
                    else OpenWith.Invoke(handlers[int.Parse(it.Payload)], files);
                }
                catch (Exception ex) { Notify(ToastKind.Error, "Cannot open", ex.Message); }
                return Task.CompletedTask;
            },
        });
    }
}

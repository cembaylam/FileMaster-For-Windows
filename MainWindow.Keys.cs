using FileMaster.Keys;
using FileMaster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FileMaster;

/// <summary>Keyboard: every key event becomes a yazi-style token (KeyToken), the KeyEngine trie resolves sequences, and
/// <see cref="Perform"/> runs the action, exactly like the macOS BrowserViewController.handleKey/perform. The viewer has its own
/// fixed keymap (macOS docs/MEDIA.md).</summary>
public sealed partial class MainWindow
{
    private KeyEngine _engine = null!;
    private List<KeyBinding> _bindings = new();
    private List<string> _keymapErrors = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _whichKeyTimer;

    private void InitKeys()
    {
        var cfg = KeymapConfig.Load();
        _bindings = cfg.Bindings;
        _keymapErrors = cfg.Errors;
        _engine = new KeyEngine(_bindings);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // the prompt and the picker handle their own keys in their text boxes
        if (_mode is Mode.Prompt or Mode.Picker) return;

        if (_mode == Mode.Confirm)
        {
            e.Handled = true;
            if (e.Key is VirtualKey.Enter or VirtualKey.Delete) _ = DoDeleteAsync();
            else if (e.Key is not (VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu or VirtualKey.Y)) CancelConfirm();
            return;
        }

        var token = KeyToken.FromKeyDown(e.Key);
        if (token is null) return; // a printable key: it arrives through CharacterReceived

        if (_mode == Mode.Viewer)
        {
            e.Handled = ViewerToken(token, e.Key, e.KeyStatus.WasKeyDown);
            return;
        }
        e.Handled = HandleToken(token);
    }

    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs args)
    {
        if (_mode is Mode.Prompt or Mode.Picker) return;
        char c = args.Character;
        if (c <= ' ') return;
        args.Handled = true;

        if (_mode == Mode.Confirm)
        {
            if (c is 'y' or 'Y') _ = DoDeleteAsync();
            else CancelConfirm();
            return;
        }
        var token = c.ToString();
        if (_mode == Mode.Viewer) { ViewerToken(token, VirtualKey.None, false); return; }
        HandleToken(token);
    }

    /// <summary>Feeds one key to the trie. Returns false for unbound keys (so the focused control can still use them).</summary>
    private bool HandleToken(string token)
    {
        var outcome = _engine.Feed(token, out var action);
        if (outcome != KeyOutcome.Pending) HideWhichKey();
        switch (outcome)
        {
            case KeyOutcome.Action:
                UpdateStatus();
                _ = Perform(action!);
                return true;
            case KeyOutcome.Pending:
                UpdateStatus();
                ScheduleWhichKey();
                return true;
            case KeyOutcome.Cancelled:
                UpdateStatus();
                return true;
            default:
                return false;
        }
    }

    private async Task Perform(KeyAction a)
    {
        switch (a.Cmd)
        {
            case Cmd.Arrow: SetIndex(_index + a.N); break;
            case Cmd.ArrowPage:
            {
                int rows = (int)Math.Round(PageSize() * a.F);
                SetIndex(_index + (rows == 0 ? Math.Sign(a.F) : rows));
                break;
            }
            case Cmd.Top: SetIndex(0); break;
            case Cmd.Bottom: SetIndex(_view.Count - 1); break;
            case Cmd.Leave: await GoUpAsync(); break;
            case Cmd.Enter: await EnterAsync(); break;
            case Cmd.Open: await OpenSelectedAsync(); break;
            case Cmd.Back: await HistoryAsync(back: true); break;
            case Cmd.Forward: await HistoryAsync(back: false); break;
            case Cmd.SeekPreview: ScrollPreview(a.N); break;
            case Cmd.ToggleSelect: ToggleMark(); break;
            case Cmd.SelectAll: SelectAll(); break;
            case Cmd.InvertSelection: InvertSelection(); break;
            case Cmd.Escape: Escape(); break;
            case Cmd.ToggleHidden:
                _showHidden = !_showHidden;
                Prefs.D.ShowHidden = _showHidden;
                Prefs.Save();
                await ReapplyOptionsAsync();
                Say(_showHidden ? "Hidden files shown" : "Hidden files hidden");
                break;
            case Cmd.Sort:
                _sortBy = (SortBy)a.N;
                _sortReverse = a.Flag;
                Prefs.D.SortBy = Prefs.SortName(_sortBy);
                Prefs.D.SortReverse = _sortReverse;
                Prefs.Save();
                await ReapplyOptionsAsync();
                Say($"Sort: {Prefs.SortName(_sortBy)}{(_sortReverse ? " (reverse)" : "")}");
                break;
            case Cmd.ToggleDirsFirst:
                _dirsFirst = !_dirsFirst;
                Prefs.D.DirsFirst = _dirsFirst;
                Prefs.Save();
                await ReapplyOptionsAsync();
                Say(_dirsFirst ? "Folders first" : "Folders mixed with files");
                break;
            case Cmd.Linemode:
                _linemode = (Linemode)a.N;
                Prefs.D.Linemode = _linemode.ToString().ToLowerInvariant();
                Prefs.Save();
                UpdateInfoColumns();
                break;
            case Cmd.Cd: await CdAsync(a.S); break;
            case Cmd.CdThisPc: await NavigateAsync(null); break;
            case Cmd.Copy: CopyText((CopyTarget)a.N); break;
            case Cmd.Remove: AskDelete(a.Flag); break;
            case Cmd.Visual: ToggleVisual(a.Flag); break;
            case Cmd.Yank: Yank(a.Flag); break;
            case Cmd.Unyank: Unyank(); break;
            case Cmd.Paste: await PasteAsync(a.Flag); break;
            case Cmd.Link: await LinkAsync(); break;
            case Cmd.Create: BeginCreate(); break;
            case Cmd.Rename: BeginRename(); break;
            case Cmd.OpenWith: await OpenWithAsync(); break;
            case Cmd.CdPrompt: BeginGoTo(); break;
            case Cmd.Find: BeginFind(a.Flag); break;
            case Cmd.FindNext: FindNext(a.Flag); break;
            case Cmd.Filter: BeginFilter(); break;
            case Cmd.Search: SearchNames(fuzzy: false); break;
            case Cmd.JumpFuzzy: SearchNames(fuzzy: true); break;
            case Cmd.SearchContent: SearchContents(); break;
            case Cmd.SearchGlobal: SearchEverywhere(); break;
            case Cmd.Jump: JumpRecent(); break;
            case Cmd.MarkSet: SetBookmark((char)a.N); break;
            case Cmd.MarkJump: await JumpBookmarkAsync((char)a.N); break;
            case Cmd.MarkList: ListBookmarks(); break;
            case Cmd.TabNew: NewTab(); break;
            case Cmd.TabSwitch: await SwitchTabAsync(a.N); break;
            case Cmd.TabStep: if (_tabs.Count > 1) await SwitchTabAsync(((_tab + a.N) % _tabs.Count + _tabs.Count) % _tabs.Count); break;
            case Cmd.TabSwap: SwapTab(a.N); break;
            case Cmd.TabClose: await CloseTabAsync(); break;
            case Cmd.Help: ShowHelp(); break;
            case Cmd.Tasks: ShowTasks(); break;
            case Cmd.Info: ShowInfo(); break;
            case Cmd.ResizePane: (a.N == 0 ? SplitLeft : SplitRight).Nudge(a.N2 * 24); break;
            case Cmd.Viewer: if (Current is { IsDirectory: false } c) await OpenViewerAsync(c); break;
            case Cmd.Quit: Close(); break;
            case Cmd.Reload: await ReloadAsync(); break;
            case Cmd.ZoomPreview: ZoomPreviewText(a.N); break;
            case Cmd.PreviewView: SetViewMode((ViewMode)a.N); break;
            case Cmd.Maximize: ToggleMaximize(); break;
            case Cmd.Settings: ShowSettings(); break;
            case Cmd.FunctionBar: ToggleFunctionBar(); break;
        }
    }

    /// <summary>Esc order (macOS): visual + selection (one press clears both) → filter → find.</summary>
    private void Escape()
    {
        if (_visual is not null || _marks.Count > 0)
        {
            ExitVisual();
            ClearMarks();
        }
        else if (_filter.Length > 0) SetFilter("");
        else _findQuery = null;
        UpdateStatus();
    }

    private async Task CdAsync(string raw)
    {
        var path = ExpandPath(raw);
        if (Directory.Exists(path)) await NavigateAsync(path);
        else if (raw.Contains(".config"))
        {
            // g c: the config folder is created on first use, like ~/.config/filemaster on the Mac
            try { Directory.CreateDirectory(path); await NavigateAsync(path); }
            catch (Exception ex) { Notify(ToastKind.Error, "Cannot open folder", ex.Message); }
        }
        else Say($"No such folder: {raw}");
    }

    /// <summary>~, environment variables and relative paths (against the current folder).</summary>
    private string ExpandPath(string raw)
    {
        var s = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (s == "~") s = home;
        else if (s.StartsWith("~/") || s.StartsWith("~\\")) s = Path.Combine(home, s[2..]);
        s = s.Replace('/', '\\');
        if (!Path.IsPathRooted(s) && _cwd is not null) s = Path.Combine(_cwd, s);
        try { s = Path.GetFullPath(s); } catch { }
        return s;
    }

    private string Abbreviate(string? path)
    {
        if (path is null) return "This PC";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.Equals(path, home, StringComparison.OrdinalIgnoreCase) ? "~"
            : path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase) ? "~" + path[home.Length..] : path;
    }

    // ---------------------------------------------------------------- viewer keys (macOS docs/MEDIA.md §3)

    private bool ViewerToken(string token, VirtualKey key, bool repeat)
    {
        bool media = _vk == VKind.Media;
        if (media)
        {
            // drive the repeat ourselves so holding a key scrubs at once instead of waiting out the OS repeat delay
            if (token is "<Left>" or "<Right>" or "<S-Left>" or "<S-Right>" or "<C-Left>" or "<C-Right>" or "<C-S-Left>" or "<C-S-Right>")
            {
                var act = token.EndsWith("Left>") ? VAct.SeekBack : VAct.SeekFwd;
                if (!repeat)
                {
                    Perform(act);
                    StartSeekRepeat(key, act);
                }
                return true;
            }
            switch (token)
            {
                case "<Space>": Perform(VAct.PlayPause); return true;
                case "H": Seek(-30); return true;
                case "L": Seek(30); return true;
                case "h": Seek(-10); return true;
                case "l": Seek(10); return true;
                case "<Up>": Perform(VAct.VolUp); return true;
                case "<Down>": Perform(VAct.VolDown); return true;
                case "m": Perform(VAct.Mute); return true;
                case ",": StepFrame(-1); return true;
                case ".": StepFrame(1); return true;
                case "[": ChangeRate(-0.25); return true;
                case "]": ChangeRate(0.25); return true;
                case "=": ResetRate(); return true;
            }
            if (token.Length == 1 && token[0] is >= '0' and <= '9') { SeekToPercent((token[0] - '0') * 10); return true; }
        }

        // text / code / hex in the viewer are virtualized lines (no selection), so Ctrl+C copies the whole text
        if (_vk == VKind.Text && _vdoc is { } vdoc && token == "<C-c>")
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(vdoc.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            Notify(ToastKind.Info, "Copied", $"{vdoc.Text.Length:N0} characters");
            return true;
        }

        VAct v = token switch
        {
            "<Esc>" => _fullscreen ? VAct.Fullscreen : VAct.Close,   // first Esc leaves full screen, the next closes
            "q" or "<Space>" => VAct.Close,
            "j" or "n" => VAct.NextFile,
            "k" or "p" => VAct.PrevFile,
            "J" => VAct.Down,
            "K" => VAct.Up,
            "f" or "F" or "<F11>" => VAct.Fullscreen,
            // arrows never switch files in the viewer: they scroll documents and pan zoomed images
            "<Up>" => VAct.Up,
            "<Down>" => VAct.Down,
            "<Left>" or "h" => VAct.Left,
            "<Right>" or "l" => VAct.Right,
            "<PageUp>" or "<S-Up>" => VAct.PageUp,
            "<PageDown>" or "<S-Down>" => VAct.PageDown,
            "<Home>" or "g" => VAct.Top,
            "<End>" or "G" => VAct.Bottom,
            "+" or "=" or "<C-=>" or "<C-+>" or "<C-*>" => VAct.ZoomIn,
            "-" or "<C-->" => VAct.ZoomOut,
            "0" or "<C-0>" => VAct.ZoomReset,
            _ => VAct.None,
        };
        if (v != VAct.None)
        {
            if (v is VAct.Up or VAct.Down && token is "J" or "K") { for (int i = 0; i < 5; i++) Perform(v); return true; }
            Perform(v);
            return true;
        }
        if (token is "o" or "<Enter>") { OpenExternal(); return true; }
        return false;
    }

    // ---------------------------------------------------------------- which-key

    private void ScheduleWhichKey()
    {
        if (_whichKeyTimer is null)
        {
            _whichKeyTimer = DispatcherQueue.CreateTimer();
            _whichKeyTimer.Interval = TimeSpan.FromMilliseconds(300);
            _whichKeyTimer.IsRepeating = false;
            _whichKeyTimer.Tick += (_, _) => { if (_engine.IsPending && _mode == Mode.Normal) ShowWhichKey(); };
        }
        _whichKeyTimer.Stop();
        _whichKeyTimer.Start();
    }

    private void HideWhichKey()
    {
        _whichKeyTimer?.Stop();
        WhichKey.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- scripted UI tests (FILEMASTER_SCRIPT)
    // Like the macOS FM_SCRIPT driver: steps separated by |, each a key token (j, <C-d>, <Space>), "type:text" (characters,
    // or text into the focused box), "sleep:ms", "snap:C:\path.png" (renders the window into a PNG in-process) or
    // "action:<command>" (a keymap command). The window closes after the last step unless it is "stay".

    private async Task RunScriptAsync(string script)
    {
        bool stay = false;
        foreach (var raw in script.Split('|'))
        {
            var step = raw.Trim();
            if (step.Length == 0) continue;
            await Task.Delay(60);
            if (step == "stay") { stay = true; continue; }
            if (step.StartsWith("sleep:")) { await Task.Delay(int.Parse(step[6..])); continue; }
            if (step.StartsWith("snap:")) { await SnapAsync(step[5..]); continue; }
            if (step.StartsWith("dump:")) { DumpRows(step[5..]); continue; }
            if (step.StartsWith("theme:")) { Root.RequestedTheme = step[6..] == "dark" ? ElementTheme.Dark : ElementTheme.Light; await Task.Delay(200); continue; }
            if (step.StartsWith("action:")) { if (KeyAction.Parse(step[7..]) is { } act) await Perform(act); continue; }
            if (step.StartsWith("type:"))
            {
                var text = step[5..];
                if (_mode == Mode.Prompt) Input.Text += text;
                else if (_mode == Mode.Picker) PickerInput.Text += text;
                else foreach (var ch in text) Feed(ch.ToString());
                continue;
            }
            Feed(step);
        }
        await Task.Delay(300);
        if (!stay) Close();
    }

    /// <summary>One scripted key, routed like a real one.</summary>
    private void Feed(string token)
    {
        switch (_mode)
        {
            case Mode.Prompt:
                if (token == "<Enter>") _ = CommitPromptAsync();
                else if (token == "<Esc>") CancelPrompt();
                else if (token == "<Tab>") CompletePrompt();
                else Input.Text += token;
                break;
            case Mode.Picker:
                if (!PickerKey(token)) PickerInput.Text += token.Length == 1 ? token : "";
                break;
            case Mode.Confirm:
                if (token is "y" or "<Enter>") _ = DoDeleteAsync(); else CancelConfirm();
                break;
            case Mode.Viewer: ViewerToken(token, VirtualKey.None, false); break;
            default: HandleToken(token); break;
        }
    }

    /// <summary>Script step: the painted state of the visible rows, for checks a screenshot cannot make.</summary>
    private void DumpRows(string path)
    {
        var sb = new System.Text.StringBuilder($"index={_index} marks={_marks.Count} mode={_mode}\r\n");
        if (CurrentList.ItemsPanelRoot is Microsoft.UI.Xaml.Controls.Panel panel)
            foreach (var child in panel.Children)
            {
                if (child is Microsoft.UI.Xaml.Controls.ListViewItem c && CurrentList.ItemFromContainer(c) is Models.FileEntry e && c.ContentTemplateRoot is Microsoft.UI.Xaml.Controls.Grid g)
                {
                    var name = (Microsoft.UI.Xaml.Controls.TextBlock)g.Children[2];
                    var fg = (name.Foreground as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color.ToString();
                    sb.Append($"{CurrentList.IndexFromContainer(c),3} {e.Name,-28} text='{name.Text}' fg={fg} marked={e.IsMarked} bar={g.Children[0].Visibility} sel={c.IsSelected}\r\n");
                }
            }
        File.WriteAllText(path, sb.ToString());
    }

    private async Task SnapAsync(string path)
    {
        try
        {
            var rtb = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await rtb.RenderAsync(Root);
            var pixels = await rtb.GetPixelsAsync();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var enc = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
            enc.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                (uint)rtb.PixelWidth, (uint)rtb.PixelHeight, 96, 96, System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(pixels));
            await enc.FlushAsync();
            stream.Seek(0);
            var bytes = new byte[stream.Size];
            await stream.ReadAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes), (uint)bytes.Length, Windows.Storage.Streams.InputStreamOptions.None);
            await File.WriteAllBytesAsync(path, bytes);
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(path + ".error.txt", ex.ToString());
        }
    }
}

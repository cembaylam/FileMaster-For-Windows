using FileMaster.Keys;
using FileMaster.Models;
using FileMaster.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileMaster;

/// <summary>Title bar with tabs, command bar (macOS FunctionBarView), status line (StatusBarView), filter header,
/// which-key popup and the settings dialog.</summary>
public sealed partial class MainWindow
{
    private void InitChrome()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragArea);
        var tb = AppWindow.TitleBar;
        tb.PreferredHeightOption = TitleBarHeightOption.Tall;
        TitleBar.Height = 48;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        Root.ActualThemeChanged += (_, _) => ApplyCaptionColors();
        Root.Loaded += (_, _) => ApplyCaptionColors();

        SplitLeft.Committed += SaveColumnRatio;
        SplitRight.Committed += SaveColumnRatio;
        SplitLeft.ResetRequested += ResetColumnRatio;
        SplitRight.ResetRequested += ResetColumnRatio;

        FunctionBarHost.Visibility = Prefs.D.ShowFunctionBar ? Visibility.Visible : Visibility.Collapsed;
        Root.Loaded += (_, _) => BuildFunctionBar();
    }

    private void ApplyCaptionColors()
    {
        var tb = AppWindow.TitleBar;
        bool dark = Root.ActualTheme != ElementTheme.Light;
        tb.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        tb.ButtonHoverBackgroundColor = dark ? ColorHelper.FromArgb(0x24, 255, 255, 255) : ColorHelper.FromArgb(0x18, 0, 0, 0);
        tb.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        tb.ButtonInactiveForegroundColor = dark ? ColorHelper.FromArgb(255, 0x8A, 0x8A, 0x8A) : ColorHelper.FromArgb(255, 0x90, 0x90, 0x90);
    }

    /// <summary>Title (folder name + path), tabs, mode pill, command bar visibility.</summary>
    private void UpdateChrome()
    {
        var leaf = _cwd is null ? "This PC" : Path.GetFileName(_cwd.TrimEnd('\\')) is { Length: > 0 } l ? l : _cwd;
        PathTitle.Text = leaf;
        PathText.Text = _cwd is null ? "" : Abbreviate(_cwd);
        Title = $"{leaf} - FileMaster";

        var parts = new List<string>();
        if (_sortBy != SortBy.Natural || _sortReverse) parts.Add($"sort: {Prefs.SortName(_sortBy)}{(_sortReverse ? " ↓" : "")}");
        if (!_dirsFirst) parts.Add("mixed");
        if (_showHidden) parts.Add("hidden shown");
        FilterText.Text = string.Join("  ·  ", parts);

        BuildTabs();
        ModeText.Text = _mode == Mode.Viewer ? "VIEW" : _visual is { } v ? (v.Unset ? "V-UNS" : "VIS") : "NOR";
        FunctionBarHost.Visibility = Prefs.D.ShowFunctionBar && _mode != Mode.Viewer ? Visibility.Visible : Visibility.Collapsed;
        StatusBar.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------- tabs (macOS: native window tabs)

    private void BuildTabs()
    {
        TabStrip.Children.Clear();
        if (_tabs.Count < 2) return;
        for (int i = 0; i < _tabs.Count; i++)
        {
            int index = i;
            var cwd = i == _tab ? _cwd : _tabs[i].Cwd;
            var name = cwd is null ? "This PC" : Path.GetFileName(cwd.TrimEnd('\\')) is { Length: > 0 } n ? n : cwd;
            bool active = i == _tab;
            var text = new TextBlock
            {
                Text = $"{i + 1}  {name}",
                FontSize = 13,
                MaxWidth = 200,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = active ? P.Text : P.Text2,
                FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            };
            var tab = new Border
            {
                Child = text,
                Height = 36,
                Padding = new Thickness(14, 0, 14, 0),
                CornerRadius = new CornerRadius(8, 8, 0, 0),
                Background = active ? ThemeBrush("FmTabActive") : new SolidColorBrush(Colors.Transparent),
            };
            ToolTipService.SetToolTip(tab, cwd ?? "This PC");
            tab.PointerEntered += (_, _) => { if (index != _tab) tab.Background = ThemeBrush("FmTabHover"); };
            tab.PointerExited += (_, _) => { if (index != _tab) tab.Background = new SolidColorBrush(Colors.Transparent); };
            tab.PointerPressed += async (_, e) =>
            {
                var props = e.GetCurrentPoint(tab).Properties;
                e.Handled = true;
                if (props.IsMiddleButtonPressed) await CloseTabAsync(index);
                else await SwitchTabAsync(index);
            };
            TabStrip.Children.Add(tab);
        }
    }

    /// <summary>A brush from the window's theme dictionaries (code-built chrome follows light/dark like the XAML).</summary>
    private Brush ThemeBrush(string key)
    {
        var theme = Root.ActualTheme == ElementTheme.Light ? "Light" : "Dark";
        if (Root.Resources.ThemeDictionaries.TryGetValue(theme, out var d) && d is ResourceDictionary rd && rd.TryGetValue(key, out var b) && b is Brush brush)
            return brush;
        return new SolidColorBrush(Colors.Gray);
    }

    // ---------------------------------------------------------------- command bar

    private sealed record BarItem(string Key, string Label, string Hint, string Run, Func<Palette, Windows.UI.Color>? Tint);

    /// <summary>Same commands, order and colours as the macOS bar; keycaps show the easy key, the F-key alias is in the tooltip.</summary>
    private static readonly BarItem[] BarItems =
    [
        new("h", "Help", "F1", "help", null),
        new("r", "Rename", "F2", "rename", p => p.YellowC),
        new("Space", "View", "F3", "view", p => p.BlueC),
        new("O", "Open With", "F4", "open_with", null),
        new("c", "Copy", "F5", "yank", p => p.GreenC),
        new("x", "Cut", "F6", "yank --cut", p => p.OrangeC),
        new("n", "New", "F7", "create", p => p.TealC),
        new("d", "Recycle", "F8", "remove", p => p.RedC),
        new("p", "Paste", "F9", "paste", p => p.PurpleC),
        new("f", "Filter", "", "filter", p => p.CyanC),
        new("s", "Search Here", "F10", "search fd", null),
        new("Ctrl+S", "Global Search", "", "search global", p => p.IndigoC),
    ];

    private void BuildFunctionBar()
    {
        FunctionBar.Children.Clear();
        var p = P;
        foreach (var item in BarItems)
        {
            var color = item.Tint?.Invoke(p) ?? p.BlueC;
            var (fill, border, glyph, hover) = p.Chip(color);
            var chip = new Border
            {
                Height = 26,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                BorderBrush = border,
                Background = fill,
                Padding = new Thickness(11, 0, 13, 0),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = item.Key, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                            FontFamily = (FontFamily)Application.Current.Resources["CodeFont"], Foreground = glyph,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new TextBlock { Text = item.Label, FontSize = 13.5, Foreground = p.Text, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            ToolTipService.SetToolTip(chip, item.Hint.Length == 0 ? $"{item.Label}  —  {item.Key}" : $"{item.Label}  —  {item.Key} or {item.Hint}");
            chip.PointerEntered += (_, _) => chip.Background = hover;
            chip.PointerExited += (_, _) => chip.Background = fill;
            chip.PointerPressed += (_, e) => { e.Handled = true; chip.Background = border; };
            chip.PointerReleased += async (_, e) =>
            {
                e.Handled = true;
                chip.Background = hover;
                CurrentList.Focus(FocusState.Programmatic);
                if (_mode == Mode.Normal && KeyAction.Parse(item.Run) is { } a) await Perform(a);
            };
            FunctionBar.Children.Add(chip);
        }
    }

    private void ToggleFunctionBar()
    {
        Prefs.D.ShowFunctionBar = !Prefs.D.ShowFunctionBar;
        Prefs.Save();
        UpdateChrome();
    }

    // ---------------------------------------------------------------- status line

    private readonly Dictionary<string, string> _owners = new(StringComparer.OrdinalIgnoreCase);

    private void UpdateStatus()
    {
        if (_flash is not null) StatusMsg.Text = _flash;
        else if (Current is { } e)
        {
            var parts = new List<string>();
            if (e.Kind != FileKind.Drive) parts.Add(e.AttrText);
            if (!e.IsDirectory || e.Kind == FileKind.Drive) parts.Add(Fmt.Size(e.Size));
            if (e.Kind != FileKind.Drive && e.Modified.Year > 1980) parts.Add(e.Modified.ToString("yyyy-MM-dd HH:mm"));
            if (e.Kind != FileKind.Drive)
            {
                if (_owners.TryGetValue(e.FullPath, out var owner)) parts.Add(owner);
                else LoadOwner(e.FullPath, e.IsDirectory);
            }
            StatusMsg.Text = string.Join("   ", parts);
        }
        else StatusMsg.Text = "";

        var right = new List<string>();
        if (_engine.IsPending) right.Add(_engine.Sequence);
        if (TaskCenter.Running is > 0 and var running) right.Add($"⟳ {running} task{(running == 1 ? "" : "s")}");
        if (_yanked is { } y) right.Add($"{y.Paths.Count} {(y.Cut ? "cut" : "yanked")}");
        if (_findQuery is { } q) right.Add($"find: {q}");
        if (_marks.Count > 0) right.Add($"{_marks.Count} selected");
        if (_showHidden) right.Add("hidden");
        right.Add($"{(_view.Count == 0 ? 0 : _index + 1)}/{_view.Count}");
        StatusRight.Text = string.Join("   ", right);
        ModeText.Text = _mode == Mode.Viewer ? "VIEW" : _visual is { } v ? (v.Unset ? "V-UNS" : "VIS") : "NOR";
    }

    /// <summary>The owner is one security-descriptor read per file, so it is looked up off the UI thread and cached.</summary>
    private void LoadOwner(string path, bool dir)
    {
        _owners[path] = "";
        _ = Task.Run(() => OwnerOf(path, dir)).ContinueWith(t =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _owners[path] = t.IsCompletedSuccessfully ? t.Result : "";
                if (_owners.Count > 5000) _owners.Clear();
                if (Current?.FullPath == path) UpdateStatus();
            });
        }, TaskScheduler.Default);
    }

    internal static string OwnerOf(string path, bool dir)
    {
        try
        {
            System.Security.AccessControl.FileSystemSecurity sec = dir
                ? new DirectoryInfo(path).GetAccessControl(System.Security.AccessControl.AccessControlSections.Owner)
                : new FileInfo(path).GetAccessControl(System.Security.AccessControl.AccessControlSections.Owner);
            var name = sec.GetOwner(typeof(System.Security.Principal.NTAccount))?.Value ?? "";
            int slash = name.LastIndexOf('\\');
            return slash >= 0 ? name[(slash + 1)..] : name;
        }
        catch { return ""; }
    }

    // ---------------------------------------------------------------- filter header

    private void UpdateFilterHeader()
    {
        var q = _filter;
        bool show = q.Length > 0 && _mode != Mode.Viewer;
        FilterHeader.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var (fill, border, glyph, _) = P.Chip(P.CyanC);
        FilterChip.Background = fill;
        FilterChip.BorderBrush = border;
        FilterChipText.Foreground = glyph;
        FilterQuery.Text = q;
        FilterCount.Text = $"  ·  {_view.Count:N0} of {_all.Count:N0}";
    }

    // ---------------------------------------------------------------- which-key

    private static readonly Dictionary<string, string> GroupTitles = new()
    {
        ["g"] = "Go to", [","] = "Sort by", ["m"] = "Line mode", ["C"] = "Copy to clipboard",
        ["b"] = "Set bookmark", ["'"] = "Jump to bookmark",
    };

    private void ShowWhichKey()
    {
        var prefix = _engine.Sequence;
        List<(string Key, string Desc)> entries;
        var marks = Prefs.D.Bookmarks.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        if (prefix == "b")
            entries = new() { ("a–Z 0–9", "Bookmark this folder") };
        else if (prefix == "'")
            entries = new() { ("'", "List bookmarks") };
        else
            entries = _engine.Choices.OrderBy(c => c.Key.ToLowerInvariant(), StringComparer.Ordinal)
                .ThenBy(c => c.Key.Length > 0 && char.IsUpper(c.Key[0]) ? 1 : 0).ToList();
        if (prefix is "b" or "'")
            entries.AddRange(marks.Select(kv => (kv.Key, (prefix == "b" ? "replace → " : "") + Abbreviate(kv.Value))));

        var (fill, border, glyph, _) = P.Chip(P.BlueC);
        WhichKeyChip.Background = fill;
        WhichKeyChip.BorderBrush = border;
        WhichKeyPrefix.Foreground = glyph;
        WhichKeyPrefix.Text = KeyToken.Display(prefix);
        WhichKeyTitle.Text = GroupTitles.TryGetValue(prefix, out var t) ? t : "Continue with";

        // as many 250 px columns as fit (at most one per 5 rows), filled top-down
        double maxWidth = Math.Max(300, Panes.ActualWidth - 60);
        int cols = Math.Max(1, Math.Min((int)(maxWidth / 250), (entries.Count + 4) / 5));
        int rows = (entries.Count + cols - 1) / cols;
        var grid = WhichKeyGrid;
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        for (int i = 0; i < entries.Count; i++)
        {
            var (key, desc) = entries[i];
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            cell.Children.Add(new Border
            {
                MinWidth = 30, Height = 22, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                BorderBrush = border, Background = fill, Padding = new Thickness(8, 0, 8, 0),
                Child = new TextBlock
                {
                    Text = KeyToken.Display(key), FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    FontFamily = (FontFamily)Application.Current.Resources["CodeFont"], Foreground = glyph,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
            cell.Children.Add(new TextBlock { Text = desc, FontSize = 13, Foreground = P.Text, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(cell, i / rows);
            Grid.SetRow(cell, i % rows);
            grid.Children.Add(cell);
        }
        WhichKey.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------- preview text size, preview scroll

    private void ZoomPreviewText(int dir)
    {
        double size = dir == 0 ? 14 : Math.Clamp(PreviewText.FontSize + dir, 9, 28);
        PreviewText.FontSize = size;
        Prefs.D.PreviewFontSize = size;
        Prefs.Save(notify: false);
        Say($"Preview text {size:0} px");
    }

    /// <summary>K / J: scroll the preview (text, code, folder grid) by lines.</summary>
    private void ScrollPreview(int lines)
    {
        if (PreviewTextScroll.Visibility == Visibility.Visible)
            PreviewTextScroll.ChangeView(null, Math.Max(0, PreviewTextScroll.VerticalOffset + lines * PreviewText.FontSize * 1.35), null, true);
        else if (PreviewGridHost.Visibility == Visibility.Visible && FindScroller(PreviewGrid) is { } sv)
            sv.ChangeView(null, Math.Max(0, sv.VerticalOffset + lines * 30), null, true);
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScroller(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    // ---------------------------------------------------------------- settings (macOS ⌘,)

    private async void ShowSettings()
    {
        CheckBox Box(string text, bool value) => new() { Content = text, IsChecked = value };
        var hidden = Box("Show hidden files", _showHidden);
        var dirsFirst = Box("Folders first", _dirsFirst);
        var git = Box("Show git status markers", Prefs.D.ShowGitStatus);
        var bar = Box("Show the command bar", Prefs.D.ShowFunctionBar);
        var restore = Box("Open the last folder at start", Prefs.D.RestoreLastFolder);
        var line = new ComboBox { Header = "Info column (linemode)", ItemsSource = Enum.GetNames<Linemode>(), SelectedItem = _linemode.ToString(), MinWidth = 220 };
        var sort = new ComboBox { Header = "Sort by", ItemsSource = new[] { "natural", "alphabetical", "modified", "created", "extension", "size" }, SelectedItem = Prefs.SortName(_sortBy), MinWidth = 220 };
        var panel = new StackPanel { Spacing = 8, Children = { hidden, dirsFirst, git, bar, restore, sort, line,
            new TextBlock { Text = $"Keys: {KeymapConfig.DefaultPath}", FontSize = 12, Foreground = P.Text2, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) } } };
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Settings", Content = panel, PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        _mode = Mode.Picker;
        var result = await dialog.ShowAsync();
        _mode = Mode.Normal;
        CurrentList.Focus(FocusState.Programmatic);
        if (result != ContentDialogResult.Primary) return;

        _showHidden = Prefs.D.ShowHidden = hidden.IsChecked == true;
        _dirsFirst = Prefs.D.DirsFirst = dirsFirst.IsChecked == true;
        Prefs.D.ShowGitStatus = git.IsChecked == true;
        Prefs.D.ShowFunctionBar = bar.IsChecked == true;
        Prefs.D.RestoreLastFolder = restore.IsChecked == true;
        if (Enum.TryParse<Linemode>(line.SelectedItem as string, out var lm)) { _linemode = lm; Prefs.D.Linemode = lm.ToString().ToLowerInvariant(); }
        if (KeyAction.ParseSort(sort.SelectedItem as string ?? "") is { } by) { _sortBy = by; Prefs.D.SortBy = Prefs.SortName(by); }
        Prefs.Save();
        UpdateInfoColumns();
        RefreshGit();
        await ReapplyOptionsAsync();
    }
}

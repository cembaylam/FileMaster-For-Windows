using FileMaster.Keys;
using FileMaster.Services;
using FileMaster.Services.Search;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FileMaster;

/// <summary>The picker (macOS PickerView, Rider "Search Everywhere" style) and the one-line prompt (rename, create, find,
/// filter, go to).</summary>
public sealed partial class MainWindow
{
    private sealed class PickerSpec
    {
        public required string Title;
        /// <summary>Fixed rows, fuzzy-filtered here as the query changes.</summary>
        public List<PickerItem>? Items;
        /// <summary>Live rows: called on every query change; the caller fills the list with <see cref="SetPickerItems"/>.</summary>
        public Action<string>? Query;
        public required Func<PickerItem, Task> Accept;
        /// <summary>Keep the picker open after Enter (tasks: cancel one and keep watching).</summary>
        public bool StayOpen;
        public Action? Closed;
        public string Initial = "";
    }

    private PickerSpec? _picker;
    private List<PickerItem> _pickerItems = new();

    private void OpenPicker(PickerSpec spec)
    {
        if (_mode == Mode.Picker) ClosePicker();
        HideWhichKey();
        _engine.Reset();
        _picker = spec;
        _mode = Mode.Picker;
        PickerTitle.Text = spec.Title.ToUpperInvariant();
        PickerCount.Text = "";
        PickerFooter.Visibility = Visibility.Collapsed;
        PickerLayer.Visibility = Visibility.Visible;
        PickerInput.Text = spec.Initial;
        PickerInput.SelectionStart = spec.Initial.Length;
        PickerInput.Focus(FocusState.Programmatic);
        RunPickerQuery(spec.Initial);
    }

    private void ClosePicker()
    {
        var spec = _picker;
        _picker = null;
        PickerLayer.Visibility = Visibility.Collapsed;
        PickerList.ItemsSource = null;
        _pickerItems = new();
        if (_mode == Mode.Picker) _mode = Mode.Normal;
        spec?.Closed?.Invoke();
        UpdateStatus();
        CurrentList.Focus(FocusState.Programmatic);
    }

    private void OnPickerTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_picker is not null) RunPickerQuery(PickerInput.Text);
    }

    private void RunPickerQuery(string query)
    {
        if (_picker is not { } spec) return;
        if (spec.Query is not null) { spec.Query(query); return; }

        var all = spec.Items ?? new();
        var q = Matcher.Prepare(query);
        if (q.Length == 0)
        {
            foreach (var it in all) it.Highlights = new();
            SetPickerItems(all, $"{all.Count}");
            return;
        }
        var scored = new List<(PickerItem Item, int Score, int Order)>();
        for (int i = 0; i < all.Count; i++)
        {
            var it = all[i];
            var text = it.MatchText ?? it.Title;
            if (!Matcher.TryScore(text, q, out var score)) continue;
            it.Highlights = Matcher.Runs(Matcher.Positions(it.Title, q)); // empty when only the detail matched
            scored.Add((it, score, i));
        }
        var list = scored.OrderByDescending(s => s.Score).ThenBy(s => s.Order).Select(s => s.Item).ToList();
        SetPickerItems(list, $"{list.Count} of {all.Count}");
    }

    /// <summary>Show rows (first one selected). Keeps the selected row when it is still there (live updates).</summary>
    private void SetPickerItems(List<PickerItem> items, string count)
    {
        var keep = PickerList.SelectedItem as PickerItem;
        _pickerItems = items;
        PickerList.ItemsSource = new List<PickerItem>(items); // a new list, or rows whose text changed are not redrawn
        PickerCount.Text = count;
        PickerEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int i = keep is null ? -1 : items.FindIndex(x => x.Payload == keep.Payload && x.Title == keep.Title);
        if (items.Count > 0) SelectPicker(Math.Max(0, i));
        else PickerFooter.Visibility = Visibility.Collapsed;
    }

    private void SelectPicker(int i)
    {
        if (_pickerItems.Count == 0) return;
        i = Math.Clamp(i, 0, _pickerItems.Count - 1);
        PickerList.SelectedIndex = i;
        PickerList.ScrollIntoView(_pickerItems[i]);
    }

    private void OnPickerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PickerList.SelectedItem is PickerItem { IsPath: true } it)
        {
            PickerFooterText.Text = Abbreviate(it.Payload);
            PickerFooter.Visibility = Visibility.Visible;
        }
        else PickerFooter.Visibility = Visibility.Collapsed;
    }

    private void OnPickerKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var token = KeyToken.FromKeyDown(e.Key);
        if (token is not null && PickerKey(token)) e.Handled = true;
    }

    /// <summary>Navigation inside the picker; false = let the text box have the key.</summary>
    private bool PickerKey(string token)
    {
        int page = Math.Max(1, (int)(PickerList.ActualHeight / 30) - 1);
        switch (token)
        {
            case "<Esc>": ClosePicker(); return true;
            case "<Enter>": _ = AcceptPickerAsync(); return true;
            case "<Down>" or "<C-n>" or "<C-j>" or "<Tab>": SelectPicker(PickerList.SelectedIndex + 1); return true;
            case "<Up>" or "<C-p>" or "<C-k>" or "<S-Tab>": SelectPicker(PickerList.SelectedIndex - 1); return true;
            case "<PageDown>": SelectPicker(PickerList.SelectedIndex + page); return true;
            case "<PageUp>": SelectPicker(PickerList.SelectedIndex - page); return true;
            case "<C-Home>": SelectPicker(0); return true;
            case "<C-End>": SelectPicker(_pickerItems.Count - 1); return true;
        }
        return false;
    }

    private async Task AcceptPickerAsync()
    {
        if (_picker is not { } spec || PickerList.SelectedItem is not PickerItem it) return;
        if (!spec.StayOpen) ClosePicker();
        await spec.Accept(it);
    }

    private async void OnPickerItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PickerItem it) PickerList.SelectedItem = it;
        await AcceptPickerAsync();
    }

    private void OnPickerBackdropPressed(object sender, PointerRoutedEventArgs e) => ClosePicker();
    private void OnPickerPanelPressed(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    private void OnPickerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not PickerItem it) return;
        if (args.ItemContainer.ContentTemplateRoot is not Grid root || root.Children.Count < 3) return;
        var p = P;
        var line = (StackPanel)root.Children[1];
        var title = (TextBlock)line.Children[0];
        var inline = (TextBlock)line.Children[1];
        var right = (TextBlock)root.Children[2];

        title.Text = it.Title;
        title.TextHighlighters.Clear();
        if (it.Highlights.Count > 0)
        {
            var h = new TextHighlighter { Background = p.Match, Foreground = p.IsDark ? p.White : p.Text };
            foreach (var (s, l) in it.Highlights)
                if (s + l <= it.Title.Length) h.Ranges.Add(new TextRange { StartIndex = s, Length = l });
            title.TextHighlighters.Add(h);
        }
        inline.Text = it.DetailInline ? it.Detail : "";
        right.Text = it.DetailInline ? "" : it.Detail;

        if (it.IconPath is { } path && it.Icon is null)
        {
            bool dir = it.Glyph == "\uE8B7" || Directory.Exists(path);
            _ = LoadPickerIconAsync(it, path, dir);
        }
        args.Handled = true;
    }

    private static async Task LoadPickerIconAsync(PickerItem it, string path, bool dir)
    {
        if (await IconService.ForPathAsync(path, dir) is { } icon) it.Icon = icon;
    }

    // ---------------------------------------------------------------- prompt

    private Func<string, Task>? _promptCommit;
    private Action<string>? _promptChanged;
    private Action? _promptCancel;
    private bool _promptPathCompletion;

    private void BeginPrompt(string label, string text, Func<string, Task> commit, int selStart = -1, int selLen = 0,
        Action<string>? changed = null, Action? cancel = null, bool pathCompletion = false)
    {
        HideWhichKey();
        _engine.Reset();
        _promptCommit = commit;
        _promptChanged = null;
        _promptCancel = cancel;
        _promptPathCompletion = pathCompletion;
        Prompt.Text = label;
        Input.Text = text;
        _promptChanged = changed;
        PromptBar.Visibility = Visibility.Visible;
        _mode = Mode.Prompt;
        Input.Focus(FocusState.Programmatic);
        if (selStart >= 0) { Input.SelectionStart = selStart; Input.SelectionLength = selLen; }
        else Input.SelectionStart = Input.Text.Length;
    }

    private void EndPrompt()
    {
        _mode = Mode.Normal;
        PromptBar.Visibility = Visibility.Collapsed;
        _promptChanged = null;
        CurrentList.Focus(FocusState.Programmatic);
    }

    private void CancelPrompt()
    {
        var cancel = _promptCancel;
        EndPrompt();
        cancel?.Invoke();
    }

    private async Task CommitPromptAsync()
    {
        var commit = _promptCommit;
        var text = Input.Text.Trim();
        EndPrompt();
        if (commit is not null) await commit(text);
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_mode == Mode.Prompt) _promptChanged?.Invoke(Input.Text);
    }

    private void OnInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter: e.Handled = true; _ = CommitPromptAsync(); break;
            case VirtualKey.Escape: e.Handled = true; CancelPrompt(); break;
            case VirtualKey.Tab when _promptPathCompletion: e.Handled = true; CompletePrompt(); break;
        }
    }

    /// <summary>Tab in the go-to prompt: complete the last path part to the longest common prefix of the matching folders.</summary>
    private void CompletePrompt()
    {
        if (!_promptPathCompletion) return;
        var text = Input.Text;
        var full = ExpandPath(text.Length == 0 ? "." : text);
        bool endsSep = text.EndsWith('\\') || text.EndsWith('/');
        var dir = endsSep ? full : Path.GetDirectoryName(full);
        var leaf = endsSep ? "" : Path.GetFileName(full);
        if (dir is null || !Directory.Exists(dir)) return;
        List<string> names;
        try
        {
            names = new DirectoryInfo(dir).EnumerateDirectories()
                .Where(d => d.Name.StartsWith(leaf, StringComparison.OrdinalIgnoreCase) && (_showHidden || (d.Attributes & FileAttributes.Hidden) == 0))
                .Select(d => d.Name).Take(500).ToList();
        }
        catch { return; }
        if (names.Count == 0) { Say("No matching folder"); return; }
        var common = names[0];
        foreach (var n in names.Skip(1))
        {
            int k = 0;
            while (k < common.Length && k < n.Length && char.ToLowerInvariant(common[k]) == char.ToLowerInvariant(n[k])) k++;
            common = common[..k];
        }
        if (common.Length < leaf.Length) return;
        int cut = endsSep ? text.Length : text.Length - leaf.Length;
        Input.Text = text[..cut] + common + (names.Count == 1 ? "\\" : "");
        Input.SelectionStart = Input.Text.Length;
        if (names.Count > 1) Say(string.Join("  ", names.Take(12)) + (names.Count > 12 ? "  …" : ""));
    }
}

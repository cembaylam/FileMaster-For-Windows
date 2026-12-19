using FileMaster.Keys;
using FileMaster.Models;
using FileMaster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace FileMaster;

/// <summary>Row painting for the parent and current lists (macOS FileListView): name colour by kind, gold match highlight
/// (filter / find), git letter, and the info columns that fit (linemode first).</summary>
public sealed partial class MainWindow
{
    private static readonly SolidColorBrush Transparent = new(Microsoft.UI.Colors.Transparent);
    private Brush CursorBrush => _cursorBrush ??= ThemeBrush("FmAccent");
    private Brush? _cursorBrush;

    private enum InfoCol { Size, Mtime, Btime, Perms, Owner }
    private List<InfoCol> _infoCols = new();

    private static double ColWidth(InfoCol c) => c switch
    {
        InfoCol.Size => 64,
        InfoCol.Owner => 80,
        InfoCol.Perms => 52,
        _ => 118,
    };

    // Fira Code would merge "---" in the attribute column into a ligature
    private static readonly FontFamily InfoFont = new("Cascadia Mono, Consolas");

    private void OnCurrentListSizeChanged(object sender, SizeChangedEventArgs e) => UpdateInfoColumns();

    /// <summary>Columns are added right-to-left while the name keeps at least 220 px; the linemode's column comes first.</summary>
    private void UpdateInfoColumns()
    {
        var cols = new List<InfoCol>();
        if (_linemode != Linemode.None)
        {
            var order = new List<InfoCol>
            {
                _linemode switch
                {
                    Linemode.Mtime => InfoCol.Mtime, Linemode.Btime => InfoCol.Btime, Linemode.Permissions => InfoCol.Perms,
                    Linemode.Owner => InfoCol.Owner, _ => InfoCol.Size,
                },
            };
            foreach (var c in new[] { InfoCol.Size, InfoCol.Mtime, InfoCol.Perms })
                if (!order.Contains(c)) order.Add(c);
            double avail = CurrentList.ActualWidth - 10 - 34 - 220 - 30;
            foreach (var c in order)
            {
                double w = ColWidth(c) + 14;
                if (avail < w && cols.Count > 0) break;
                avail -= w;
                cols.Add(c);
            }
        }
        if (cols.SequenceEqual(_infoCols)) return;
        _infoCols = cols;
        RepaintRows();
    }

    private void OnRowContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not FileEntry e) return;
        Paint((ListViewItem)args.ItemContainer, e, sender == CurrentList, args.ItemIndex);
        args.Handled = true;
    }

    private void RepaintRow(ListView list, int index)
    {
        // a container's Content stays null with ItemsSource: the item comes from the list
        if (index < 0 || list.ContainerFromIndex(index) is not ListViewItem c || list.ItemFromContainer(c) is not FileEntry e) return;
        Paint(c, e, list == CurrentList, index);
    }

    /// <summary>Repaints the realized rows of both lists (only the visible ones exist).</summary>
    private void RepaintRows()
    {
        foreach (var list in new[] { CurrentList, ParentList })
        {
            if (list.ItemsPanelRoot is not Panel panel) continue;
            foreach (var child in panel.Children)
                if (child is ListViewItem c && list.ItemFromContainer(c) is FileEntry e)
                    Paint(c, e, list == CurrentList, list.IndexFromContainer(c));
        }
    }

    private void Paint(ListViewItem container, FileEntry e, bool current, int index)
    {
        if (container.ContentTemplateRoot is not Grid root || root.Children.Count < 5) return;
        var p = P;
        bool cursor = current && index == _index && index >= 0;
        var name = (TextBlock)root.Children[2];
        var git = (TextBlock)root.Children[3];
        var info = (StackPanel)root.Children[4];

        if (current) root.Background = cursor ? CursorBrush : Transparent; // the item container's own Background is not drawn
        name.Text = e.Name;
        name.Foreground = cursor ? p.White
            : e.Kind == FileKind.Drive ? p.Text
            : e.IsLink ? p.Cyan
            : e.IsDirectory ? p.Blue
            : e.IsExecutable ? p.Green
            : p.Text;
        name.FontWeight = e.IsDirectory ? Microsoft.UI.Text.FontWeights.Medium : Microsoft.UI.Text.FontWeights.Normal;

        // gold match runs: the filter (live) in the current list, else the find query
        name.TextHighlighters.Clear();
        var q = current ? (_filter.Length > 0 ? _filter : _findQuery) : null;
        if (!string.IsNullOrEmpty(q))
        {
            var h = new TextHighlighter { Background = p.Match, Foreground = cursor ? p.White : p.IsDark ? p.White : p.Text };
            int at = 0;
            while ((at = e.Name.IndexOf(q, at, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                h.Ranges.Add(new TextRange { StartIndex = at, Length = q.Length });
                at += q.Length;
            }
            if (h.Ranges.Count > 0) name.TextHighlighters.Add(h);
        }

        if (e.Git is { } g)
        {
            git.Text = GitStatus.Letter(g);
            git.Foreground = cursor ? p.White : g switch
            {
                GitMark.Modified or GitMark.Renamed => p.Orange,
                GitMark.Added => p.Green,
                GitMark.Untracked => p.Blue,
                GitMark.Deleted or GitMark.Conflicted => p.Red,
                _ => p.Text3,
            };
        }
        else git.Text = "";

        // the column TextBlocks are reused between paints: creating them per row is what made scrolling and filtering slow
        int want = current && !(e.Kind == FileKind.Drive && _infoCols.Count == 0) ? _infoCols.Count : 0;
        while (info.Children.Count > want) info.Children.RemoveAt(info.Children.Count - 1);
        while (info.Children.Count < want)
            info.Children.Add(new TextBlock
            {
                FontSize = 12.5,
                FontFamily = InfoFont,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        for (int ci = 0; ci < want; ci++)
        {
            var c = _infoCols[ci];
            var tb = (TextBlock)info.Children[ci];
            tb.Width = ColWidth(c);
            tb.TextAlignment = c == InfoCol.Size ? TextAlignment.Right : TextAlignment.Left;
            tb.Text = "";
            tb.Foreground = p.Text2;
            switch (c)
            {
                case InfoCol.Size:
                    if (e.IsDirectory && e.Kind != FileKind.Drive) { tb.Text = ""; break; }
                    tb.Text = Fmt.Size(e.Size);
                    tb.Foreground = e.Size < 1024 ? p.Text3 : e.Size < 1 << 20 ? p.Text2 : e.Size < 100L << 20 ? p.Teal : e.Size < 1L << 30 ? p.Orange : p.Red;
                    break;
                case InfoCol.Mtime:
                case InfoCol.Btime:
                {
                    var t = c == InfoCol.Mtime ? e.Modified : e.Created;
                    if (e.Kind == FileKind.Drive || t.Year < 1980) break;
                    tb.Text = t.ToString("yyyy-MM-dd HH:mm");
                    var age = DateTime.Now - t;
                    tb.Foreground = age.TotalHours < 1 ? p.Green : age.TotalDays < 1 ? p.Teal : age.TotalDays < 7 ? p.Blue : age.TotalDays < 365 ? p.Text2 : p.Text3;
                    break;
                }
                case InfoCol.Perms:
                {
                    if (e.Kind == FileKind.Drive) break;
                    var s = e.AttrText;
                    tb.Inlines.Clear();
                    foreach (var ch in s)
                        tb.Inlines.Add(new Run
                        {
                            Text = ch.ToString(),
                            Foreground = cursor ? p.White : ch switch
                            {
                                'd' or 'l' => p.Blue, 'r' => p.Yellow, 'h' => p.Purple, 's' => p.Red, 'a' => p.Green,
                                'c' or 'o' => p.Cyan, _ => p.Text3,
                            },
                        });
                    break;
                }
                case InfoCol.Owner:
                    if (e.Kind == FileKind.Drive) break;
                    if (_owners.TryGetValue(e.FullPath, out var owner)) tb.Text = owner;
                    else LoadOwnerForRow(e.FullPath, e.IsDirectory);
                    tb.Foreground = p.Text2;
                    break;
            }
            if (cursor) tb.Foreground = p.White;
        }
    }

    private bool _ownerRepaintQueued;

    private void LoadOwnerForRow(string path, bool dir)
    {
        _owners[path] = "";
        _ = Task.Run(() => OwnerOf(path, dir)).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
        {
            _owners[path] = t.IsCompletedSuccessfully ? t.Result : "";
            if (_ownerRepaintQueued) return;
            _ownerRepaintQueued = true;
            // one repaint for a whole screenful of owner lookups
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { _ownerRepaintQueued = false; RepaintRows(); });
        }), TaskScheduler.Default);
    }
}

using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FileMaster;

/// <summary>
/// Drag handle that sits in its own column of a Grid and resizes the columns on both sides of it. The columns change on every
/// pointer move, so the panes (and the preview, via its SizeChanged handler) follow the mouse in real time.
/// <see cref="Nudge"/> does the same from the keyboard.
/// </summary>
public sealed class PaneSplitter : Grid
{
    private ColumnDefinition? _left, _right;
    private double _leftStart, _rightStart, _x0;

    /// <summary>A drag or nudge finished: the new widths can be saved.</summary>
    public event Action? Committed;
    /// <summary>Double-click: back to the default ratio.</summary>
    public event Action? ResetRequested;

    public PaneSplitter()
    {
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        // the visible divider is a 1 px line (macOS look); the column around it is the wider grab area
        var line = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 1, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
        Loaded += (_, _) => line.Fill = FindBrush("FmDivider");
        ActualThemeChanged += (_, _) => line.Fill = FindBrush("FmDivider");
        Children.Add(line);
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += (_, e) => { bool was = _left is not null; _left = _right = null; ReleasePointerCaptures(); if (was) Committed?.Invoke(); };
        PointerCaptureLost += (_, _) => _left = _right = null;
        DoubleTapped += (_, _) => ResetRequested?.Invoke();
    }

    /// <summary>Theme brush from the window's resources (they live on the root Grid, an ancestor of this splitter).</summary>
    private Microsoft.UI.Xaml.Media.Brush? FindBrush(string key)
    {
        for (DependencyObject? d = this; d is not null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement fe && fe.Resources.ThemeDictionaries.Count > 0)
            {
                var theme = ActualTheme == ElementTheme.Light ? "Light" : "Dark";
                if (fe.Resources.ThemeDictionaries.TryGetValue(theme, out var dict) && dict is ResourceDictionary rd && rd.TryGetValue(key, out var b))
                    return b as Microsoft.UI.Xaml.Media.Brush;
            }
        }
        return null;
    }

    /// <summary>Move the separator by dx pixels (negative = left).</summary>
    public void Nudge(double dx)
    {
        if (Parent is not Grid g) return;
        int i = GetColumn(this);
        if (i < 1 || i + 1 >= g.ColumnDefinitions.Count) return;
        Apply(g.ColumnDefinitions[i - 1], g.ColumnDefinitions[i + 1], g.ColumnDefinitions[i - 1].ActualWidth, g.ColumnDefinitions[i + 1].ActualWidth, dx);
        Committed?.Invoke();
    }

    private void Apply(ColumnDefinition left, ColumnDefinition right, double leftStart, double rightStart, double dx)
    {
        // star values are only relative to each other: express every pane column in pixels so the untouched one keeps its width
        if (Parent is Grid g)
            foreach (var c in g.ColumnDefinitions)
                if (c.Width.IsStar && c != left && c != right && c.ActualWidth > 0)
                    c.Width = new GridLength(c.ActualWidth, GridUnitType.Star);
        double total = leftStart + rightStart;
        double l = Math.Clamp(leftStart + dx, left.MinWidth, total - right.MinWidth);
        left.Width = new GridLength(l, GridUnitType.Star);
        right.Width = new GridLength(total - l, GridUnitType.Star);
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Parent is not Grid g) return;
        int i = GetColumn(this);
        if (i < 1 || i + 1 >= g.ColumnDefinitions.Count) return;
        _left = g.ColumnDefinitions[i - 1];
        _right = g.ColumnDefinitions[i + 1];
        _leftStart = _left.ActualWidth;
        _rightStart = _right.ActualWidth;
        _x0 = e.GetCurrentPoint(g).Position.X;
        CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_left is null || _right is null || Parent is not Grid g) return;
        Apply(_left, _right, _leftStart, _rightStart, e.GetCurrentPoint(g).Position.X - _x0);
        e.Handled = true;
    }
}

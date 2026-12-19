using FileMaster.Models;
using FileMaster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileMaster;

/// <summary>
/// Folder and archive previews as an Explorer-style grid of icons / thumbnails with a View dropdown
/// (Extra large, Large (default), Medium, Small, List, Details, Tiles). Thumbnails load lazily and are cancelled when the
/// selection moves on; the chosen view is remembered in %LOCALAPPDATA%\FileMaster\settings.json.
/// </summary>
public sealed partial class MainWindow
{
    private enum ViewMode { ExtraLarge, Large, Medium, Small, List, Details, Tiles }

    private static readonly string[] ViewModeLabels =
        { "Extra large icons", "Large icons", "Medium icons", "Small icons", "List", "Details", "Tiles" };

    private ViewMode _viewMode = ViewMode.Large;
    private List<FileEntry>? _gridItems;
    private CancellationTokenSource? _thumbCts;

    /// <summary>Template, vertical list instead of wrapping grid, how many items to show, thumbnail size in DIPs (0 = small icons only).</summary>
    private static (string Template, bool Stack, int Cap, int ThumbDip) Spec(ViewMode m) => m switch
    {
        ViewMode.ExtraLarge => ("TplXL", false, 120, 192),
        ViewMode.Large => ("TplLarge", false, 250, 96),
        ViewMode.Medium => ("TplMedium", false, 400, 64),
        ViewMode.Small => ("TplSmall", false, 500, 0),
        ViewMode.List => ("TplList", true, 500, 0),
        ViewMode.Details => ("TplDetails", true, 500, 0),
        _ => ("TplTiles", false, 400, 48),
    };

    private void InitViewMode()
    {
        AppSettings.Load();
        if (Enum.TryParse<ViewMode>(AppSettings.PreviewView, out var m)) _viewMode = m;
        UpdateViewModeUi();
    }

    private void UpdateViewModeUi()
    {
        ViewModeText.Text = ViewModeLabels[(int)_viewMode];
        if (ViewModeButton.Flyout is MenuFlyout flyout)
            foreach (var item in flyout.Items.OfType<RadioMenuFlyoutItem>())
                item.IsChecked = item.Tag as string == _viewMode.ToString();
    }

    private void SetViewMode(ViewMode mode)
    {
        if (mode == _viewMode) return;
        _viewMode = mode;
        AppSettings.PreviewView = mode.ToString();
        AppSettings.Save();
        UpdateViewModeUi();
        if (_gridItems is not null && PreviewGridHost.Visibility == Visibility.Visible) RenderGrid();
    }

    private void OnViewModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioMenuFlyoutItem { Tag: string tag } && Enum.TryParse<ViewMode>(tag, out var mode)) SetViewMode(mode);
        CurrentList.Focus(FocusState.Programmatic); // keep the keyboard on the file list
    }

    private void ShowItems(List<FileEntry> items, string caption)
    {
        _gridItems = items;
        PreviewCaption.Text = caption;
        PreviewTextScroll.Visibility = Visibility.Collapsed;
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewInfo.Visibility = Visibility.Collapsed;
        PreviewPlay.Visibility = Visibility.Collapsed;
        HideHtml();
        PreviewGridHost.Visibility = Visibility.Visible;
        PreviewToolbar.Visibility = Visibility.Visible;
        RenderGrid();
    }

    private void HideGrid()
    {
        HideHtml();
        PreviewPlay.Visibility = Visibility.Collapsed;
        _thumbCts?.Cancel();
        PreviewGridHost.Visibility = Visibility.Collapsed;
        PreviewToolbar.Visibility = Visibility.Collapsed;
    }

    private void RenderGrid()
    {
        if (_gridItems is null) return;

        var spec = Spec(_viewMode);
        var shown = _gridItems.Count > spec.Cap ? _gridItems.GetRange(0, spec.Cap) : _gridItems;

        PreviewGrid.ItemTemplate = (DataTemplate)Root.Resources[spec.Template];
        PreviewGrid.ItemsPanel = (ItemsPanelTemplate)Root.Resources[spec.Stack ? "PanelStack" : "PanelWrap"];
        PreviewGrid.ItemsSource = shown;
        PreviewDetailsHeader.Visibility = _viewMode == ViewMode.Details ? Visibility.Visible : Visibility.Collapsed;
        PreviewCount.Text = shown.Count < _gridItems.Count ? $"{shown.Count} of {_gridItems.Count}+ items" : $"{shown.Count} item(s)";

        _thumbCts?.Cancel();
        var cts = _thumbCts = new CancellationTokenSource();
        _ = LoadVisualsAsync(shown, spec.ThumbDip, cts.Token);
    }

    private async Task LoadVisualsAsync(List<FileEntry> items, int thumbDip, CancellationToken ct)
    {
        try
        {
            if (thumbDip == 0)
            {
                // icon-only views (small, list, details): the small shell icons, cached per extension, near instant
                await IconService.ApplyAsync(items.Where(e => e.Icon is null).ToList(), ct);
                return;
            }

            // thumbnail views: big thumbnails / large icons only, no small-icon stand-ins that would be swapped out a moment later.
            // Archive entries have no file behind them: they get their extension icon (nothing else exists for them).
            int px = (int)(thumbDip * Root.XamlRoot.RasterizationScale);
            var virtualItems = items.Where(e => e.IsVirtual && e.Icon is null).ToList();
            if (virtualItems.Count > 0) await IconService.ApplyAsync(virtualItems, ct);
            await ThumbService.LoadAsync(items.Where(e => !e.IsVirtual).ToList(), px, ct);
        }
        catch (OperationCanceledException) { }
    }
}

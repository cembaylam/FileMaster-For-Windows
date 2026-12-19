using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FileMaster;

/// <summary>
/// Fullscreen video shows only the picture. The progress bar appears at once when you seek, pause or move the
/// mouse, then fades out quickly.
/// </summary>
public sealed partial class MainWindow
{
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _flashTimer;

    private bool Immersive => _fullscreen && _vk == VKind.Media;

    private void ApplyViewerChrome()
    {
        bool immersive = Immersive;

        // full screen (any viewer): only the content, like the macOS fast full screen
        ViewerHeader.Visibility = _fullscreen ? Visibility.Collapsed : Visibility.Visible;
        ViewerHints.Visibility = _fullscreen ? Visibility.Collapsed : Visibility.Visible;

        // immersive: the footer floats over the bottom of the video instead of taking its own row
        Grid.SetRow(ViewerFooter, immersive ? 1 : 2);
        ViewerFooter.VerticalAlignment = immersive ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        ViewerFooter.Background = immersive ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xB8, 0, 0, 0)) : null;
        ViewerFooter.RequestedTheme = immersive ? ElementTheme.Dark : ElementTheme.Default;

        _flashTimer?.Stop();
        if (immersive) SetFooterShown(false, animate: false);
        else SetFooterShown(true, animate: false);
    }

    private void SetFooterShown(bool shown, bool animate)
    {
        // showing is instant; hiding is a quick fade
        ViewerFooter.OpacityTransition = animate && !shown
            ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) }
            : null;
        ViewerFooter.Opacity = shown ? 1 : 0;
        ViewerFooter.IsHitTestVisible = shown;
    }

    /// <summary>Immediately shows the progress bar in fullscreen video, then fades it out after a moment.</summary>
    private void FlashSeekBar()
    {
        if (!Immersive) return;

        SetFooterShown(true, animate: false);

        if (_flashTimer is null)
        {
            var timer = DispatcherQueue.CreateTimer();
            timer.IsRepeating = false;
            timer.Interval = TimeSpan.FromMilliseconds(1100);
            timer.Tick += (_, _) =>
            {
                if (_scrubbing) { _flashTimer?.Start(); return; } // keep it up while dragging
                SetFooterShown(false, animate: true);
            };
            _flashTimer = timer;
        }

        _flashTimer.Stop();
        _flashTimer.Start();
    }

    private void OnViewerPointerMoved(object sender, PointerRoutedEventArgs e) => FlashSeekBar();
}

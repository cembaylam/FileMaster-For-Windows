using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace FileMaster;

/// <summary>Solid-colour toast bubble with a small drop shadow near the top of the window; it dismisses itself.</summary>
public sealed partial class MainWindow
{
    private enum ToastKind { Success, Info, Warning, Error }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _toastTimer;

    private static readonly Dictionary<ToastKind, (string Glyph, Windows.UI.Color Color, int Ms)> ToastStyles = new()
    {
        [ToastKind.Success] = ("", ColorHelper.FromArgb(255, 0x16, 0xA3, 0x4A), 2600),
        [ToastKind.Info] = ("", ColorHelper.FromArgb(255, 0x25, 0x63, 0xEB), 2600),
        [ToastKind.Warning] = ("", ColorHelper.FromArgb(255, 0xD9, 0x77, 0x06), 3600),
        [ToastKind.Error] = ("", ColorHelper.FromArgb(255, 0xDC, 0x26, 0x26), 5000),
    };

    // Lifting the bubble on the Z axis is what makes ThemeShadow draw a (small) drop shadow under it.
    private static readonly Vector3 ToastShown = new(0, 0, 8);

    private void Notify(ToastKind kind, string title, string? detail = null)
    {
        if (Toast.Shadow is null)
        {
            var shadow = new ThemeShadow();
            shadow.Receivers.Add(Root);
            Toast.Shadow = shadow;
        }

        var style = ToastStyles[kind];
        ToastIcon.Glyph = style.Glyph;
        ToastTitle.Text = title;
        ToastDetail.Text = detail ?? "";
        ToastDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;

        Toast.Background = new SolidColorBrush(style.Color);
        Toast.Opacity = 1;
        Toast.Translation = ToastShown;

        if (_toastTimer is null)
        {
            var timer = DispatcherQueue.CreateTimer();
            timer.IsRepeating = false;
            timer.Tick += (_, _) => Toast.Opacity = 0; // no fade or slide: it just disappears
            _toastTimer = timer;
        }

        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromMilliseconds(style.Ms);
        _toastTimer.Start();
    }
}

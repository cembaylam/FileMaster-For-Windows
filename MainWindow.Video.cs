using FileMaster.Models;
using LibVLCSharp.Shared;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace FileMaster;

/// <summary>
/// Video/audio playback on LibVLC (replaces Windows' MediaPlayer, whose seeks took ~100-500 ms to reach the
/// screen). Uses --input-fast-seek so seeks land on the nearest keyframe instead of decoding up to the target.
/// </summary>
public sealed partial class MainWindow
{
    private LibVLC? _vlc;
    private LibVLCSharp.Shared.MediaPlayer? _vp;
    private TaskCompletionSource? _vlcReady;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _clockTimer;
    private long _captionHoldUntil;
    private long _vlcSeekTarget, _lastSeekTick, _lastSeekApplied;
    private int _seekStreak;
    private int _volume = 100;
    private bool _videoPending;

    private async Task EnsureVlcAsync()
    {
        Video.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        if (_vp is not null) return;

        if (_vlcReady is null)
        {
            _vlcReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Video.Initialized += (_, e) =>
            {
                try
                {
                    Core.Initialize();
                    // file-caching: VLC refills this much read-ahead after every seek; the 300 ms default is the
                    // main seek latency, 100 ms is safe for local disks and measured ~60 ms to the screen.
                    var options = e.SwapChainOptions.Concat(new[] { "--no-video-title-show", "--no-osd", "--file-caching=100" });
                    if (Environment.GetEnvironmentVariable("FILEMASTER_VLC_EXTRA") is { Length: > 0 } extra)
                        options = options.Concat(extra.Split(';', StringSplitOptions.RemoveEmptyEntries));
                    if (Environment.GetEnvironmentVariable("FILEMASTER_VLC_FASTSEEK") != "0")
                        options = options.Append("--input-fast-seek");

                    _vlc = new LibVLC(false, options.ToArray());
                    _vp = new LibVLCSharp.Shared.MediaPlayer(_vlc);
                    Video.MediaPlayer = _vp;
                    // the swap chain still holds the last frame of the previous video: stay hidden until the new one has decoded
                    _vp.TimeChanged += (_, _) =>
                    {
                        if (_videoPending) DispatcherQueue.TryEnqueue(() => { if (_videoPending) { _videoPending = false; Video.Opacity = 1; } });
                    };
                    _vlcReady.TrySetResult();
                }
                catch (Exception ex)
                {
                    _vlcReady.TrySetException(ex);
                }
            };
        }

        await _vlcReady.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private async Task PlayVideoAsync(FileEntry e, int token)
    {
        _vk = VKind.Media;
        ViewerHints.Text = "Esc/q close · Space play/pause · ←/→ seek 10s, hold to scrub (Shift 30s, Ctrl 1m) · 0-9 jump to 0-90% · ↑/↓ volume · m mute · , . frame · [ ] speed · f full screen · j/k next/prev file";
        ViewerCaption.Text = "Loading…";

        await EnsureVlcAsync();
        if (token != _viewToken) return;

        _seekStreak = 0;
        _vlcSeekTarget = 0;
        SeekBar.Visibility = Visibility.Visible;
        SeekRate.Text = "";
        UpdateSeekBar(0, 0, 0);
        Video.Opacity = 0;
        _videoPending = true;
        using (var media = new Media(_vlc!, e.FullPath, FromType.FromPath))
            _vp!.Play(media);
        _vp.Volume = _volume;
        StartClock();
    }

    private void StopVideo()
    {
        _clockTimer?.Stop();
        _seekTimer?.Stop();
        if (_vp is { } vp)
        {
            if (vp.Volume > 0) _volume = vp.Volume;
            if (vp.State is not (VLCState.Stopped or VLCState.NothingSpecial)) vp.Stop();
        }

        _videoPending = false;
        Video.Opacity = 0; // never Collapsed again once shown, see ShowViewer
        SeekBar.Visibility = Visibility.Collapsed;
        _scrubbing = false;
    }

    private void StartClock()
    {
        if (_clockTimer is null)
        {
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(100);
            timer.IsRepeating = true;
            timer.Tick += (_, _) =>
            {
                if (_vk != VKind.Media || _vp is not { } vp) return;
                long len = Math.Max(0, vp.Length);

                // right after a seek the player clock still reports the old time, so show the target instead
                bool justSought = _scrubbing || Environment.TickCount64 - _lastSeekApplied < 350;
                long time = justSought ? _vlcSeekTarget : Math.Max(0, vp.Time);
                UpdateSeekBar(len > 0 ? Math.Clamp((double)time / len, 0, 1) : 0, time, len);

                if (Environment.TickCount64 < _captionHoldUntil) return;
                ViewerCaption.Text = $"vol {vp.Volume}%{(vp.Mute ? " (muted)" : "")}{(vp.IsPlaying ? "" : "   paused")}";
            };
            _clockTimer = timer;
        }

        _clockTimer.Start();
    }

    // ---------------------------------------------------------------- progress bar

    private bool _scrubbing;

    private void UpdateSeekBar(double ratio, long timeMs, long lengthMs)
    {
        double w = SeekTrack.ActualWidth;
        SeekFill.Width = ratio * w;
        SeekThumb.Margin = new Thickness(Math.Max(0, ratio * w - SeekThumb.Width / 2), 0, 0, 0);
        SeekPos.Text = Fmt.Duration(TimeSpan.FromMilliseconds(timeMs));
        SeekDur.Text = Fmt.Duration(TimeSpan.FromMilliseconds(lengthMs));
    }

    private void SeekToPointer(PointerRoutedEventArgs e)
    {
        if (_vp is not { } vp || vp.Length <= 0) return;
        double x = e.GetCurrentPoint(SeekTrack).Position.X;
        double ratio = Math.Clamp(x / Math.Max(1, SeekTrack.ActualWidth), 0, 1);
        _vlcSeekTarget = (long)(ratio * vp.Length);
        _lastSeekApplied = Environment.TickCount64;
        vp.Time = _vlcSeekTarget;
        UpdateSeekBar(ratio, _vlcSeekTarget, vp.Length);
        FlashSeekBar();
    }

    private void OnSeekPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_vp is null) return;
        _scrubbing = true;
        SeekTrack.CapturePointer(e.Pointer);
        SeekToPointer(e);
        e.Handled = true;
    }

    private void OnSeekMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_scrubbing) SeekToPointer(e);
    }

    private void OnSeekReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_scrubbing) return;
        _scrubbing = false;
        SeekTrack.ReleasePointerCapture(e.Pointer);
    }

    private void ShowTransient(string text)
    {
        if (Immersive) { Notify(ToastKind.Info, text); return; } // the caption is hidden in fullscreen
        ViewerCaption.Text = text;
        _captionHoldUntil = Environment.TickCount64 + 1200;
    }

    /// <summary>Relative seek. Rapid repeats accelerate (up to 8x) and chain from the last target, not the stale clock.</summary>
    private void Seek(double seconds)
    {
        if (_vp is not { } vp || vp.Length <= 0) return;

        long now = Environment.TickCount64;
        _seekStreak = now - _lastSeekTick < 450 ? _seekStreak + 1 : 0;
        _lastSeekTick = now;
        seconds *= Math.Min(1 + _seekStreak / 3, 8);

        long from = now - _lastSeekApplied < 400 ? _vlcSeekTarget : vp.Time;
        _vlcSeekTarget = Math.Clamp(from + (long)(seconds * 1000), 0, Math.Max(0, vp.Length - 300));
        vp.Time = _vlcSeekTarget;
        _lastSeekApplied = now;

        UpdateSeekBar((double)_vlcSeekTarget / vp.Length, _vlcSeekTarget, vp.Length);
        FlashSeekBar();
    }

    private void SeekToPercent(int percent)
    {
        if (_vp is not { } vp || vp.Length <= 0) return;
        _vlcSeekTarget = Math.Clamp(vp.Length * percent / 100, 0, Math.Max(0, vp.Length - 300));
        _lastSeekApplied = Environment.TickCount64;
        _seekStreak = 0;
        vp.Time = _vlcSeekTarget;
        UpdateSeekBar((double)_vlcSeekTarget / vp.Length, _vlcSeekTarget, vp.Length);
        if (Immersive) FlashSeekBar();
        else ShowTransient($"{percent}%");
    }

    private void TogglePause()
    {
        if (_vp is { } vp) vp.SetPause(vp.IsPlaying);
        FlashSeekBar();
    }

    private void AdjustVolume(int delta)
    {
        if (_vp is not { } vp) return;
        vp.Volume = Math.Clamp(vp.Volume + delta, 0, 150);
        _volume = vp.Volume;
        ShowTransient($"Volume {vp.Volume}%");
    }

    private void ToggleMute()
    {
        if (_vp is not { } vp) return;
        vp.Mute = !vp.Mute;
        ShowTransient(vp.Mute ? "Muted" : $"Volume {vp.Volume}%");
    }

    /// <summary>, / . (macOS player): one frame back / forward, paused. LibVLC can only step forward, so back is a ~1-frame seek.</summary>
    private void StepFrame(int dir)
    {
        if (_vp is not { } vp || vp.Length <= 0) return;
        if (vp.IsPlaying) vp.SetPause(true);
        if (dir > 0) vp.NextFrame();
        else
        {
            float fps = vp.Fps > 1 ? vp.Fps : 25;
            vp.Time = Math.Max(0, vp.Time - (long)(1000 / fps));
        }
        FlashSeekBar();
    }

    /// <summary>[ / ] change the playback rate by 0.25 (0.25x–4x), = resets it.</summary>
    private void ChangeRate(double delta)
    {
        if (_vp is not { } vp) return;
        float rate = (float)Math.Clamp(Math.Round((vp.Rate + delta) * 4) / 4, 0.25, 4);
        vp.SetRate(rate);
        ShowRate(rate);
    }

    private void ResetRate()
    {
        if (_vp is not { } vp) return;
        vp.SetRate(1);
        ShowRate(1);
    }

    private void ShowRate(float rate)
    {
        SeekRate.Text = Math.Abs(rate - 1) < 0.01 ? "" : $"{rate:0.##}x";
        ShowTransient($"Speed {rate:0.##}x");
    }
}

using System.Diagnostics;
using Microsoft.UI.Windowing;

namespace FileMaster;

/// <summary>The env-var test / benchmark modes (docs/DEVELOPMENT.md): each one runs instead of the normal start and closes the
/// window when done.</summary>
public sealed partial class MainWindow
{
    private async Task<bool> RunBenchModesAsync()
    {
        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_MAXIMIZE") is { Length: > 0 })
        {
            var states = new List<string>();
            var presenter = (OverlappedPresenter)AppWindow.Presenter;
            states.Add($"start: {presenter.State}");
            ToggleMaximize(); await Task.Delay(600); states.Add($"after 1st f: {presenter.State}");
            ToggleMaximize(); await Task.Delay(600); states.Add($"after 2nd f: {presenter.State}");
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-maximize.txt"), string.Join("\n", states));
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_SCROLL") is { Length: > 0 } scrollFile)
        {
            await RunScrollBenchAsync(scrollFile);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_SYNTAX") is { Length: > 0 } syntaxFolder)
        {
            await RunSyntaxBenchAsync(syntaxFolder);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_RESIZE") is { Length: > 0 } resizeFile)
        {
            await RunResizeBenchAsync(resizeFile);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_FONTS") is { Length: > 0 })
        {
            await RunFontBenchAsync();
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_GRID") is { Length: > 0 } gridTarget)
        {
            await RunGridBenchAsync(gridTarget);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_ARCHIVE") is { Length: > 0 } archiveFile)
        {
            await RunArchiveBenchAsync(archiveFile);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_ENTER") is { Length: > 0 } enterFile)
        {
            // selects the file and runs exactly what the Enter key runs
            await NavigateAsync(Path.GetDirectoryName(enterFile), enterFile);
            await OpenSelectedAsync();
            await Task.Delay(4000);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_OPEN") is { Length: > 0 } openFile)
        {
            await RunOpenBenchAsync(openFile);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_FULLSCREEN") is { Length: > 0 } fsVideo)
        {
            await RunFullscreenBenchAsync(fsVideo);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_OPS") is { Length: > 0 } opsDir)
        {
            await RunOpsBenchAsync(opsDir);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_TOAST") is { Length: > 0 })
        {
            await NavigateAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op) op.IsAlwaysOnTop = true;
            Activate();
            await Task.Delay(1500);
            Notify(ToastKind.Success, "Moved to Recycle Bin", "holiday-photos-final-v2.zip");
            await Task.Delay(3500);
            Notify(ToastKind.Error, "Delete failed", "The process cannot access the file because it is being used by another process.");
            await Task.Delay(7500);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_REOPEN") is { Length: > 0 } reopenVideo)
        {
            await RunReopenBenchAsync(reopenVideo);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_VISUAL") is { Length: > 0 } visualVideo)
        {
            await RunVisualBenchAsync(visualVideo);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_KEYS") is { Length: > 0 } keysDir)
        {
            await RunKeysBenchAsync(keysDir);
            Close();
            return true;
        }

        if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH") is { Length: > 0 } benchDir)
        {
            await RunBenchAsync(benchDir);
            Close();
            return true;
        }

        return false;
    }
}

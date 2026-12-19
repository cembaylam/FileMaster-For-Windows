# Development guide

## Environment
* Windows 11, PowerShell/Git Bash. .NET SDK 9.0.320 (also 10 runtime installed), Visual Studio 2022 Community, Rust 1.96 (not used).
* The Windows App SDK runtime is bundled (self-contained), nothing else to install.
* First restore downloads Windows App SDK (~hundreds of MB in the NuGet cache) and VideoLAN.LibVLC.Windows (441 MB package).
* There is no WinUI project template installed; the project files are hand written.

## Build / run
```bash
dotnet build C:\Projeler\FileMaster\FileMaster.csproj -c Release -p:Platform=x64 -nologo -v:minimal
C:\Projeler\FileMaster\bin\x64\Release\net9.0-windows10.0.22621.0\win-x64\FileMaster.exe "D:\some\folder"
```
Close any running `FileMaster.exe` before building (the exe is locked). **Always judge performance with Release.**

## Developer test modes (environment variables)
The app has built-in self-tests so changes can be verified without a human at the keyboard. Each runs inside the real app,
writes a report and exits. They do nothing unless the variable is set.

| Variable | What it does | Output |
|---|---|---|
| `FILEMASTER_BENCH=<folder>` | times previews (per file type, cold/warm), viewer loads (image/PDF), listing, and video open + seeks (MF `MediaPlayer`, legacy baseline) | `%TEMP%\filemaster-bench.txt` |
| `FILEMASTER_BENCH_VISUAL=<video>` | real viewer + LibVLC: sets seeks and measures **time until the pixels on screen change** (screen capture), playing and paused | `%TEMP%\filemaster-visual.txt` |
| `FILEMASTER_BENCH_REOPEN=<video>` | opens, presses `5`, closes and reopens the viewer (take screenshots externally at ~5.5 s and ~13.5 s) | screenshots only |
| `FILEMASTER_BENCH_FULLSCREEN=<video>` | fullscreen test: `5` + Right at ~5 s (screenshots at 4.7, 5.9, 6.5, 8.2, 11.6 s) | screenshots only |
| `FILEMASTER_BENCH_OPS=<scratch folder>` | delete/create/rename/paste in-place edits; verifies 0 folder re-reads and that the list equals the disk. With `FILEMASTER_BENCH_PDF=<pdf>` also tests recycling a previewed PDF and a locked file | `%TEMP%\filemaster-ops.txt` |
| `FILEMASTER_BENCH_TOAST=1` | goes to the profile folder, shows a success and an error toast (screenshot them externally) | screenshots only |
| `FILEMASTER_BENCH_SYNTAX=<folder>` | tokenizes every file with a known language (<= 400 KB), checks the spans cover the text with no gaps, times tokenizing and building runs | `%TEMP%\filemaster-syntax.txt` |
| `FILEMASTER_BENCH_SCROLL=<file>` | opens the file in the Space viewer and presses Down x300, PageDown x100, Up x300, forcing a layout each press; ms per press | `%TEMP%\filemaster-scroll.txt` |
| `FILEMASTER_BENCH_MAXIMIZE=1` | calls the `f` handler twice and logs the presenter state | `%TEMP%\filemaster-maximize.txt` |
| `FILEMASTER_BENCH_RESIZE=<file>` | selects the file then resizes the window through several sizes, logging pane size, hex layout and whether the image was re-rendered | `%TEMP%\filemaster-resize.txt` |
| `FILEMASTER_BENCH_GRID=<folder or archive>` | selects it, times grid + thumbnails (`%TEMP%\filemaster-grid.txt`), then cycles the 7 view modes every 2.6 s (screenshots externally; does not touch the saved view mode) | log + screenshots |
| `FILEMASTER_BENCH_FONTS=1` | replaces the window with the same sample text in many fonts/sizes (edit the `variants` array in `RunFontBenchAsync`); capture at real pixels and zoom with nearest-neighbour | screenshots |
| `FILEMASTER_BENCH_ARCHIVE=<archive>` | lists the archive and times it | `%TEMP%\filemaster-archive.txt` |
| `FILEMASTER_BENCH_STARTUP=1` | process start -> first folder listing in ms, then exits (run it 7+ times, compare JIT vs ReadyToRun) | `%TEMP%\filemaster-startup.txt` |
| `FILEMASTER_BENCH_ENTER=<file>` | selects the file and runs what Enter runs (open with default program); check the launched process externally | - |
| `FILEMASTER_BENCH_OPEN=<file>` | selects the file (preview pane at ~3.4 s) and opens the viewer (~5.8 s); writes the viewer layout sizes | screenshots + `%TEMP%\filemaster-layout.txt` |
| `FILEMASTER_SCRIPT="step\|step\|…"` | **scripted UI test** (like the Mac `FM_SCRIPT`): key tokens (`j`, `<C-d>`, `<Space>`, `<Esc>`), `type:text`, `sleep:ms`, `action:<command>`, `snap:C:\x.png` (renders the window to a PNG in-process, no screen capture needed; WebView2 and the video surface are not captured), `dump:C:\x.txt` (painted state of the visible rows), `theme:dark` / `theme:light`, `stay` (do not close). Opens the folder given as the first argument | PNG / text files you name |
| `FILEMASTER_BENCH_KEYS=<big folder>` | latency to the next rendered frame of: entering the folder (first and cached), `j`, `Ctrl+D`, live filter keystrokes, which-key, help / info pickers, Search Everywhere queries | `%TEMP%\filemaster-keys.txt` |
| `FILEMASTER_VLC_FASTSEEK=0` | disable `--input-fast-seek` (for comparison) | - |
| `FILEMASTER_VLC_EXTRA="--opt1;--opt2"` | extra LibVLC options, `;` separated | - |

Screenshot technique used in PowerShell: `System.Drawing` `CopyFromScreen` + `GetWindowRect(MainWindowHandle)` to crop. The
bench modes set `IsAlwaysOnTop` so the window is on top of other apps. `SendKeys` does **not** reach the app (it cannot take
the foreground from the host app), which is why the keys are exercised by calling `ViewerChar/Perform` inside the app.

## Lessons learned / gotchas
* **macOS-port gotchas (2026-12-19):**
  * An element cannot use `{ThemeResource}` keys from its *own* `Resources` in its attributes (the root Grid's `Background`
    crashed with "Cannot find a Resource with the Name/Key FmBg"). The `Fm*` colours are therefore also in `App.xaml`.
  * With `ItemsSource`, a `ListViewItem`'s `Content` is **null**: get the item with `list.ItemFromContainer(container)`.
  * A `ListViewItem`'s own `Background` is not drawn under the template: paint the template's root `Grid` instead.
  * `ListView.SelectedIndex` on thousands of items costs 15–45 ms per change; the cursor is painted instead.
  * Replacing `ItemsSource` throws away every container; a `Reset` on the same collection (`RangeCollection.ReplaceAll`)
    recycles them.
  * Never create UI elements per row paint (info columns): reuse them; per-paint `new TextBlock` doubled filter time.
  * Fira Code ligatures turn `---` into one long dash: use Cascadia Mono / Consolas for columns of symbols.
  * Startup crashes inside `InitializeComponent` only show up as `0xc000027b` in the event log; `App` now writes the exception
    to `%LOCALAPPDATA%\FileMaster\crash.log`.
1. **Debug builds are much slower.** Several "feels slow" reports were Debug. Test Release.
2. **LibVLC `VideoView` goes blank (audio only) if it or its parent is `Collapsed` and shown again.** Hide the viewer with
   `Opacity=0` + `IsHitTestVisible=false`; the `VideoView` is made visible once and never collapsed again.
3. `VideoView.Initialized` must be subscribed before the control is first shown; LibVLC must be created there with
   `e.SwapChainOptions`. We initialise lazily on the first video, so the event is hooked in `EnsureVlcAsync` right before making
   the view visible.
4. The Windows `MediaPlayer` reports `SeekCompleted` long before the picture changes; measure on screen, not by events.
5. VLC refills `--file-caching` (default 300 ms) after every seek; 100 ms removes most of the delay on local disks. If video
   stutters from a slow network share, raise it (`MainWindow.Video.cs`, `EnsureVlcAsync`).
6. `XamlCompiler error WMC0909 Cannot resolve DataType` is usually a side effect of an earlier C# compile error; fix the C# first.
7. `Window.Current` exists, so a property named `Current` needs `new`. `System.IO.FileAttributes` is ambiguous with
   `Windows.Storage.FileAttributes` when both namespaces are imported: fully qualify.
8. `ThemeShadow` needs a Translation Z (we use 8) and a receiver (`Root`) to draw a shadow.
9. Do not call `ReadElementContentAsString` then `Read()` in an XmlReader loop (it skips a node); `OfficePreview` uses a
   `read` flag pattern.
10. Keyboard: do not rely on `VirtualKey` for punctuation (Turkish layout); use `CharacterReceived`.
11. Mouse selection and programmatic selection share `SelectionChanged`; programmatic changes are wrapped in `_suppressSelection`.
12. Closing the viewer while fullscreen toggles fullscreen off first (`CloseViewer`).
13. Anything that previews a file must not keep it open without `FileShare.Delete`, or the Recycle Bin move fails with
    "file in use". `FILEMASTER_BENCH_OPS` + `FILEMASTER_BENCH_PDF=<small pdf>` covers this (previewed PDF recycled, locked file
    fails cleanly with a toast, no stale marks).
15. A WinUI `Image` with `Width`/`Height` set but `HorizontalAlignment=Center` is arranged at its *content* size, not the
    size you set (so a window-sized box still hugged the left edge in the viewer). `ApplyFit` therefore computes the
    picture's display size from its pixel size and centres it inside `ViewerCanvas` (a Grid at least viewport-sized).
16. List selection colour comes from the `ListViewItemBackgroundSelected*` theme resources (overridden in `MainWindow.xaml`);
    fonts are set per element in `MainWindow.xaml` (row height 34 is also used by `PageSize()`).
17. **Text clarity**: judge it at real pixels / nearest-neighbour zoom, never from a downscaled screenshot. WinUI 3 renders
    grayscale text and exposes no hinting/ClearType/TextOptions property. Use a static hinted font ("Segoe UI"), whole-pixel
    sizes and opaque full-contrast colours; the thin default "Segoe UI Variable" and fractional sizes look blurry. The display
    here is 2560x1440 at 100% scale (RasterizationScale 1).
18. `ItemsWrapGrid` / `ItemsStackPanel` item templates for the preview grid live in `MainWindow.xaml` (`TplXL`, `TplLarge`,
    `TplMedium`, `TplSmall`, `TplList`, `TplDetails`, `TplTiles`, `PanelWrap`, `PanelStack`); the icon-only views bind `Icon`,
    the thumbnail views bind `Visual` (= thumbnail, else the small icon).
19. **Private fonts work in this unpackaged app**: `Content Include="Assets\Fonts\*"` copies them next to the exe and
    `FontFamily="ms-appx:///Assets/Fonts/X.ttf#Family Name, Fallback"` loads them. Proven with a deliberately different file
    (a bold copy rendered bold, a missing file fell back to Consolas). When testing font loading, use a file that looks different
    from the installed font, otherwise the system copy hides a failure. Fira Code's advance is 0.6 em (Consolas 0.55): the hex
    layout in `ApplyHexLayout` uses 0.6.
20. **Never put a whole file into one TextBlock** (and never animate key-driven scrolling): layout cost grows with the file and every
    scroll step pays it. Use a virtualized list of lines (`ItemsRepeater` + `ElementPrepared`, see `MainWindow.ViewerText.cs`) and
    `ChangeView(..., disableAnimation: true)`. Measure with `FILEMASTER_BENCH_SCROLL`.
21. `Span` clashes with `Microsoft.UI.Xaml.Documents.Span`: the token type is called `CodeSpan`. Colour runs must not be split
    inside an operator, otherwise Fira Code ligatures (`=>`, `!=`) break: adjacent same-kind spans are merged and punctuation stays
    in plain runs.
22. Stopping `FileMaster.exe` before a build also closes a copy the user may have open; relaunch it afterwards.
23. **Control theme resource overrides must go in the window's `Grid.Resources` (MainWindow.xaml), not in `App.xaml`.** The
    `ScrollBar*` brushes/doubles had no effect at application level but work from the Grid (like the `ListViewItemBackground*`
    selection colours). The names are listed in WinUI's `generic.xaml` (NuGet cache, `...windowsappsdk.winui\<ver>\lib\native\Microsoft.UI\Themes`).
    To look at scrollbars in a screenshot you need real mouse input (`mouse_event` move/wheel); `Cursor.Position` alone does not
    trigger hover. Use `FILEMASTER_BENCH_GRID` (it keeps the lists on screen; `FILEMASTER_BENCH_OPEN` opens the viewer at ~3.3 s).
24. The user does not want the MSI rebuilt after every change: only run `installer\build-installer.ps1` when asked.
14. Regenerate the icon with `pwsh -NoProfile -File tools\make-icon.ps1` (writes `Assets\FileMaster.ico` and `.png`).

## Conventions
* Match the surrounding code: concise comments only where the *why* is not obvious, `async` for I/O, never block the UI thread.
* File listing/preview/icon work runs on background threads with cancellation tokens; UI objects are created on the UI thread.
* Do not add a confirmation to Recycle Bin deletes; do add toasts for outcomes, not status-bar text.

## Test data used during development
`D:\Share-Root\PF` (31 large 1080p mp4s, local NTFS) and the Downloads folder (mixed: PDF, xlsx, mp4, jpg, wav, zip).
A 327 MB test copy (`fm-seektest.mp4`, a copy of one of the PF videos) was made in Downloads for the seek tests and has
since been moved to the Recycle Bin. The `FILEMASTER_BENCH_VISUAL/REOPEN/FULLSCREEN` modes need *some* local video path, so
copy any 5-15 minute video to an SSD folder if you want to rerun them.

25. Scrollbars overlay the scroll content, so lists/grids/text viewer reserve room on the right (ListView Padding=0,0,12,0, PreviewGrid 14, viewer text margin) and the bar never covers content. Real-key test: keybd_event works when the app is the foreground window (click it first).

26. Pane separators are PaneSplitter (own Grid subclass, WinUI has no GridSplitter): columns 1 and 3 of the pane grid; drag = live resize, Ctrl+Left/Right moves the left one, Alt+Left/Right the right one (24 px, Shift 96). Star widths are only relative, so all pane columns are rewritten as pixel-valued stars on every move.

27. Navigation beats previews: PreviewAsync debounces 90 ms while selection changes arrive faster than 160 ms apart (key repeat), cancels the stale build, and applies a finished preview via a Low-priority dispatcher callback so queued key presses are always handled first and a preview that became stale is dropped before it touches the UI.

28. Double preview renders had two causes: the programmatic SelectedIndex change raising SelectionChanged after SetIndex had already scheduled the preview (now ignored when SelectedIndex == _index), and the folder toolbar toggling changing the preview host height, which the resize timer treated as a resize (now compares the render size, _builtPx).

29. PDF viewer is continuous (MainWindow.Pdf.cs): virtualized ItemsRepeater of pages (StackLayout), each page rendered when it appears (25 ms grace so fast scrolls cost nothing) and released when it leaves; zoom = page width factor (rebuilds the list), resize re-fits after 200 ms. FILEMASTER_BENCH_HOLD=<ms> keeps the OPEN bench alive that long so real keys can be sent. List/GridView item transitions are disabled (ItemContainerTransitions empty): WinUI's default entrance/reposition animations come from the control template.

30. Keyboard shortcuts only work while focus is inside Root. Clicking a separator, the preview or empty space dropped the focus (so , j, k silently did nothing): a handledEventsToo PointerReleased handler + the Activated event give the focus back to the file list (except for the view-mode dropdown).

31. A focused ScrollViewer (or a click on non-focusable viewer chrome) swallows CharacterReceived, which silently disabled q/n/f/m and the video 0-9 jump. The viewer ScrollViewers are not tab stops, the file list gets the focus when the viewer opens and after every click (also in viewer mode), and 0-9 for video is additionally read from the key-down event (Number0-9 / NumberPad0-9).

32. Replacing the list rows (every NavigateAsync) dropped the keyboard focus, so the second press of . (and any key after a reload) was lost. NavigateAsync now re-focuses the file list at Low priority once the new rows exist.

33. Focus watchdog (120 ms timer in MainWindow ctor): if no element has the focus in Normal/Viewer mode the file list gets it back, so a focus loss can never disable the shortcuts (seen with . presses after list reloads).

34. WebView2 gotchas (MainWindow.Html.cs): it never finishes initialising while `Collapsed` (set Visible before `EnsureCoreWebView2Async`); `HideHtml()` bumps the render token, so take the token *after* calling `HideGrid()`; set `WEBVIEW2_USER_DATA_FOLDER` before creating it (default is next to the exe). To check visually, launch `FileMaster.exe <folder>` (first item is previewed) and screenshot after ~5 s; do not send keys to the machine without the app focused.

35. Viewer zoom for rendered HTML/Markdown is CSS zoom (`documentElement.style.zoom` through ExecuteScriptAsync, 10 % steps, 25-500 %), because the XAML WebView2 has no ZoomFactor; it resets per opened file. Ctrl+plus/minus/0 come from `OnPreviewKeyDown` (no character is produced with Ctrl held): VK 187/107/191 zoom in, 189/109 out.

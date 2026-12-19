# Architecture

Single WinUI 3 project. `MainWindow` is one `partial class` split by concern. Since 2026-12-19 it mirrors the macOS version
(github.com/cembaylam/FileMaster: keymap, command set, look); the Windows-only parts (LibVLC player, Office/archive previews,
preview grid, MSI) are kept.

## Stack
* .NET 9 (`net9.0-windows10.0.22621.0`), WinUI 3 via `Microsoft.WindowsAppSDK 1.8.*`
* Unpackaged, self-contained (`WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`), `win-x64` only
* `LibVLCSharp.WinUI 3.10.2` + `VideoLAN.LibVLC.Windows 3.0.24` (native libvlc copied to `libvlc\win-x64`, ~106 MB)
* `SharpCompress 0.50.7` for archive listings (note: 0.50 renamed the entry points to `ArchiveFactory.OpenArchive` /
  `ReaderFactory.OpenReader`). Office preview uses `System.IO.Compression` + `System.Xml`. No other NuGet packages.

## Layout

```
FileMaster.csproj          project, package references, ApplicationIcon
Assets\FileMaster.ico/.png app icon: the macOS icon, made by tools\make-icon.py from the Mac repo's Resources/AppIcon.icns
Assets\Fonts\              bundled Fira Code Regular + NOTICE.txt (copied to the output / MSI as Content)
tools\make-icon.py         python -I tools\make-icon.py <AppIcon.icns>: crops the Apple padding, writes the 512 px png + multi-size ico
                           (tools\make-icon.ps1 drew the old blue icon and is obsolete)
installer\                 WiX 5 MSI project (FileMaster.Installer.wixproj, Package.wxs, build-installer.ps1), see docs\INSTALLER.md
artifacts\                 generated: publish\ output and FileMaster-<version>-x64.msi
app.manifest               PerMonitorV2 DPI, long paths
App.xaml(.cs)              application, XamlControlsResources, Fm* theme colours, crash log (%LOCALAPPDATA%\FileMaster\crash.log)
MainWindow.xaml            all UI: title bar with tabs, 3 columns, filter header, which-key, prompt, picker, command bar,
                           status line, viewer overlay, toast
MainWindow.xaml.cs         state, listing cache, navigation, in-place list edits, folder-watcher refresh, git, history, tabs
MainWindow.Keys.cs         key -> token -> KeyEngine -> Perform(KeyAction); viewer keys; FILEMASTER_SCRIPT test driver
MainWindow.Chrome.cs       title bar + tabs, command bar chips, status line, filter header, which-key, settings dialog
MainWindow.Rows.cs         row painting (name colour, gold match, git letter, info columns, cursor) in ContainerContentChanging
MainWindow.Picker.cs       picker (static fuzzy-filtered or live rows, gold highlights, footer path) + one-line prompt
MainWindow.Find.cs         find / filter / go to / name, content and global search / z jump / bookmarks
MainWindow.Ops.cs          selection, visual mode, yank/paste (background tasks), remove, create, rename, link, copy paths
MainWindow.Overlays.cs     help, info, tasks and open-with pickers
MainWindow.Startup.cs      dispatch of the FILEMASTER_BENCH_* modes
Keys/                      KeyAction (yazi command parser), KeyEngine (trie), KeyToken (key -> "<C-x>" token),
                           DefaultKeymap (the macOS keymap), KeymapConfig (~\.config\filemaster\keymap.toml)
Palette.cs, PickerItem.cs  macOS system colours / key-chip tints; picker row model
Models/RangeCollection     ObservableCollection with ReplaceAll (one Reset, containers are recycled)
Services/Prefs             %LOCALAPPDATA%\FileMaster\state.json: view options, last folder, column ratio, bookmarks, frecency
Services/TaskCenter        background operations list (w) with cancel
Services/FolderWatcher     FileSystemWatcher on the shown folders, 150 ms coalesced
Services/GitStatus         `git status --porcelain -z` per repository -> marks per folder
Services/OpenWith          SHAssocEnumHandlers / IAssocHandler.Invoke, SHOpenWithDialog
Services/Search/           FileIndex (Search Everywhere), Matcher (Rider-style tiers), Fuzzy, Walker (parallel subtree walk),
                           ContentSearch (built-in parallel grep, optional ripgrep), DirLister (FindFirstFileExW)
MainWindow.Preview.cs      right-pane preview + preview cache + neighbour prefetch + instant placeholder + hex fallback
MainWindow.PreviewGrid.cs  folder/archive preview as an Explorer-style grid: 7 view modes, View dropdown, lazy thumbnails
Services/ThumbService      Explorer thumbnails/large icons via IShellItemImageFactory, 4 in parallel, cancellable
Services/HexDump           hex-editor style dump used for binary / unknown files (8 or 16 bytes per row)
Services/SyntaxHighlighter dependency-free tokenizer -> CodeSpan list (generic C-like/script, XML/HTML, CSS, key-value, Markdown)
MainWindow.Syntax.cs       CodeSpan -> coloured Runs, VS Code Light+/Dark+ brushes by theme
MainWindow.ViewerText.cs   virtualized line view (ItemsRepeater) for text/code/hex in the Space viewer + instant scrolling
Services/AppSettings       %LOCALAPPDATA%\FileMaster\settings.json (preview view mode)
MainWindow.Viewer.cs       full-screen viewer for image / PDF / text / Office, viewer key mapping
MainWindow.Video.cs        LibVLC player: init, play, seek, volume, progress bar, scrubbing
MainWindow.Fullscreen.cs   immersive fullscreen chrome + auto-hiding progress bar
MainWindow.Toast.cs        toast bubbles
MainWindow.Bench.cs        developer benchmark modes (preview/viewer/seek, ops self-test)
MainWindow.VisualBench.cs  developer on-screen tests (seek latency by screen capture, reopen, fullscreen)
Models/FileEntry.cs        FileEntry, FileKind(+classification by extension), Fmt (size/duration formatting)
Services/DirectoryService  async listing, drive list, sorts (natural/alphabetical/modified/created/extension/size, dirs first)
Services/FileOps           copy/move (overwrite, progress, cancel), delete (Recycle Bin via SHFileOperation), link, unique names
Services/IconService       shell icons via SHGetFileInfo -> WriteableBitmap, cache
Services/MediaLoader       bitmap/PDF page/thumbnail/text-head loading
Services/OfficePreview     docx/xlsx/pptx/odf text extraction
Services/ArchivePreview    archive listing as a folder tree (zip/7z/rar/tar/tar.gz/...) via SharpCompress, nothing is extracted
```

## Core state (`MainWindow.xaml.cs`)
* `_cwd` (null = "This PC" drive list), `_all` (full listing), `_view` (`RangeCollection`, the middle column after the
  filter; one instance for the window's life), `_index` cursor, `_filters` (per folder), `_showHidden`, `_sortBy/_sortReverse/
  _dirsFirst`, `_linemode`.
* `_mode`: `Normal, Prompt, Picker, Confirm, Viewer`. Visual mode is `_visual` (anchor, set/unset, marks before).
* `_marks` (paths, may span folders), `_yanked` (paths + cut), `_lastSelected`, `_back/_forward`, `_tabs/_tab`.
* **Listing cache**: the 48 most recent folders stay in memory, sorted for the current options (re-sorted on demand when sort
  options change, dropped when the hidden setting changes). Entering a cached folder is ~11 ms on 5,000 items.
* **Live updates**: `FolderWatcher` watches the current and parent folder; a change re-lists that folder off the UI thread
  and merges the difference into `_all`/`_view` (changed entries are swapped, keeping their icon).
* `NavigateAsync(path, selectPath, record)` → `ListAsync` (cache or disk) → history/tab/frecency → `ApplyFilter` →
  `LoadParentAsync` → watcher, git refresh, icons.
* `SetIndex` clamps, scrolls, repaints the old and new cursor rows, updates the status and schedules the preview only when the
  cursor item changed. **The cursor is painted, not ListView selection** (`SelectionMode=None`): setting `SelectedIndex` on
  a 5,000-item list cost 15–45 ms.
* `RemoveEntries` / `AddEntries` / `InsertEntries` edit `_all` and `_view` in place for delete/rename/create/paste.

## Keyboard routing (`MainWindow.Keys.cs`, `Keys/`)
Every key becomes a token: `PreviewKeyDown` produces tokens for special keys and Ctrl/Alt combinations (`KeyToken.FromKeyDown`,
letters via the layout with `MapVirtualKey`), `CharacterReceived` produces printable characters (layout independent; AltGr
characters arrive here). `KeyEngine.Feed(token)` walks the binding trie: Action → `Perform(KeyAction)`, Pending → which-key
after 300 ms, Cancelled/Unbound. The prompt and picker text boxes handle their own keys. The viewer has a fixed keymap
(`ViewerToken`), with our own repeat timer for media seeking.

## Picker (`MainWindow.Picker.cs`)
`OpenPicker(PickerSpec)`: either fixed `Items` (fuzzy-filtered here with `Matcher`, highlights from `Matcher.Positions`) or a
live `Query` callback that fills rows with `SetPickerItems` (name search, content search with a 200 ms debounce, Search
Everywhere off the UI thread with stale results dropped). Rows are painted in `ContainerContentChanging`; icons load lazily.

## Rows (`MainWindow.Rows.cs`)
`OnRowContentChanging` paints each realized row: name colour (folder blue, link cyan, executable green), gold match runs for
the filter / find query, git letter, info columns. Info columns are chosen by width (linemode first, then size, modified,
attributes, while the name keeps 220 px). The column TextBlocks are reused between paints.

## Preview pipeline (`MainWindow.Preview.cs`)
`SchedulePreview` (cancels the previous) -> `PreviewAsync` -> cache hit? show instantly : 20 ms debounce -> `GetPreviewAsync`
-> `BuildPreviewAsync` by `FileKind` -> `Show`. Results are `PreviewData(Text, Image, Caption, InfoDetail, Thumb)`, cached
(48 entries, key = path|mtime|size). After showing, `PrefetchAsync` warms the cache for items +1, -1, +2 (images/text/other).
Image decode width = pane width x DPI scale (not full size). PDF page 0 rendered at the same width.

## Viewer (`MainWindow.Viewer.cs`)
`OpenViewerAsync(entry)` -> `ResetViewerContent` -> per kind: image (`ViewerScroll` + zoom), PDF (`Windows.Data.Pdf`, page
rendered on demand, `_pageToken` guards stale renders), text/Office (`ViewerText`), video/audio (`PlayVideoAsync`).
Actions go through `VAct` + `Perform`. **The viewer overlay is hidden with Opacity 0 + `IsHitTestVisible=false`, never
`Collapsed`** (see lessons). `n`/`p` step to the next/previous non-directory file.

## Video (`MainWindow.Video.cs`)
* LibVLC is created lazily on first use inside `VideoView.Initialized` (needs the swap-chain options) with options:
  `--no-video-title-show --no-osd --file-caching=100 --input-fast-seek` (+ optional `FILEMASTER_VLC_EXTRA`).
* One `MediaPlayer` reused for all files. `Seek(seconds)` accumulates from the last target when presses are < 400 ms apart,
  accelerates up to 8x on repeats. `SeekToPercent`, `TogglePause`, `AdjustVolume`, `ToggleMute`.
* Progress bar = `SeekTrack/SeekFill/SeekThumb` in the viewer footer, updated every 100 ms by `_clockTimer`; pointer
  events (press/move/release with capture) implement click and drag scrubbing.
* `MainWindow.Fullscreen.cs`: in fullscreen + video the header and hints collapse, the footer floats over the bottom of the
  video (dark theme, translucent), starts hidden; `FlashSeekBar` shows it instantly and fades it out after ~1.1 s.

## Toast (`MainWindow.Toast.cs`)
`Notify(ToastKind, title, detail?)`. One `Border` at the top centre, solid brush per kind, `ThemeShadow` with Translation Z = 8
for a small drop shadow, `Opacity` toggled with no transitions, dismissed by a `DispatcherQueueTimer`.

## Icons (`IconService`)
`ApplyAsync(entries, ct)` iterates entries, extracts the icon off the UI thread (`SHGetFileInfo` -> `GetIconInfo` ->
`GetDIBits`, premultiplied BGRA), builds a `WriteableBitmap` on the UI thread, caches per key (extension / per-file for exe etc.).
`FileEntry.Icon` raises `PropertyChanged`; the list template shows a glyph until it is set.

## HTML / Markdown preview
`PreviewData.HtmlPath` (html file, loaded by file URL) or `HtmlText` (markdown rendered by `Services/MarkdownHtml`, built off the UI thread in `BuildPreviewAsync`).
`MainWindow.Html.cs` owns the lazily created WebView2; `HideGrid`/`ShowItems` call `HideHtml()`, so every other preview kind hides it and cancels a pending render (token).

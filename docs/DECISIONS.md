# Decisions

Each entry: what we decided, and **why**, so a future session does not re-litigate it.

## Core rule: every action must be blazing fast

This is the **main rule of the whole app** (stated by the user) and it outranks features and polish. Concretely:
* Never block the UI thread on disk, archive, decode or network work; do it on a background thread with a cancellation token.
* Show something immediately and refine afterwards (placeholder glyph then real icon, cached preview then fresh one).
* Cache and prefetch what the user will probably need next (previews, neighbours, icons by extension).
* Edit in place instead of reloading (file operations), never re-read what is already in memory.
* Bound the worst case (preview reads 16 KB of text, archives list at most 50,000 entries, big compressed archives are skipped,
  image/PDF previews decode at pane size) so no file can make a keypress feel slow.
* **Measure, do not guess**: use the built-in test modes (docs/DEVELOPMENT.md) and put numbers in docs/BENCHMARKS.md.
  A new feature is not done until its slowest realistic case has been timed. Judge speed in Release builds only.
* Targets: key press to visible result under ~50 ms for navigation and cached previews, under ~150 ms for a first
  (uncached) preview, video seek to picture under ~80 ms, startup to a usable list as fast as measured in BENCHMARKS.md.

## macOS parity (2026-12-19)

The user had a macOS version built (github.com/cembaylam/FileMaster, Swift/AppKit), likes it more, and asked to bring this
version to its level "with all features", with the same icon. Asked once, the user chose: **adopt the macOS keymap** and
**match the macOS look**. The macOS repo is the reference from now on; Windows-only strengths stay. These rows supersede the
older ones they contradict (marked *superseded* below).

| Decision | Why |
|---|---|
| **Same app icon as macOS** (terracotta squircle, cream folder, chevron), extracted from the Mac repo's `Resources/AppIcon.icns` by `tools\make-icon.py` | User request. The Apple icon grid's transparent margin is cropped (2 % kept) so the icon is not tiny on Windows. |
| **macOS keymap** (yazi-style, `Keys/DefaultKeymap.cs`), ⌘ → Ctrl/Alt; where a macOS ⌃ key means something else on Windows, the Windows meaning wins (Ctrl+C copy, Ctrl+F search, Ctrl+W close tab) | User choice. Changes old habits: `h` is now Help (parent is `←`/Backspace), `f` is Filter (`F11` maximizes), `/` is Find, `c` copies (was `y`), `w` lists tasks, `n`/`p` step files only in the viewer (`j`/`k` too). |
| **Key engine with sequences + which-key + keymap.toml** (same format and command vocabulary as yazi / the Mac app; `prepend_keymap` / `append_keymap` / `keymap`) | Parity, and lets the user rebind without a rebuild. `<D-x>` from a Mac config is read as `<C-x>`. |
| **macOS look**: graphite title bar holding the tabs, edge-to-edge columns split by 1 px lines (ratio parent 1 : current 4 : preview 3, persisted), command bar with tinted key chips, status line with a mode pill (NOR / VIS / V-UNS / VIEW), filter header with chip and count, Rider-style picker with gold match highlights, which-key popup; Mica removed | User choice. The title bar is drawn by us (`ExtendsContentIntoTitleBar`, drag area = the path title) so tabs can live in it; caption buttons stay Windows'. Colours: macOS system colours (`Palette.cs`) in light and dark. |
| **Cursor painted by us, not ListView selection** (`SelectionMode=None`, row grid background) | Setting `SelectedIndex` on a 5,000-item list cost 15–45 ms per jump; painting costs ~0. Same model as the Mac list. |
| **Rows 26 px, name colour by kind** (folder blue, link cyan, executable green, hidden dimmed), info columns coloured by value (size buckets, age buckets, attribute letters), git letter | macOS FileListView. Windows has no Unix permissions, so the "permissions" column shows 5 attribute letters `[d/l] r h s a` (+ compressed/offline) in Cascadia Mono (Fira Code would ligature `---`). Owner is read lazily off the UI thread. |
| **Help, info, tasks, open-with, bookmarks, jump and every search are pickers** (one component) | macOS design: one fast, searchable list instead of dialogs. Help rows run their command. |
| **Search Everywhere = in-memory index** (`Services/Search/FileIndex`, port of the Mac FileIndex): profile (AppData skipped) + cloud folders + Start menu + the top-level folders outside the profile the user visits (from frecency, e.g. `C:\Projeler`); cached in `%LOCALAPPDATA%\FileMaster\file-index.bin`, live-updated by watchers, rebuilt if older than 1 h when the search opens | Windows Search/Everything are not guaranteed; the index builds in ~90 ms here and queries in ≤2 ms. Query runs off the UI thread; stale results are dropped. |
| **Content search uses the built-in parallel grep by default**, ripgrep only if chosen | Measured 5–10x faster than rg on this machine (rg was 200 ms per query on the project) and skips bin/obj without a .gitignore. |
| **Listing cache (48 folders) + FolderWatcher** | Going back to a folder is ~11 ms on 5,000 items; external changes appear without reloading. Replaces "navigation always re-reads from disk". |
| **Paste is a background task** (TaskCenter, `w` lists and cancels), conflicts get `name (2)` (`P` overwrites); paste uses the yanked register unless the Windows clipboard changed since (then the clipboard's files, e.g. from Explorer) | macOS behaviour; also closes the "no progress / not cancellable" gap. Quitting while tasks run asks first. |
| **`f` in any viewer = full screen with only the content** (title bar, command bar and status line hidden too); first `Esc` leaves full screen | macOS ADR-020. Supersedes "`f` maximizes". |
| Session state in `%LOCALAPPDATA%\FileMaster\state.json` (`Services/Prefs`): view options, last folder (restored at start), column ratio, preview text size, bookmarks, frecency; the old `settings.json` view mode is migrated | macOS Prefs. Saves are coalesced (400 ms) and atomic. |
| Settings dialog (`Ctrl+,`) for the few switches (hidden, folders first, git markers, command bar, restore last folder, sort, info column) | macOS has a settings window; keys are configured in keymap.toml. |
| Windows keeps: LibVLC player (plus macOS frame step `,` `.` and speed `[` `]` `=`), Office / archive / hex previews, the Explorer-style preview grid (`Ctrl+Shift+1..7`), MSI | These are Windows strengths the user did not ask to drop. |

## Product

| Decision | Why |
|---|---|
| Yazi-like layout: left = parent folder, middle = current folder, right = preview | The user's explicit spec. |
| Everything keyboard-driven | Explicit requirement. Vim-style keys (`hjkl`, `gg`, `G`, `/`, `y x p d`). |
| **Space** opens the full viewer; the right pane previews automatically | Right pane is always a lightweight preview of the selection (Yazi behaviour). Space opens the big viewer (image zoom, PDF pages, video playback). Video is *not* auto-played in the right pane. |
| No external viewers/players | Explicit requirement: built-in PDF/image viewer and built-in video player. (`o` still opens a file in its default app on request.) |
| Windows 11 + decent hardware only | Explicit: lets us use newest APIs, no compatibility code, faster app. |
| *Superseded 2026-12-19 (macOS look, own title bar with tabs).* Native Windows look, **standard title bar** | The first version used a custom title bar; the user wanted the standard one. Path is shown in a bar under the title bar and the folder name is in the window title. |

## Distribution

| Decision | Why |
|---|---|
| **MSI installer built with WiX 5.0.2** (SDK/NuGet reference, `installer\`), per-machine, `C:\Program Files\FileMaster` | User asked for an MSI. WiX is the standard MSI toolset. Pinned to 5.0.2 because newer majors change the licence terms. Project-scoped so nothing is installed globally. |
| Self-contained publish (`win-x64`, **ReadyToRun**, no pdb) is what gets packaged | The target PC needs no .NET / Windows App SDK. ReadyToRun was first skipped, then enabled after measuring a ~57 ms startup gain (core rule: speed). |
| No licence page, Start-menu shortcut only (no desktop shortcut), Windows 11 22H2+ launch condition | Simple, minimal wizard; the app only supports Windows 11. The build is read from the registry (`CurrentBuildNumber`) because MSI's `WindowsBuild` reports 9600 on Windows 10/11. |
| Version lives in `FileMaster.csproj` `<Version>`; fixed `UpgradeCode`; `MajorUpgrade` | Bump the version, rebuild, and the new MSI upgrades the old install. See docs/INSTALLER.md. |
| MSI is unsigned for now | No code-signing certificate yet; users will see "Unknown publisher". |

## Look and feel

| Decision | Why |
|---|---|
| *Superseded 2026-12-19 (painted cursor, macOS colours).* **Selected row = solid accent-blue fill** (light `#C7DCFA`, dark `#1F4C86`; hover/pressed variants), same for the parent pane, shown even when the pane is not focused | The default selection is a faint grey that was hard to see (user request: "nicer visible color"). Implemented by overriding the `ListViewItemBackgroundSelected*` theme resources in `MainWindow.xaml` (`Grid.Resources` -> `ThemeDictionaries`). |
| *Superseded 2026-12-19 (26 px rows like macOS).* **Bigger fonts** (later refined to crisp whole-pixel Segoe UI sizes, see the next rows): list rows 34 px (was 30) with 22 px icons | User request ("a little bigger font"). Row height is also used for the page size in `PageSize()` (34). |
| Flat app icon (see Behaviour table) | User request. |
| **Crisp text: static "Segoe UI" (not the default "Segoe UI Variable"), whole-pixel sizes, full-contrast opaque text colours, Consolas for monospace** | User complaint: "fonts look a little blurry, they should be crystal clear". Measured on screen at 100% scale (`FILEMASTER_BENCH_FONTS`): the thin variable font and fractional sizes (15.5, 13.5, 14.5) looked washed out; hinted Segoe UI at whole sizes is clearly sharper, Consolas is sharper than Cascadia Mono. WinUI 3 has **no** text-rendering switch (no TextOptions/hinting/ClearType), so font, size and contrast are the only levers. Implemented in `App.xaml` (`ContentControlThemeFontFamily` override, implicit `TextBlock` style, `TextFillColor*Brush` overrides: light `#000000`/`#454545`, dark `#FFFFFF`/`#CCCCCC`). Sizes: file names 16, path bar 16 semibold, grid names 13-15, secondary text 14, captions/hints 13, mono 14. Never use fractional font sizes. |
| **Syntax colouring in the preview pane and the Space viewer** for C#, JS/TS/JSX/TSX, Java/Kotlin, C/C++, Go, Rust, Python, shell, PowerShell, SQL, batch, JSON, XML/XAML/csproj/props/svg/config, HTML (embedded `<script>` as JS and `<style>` as CSS), CSS/SCSS/LESS, YAML/INI/TOML/properties and Markdown. VS Code "Light+" / "Dark+" colours picked from the current theme | User request. Own dependency-free tokenizer (`Services/SyntaxHighlighter.cs`), one linear pass, run off the UI thread; spans cover the whole text (checked by `FILEMASTER_BENCH_SYNTAX`). Tokenizing is ~0-1 ms, building the runs 1-32 ms. Bounds: the pane colours its 16 KB / 300 lines, the viewer colours files up to 300,000 characters (bigger ones stay plain so they open instantly). Plain `.txt/.log/.csv` are not coloured. Operator ligatures stay intact because plain text between tokens is one run. |
| **The Space viewer shows text, code and hex line by line in a virtualized `ItemsRepeater`**, and every scroll is instant (no animation, accumulated target while keys repeat); `Ctrl+C` copies the whole text | User report: arrow keys were "very sluggish" in the 256 KB hex view, "for all types of content of course". One huge `TextBlock` re-laid-out the whole file on every scroll step and each press started a glide animation. Now ~1.6 ms per Down press on 16,000 hex lines, ~2 ms on 250 KB of coloured code, ~1.6 ms on a 1.9 MB file (46,000 lines); PageDown 4-10 ms. Cost: no mouse text selection in the viewer (hence Ctrl+C copy-all). Lines are capped at 3,000 characters (`…`). Images/PDF/pan/zoom scroll instantly too. |
| *Superseded 2026-12-19 (`f` = full screen in every viewer, `F11` maximizes).* **`f` maximizes the window and the next `f` restores it, in the file lists and in every viewer (text, code, hex, image, PDF); only a playing video goes fullscreen with `f`** | User request (first outside the viewer, then "also in preview mode for text files, images etc."). Fullscreen video hides all chrome, so it is the one place where fullscreen makes sense. |
| Nicer scrollbars | Custom `ScrollBar` style/template in `MainWindow.xaml` Grid.Resources: plain 10 px rail, rounded thumb, no arrow buttons, no idle/hover expand animation, so the width is **constant** (measured identical idle/hover/later). Only the thumb colour reacts to hover/press. The default template's `Double`/`String` resources (ScrollBarSize etc.) are ignored, hence the custom template. |
| **No stand-in icons while a preview loads**: the preview pane is cleared the moment the selection changes and the real preview appears when ready; in the thumbnail grid the large views show nothing until the real thumbnail arrives (no blown-up small icon that is swapped a moment later); small/list/details views still use the small shell icons | User request ("it will feel better"). Replaces the earlier instant icon+name placeholder. Archive entries (no file behind them) keep their extension icon. Thumbnail views also skip the small-icon loading pass. |
| **Fira Code (Regular) for code / text / script previews, the Space viewer text and the hex view**, bundled with the app (`Assets\Fonts\FiraCode-Regular.ttf` + `NOTICE.txt`) and referenced as `ms-appx:///Assets/Fonts/FiraCode-Regular.ttf#Fira Code, Consolas` (`CodeFont` resource in `App.xaml`) | User likes Fira Code, especially for code, text files and scripts, and asked for it to be installed with the MSI if not already on the PC. Bundling beats installing a system font: no admin/system change, no clash with an installed copy, identical on every PC; Consolas is the fallback if the file is missing (verified). Ligatures (`=>` `!=` `->` `>=` `<=` `==`) are on. Measured vs Consolas on screen: Fira Code Regular 14 matches the weight of the Segoe UI lists; sizes: code/text preview 14, viewer text 15, hex 16 max. Licence: SIL OFL 1.1, file shipped unmodified with its metadata + notice. Copied from the user's own installed copy, nothing downloaded. |
| **The hex view uses the soft secondary text colour** (`#454545` light, `#CCCCCC` dark) and adapts to the pane: 16 bytes per row when it fits at 13+ px, 8 bytes per row in narrow panes, size 12-16 | User: "hex view font looks too bold, not compatible with the rest of the view". Consolas 20 in pure black was far heavier than the Segoe UI lists; compared on screen (`FILEMASTER_BENCH_FONTS`) and chose lighter font + grey + smaller size. |
| **Live resize**: panes and content follow the window while it is dragged (star columns, `Uniform` scaling, hex font/layout re-fit at once); 150 ms after the resize stops, previews built for the old pane size (images, PDF page, video frame) are rebuilt sharp at the new size and the preview cache is cleared. Minimum window size 900x520, pane minimum widths 140 / 260 / 220 | User request ("when the app window is resized, the preview window and other panes should be resized in real time"). Verified with `FILEMASTER_BENCH_RESIZE` (the image source changes after each settle; pane sizes follow within 120 ms). |
| **Folder and archive previews are an Explorer-style icon grid** with real thumbnails (`IShellItemImageFactory`, same as Explorer, folders show a peek of their contents) and a **View dropdown** (Extra large, Large = default, Medium, Small, List, Details, Tiles); `Ctrl+Shift+1..7` select the views; the choice is saved in `%LOCALAPPDATA%\FileMaster\settings.json` | User request ("like Windows Explorer large icons view as default, with a dropdown at the top"). Archives show their top-level entries (extension icons, no thumbnails). Bounds for speed: 500 items read, shown 120 / 250 / 400 / 500 depending on the view; thumbnails load 4 at a time in the background and are cancelled when the selection moves; small icons appear first. 170 items: grid on screen 84 ms after selection, all 170 large thumbnails 875 ms. |
| **The preview updates immediately when the selection changes**: the pane is cleared in the same frame, then the real preview (or the cached one, shown synchronously) takes over | User request. The old preview never lingers while a new one is built. A 15 ms debounce only delays the *work*, not the display. (First version showed an icon+name placeholder; removed on request, see "No stand-in icons".) |
| **Unknown / binary files show a hex-editor dump** (offset, 16 bytes in hex, decoded text): first 4 KB in the pane, first 256 KB in the Space viewer; used when there is no text, no known viewer and no real Windows thumbnail (a generic icon does not count) | User request. Also the fallback for cab/iso and legacy .doc/.xls/.ppt without a thumbnail. |
| **Right arrow / `l` on a file does nothing** (on a folder it enters it); Enter opens, Space previews | User request. |
| **Video preview fills the pane** with a real frame at the pane's size (`ThumbService.GetAsync`, up to 1600 px, aspect ratio kept, centred), a play badge on top, and resolution / duration / size as the caption | User request (the old 512 px thumbnail in a small info panel looked tiny). Builds in 8-65 ms. Audio files keep the info panel. |
| **Hex view uses a large font**: in the pane the largest whole-pixel Consolas size (14-20) whose 80-column rows still fit the pane width, 18 px in the Space viewer | User request ("larger font for hex views"). |
| **Images in the Space viewer are centred** (horizontally and vertically), fitted to the window; PDF pages are centred horizontally, width-fitted (max 1100 px) | User request ("when an image is in preview, center window/screen"). The right-pane preview was already centred; the viewer hugged the left edge. Re-fits on window resize. |

## Technology

| Decision | Why |
|---|---|
| **C# + WinUI 3** (Windows App SDK 1.8, .NET 9, unpackaged, self-contained, x64) | Most reliable way to get an Explorer-level native look. Rust + WinUI 3 was considered first but WinUI 3 has no official Rust support; the user chose C# for reliability. A Rust DLL can still be added later for heavy work (e.g. an NTFS MFT index) if profiling ever demands it. |
| *Superseded 2026-12-19 (flat macOS colours).* Window backdrop: Mica | Native Windows 11 look. |
| Keys: `PreviewKeyDown` for special keys + `CharacterReceived` for printable keys | Layout independent. The user has a Turkish keyboard: virtual-key codes for `/ . ? ,` differ per layout, characters do not. |
| Directory listing with `EnumerationOptions` on a background thread, `StrCmpLogicalW` natural sort, dirs first | Fast (about 0 ms for 170 entries) and sorts like Explorer. |
| Icons: Windows shell icons via `SHGetFileInfo` per extension, cached | Real Explorer icons. `.exe .lnk .ico .url .scr .msi` and drives get per-file icons. A glyph placeholder shows until the icon loads. |
| Video/audio: **LibVLC (LibVLCSharp.WinUI)**, not Windows MediaPlayer | The Windows `MediaPlayer` finished seeks in 6-200 ms but the picture took **85-380 ms** to change on screen (measured by screen capture). LibVLC with `--input-fast-seek` and `--file-caching=100` gets **~50-80 ms**. It also plays far more formats. Cost: ~106 MB of native files next to the exe. |
| PDF: `Windows.Data.Pdf` (built in to Windows) | No dependency, fast. |
| Word/Excel/PowerPoint/OpenDocument preview: own zip+XML text extraction (`OfficePreview`) | No Office install needed, very fast, no COM. Shows text (Excel as an aligned grid). Legacy `.doc/.xls/.ppt` only show a shell thumbnail. Hosting Windows' COM preview handlers was rejected as too complex (HWND airspace in WinUI 3). |
| Text preview reads only the first 16 KB (viewer: 2 MB) | Speed. Binary detection via NUL bytes / BOM. |
| **Archive contents preview** (zip, 7z, rar, tar, tar.gz/tgz/xz/bz2, gz, jar, apk, nupkg, vsix, whl) with **SharpCompress 0.50** | User request. Pure managed, lists without extracting: indented folder tree, folders first, folder sizes, totals; 44-69 ms. cab/iso fall back to a thumbnail; encrypted-header archives show a "password protected" message. Bounds: 50,000 entries, compressed tars over 300 MB skipped. Enter still opens an archive in its default program (e.g. 7-Zip). |
| Release/installer builds are published with **ReadyToRun** | Startup 378 -> 321 ms (see BENCHMARKS). Runtime tuning knobs gave nothing; the rest is WinUI start-up. |

## Behaviour

| Decision | Why |
|---|---|
| **Enter (and double-click) on a file opens it with its default program** (`ShellExecute`); on a folder it opens the folder. `l`/Right still open folders and the built-in viewer for files; Space is the viewer too | User request. Matches Explorer. Failures (no program, access denied) show an error toast. `o` does the same as Enter. |
| **Ctrl+C / Ctrl+X / Ctrl+V** work like `c` / `x` / `p` (macOS keymap since 2026-12-19; Ctrl+A selects all); copy and cut also put the files on the **Windows clipboard** (`DataPackage.SetStorageItems`), paste reads the Windows clipboard first and falls back to the in-app one; pasting with nothing copied shows a "Nothing to paste" toast | User report: "I copy a file and then paste, nothing happens" (they pressed Ctrl+C/Ctrl+V, which did nothing, and an empty paste was silent). Interop with Explorer comes for free. After a cut-paste the Windows clipboard is cleared because the source files are gone. |
| `d` / `Delete` -> Recycle Bin **immediately, no confirmation** | Recoverable, so no prompt (user request). |
| `D` / `Shift+Delete` -> permanent delete **asks first** (`y`, Enter or Delete confirms) | Not recoverable. |
| Recycle Bin move uses `SHFileOperation` with `FOF_NOERRORUI` (all shell UI off), not `Microsoft.VisualBasic.FileIO` | The VB call let the shell show a modal **"File In Use"** dialog. Now a locked file gives an error toast ("The file is open in another program") and nothing blocks. |
| After a delete attempt, **all attempted items are unmarked**, including the ones that failed | Otherwise a failed item stayed marked and the next delete silently targeted it again while the cursor was elsewhere (user-reported bug). |
| PDFs are opened with `FileShare.Delete` via a stream, not `StorageFile` | The `StorageFile` load kept a handle that blocked deleting a previewed PDF. Delete also runs `GC.Collect()` first to drop any handle our own previews still hold. |
| App icon generated from code (`tools\make-icon.ps1` -> `Assets\FileMaster.ico/.png`) | **Flat** (solid colours only, no gradient/gloss/shadow; the user asked for flat after seeing a glossy first version): Windows-11 style blue squircle tile with a white folder showing the three Miller columns (current column highlighted). Reproducible, no binary design tool needed. Embedded as `ApplicationIcon` and also set at runtime with `AppWindow.SetIcon` (title bar / taskbar). |
| Outcomes (deleted, pasted, renamed, errors...) are shown as **toast bubbles** near the top, not in the status bar | User request. Solid colour per kind (green success, blue info, amber warning, red error), white text, **small drop shadow**, **no fade/slide animation**, auto-dismiss (2.6 s, errors 5 s). Questions that need an answer still use the bottom bar. |
| File operations edit the list **in place** (delete/rename/create/paste), no re-listing | User complained that both panes refreshed after a delete. In-place edit: 0 folder re-reads, scroll kept, no icon reload. `F5` / `Ctrl+R` / hidden-toggle still do a full reload. |
| Video seek step 10 s (Shift 30 s, Ctrl 60 s, Ctrl+Shift 5 min); holding the key scrubs and accelerates up to 8x | "Seeking should be faster". We run our own key repeat (110 ms) so there is no OS keyboard-repeat delay. |
| `0`-`9` in the video viewer jump to 0%-90% | User request (YouTube-style). In image/PDF viewers `0` still resets zoom. |
| Video progress bar (click/drag to seek, elapsed/total time) | User request. |
| **Fullscreen video shows only the picture**; the progress bar appears instantly on seek/digits/Space/mouse move and fades out quickly (~1.1 s + 0.22 s) | User request. Volume/mute show as a toast in fullscreen. |
| Safe Release-only judging of performance | Early "still slow" reports were caused by Debug builds. Always test Release. |

## HTML / Markdown preview
* In the preview pane `.html/.htm` are rendered and `.md/.markdown` are converted (Markdig, raw HTML disabled) and rendered, instead of showing source. The Space viewer renders them too (its own WebView2, scripts enabled there so j/k/PageUp/PageDown/g/G can drive scrolling via ExecuteScriptAsync; markdown stays inert because raw HTML is disabled).
* One WebView2 for the whole session, created on the first such file and then only navigated/hidden (Collapsed in the preview pane is fine; it must be Visible while initialising). Scripts are disabled, no context menu/devtools, `IsHitTestVisible=false` so keys stay on the file list. Data folder: `%LOCALAPPDATA%\FileMaster\webview2`.

## Things deliberately NOT done
* No custom title bar, no animations on toasts.
* No MediaPlayerElement / Windows media stack anymore (removed when LibVLC was adopted).
* No Office/COM automation.

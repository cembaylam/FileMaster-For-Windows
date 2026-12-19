# Roadmap

## Done
* Project, three-pane Miller layout, Mica, standard title bar, shell icons
* Navigation (vim keys, history, tabs, goto), sorting, live filter, hidden files, marks
* Copy/cut/paste (unique names, recursive), rename, create, Recycle Bin / permanent delete, copy path, open with default app
* Toast notifications; in-place list edits for file operations
* Previews: rendered HTML and Markdown (WebView2, scripts off), folders, text/code, images, PDF (first page), Office (docx/xlsx/pptx/odf as text), video/audio (thumbnail + info), other (thumbnail)
* Viewers: image zoom/pan, PDF paging/zoom, text, video/audio with LibVLC, next/previous file
* Video: fast seeking, hold-to-scrub, 0-9 percent jumps, progress bar with click/drag, immersive fullscreen with auto-hiding bar
* Self-test/benchmark modes (see DEVELOPMENT.md)
* MSI installer (WiX 5, per-machine, Start-menu shortcut, in-place upgrades), built and verified by extraction
* Enter / double-click opens files with their default program; archive contents preview (zip/7z/rar/tar/...)
* Startup measured (~320 ms with ReadyToRun) and the "every action blazing fast" rule recorded
* Syntax colouring (many languages) in the preview and viewer; virtualized instant-scrolling text/code/hex viewer; `f` maximize;
  no stand-in icons while previews load
* Explorer-style folder/archive preview grid with 7 view modes and real thumbnails; instant preview updates; hex view for
  binary files; right arrow does nothing on files; crisp fonts (static Segoe UI, whole-pixel sizes, full-contrast text)

* **macOS parity (2026-12-19)**: macOS icon, keymap (key engine, which-key, keymap.toml), look (title-bar tabs, command bar,
  status line with mode pill, filter header, picker), visual mode, find, filter header, name / content / global search
  (in-memory index), `z` frecency, bookmarks, info / tasks / help / open-with pickers, background paste with cancel, overwrite
  paste, symlink, copy-path variants, linemodes and coloured info columns, git markers, listing cache + folder watcher, session
  restore, settings, frame step and speed in the player, full screen in every viewer
* Real MSI install verified on this PC (2026-12-19), launch-condition bug fixed

## Known gaps / limitations
* Office previews are text only; legacy `.doc/.xls/.ppt` only show a thumbnail. Excel dates appear as serial numbers; only the first sheet.
* Only the first PDF page in the preview pane; the viewer pages through all of them (no text search/selection).
* No subtitles / audio-track controls yet (speed and frame step are done).
* No archive browsing/extraction (listing only), no shell context menu, no drag and drop, no undo, no bulk rename.
* **Speed audit still to do** (core rule): time a 100k-file folder listing, a 1 GB xlsx/large docx preview, large copy/paste (no
  progress or cancel), parent-pane re-read on every navigation, startup (~320 ms, mostly WinUI), RAR listing.
* Paste progress counts top-level items only (a single huge folder shows 0/1 until done).
* Live filter on a 5,000-item folder is 50–65 ms per keystroke (ListView reset + realization); a custom-drawn list (as on
  macOS) would be faster.
* Search Everywhere only adds folders outside the profile once they have been visited (frecency); there is no UI to add roots.
* Owner lookups and the attribute column are Windows stand-ins for the Mac's owner / Unix permissions.
* Not verified on screen yet (WebView2 and the video surface do not appear in the in-app screenshots): dark theme of the new
  chrome, the open-with list for Store apps.
* Marks are global paths; there is no UI listing marked items from other folders.
* Single window; tabs only keep a path (+selection), not filter or sort.
* Syntax colouring: heuristic tokenizer, not a full parser (no semantic colours, nested/interpolated C# strings, regex literals or
  multi-line template-literal expressions can be coloured imperfectly); files over 300,000 characters stay plain in the viewer;
  the viewer has no mouse text selection (Ctrl+C copies everything), no search inside the viewer yet.
* Preview grid: archive entries show only the top level (no drilling into folders inside an archive), no keyboard scrolling of
  the grid (mouse wheel only), no Explorer "Content" view, folder/archive grids are capped (see BENCHMARKS) and thumbnails at
  extra-large size use the most memory. The hex view is read-only, 4 KB in the pane and 256 KB in the viewer.
* `--file-caching=100` may stutter on slow network shares.
* Settings cover view options only; seek steps, toast timing and cache sizes are hard-coded.
* Test/benchmark code lives in the shipping assembly (inert without env vars).

## Ideas, roughly in priority order
1. Keep in step with the macOS repo (check its CHANGELOG for new features).
2. **Bulk rename** for marked files.
3. **Installer follow-ups** (the MSI itself is done, see docs/INSTALLER.md): run a real install/uninstall cycle once, sign the MSI and
   exe, optional desktop shortcut, "Open with FileMaster" / folder context-menu entry, file associations, ReadyToRun for faster
   startup, per-user (no-admin) variant, auto-update.
4. **Archive browsing** (open zip/7z like a folder, extract selected entries). Listing in the preview/viewer is done.
5. **Subtitles + audio-track** controls in the video viewer.
6. Shell context menu on a key (`IContextMenu`) and drag and drop with Explorer.
8. NTFS MFT/USN index for instant search (optional Rust DLL if C# is not enough).
9. Custom-drawn file list for faster filtering of huge folders.
10. Cleanup: move the bench modes into a separate `#if BENCH` or tool project.

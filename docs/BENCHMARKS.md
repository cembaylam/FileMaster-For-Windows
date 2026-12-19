# Benchmarks

Machine: Windows 11, 2560x1440 display, local NVMe/SSD. All numbers are **Release** builds.

## Preview / viewer / listing (engine, no UI)  — `FILEMASTER_BENCH`
| Operation | Time |
|---|---|
| Image preview (decode at pane width) | 7-70 ms |
| PDF page-1 preview | 30-115 ms |
| Excel preview (text extraction) | 10-40 ms |
| Text / folder preview | ~0 ms |
| Video/audio info + thumbnail | 10-80 ms |
| Open image in viewer (full decode) | 6-27 ms |
| Open PDF in viewer (page rendered at 1650 px) | 80-125 ms |
| List 172 entries | ~0 ms |
Previews are cached (48) and neighbours prefetched, so moving with `j`/`k` usually shows the next preview instantly.

## Video seek latency (what the user sees) — `FILEMASTER_BENCH_VISUAL`
Time from setting the position until the picture on screen changes (screen capture, 1080p H.264 ~3.4 Mbps, 12-min file on SSD).

| Player / settings | Playing | Paused |
|---|---|---|
| Windows `MediaPlayer` (previous) | 144-379 ms | 85-341 ms |
| LibVLC, defaults + fast-seek | 165-198 ms | 49-67 ms |
| LibVLC, fast-seek + `--file-caching=100` (**shipped**) | **48-79 ms** | **49-66 ms** |
| LibVLC, fast-seek, `--file-caching=30` + clock options | 55-80 ms | 48-67 ms |
Fast-seek off (`FILEMASTER_VLC_FASTSEEK=0`): 122-265 ms playing, 63-214 ms paused.

For reference the Windows player's own `SeekCompleted` event fired in 6-250 ms even on a 3-hour/741 MB file, i.e. the engine was
fast but the picture lagged.

Known test artifact: one of six seeks per series reports "no visible change" for every player (a nearly static scene hits
the change threshold); it is a limitation of the pixel-diff test, not of the player.

## In-place file operations — `FILEMASTER_BENCH_OPS`
Delete of one item: 42 ms; folder re-reads during delete/create/rename/paste: **0**; resulting list equals a fresh disk read.

## Space viewer scrolling — `FILEMASTER_BENCH_SCROLL`
Time per key press including a forced layout (Release, virtualized lines):

| Content | Down | PageDown |
|---|---|---|
| Hex view, 256 KB (16,386 lines) | 1.6 ms avg, 3.7 ms worst | 4.5 ms |
| Coloured C#, 244 KB (5,999 lines) | 2.2 ms avg, 9.8 ms worst | 10 ms |
| Plain C#, 1.9 MB (46,072 lines) | 1.6 ms avg, 4.5 ms worst | 4.3 ms |
Opening the viewer on these takes about 50-150 ms (300 ms of the logged value is a fixed wait). The previous single-TextBlock viewer
re-laid-out the whole file per step and animated every scroll, which is what felt sluggish.

## Syntax colouring — `FILEMASTER_BENCH_SYNTAX`
16 sample files (C#, XAML/XML, HTML+JS+CSS, CSS, JS, JSON, Python, SQL, PowerShell, YAML, INI, Markdown): spans cover the text with no
gaps in all of them; tokenizing 0-1 ms (up to 28 KB), building the coloured runs 1-32 ms for a whole file, 1-23 ms for the 16 KB the
preview pane colours.

## Folder preview grid — `FILEMASTER_BENCH_GRID`
Downloads folder (170 entries: folders, images, PDFs, Excel, videos, archives), Release build:

| Step | Time |
|---|---|
| Selection change -> grid with icons on screen | **84 ms** |
| All 170 Large (96 px) thumbnails loaded | **875 ms** (4 in parallel, cancelled when the selection moves) |
| Instant placeholder (replaces the old preview) | same frame as the key press (no I/O) |
| Video preview (full-pane frame) | 8-65 ms (first 1.mp4 65 ms, then 8-10 ms) |
Item caps keep memory and time bounded: 120 (extra large), 250 (large), 400 (medium/tiles), 500 (small/list/details).

## Archive listing — `FILEMASTER_BENCH_ARCHIVE`
Time to list (no extraction), including the file open:

| Archive | Time |
|---|---|
| zip, 5 files / 3 folders | 46 ms |
| 7z, tar, tar.gz, tgz, tar.xz, single .gz | 52-69 ms |
| password-protected 7z (headers encrypted) | 44 ms, shows "password protected" |
| real 92 MB zip with 61 photos | 55 ms |
Worst-case bounds: at most 50,000 entries are read; compressed tar/gz/xz/bz2 over 300 MB are not listed (they would have to be
fully decompressed); the preview pane shows the first 400 lines. RAR is supported by the library but untested (no sample).

## macOS-port interactions — `FILEMASTER_BENCH_KEYS=C:\Windows\System32` (5,274 items, Release, 2026-12-19)

Time from the action to the next rendered frame (so ~16.7 ms is "next frame").

| Action | Time |
|---|---|
| Enter the folder, first visit / again from the listing cache | 69 ms / **11 ms** |
| `j` (move cursor, repaint 2 rows, status) | median **16.7 ms**, p95 22 ms |
| `Ctrl+D` half page | median 32 ms |
| Live filter keystroke over 5,274 items | 50–65 ms (was ~100 ms before container recycling, reused column TextBlocks and no duplicate repaint; ~15 ms when the result is tiny) |
| Which-key popup | 28 ms |
| Help picker (291 bindings) open / query | 41 ms / 35 ms |
| Info picker | 40–60 ms (folder size arrives later, off-thread) |
| Search Everywhere, 23,386 indexed items: query itself / to frame | ≤3 ms / 5–50 ms |

Search engine (`Services/Search`, measured by its own bench, 32 threads):
* Index of profile + `C:\Projeler` (23,390 entries): build 82–89 ms, cache 1.2 MB (save 5 ms, load 0.3 ms); query ≤1 ms per
  keystroke. Scale test over all of C:\ and D:\ (2.55 M entries): build 13–17 s, cache load 45 ms, worst keystroke 38 ms.
  Live changes visible after 309–337 ms (300 ms coalescing).
* Walker on `C:\Projeler` (65,846 hits): first batch 5 ms, all 210–230 ms; cancel 14 ms.
* Content search on the project: built-in 25–36 ms (first hit 0.8 ms) vs ripgrep ~200 ms; whole `C:\Projeler` miss 153 ms vs 1,616 ms.

## Startup — `FILEMASTER_BENCH_STARTUP=1`
Process start to the first folder listing on screen (Downloads, 7-8 runs).

| Build | Median (warm) | Range |
|---|---|---|
| Release build output (JIT) | **378 ms** | 355-456 ms |
| Published with ReadyToRun (**used by the installer**) | **~316-321 ms** | 307-359 ms |
| ReadyToRun + `TieredPGO=0` / `TC_QuickJitForLoops` | no gain (316 / 323 ms) | |
The remaining ~300 ms is mostly WinUI / Windows App SDK start-up (window + XAML), not FileMaster code. Ideas if this must go
lower: show the window before the first listing completes (already async), a splash-less lazy init of the right pane, or
trimming XAML; none tried yet.

## App size
`libvlc` native files: 106 MB in the output folder (VideoLAN.LibVLC.Windows package is 441 MB in the NuGet cache).
Working set at start in the folder view: ~150-175 MB.

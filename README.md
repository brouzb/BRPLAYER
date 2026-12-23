# BRPLAYER

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-0A84FF?style=flat-square)](https://github.com/brouzb/BRPLAYER/releases/latest)
[![Release](https://img.shields.io/github/v/release/brouzb/BRPLAYER?style=flat-square&color=30D158)](https://github.com/brouzb/BRPLAYER/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-FFD60A?style=flat-square)](LICENSE)

A fast, offline, Apple-inspired dark video & audio course player for **Windows 10 & Windows 11**, engineered for long educational courses (hundreds of lessons, multi-hour videos, mixed horizontal/vertical recordings, and full Persian/RTL support).

<!-- SCREENSHOT_START -->
![BRPLAYER Main Interface](assets/screenshot-main-v5.jpg)
<!-- SCREENSHOT_END -->

## Download (Windows 10 / 11 x64)

Download the latest ready-to-use release from the **[Releases Page](https://github.com/brouzb/BRPLAYER/releases/latest)**:

| Package | Recommended For | Notes |
| :--- | :--- | :--- |
| **`BRPLAYER-v*-win-x64-Setup.exe`** | Most users | Per-user Windows installer (no Admin needed), Start Menu & Desktop shortcuts, clean uninstall |
| **`BRPLAYER-v*-win-x64-Portable.zip`** | USB / No-install | Extract anywhere and run `BRPLAYER.exe` directly |

> **First-run Windows SmartScreen note:** Because releases are not code-signed yet, Windows may display an *"Unknown publisher"* prompt on first launch — click **More info → Run anyway**.

## Key Features

- **Smart Drag & Drop, Episode Reordering & Denoised Speech-to-Text:** Drop any folder, single file, or multi-file group onto the stage to create a new course with an instant pre-selected naming dialog (press Enter to confirm); drop files or folders directly onto **Episodes** to append them to the end of the active course. Drag episodes to reorder them (persisted in SQLite & portable Memory snapshots, protected from FolderSync), and automatically use denoised audio (RNNoise / FFT) for Speech-to-Text when Noise Reduction is enabled.

- **Always-on-Top Pin & In-App Course Rename:** Pin BRPLAYER above your IDE or notes with the top-bar pin button, and right-click any course card to rename its display title inside BRPLAYER without modifying folders on disk.

- **Zero-Dependency Live Audio Enhancer (RNNoise, Voice EQ & Pitch):** Built purely on `libmpv` filters — includes one-click **Noise Reduction** (RNNoise `arnndn` with automatic `afftdn` fallback), **Voice Softener / EQ** presets (*Warm / Soften* & *Clear Speech*), and speed-preserving **Voice Pitch Shift** (`-4.0` to `+4.0` semitones), saved per course and accessible via both the **EQ** popover and right-clicking the stage.

- **Audio-Only Live Subtitles & Size Control (Aa):** Synchronized live subtitle overlay on audio courses (RTL/LTR aware), dedicated **Aa** subtitle size slider (60%–180% for both video and audio), clear CC vs. Copy badges on courses and lessons, and non-intrusive **Smart Auto-Subtitles**.

- **Smart Highlight Export & NLE-Grade Trimming:** Defaults to Whole Course combined export and automatically recommends **Smart Per-Lesson Batch Export** with clear warnings when highlights are long or heavy. Highlights Reel clips feature physical gaps, neighbor dimming, inward trim brackets, and live +/- second callouts.

- **Dedicated Stop & Full-Width Sidebar Tabs:** Stop playback anytime to unload the active course and reset episodes, highlights, notes, and transcripts to a clean idle state (preserving saved resume points), with full-width **Episodes**, **Notes**, and **Transcript** tabs.
- **Smart Dual Timeline:** Automatically shows a Whole-Course progress bar for multi-file courses (displaying course-wide Highlights, Skips, and Comment icons) and hides it on single-file courses.
- **Timestamped Comments / Notes:** Add notes at any second (auto-pauses while writing, resumes on save). Hover comment bubbles on the seekbar to preview the first line; click to read/edit without interrupting playback and click **Play** inside the note only when you want to jump.
- **Interactive Highlights & Skips:** Mark gold Highlights and red Skip ranges in any window state, resize edges live with handles, and delete safely with a 1-second Press-and-Hold + 8-second **Undo** banner. Skips stay active by default with a temporary bypass toggle.
- **Course Highlights Reel & Lightweight Export:** Review all highlighted clips across an entire course side-by-side in a dedicated `HL Reel` seekbar with scrubbing and live trimming, and export the whole course's highlights into a single lightweight **MP4 (720p)** or **MP3** file (normalizes vertical/horizontal & mixed formats at low CPU priority and low RAM).
- **Portable Cross-Laptop Sync:** Saves all highlights, skips, and notes in SQLite *and* automatically writes a portable `BRPLAYER_Annotations.json` (using relative paths) inside each course folder so moving a course to another PC restores everything automatically.
- **Offline Speech-to-Text & Live Subtitles (Transcript):** Transcribe single lessons or full courses offline (Persian & English) with optional Auto-Transcribe look-ahead, instant spoken-text search, one-click clean text copy for AI (or right-click timestamped copy), and `.srt` / `.txt` export.

## Keyboard Shortcuts (English & Persian Layouts)
| Key | Action |
| :--- | :--- |
| `Space` | Play / Pause |
| `Left` / `Right` | Seek -5s / +5s |
| `Ctrl + Left` / `Ctrl + Right` | Previous / Next Lesson |
| `F` / `D` | Frame Step Forward / Backward |
| `C` / `X` / `Z` | Speed +0.1x / -0.1x / Reset 1.0x (saved per course) |
| `[` / `]` | Previous / Next Embedded Chapter Bookmark |
| `F11` / Double-click | Safe Above-Taskbar Fullscreen |

## Build from Source
Place the following Windows x64 binaries inside `src\BRPLAYER\Native\` (excluded from Git):
- `libmpv-2.dll` (playback engine)
- `ffprobe.exe` (fast background duration & chapter probing)
- `ffmpeg.exe` (optional, required for **Export All** MP4/MP3 compilation)
- `Native\Models\en.tzf` / `fa.tzf` (optional, for offline English & Persian Speech-to-Text)

```powershell
dotnet publish src\BRPLAYER\BRPLAYER.csproj -c Release -r win-x64 --self-contained true -o App
```

## License
Distributed under the [MIT License](LICENSE).








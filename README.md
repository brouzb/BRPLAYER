# BRPLAYER

A fast, offline, Apple-inspired dark video & audio course player for **Windows 10 & Windows 11**, engineered for long educational courses (hundreds of lessons, multi-hour videos, mixed horizontal/vertical recordings, and full Persian/RTL support).

## Key Features
- **Smart Dual Timeline:** Automatically shows a Whole-Course progress bar for multi-file courses (displaying course-wide Highlights, Skips, and Comment icons) and hides it on single-file courses.
- **Timestamped Comments / Notes:** Add notes at any second (auto-pauses while writing, resumes on save). Hover comment bubbles on the seekbar to preview the first line; click to read/edit without interrupting playback and click **Play** inside the note only when you want to jump.
- **Interactive Highlights & Skips:** Mark gold Highlights and red Skip ranges in any window state, resize edges live with handles, and delete safely with a 1-second Press-and-Hold + 8-second **Undo** banner. Skips remain active by default with a clear temporary bypass toggle.
- **Course Highlights Reel & Lightweight Export:** Review all highlighted clips across an entire course side-by-side in a dedicated `HL Reel` seekbar with scrubbing and live trimming, and export the whole course's highlights into a single lightweight **MP4 (720p)** or **MP3** file (normalizes vertical/horizontal & mixed formats at low CPU priority and low RAM).
- **Portable Cross-Laptop Sync:** Saves all highlights, skips, and notes in SQLite *and* automatically writes a portable `BRPLAYER_Annotations.json` (using relative paths) inside each course folder so moving a course to another PC restores everything automatically.
- **Reliable Shortcuts (English & Persian keyboard layouts):**
  - `Space`: Play / Pause
  - `F` / `D`: Frame Step Forward / Backward
  - `C` / `X` / `Z`: Speed +0.1x / -0.1x / Reset 1.0x (saved per course)
  - `Left` / `Right`: Seek -5s / +5s (`Ctrl + Left/Right`: Prev/Next Lesson)
  - `[` / `]`: Prev / Next Embedded Chapter Bookmark
  - `F11` / Double-click: Safe Above-Taskbar Fullscreen

## Native Dependencies (for Building from Source)
Place the following Windows x64 binaries inside `src\BRPLAYER\Native\` (excluded from Git):
- `libmpv-2.dll` (playback engine)
- `ffprobe.exe` (fast background duration & chapter probing)
- `ffmpeg.exe` (optional, required for **Export All** MP4/MP3 compilation)

## Build & Publish (Windows x64 Self-Contained)
```powershell
dotnet publish src\BRPLAYER\BRPLAYER.csproj -c Release -r win-x64 --self-contained true -o App
```

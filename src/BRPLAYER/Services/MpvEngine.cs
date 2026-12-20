using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

/// <summary>
/// Thread-safe, deadlock-free libmpv controller:
/// - Throttles time-pos updates (~5Hz) so WPF UI stays smooth at 60fps
/// - Reads embedded chapters (bookmarks) and Persian Vazirmatn subtitles
/// - Tears down libmpv cleanly off the UI thread with a strict timeout so closing never leaves a zombie process
/// </summary>
public sealed class MpvEngine : IDisposable
{
    private const ulong PropTimePos = 1;
    private const ulong PropDuration = 2;
    private const ulong PropPause = 3;
    private const ulong PropIdleActive = 4;
    private const ulong PropChapterList = 5;

    private readonly object _sync = new();
    private IntPtr _handle = IntPtr.Zero;
    private Thread? _eventThread;
    private volatile bool _disposed;
    private volatile bool _isIdle = true;
    private volatile bool _isPaused = true;
    private double _pendingStartSeconds;
    private string? _currentFilePath;
    private AudioBoostMode _boostMode = AudioBoostMode.Auto;
    private long _lastPosEmitMs;
    private double _lastEmittedPos = -10.0;

    public bool IsInitialized => _handle != IntPtr.Zero;
    public bool IsPaused => _isPaused;
    public bool IsIdle => _isIdle;
    public string? CurrentFilePath => _currentFilePath;
    public AudioBoostMode BoostMode => _boostMode;

    public event Action<double>? PositionChanged;
    public event Action<double>? DurationChanged;
    public event Action<bool>? PauseStateChanged;
    public event Action? MediaLoaded;
    public event Action<bool>? MediaEnded; // true = natural EOF, false = stopped/error
    public event Action<IReadOnlyList<MediaTrackInfo>>? TracksUpdated;
    public event Action<string>? MediaFileLoaded;
    private string? _liveSubtitlePath;
    public event Action<IReadOnlyList<ChapterInfo>>? ChaptersUpdated;
    public event Action<string>? ErrorOccurred;

    public void Initialize(IntPtr videoWindowHandle, bool headless = false, bool startEventLoop = true)
    {
        lock (_sync)
        {
            if (_handle != IntPtr.Zero || _disposed) return;

            IntPtr ctx = MpvNative.mpv_create();
            if (ctx == IntPtr.Zero)
                throw new InvalidOperationException("Failed to create libmpv instance.");

            if (headless)
            {
                MpvNative.SetOptionString(ctx, "vo", "null");
                MpvNative.SetOptionString(ctx, "ao", "null");
            }
            else
            {
                if (videoWindowHandle != IntPtr.Zero)
                    MpvNative.SetOptionInt64(ctx, "wid", videoWindowHandle.ToInt64());

                MpvNative.SetOptionString(ctx, "vo", "gpu");
                MpvNative.SetOptionString(ctx, "hwdec", "auto-safe");
                MpvNative.SetOptionString(ctx, "keep-open", "no");
                MpvNative.SetOptionString(ctx, "osc", "no");
                MpvNative.SetOptionString(ctx, "osd-level", "0");
                MpvNative.SetOptionString(ctx, "input-default-bindings", "no");
                MpvNative.SetOptionString(ctx, "input-vo-keyboard", "no");
                MpvNative.SetOptionString(ctx, "background", "#141416");
            }

            MpvNative.SetOptionString(ctx, "idle", "yes");
            MpvNative.SetOptionString(ctx, "config", "no");
            MpvNative.SetOptionString(ctx, "terminal", "no");
            MpvNative.SetOptionString(ctx, "volume-max", "250");
            MpvNative.SetOptionString(ctx, "audio-pitch-correction", "yes");
            MpvNative.SetOptionString(ctx, "hr-seek", "yes");
            MpvNative.SetOptionString(ctx, "hr-seek-framedrop", "yes");
            MpvNative.SetOptionString(ctx, "force-window", "no");

            SubtitleConfigService.ApplyStartupOptions(ctx);

            int initCode = MpvNative.mpv_initialize(ctx);
            if (initCode < 0)
            {
                string err = MpvNative.GetErrorText(initCode);
                MpvNative.mpv_terminate_destroy(ctx);
                throw new InvalidOperationException($"libmpv initialization failed: {err}");
            }

            _handle = ctx;

            MpvNative.ObserveProperty(_handle, PropTimePos, "time-pos", MpvFormat.Double);
            MpvNative.ObserveProperty(_handle, PropDuration, "duration", MpvFormat.Double);
            MpvNative.ObserveProperty(_handle, PropPause, "pause", MpvFormat.Flag);
            MpvNative.ObserveProperty(_handle, PropIdleActive, "idle-active", MpvFormat.Flag);
            MpvNative.ObserveProperty(_handle, PropChapterList, "chapter-list", MpvFormat.None);

            AudioBoostProfile.Apply(_handle, _boostMode);

            if (!headless || startEventLoop)
            {
                _eventThread = new Thread(EventLoop)
                {
                    IsBackground = true,
                    Name = "BRPLAYER-MpvEvents"
                };
                _eventThread.Start();
            }
        }
    }

    public void LoadMedia(string filePath, double startPositionSeconds = 0.0, bool autoPlay = true)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            ErrorOccurred?.Invoke($"File not found: {filePath}");
            return;
        }

        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            _currentFilePath = filePath;
            _pendingStartSeconds = Math.Max(0.0, startPositionSeconds);
            _lastPosEmitMs = 0;

            MpvNative.SetFlag(_handle, "pause", !autoPlay);
            _isPaused = !autoPlay;
            _isIdle = false;

            _liveSubtitlePath = null;
            int res = MpvNative.Command(_handle, "loadfile", filePath, "replace");
            if (res < 0)
                ErrorOccurred?.Invoke($"Could not load file: {MpvNative.GetErrorText(res)}");
        }
    }

    public void Play() => SetPaused(false);
    public void Pause() => SetPaused(true);
    public void TogglePlayPause() => SetPaused(!_isPaused);

    public void SetPaused(bool paused)
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            _lastPosEmitMs = 0;
            MpvNative.SetFlag(_handle, "pause", paused);
            _isPaused = paused;
        }
    }

    public (bool Success, string Error) SeekAbsolute(double seconds)
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed)
                return (false, "Playback engine is not initialized.");

            double clamped = Math.Max(0.0, seconds);
            string secText = clamped.ToString("0.###", CultureInfo.InvariantCulture);
            _lastPosEmitMs = 0;

            int res = MpvNative.Command(_handle, "seek", secText, "absolute+exact");
            if (res >= 0) return (true, string.Empty);

            int propRes = MpvNative.SetDouble(_handle, "time-pos", clamped);
            if (propRes >= 0) return (true, string.Empty);

            int fallbackRes = MpvNative.Command(_handle, "seek", secText, "absolute");
            if (fallbackRes >= 0) return (true, string.Empty);

            return (false, MpvNative.GetErrorText(res));
        }
    }

    public (bool Success, string Error) SeekRelative(double deltaSeconds)
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed)
                return (false, "Playback engine is not initialized.");

            _lastPosEmitMs = 0;
            string deltaText = deltaSeconds.ToString("0.###", CultureInfo.InvariantCulture);
            int res = MpvNative.Command(_handle, "seek", deltaText, "relative+exact");
            if (res >= 0) return (true, string.Empty);

            int fallbackRes = MpvNative.Command(_handle, "seek", deltaText, "relative");
            return fallbackRes >= 0 ? (true, string.Empty) : (false, MpvNative.GetErrorText(res));
        }
    }

    public (bool Success, string Error) StepFrameForward()
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed)
                return (false, "Playback engine is not initialized.");

            _lastPosEmitMs = 0;
            int res = MpvNative.Command(_handle, "frame-step");
            if (res >= 0)
            {
                _isPaused = true;
                return (true, string.Empty);
            }
            return (false, MpvNative.GetErrorText(res));
        }
    }

    public (bool Success, string Error) StepFrameBackward()
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed)
                return (false, "Playback engine is not initialized.");

            _lastPosEmitMs = 0;
            int res = MpvNative.Command(_handle, "frame-back-step");
            if (res >= 0)
            {
                _isPaused = true;
                return (true, string.Empty);
            }
            return (false, MpvNative.GetErrorText(res));
        }
    }

    public void SetVolume(double percent)
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            MpvNative.SetDouble(_handle, "volume", Math.Clamp(percent, 0.0, 250.0));
        }
    }

    public void SetSpeed(double speed)
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            MpvNative.SetDouble(_handle, "speed", Math.Clamp(speed, 0.2, 4.0));
        }
    }

    private AudioEnhancerSettings _audioEnhancer = AudioEnhancerSettings.Default;

    public (bool Success, string Graph) SetAudioBoostMode(AudioBoostMode mode)
    {
        lock (_sync)
        {
            _boostMode = mode;
            if (_handle == IntPtr.Zero || _disposed) return (false, string.Empty);
            var (ok, graph, _) = AudioEnhancerProfile.Apply(_handle, _boostMode, _audioEnhancer);
            return (ok, graph);
        }
    }

    public (bool Success, string Graph, bool UsedRnnoise) SetAudioEnhancerSettings(AudioEnhancerSettings settings)
    {
        lock (_sync)
        {
            _audioEnhancer = settings;
            if (_handle == IntPtr.Zero || _disposed) return (false, string.Empty, false);
            return AudioEnhancerProfile.Apply(_handle, _boostMode, _audioEnhancer);
        }
    }

    public void SetSubtitlesVisible(bool visible)
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            MpvNative.SetFlag(_handle, "sub-visibility", visible);
        }
    }

    public void SetSubtitleScale(double scale)
    {
        double clamped = Math.Clamp(scale, 0.5, 2.5);
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            MpvNative.SetPropertyString(_handle, "sub-scale", clamped.ToString("0.00", CultureInfo.InvariantCulture));
        }
    }

    public void SelectSubtitleTrack(long trackId)
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            MpvNative.SetPropertyString(_handle, "sid", trackId <= 0 ? "no" : trackId.ToString(CultureInfo.InvariantCulture));
        }
    }

    public void SelectAudioTrack(long trackId)
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            if (trackId > 0)
                MpvNative.SetPropertyString(_handle, "aid", trackId.ToString(CultureInfo.InvariantCulture));
        }
    }

        public void AddExternalSubtitle(string subtitleFilePath)
    {
        if (string.IsNullOrWhiteSpace(subtitleFilePath) || !File.Exists(subtitleFilePath))
            return;

        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            MpvNative.Command(_handle, "sub-add", subtitleFilePath, "select");
        }
        RefreshTracks();
    }

    public void MarkActiveLiveSubtitlePath(string subtitleFilePath)
    {
        lock (_sync)
        {
            _liveSubtitlePath = subtitleFilePath;
        }
    }

    public void AttachOrReloadLiveSubtitle(string subtitleFilePath, bool ensureVisible = true)
    {
        if (string.IsNullOrWhiteSpace(subtitleFilePath) || !File.Exists(subtitleFilePath))
            return;

        bool addedNew = false;
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            bool sameTrack = !string.IsNullOrEmpty(_liveSubtitlePath) &&
                             string.Equals(_liveSubtitlePath, subtitleFilePath, StringComparison.OrdinalIgnoreCase);

            if (sameTrack)
            {
                if (MpvNative.Command(_handle, "sub-reload") < 0)
                {
                    MpvNative.Command(_handle, "sub-add", subtitleFilePath, "select");
                    addedNew = true;
                }
            }
            else
            {
                MpvNative.Command(_handle, "sub-add", subtitleFilePath, "select");
                _liveSubtitlePath = subtitleFilePath;
                addedNew = true;
            }

            if (ensureVisible && addedNew)
                MpvNative.SetFlag(_handle, "sub-visibility", true);
        }

        if (addedNew) RefreshTracks();
    }

    public double GetCurrentPosition()
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return 0.0;
            return MpvNative.TryGetDouble(_handle, "time-pos", out double pos) ? Math.Max(0.0, pos) : 0.0;
        }
    }

    public double GetCurrentDuration()
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return 0.0;
            return MpvNative.TryGetDouble(_handle, "duration", out double dur) ? Math.Max(0.0, dur) : 0.0;
        }
    }

    public async Task StopAndReleaseFileAsync()
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            _currentFilePath = null;
            _liveSubtitlePath = null;
            _pendingStartSeconds = 0;
            MpvNative.Command(_handle, "stop");
        }

        for (int i = 0; i < 20; i++)
        {
            bool idleNow;
            lock (_sync)
            {
                idleNow = _handle == IntPtr.Zero ||
                          (MpvNative.TryGetFlag(_handle, "idle-active", out bool fl) && fl);
            }
            if (idleNow) break;
            await Task.Delay(50);
        }
        _isIdle = true;
        _isPaused = true;
        ChaptersUpdated?.Invoke(Array.Empty<ChapterInfo>());
    }

    public IReadOnlyList<MediaTrackInfo> RefreshTracks()
    {
        string? json;
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return Array.Empty<MediaTrackInfo>();
            json = MpvNative.GetPropertyString(_handle, "track-list");
        }

        var list = ParseTrackListJson(json);
        TracksUpdated?.Invoke(list);
        return list;
    }

    public IReadOnlyList<ChapterInfo> RefreshChapters()
    {
        string? json;
        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return Array.Empty<ChapterInfo>();
            json = MpvNative.GetPropertyString(_handle, "chapter-list");
        }

        var list = ParseChapterListJson(json);
        ChaptersUpdated?.Invoke(list);
        return list;
    }

    /// <summary>
    /// Deadlock-free teardown: detaches _handle immediately, wakes the event loop,
    /// and destroys libmpv on a bounded background thread so Win32/GPU messages never deadlock UI close.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        IntPtr toDestroy;
        lock (_sync)
        {
            toDestroy = _handle;
            _handle = IntPtr.Zero;
            if (toDestroy != IntPtr.Zero)
            {
                try { MpvNative.Command(toDestroy, "quit"); } catch { }
                try { MpvNative.mpv_wakeup(toDestroy); } catch { }
            }
        }

        try { _eventThread?.Join(500); } catch { }

        if (toDestroy != IntPtr.Zero)
        {
            var destroyTask = Task.Run(() =>
            {
                try { MpvNative.mpv_terminate_destroy(toDestroy); } catch { }
            });
            destroyTask.Wait(TimeSpan.FromMilliseconds(900));
        }
    }

    private void EventLoop()
    {
        while (!_disposed)
        {
            IntPtr h;
            lock (_sync) h = _handle;
            if (h == IntPtr.Zero || _disposed) break;

            IntPtr evPtr = MpvNative.mpv_wait_event(h, 0.2);
            if (_disposed) break;
            if (evPtr == IntPtr.Zero) continue;

            var ev = Marshal.PtrToStructure<MpvEvent>(evPtr);
            switch (ev.EventId)
            {
                case MpvEventId.Shutdown:
                    return;

                case MpvEventId.FileLoaded:
                    HandleFileLoaded();
                    break;

                case MpvEventId.EndFile:
                    if (ev.Data != IntPtr.Zero)
                    {
                        var endData = Marshal.PtrToStructure<MpvEventEndFile>(ev.Data);
                        bool naturalEof = endData.Reason == MpvEndFileReason.Eof;
                        if (endData.Reason == MpvEndFileReason.Error)
                            ErrorOccurred?.Invoke($"Playback error: {MpvNative.GetErrorText(endData.Error)}");
                        MediaEnded?.Invoke(naturalEof);
                    }
                    break;

                case MpvEventId.PropertyChange:
                    if (ev.Data != IntPtr.Zero)
                        HandlePropertyChange(ev.ReplyUserdata, Marshal.PtrToStructure<MpvEventProperty>(ev.Data));
                    break;
            }
        }
    }

    private void HandleFileLoaded()
    {
        if (_disposed) return;
        double seekTarget;
        string? file;
        double loadedDur = 0;

        lock (_sync)
        {
            if (_handle == IntPtr.Zero || _disposed) return;
            seekTarget = _pendingStartSeconds;
            _pendingStartSeconds = 0;
            file = _currentFilePath;
            _lastPosEmitMs = 0;

            if (seekTarget > 0.5)
            {
                string secText = seekTarget.ToString("0.###", CultureInfo.InvariantCulture);
                int sr = MpvNative.Command(_handle, "seek", secText, "absolute+exact");
                if (sr < 0)
                    MpvNative.SetDouble(_handle, "time-pos", seekTarget);
            }

            if (!string.IsNullOrEmpty(file))
                SubtitleConfigService.AttachMatchingExternalSubtitles(_handle, file);
        if (!string.IsNullOrEmpty(file)) MediaFileLoaded?.Invoke(file);

            if (MpvNative.TryGetDouble(_handle, "duration", out double d) && d > 0.01)
                loadedDur = d;
        }

        if (_disposed) return;
        if (loadedDur > 0.01) DurationChanged?.Invoke(loadedDur);
        RefreshTracks();
        RefreshChapters();
        MediaLoaded?.Invoke();
    }

    private void HandlePropertyChange(ulong userdata, MpvEventProperty prop)
    {
        if (_disposed) return;

        if (userdata == PropChapterList)
        {
            RefreshChapters();
            return;
        }

        if (prop.Data == IntPtr.Zero) return;

        switch (userdata)
        {
            case PropTimePos when prop.Format == MpvFormat.Double:
                double pos = Marshal.PtrToStructure<double>(prop.Data);
                long nowMs = Environment.TickCount64;
                if (nowMs - _lastPosEmitMs >= 180 || Math.Abs(pos - _lastEmittedPos) >= 1.5)
                {
                    _lastPosEmitMs = nowMs;
                    _lastEmittedPos = pos;
                    PositionChanged?.Invoke(pos);
                }
                break;

            case PropDuration when prop.Format == MpvFormat.Double:
                DurationChanged?.Invoke(Marshal.PtrToStructure<double>(prop.Data));
                break;

            case PropPause when prop.Format == MpvFormat.Flag:
                bool paused = Marshal.ReadInt32(prop.Data) != 0;
                _isPaused = paused;
                _lastPosEmitMs = 0;
                PauseStateChanged?.Invoke(paused);
                break;

            case PropIdleActive when prop.Format == MpvFormat.Flag:
                _isIdle = Marshal.ReadInt32(prop.Data) != 0;
                break;
        }
    }

    private static List<MediaTrackInfo> ParseTrackListJson(string? json)
    {
        var results = new List<MediaTrackInfo>();
        if (string.IsNullOrWhiteSpace(json)) return results;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return results;

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                string type = el.TryGetProperty("type", out var t) ? (t.GetString() ?? "") : "";
                if (type is not ("sub" or "audio")) continue;

                long id = el.TryGetProperty("id", out var i) ? i.GetInt64() : 0;
                string title = el.TryGetProperty("title", out var ti) ? (ti.GetString() ?? "") : "";
                string lang = el.TryGetProperty("lang", out var l) ? (l.GetString() ?? "") : "";
                bool selected = el.TryGetProperty("selected", out var s) && s.ValueKind == JsonValueKind.True;
                bool external = el.TryGetProperty("external", out var e) && e.ValueKind == JsonValueKind.True;

                results.Add(new MediaTrackInfo(id, type, title, lang, selected, external));
            }
        }
        catch { }

        return results;
    }

    internal static List<ChapterInfo> ParseChapterListJson(string? json)
    {
        var raw = new List<(string Title, double Time)>();
        if (string.IsNullOrWhiteSpace(json)) return new List<ChapterInfo>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return new List<ChapterInfo>();

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (!el.TryGetProperty("time", out var timeEl)) continue;
                if (timeEl.ValueKind != JsonValueKind.Number) continue;

                double t = timeEl.GetDouble();
                if (double.IsNaN(t) || double.IsInfinity(t) || t < 0) t = 0;

                string title = el.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String
                    ? (titleEl.GetString() ?? string.Empty).Trim()
                    : string.Empty;

                raw.Add((title, t));
            }
        }
        catch { }

        raw.Sort((a, b) => a.Time.CompareTo(b.Time));
        var results = new List<ChapterInfo>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
            results.Add(new ChapterInfo(i, raw[i].Title, raw[i].Time));

        return results;
    }
}






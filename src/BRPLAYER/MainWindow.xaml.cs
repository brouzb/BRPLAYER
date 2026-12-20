using System.Windows;
using System.Windows.Threading;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;

namespace BRPLAYER;

public partial class MainWindow : Window
{
    private readonly MemoryStore _memoryStore = new();
    private readonly CourseSidecarStore _sidecarStore = new();
    private readonly PlaylistImportService _importer = new();
    private readonly MediaProbeService _prober = new();
    private readonly SafeDeleteService _deleter = new();
    private readonly FolderSyncService _folderSync = new();
    private readonly MpvEngine _engine = new();
    private readonly MainViewModel _vm = new();
    private readonly DispatcherTimer _autosaveTimer;
    private readonly string[] _startupPaths;

    private IReadOnlyList<MediaTrackInfo> _currentTracks = Array.Empty<MediaTrackInfo>();
    private bool _isDraggingVideoSlider;
    private bool _isDraggingCourseSlider;
    private bool _isSyncingSpeedUi;
    private DateTime _seekGraceUntilUtc = DateTime.MinValue;
    private bool _stateLoaded;
    private bool _isClosingHandled;
    private bool _isFullscreen;
    private bool _sidebarVisible = true;
    private double _volumeBeforeMute = 100.0;
    private WindowState _prevWindowState = WindowState.Normal;
    private readonly CancellationTokenSource _probeCts = new();
    private DragDropHelper? _dragDropHelper;
    private WindowMaximizeHelper? _maximizeHelper;

    public MainWindow() : this(Array.Empty<string>()) { }

    public MainWindow(string[] startupPaths)
    {
        _startupPaths = startupPaths ?? Array.Empty<string>();
        InitializeComponent();
        DataContext = _vm;

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.0) };
        _autosaveTimer.Tick += (_, _) => PersistActiveProgress(forceSnapshot: false);

        WireEngineEvents();
        WireVideoHostEvents();
        WireFolderSyncEvents();

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    public void BringToForegroundAndHandleArgs(string[] paths)
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();

        var valid = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
        if (valid.Length > 0)
            HandleDroppedPaths(valid);
    }

    public void FlushMemoryOnShutdown()
    {
        try
        {
            if (!_stateLoaded) return;
            if (_vm.CurrentItem is not null && _engine.IsInitialized)
            {
                double pos = _engine.GetCurrentPosition();
                double dur = _engine.GetCurrentDuration();
                if (pos > 0 || dur > 0)
                    _vm.CurrentItem.Model.UpdatePosition(pos, dur > 0 ? dur : _vm.CurrentItem.Model.DurationSeconds);
            }
            _sidecarStore.FlushPendingWrites();
            _memoryStore.CheckpointAndFlush(_vm.State);
        }
        catch (Exception ex)
        {
            CrashLogger.LogError("FlushMemoryOnShutdown", ex);
        }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _maximizeHelper = new WindowMaximizeHelper(this, () => _isFullscreen);
        _maximizeHelper.Attach();

        _dragDropHelper = new DragDropHelper(
            this,
            onFilesDropped: HandleDroppedPaths,
            onDragStateChanged: isOver => DropTargetOverlay.Visibility = isOver ? Visibility.Visible : Visibility.Collapsed);
        _dragDropHelper.Attach();

        InitializeKeyboardAndSegmentControllers();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _maximizeHelper?.ClampNormalWindowToWorkArea();
            InitializePlaybackEngineIfReady();

            var loadedState = _memoryStore.LoadState();
            bool anySidecarMerged = false;
            foreach (var pl in loadedState.Playlists)
            {
                if (_sidecarStore.ImportOrMergeSidecar(pl, isFreshImport: false).Changed)
                    anySidecarMerged = true;
            }
            if (anySidecarMerged)
                _memoryStore.SaveFullState(loadedState, forceSnapshot: false);

            _isSyncingSpeedUi = true;
            _vm.LoadFromState(loadedState, _memoryStore.MemoryDirectory);
            InitializeTranscriptController();
            _isSyncingSpeedUi = false;
            _stateLoaded = true;

            ApplySavedEnginePreferences();
            _vm.NotifyMediaPillStates();
            UpdateStageVisualMode();
            _autosaveTimer.Start();

            var validStartup = _startupPaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
            if (validStartup.Length > 0)
            {
                HandleDroppedPaths(validStartup);
            }
            else if (_vm.SelectedPlaylist?.Model.ResumeItem is { } resume)
            {
                var itemVm = _vm.SelectedPlaylist.Items.FirstOrDefault(i => i.Id == resume.Id);
                if (itemVm is not null && itemVm.Model.ExistsOnDisk)
                    PlayMediaItem(_vm.SelectedPlaylist, itemVm, autoPlay: false);
            }

            _ = RunDeferredStartupMaintenanceAsync();
        }
        catch (Exception ex)
        {
            CrashLogger.LogError("MainWindow_Loaded", ex);
            _vm.StatusMessage = $"Startup issue: {ex.Message}";
        }
    }

    private async Task RunDeferredStartupMaintenanceAsync()
    {
        try
        {
            await Task.Delay(500, _probeCts.Token);
            if (_probeCts.IsCancellationRequested || _isClosingHandled) return;

            RefreshFolderWatchersAndSyncAll(showStatusWhenUnchanged: false);
            foreach (var pl in _vm.Playlists.ToList())
            {
                if (_probeCts.IsCancellationRequested) break;
                _ = ProbePlaylistInBackgroundAsync(pl);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            CrashLogger.LogError("DeferredStartupMaintenance", ex);
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isClosingHandled) return;
        _isClosingHandled = true;

        try { Hide(); } catch { }

        _autosaveTimer.Stop();
        try { _activeModelessNoteEditor?.Close(); } catch { }
        DisposeKeyboardAndSegmentControllers();
        try { _probeCts.Cancel(); } catch { }
        try { _dragDropHelper?.Detach(); } catch { }
        try { _maximizeHelper?.Detach(); } catch { }
        try { _folderSync.Dispose(); } catch { }

        FlushMemoryOnShutdown();

        DisposeTranscriptController();
        try { _engine.Dispose(); } catch (Exception ex) { CrashLogger.LogError("EngineDispose", ex); }
        try { _memoryStore.Dispose(); } catch (Exception ex) { CrashLogger.LogError("MemoryStoreDispose", ex); }
        try { _probeCts.Dispose(); } catch { }
    }

    private void InitializePlaybackEngineIfReady()
    {
        if (_engine.IsInitialized || _isClosingHandled) return;
        IntPtr hwnd = VideoHost.VideoHandle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            _engine.Initialize(hwnd);
            ApplySavedEnginePreferences();
            _vm.NotifyMediaPillStates();
        }
        catch (Exception ex)
        {
            CrashLogger.LogError("InitializePlaybackEngine", ex);
            _vm.StatusMessage = $"Engine error: {ex.Message}";
        }
    }

    private void ApplySavedEnginePreferences()
    {
        if (!_engine.IsInitialized) return;
        _engine.SetVolume(_vm.Volume);
        _engine.SetSpeed(_vm.PlaybackSpeed);
        ApplySelectedCourseAudioEnhancerToEngine();
        _engine.SetAudioBoostMode(_vm.BoostMode);
        ApplySelectedCourseAudioEnhancerToEngine();
        _isSyncingSubtitleSizeUi = true;
        _vm.SyncSubtitleScaleFromState();
        _isSyncingSubtitleSizeUi = false;
        _engine.SetSubtitlesVisible(_vm.SubtitlesEnabled);
        _engine.SetSubtitleScale(_vm.SubtitleScale);
    }

    private void WireVideoHostEvents()
    {
        VideoHost.HandleCreated += _ => Dispatcher.BeginInvoke(InitializePlaybackEngineIfReady);
        VideoHost.FilesDropped += paths => Dispatcher.BeginInvoke(() => HandleDroppedPaths(paths));
        VideoHost.VideoSurfaceClicked += () => Dispatcher.BeginInvoke(() =>
        {
            Activate();
            Focus();
            if (_vm.HasActiveMedia) TogglePlayPauseAction();
        });
        VideoHost.VideoSurfaceDoubleClicked += () => Dispatcher.BeginInvoke(() =>
        {
            Activate();
            ToggleFullscreen();
        });
        VideoHost.VideoSurfaceRightClicked += () => Dispatcher.BeginInvoke(OpenStageContextMenu);
    }

    private void WireEngineEvents()
    {
        _engine.PositionChanged += pos => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosingHandled || _isDraggingVideoSlider || _isDraggingCourseSlider || _vm.CurrentItem is null) return;
            if (DateTime.UtcNow < _seekGraceUntilUtc) return;
            _vm.UpdateLivePlayback(pos, _vm.CurrentItem.Model.DurationSeconds);
            _vm.UpdateCourseReelPlayhead(_vm.CurrentItem.Id, pos);
            UpdateMouseMarkLivePreview(pos);
            EvaluateSegmentPlaybackAt(pos);
            UpdateActiveTranscriptCueAt(pos);
        });

        _engine.DurationChanged += dur => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosingHandled || _vm.CurrentItem is null || dur <= 0.01) return;
            _vm.UpdateLivePlayback(_vm.CurrentItem.Model.PositionSeconds, dur);
        });

        _engine.PauseStateChanged += paused => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosingHandled) return;
            _vm.IsPlaying = !paused;
            if (paused) PersistActiveProgress(forceSnapshot: true);
            else FlushDeferredLiveSubtitleReload();
        });

        _engine.TracksUpdated += tracks => Dispatcher.BeginInvoke(() => _currentTracks = tracks);
        _engine.MediaFileLoaded += filePath => Dispatcher.BeginInvoke(() => OnEngineMediaFileLoadedForTranscript(filePath));
        _engine.ChaptersUpdated += chapters => Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosingHandled) _vm.SetVideoChapters(chapters);
        });

        _engine.MediaEnded += naturalEof => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosingHandled || !naturalEof || _vm.SelectedPlaylist is null || _vm.CurrentItem is null) return;
            CancelMouseMarking();
            _vm.CurrentItem.Model.IsCompleted = true;
            if (_vm.CurrentItem.Model.DurationSeconds > 0.01)
                _vm.CurrentItem.Model.PositionSeconds = _vm.CurrentItem.Model.DurationSeconds;
            _vm.CurrentItem.RefreshMetrics();
            _vm.SelectedPlaylist.RefreshMetrics();
            PersistActiveProgress(forceSnapshot: true);
            if (_vm.SegmentMode == SegmentPlaybackMode.HighlightsOnly) AdvanceToNextCourseHighlightOrFinish();
            else PlayAdjacentEpisode(+1);
        });

        _engine.ErrorOccurred += msg => Dispatcher.BeginInvoke(() => _vm.StatusMessage = msg);
    }

    private void PlayMediaItem(PlaylistViewModel playlist, MediaItemViewModel item, bool autoPlay = true, double? explicitStartSeconds = null)
    {
        if (!item.Model.ExistsOnDisk)
        {
            _vm.StatusMessage = $"File missing on disk: {item.Title}";
            return;
        }

        CancelMouseMarking();

        _isSyncingSpeedUi = true;
        _vm.SelectedPlaylist = playlist;
        _vm.CurrentItem = item;
        ResetSmartAutoSubPromptForCurrentMedia();
        OnActiveMediaChangedForTranscript(playlist, item);
        _vm.SyncSpeedFromSelectedPlaylist();
        _vm.NotifyMediaPillStates();
        _isSyncingSpeedUi = false;

        playlist.Model.LastPlayedItemId = item.Id;

        UpdateStageVisualMode();
        UpdateLayout();
        InitializePlaybackEngineIfReady();

        double startSec = explicitStartSeconds ?? (item.Model.IsCompleted ? 0.0 : item.Model.PositionSeconds);
        if (item.Model.DurationSeconds > 5 && startSec >= item.Model.DurationSeconds - 2)
            startSec = 0.0;

        if (explicitStartSeconds.HasValue)
        {
            item.Model.PositionSeconds = startSec;
            item.RefreshMetrics();
            _vm.RecalculateProgress();
        }

        _engine.SetSpeed(_vm.PlaybackSpeed);
        ApplySelectedCourseAudioEnhancerToEngine();
        _engine.LoadMedia(item.FilePath, startSec, autoPlay);
        VideoHost.EnsureMouseRoutingToHost();
        _ = Task.Delay(350).ContinueWith(_ => Dispatcher.BeginInvoke(() => VideoHost.EnsureMouseRoutingToHost()));
        _vm.IsPlaying = autoPlay;
        _vm.StatusMessage = autoPlay ? $"Playing · {item.Title}" : $"Ready to resume · {item.Title}";
        PersistActiveProgress(forceSnapshot: true);

        try { EpisodesListBox.ScrollIntoView(item); } catch { }
    }

    private void UpdateStageVisualMode()
    {
        bool showVideoSurface = _vm.HasActiveMedia && !_vm.IsAudioMode;
        VideoHost.Visibility = showVideoSurface ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PersistActiveProgress(bool forceSnapshot)
    {
        if (_isClosingHandled || _vm.SelectedPlaylist is null || _vm.CurrentItem is null) return;
        try
        {
            _memoryStore.SavePlaybackPosition(_vm.State, _vm.SelectedPlaylist.Model, _vm.CurrentItem.Model, forceSnapshot);
            _vm.MemoryStatusText = $"Saved {DateTime.Now:HH:mm:ss}";
        }
        catch { }
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarVisible = !_sidebarVisible;
        SidebarColumn.Width = _sidebarVisible ? new GridLength(350) : new GridLength(0);
        RightSidebar.Visibility = _sidebarVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        if (_isFullscreen)
        {
            _prevWindowState = WindowState;
            TopBarRow.Height = new GridLength(0);
            TopBar.Visibility = Visibility.Collapsed;
            SidebarColumn.Width = new GridLength(0);
            RightSidebar.Visibility = Visibility.Collapsed;

            if (WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            TopBarRow.Height = new GridLength(46);
            TopBar.Visibility = Visibility.Visible;
            SidebarColumn.Width = _sidebarVisible ? new GridLength(350) : new GridLength(0);
            RightSidebar.Visibility = _sidebarVisible ? Visibility.Visible : Visibility.Collapsed;

            if (_prevWindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = _prevWindowState;
                _maximizeHelper?.ClampNormalWindowToWorkArea();
            }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}









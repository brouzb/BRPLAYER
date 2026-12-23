using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;
using Microsoft.Win32;

namespace BRPLAYER;

public partial class MainWindow
{
    private readonly TranscriptStore _transcriptStore = new();
    private TranscriptService? _transcriptService;
    private string? _lastAutoLookaheadMedia;

    // Flicker-free live subtitle state (prevents repeated sub-reload flashing while paused)
    private string? _loadedSrtMediaPath;
    private double _loadedSrtCoveredSeconds;
    private DateTime _lastSrtReloadUtc = DateTime.MinValue;
    private string? _pendingFinalSrtReloadPath;

    // Inline row/course copy-text progress & auto-copy tracking
    private string? _activeBatchPlaylistId;
    private string? _activeBatchMediaPath;
    private string? _pendingAutoCopyMediaPath;
    private string? _pendingAutoCopyPlaylistId;

    private void InitializeTranscriptController()
    {
        _transcriptStore.Initialize(_memoryStore.MemoryDirectory);
        _vm.IsAutoTranscribeEnabled = _transcriptStore.AutoTranscribeEnabled;

        _transcriptService = new TranscriptService(_transcriptStore);
        _transcriptService.LiveUpdate += update => Dispatcher.BeginInvoke(() => HandleTranscriptLiveUpdate(update));
        _transcriptService.ProgressChanged += (mediaPath, pct, batchIdx, batchTot) =>
            Dispatcher.BeginInvoke(() => HandleTranscriptProgress(mediaPath, pct, batchIdx, batchTot));
        _transcriptService.StatusChanged += msg => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosingHandled) return;
            _vm.TranscriptStatusText = msg;
            _vm.StatusMessage = msg;
        });
        _transcriptService.AllItemsAlreadyReady += () => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosingHandled) return;
            if (!string.IsNullOrEmpty(_pendingAutoCopyPlaylistId))
            {
                string targetPlId = _pendingAutoCopyPlaylistId;
                _pendingAutoCopyPlaylistId = null;
                var plVm = _vm.Playlists.FirstOrDefault(p => p.Id == targetPlId);
                if (plVm is not null) CopyPlaylistTranscript(plVm, includeTimestamps: false);
            }
            RefreshAllSidebarTranscriptBadges();
        });
        _transcriptService.BusyStateChanged += busy => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosingHandled) return;
            _vm.IsTranscribing = busy;
            if (!busy)
            {
                if (_vm.TranscriptProgressPercent < 100.0)
                    _vm.TranscriptProgressPercent = 0.0;
                _activeBatchPlaylistId = null;
                _activeBatchMediaPath = null;
                _pendingAutoCopyMediaPath = null;
                _pendingAutoCopyPlaylistId = null;
                RefreshAllSidebarTranscriptBadges();
            }
        });

        RefreshAllSidebarTranscriptBadges();
        SyncTranscriptViewForCurrentMedia(attachSubtitleNow: false);
    }

    private void DisposeTranscriptController()
    {
        try { _transcriptService?.Dispose(); } catch { }
    }

    private void ResetLiveSubtitleTracking()
    {
        _loadedSrtMediaPath = null;
        _loadedSrtCoveredSeconds = 0.0;
        _lastSrtReloadUtc = DateTime.MinValue;
        _pendingFinalSrtReloadPath = null;
    }

    private void OpenLanguageModelsDialog()
    {
        var dlg = new LanguageModelsDialog { Owner = this };
        dlg.ShowDialog();
        if (dlg.ModelsChanged)
        {
            var installed = AsrModelCatalog.GetInstalledLanguages();
            if (installed.Count > 0 && AsrModelCatalog.ResolveModelForLanguage(_vm.TranscriptLanguage) is null)
            {
                _vm.TranscriptLanguage = installed[0].Code;
                if (_vm.SelectedPlaylist is not null)
                    _transcriptStore.SetCourseLanguage(_vm.SelectedPlaylist.Id, _vm.TranscriptLanguage);
            }
            RefreshAllSidebarTranscriptBadges();
            SyncTranscriptViewForCurrentMedia(attachSubtitleNow: false);
            _vm.StatusMessage = $"Offline speech languages ready: {installed.Count} installed";
        }
    }

    private bool EnsureLanguageModelReady(string lang)
    {
        if (TranscriptService.IsLanguageAvailable(lang))
            return true;

        if (TranscriptService.ResolveWorkerPath() is null ||
            TranscriptService.ResolveModelFile("silero_vad.onnx") is null ||
            TranscriptService.ResolveFfmpegExecutable() is null)
        {
            _vm.StatusMessage = "Missing core Native ASR files (tinyasr-worker.exe / silero_vad.onnx / ffmpeg.exe)";
            return false;
        }

        _vm.StatusMessage = $"Model for {AsrModelCatalog.DisplayNameForLang(lang)} not installed — download it in Languages";
        OpenLanguageModelsDialog();
        return TranscriptService.IsLanguageAvailable(lang);
    }

    private void OnActiveMediaChangedForTranscript(PlaylistViewModel playlist, MediaItemViewModel item)
    {
        ResetLiveSubtitleTracking();
        _vm.TranscriptLanguage = _transcriptStore.GetCourseLanguage(playlist.Model, item.Model);
        SyncTranscriptViewForCurrentMedia(attachSubtitleNow: false);

        if (_vm.IsAutoTranscribeEnabled && item.Model.ExistsOnDisk && TranscriptService.IsLanguageAvailable(_vm.TranscriptLanguage))
        {
            var cached = _transcriptStore.TryLoad(item.FilePath, _vm.TranscriptLanguage);
            if (cached is null || !cached.IsComplete || cached.Cues.Count == 0)
                _ = StartTranscribeCurrentAndNextAsync();
            else
                TryScheduleLookaheadForNextEpisode();
        }
    }

    private void OnEngineMediaFileLoadedForTranscript(string loadedMediaPath)
    {
        if (_isClosingHandled || string.IsNullOrWhiteSpace(loadedMediaPath)) return;
        if (_vm.CurrentItem is null || !string.Equals(_vm.CurrentItem.FilePath, loadedMediaPath, StringComparison.OrdinalIgnoreCase))
            return;

        string siblingSrt = TranscriptStore.GetSiblingSrtPath(loadedMediaPath);
        if (!string.IsNullOrWhiteSpace(siblingSrt) && File.Exists(siblingSrt))
        {
            _engine.MarkActiveLiveSubtitlePath(siblingSrt);
            _loadedSrtMediaPath = loadedMediaPath;
            _loadedSrtCoveredSeconds = double.MaxValue;
            _pendingFinalSrtReloadPath = null;
            return;
        }

        var cached = _transcriptStore.TryLoadPreferredOrFallback(loadedMediaPath, _vm.TranscriptLanguage, out string srtPath);
        if (cached is not null && cached.Cues.Count > 0 && !string.IsNullOrWhiteSpace(srtPath) && File.Exists(srtPath))
        {
            _engine.AttachOrReloadLiveSubtitle(srtPath, ensureVisible: _vm.SubtitlesEnabled);
            _loadedSrtMediaPath = loadedMediaPath;
            _loadedSrtCoveredSeconds = cached.IsComplete ? double.MaxValue : cached.Cues[^1].EndSeconds;
            _lastSrtReloadUtc = DateTime.UtcNow;
        }
    }

    private void FlushDeferredLiveSubtitleReload()
    {
        if (_isClosingHandled || string.IsNullOrWhiteSpace(_pendingFinalSrtReloadPath)) return;
        string srtPath = _pendingFinalSrtReloadPath;
        _pendingFinalSrtReloadPath = null;

        if (File.Exists(srtPath))
        {
            _engine.AttachOrReloadLiveSubtitle(srtPath, ensureVisible: _vm.SubtitlesEnabled);
            _loadedSrtCoveredSeconds = double.MaxValue;
            _lastSrtReloadUtc = DateTime.UtcNow;
        }
    }

    private void UpdateActiveTranscriptCueAt(double positionSeconds)
    {
        if (_vm.HasTranscriptCues)
            _vm.UpdateActiveTranscriptCue(positionSeconds);

        if (!string.IsNullOrWhiteSpace(_pendingFinalSrtReloadPath) &&
            positionSeconds + 6.0 >= _loadedSrtCoveredSeconds)
        {
            FlushDeferredLiveSubtitleReload();
        }

        EvaluateSmartAutoSubtitlesTick(positionSeconds);
    }

    private void RefreshAllSidebarTranscriptBadges()
    {
        foreach (var pl in _vm.Playlists)
        {
            string lang = ReferenceEquals(pl, _vm.SelectedPlaylist)
                ? _vm.TranscriptLanguage
                : _transcriptStore.GetCourseLanguage(pl.Model, null);

            int doneCount = 0;
            foreach (var it in pl.Items)
            {
                bool has = _transcriptStore.HasCompleteTranscript(it.FilePath, lang);
                if (has) doneCount++;
                bool busyItem = _vm.IsTranscribing &&
                                !string.IsNullOrEmpty(_activeBatchMediaPath) &&
                                string.Equals(it.FilePath, _activeBatchMediaPath, StringComparison.OrdinalIgnoreCase);
                if (!busyItem)
                    it.SetTranscriptState(has, isTranscribing: false);
            }

            bool busyCourse = _vm.IsTranscribing &&
                              !string.IsNullOrEmpty(_activeBatchPlaylistId) &&
                              string.Equals(pl.Id, _activeBatchPlaylistId, StringComparison.OrdinalIgnoreCase);
            if (!busyCourse)
                pl.SetCourseTranscriptState(doneCount, isTranscribing: false);
        }
    }

    private void HandleTranscriptProgress(string mediaFilePath, double itemPercent, int batchIndex, int batchTotal)
    {
        if (_isClosingHandled) return;

        _activeBatchMediaPath = mediaFilePath;
        _vm.TranscriptProgressPercent = itemPercent;

        double coursePct = batchTotal > 1
            ? Math.Clamp(((batchIndex - 1) + (itemPercent / 100.0)) / batchTotal * 100.0, 1.0, 99.0)
            : itemPercent;

        foreach (var pl in _vm.Playlists)
        {
            bool isTargetCourse = !string.IsNullOrEmpty(_activeBatchPlaylistId) &&
                                  string.Equals(pl.Id, _activeBatchPlaylistId, StringComparison.OrdinalIgnoreCase);

            foreach (var it in pl.Items)
            {
                if (string.Equals(it.FilePath, mediaFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    it.SetTranscriptState(it.HasTranscript, isTranscribing: itemPercent < 100.0, percent: itemPercent);
                }
                else if (it.IsTranscribing)
                {
                    string lang = ReferenceEquals(pl, _vm.SelectedPlaylist)
                        ? _vm.TranscriptLanguage
                        : _transcriptStore.GetCourseLanguage(pl.Model, null);
                    it.SetTranscriptState(_transcriptStore.HasCompleteTranscript(it.FilePath, lang), isTranscribing: false);
                }
            }

            if (isTargetCourse)
                pl.SetCourseTranscriptState(pl.TranscribedCount, isTranscribing: true, percent: coursePct);
        }
    }

    private void SyncTranscriptViewForCurrentMedia(bool attachSubtitleNow)
    {
        if (_vm.CurrentItem is null)
        {
            _vm.SetTranscriptCues(Array.Empty<TranscriptCue>());
            _vm.TranscriptStatusText = "Select a video or audio lesson to transcribe offline";
            return;
        }

        string lang = _vm.TranscriptLanguage;
        var cached = _transcriptStore.TryLoadPreferredOrFallback(_vm.CurrentItem.FilePath, lang, out string srtPath);
        if (cached is not null && cached.Cues.Count > 0)
        {
            _vm.SetTranscriptCues(cached.Cues);
            // SyncAudioSubtitleImmediate
            _vm.UpdateActiveTranscriptCue(_engine.IsInitialized ? _engine.GetCurrentPosition() : (_vm.CurrentItem?.Model.PositionSeconds ?? 0.0));
            int doneCourse = _transcriptStore.CountTranscribedLessons(_vm.SelectedPlaylist?.Model, lang);
            int totalCourse = _vm.SelectedPlaylist?.Items.Count ?? 1;
            _vm.TranscriptStatusText = cached.IsComplete
                ? $"Ready ({cached.Language.ToUpperInvariant()}) · {cached.Cues.Count} lines · Course {doneCourse}/{totalCourse}"
                : $"Partial ({cached.Language.ToUpperInvariant()}) · {cached.Cues.Count} lines";

            if (attachSubtitleNow && !string.IsNullOrWhiteSpace(srtPath) && File.Exists(srtPath))
            {
                _engine.AttachOrReloadLiveSubtitle(srtPath, ensureVisible: _vm.SubtitlesEnabled);
                _loadedSrtMediaPath = _vm.CurrentItem.FilePath;
                _loadedSrtCoveredSeconds = cached.IsComplete ? double.MaxValue : cached.Cues[^1].EndSeconds;
                _lastSrtReloadUtc = DateTime.UtcNow;
                _pendingFinalSrtReloadPath = null;
            }
        }
        else
        {
            _vm.SetTranscriptCues(Array.Empty<TranscriptCue>());
            int doneCourse = _transcriptStore.CountTranscribedLessons(_vm.SelectedPlaylist?.Model, lang);
            int totalCourse = _vm.SelectedPlaylist?.Items.Count ?? 0;
            bool modelReady = TranscriptService.IsLanguageAvailable(lang);
            _vm.TranscriptStatusText = !modelReady
                ? $"{AsrModelCatalog.DisplayNameForLang(lang)} model not installed · Click {lang.ToUpperInvariant()} ▾ to download"
                : totalCourse > 1 && doneCourse > 0
                    ? $"Not transcribed yet · Course {doneCourse}/{totalCourse} ready"
                    : $"Offline {lang.ToUpperInvariant()} ready · Click Video or Course";
        }
    }

    private void HandleTranscriptLiveUpdate(TranscriptLiveUpdate update)
    {
        if (_isClosingHandled) return;

        _vm.TranscriptProgressPercent = update.ProgressPercent;
        _vm.TranscriptStatusText = update.StageText;
        _vm.StatusMessage = update.StageText;

        bool isActiveVideo = _vm.CurrentItem is not null &&
                             string.Equals(_vm.CurrentItem.FilePath, update.MediaFilePath, StringComparison.OrdinalIgnoreCase);

        if (isActiveVideo)
        {
            _vm.SetTranscriptCues(update.Cues);
            _vm.UpdateActiveTranscriptCue(_engine.IsInitialized ? _engine.GetCurrentPosition() : (_vm.CurrentItem?.Model.PositionSeconds ?? 0.0));
            _vm.ShowSmartAutoSubPrompt = false;

            if (!string.IsNullOrWhiteSpace(update.SrtPath) && File.Exists(update.SrtPath))
            {
                double latestCueEnd = update.Cues.Count > 0 ? update.Cues[^1].EndSeconds : 0.0;
                double currentPos = _engine.IsInitialized ? _engine.GetCurrentPosition() : 0.0;
                bool firstAttach = !string.Equals(_loadedSrtMediaPath, update.MediaFilePath, StringComparison.OrdinalIgnoreCase);
                bool isPaused = _engine.IsPaused;

                if (firstAttach)
                {
                    _vm.SubtitlesEnabled = true;
                    _engine.AttachOrReloadLiveSubtitle(update.SrtPath, ensureVisible: true);
                    _loadedSrtMediaPath = update.MediaFilePath;
                    _loadedSrtCoveredSeconds = update.IsComplete ? double.MaxValue : latestCueEnd;
                    _lastSrtReloadUtc = DateTime.UtcNow;
                    _pendingFinalSrtReloadPath = null;
                }
                else if (update.IsComplete)
                {
                    if (isPaused && currentPos + 5.0 < _loadedSrtCoveredSeconds)
                    {
                        _pendingFinalSrtReloadPath = update.SrtPath;
                    }
                    else
                    {
                        _engine.AttachOrReloadLiveSubtitle(update.SrtPath, ensureVisible: _vm.SubtitlesEnabled);
                        _loadedSrtCoveredSeconds = double.MaxValue;
                        _lastSrtReloadUtc = DateTime.UtcNow;
                        _pendingFinalSrtReloadPath = null;
                    }
                }
                else
                {
                    bool needsMoreSoon = currentPos + 15.0 >= _loadedSrtCoveredSeconds;
                    bool cooldownPassed = (DateTime.UtcNow - _lastSrtReloadUtc).TotalSeconds >= 2.5;
                    if (!isPaused && needsMoreSoon && cooldownPassed && latestCueEnd > _loadedSrtCoveredSeconds + 1.0)
                    {
                        _engine.AttachOrReloadLiveSubtitle(update.SrtPath, ensureVisible: _vm.SubtitlesEnabled);
                        _loadedSrtCoveredSeconds = latestCueEnd;
                        _lastSrtReloadUtc = DateTime.UtcNow;
                    }
                }
            }
        }

        if (update.IsComplete)
        {
            foreach (var pl in _vm.Playlists)
            {
                bool matchedInPlaylist = false;
                foreach (var it in pl.Items)
                {
                    if (string.Equals(it.FilePath, update.MediaFilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        it.SetTranscriptState(hasTranscript: true, isTranscribing: false, percent: 100.0);
                        matchedInPlaylist = true;
                    }
                }
                if (matchedInPlaylist)
                {
                    int donePl = _transcriptStore.CountTranscribedLessons(pl.Model, update.Language);
                    bool stillCourseBusy = _vm.IsTranscribing &&
                                           string.Equals(pl.Id, _activeBatchPlaylistId, StringComparison.OrdinalIgnoreCase) &&
                                           update.BatchIndex < update.BatchTotal;
                    double pctPl = pl.Items.Count > 0 ? Math.Clamp((double)donePl / pl.Items.Count * 100.0, 1.0, 99.0) : 100.0;
                    pl.SetCourseTranscriptState(donePl, isTranscribing: stillCourseBusy, percent: pctPl);
                }
            }

            if (!string.IsNullOrEmpty(_pendingAutoCopyMediaPath) &&
                string.Equals(_pendingAutoCopyMediaPath, update.MediaFilePath, StringComparison.OrdinalIgnoreCase))
            {
                _pendingAutoCopyMediaPath = null;
                string title = Path.GetFileNameWithoutExtension(update.MediaFilePath);
                var matchedItem = _vm.Playlists.SelectMany(p => p.Items)
                    .FirstOrDefault(i => string.Equals(i.FilePath, update.MediaFilePath, StringComparison.OrdinalIgnoreCase));
                if (matchedItem is not null) title = matchedItem.Title;

                string text = TranscriptStore.FormatVideoForAi(title, update.Cues, includeTimestamps: false);
                TryCopyToClipboard(text, $"✓ Copied text & saved .srt: {title} ({text.Length:N0} chars)");
            }

            if (update.BatchIndex == update.BatchTotal)
            {
                if (!string.IsNullOrEmpty(_pendingAutoCopyPlaylistId))
                {
                    string targetPlId = _pendingAutoCopyPlaylistId;
                    _pendingAutoCopyPlaylistId = null;
                    var plVm = _vm.Playlists.FirstOrDefault(p => p.Id == targetPlId);
                    if (plVm is not null)
                        CopyPlaylistTranscript(plVm, includeTimestamps: false);
                }
                else if (_vm.SelectedPlaylist is not null)
                {
                    int done = _transcriptStore.CountTranscribedLessons(_vm.SelectedPlaylist.Model, update.Language);
                    int total = _vm.SelectedPlaylist.Items.Count;
                    _vm.TranscriptStatusText = $"Ready ({update.Language.ToUpperInvariant()}) · Saved .srt · Course {done}/{total}";
                }
            }
        }
    }

    private void TryCopyToClipboard(string text, string successMessage)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            _vm.StatusMessage = successMessage;
            _vm.TranscriptStatusText = successMessage;
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"Clipboard error: {ex.Message}";
        }
    }

    private Task StartTranscribeCurrentAndNextAsync(bool forceCurrent = false)
    {
        if (_transcriptService is null || _vm.CurrentItem is null) return Task.CompletedTask;
        if (!EnsureLanguageModelReady(_vm.TranscriptLanguage)) return Task.CompletedTask;

        _activeBatchPlaylistId = null;
        _activeBatchMediaPath = _vm.CurrentItem.FilePath;

        var items = new List<MediaItem> { _vm.CurrentItem.Model };
        if (_vm.IsAutoTranscribeEnabled && _vm.SelectedPlaylist is not null)
        {
            int idx = _vm.SelectedPlaylist.Items.IndexOf(_vm.CurrentItem);
            if (idx >= 0 && idx + 1 < _vm.SelectedPlaylist.Items.Count)
            {
                var nextItem = _vm.SelectedPlaylist.Items[idx + 1].Model;
                if (nextItem.ExistsOnDisk) items.Add(nextItem);
            }
        }

        bool denoise = _vm.SelectedPlaylist?.Model.AudioNoiseReduction ?? _vm.AudioNoiseReduction;
        return _transcriptService.StartBatchAsync(items, _vm.TranscriptLanguage, forceRegenerate: forceCurrent, useNoiseReduction: denoise);
    }

    private void TryScheduleLookaheadForNextEpisode()
    {
        if (_transcriptService is null || _transcriptService.IsBusy || _vm.CurrentItem is null || _vm.SelectedPlaylist is null)
            return;
        if (!TranscriptService.IsLanguageAvailable(_vm.TranscriptLanguage)) return;

        int idx = _vm.SelectedPlaylist.Items.IndexOf(_vm.CurrentItem);
        if (idx < 0 || idx + 1 >= _vm.SelectedPlaylist.Items.Count) return;

        var next = _vm.SelectedPlaylist.Items[idx + 1].Model;
        if (!next.ExistsOnDisk) return;
        if (string.Equals(_lastAutoLookaheadMedia, next.FilePath, StringComparison.OrdinalIgnoreCase)) return;

        var cached = _transcriptStore.TryLoad(next.FilePath, _vm.TranscriptLanguage);
        if (cached is not null && cached.IsComplete && cached.Cues.Count > 0) return;

        _lastAutoLookaheadMedia = next.FilePath;
        _activeBatchPlaylistId = null;
        _activeBatchMediaPath = next.FilePath;
        _ = _transcriptService.StartBatchAsync(new[] { next }, _vm.TranscriptLanguage, forceRegenerate: false, useNoiseReduction: _vm.SelectedPlaylist.Model.AudioNoiseReduction);
    }

    private void StartTranscribeCourse(PlaylistViewModel? playlist, string? explicitLang = null, bool autoCopyWhenDone = false, bool openTextTab = true)
    {
        if (_transcriptService is null || playlist is null || playlist.Items.Count == 0) return;

        string lang = !string.IsNullOrWhiteSpace(explicitLang)
            ? AsrModelCatalog.NormalizeLangCode(explicitLang)
            : (ReferenceEquals(playlist, _vm.SelectedPlaylist)
                ? _vm.TranscriptLanguage
                : _transcriptStore.GetCourseLanguage(playlist.Model, _vm.CurrentItem?.Model));

        if (!EnsureLanguageModelReady(lang)) return;

        _transcriptStore.SetCourseLanguage(playlist.Id, lang);
        if (ReferenceEquals(playlist, _vm.SelectedPlaylist))
            _vm.TranscriptLanguage = lang;

        var ordered = new List<MediaItem>();
        if (_vm.CurrentItem is not null && ReferenceEquals(playlist, _vm.SelectedPlaylist) && _vm.CurrentItem.Model.ExistsOnDisk)
            ordered.Add(_vm.CurrentItem.Model);

        foreach (var it in playlist.Items)
        {
            if (it.Model.ExistsOnDisk && !ordered.Any(x => x.Id == it.Id))
                ordered.Add(it.Model);
        }

        if (ordered.Count == 0)
        {
            _vm.StatusMessage = "No available media files to transcribe";
            return;
        }

        int alreadyReady = _transcriptStore.CountTranscribedLessons(playlist.Model, lang);
        if (alreadyReady >= ordered.Count)
        {
            playlist.SetCourseTranscriptState(alreadyReady, isTranscribing: false, percent: 100.0);
            if (autoCopyWhenDone)
                CopyPlaylistTranscript(playlist, includeTimestamps: false);
            else
                _vm.StatusMessage = $"All {ordered.Count} lessons in {playlist.Name} are already transcribed";
            return;
        }

        double initialPct = Math.Clamp((double)alreadyReady / ordered.Count * 100.0, 1.0, 99.0);
        _activeBatchPlaylistId = playlist.Id;
        _pendingAutoCopyMediaPath = null;
        _pendingAutoCopyPlaylistId = autoCopyWhenDone ? playlist.Id : null;
        playlist.SetCourseTranscriptState(alreadyReady, isTranscribing: true, percent: initialPct);

        if (openTextTab)
            _vm.IsTranscriptTabSelected = true;

        _ = _transcriptService.StartBatchAsync(ordered, lang, forceRegenerate: false, useNoiseReduction: playlist.Model.AudioNoiseReduction);
    }

    private void StartTranscribeSingleEpisode(PlaylistViewModel? playlist, MediaItemViewModel itemVm, string lang, bool autoCopyWhenDone, bool forceRegenerate)
    {
        if (_transcriptService is null || !itemVm.Model.ExistsOnDisk) return;
        lang = AsrModelCatalog.NormalizeLangCode(lang);
        if (!EnsureLanguageModelReady(lang)) return;

        if (playlist is not null)
            _transcriptStore.SetCourseLanguage(playlist.Id, lang);
        if (ReferenceEquals(playlist, _vm.SelectedPlaylist))
            _vm.TranscriptLanguage = lang;

        _activeBatchPlaylistId = null;
        _activeBatchMediaPath = itemVm.FilePath;
        _pendingAutoCopyPlaylistId = null;
        _pendingAutoCopyMediaPath = autoCopyWhenDone ? itemVm.FilePath : null;
        itemVm.SetTranscriptState(itemVm.HasTranscript, isTranscribing: true, percent: 1.0);

        bool denoise = playlist?.Model.AudioNoiseReduction ?? _vm.AudioNoiseReduction;
        _ = _transcriptService.StartBatchAsync(new[] { itemVm.Model }, lang, forceRegenerate: forceRegenerate, useNoiseReduction: denoise);
    }

    // =========================================================================
    // INLINE COPY TEXT BUTTONS ON EPISODE ROWS & COURSE CARDS (ALL 19 LANGUAGES)
    // =========================================================================

    private void OpenMenuSafely(FrameworkElement anchor, ContextMenu menu)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosingHandled) return;
            menu.IsOpen = true;
        });
    }

    private void CopyEpisodeText_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: MediaItemViewModel itemVm } btn) return;

        if (itemVm.IsTranscribing)
        {
            ShowStopTranscriptionMenu(btn, $"Stop transcribing ({itemVm.TranscriptProgressText})");
            return;
        }

        string lang = _vm.TranscriptLanguage;
        var cached = _transcriptStore.TryLoadPreferredOrFallback(itemVm.FilePath, lang, out _);
        if (cached is not null && cached.IsComplete && cached.Cues.Count > 0)
        {
            string txt = TranscriptStore.FormatVideoForAi(itemVm.Title, cached.Cues, includeTimestamps: false);
            TryCopyToClipboard(txt, $"✓ Copied lesson text ({txt.Length:N0} chars, ready for AI)");
            return;
        }

        // Consistent rule: if this course already has a chosen language, transcribe immediately (right-click to change language)
        if (_vm.SelectedPlaylist is not null &&
            _transcriptStore.HasExplicitCourseLanguage(_vm.SelectedPlaylist.Id) &&
            TranscriptService.IsLanguageAvailable(lang))
        {
            StartTranscribeSingleEpisode(_vm.SelectedPlaylist, itemVm, lang, autoCopyWhenDone: false, forceRegenerate: false);
            return;
        }

        ShowEpisodeLanguagePickerMenu(btn, itemVm, forceRegenerate: false);
    }

    private void CopyEpisodeText_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: MediaItemViewModel itemVm } btn) return;
        if (itemVm.IsTranscribing)
        {
            ShowStopTranscriptionMenu(btn, $"Stop transcribing ({itemVm.TranscriptProgressText})");
            return;
        }
        ShowEpisodeLanguagePickerMenu(btn, itemVm, forceRegenerate: true);
    }

    private void ShowEpisodeLanguagePickerMenu(FrameworkElement anchor, MediaItemViewModel itemVm, bool forceRegenerate)
    {
        var menu = new ContextMenu();
        var installed = AsrModelCatalog.GetInstalledLanguages();

        if (installed.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "No offline language models installed yet", IsEnabled = false });
        }
        else
        {
            foreach (var langOpt in installed)
            {
                string code = langOpt.Code;
                var mi = new MenuItem { Header = $"{langOpt.MenuLabel} — Generate Offline Subtitles & Text" };
                mi.Click += (_, _) => StartTranscribeSingleEpisode(_vm.SelectedPlaylist, itemVm, code, autoCopyWhenDone: false, forceRegenerate: forceRegenerate);
                menu.Items.Add(mi);
            }
        }

        menu.Items.Add(new Separator());
        var dlItem = new MenuItem { Header = $"Download More Languages ({AsrModelCatalog.AllUniqueLanguages.Count} available)..." };
        dlItem.Click += (_, _) => OpenLanguageModelsDialog();
        menu.Items.Add(dlItem);

        OpenMenuSafely(anchor, menu);
    }

    private void CopyCourseText_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: PlaylistViewModel plVm } btn) return;

        if (plVm.IsCourseTranscribing)
        {
            ShowStopTranscriptionMenu(btn, $"Stop course transcription ({plVm.CourseTranscriptProgressText})");
            return;
        }

        string lang = ReferenceEquals(plVm, _vm.SelectedPlaylist)
            ? _vm.TranscriptLanguage
            : _transcriptStore.GetCourseLanguage(plVm.Model, null);

        int existingOnDisk = plVm.Items.Count(i => i.Model.ExistsOnDisk);
        int doneCount = _transcriptStore.CountTranscribedLessons(plVm.Model, lang);

        if (existingOnDisk > 0 && doneCount >= existingOnDisk)
        {
            CopyPlaylistTranscript(plVm, includeTimestamps: false);
            return;
        }

        // Exact same rule as Episode button: if language is already chosen for this course, start remaining immediately (right-click to switch language or copy ready)
        if (_transcriptStore.HasExplicitCourseLanguage(plVm.Id) &&
            TranscriptService.IsLanguageAvailable(lang))
        {
            StartTranscribeCourse(plVm, explicitLang: lang, autoCopyWhenDone: false, openTextTab: false);
            return;
        }

        ShowCourseLanguagePickerMenu(btn, plVm, doneCount, existingOnDisk);
    }

    private void CopyCourseText_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: PlaylistViewModel plVm } btn) return;
        if (plVm.IsCourseTranscribing)
        {
            ShowStopTranscriptionMenu(btn, $"Stop course transcription ({plVm.CourseTranscriptProgressText})");
            return;
        }

        string lang = ReferenceEquals(plVm, _vm.SelectedPlaylist)
            ? _vm.TranscriptLanguage
            : _transcriptStore.GetCourseLanguage(plVm.Model, null);
        int existingOnDisk = plVm.Items.Count(i => i.Model.ExistsOnDisk);
        int doneCount = _transcriptStore.CountTranscribedLessons(plVm.Model, lang);
        ShowCourseLanguagePickerMenu(btn, plVm, doneCount, existingOnDisk);
    }

    private void ShowCourseLanguagePickerMenu(FrameworkElement anchor, PlaylistViewModel plVm, int doneCount, int totalCount)
    {
        var menu = new ContextMenu();
        var installed = AsrModelCatalog.GetInstalledLanguages();

        if (installed.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "No offline language models installed yet", IsEnabled = false });
        }
        else
        {
            foreach (var langOpt in installed)
            {
                string code = langOpt.Code;
                int remaining = Math.Max(0, totalCount - doneCount);
                string headerText = doneCount > 0
                    ? $"{langOpt.MenuLabel} — Transcribe {remaining} Remaining & Copy All ({doneCount} ready)"
                    : $"{langOpt.MenuLabel} — Transcribe Course ({totalCount}) & Copy Text";
                var mi = new MenuItem { Header = headerText };
                mi.Click += (_, _) => StartTranscribeCourse(plVm, explicitLang: code, autoCopyWhenDone: true, openTextTab: false);
                menu.Items.Add(mi);
            }
        }

        if (doneCount > 0)
        {
            menu.Items.Add(new Separator());
            var copyReady = new MenuItem { Header = $"Copy Ready Lessons Now ({doneCount}/{totalCount})" };
            copyReady.Click += (_, _) => CopyPlaylistTranscript(plVm, includeTimestamps: false);
            menu.Items.Add(copyReady);
        }

        menu.Items.Add(new Separator());
        var dlItem = new MenuItem { Header = $"Download More Languages ({AsrModelCatalog.AllUniqueLanguages.Count} available)..." };
        dlItem.Click += (_, _) => OpenLanguageModelsDialog();
        menu.Items.Add(dlItem);

        OpenMenuSafely(anchor, menu);
    }

    private void ShowStopTranscriptionMenu(FrameworkElement anchor, string label)
    {
        var menu = new ContextMenu();
        var stopItem = new MenuItem { Header = label };
        stopItem.Click += (_, _) => _transcriptService?.CancelCurrent();
        menu.Items.Add(stopItem);
        OpenMenuSafely(anchor, menu);
    }

    // =========================================================================
    // SIDEBAR TEXT TAB LANGUAGE DROPDOWN & ACTIONS
    // =========================================================================

    private void ShowTranscriptTab_Click(object sender, RoutedEventArgs e)
    {
        _vm.IsTranscriptTabSelected = true;
        SyncTranscriptViewForCurrentMedia(attachSubtitleNow: false);
    }

    private void SelectTranscriptLanguage(string langCode)
    {
        string norm = AsrModelCatalog.NormalizeLangCode(langCode);
        if (!EnsureLanguageModelReady(norm)) return;

        _vm.TranscriptLanguage = norm;
        if (_vm.SelectedPlaylist is not null)
            _transcriptStore.SetCourseLanguage(_vm.SelectedPlaylist.Id, norm);
        SyncTranscriptViewForCurrentMedia(attachSubtitleNow: true);
    }

    private void SelectTranscriptLanguage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor) return;
        var menu = new ContextMenu();
        var installed = AsrModelCatalog.GetInstalledLanguages();

        if (installed.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "No language packs installed yet", IsEnabled = false });
        }
        else
        {
            foreach (var langOpt in installed)
            {
                string code = langOpt.Code;
                var mi = new MenuItem
                {
                    Header = langOpt.MenuLabel,
                    IsCheckable = true,
                    IsChecked = string.Equals(_vm.TranscriptLanguage, code, StringComparison.OrdinalIgnoreCase)
                };
                mi.Click += (_, _) => SelectTranscriptLanguage(code);
                menu.Items.Add(mi);
            }
        }

        menu.Items.Add(new Separator());
        var manageItem = new MenuItem { Header = $"Download / Manage Languages ({AsrModelCatalog.AllUniqueLanguages.Count} available)..." };
        manageItem.Click += (_, _) => OpenLanguageModelsDialog();
        menu.Items.Add(manageItem);

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void SelectTranscriptLangFa_Click(object sender, RoutedEventArgs e) => SelectTranscriptLanguage("fa");
    private void SelectTranscriptLangEn_Click(object sender, RoutedEventArgs e) => SelectTranscriptLanguage("en");
    private void OpenLanguageModels_Click(object sender, RoutedEventArgs e) => OpenLanguageModelsDialog();

    private void TranscribeVideoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_transcriptService is null) return;
        if (_vm.IsTranscribing) { _transcriptService.CancelCurrent(); return; }

        if (_vm.CurrentItem is null || !_vm.CurrentItem.Model.ExistsOnDisk)
        {
            _vm.StatusMessage = "Open a video or audio lesson first";
            return;
        }

        bool force = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || _vm.HasTranscriptCues;
        _ = StartTranscribeCurrentAndNextAsync(forceCurrent: force);
    }

    private void TranscribeCourseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_transcriptService is null) return;
        if (_vm.IsTranscribing) { _transcriptService.CancelCurrent(); return; }
        StartTranscribeCourse(_vm.SelectedPlaylist, autoCopyWhenDone: false, openTextTab: true);
    }

    private void ToggleAutoTranscribe_Click(object sender, RoutedEventArgs e)
    {
        bool next = !_vm.IsAutoTranscribeEnabled;
        _vm.IsAutoTranscribeEnabled = next;
        _transcriptStore.AutoTranscribeEnabled = next;
        _vm.StatusMessage = next
            ? "Auto Live Subtitles ON (transcribes active lesson + pre-loads next)"
            : "Auto Live Subtitles OFF";

        if (next && _vm.CurrentItem is not null && !_vm.IsTranscribing)
        {
            var cached = _transcriptStore.TryLoad(_vm.CurrentItem.FilePath, _vm.TranscriptLanguage);
            if (cached is null || !cached.IsComplete || cached.Cues.Count == 0)
                _ = StartTranscribeCurrentAndNextAsync();
            else
                TryScheduleLookaheadForNextEpisode();
        }
    }

    private void CopyVideoTranscript_Click(object sender, RoutedEventArgs e) =>
        CopyCurrentVideoTranscript(includeTimestamps: false);

    private void CopyVideoTranscript_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CopyCurrentVideoTranscript(includeTimestamps: true);
    }

    private void CopyCurrentVideoTranscript(bool includeTimestamps)
    {
        if (_vm.CurrentItem is null || !_vm.HasTranscriptCues)
        {
            _vm.StatusMessage = "No transcript for this video yet — click Video to transcribe";
            return;
        }

        string text = TranscriptStore.FormatVideoForAi(_vm.CurrentItem.Title, _vm.AllTranscriptCues, includeTimestamps);
        TryCopyToClipboard(text, includeTimestamps
            ? $"Copied timestamped transcript ({text.Length:N0} chars)"
            : $"✓ Copied clean video text ({text.Length:N0} chars, ready for AI)");
    }

    private void CopyCourseTranscript_Click(object sender, RoutedEventArgs e) =>
        CopyPlaylistTranscript(_vm.SelectedPlaylist, includeTimestamps: false);

    private void CopyCourseTranscript_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CopyPlaylistTranscript(_vm.SelectedPlaylist, includeTimestamps: true);
    }

    private void CopyPlaylistTranscript(PlaylistViewModel? playlist, bool includeTimestamps)
    {
        if (playlist is null || playlist.Items.Count == 0)
        {
            _vm.StatusMessage = "No course selected";
            return;
        }

        string lang = ReferenceEquals(playlist, _vm.SelectedPlaylist)
            ? _vm.TranscriptLanguage
            : _transcriptStore.GetCourseLanguage(playlist.Model, null);

        string text = _transcriptStore.FormatCourseForAi(playlist.Model, lang, includeTimestamps, out int done, out int total);
        if (done == 0 || string.IsNullOrWhiteSpace(text))
        {
            _vm.StatusMessage = "No transcribed lessons in this course yet — click Course to transcribe";
            return;
        }

        string msg = done == total
            ? $"✓ Copied full course text ({done}/{total} lessons · {text.Length:N0} chars)"
            : $"✓ Copied {done}/{total} transcribed lessons ({text.Length:N0} chars)";
        TryCopyToClipboard(text, msg);
    }

    private void SaveTranscriptSrt_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.CurrentItem is null || !_vm.HasTranscriptCues)
        {
            _vm.StatusMessage = "No transcript to save yet — click Video to transcribe";
            return;
        }

        string? dir = Path.GetDirectoryName(_vm.CurrentItem.FilePath);
        string baseName = Path.GetFileNameWithoutExtension(_vm.CurrentItem.FilePath);
        var dlg = new SaveFileDialog
        {
            Title = "Save Subtitle File (.srt)",
            Filter = "SubRip Subtitle (*.srt)|*.srt|Clean Text for AI (*.txt)|*.txt",
            InitialDirectory = !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            FileName = $"{baseName}.srt"
        };

        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                if (Path.GetExtension(dlg.FileName).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    string txt = TranscriptStore.FormatVideoForAi(_vm.CurrentItem.Title, _vm.AllTranscriptCues, includeTimestamps: false);
                    File.WriteAllText(dlg.FileName, txt, new System.Text.UTF8Encoding(true));
                }
                else
                {
                    TranscriptStore.WriteSrtAtomic(dlg.FileName, _vm.AllTranscriptCues);
                }
                _vm.StatusMessage = $"Saved: {Path.GetFileName(dlg.FileName)}";
            }
            catch (Exception ex) { _vm.StatusMessage = $"Save failed: {ex.Message}"; }
        }
    }

    private void TranscriptCueCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TranscriptCue cue } && _vm.CurrentItem is not null)
        {
            CommitVideoSeek(cue.StartSeconds, exitHighlightsIfOutside: true);
            if (!_vm.IsPlaying) TogglePlayPauseAction();
        }
    }

    private void TranscriptSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _vm.TranscriptSearchQuery = string.Empty;
            Keyboard.ClearFocus();
            Focus();
            e.Handled = true;
        }
    }

    private void AppendPrimaryOfflineSubtitleItems(ContextMenu menu)
    {
        var liveSubItem = new MenuItem
        {
            Header = _vm.IsTranscribing
                ? "■ Stop Generating Offline Subtitles"
                : $"✦ Generate Offline Subtitles (Current Lesson · {_vm.TranscriptLanguage.ToUpperInvariant()})",
            FontWeight = FontWeights.SemiBold
        };
        liveSubItem.Click += (_, _) =>
        {
            _vm.IsTranscriptTabSelected = true;
            TranscribeVideoButton_Click(this, new RoutedEventArgs());
        };
        menu.Items.Add(liveSubItem);

        var courseSubItem = new MenuItem
        {
            Header = $"Generate Subtitles for Whole Course ({_vm.TranscriptLanguage.ToUpperInvariant()})",
            IsEnabled = _vm.SelectedPlaylist is not null && !_vm.IsTranscribing
        };
        courseSubItem.Click += (_, _) => StartTranscribeCourse(_vm.SelectedPlaylist);
        menu.Items.Add(courseSubItem);

        var autoSubItem = new MenuItem
        {
            Header = "Auto-Generate Subtitles While Playing (Look-Ahead)",
            IsCheckable = true,
            IsChecked = _vm.IsAutoTranscribeEnabled
        };
        autoSubItem.Click += (_, _) => ToggleAutoTranscribe_Click(this, new RoutedEventArgs());
        menu.Items.Add(autoSubItem);
    }

    private void AppendTranscriptMenuItems(ContextMenu menu, bool skipPrimaryGenerate = false)
    {
        menu.Items.Add(new Separator());

        if (!skipPrimaryGenerate)
            AppendPrimaryOfflineSubtitleItems(menu);

        var manageLangsItem = new MenuItem { Header = $"Download / Manage Speech Languages ({AsrModelCatalog.AllUniqueLanguages.Count})..." };
        manageLangsItem.Click += (_, _) => OpenLanguageModelsDialog();
        menu.Items.Add(manageLangsItem);

        menu.Items.Add(new Separator());

        var copyVidItem = new MenuItem { Header = "Copy Video Text for AI (No Timestamps)", IsEnabled = _vm.HasTranscriptCues };
        copyVidItem.Click += (_, _) => CopyCurrentVideoTranscript(includeTimestamps: false);
        menu.Items.Add(copyVidItem);

        var copyCourseItem = new MenuItem { Header = "Copy Course Text for AI (No Timestamps)", IsEnabled = _vm.SelectedPlaylist is not null };
        copyCourseItem.Click += (_, _) => CopyPlaylistTranscript(_vm.SelectedPlaylist, includeTimestamps: false);
        menu.Items.Add(copyCourseItem);

        var openPanelItem = new MenuItem { Header = "Open Transcript Panel (Text Tab)" };
        openPanelItem.Click += (_, _) => ShowTranscriptTab_Click(this, new RoutedEventArgs());
        menu.Items.Add(openPanelItem);
    }
}





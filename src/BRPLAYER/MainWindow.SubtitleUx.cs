using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BRPLAYER.Services;

namespace BRPLAYER;

public partial class MainWindow
{
    private const double SmartAutoSubDelaySeconds = 3.5;

    private bool _isSyncingSubtitleSizeUi;
    private string? _smartAutoSubWatchPath;
    private DateTime _smartAutoSubPlayStartUtc = DateTime.MinValue;
    private string? _smartAutoSubHandledPath;
    private readonly HashSet<string> _smartAutoSubSessionDismissedCourses = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _smartAutoSubMutedCourses;

    // -------------------------------------------------------------------------
    // Subtitle Font Size Control (Aa Pill + Popup -> Video libmpv + Audio Overlay)
    // -------------------------------------------------------------------------
    private void SubtitleSizePill_Click(object sender, RoutedEventArgs e)
    {
        SubtitleSizePopup.IsOpen = !SubtitleSizePopup.IsOpen;
    }

    private void SubtitleSizeReset_Click(object sender, RoutedEventArgs e)
    {
        ApplySubtitleScaleChange(1.0, forceSnapshot: true);
    }

    private void SubtitleSizePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale))
        {
            ApplySubtitleScaleChange(scale, forceSnapshot: true);
            SubtitleSizePopup.IsOpen = false;
        }
    }

    private void SubtitleSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingSubtitleSizeUi || !IsLoaded) return;
        ApplySubtitleScaleChange(e.NewValue, forceSnapshot: false);
    }

    private void SubtitleSizeSlider_DragCompleted(object sender, DragCompletedEventArgs e) =>
        _memoryStore.SaveFullState(_vm.State, forceSnapshot: false);

    private void SubtitleSizeSlider_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        _memoryStore.SaveFullState(_vm.State, forceSnapshot: false);

    private void ApplySubtitleScaleChange(double scale, bool forceSnapshot)
    {
        _isSyncingSubtitleSizeUi = true;
        _vm.SubtitleScale = scale;
        _isSyncingSubtitleSizeUi = false;

        if (_engine.IsInitialized)
            _engine.SetSubtitleScale(_vm.SubtitleScale);

        _vm.StatusMessage = $"Subtitle size: {_vm.SubtitleScaleLabel}";
        if (forceSnapshot)
            _memoryStore.SaveFullState(_vm.State, forceSnapshot: false);
    }

    // -------------------------------------------------------------------------
    // Smart Non-Intrusive Auto-Subtitles Engine
    //   - Waits 3.5s of REAL playback (ignores pauses & quick episode browsing)
    //   - Skips completely if file already has embedded/external subtitles or cached transcript
    //   - If course language is known & Auto-Transcribe ON -> silently transcribes active + next
    //   - If course language is NOT yet chosen -> shows a subtle 1-click strip once per course
    // -------------------------------------------------------------------------
    private void ResetSmartAutoSubPromptForCurrentMedia()
    {
        _smartAutoSubWatchPath = null;
        _smartAutoSubPlayStartUtc = DateTime.MinValue;
        _vm.ShowSmartAutoSubPrompt = false;
    }

    private void EvaluateSmartAutoSubtitlesTick(double positionSeconds)
    {
        if (_isClosingHandled || _vm.CurrentItem is null || _vm.SelectedPlaylist is null)
        {
            if (_vm.ShowSmartAutoSubPrompt) _vm.ShowSmartAutoSubPrompt = false;
            return;
        }

        string mediaPath = _vm.CurrentItem.FilePath;
        string playlistId = _vm.SelectedPlaylist.Id;

        bool hasSubTrack = _currentTracks.Any(t => t.Type == "sub");
        if (hasSubTrack || _vm.HasTranscriptCues || _vm.IsTranscribing || !_vm.SubtitlesEnabled)
        {
            if (_vm.ShowSmartAutoSubPrompt) _vm.ShowSmartAutoSubPrompt = false;
            return;
        }

        if (!_vm.IsPlaying)
        {
            _smartAutoSubPlayStartUtc = DateTime.MinValue;
            return;
        }

        if (!string.Equals(_smartAutoSubWatchPath, mediaPath, StringComparison.OrdinalIgnoreCase))
        {
            _smartAutoSubWatchPath = mediaPath;
            _smartAutoSubPlayStartUtc = DateTime.UtcNow;
            _vm.ShowSmartAutoSubPrompt = false;
            return;
        }

        if (_smartAutoSubPlayStartUtc == DateTime.MinValue)
        {
            _smartAutoSubPlayStartUtc = DateTime.UtcNow;
            return;
        }

        if ((DateTime.UtcNow - _smartAutoSubPlayStartUtc).TotalSeconds < SmartAutoSubDelaySeconds)
            return;

        if (string.Equals(_smartAutoSubHandledPath, mediaPath, StringComparison.OrdinalIgnoreCase))
            return;

        string lang = _vm.TranscriptLanguage;
        var cached = _transcriptStore.TryLoadPreferredOrFallback(mediaPath, lang, out _);
        if (cached is not null && cached.IsComplete && cached.Cues.Count > 0)
        {
            _smartAutoSubHandledPath = mediaPath;
            return;
        }

        bool hasExplicitLang = _transcriptStore.HasExplicitCourseLanguage(playlistId);

        if (hasExplicitLang && _vm.IsAutoTranscribeEnabled && TranscriptService.IsLanguageAvailable(lang))
        {
            _smartAutoSubHandledPath = mediaPath;
            _vm.ShowSmartAutoSubPrompt = false;
            _ = StartTranscribeCurrentAndNextAsync();
            return;
        }

        if (_smartAutoSubSessionDismissedCourses.Contains(playlistId) || IsCourseMutedForSmartAutoSub(playlistId))
        {
            _smartAutoSubHandledPath = mediaPath;
            return;
        }

        _smartAutoSubHandledPath = mediaPath;
        _vm.SmartAutoSubPromptText = "No subtitles detected — enable Smart Offline Subtitles for this course?";
        _vm.ShowSmartAutoSubPrompt = true;
    }

    private void SmartAutoSubLang_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string rawLang } || _vm.SelectedPlaylist is null || _vm.CurrentItem is null)
            return;

        string lang = AsrModelCatalog.NormalizeLangCode(rawLang);
        _vm.ShowSmartAutoSubPrompt = false;

        if (!EnsureLanguageModelReady(lang))
            return;

        _transcriptStore.SetCourseLanguage(_vm.SelectedPlaylist.Id, lang);
        _vm.TranscriptLanguage = lang;
        _vm.SubtitlesEnabled = true;
        _engine.SetSubtitlesVisible(true);
        _vm.NotifyAudioSubtitleOverlayChanged();

        _vm.IsAutoTranscribeEnabled = true;
        _transcriptStore.AutoTranscribeEnabled = true;
        UnmuteCourseForSmartAutoSub(_vm.SelectedPlaylist.Id);
        RefreshAllSidebarTranscriptBadges();

        _vm.StatusMessage = $"Smart Auto-Subtitles ON ({lang.ToUpperInvariant()}) — generating live subtitles...";
        _ = StartTranscribeCurrentAndNextAsync();
    }

    private void SmartAutoSubMore_Click(object sender, RoutedEventArgs e)
    {
        _vm.ShowSmartAutoSubPrompt = false;
        OpenLanguageModelsDialog();
        if (_vm.SelectedPlaylist is not null && _vm.CurrentItem is not null &&
            TranscriptService.IsLanguageAvailable(_vm.TranscriptLanguage))
        {
            _transcriptStore.SetCourseLanguage(_vm.SelectedPlaylist.Id, _vm.TranscriptLanguage);
            _vm.IsAutoTranscribeEnabled = true;
            _transcriptStore.AutoTranscribeEnabled = true;
            _ = StartTranscribeCurrentAndNextAsync();
        }
    }

    private void SmartAutoSubDismissCourse_Click(object sender, RoutedEventArgs e)
    {
        _vm.ShowSmartAutoSubPrompt = false;
        if (_vm.SelectedPlaylist is not null)
        {
            MuteCourseForSmartAutoSub(_vm.SelectedPlaylist.Id);
            _vm.StatusMessage = $"Auto-subtitles turned off for \"{_vm.SelectedPlaylist.Name}\" (you can still click CC anytime)";
        }
    }

    private void SmartAutoSubDismissSession_Click(object sender, RoutedEventArgs e)
    {
        _vm.ShowSmartAutoSubPrompt = false;
        if (_vm.SelectedPlaylist is not null)
            _smartAutoSubSessionDismissedCourses.Add(_vm.SelectedPlaylist.Id);
    }

    private string GetSmartAutoSubMutedFilePath() =>
        Path.Combine(_memoryStore.MemoryDirectory, "Transcripts", "smart_autosub_muted.json");

    private HashSet<string> EnsureMutedCoursesLoaded()
    {
        if (_smartAutoSubMutedCourses is not null) return _smartAutoSubMutedCourses;
        _smartAutoSubMutedCourses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string p = GetSmartAutoSubMutedFilePath();
            if (File.Exists(p))
            {
                var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(p));
                if (list is not null)
                {
                    foreach (var id in list)
                        if (!string.IsNullOrWhiteSpace(id)) _smartAutoSubMutedCourses.Add(id);
                }
            }
        }
        catch { }
        return _smartAutoSubMutedCourses;
    }

    private bool IsCourseMutedForSmartAutoSub(string playlistId) =>
        EnsureMutedCoursesLoaded().Contains(playlistId);

    private void MuteCourseForSmartAutoSub(string playlistId)
    {
        var set = EnsureMutedCoursesLoaded();
        if (set.Add(playlistId)) SaveMutedCourses(set);
    }

    private void UnmuteCourseForSmartAutoSub(string playlistId)
    {
        var set = EnsureMutedCoursesLoaded();
        if (set.Remove(playlistId)) SaveMutedCourses(set);
    }

    private void SaveMutedCourses(HashSet<string> set)
    {
        try
        {
            string p = GetSmartAutoSubMutedFilePath();
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, JsonSerializer.Serialize(set.ToList()));
        }
        catch { }
    }
}

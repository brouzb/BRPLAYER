using System.Collections.ObjectModel;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.ViewModels;

public sealed partial class MainViewModel
{
    private bool _isTranscriptTabSelected;
    private string _transcriptLanguage = "fa";
    private bool _isAutoTranscribeEnabled;
    private bool _isTranscribing;
    private double _transcriptProgressPercent;
    private string _transcriptStatusText = "Click Video or Course to transcribe offline";
    private string _transcriptSearchQuery = string.Empty;
    private IReadOnlyList<TranscriptCue> _allTranscriptCues = Array.Empty<TranscriptCue>();
    private int _activeTranscriptCueIndex = -1;

    public ObservableCollection<TranscriptCue> FilteredTranscriptCues { get; } = new();

    public bool IsTranscriptTabSelected
    {
        get => _isTranscriptTabSelected;
        set
        {
            if (SetField(ref _isTranscriptTabSelected, value))
            {
                if (value && IsNotesTabSelected)
                    IsNotesTabSelected = false;
                OnPropertyChanged(nameof(IsEpisodesTabSelected));
            }
        }
    }

    public string TranscriptLanguage
    {
        get => _transcriptLanguage;
        set
        {
            string norm = AsrModelCatalog.NormalizeLangCode(value);
            if (SetField(ref _transcriptLanguage, norm))
            {
                OnPropertyChanged(nameof(IsTranscriptLangFa));
                OnPropertyChanged(nameof(IsTranscriptLangEn));
                OnPropertyChanged(nameof(TranscriptLanguagePillLabel));
                OnPropertyChanged(nameof(TranscriptLanguageToolTip));
                OnPropertyChanged(nameof(TranscriptTabLabel));
            }
        }
    }

    public bool IsTranscriptLangFa => _transcriptLanguage == "fa";
    public bool IsTranscriptLangEn => _transcriptLanguage == "en";
    public string TranscriptLanguagePillLabel => $"{_transcriptLanguage.ToUpperInvariant()} ▾";
    public string TranscriptLanguageToolTip =>
        $"Speech language: {AsrModelCatalog.DisplayNameForLang(_transcriptLanguage)} ({_transcriptLanguage.ToUpperInvariant()}) · Click to switch or download more languages (19 available)";

    public bool IsAutoTranscribeEnabled
    {
        get => _isAutoTranscribeEnabled;
        set => SetField(ref _isAutoTranscribeEnabled, value);
    }

    public bool IsTranscribing
    {
        get => _isTranscribing;
        set
        {
            if (SetField(ref _isTranscribing, value))
            {
                OnPropertyChanged(nameof(TranscribeVideoButtonLabel));
                OnPropertyChanged(nameof(ShowEmptyTranscriptHint));
            }
        }
    }

    public double TranscriptProgressPercent
    {
        get => _transcriptProgressPercent;
        set => SetField(ref _transcriptProgressPercent, Math.Clamp(value, 0.0, 100.0));
    }

    public string TranscriptStatusText
    {
        get => _transcriptStatusText;
        set => SetField(ref _transcriptStatusText, value);
    }

    public string TranscriptSearchQuery
    {
        get => _transcriptSearchQuery;
        set
        {
            if (SetField(ref _transcriptSearchQuery, value ?? string.Empty))
                RebuildFilteredTranscriptCues();
        }
    }

    public string TranscribeVideoButtonLabel => _isTranscribing ? "Stop" : "Video";
    public bool HasTranscriptCues => _allTranscriptCues.Count > 0;
    public bool ShowEmptyTranscriptHint => !_isTranscribing && FilteredTranscriptCues.Count == 0;
    public string TranscriptTabLabel => _allTranscriptCues.Count > 0 ? $"Text ({_allTranscriptCues.Count})" : "Text";
    public IReadOnlyList<TranscriptCue> AllTranscriptCues => _allTranscriptCues;

    public void SetTranscriptCues(IReadOnlyList<TranscriptCue> cues)
    {
        _allTranscriptCues = cues ?? Array.Empty<TranscriptCue>();
        _activeTranscriptCueIndex = -1;
        RebuildFilteredTranscriptCues();
        OnPropertyChanged(nameof(HasTranscriptCues));
        OnPropertyChanged(nameof(TranscriptTabLabel));
        OnPropertyChanged(nameof(HasSidebarTranscriptCount));
        OnPropertyChanged(nameof(SidebarTranscriptCountText));
        OnPropertyChanged(nameof(ShowEmptyTranscriptHint));
        NotifyAudioSubtitleOverlayChanged();
    }

    public void UpdateActiveTranscriptCue(double currentSeconds)
    {
        if (_allTranscriptCues.Count == 0)
        {
            if (_activeTranscriptCueIndex != -1)
            {
                _activeTranscriptCueIndex = -1;
                NotifyAudioSubtitleOverlayChanged();
            }
            return;
        }

        int match = -1;
        for (int i = 0; i < _allTranscriptCues.Count; i++)
        {
            var c = _allTranscriptCues[i];
            if (currentSeconds >= c.StartSeconds - 0.12 && currentSeconds <= c.EndSeconds + 0.35)
            {
                match = i;
                break;
            }
            if (c.StartSeconds > currentSeconds + 0.2) break;
        }

        if (match == _activeTranscriptCueIndex) return;

        if (_activeTranscriptCueIndex >= 0 && _activeTranscriptCueIndex < _allTranscriptCues.Count)
            _allTranscriptCues[_activeTranscriptCueIndex].IsActive = false;

        _activeTranscriptCueIndex = match;

        if (_activeTranscriptCueIndex >= 0 && _activeTranscriptCueIndex < _allTranscriptCues.Count)
            _allTranscriptCues[_activeTranscriptCueIndex].IsActive = true;

        NotifyAudioSubtitleOverlayChanged();
    }

    private void RebuildFilteredTranscriptCues()
    {
        FilteredTranscriptCues.Clear();
        string q = _transcriptSearchQuery.Trim();
        foreach (var cue in _allTranscriptCues)
        {
            if (string.IsNullOrEmpty(q) ||
                cue.Text.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                cue.TimeText.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredTranscriptCues.Add(cue);
            }
        }
        OnPropertyChanged(nameof(ShowEmptyTranscriptHint));
    }
}



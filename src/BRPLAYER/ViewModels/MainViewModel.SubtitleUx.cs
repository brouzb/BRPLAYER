using System.Windows;
using BRPLAYER.Services;

namespace BRPLAYER.ViewModels;

public sealed partial class MainViewModel
{
    private double _subtitleScale = 1.0;
    private bool _showSmartAutoSubPrompt;
    private string _smartAutoSubPromptText = "Enable Smart Offline Subtitles for this course?";

    public double SubtitleScale
    {
        get => _subtitleScale;
        set
        {
            double clamped = Math.Round(Math.Clamp(value, 0.6, 1.8), 2);
            if (SetField(ref _subtitleScale, clamped))
            {
                State.SubtitleScale = clamped;
                OnPropertyChanged(nameof(SubtitleScaleLabel));
                OnPropertyChanged(nameof(IsSubtitleScaleModified));
                OnPropertyChanged(nameof(AudioSubtitleFontSize));
                OnPropertyChanged(nameof(AudioSubtitleLineHeight));
            }
        }
    }

    public string SubtitleScaleLabel => $"{Math.Round(_subtitleScale * 100.0):0}%";
    public bool IsSubtitleScaleModified => Math.Abs(_subtitleScale - 1.0) >= 0.04;
    public double AudioSubtitleFontSize => Math.Clamp(Math.Round(19.5 * _subtitleScale), 12.0, 36.0);
    public double AudioSubtitleLineHeight => Math.Round(AudioSubtitleFontSize * 1.48);

    public string ActiveAudioSubtitleText =>
        (_activeTranscriptCueIndex >= 0 && _activeTranscriptCueIndex < _allTranscriptCues.Count)
            ? _allTranscriptCues[_activeTranscriptCueIndex].Text
            : string.Empty;

    public FlowDirection ActiveAudioSubtitleFlowDirection =>
        TranscriptStore.ContainsPersianOrArabic(ActiveAudioSubtitleText)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

    public bool ShowAudioSubtitleOverlay =>
        IsAudioMode && SubtitlesEnabled && !string.IsNullOrWhiteSpace(ActiveAudioSubtitleText);

    public bool ShowSmartAutoSubPrompt
    {
        get => _showSmartAutoSubPrompt;
        set => SetField(ref _showSmartAutoSubPrompt, value);
    }

    public string SmartAutoSubPromptText
    {
        get => _smartAutoSubPromptText;
        set => SetField(ref _smartAutoSubPromptText, value);
    }

    public void SyncSubtitleScaleFromState()
    {
        double saved = State.SubtitleScale;
        if (double.IsNaN(saved) || saved < 0.6 || saved > 1.8) saved = 1.0;
        SubtitleScale = saved;
    }

    public void NotifyAudioSubtitleOverlayChanged()
    {
        OnPropertyChanged(nameof(ActiveAudioSubtitleText));
        OnPropertyChanged(nameof(ActiveAudioSubtitleFlowDirection));
        OnPropertyChanged(nameof(ShowAudioSubtitleOverlay));
    }
}

using System.Globalization;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.ViewModels;

public sealed partial class MainViewModel
{
    private bool _isAlwaysOnTop;
    private bool _audioNoiseReduction;
    private AudioEqPreset _audioEqPreset = AudioEqPreset.Off;
    private double _audioPitchSemitones;

    public bool IsAlwaysOnTop
    {
        get => _isAlwaysOnTop;
        set
        {
            if (SetField(ref _isAlwaysOnTop, value))
                OnPropertyChanged(nameof(AlwaysOnTopToolTip));
        }
    }

    public string AlwaysOnTopToolTip => IsAlwaysOnTop
        ? "Pinned Always on Top (click to unpin)"
        : "Keep window Always on Top";

    public bool AudioNoiseReduction
    {
        get => _audioNoiseReduction;
        set
        {
            if (SetField(ref _audioNoiseReduction, value))
                NotifyAudioEnhancerUiProperties();
        }
    }

    public AudioEqPreset AudioEqPreset
    {
        get => _audioEqPreset;
        set
        {
            if (SetField(ref _audioEqPreset, value))
                NotifyAudioEnhancerUiProperties();
        }
    }

    public double AudioPitchSemitones
    {
        get => _audioPitchSemitones;
        set
        {
            double norm = CoursePlaylist.NormalizePitchSemitones(value);
            if (SetField(ref _audioPitchSemitones, norm))
                NotifyAudioEnhancerUiProperties();
        }
    }

    public bool IsEqOff => _audioEqPreset == AudioEqPreset.Off;
    public bool IsEqWarmSoften => _audioEqPreset == AudioEqPreset.WarmSoften;
    public bool IsEqClearSpeech => _audioEqPreset == AudioEqPreset.ClearSpeech;

    public bool IsAudioEnhancerActive =>
        _audioNoiseReduction || _audioEqPreset != AudioEqPreset.Off || Math.Abs(_audioPitchSemitones) >= 0.05;

    public string AudioPitchLabel =>
        Math.Abs(_audioPitchSemitones) < 0.05
            ? "Normal (0.0 st)"
            : (_audioPitchSemitones > 0
                ? $"+{_audioPitchSemitones.ToString("0.0", CultureInfo.InvariantCulture)} st"
                : $"{_audioPitchSemitones.ToString("0.0", CultureInfo.InvariantCulture)} st");

    public string AudioNoiseReductionLabel =>
        _audioNoiseReduction
            ? (AudioEnhancerProfile.ResolveRnnoiseModelPath() is not null ? "On · RNNoise" : "On · FFT")
            : "Off";

    public string AudioEnhancerToolTip
    {
        get
        {
            if (!IsAudioEnhancerActive)
                return "Audio Enhancer (Noise Reduction, Voice Softener EQ & Pitch Shift · saved per course)";
            var parts = new List<string>();
            if (_audioNoiseReduction) parts.Add("Noise Reduction");
            if (_audioEqPreset != AudioEqPreset.Off) parts.Add(AudioEnhancerProfile.GetEqDisplayName(_audioEqPreset));
            if (Math.Abs(_audioPitchSemitones) >= 0.05) parts.Add($"Pitch {AudioPitchLabel}");
            return $"Audio Enhancer Active: {string.Join(" · ", parts)} (Click to adjust)";
        }
    }

    public AudioEnhancerSettings CurrentAudioEnhancerSettings =>
        new(_audioNoiseReduction, _audioEqPreset, _audioPitchSemitones);

    public void SyncAudioEnhancerFromSelectedPlaylist()
    {
        if (SelectedPlaylist is null)
        {
            ResetAudioEnhancerDisplayToIdle();
            return;
        }

        _audioNoiseReduction = SelectedPlaylist.Model.AudioNoiseReduction;
        _audioEqPreset = (AudioEqPreset)CoursePlaylist.NormalizeAudioEqPreset(SelectedPlaylist.Model.AudioEqPreset);
        _audioPitchSemitones = CoursePlaylist.NormalizePitchSemitones(SelectedPlaylist.Model.AudioPitchSemitones);
        NotifyAudioEnhancerUiProperties();
    }

    public void ResetAudioEnhancerDisplayToIdle()
    {
        _audioNoiseReduction = false;
        _audioEqPreset = AudioEqPreset.Off;
        _audioPitchSemitones = 0.0;
        NotifyAudioEnhancerUiProperties();
    }

    public void NotifyActivePlaylistRenamed()
    {
        OnPropertyChanged(nameof(ActivePlaylistTitle));
    }

    private void NotifyAudioEnhancerUiProperties()
    {
        OnPropertyChanged(nameof(AudioNoiseReduction));
        OnPropertyChanged(nameof(AudioEqPreset));
        OnPropertyChanged(nameof(AudioPitchSemitones));
        OnPropertyChanged(nameof(IsEqOff));
        OnPropertyChanged(nameof(IsEqWarmSoften));
        OnPropertyChanged(nameof(IsEqClearSpeech));
        OnPropertyChanged(nameof(IsAudioEnhancerActive));
        OnPropertyChanged(nameof(AudioPitchLabel));
        OnPropertyChanged(nameof(AudioNoiseReductionLabel));
        OnPropertyChanged(nameof(AudioEnhancerToolTip));
        OnPropertyChanged(nameof(CurrentAudioEnhancerSettings));
    }
}

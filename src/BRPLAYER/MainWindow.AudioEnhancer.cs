using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;

namespace BRPLAYER;

public partial class MainWindow
{
    private bool _isSyncingAudioEnhancerUi;
    private ContextMenu? _activeStageContextMenu;
    private long _lastStageContextMenuTick;

    // -------------------------------------------------------------------------
    // Always on Top (Top Bar Pin Button)
    // -------------------------------------------------------------------------
    private void ToggleAlwaysOnTop_Click(object sender, RoutedEventArgs e)
    {
        ToggleAlwaysOnTopState();
    }

    private void ToggleAlwaysOnTopState()
    {
        bool next = !_vm.IsAlwaysOnTop;
        _vm.IsAlwaysOnTop = next;
        Topmost = next;
        _vm.StatusMessage = next ? "Window pinned Always on Top" : "Always on Top disabled";
    }

    // -------------------------------------------------------------------------
    // Rename Course (Display Name inside BRPLAYER only)
    // -------------------------------------------------------------------------
    private void RenamePlaylistCourse(PlaylistViewModel plVm)
    {
        var dlg = new RenameCourseDialog(plVm.Name) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        string newName = dlg.NewCourseName;
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, plVm.Name, StringComparison.Ordinal))
            return;

        plVm.Model.Name = newName;
        plVm.Model.UpdatedUtc = DateTime.UtcNow;
        plVm.RefreshMetrics();
        if (ReferenceEquals(plVm, _vm.SelectedPlaylist))
            _vm.NotifyActivePlaylistRenamed();

        _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
        _vm.MemoryStatusText = $"Saved {DateTime.Now:HH:mm:ss}";
        _vm.StatusMessage = $"Renamed course to \"{newName}\"";
    }

    // -------------------------------------------------------------------------
    // Audio Enhancer Popover & Live Filter Chain Controls
    // -------------------------------------------------------------------------
    private void AudioEnhancerPill_Click(object sender, RoutedEventArgs e)
    {
        AudioEnhancerPopup.IsOpen = !AudioEnhancerPopup.IsOpen;
    }

    private void AudioEnhancerReset_Click(object sender, RoutedEventArgs e)
    {
        _isSyncingAudioEnhancerUi = true;
        _vm.AudioNoiseReduction = false;
        _vm.AudioEqPreset = AudioEqPreset.Off;
        _vm.AudioPitchSemitones = 0.0;
        _isSyncingAudioEnhancerUi = false;

        CommitAndApplyAudioEnhancer(persist: true, statusMessage: "Audio Enhancer reset for this course");
    }

    private void ToggleNoiseReduction_Click(object sender, RoutedEventArgs e)
    {
        _vm.AudioNoiseReduction = !_vm.AudioNoiseReduction;
        string msg = _vm.AudioNoiseReduction
            ? $"Noise Reduction ON ({_vm.AudioNoiseReductionLabel})"
            : "Noise Reduction OFF";
        CommitAndApplyAudioEnhancer(persist: true, statusMessage: msg);
    }

    private void SelectAudioEq_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string raw } || !int.TryParse(raw, out int idx))
            return;

        var preset = (AudioEqPreset)CoursePlaylist.NormalizeAudioEqPreset(idx);
        _vm.AudioEqPreset = preset;
        CommitAndApplyAudioEnhancer(persist: true, statusMessage: $"Voice EQ: {AudioEnhancerProfile.GetEqDisplayName(preset)}");
    }

    private void AudioPitchSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingAudioEnhancerUi || !IsLoaded) return;
        _vm.AudioPitchSemitones = e.NewValue;
        CommitAndApplyAudioEnhancer(persist: false, statusMessage: $"Voice Pitch: {_vm.AudioPitchLabel}");
    }

    private void AudioPitchSlider_DragCompleted(object sender, DragCompletedEventArgs e) =>
        PersistCourseAudioEnhancer();

    private void AudioPitchSlider_MouseUp(object sender, MouseButtonEventArgs e) =>
        PersistCourseAudioEnhancer();

    private void AudioPitchPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string raw } ||
            !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double semitones))
            return;

        _isSyncingAudioEnhancerUi = true;
        _vm.AudioPitchSemitones = semitones;
        _isSyncingAudioEnhancerUi = false;
        CommitAndApplyAudioEnhancer(persist: true, statusMessage: $"Voice Pitch: {_vm.AudioPitchLabel}");
    }

    private void CommitAndApplyAudioEnhancer(bool persist, string? statusMessage)
    {
        if (_vm.SelectedPlaylist is not null)
        {
            _vm.SelectedPlaylist.Model.AudioNoiseReduction = _vm.AudioNoiseReduction;
            _vm.SelectedPlaylist.Model.AudioEqPreset = (int)_vm.AudioEqPreset;
            _vm.SelectedPlaylist.Model.AudioPitchSemitones = _vm.AudioPitchSemitones;
        }

        if (_engine.IsInitialized)
        {
            var (ok, _, usedRnnoise) = _engine.SetAudioEnhancerSettings(_vm.CurrentAudioEnhancerSettings);
            if (!ok)
            {
                _vm.StatusMessage = "Audio filter unavailable for current stream";
            }
            else if (!string.IsNullOrWhiteSpace(statusMessage))
            {
                if (_vm.AudioNoiseReduction && statusMessage.StartsWith("Noise Reduction ON", StringComparison.Ordinal))
                    _vm.StatusMessage = usedRnnoise ? "Noise Reduction ON (RNNoise)" : "Noise Reduction ON (FFT fallback)";
                else
                    _vm.StatusMessage = statusMessage;
            }
        }
        else if (!string.IsNullOrWhiteSpace(statusMessage))
        {
            _vm.StatusMessage = statusMessage;
        }

        if (persist)
            PersistCourseAudioEnhancer();
    }

    private void PersistCourseAudioEnhancer()
    {
        if (_vm.SelectedPlaylist is null) return;
        _memoryStore.SaveFullState(_vm.State, forceSnapshot: false);
    }

    private void ApplySelectedCourseAudioEnhancerToEngine()
    {
        _isSyncingAudioEnhancerUi = true;
        _vm.SyncAudioEnhancerFromSelectedPlaylist();
        _isSyncingAudioEnhancerUi = false;

        if (_engine.IsInitialized)
            _engine.SetAudioEnhancerSettings(_vm.CurrentAudioEnhancerSettings);
    }

    // -------------------------------------------------------------------------
    // Stage Right-Click Context Menu (Works on BOTH Video Surface & Audio Stage)
    // -------------------------------------------------------------------------
    private void StageOverlay_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenStageContextMenu();
    }

    private void OpenStageContextMenu()
    {
        if (_isClosingHandled) return;

        long now = Environment.TickCount64;
        if (now - _lastStageContextMenuTick < 220) return;
        _lastStageContextMenuTick = now;

        if (_activeStageContextMenu is not null)
            _activeStageContextMenu.IsOpen = false;

        var menu = new ContextMenu
        {
            PlacementTarget = this,
            Placement = PlacementMode.MousePoint,
            StaysOpen = false
        };
        _activeStageContextMenu = menu;

        // 1. Voice EQ / Softener (Instant relief for harsh/annoying voices)
        var eqMenu = new MenuItem { Header = $"Voice EQ  ({AudioEnhancerProfile.GetEqDisplayName(_vm.AudioEqPreset)})" };
        AddEqChoice(eqMenu, "Off (Original Voice)", AudioEqPreset.Off);
        AddEqChoice(eqMenu, "Warm / Soften  (Less Harsh & Nasal)", AudioEqPreset.WarmSoften);
        AddEqChoice(eqMenu, "Clear Speech  (Highpass + Presence)", AudioEqPreset.ClearSpeech);
        menu.Items.Add(eqMenu);

        // 2. Subtle Pitch Shift (Deepen squeaky/high voices without changing speed)
        var pitchMenu = new MenuItem { Header = $"Voice Pitch  ({_vm.AudioPitchLabel})" };
        AddPitchChoice(pitchMenu, "Much Deeper (-2.5 st)", -2.5);
        AddPitchChoice(pitchMenu, "Deeper Voice (-1.5 st · Softens High Voices)", -1.5);
        AddPitchChoice(pitchMenu, "Slightly Deeper (-1.0 st)", -1.0);
        AddPitchChoice(pitchMenu, "Normal (0.0 st)", 0.0);
        AddPitchChoice(pitchMenu, "Slightly Higher (+1.0 st)", 1.0);
        pitchMenu.Items.Add(new Separator());
        var customPitchItem = new MenuItem { Header = "Fine-Tune Slider (-4 to +4 st)..." };
        customPitchItem.Click += (_, _) => AudioEnhancerPopup.IsOpen = true;
        pitchMenu.Items.Add(customPitchItem);
        menu.Items.Add(pitchMenu);

        // 3. Noise Reduction Toggle
        var nrItem = new MenuItem
        {
            Header = $"Noise Reduction ({_vm.AudioNoiseReductionLabel})",
            IsCheckable = true,
            IsChecked = _vm.AudioNoiseReduction
        };
        nrItem.Click += (_, _) => ToggleNoiseReduction_Click(this, new RoutedEventArgs());
        menu.Items.Add(nrItem);

        // 4. Open Full Audio Enhancer Panel / Reset
        var openPanelItem = new MenuItem { Header = "Open Audio Enhancer Panel..." };
        openPanelItem.Click += (_, _) => AudioEnhancerPopup.IsOpen = true;
        menu.Items.Add(openPanelItem);

        if (_vm.IsAudioEnhancerActive)
        {
            var resetAudioItem = new MenuItem { Header = "Reset Audio Enhancer (This Course)" };
            resetAudioItem.Click += (_, _) => AudioEnhancerReset_Click(this, new RoutedEventArgs());
            menu.Items.Add(resetAudioItem);
        }

        menu.Items.Add(new Separator());

        var pinTopItem = new MenuItem
        {
            Header = "Always on Top",
            IsCheckable = true,
            IsChecked = _vm.IsAlwaysOnTop
        };
        pinTopItem.Click += (_, _) => ToggleAlwaysOnTopState();
        menu.Items.Add(pinTopItem);

        var fsItem = new MenuItem { Header = "Toggle Fullscreen (F11)" };
        fsItem.Click += (_, _) => ToggleFullscreen();
        menu.Items.Add(fsItem);

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (_isClosingHandled || !ReferenceEquals(_activeStageContextMenu, menu)) return;
            Activate();
            menu.IsOpen = true;
        });
    }

    private void AddEqChoice(MenuItem parent, string header, AudioEqPreset preset)
    {
        var mi = new MenuItem
        {
            Header = header,
            IsCheckable = true,
            IsChecked = _vm.AudioEqPreset == preset
        };
        mi.Click += (_, _) =>
        {
            _vm.AudioEqPreset = preset;
            CommitAndApplyAudioEnhancer(persist: true, statusMessage: $"Voice EQ: {AudioEnhancerProfile.GetEqDisplayName(preset)}");
        };
        parent.Items.Add(mi);
    }

    private void AddPitchChoice(MenuItem parent, string header, double semitones)
    {
        var mi = new MenuItem
        {
            Header = header,
            IsCheckable = true,
            IsChecked = Math.Abs(_vm.AudioPitchSemitones - semitones) < 0.05
        };
        mi.Click += (_, _) =>
        {
            _isSyncingAudioEnhancerUi = true;
            _vm.AudioPitchSemitones = semitones;
            _isSyncingAudioEnhancerUi = false;
            CommitAndApplyAudioEnhancer(persist: true, statusMessage: $"Voice Pitch: {_vm.AudioPitchLabel}");
        };
        parent.Items.Add(mi);
    }
}


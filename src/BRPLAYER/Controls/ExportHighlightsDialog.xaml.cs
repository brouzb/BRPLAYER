using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;
using Microsoft.Win32;

namespace BRPLAYER.Controls;

public partial class ExportHighlightsDialog : Window
{
    private readonly CoursePlaylist? _playlist;
    private readonly MediaItem? _currentItem;
    private readonly HighlightExportService _exporter = new();

    private CancellationTokenSource? _exportCts;
    private bool _isExporting;
    private string? _lastOutputPath;
    private ExportPreflightSummary? _currentPreflight;

    public ExportHighlightsDialog(CoursePlaylist? playlist = null, MediaItem? currentItem = null)
    {
        InitializeComponent();
        _playlist = playlist;
        _currentItem = currentItem;

        bool currentHasHl = HighlightExportService.CollectClips(playlist, currentItem, ExportScope.CurrentFile).Count > 0;
        bool courseHasHl = HighlightExportService.CollectClips(playlist, currentItem, ExportScope.WholeCourse).Count > 0;
        bool isMulti = playlist is not null && playlist.Items.Count > 1;

        ScopeCourseRadio.IsEnabled = isMulti || courseHasHl;
        if (isMulti && courseHasHl && !currentHasHl)
            ScopeCourseRadio.IsChecked = true;
        else if (currentHasHl)
            ScopeCurrentRadio.IsChecked = true;
        else
            ScopeCourseRadio.IsChecked = true;

        var initialClips = HighlightExportService.CollectClips(_playlist, _currentItem, SelectedScope);
        if (initialClips.Count > 0 && initialClips.All(c => c.IsAudioSource))
            FmtMp3Radio.IsChecked = true;
        else
            Fmt720Radio.IsChecked = true;

        RefreshPreflight();
    }

    private ExportScope SelectedScope =>
        ScopeCourseRadio.IsChecked == true ? ExportScope.WholeCourse : ExportScope.CurrentFile;

    private ExportFormat SelectedFormat =>
        FmtMp3Radio.IsChecked == true
            ? ExportFormat.AudioMp3
            : (Fmt1080Radio.IsChecked == true ? ExportFormat.VideoMp4_1080p : ExportFormat.VideoMp4_720p);

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshPreflight();
    }

    private void RefreshPreflight()
    {
        var clips = HighlightExportService.CollectClips(_playlist, _currentItem, SelectedScope);
        string? defaultDir = CourseSidecarStore.ResolveCourseFolder(_playlist);
        _currentPreflight = HighlightExportService.AnalyzePreflight(clips, SelectedFormat, defaultDir);

        SummaryMainText.Text = $"{_currentPreflight.Clips.Count} clip(s) across {_currentPreflight.FileCount} file(s)  ·  {TimeFormatter.FormatCourseDuration(_currentPreflight.TotalSeconds)}";
        SummarySubText.Text = _currentPreflight.Clips.Count > 0
            ? $"Estimated output: ~{_currentPreflight.EstimatedSizeMB:0.0} MB  ·  Free disk: {(_currentPreflight.FreeDiskMB / 1024.0):0.1} GB"
            : "Mark highlights with + HL first, then export.";

        if (!string.IsNullOrWhiteSpace(_currentPreflight.WarningMessage))
        {
            WarningText.Text = _currentPreflight.WarningMessage;
            WarningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            WarningBanner.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(_currentPreflight.BlockingReason))
        {
            ErrorText.Text = _currentPreflight.BlockingReason;
            ErrorBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorBanner.Visibility = Visibility.Collapsed;
        }

        StartExportBtn.IsEnabled = !_isExporting && _currentPreflight.IsAllowed;
    }

    private async void StartExport_Click(object sender, RoutedEventArgs e)
    {
        if (_isExporting || _currentPreflight is null || !_currentPreflight.IsAllowed)
            return;

        bool isMp3 = SelectedFormat == ExportFormat.AudioMp3;
        string baseName = SelectedScope == ExportScope.WholeCourse
            ? $"{SanitizeFileName(_playlist?.Name ?? "Course")}_Highlights"
            : $"{SanitizeFileName(_currentItem?.Title ?? "Video")}_Highlights";

        var saveDlg = new SaveFileDialog
        {
            Title = "Save Exported Highlights",
            FileName = baseName + (isMp3 ? ".mp3" : ".mp4"),
            Filter = isMp3 ? "MP3 Audio|*.mp3" : "MP4 Video|*.mp4",
            InitialDirectory = CourseSidecarStore.ResolveCourseFolder(_playlist)
                               ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };

        if (saveDlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(saveDlg.FileName))
            return;

        string targetPath = saveDlg.FileName;
        var recheck = HighlightExportService.AnalyzePreflight(
            _currentPreflight.Clips, SelectedFormat, Path.GetDirectoryName(targetPath));
        if (!recheck.IsAllowed)
        {
            ErrorText.Text = recheck.BlockingReason ?? "Cannot start export.";
            ErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        SetExportingUi(true);
        _exportCts = new CancellationTokenSource();

        var progress = new Progress<ExportProgressUpdate>(u =>
        {
            ExportProgressBar.Value = Math.Clamp(u.Percent, 0, 100);
            ProgressLabel.Text = u.StageText;
        });

        var result = await _exporter.ExportAsync(_currentPreflight.Clips, SelectedFormat, targetPath, progress, _exportCts.Token);

        SetExportingUi(false);
        _exportCts.Dispose();
        _exportCts = null;

        if (result.Success)
        {
            _lastOutputPath = result.OutputPath;
            ProgressLabel.Text = $"Done! Saved to {Path.GetFileName(result.OutputPath)}";
            ExportProgressBar.Value = 100;
            OpenOutputBtn.Visibility = Visibility.Visible;
            ErrorBanner.Visibility = Visibility.Collapsed;
        }
        else if (!result.WasCancelled)
        {
            ErrorText.Text = result.Message;
            ErrorBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ProgressLabel.Text = "Export cancelled and temporary files cleaned up.";
        }
    }

    private void SetExportingUi(bool exporting)
    {
        _isExporting = exporting;
        ScopeCurrentRadio.IsEnabled = !exporting;
        ScopeCourseRadio.IsEnabled = !exporting && (_playlist?.Items.Count > 1 || HighlightExportService.CollectClips(_playlist, _currentItem, ExportScope.WholeCourse).Count > 0);
        Fmt720Radio.IsEnabled = !exporting;
        Fmt1080Radio.IsEnabled = !exporting;
        FmtMp3Radio.IsEnabled = !exporting;
        StartExportBtn.IsEnabled = !exporting && (_currentPreflight?.IsAllowed ?? false);
        CancelBtn.Content = exporting ? "Cancel Export" : "Close";
        ProgressPanel.Visibility = Visibility.Visible;
        if (exporting) OpenOutputBtn.Visibility = Visibility.Collapsed;
    }

    private void CancelOrClose_Click(object sender, RoutedEventArgs e)
    {
        if (_isExporting)
        {
            _exportCts?.Cancel();
            return;
        }
        Close();
    }

    private void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastOutputPath) || !File.Exists(_lastOutputPath)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{_lastOutputPath}\"",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private static string SanitizeFileName(string raw)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            raw = raw.Replace(c, '_');
        return string.IsNullOrWhiteSpace(raw) ? "Highlights" : raw.Trim();
    }
}


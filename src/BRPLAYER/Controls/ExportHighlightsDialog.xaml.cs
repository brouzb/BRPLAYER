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
    private bool _lastOutputWasFolder;
    private ExportPreflightSummary? _currentPreflight;
    private string? _autoSwitchedHint;

    public ExportHighlightsDialog(CoursePlaylist? playlist = null, MediaItem? currentItem = null)
    {
        InitializeComponent();
        _playlist = playlist;
        _currentItem = currentItem;

        var currentClips = HighlightExportService.CollectClips(playlist, currentItem, ExportScope.CurrentFile);
        var courseClips = HighlightExportService.CollectClips(playlist, currentItem, ExportScope.WholeCourse);
        int courseLessonCount = courseClips.Select(c => c.SourceFilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        ExportFormat initialFmt = (courseClips.Count > 0 ? courseClips : currentClips).Count > 0 &&
                                  (courseClips.Count > 0 ? courseClips : currentClips).All(c => c.IsAudioSource)
            ? ExportFormat.AudioMp3
            : ExportFormat.VideoMp4_720p;

        if (initialFmt == ExportFormat.AudioMp3)
            FmtMp3Radio.IsChecked = true;
        else
            Fmt720Radio.IsChecked = true;

        ScopeCourseRadio.IsEnabled = courseClips.Count > 0;
        ScopePerLessonRadio.IsEnabled = courseLessonCount > 1;
        ScopeCurrentRadio.IsEnabled = currentClips.Count > 0;

        // Default to Whole Course highlights unless duration/volume makes separate per-lesson files smarter
        if (courseClips.Count > 0)
        {
            var smart = HighlightExportService.EvaluateWholeCourseHeaviness(courseClips, initialFmt);
            if (smart.RecommendedScope == ExportScope.PerLessonSeparate && courseLessonCount > 1)
            {
                ScopePerLessonRadio.IsChecked = true;
                _autoSwitchedHint = smart.RecommendationBanner;
            }
            else
            {
                ScopeCourseRadio.IsChecked = true;
            }
        }
        else if (currentClips.Count > 0)
        {
            ScopeCurrentRadio.IsChecked = true;
        }
        else
        {
            ScopeCourseRadio.IsChecked = true;
        }

        RefreshPreflight();
    }

    private ExportScope SelectedScope
    {
        get
        {
            if (ScopePerLessonRadio.IsChecked == true) return ExportScope.PerLessonSeparate;
            if (ScopeCourseRadio.IsChecked == true) return ExportScope.WholeCourse;
            return ExportScope.CurrentFile;
        }
    }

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
        if (SelectedScope != ExportScope.PerLessonSeparate)
            _autoSwitchedHint = null;
        RefreshPreflight();
    }

    private void RefreshPreflight()
    {
        var scope = SelectedScope;
        var collectScope = scope == ExportScope.CurrentFile ? ExportScope.CurrentFile : ExportScope.WholeCourse;
        var clips = HighlightExportService.CollectClips(_playlist, _currentItem, collectScope);
        string? defaultDir = CourseSidecarStore.ResolveCourseFolder(_playlist);
        _currentPreflight = HighlightExportService.AnalyzePreflightForScope(clips, SelectedFormat, scope, defaultDir);

        string outputModeLabel = scope == ExportScope.PerLessonSeparate
            ? $"{_currentPreflight.FileCount} separate files"
            : "1 merged file";

        SummaryMainText.Text = _currentPreflight.Clips.Count > 0
            ? $"{_currentPreflight.Clips.Count} clip(s) across {_currentPreflight.FileCount} lesson(s)  ·  {TimeFormatter.FormatCourseDuration(_currentPreflight.TotalSeconds)}  ({outputModeLabel})"
            : "0 clips · 0s";

        SummarySubText.Text = _currentPreflight.Clips.Count > 0
            ? $"Estimated output: ~{_currentPreflight.EstimatedSizeMB:0.0} MB  ·  Free disk: {(_currentPreflight.FreeDiskMB / 1024.0):0.1} GB"
            : "Mark highlights with Highlight first, then export.";

        StartExportBtn.Content = scope == ExportScope.PerLessonSeparate
            ? "Choose Output Folder & Export..."
            : "Choose Save Location & Export...";

        if (!string.IsNullOrWhiteSpace(_autoSwitchedHint) && scope == ExportScope.PerLessonSeparate)
        {
            SmartHintText.Text = _autoSwitchedHint;
            SmartHintBanner.Visibility = Visibility.Visible;
        }
        else
        {
            SmartHintBanner.Visibility = Visibility.Collapsed;
        }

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

        var scope = SelectedScope;
        var format = SelectedFormat;
        bool isMp3 = format == ExportFormat.AudioMp3;
        string defaultDir = CourseSidecarStore.ResolveCourseFolder(_playlist)
                            ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        string targetPath;
        bool isFolderExport = scope == ExportScope.PerLessonSeparate;

        if (isFolderExport)
        {
            var folderDlg = new OpenFolderDialog
            {
                Title = "Select Output Folder for Per-Lesson Highlight Exports",
                InitialDirectory = defaultDir
            };
            if (folderDlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(folderDlg.FolderName))
                return;

            string subName = $"{SanitizeFileName(_playlist?.Name ?? "Course")}_Highlights";
            targetPath = Path.Combine(folderDlg.FolderName, subName);
        }
        else
        {
            string baseName = scope == ExportScope.WholeCourse
                ? $"{SanitizeFileName(_playlist?.Name ?? "Course")}_Highlights"
                : $"{SanitizeFileName(_currentItem?.Title ?? "Video")}_Highlights";

            var saveDlg = new SaveFileDialog
            {
                Title = "Save Exported Highlights",
                FileName = baseName + (isMp3 ? ".mp3" : ".mp4"),
                Filter = isMp3 ? "MP3 Audio|*.mp3" : "MP4 Video|*.mp4",
                InitialDirectory = defaultDir
            };

            if (saveDlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(saveDlg.FileName))
                return;

            targetPath = saveDlg.FileName;
        }

        var recheck = HighlightExportService.AnalyzePreflightForScope(
            _currentPreflight.Clips, format, scope,
            isFolderExport ? Path.GetDirectoryName(targetPath) : Path.GetDirectoryName(targetPath));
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

        ExportResult result = isFolderExport
            ? await _exporter.ExportPerLessonAsync(_currentPreflight.Clips, format, targetPath, progress, _exportCts.Token)
            : await _exporter.ExportAsync(_currentPreflight.Clips, format, targetPath, progress, _exportCts.Token);

        SetExportingUi(false);
        _exportCts.Dispose();
        _exportCts = null;

        if (result.Success)
        {
            _lastOutputPath = result.OutputPath;
            _lastOutputWasFolder = isFolderExport;
            OpenOutputBtn.Content = isFolderExport ? "Open Export Folder" : "Show Exported File";
            ProgressLabel.Text = isFolderExport
                ? $"Done! Saved separate lesson files in {Path.GetFileName(result.OutputPath)}"
                : $"Done! Saved to {Path.GetFileName(result.OutputPath)}";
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
            ProgressLabel.Text = string.IsNullOrWhiteSpace(result.Message)
                ? "Export cancelled and temporary files cleaned up."
                : result.Message;
        }
    }

    private void SetExportingUi(bool exporting)
    {
        _isExporting = exporting;
        var currentClips = HighlightExportService.CollectClips(_playlist, _currentItem, ExportScope.CurrentFile);
        var courseClips = HighlightExportService.CollectClips(_playlist, _currentItem, ExportScope.WholeCourse);
        int lessonCount = courseClips.Select(c => c.SourceFilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        ScopeCurrentRadio.IsEnabled = !exporting && currentClips.Count > 0;
        ScopeCourseRadio.IsEnabled = !exporting && courseClips.Count > 0;
        ScopePerLessonRadio.IsEnabled = !exporting && lessonCount > 1;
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
        if (string.IsNullOrWhiteSpace(_lastOutputPath)) return;
        try
        {
            if (_lastOutputWasFolder && Directory.Exists(_lastOutputPath))
            {
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{_lastOutputPath}\"", UseShellExecute = true });
            }
            else if (File.Exists(_lastOutputPath))
            {
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"/select,\"{_lastOutputPath}\"", UseShellExecute = true });
            }
        }
        catch { }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Highlights" : cleaned;
    }
}

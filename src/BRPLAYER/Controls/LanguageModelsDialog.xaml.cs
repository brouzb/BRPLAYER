using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;
using Microsoft.Win32;

namespace BRPLAYER.Controls;

public partial class LanguageModelsDialog : Window
{
    private readonly ObservableCollection<LanguagePackRowVm> _rows = new();
    private CancellationTokenSource? _activeDownloadCts;
    private LanguagePackRowVm? _activeDownloadRow;

    public bool ModelsChanged { get; private set; }

    public LanguageModelsDialog()
    {
        InitializeComponent();
        PacksList.ItemsSource = _rows;
        ReloadRows();
        Closing += (_, _) => CancelActiveDownload();
    }

    private void ReloadRows()
    {
        _rows.Clear();
        foreach (var pack in AsrModelCatalog.Packs)
        {
            bool installed = AsrModelCatalog.IsPackInstalled(pack, out _, out bool deletable);
            _rows.Add(new LanguagePackRowVm(pack, installed, deletable));
        }

        int installedLangs = AsrModelCatalog.GetInstalledLanguages().Count;
        StatusBanner.Text = $"Installed languages: {installedLangs} / {AsrModelCatalog.AllUniqueLanguages.Count} · Models folder: {AsrModelCatalog.UserModelsDirectory}";
    }

    private void CancelActiveDownload()
    {
        try { _activeDownloadCts?.Cancel(); } catch { }
        try { _activeDownloadCts?.Dispose(); } catch { }
        _activeDownloadCts = null;
        if (_activeDownloadRow is not null)
        {
            _activeDownloadRow.SetDownloading(false, 0, string.Empty);
            _activeDownloadRow = null;
        }
    }

    private async void PackAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LanguagePackRowVm row }) return;

        if (row.IsDownloading)
        {
            CancelActiveDownload();
            StatusBanner.Text = $"Download cancelled: {row.Title}";
            return;
        }

        if (row.IsInstalled)
        {
            if (!row.IsUserDeletable)
            {
                StatusBanner.Text = $"{row.Title} is already active in your local Native\\Models folder.";
                return;
            }

            if (MessageBox.Show(this,
                    $"Delete offline model pack \"{row.Title}\" (~{row.Spec.SizeMb:0.0} MB) from disk?",
                    "Remove Language Pack",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                try
                {
                    AsrModelCatalog.DeleteUserPack(row.Spec);
                    ModelsChanged = true;
                    ReloadRows();
                    StatusBanner.Text = $"Removed: {row.Title}";
                }
                catch (Exception ex)
                {
                    StatusBanner.Text = $"Could not delete pack: {ex.Message}";
                }
            }
            return;
        }

        // Start on-demand download
        CancelActiveDownload();
        var cts = new CancellationTokenSource();
        _activeDownloadCts = cts;
        _activeDownloadRow = row;
        row.SetDownloading(true, 1.0, "Starting download...");

        var progress = new Progress<(double Percent, string Stage)>(p =>
        {
            row.SetDownloading(true, p.Percent, p.Stage);
            StatusBanner.Text = $"{row.Title}: {p.Stage}";
        });

        try
        {
            await AsrModelCatalog.DownloadAndInstallPackAsync(row.Spec, progress, cts.Token);
            ModelsChanged = true;
            _activeDownloadRow = null;
            ReloadRows();
            StatusBanner.Text = $"✓ Installed {row.Title} — ready for 100% offline transcription!";
        }
        catch (OperationCanceledException)
        {
            row.SetDownloading(false, 0, string.Empty);
        }
        catch (Exception ex)
        {
            row.SetDownloading(false, 0, string.Empty);
            StatusBanner.Text = $"Download failed: {ex.Message}";
            MessageBox.Show(this,
                $"Could not download {row.Title}.\n\n{ex.Message}\n\nTip: You can also download the .tzf.gz file manually and click 'Import Local Model'.",
                "Download Failed",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (ReferenceEquals(_activeDownloadCts, cts))
            {
                _activeDownloadCts = null;
                _activeDownloadRow = null;
            }
            cts.Dispose();
        }
    }

    private async void ImportLocal_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import Offline tinyasr Model (.tzf or .tzf.gz)",
            Filter = "tinyasr Models (*.tzf;*.tzf.gz)|*.tzf;*.tzf.gz|All Files (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            StatusBanner.Text = "Importing and validating model...";
            string importedName = await AsrModelCatalog.ImportLocalModelAsync(dlg.FileName, CancellationToken.None);
            ModelsChanged = true;
            ReloadRows();
            StatusBanner.Text = $"✓ Imported {importedName} into Memory\\Models";
        }
        catch (Exception ex)
        {
            StatusBanner.Text = $"Import failed: {ex.Message}";
            MessageBox.Show(this, ex.Message, "Import Error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = ModelsChanged;
        Close();
    }

    private sealed class LanguagePackRowVm : ObservableObject
    {
        private static readonly Brush BlueBg = new SolidColorBrush(Color.FromRgb(10, 132, 255));
        private static readonly Brush BlueBorder = new SolidColorBrush(Color.FromRgb(56, 152, 255));
        private static readonly Brush DarkBg = new SolidColorBrush(Color.FromRgb(42, 42, 50));
        private static readonly Brush DarkBorder = new SolidColorBrush(Color.FromRgb(64, 64, 76));
        private static readonly Brush RedBg = new SolidColorBrush(Color.FromRgb(61, 25, 27));
        private static readonly Brush RedBorder = new SolidColorBrush(Color.FromRgb(255, 69, 58));
        private static readonly Brush RedFg = new SolidColorBrush(Color.FromRgb(255, 105, 97));
        private static readonly Brush WhiteFg = Brushes.White;
        private static readonly Brush MutedFg = new SolidColorBrush(Color.FromRgb(174, 174, 178));

        private bool _isDownloading;
        private double _progressPercent;
        private string _progressStage = string.Empty;

        public AsrModelPackSpec Spec { get; }
        public bool IsInstalled { get; }
        public bool IsUserDeletable { get; }

        public LanguagePackRowVm(AsrModelPackSpec spec, bool isInstalled, bool isUserDeletable)
        {
            Spec = spec;
            IsInstalled = isInstalled;
            IsUserDeletable = isUserDeletable;
        }

        public string Title => Spec.Title;
        public string SubtitleLine => $"{Spec.Subtitle} · {Spec.SizeMb.ToString("0.0", CultureInfo.InvariantCulture)} MB";

        public bool IsDownloading
        {
            get => _isDownloading;
            private set
            {
                if (SetField(ref _isDownloading, value))
                    RaiseActionProps();
            }
        }

        public double ProgressPercent
        {
            get => _progressPercent;
            private set => SetField(ref _progressPercent, value);
        }

        public string ProgressStage
        {
            get => _progressStage;
            private set => SetField(ref _progressStage, value);
        }

        public string ActionButtonText =>
            _isDownloading ? "Cancel"
            : IsInstalled ? (IsUserDeletable ? "Delete" : "Ready")
            : $"Download";

        public Brush ActionBackground =>
            _isDownloading ? RedBg
            : IsInstalled ? (IsUserDeletable ? DarkBg : DarkBg)
            : BlueBg;

        public Brush ActionBorder =>
            _isDownloading ? RedBorder
            : IsInstalled ? DarkBorder
            : BlueBorder;

        public Brush ActionForeground =>
            _isDownloading ? RedFg
            : IsInstalled ? (IsUserDeletable ? RedFg : MutedFg)
            : WhiteFg;

        public void SetDownloading(bool downloading, double percent, string stage)
        {
            IsDownloading = downloading;
            ProgressPercent = Math.Clamp(percent, 0.0, 100.0);
            ProgressStage = stage;
        }

        private void RaiseActionProps()
        {
            OnPropertyChanged(nameof(ActionButtonText));
            OnPropertyChanged(nameof(ActionBackground));
            OnPropertyChanged(nameof(ActionBorder));
            OnPropertyChanged(nameof(ActionForeground));
        }
    }
}

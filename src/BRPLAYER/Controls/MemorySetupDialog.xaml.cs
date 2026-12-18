using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BRPLAYER.Services;
using Microsoft.Win32;

namespace BRPLAYER.Controls;

public partial class MemorySetupDialog : Window
{
    public string SelectedFolderPath { get; private set; }

    public MemorySetupDialog()
    {
        InitializeComponent();
        SelectedFolderPath = MemoryPathResolver.GetSuggestedDefaultDirectory();
        RefreshFolderInspection();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Choose or Restore BRPLAYER Database Folder"
        };

        if (Directory.Exists(SelectedFolderPath))
        {
            dlg.InitialDirectory = SelectedFolderPath;
        }
        else
        {
            string? parent = Path.GetDirectoryName(SelectedFolderPath);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                dlg.InitialDirectory = parent;
        }

        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            SelectedFolderPath = dlg.FolderName;
            RefreshFolderInspection();
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SelectedFolderPath = MemoryPathResolver.SaveCustomMemoryDirectory(SelectedFolderPath);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusDot.Fill = (Brush)FindResource("AccentRedBrush");
            StatusText.Text = $"Could not use this folder (check write permissions): {ex.Message}";
        }
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void RefreshFolderInspection()
    {
        var info = MemoryPathResolver.InspectFolder(SelectedFolderPath);
        SelectedPathText.Text = info.FullPath;
        SelectedPathText.ToolTip = info.FullPath;

        if (info.HasExistingDatabase)
        {
            StatusDot.Fill = (Brush)FindResource("AccentGreenBrush");
            StatusText.Text = info.DetectedPlaylistCount > 0
                ? $"Existing BRPLAYER database detected ({info.DetectedPlaylistCount} playlist(s)) — ready to restore."
                : "Existing BRPLAYER database detected — ready to restore your history.";
            ConfirmButton.Content = "Restore & Start BRPLAYER";
        }
        else if (info.Exists)
        {
            StatusDot.Fill = (Brush)FindResource("AccentBlueBrush");
            StatusText.Text = "Folder ready — a new portable BRPLAYER database will be created here.";
            ConfirmButton.Content = "Use This Folder & Start";
        }
        else
        {
            StatusDot.Fill = (Brush)FindResource("AccentBlueBrush");
            StatusText.Text = "Folder will be created automatically with a new portable BRPLAYER database.";
            ConfirmButton.Content = "Create Folder & Start";
        }

        SystemDriveWarning.Visibility = info.IsOnSystemDrive ? Visibility.Visible : Visibility.Collapsed;
    }
}

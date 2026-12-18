using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;

namespace BRPLAYER.Controls;

public partial class MemorySettingsDialog : Window
{
    private readonly Action _onBackupNow;
    private readonly Func<string, bool> _onSelectNewFolder;

    public MemorySettingsDialog(string currentPath, Action onBackupNow, Func<string, bool> onSelectNewFolder)
    {
        InitializeComponent();
        PathText.Text = currentPath;
        _onBackupNow = onBackupNow;
        _onSelectNewFolder = onSelectNewFolder;
    }

    private void SelectFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select BRPLAYER Memory Folder (New or Backed Up)"
        };
        if (Directory.Exists(PathText.Text))
            dlg.InitialDirectory = PathText.Text;

        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            if (_onSelectNewFolder(dlg.FolderName))
            {
                PathText.Text = dlg.FolderName;
                FeedbackText.Text = "Memory folder connected and playlists restored.";
            }
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Directory.Exists(PathText.Text))
                Process.Start(new ProcessStartInfo { FileName = PathText.Text, UseShellExecute = true });
        }
        catch { }
    }

    private void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        _onBackupNow();
        FeedbackText.Text = $"Verified backup flushed at {DateTime.Now:HH:mm:ss}.";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

using System.Windows;

namespace BRPLAYER.Controls;

public enum AddPlaylistAction
{
    None,
    AddFolderAsNewPlaylist,
    AddFilesToActivePlaylist,
    CreatePlaylistFromFiles
}

public partial class AddPlaylistDialog : Window
{
    public AddPlaylistAction SelectedAction { get; private set; } = AddPlaylistAction.None;

    public AddPlaylistDialog(string? activePlaylistName)
    {
        InitializeComponent();
        if (string.IsNullOrWhiteSpace(activePlaylistName))
        {
            AddFilesToActiveBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            AddToActiveTitle.Text = $"Add Media Files to \"{activePlaylistName}\"";
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        SelectedAction = AddPlaylistAction.AddFolderAsNewPlaylist;
        DialogResult = true;
    }

    private void AddFilesToActive_Click(object sender, RoutedEventArgs e)
    {
        SelectedAction = AddPlaylistAction.AddFilesToActivePlaylist;
        DialogResult = true;
    }

    private void CreateFromFiles_Click(object sender, RoutedEventArgs e)
    {
        SelectedAction = AddPlaylistAction.CreatePlaylistFromFiles;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

using System.Windows;

namespace BRPLAYER.Controls;

public enum DeleteChoice
{
    Cancel,
    RemoveFromPlaylistOnly,
    MoveToRecycleBin
}

public partial class DeleteConfirmDialog : Window
{
    public DeleteChoice Choice { get; private set; } = DeleteChoice.Cancel;

    public DeleteConfirmDialog(string title, string targetName, string description, bool allowDiskDelete = true)
    {
        InitializeComponent();
        TitleText.Text = title;
        SubtitleText.Text = targetName;
        BodyText.Text = description;
        RecycleBtn.Visibility = allowDiskDelete ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Choice = DeleteChoice.Cancel;
        DialogResult = false;
    }

    private void RemoveOnly_Click(object sender, RoutedEventArgs e)
    {
        Choice = DeleteChoice.RemoveFromPlaylistOnly;
        DialogResult = true;
    }

    private void Recycle_Click(object sender, RoutedEventArgs e)
    {
        Choice = DeleteChoice.MoveToRecycleBin;
        DialogResult = true;
    }
}

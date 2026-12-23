using System.Windows;
using System.Windows.Input;
using BRPLAYER.Helpers;
using BRPLAYER.ViewModels;

namespace BRPLAYER;

public partial class MainWindow
{
    private Point _episodeDragStart;
    private MediaItemViewModel? _dragCandidateEpisode;
    private bool _suppressNextEpisodeClick;

    // --------------------------------------------------------------------------
    // External Drop Zone Detection & Visual Feedback (Main Stage vs. Episodes)
    // --------------------------------------------------------------------------
    private bool IsPointOverEpisodesZone(Point? windowPoint)
    {
        if (!windowPoint.HasValue || !_sidebarVisible || _vm.SelectedPlaylist is null || !_vm.IsEpisodesTabSelected)
            return false;
        if (SidebarEpisodesPanel.Visibility != Visibility.Visible ||
            SidebarEpisodesPanel.ActualWidth <= 1 || SidebarEpisodesPanel.ActualHeight <= 1)
            return false;

        try
        {
            Point topLeft = SidebarEpisodesPanel.TranslatePoint(new Point(0, 0), this);
            var rect = new Rect(topLeft, new Size(SidebarEpisodesPanel.ActualWidth, SidebarEpisodesPanel.ActualHeight));
            return rect.Contains(windowPoint.Value);
        }
        catch
        {
            return false;
        }
    }

    private void UpdateExternalDropOverlay(bool isOver, Point? windowPoint)
    {
        if (!isOver)
        {
            HideAllExternalDropOverlays();
            return;
        }

        if (IsPointOverEpisodesZone(windowPoint) && _vm.SelectedPlaylist is not null)
        {
            DropTargetOverlay.Visibility = Visibility.Collapsed;
            EpisodesDropTitleText.Text = $"Add to \"{_vm.SelectedPlaylist.Name}\"";
            EpisodesDropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            EpisodesDropOverlay.Visibility = Visibility.Collapsed;
            DropTargetOverlay.Visibility = Visibility.Visible;
        }
    }

    private void HideAllExternalDropOverlays()
    {
        DropTargetOverlay.Visibility = Visibility.Collapsed;
        EpisodesDropOverlay.Visibility = Visibility.Collapsed;
    }

    // --------------------------------------------------------------------------
    // Drag-to-Reorder Episodes (Persisted to SQLite + Portable Memory Snapshot)
    // --------------------------------------------------------------------------
    private void EpisodeRow_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidateEpisode = null;
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;
        if (_vm.SelectedPlaylist is null || _vm.SelectedPlaylist.Items.Count < 2) return;
        if (sender is FrameworkElement { DataContext: MediaItemViewModel itemVm })
        {
            _episodeDragStart = e.GetPosition(null);
            _dragCandidateEpisode = itemVm;
        }
    }

    private void EpisodeRow_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidateEpisode is null)
            return;

        Point current = e.GetPosition(null);
        Vector diff = _episodeDragStart - current;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var dragged = _dragCandidateEpisode;
        _dragCandidateEpisode = null;
        _suppressNextEpisodeClick = true;

        try
        {
            var data = new DataObject(DragDropHelper.InternalEpisodeFormat, dragged);
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
        }
        finally
        {
            ClearEpisodeDropIndicators();
            _suppressNextEpisodeClick = false;
        }
    }

    private void EpisodeRow_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragDropHelper.InternalEpisodeFormat))
            return;

        ClearEpisodeDropIndicators();

        if (sender is FrameworkElement { DataContext: MediaItemViewModel target } fe &&
            e.Data.GetData(DragDropHelper.InternalEpisodeFormat) is MediaItemViewModel dragged &&
            !ReferenceEquals(dragged, target))
        {
            bool insertAfter = e.GetPosition(fe).Y >= fe.ActualHeight * 0.5;
            target.IsDropTargetBefore = !insertAfter;
            target.IsDropTargetAfter = insertAfter;
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void EpisodeRow_DragLeave(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragDropHelper.InternalEpisodeFormat))
            return;

        if (sender is FrameworkElement { DataContext: MediaItemViewModel target })
        {
            target.IsDropTargetBefore = false;
            target.IsDropTargetAfter = false;
        }
    }

    private void EpisodeRow_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragDropHelper.InternalEpisodeFormat))
            return;

        e.Handled = true;
        ClearEpisodeDropIndicators();

        if (_vm.SelectedPlaylist is null) return;
        if (sender is FrameworkElement { DataContext: MediaItemViewModel target } fe &&
            e.Data.GetData(DragDropHelper.InternalEpisodeFormat) is MediaItemViewModel dragged)
        {
            bool insertAfter = e.GetPosition(fe).Y >= fe.ActualHeight * 0.5;
            CommitEpisodeReorder(_vm.SelectedPlaylist, dragged, target, insertAfter);
        }
    }

    private void EpisodesListBox_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragDropHelper.InternalEpisodeFormat))
            return;

        ClearEpisodeDropIndicators();
        if (_vm.SelectedPlaylist is { Items.Count: > 0 } pl &&
            e.Data.GetData(DragDropHelper.InternalEpisodeFormat) is MediaItemViewModel dragged &&
            !ReferenceEquals(dragged, pl.Items[^1]))
        {
            pl.Items[^1].IsDropTargetAfter = true;
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void EpisodesListBox_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragDropHelper.InternalEpisodeFormat))
            return;

        e.Handled = true;
        ClearEpisodeDropIndicators();

        if (_vm.SelectedPlaylist is { Items.Count: > 0 } pl &&
            e.Data.GetData(DragDropHelper.InternalEpisodeFormat) is MediaItemViewModel dragged)
        {
            CommitEpisodeReorder(pl, dragged, pl.Items[^1], insertAfter: true);
        }
    }

    private void CommitEpisodeReorder(PlaylistViewModel pl, MediaItemViewModel dragged, MediaItemViewModel target, bool insertAfter)
    {
        if (!_vm.ReorderEpisode(pl, dragged, target, insertAfter))
            return;

        _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
        _vm.MemoryStatusText = $"Saved {DateTime.Now:HH:mm:ss}";
        _vm.StatusMessage = $"Moved \"{dragged.Title}\" to position #{dragged.DisplayIndex}";
    }

    private void ClearEpisodeDropIndicators()
    {
        if (_vm.SelectedPlaylist is null) return;
        foreach (var item in _vm.SelectedPlaylist.Items)
        {
            item.IsDropTargetBefore = false;
            item.IsDropTargetAfter = false;
        }
    }
}
using System.Windows;
using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;

namespace BRPLAYER.Helpers;

public static class Phase31Verifier
{
    public static string RunAllChecks()
    {
        // 1. Verify NoteEditorDialog Play button visibility & PlayRequested event
        var addDlg = new NoteEditorDialog(42.0, null, isEditMode: false, isModal: false);
        var editDlg = new NoteEditorDialog(125.0, "نکته آزمایشی فارسی", isEditMode: true, isModal: false, contextLabel: "#131 Test");
        bool playFired = false;
        editDlg.PlayRequested += () => playFired = true;
        editDlg.PlayNoteButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        bool notePlayBtnOk = addDlg.PlayNoteButton.Visibility == Visibility.Collapsed &&
                             editDlg.PlayNoteButton.Visibility == Visibility.Visible &&
                             playFired;

        // 2. Verify IsTimestampInHighlight boundary & exit detection
        var segs = new List<VideoSegment>();
        SegmentTimelineService.PaintRange(segs, VideoSegmentKind.Highlight, 20.0, 50.0, 200.0);
        bool hlInsideOk = SegmentTimelineService.IsTimestampInHighlight(segs, 35.0) &&
                          !SegmentTimelineService.IsTimestampInHighlight(segs, 80.0);

        // 3. Verify MainViewModel mode switch properties
        var vm = new MainViewModel();
        bool modeInitialOk = vm.IsFullCourseMode && !vm.IsHighlightsOnly && vm.PlayHlButtonLabel == "Play HL";
        vm.SegmentMode = SegmentPlaybackMode.HighlightsOnly;
        bool modeHlOk = !vm.IsFullCourseMode && vm.IsHighlightsOnly && vm.PlayHlButtonLabel == "Playing HL";

        // 4. Verify CourseAnnotationsOverlay & SegmentEditorTrack accept IsHighlightsMode cleanly
        var ca = new CourseAnnotationsOverlay { Maximum = 100, IsHighlightsMode = true };
        var st = new SegmentEditorTrack { Maximum = 100, IsHighlightsMode = true };
        var reel = new CourseHighlightsReelTrack { TotalDuration = 30 };
        bool controlsOk = ca.IsHighlightsMode && st.IsHighlightsMode && reel is not null;

        return $"NotePlayBtn:{notePlayBtnOk} | HighlightBounds:{hlInsideOk} | ModeToggle:{modeInitialOk && modeHlOk} | SpotlightControls:{controlsOk}";
    }
}

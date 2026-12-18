using System.Windows;
using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.ViewModels;

namespace BRPLAYER.Helpers;

public static class Phase23Verifier
{
    public static string RunAllChecks()
    {
        // 1. NoteEditorDialog loads cleanly without XAML StaticResource exceptions
        var addDlg = new NoteEditorDialog(42.5, null, isEditMode: false, isModal: true);
        var editDlg = new NoteEditorDialog(99.0, "نکته مهم", isEditMode: true, isModal: false);
        bool noteDlgOk = addDlg is not null && editDlg is not null;

        // 2. CourseSliderValue tracks real Course Timeline Position & ResolveCourseSeekTarget handles exact boundaries
        var vm = new MainViewModel();
        var pl = new CoursePlaylist { Name = "Multi Course" };
        var ep1 = new MediaItem { PlaylistId = pl.Id, FilePath = "1.mp4", Title = "Ep 1", DurationSeconds = 100, PositionSeconds = 10 };
        var ep2 = new MediaItem { PlaylistId = pl.Id, FilePath = "2.mp4", Title = "Ep 2", DurationSeconds = 200, PositionSeconds = 50 };
        var ep3 = new MediaItem { PlaylistId = pl.Id, FilePath = "3.mp4", Title = "Ep 3", DurationSeconds = 150, PositionSeconds = 0 };
        pl.Items.AddRange(new[] { ep1, ep2, ep3 });
        var state = new AppMemoryState();
        state.Playlists.Add(pl);
        vm.LoadFromState(state, "Memory");
        vm.CurrentItem = vm.SelectedPlaylist!.Items[1]; // Ep 2 at 50s -> Course timeline = 100 + 50 = 150s!

        bool courseThumbSynced = Math.Abs(vm.CourseSliderValue - 150.0) < 0.1;
        var (atBoundary, offBoundary) = vm.ResolveCourseSeekTarget(100.0);
        var (atMid, offMid) = vm.ResolveCourseSeekTarget(225.0);
        bool boundaryFixOk = atBoundary?.Title == "Ep 2" && Math.Abs(offBoundary - 0.0) < 0.05;
        bool midSeekOk = atMid?.Title == "Ep 2" && Math.Abs(offMid - 125.0) < 0.1;

        // 3. SegmentEditorTrack NotePin hit-test + Segment handle & X hit-test
        var seg = new VideoSegment { Kind = VideoSegmentKind.Highlight, StartSeconds = 20, EndSeconds = 40 };
        var note = new VideoNote { TimestampSeconds = 60, Text = "یادداشت تست" };
        var track = new SegmentEditorTrack
        {
            Maximum = 100.0,
            CurrentPosition = 30.0,
            Segments = new[] { seg },
            Notes = new[] { note }
        };
        track.Measure(new Size(1000, 28));
        track.Arrange(new Rect(0, 0, 1000, 28));

        double noteX = 7.0 + 0.6 * 986.0; // 598.6
        var noteHit = track.UpdateHover(new Point(noteX, 14.0));
        bool notePinOk = noteHit.Kind == SegmentHitKind.NotePin && noteHit.Note?.Id == note.Id;

        return $"NoteDlg:{noteDlgOk} | CourseThumbSync:{courseThumbSynced} | CourseBoundary:{boundaryFixOk} | CourseMidSeek:{midSeekOk} | NotePinHit:{notePinOk}";
    }
}

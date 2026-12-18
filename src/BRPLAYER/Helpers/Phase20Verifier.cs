using System.Windows;
using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.ViewModels;

namespace BRPLAYER.Helpers;

public static class Phase20Verifier
{
    public static string RunAllChecks()
    {
        var vm = new MainViewModel();
        var singlePl = new CoursePlaylist { Name = "Single Course" };
        singlePl.Items.Add(new MediaItem { PlaylistId = singlePl.Id, FilePath = "one.mp4", Title = "One", DurationSeconds = 1000 });
        var multiPl = new CoursePlaylist { Name = "Multi Course" };
        multiPl.Items.Add(new MediaItem { PlaylistId = multiPl.Id, FilePath = "a.mp4", Title = "A", DurationSeconds = 500 });
        multiPl.Items.Add(new MediaItem { PlaylistId = multiPl.Id, FilePath = "b.mp4", Title = "B", DurationSeconds = 500 });

        var state = new AppMemoryState();
        state.Playlists.AddRange(new[] { singlePl, multiPl });
        vm.LoadFromState(state, "Memory");
        bool singleHidesCourseBar = !vm.IsMultiFileCourse;
        vm.SelectedPlaylist = vm.Playlists[1];
        bool multiShowsCourseBar = vm.IsMultiFileCourse;

        var seg = new VideoSegment { Kind = VideoSegmentKind.Skip, StartSeconds = 20, EndSeconds = 40 };
        var track = new SegmentEditorTrack
        {
            Maximum = 100.0,
            CurrentPosition = 30.0,
            Segments = new[] { seg }
        };
        track.Measure(new Size(1000, 26));
        track.Arrange(new Rect(0, 0, 1000, 26));

        var bodyHit = track.UpdateHover(new Point(250.0, 13.0));
        var leftHit = track.UpdateHover(new Point(204.2, 13.0));
        var rightHit = track.UpdateHover(new Point(401.4, 13.0));
        var deleteHit = track.UpdateHover(new Point(302.8, 13.0));

        bool bodyOk = bodyHit.Kind == SegmentHitKind.SegmentBody && bodyHit.Segment?.Id == seg.Id;
        bool leftOk = leftHit.Kind == SegmentHitKind.LeftHandle;
        bool rightOk = rightHit.Kind == SegmentHitKind.RightHandle;
        bool deleteOk = deleteHit.Kind == SegmentHitKind.DeleteButton && deleteHit.Segment?.Id == seg.Id;

        return $"SingleVideoHidesCourseBar:{singleHidesCourseBar} | MultiVideoShowsCourseBar:{multiShowsCourseBar} | TrackBody:{bodyOk} | LeftHandle:{leftOk} | RightHandle:{rightOk} | DeleteX:{deleteOk}";
    }
}

using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;

namespace BRPLAYER.Helpers;

public static class Phase24Verifier
{
    public static string RunAllChecks()
    {
        var pl1 = new CoursePlaylist { Name = "Multi-Episode Course" };
        var ep1 = new MediaItem { PlaylistId = pl1.Id, FilePath = "1.mp4", Title = "Ep 1", DurationSeconds = 120 };
        var ep2 = new MediaItem { PlaylistId = pl1.Id, FilePath = "2.mp4", Title = "Ep 2 (No HL)", DurationSeconds = 180 };
        var ep3 = new MediaItem { PlaylistId = pl1.Id, FilePath = "3.mp4", Title = "Ep 3", DurationSeconds = 200 };
        SegmentTimelineService.PaintRange(ep1.Segments, VideoSegmentKind.Highlight, 10, 25, 120);
        SegmentTimelineService.PaintRange(ep1.Segments, VideoSegmentKind.Highlight, 50, 70, 120);
        SegmentTimelineService.PaintRange(ep3.Segments, VideoSegmentKind.Highlight, 30, 60, 200);
        pl1.Items.AddRange(new[] { ep1, ep2, ep3 });

        var pl2 = new CoursePlaylist { Name = "Audio Course" };
        var a1 = new MediaItem { PlaylistId = pl2.Id, FilePath = "track1.mp3", Title = "Track 1", DurationSeconds = 300 };
        SegmentTimelineService.PaintRange(a1.Segments, VideoSegmentKind.Highlight, 20, 80, 300);
        pl2.Items.Add(a1);

        // 1. Course-wide stats (3 clips across 2 files, 65s total, not all-audio; pl2 is all-audio)
        var s1 = SegmentTimelineService.GetCourseHighlightStats(pl1);
        var s2 = SegmentTimelineService.GetCourseHighlightStats(pl2);
        bool statsOk = s1.TotalHighlightClips == 3 &&
                       s1.HighlightedFileCount == 2 &&
                       Math.Abs(s1.TotalHighlightSeconds - 65.0) < 0.1 &&
                       !s1.IsAllAudioSources &&
                       s2.TotalHighlightClips == 1 &&
                       s2.IsAllAudioSources;

        // 2. Cross-episode jump: after ep1 skips ep2 (no HL) and lands directly on ep3 @ 30s; after ep3 returns null
        var nextFromEp1 = SegmentTimelineService.FindNextHighlightedItemAfter(pl1, ep1.Id, requireFileExistsOnDisk: false);
        var nextFromEp3 = SegmentTimelineService.FindNextHighlightedItemAfter(pl1, ep3.Id, requireFileExistsOnDisk: false);
        var firstOverall = SegmentTimelineService.FindFirstHighlightedItem(pl1, requireFileExistsOnDisk: false);
        bool traversalOk = nextFromEp1?.Item.Id == ep3.Id &&
                           Math.Abs((nextFromEp1?.StartSeconds ?? -1) - 30.0) < 0.1 &&
                           nextFromEp3 is null &&
                           firstOverall?.Item.Id == ep1.Id &&
                           Math.Abs((firstOverall?.StartSeconds ?? -1) - 10.0) < 0.1;

        // 3. Temporary Skip bypass resets cleanly to ApplySkips when switching courses
        var vm = new MainViewModel();
        var state = new AppMemoryState();
        state.Playlists.AddRange(new[] { pl1, pl2 });
        vm.LoadFromState(state, "Memory");
        vm.SegmentMode = SegmentPlaybackMode.IgnoreSkips;
        bool tempLabelOk = vm.SkipsToggleLabel.Contains("Temp");
        vm.SelectedPlaylist = vm.Playlists[1];
        bool resetOnSwitchOk = vm.SegmentMode == SegmentPlaybackMode.ApplySkips && vm.CourseHighlightCount == 1;

        return $"CourseStats:{statsOk} | CrossEpisodeJump:{traversalOk} | TempSkipLabel:{tempLabelOk} | ResetSkipOnCourseSwitch:{resetOnSwitchOk}";
    }
}

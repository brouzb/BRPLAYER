using System.Windows;
using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase32Verifier
{
    public static string RunAllChecks()
    {
        var pl = new CoursePlaylist { Name = "Safety Test" };
        var ep1 = new MediaItem { PlaylistId = pl.Id, FilePath = "1.mp4", Title = "Lesson 1", DurationSeconds = 120 };
        var ep2 = new MediaItem { PlaylistId = pl.Id, FilePath = "2.mp4", Title = "Lesson 2", DurationSeconds = 180 };
        SegmentTimelineService.PaintRange(ep1.Segments, VideoSegmentKind.Highlight, 10, 30, 120); // 20s
        SegmentTimelineService.PaintRange(ep2.Segments, VideoSegmentKind.Highlight, 40, 80, 180); // 40s
        pl.Items.AddRange(new[] { ep1, ep2 });

        var reel = SegmentTimelineService.BuildCourseHighlightReel(pl);
        var track = new CourseHighlightsReelTrack
        {
            Items = reel,
            TotalDuration = 60.0,
            CurrentReelPosition = 25.0,
            IsHighlightsMode = true
        };
        track.Measure(new Size(618, 28)); // PadX=9 -> usable=600 -> Clip1=[9..209], Clip2=[209..609]
        track.Arrange(new Rect(0, 0, 618, 28));

        // 1. Seekbar X-to-timestamp scrub mapping across clips
        bool map1 = track.TryMapXToSeekTarget(109.0, out var c1, out double loc1, out double r1) &&
                    c1?.SegmentId == reel[0].SegmentId && Math.Abs(loc1 - 20.0) < 0.2 && Math.Abs(r1 - 10.0) < 0.2;
        bool map2 = track.TryMapXToSeekTarget(409.0, out var c2, out double loc2, out double r2) &&
                    c2?.SegmentId == reel[1].SegmentId && Math.Abs(loc2 - 60.0) < 0.2 && Math.Abs(r2 - 40.0) < 0.2;

        // 2. Center of clip is ALWAYS ClipBody (safe seek!), NEVER DeleteButton!
        var centerHit = track.UpdateHover(new Point(409.0, 14.0));
        bool centerIsSafeSeek = centerHit.Kind == ReelHitKind.ClipBody;

        // 3. Delete (×) is safely tucked in the top-right corner (X2 - 9 = 600, Y = 7)
        var cornerDelHit = track.UpdateHover(new Point(600.0, 7.0));
        bool cornerDeleteFound = cornerDelHit.Kind == ReelHitKind.DeleteButton;

        return $"ScrubMap:{map1 && map2} | CenterSafeSeek:{centerIsSafeSeek} | CornerHoldX:{cornerDeleteFound}";
    }
}

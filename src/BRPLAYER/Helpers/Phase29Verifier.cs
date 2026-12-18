using System.Windows;
using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase29Verifier
{
    public static string RunAllChecks()
    {
        var pl = new CoursePlaylist { Name = "Civil Course" };
        var ep1 = new MediaItem { PlaylistId = pl.Id, FilePath = "1.mp4", Title = "Ep 1", DurationSeconds = 120 };
        var ep2 = new MediaItem { PlaylistId = pl.Id, FilePath = "2.mp4", Title = "Ep 2", DurationSeconds = 200 };
        SegmentTimelineService.PaintRange(ep1.Segments, VideoSegmentKind.Highlight, 10, 30, 120); // 20s
        SegmentTimelineService.PaintRange(ep2.Segments, VideoSegmentKind.Highlight, 40, 80, 200); // 40s
        pl.Items.AddRange(new[] { ep1, ep2 });

        // 1. Reel compilation & playhead mapping
        var reel = SegmentTimelineService.BuildCourseHighlightReel(pl);
        bool reelBuildOk = reel.Count == 2 &&
                           Math.Abs(reel[0].ReelStartSeconds - 0.0) < 0.05 &&
                           Math.Abs(reel[0].ReelEndSeconds - 20.0) < 0.05 &&
                           Math.Abs(reel[1].ReelStartSeconds - 20.0) < 0.05 &&
                           Math.Abs(reel[1].ReelEndSeconds - 60.0) < 0.05;

        double mappedPos = SegmentTimelineService.MapToCourseReelPosition(reel, ep2.Id, 55.0); // 20 + 15 = 35s
        bool playheadMapOk = Math.Abs(mappedPos - 35.0) < 0.1;

        // 2. CourseHighlightsReelTrack hit-testing (ClipBody, Left/Right Handles, X Delete)
        var track = new CourseHighlightsReelTrack
        {
            Items = reel,
            TotalDuration = 60.0,
            CurrentReelPosition = mappedPos
        };
        track.Measure(new Size(612, 26)); // PadX=6 -> usable=600 -> Clip1=[6..206], Clip2=[206..606]
        track.Arrange(new Rect(0, 0, 612, 26));

        var bodyHit = track.UpdateHover(new Point(320.0, 13.0));
        var delHit = track.UpdateHover(new Point(406.0, 13.0)); // mid of [206..606] is 406
        var leftHit = track.UpdateHover(new Point(206.0, 13.0));
        var rightHit = track.UpdateHover(new Point(606.0, 13.0));

        bool hitOk = bodyHit.Kind == ReelHitKind.ClipBody && bodyHit.Clip?.SegmentId == reel[1].SegmentId &&
                     delHit.Kind == ReelHitKind.DeleteButton &&
                     leftHit.Kind == ReelHitKind.LeftHandle &&
                     rightHit.Kind == ReelHitKind.RightHandle;

        // 3. Lean export args & Whole-Course-only dialog instantiation
        var sampleClip = new HighlightClipSpec("v.mp4", "Ep 1", 10, 30, false);
        string leanArgs = HighlightExportService.BuildClipNormalizeArgs(sampleClip, ExportFormat.VideoMp4_720p, "out.mp4");
        bool leanArgsOk = leanArgs.Contains("-threads 2") &&
                          leanArgs.Contains("-preset superfast") &&
                          leanArgs.Contains("-crf 26") &&
                          leanArgs.Contains("-r 24");

        var dlg = new ExportHighlightsDialog(pl);
        bool dlgOk = dlg is not null;

        return $"ReelBuild:{reelBuildOk} | PlayheadMap:{playheadMapOk} | ReelHitTest:{hitOk} | LeanExportArgs:{leanArgsOk} | Dialog:{dlgOk}";
    }
}


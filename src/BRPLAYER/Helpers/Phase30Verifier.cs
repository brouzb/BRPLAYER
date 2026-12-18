using System.Windows;
using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase30Verifier
{
    public static string RunAllChecks()
    {
        var pl = new CoursePlaylist { Name = "Course Bar Test" };
        var ep1 = new MediaItem { PlaylistId = pl.Id, FilePath = "1.mp4", Title = "Ep 1", DurationSeconds = 100 };
        var ep2 = new MediaItem { PlaylistId = pl.Id, FilePath = "2.mp4", Title = "Ep 2", DurationSeconds = 100 };
        SegmentTimelineService.PaintRange(ep1.Segments, VideoSegmentKind.Highlight, 20, 40, 100);
        SegmentTimelineService.PaintRange(ep2.Segments, VideoSegmentKind.Skip, 30, 50, 100);
        ep2.Notes.Add(new VideoNote { TimestampSeconds = 60, Text = "نکته خط اول کل دوره\nخط دوم" });
        pl.Items.AddRange(new[] { ep1, ep2 });

        var (cSegs, cNotes) = SegmentTimelineService.BuildCourseTimelineAnnotations(pl);
        bool mapOk = cSegs.Count == 2 &&
                     Math.Abs(cSegs[0].CourseStartSeconds - 20.0) < 0.1 &&
                     Math.Abs(cSegs[1].CourseStartSeconds - 130.0) < 0.1 &&
                     cNotes.Count == 1 &&
                     Math.Abs(cNotes[0].CourseTimestampSeconds - 160.0) < 0.1;

        var overlay = new CourseAnnotationsOverlay
        {
            Maximum = 200.0,
            Segments = cSegs,
            Notes = cNotes
        };
        overlay.Measure(new Size(1014, 36)); // usable = 1000
        overlay.Arrange(new Rect(0, 0, 1014, 36));

        // Note at 160/200 = 0.8 -> x = 7 + 800 = 807; Highlight at 30/200 = 0.15 -> x = 157; Skip at 140/200 = 0.7 -> x = 707
        var (noteHit, _) = overlay.UpdateHover(new Point(807.0, 8.0));
        var (_, hlHit) = overlay.UpdateHover(new Point(157.0, 26.0));
        var (_, skipHit) = overlay.UpdateHover(new Point(707.0, 26.0));

        bool noteHitOk = noteHit.Item?.Note.FirstLine.StartsWith("نکته خط اول") == true;
        bool hlHitOk = hlHit?.Kind == VideoSegmentKind.Highlight && hlHit.EpisodeNumber == 1;
        bool skipHitOk = skipHit?.Kind == VideoSegmentKind.Skip && skipHit.EpisodeNumber == 2;

        return $"CourseMap:{mapOk} | CourseNoteBubble:{noteHitOk} | CourseHighlight:{hlHitOk} | CourseSkip:{skipHitOk}";
    }
}

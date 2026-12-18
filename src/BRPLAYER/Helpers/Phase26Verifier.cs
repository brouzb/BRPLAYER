using System.Windows;
using BRPLAYER.Controls;
using BRPLAYER.Models;

namespace BRPLAYER.Helpers;

public static class Phase26Verifier
{
    public static string RunAllChecks()
    {
        var n1 = new VideoNote { TimestampSeconds = 25.0, Text = "نکته خط اول\nتوضیح خط دوم" };
        var n2 = new VideoNote { TimestampSeconds = 75.0, Text = "Second note" };

        var overlay = new SeekBarNotesOverlay
        {
            Maximum = 100.0,
            Notes = new[] { n1, n2 }
        };
        overlay.Measure(new Size(1000, 38));
        overlay.Arrange(new Rect(0, 0, 1000, 38));

        // usable = 986; x1 = 7 + 0.25*986 = 253.5; x2 = 7 + 0.75*986 = 746.5
        var hit1 = overlay.UpdateHover(new Point(253.5, 9.0));
        var hit2 = overlay.HitTestNote(new Point(746.5, 9.0));
        var miss = overlay.HitTestNote(new Point(500.0, 9.0));

        bool firstLineOk = n1.FirstLine.StartsWith("نکته خط اول") && !n1.FirstLine.Contains("خط دوم");
        bool hit1Ok = hit1.Note?.Id == n1.Id;
        bool hit2Ok = hit2.Note?.Id == n2.Id;
        bool missOk = miss.Note is null;

        return $"CommentBubble1:{hit1Ok} | CommentBubble2:{hit2Ok} | EmptyMiss:{missOk} | FirstLineOnly:{firstLineOk}";
    }
}

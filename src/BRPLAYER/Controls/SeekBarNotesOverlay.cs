using System.Windows;
using System.Windows.Media;
using BRPLAYER.Models;

namespace BRPLAYER.Controls;

public readonly record struct NoteHitResult(VideoNote? Note, double AnchorX)
{
    public static NoteHitResult None { get; } = new(null, 0.0);
}

/// <summary>
/// Renders unmistakable Cyan Comment Speech-Bubble icons directly above the VideoSlider track
/// with a pointer tail touching the exact timestamp second on the seekbar.
/// Supports crisp hover feedback, exact anchor coordinate reporting for the floating first-line
/// preview popup, and clean click hit-testing without obstructing normal seekbar scrubbing.
/// </summary>
public sealed class SeekBarNotesOverlay : FrameworkElement
{
    private const double ThumbHalf = 7.0;
    private const double BubbleTop = 2.0;
    private const double BubbleWidth = 17.0;
    private const double BubbleHeight = 13.0;
    private const double PointerTipY = 19.0;

    private static readonly Brush BubbleFill = CreateFrozenBrush(Color.FromArgb(245, 56, 189, 248));
    private static readonly Brush BubbleHoverFill = CreateFrozenBrush(Color.FromArgb(255, 125, 224, 255));
    private static readonly Pen BubbleBorderPen = CreateFrozenPen(Color.FromArgb(230, 12, 22, 32), 1.1);
    private static readonly Pen BubbleHoverBorderPen = CreateFrozenPen(Color.FromArgb(255, 255, 255, 255), 1.3);
    private static readonly Pen InnerLinePen = CreateFrozenPen(Color.FromArgb(235, 14, 22, 30), 1.35);
    private static readonly Pen TrackTickPen = CreateFrozenPen(Color.FromArgb(210, 100, 210, 255), 1.8);
    private static readonly Pen TrackTickHoverPen = CreateFrozenPen(Color.FromArgb(255, 255, 255, 255), 2.2);

    private string? _hoveredNoteId;

    public static readonly DependencyProperty NotesProperty =
        DependencyProperty.Register(
            nameof(Notes),
            typeof(IReadOnlyList<VideoNote>),
            typeof(SeekBarNotesOverlay),
            new FrameworkPropertyMetadata(Array.Empty<VideoNote>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(
            nameof(Maximum),
            typeof(double),
            typeof(SeekBarNotesOverlay),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<VideoNote> Notes
    {
        get => (IReadOnlyList<VideoNote>)GetValue(NotesProperty);
        set => SetValue(NotesProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public NoteHitResult UpdateHover(Point pt)
    {
        var hit = HitTestNote(pt);
        string? nextId = hit.Note?.Id;
        if (nextId != _hoveredNoteId)
        {
            _hoveredNoteId = nextId;
            InvalidateVisual();
        }
        return hit;
    }

    public void ClearHover()
    {
        if (_hoveredNoteId is not null)
        {
            _hoveredNoteId = null;
            InvalidateVisual();
        }
    }

    public NoteHitResult HitTestNote(Point pt)
    {
        var list = Notes;
        double max = Maximum;
        double width = ActualWidth;
        if (list is null || list.Count == 0 || max <= 0.01 || width <= ThumbHalf * 2.0)
            return NoteHitResult.None;

        double usable = width - (ThumbHalf * 2.0);
        bool inBubbleBand = pt.Y >= 0.0 && pt.Y <= PointerTipY + 3.0;
        double radiusX = inBubbleBand ? (BubbleWidth * 0.5 + 3.0) : 6.0;

        VideoNote? best = null;
        double bestX = 0.0;
        double bestDist = radiusX;

        for (int i = 0; i < list.Count; i++)
        {
            double px = ComputeNoteX(list[i].TimestampSeconds, max, usable);
            double dist = Math.Abs(pt.X - px);
            if (dist <= bestDist)
            {
                bestDist = dist;
                best = list[i];
                bestX = px;
            }
        }

        return best is not null ? new NoteHitResult(best, bestX) : NoteHitResult.None;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var list = Notes;
        double max = Maximum;
        double width = ActualWidth;
        double height = ActualHeight;
        if (list is null || list.Count == 0 || max <= 0.01 || width <= ThumbHalf * 2.0)
            return;

        double usable = width - (ThumbHalf * 2.0);
        VideoNote? hovered = null;
        double hoveredX = 0.0;

        for (int i = 0; i < list.Count; i++)
        {
            var note = list[i];
            double x = ComputeNoteX(note.TimestampSeconds, max, usable);
            if (note.Id == _hoveredNoteId)
            {
                hovered = note;
                hoveredX = x;
                continue;
            }
            DrawCommentBubble(dc, x, height, isHovered: false);
        }

        if (hovered is not null)
            DrawCommentBubble(dc, hoveredX, height, isHovered: true);
    }

    private static double ComputeNoteX(double timestampSec, double max, double usable) =>
        ThumbHalf + Math.Clamp(timestampSec / max, 0.0, 1.0) * usable;

    private static void DrawCommentBubble(DrawingContext dc, double x, double height, bool isHovered)
    {
        // Crisp vertical pin line down across the blue seekbar track
        dc.DrawLine(isHovered ? TrackTickHoverPen : TrackTickPen, new Point(x, PointerTipY - 1.0), new Point(x, height - 3.0));

        double w = isHovered ? BubbleWidth + 2.0 : BubbleWidth;
        double h = isHovered ? BubbleHeight + 1.0 : BubbleHeight;
        double top = isHovered ? BubbleTop - 0.5 : BubbleTop;
        double left = x - (w * 0.5);
        double bottom = top + h;

        Brush fill = isHovered ? BubbleHoverFill : BubbleFill;
        Pen border = isHovered ? BubbleHoverBorderPen : BubbleBorderPen;

        // Pointer triangle touching the seekbar
        var tail = new StreamGeometry();
        using (var ctx = tail.Open())
        {
            ctx.BeginFigure(new Point(x - 3.2, bottom - 1.0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(x + 3.2, bottom - 1.0), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(x, PointerTipY + 1.5), isStroked: true, isSmoothJoin: false);
        }
        tail.Freeze();
        dc.DrawGeometry(fill, border, tail);

        // Rounded speech-bubble body
        dc.DrawRoundedRectangle(fill, border, new Rect(left, top, w, h), 4.0, 4.0);

        // Cover the top seam of the pointer tail seamlessly
        dc.DrawRectangle(fill, null, new Rect(x - 2.6, bottom - 1.6, 5.2, 2.0));

        // Two crisp mini comment-text lines inside the bubble so the icon is instantly recognizable
        double line1Y = top + (h * 0.37);
        double line2Y = top + (h * 0.67);
        dc.DrawLine(InnerLinePen, new Point(left + 3.6, line1Y), new Point(left + w - 3.6, line1Y));
        dc.DrawLine(InnerLinePen, new Point(left + 3.6, line2Y), new Point(left + w - 6.2, line2Y));
    }

    private static Brush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen CreateFrozenPen(Color c, double thickness)
    {
        var p = new Pen(CreateFrozenBrush(c), thickness);
        p.Freeze();
        return p;
    }
}

using System.Windows;
using System.Windows.Media;
using BRPLAYER.Models;

namespace BRPLAYER.Controls;

public readonly record struct CourseNoteHitResult(CourseTimelineNote? Item, double AnchorX)
{
    public static CourseNoteHitResult None { get; } = new(null, 0.0);
}

/// <summary>
/// Renders all course-wide Highlights (Gold), Skips (Crimson Red), and Comment Bubbles (Cyan)
/// directly on the Whole-Course Seekbar. When IsHighlightsMode is active, non-highlighted ranges
/// are gently dimmed so ONLY the highlighted sections are visually spotlighted.
/// </summary>
public sealed class CourseAnnotationsOverlay : FrameworkElement
{
    private const double ThumbHalf = 7.0;
    private const double BubbleTop = 1.5;
    private const double BubbleWidth = 15.0;
    private const double BubbleHeight = 11.5;
    private const double PointerTipY = 17.0;
    private const double MinBandWidth = 4.0;

    private static readonly Brush DimVeilBrush = CreateFrozenBrush(Color.FromArgb(148, 10, 10, 14));
    private static readonly Brush HighlightFill = CreateFrozenBrush(Color.FromArgb(235, 255, 214, 10));
    private static readonly Brush HighlightBrightFill = CreateFrozenBrush(Color.FromArgb(255, 255, 224, 52));
    private static readonly Brush HighlightHoverFill = CreateFrozenBrush(Color.FromArgb(255, 255, 238, 120));
    private static readonly Brush SkipFill = CreateFrozenBrush(Color.FromArgb(235, 255, 69, 58));
    private static readonly Brush SkipDimmedFill = CreateFrozenBrush(Color.FromArgb(72, 255, 69, 58));
    private static readonly Brush SkipHoverFill = CreateFrozenBrush(Color.FromArgb(255, 255, 110, 102));

    private static readonly Brush BubbleFill = CreateFrozenBrush(Color.FromArgb(245, 56, 189, 248));
    private static readonly Brush BubbleHoverFill = CreateFrozenBrush(Color.FromArgb(255, 145, 230, 255));
    private static readonly Pen BubbleBorderPen = CreateFrozenPen(Color.FromArgb(230, 12, 22, 32), 1.0);
    private static readonly Pen BubbleHoverBorderPen = CreateFrozenPen(Color.FromArgb(255, 255, 255, 255), 1.25);
    private static readonly Pen InnerLinePen = CreateFrozenPen(Color.FromArgb(230, 14, 22, 30), 1.2);
    private static readonly Pen TrackTickPen = CreateFrozenPen(Color.FromArgb(205, 100, 210, 255), 1.6);
    private static readonly Pen TrackTickHoverPen = CreateFrozenPen(Color.FromArgb(255, 255, 255, 255), 2.0);
    private static readonly Pen BandOutlinePen = CreateFrozenPen(Color.FromArgb(215, 18, 18, 22), 0.9);
    private static readonly Pen HlSpotlightPen = CreateFrozenPen(Color.FromArgb(255, 255, 242, 160), 1.0);

    private string? _hoveredNoteId;
    private string? _hoveredSegId;

    public static readonly DependencyProperty SegmentsProperty =
        DependencyProperty.Register(
            nameof(Segments),
            typeof(IReadOnlyList<CourseTimelineSegment>),
            typeof(CourseAnnotationsOverlay),
            new FrameworkPropertyMetadata(Array.Empty<CourseTimelineSegment>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty NotesProperty =
        DependencyProperty.Register(
            nameof(Notes),
            typeof(IReadOnlyList<CourseTimelineNote>),
            typeof(CourseAnnotationsOverlay),
            new FrameworkPropertyMetadata(Array.Empty<CourseTimelineNote>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(
            nameof(Maximum),
            typeof(double),
            typeof(CourseAnnotationsOverlay),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsHighlightsModeProperty =
        DependencyProperty.Register(
            nameof(IsHighlightsMode),
            typeof(bool),
            typeof(CourseAnnotationsOverlay),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<CourseTimelineSegment> Segments
    {
        get => (IReadOnlyList<CourseTimelineSegment>)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public IReadOnlyList<CourseTimelineNote> Notes
    {
        get => (IReadOnlyList<CourseTimelineNote>)GetValue(NotesProperty);
        set => SetValue(NotesProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public bool IsHighlightsMode
    {
        get => (bool)GetValue(IsHighlightsModeProperty);
        set => SetValue(IsHighlightsModeProperty, value);
    }

    public (CourseNoteHitResult NoteHit, CourseTimelineSegment? SegmentHit) UpdateHover(Point pt)
    {
        var noteHit = HitTestNote(pt);
        CourseTimelineSegment? segHit = noteHit.Item is null ? HitTestSegment(pt) : null;

        string? nextNoteId = noteHit.Item?.Note.Id;
        string? nextSegId = segHit?.SegmentId;

        if (nextNoteId != _hoveredNoteId || nextSegId != _hoveredSegId)
        {
            _hoveredNoteId = nextNoteId;
            _hoveredSegId = nextSegId;
            InvalidateVisual();
        }
        return (noteHit, segHit);
    }

    public void ClearHover()
    {
        if (_hoveredNoteId is not null || _hoveredSegId is not null)
        {
            _hoveredNoteId = null;
            _hoveredSegId = null;
            InvalidateVisual();
        }
    }

    public CourseNoteHitResult HitTestNote(Point pt)
    {
        var list = Notes;
        double max = Maximum;
        double width = ActualWidth;
        if (list is null || list.Count == 0 || max <= 0.01 || width <= ThumbHalf * 2.0)
            return CourseNoteHitResult.None;

        double usable = width - (ThumbHalf * 2.0);
        bool inBubbleStrip = pt.Y >= 0.0 && pt.Y <= PointerTipY + 3.0;
        double radiusX = inBubbleStrip ? (BubbleWidth * 0.5 + 3.0) : 5.5;

        CourseTimelineNote? best = null;
        double bestX = 0.0;
        double bestDist = radiusX;

        for (int i = 0; i < list.Count; i++)
        {
            double px = ComputeX(list[i].CourseTimestampSeconds, max, usable);
            double dist = Math.Abs(pt.X - px);
            if (dist <= bestDist)
            {
                bestDist = dist;
                best = list[i];
                bestX = px;
            }
        }

        return best is not null ? new CourseNoteHitResult(best, bestX) : CourseNoteHitResult.None;
    }

    public CourseTimelineSegment? HitTestSegment(Point pt)
    {
        var list = Segments;
        double max = Maximum;
        double width = ActualWidth;
        double height = ActualHeight;
        if (list is null || list.Count == 0 || max <= 0.01 || width <= ThumbHalf * 2.0)
            return null;

        if (pt.Y < height - 20.0) return null;

        double usable = width - (ThumbHalf * 2.0);
        CourseTimelineSegment? best = null;
        double bestDist = double.MaxValue;

        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i];
            var (x1, x2) = ComputeBandBounds(s, max, width, usable);
            if (pt.X >= x1 - 2.5 && pt.X <= x2 + 2.5)
            {
                double mid = (x1 + x2) * 0.5;
                double d = Math.Abs(pt.X - mid);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = s;
                }
            }
        }
        return best;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double max = Maximum;
        double width = ActualWidth;
        double height = ActualHeight;
        if (max <= 0.01 || width <= ThumbHalf * 2.0)
            return;

        double usable = width - (ThumbHalf * 2.0);
        double trackCenterY = height - 10.0;
        bool hlMode = IsHighlightsMode;

        // Subtle veil over the track line when in Highlights Mode so gold highlights pop cleanly
        if (hlMode)
        {
            dc.DrawRoundedRectangle(DimVeilBrush, null, new Rect(ThumbHalf, trackCenterY - 4.5, usable, 9.0), 4.0, 4.0);
        }

        var segs = Segments;
        if (segs is not null && segs.Count > 0)
        {
            CourseTimelineSegment? hoveredSeg = null;
            for (int i = 0; i < segs.Count; i++)
            {
                var seg = segs[i];
                if (seg.SegmentId == _hoveredSegId)
                {
                    hoveredSeg = seg;
                    continue;
                }
                DrawSegmentBand(dc, seg, max, width, usable, trackCenterY, isHovered: false, hlMode);
            }

            if (hoveredSeg is not null)
                DrawSegmentBand(dc, hoveredSeg, max, width, usable, trackCenterY, isHovered: true, hlMode);
        }

        var notes = Notes;
        if (notes is not null && notes.Count > 0)
        {
            CourseTimelineNote? hoveredNote = null;
            double hoveredX = 0.0;

            for (int i = 0; i < notes.Count; i++)
            {
                var n = notes[i];
                double x = ComputeX(n.CourseTimestampSeconds, max, usable);
                if (n.Note.Id == _hoveredNoteId)
                {
                    hoveredNote = n;
                    hoveredX = x;
                    continue;
                }
                DrawCommentBubble(dc, x, height, isHovered: false);
            }

            if (hoveredNote is not null)
                DrawCommentBubble(dc, hoveredX, height, isHovered: true);
        }
    }

    private static double ComputeX(double seconds, double max, double usable) =>
        ThumbHalf + Math.Clamp(seconds / max, 0.0, 1.0) * usable;

    private static (double X1, double X2) ComputeBandBounds(CourseTimelineSegment seg, double max, double width, double usable)
    {
        double rawX1 = ComputeX(seg.CourseStartSeconds, max, usable);
        double rawX2 = ComputeX(seg.CourseEndSeconds, max, usable);
        double visW = Math.Max(MinBandWidth, rawX2 - rawX1);
        double mid = (rawX1 + rawX2) * 0.5;
        double x1 = Math.Clamp(mid - visW * 0.5, ThumbHalf, Math.Max(ThumbHalf, width - ThumbHalf - visW));
        return (x1, x1 + visW);
    }

    private static void DrawSegmentBand(
        DrawingContext dc,
        CourseTimelineSegment seg,
        double max,
        double width,
        double usable,
        double trackCenterY,
        bool isHovered,
        bool hlMode)
    {
        var (x1, x2) = ComputeBandBounds(seg, max, width, usable);
        bool isHl = seg.Kind == VideoSegmentKind.Highlight;
        double bandH = isHovered ? 9.0 : (hlMode && isHl ? 8.0 : 6.0);
        double top = trackCenterY - (bandH * 0.5);

        Brush fill = isHl
            ? (isHovered ? HighlightHoverFill : (hlMode ? HighlightBrightFill : HighlightFill))
            : (isHovered ? SkipHoverFill : (hlMode ? SkipDimmedFill : SkipFill));

        Pen outline = (hlMode && isHl) ? HlSpotlightPen : BandOutlinePen;
        dc.DrawRoundedRectangle(fill, outline, new Rect(x1, top, Math.Max(MinBandWidth, x2 - x1), bandH), 2.2, 2.2);
    }

    private static void DrawCommentBubble(DrawingContext dc, double x, double height, bool isHovered)
    {
        dc.DrawLine(isHovered ? TrackTickHoverPen : TrackTickPen, new Point(x, PointerTipY - 1.0), new Point(x, height - 3.0));

        double w = isHovered ? BubbleWidth + 2.0 : BubbleWidth;
        double h = isHovered ? BubbleHeight + 1.0 : BubbleHeight;
        double top = isHovered ? BubbleTop - 0.5 : BubbleTop;
        double left = x - (w * 0.5);
        double bottom = top + h;

        Brush fill = isHovered ? BubbleHoverFill : BubbleFill;
        Pen border = isHovered ? BubbleHoverBorderPen : BubbleBorderPen;

        var tail = new StreamGeometry();
        using (var ctx = tail.Open())
        {
            ctx.BeginFigure(new Point(x - 2.8, bottom - 0.8), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(x + 2.8, bottom - 0.8), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(x, PointerTipY + 1.2), isStroked: true, isSmoothJoin: false);
        }
        tail.Freeze();
        dc.DrawGeometry(fill, border, tail);

        dc.DrawRoundedRectangle(fill, border, new Rect(left, top, w, h), 3.5, 3.5);
        dc.DrawRectangle(fill, null, new Rect(x - 2.3, bottom - 1.4, 4.6, 1.8));

        double l1 = top + (h * 0.37);
        double l2 = top + (h * 0.67);
        dc.DrawLine(InnerLinePen, new Point(left + 3.0, l1), new Point(left + w - 3.0, l1));
        dc.DrawLine(InnerLinePen, new Point(left + 3.0, l2), new Point(left + w - 5.4, l2));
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

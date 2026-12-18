using System.Windows;
using System.Windows.Media;
using BRPLAYER.Models;

namespace BRPLAYER.Controls;

/// <summary>
/// High-performance vector overlay rendering crisp downward bookmark/chapter pins
/// directly along the Video and Course seek bars. Aligns pixel-for-pixel with
/// ComputeSliderValueFromMouse (7px thumb margin) and adapts density for large courses.
/// </summary>
public sealed class SeekBarMarkersOverlay : FrameworkElement
{
    private const double ThumbHalf = 7.0;
    private int _hoveredIndex = -1;

    public static readonly DependencyProperty MarkersProperty =
        DependencyProperty.Register(
            nameof(Markers),
            typeof(IReadOnlyList<SeekMarkerItem>),
            typeof(SeekBarMarkersOverlay),
            new FrameworkPropertyMetadata(Array.Empty<SeekMarkerItem>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(
            nameof(Maximum),
            typeof(double),
            typeof(SeekBarMarkersOverlay),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MarkerBrushProperty =
        DependencyProperty.Register(
            nameof(MarkerBrush),
            typeof(Brush),
            typeof(SeekBarMarkersOverlay),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveMarkerBrushProperty =
        DependencyProperty.Register(
            nameof(ActiveMarkerBrush),
            typeof(Brush),
            typeof(SeekBarMarkersOverlay),
            new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<SeekMarkerItem> Markers
    {
        get => (IReadOnlyList<SeekMarkerItem>)GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public Brush MarkerBrush
    {
        get => (Brush)GetValue(MarkerBrushProperty);
        set => SetValue(MarkerBrushProperty, value);
    }

    public Brush ActiveMarkerBrush
    {
        get => (Brush)GetValue(ActiveMarkerBrushProperty);
        set => SetValue(ActiveMarkerBrushProperty, value);
    }

    public SeekMarkerItem? UpdateHover(double mouseX, double hitRadius = 7.0)
    {
        int foundIdx = FindMarkerIndexAt(mouseX, hitRadius);
        if (foundIdx != _hoveredIndex)
        {
            _hoveredIndex = foundIdx;
            InvalidateVisual();
        }
        var list = Markers;
        return foundIdx >= 0 && list is not null && foundIdx < list.Count ? list[foundIdx] : null;
    }

    public void ClearHover()
    {
        if (_hoveredIndex != -1)
        {
            _hoveredIndex = -1;
            InvalidateVisual();
        }
    }

    public SeekMarkerItem? HitTestMarker(double mouseX, double hitRadius = 7.0)
    {
        int idx = FindMarkerIndexAt(mouseX, hitRadius);
        var list = Markers;
        return idx >= 0 && list is not null && idx < list.Count ? list[idx] : null;
    }

    private int FindMarkerIndexAt(double mouseX, double hitRadius)
    {
        var list = Markers;
        double max = Maximum;
        double width = ActualWidth;
        if (list is null || list.Count == 0 || max <= 0.01 || width <= ThumbHalf * 2.0)
            return -1;

        double usable = width - (ThumbHalf * 2.0);
        int bestIdx = -1;
        double bestDist = hitRadius;

        for (int i = 0; i < list.Count; i++)
        {
            double ratio = Math.Clamp(list[i].Position / max, 0.0, 1.0);
            double px = ThumbHalf + ratio * usable;
            double dist = Math.Abs(mouseX - px);
            if (dist <= bestDist)
            {
                bestDist = dist;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var list = Markers;
        double max = Maximum;
        double width = ActualWidth;
        double height = ActualHeight;
        if (list is null || list.Count == 0 || max <= 0.01 || width <= ThumbHalf * 2.0)
            return;

        double usable = width - (ThumbHalf * 2.0);
        double avgSpacing = usable / Math.Max(1, list.Count);
        bool denseMode = avgSpacing < 6.0;
        bool compactMode = !denseMode && avgSpacing < 12.0;

        Brush normalFill = MarkerBrush ?? Brushes.White;
        Brush subtleDenseFill = normalFill is SolidColorBrush scb ? new SolidColorBrush(Color.FromArgb(95, scb.Color.R, scb.Color.G, scb.Color.B)) : normalFill;
        if (subtleDenseFill.CanFreeze) subtleDenseFill.Freeze();
        Brush hoverFill = ActiveMarkerBrush ?? Brushes.DeepSkyBlue;
        var outlinePen = new Pen(new SolidColorBrush(Color.FromArgb(215, 20, 20, 22)), 0.9);
        outlinePen.Freeze();

        double centerY = height * 0.5;
        double lastDrawnX = double.NegativeInfinity;
        double minPixelGap = denseMode ? 3.0 : 0.0;

        for (int i = 0; i < list.Count; i++)
        {
            if (i == _hoveredIndex) continue; // Draw hovered marker last on top

            double ratio = Math.Clamp(list[i].Position / max, 0.0, 1.0);
            double x = ThumbHalf + ratio * usable;

            if (minPixelGap > 0 && (x - lastDrawnX) < minPixelGap && i < list.Count - 1)
                continue;

            lastDrawnX = x;

            if (denseMode)
                DrawTickMarker(dc, x, centerY, subtleDenseFill);
            else
                DrawBookmarkPin(dc, x, centerY, compactMode ? 2.2 : 3.1, compactMode ? 7.5 : 9.0, normalFill, outlinePen);
        }

        // Draw hovered bookmark prominently on top
        if (_hoveredIndex >= 0 && _hoveredIndex < list.Count)
        {
            double ratio = Math.Clamp(list[_hoveredIndex].Position / max, 0.0, 1.0);
            double x = ThumbHalf + ratio * usable;
            DrawBookmarkPin(dc, x, centerY, 3.8, 10.5, hoverFill, outlinePen);
        }
    }

    private static void DrawTickMarker(DrawingContext dc, double x, double centerY, Brush fill)
    {
        dc.DrawRoundedRectangle(fill, null, new Rect(x - 0.65, centerY - 3.5, 1.3, 7.0), 0.5, 0.5);
    }

    private static void DrawBookmarkPin(
        DrawingContext dc,
        double x,
        double centerY,
        double halfWidth,
        double pinHeight,
        Brush fill,
        Pen outline)
    {
        double topY = centerY - (pinHeight * 0.5) - 0.5;
        double shoulderY = topY + (pinHeight * 0.62);
        double tipY = topY + pinHeight;

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(x - halfWidth, topY), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(x + halfWidth, topY), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(x + halfWidth, shoulderY), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(x, tipY), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(x - halfWidth, shoulderY), isStroked: true, isSmoothJoin: false);
        }
        geom.Freeze();
        dc.DrawGeometry(fill, outline, geom);
    }
}


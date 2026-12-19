using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.Controls;

public enum ReelHitKind
{
    None = 0,
    ClipBody = 1,
    LeftHandle = 2,
    RightHandle = 3,
    DeleteButton = 4
}

public readonly record struct ReelHitResult(ReelHitKind Kind, CourseHighlightReelItem? Clip, int Index)
{
    public static ReelHitResult None { get; } = new(ReelHitKind.None, null, -1);
}

/// <summary>
/// Unified Whole-Course Highlights Seekbar with unmistakable NLE-grade trimming affordances:
/// - Visible physical gap between adjacent clips so Left/Right trim edges never collide
/// - Exclusive target clip highlight + neighbor dimming during edge hover or drag
/// - Inward bracket trim handles ([ / ]) in bright Sky Cyan on the active edge + live floating trim callout
/// - Always-visible round draggable Playhead Thumb + smooth click-and-drag scrubbing
/// - Safe 0.85s Press-and-Hold Delete (×) with radial progress ring + Undo support
/// </summary>
public sealed class CourseHighlightsReelTrack : FrameworkElement
{
    private const double PadX = 9.0;
    private const double MinClipVisualWidth = 18.0;
    private const double DeleteRadius = 6.2;
    private const double HoldDeleteDurationMs = 850.0;

    private static readonly Brush TrackChannelBg = CreateFrozenBrush(Color.FromRgb(20, 18, 14));
    private static readonly Pen TrackChannelPen = CreateFrozenPen(Color.FromRgb(74, 62, 24), 1.0);

    // Played (vivid gold) vs. Unplayed (soft translucent gold) -> instant seekbar affordance
    private static readonly Brush PlayedEvenFill = CreateFrozenBrush(Color.FromArgb(245, 255, 214, 10));
    private static readonly Brush PlayedOddFill = CreateFrozenBrush(Color.FromArgb(228, 232, 186, 18));
    private static readonly Brush UnplayedEvenFill = CreateFrozenBrush(Color.FromArgb(132, 255, 214, 10));
    private static readonly Brush UnplayedOddFill = CreateFrozenBrush(Color.FromArgb(98, 224, 174, 12));
    private static readonly Brush HoverTintFill = CreateFrozenBrush(Color.FromArgb(38, 255, 255, 255));
    private static readonly Brush DimNeighborOverlay = CreateFrozenBrush(Color.FromArgb(150, 10, 10, 14));

    private static readonly Brush PassiveHandleFill = CreateFrozenBrush(Color.FromArgb(190, 235, 235, 240));
    private static readonly Brush ActiveEdgeHandleFill = CreateFrozenBrush(Color.FromRgb(56, 189, 248));
    private static readonly Brush ActiveEdgeChevronFill = CreateFrozenBrush(Color.FromRgb(12, 18, 24));
    private static readonly Brush DeleteBg = CreateFrozenBrush(Color.FromArgb(220, 48, 26, 26));
    private static readonly Brush DeleteHoverBg = CreateFrozenBrush(Color.FromArgb(245, 195, 42, 34));
    private static readonly Brush ThumbFill = CreateFrozenBrush(Color.FromRgb(255, 255, 255));
    private static readonly Brush ThumbIdleFill = CreateFrozenBrush(Color.FromArgb(220, 245, 236, 196));
    private static readonly Brush NoteDotFill = CreateFrozenBrush(Color.FromArgb(255, 100, 210, 255));

    private static readonly Pen DarkOutlinePen = CreateFrozenPen(Color.FromArgb(235, 12, 12, 15), 1.1);
    private static readonly Pen HoverClipPen = CreateFrozenPen(Color.FromArgb(225, 255, 236, 140), 1.25);
    private static readonly Pen TrimFocusClipPen = CreateFrozenPen(Color.FromRgb(125, 211, 252), 1.75);
    private static readonly Pen ActiveEdgeBracketPen = CreateFrozenPen(Color.FromRgb(125, 211, 252), 2.0);
    private static readonly Pen HoverGhostPen = CreateFrozenPen(Color.FromArgb(190, 255, 255, 255), 1.4);
    private static readonly Pen ThumbActiveRingPen = CreateFrozenPen(Color.FromRgb(255, 214, 10), 2.1);
    private static readonly Pen ThumbIdleRingPen = CreateFrozenPen(Color.FromArgb(190, 184, 150, 36), 1.5);
    private static readonly Pen ThumbOuterShadowPen = CreateFrozenPen(Color.FromArgb(180, 0, 0, 0), 1.0);
    private static readonly Pen DeleteBorderPen = CreateFrozenPen(Color.FromArgb(195, 255, 130, 125), 1.0);
    private static readonly Pen DeleteCrossPen = CreateFrozenPen(Color.FromArgb(255, 255, 255, 255), 1.35);
    private static readonly Pen HoldArcPen = CreateFrozenPen(Color.FromArgb(255, 255, 69, 58), 2.4);
    private static readonly Pen NoteDotOutline = CreateFrozenPen(Color.FromArgb(235, 12, 22, 32), 0.9);

    private string? _hoveredSegmentId;
    private ReelHitKind _hoveredKind = ReelHitKind.None;
    private bool _isPointerOver;
    private double _hoverMouseX = -1.0;

    // Smooth seekbar scrubbing state
    private bool _isScrubbing;
    private double _scrubReelSec;
    private CourseHighlightReelItem? _scrubClip;
    private double _scrubLocalSec;

    // Live edge-resize state
    private CourseHighlightReelItem? _resizingClip;
    private int _resizingIndex = -1;
    private ReelHitKind _resizingEdge = ReelHitKind.None;
    private double _dragStartMouseX;
    private double _dragScaleSecPerPx;
    private double _liveStartSec;
    private double _liveEndSec;

    // Safe 0.85s Press-and-Hold Delete state
    private CourseHighlightReelItem? _holdDeleteClip;
    private DateTime _holdStartUtc;
    private double _holdProgress;
    private readonly DispatcherTimer _holdTimer;

    public event Action<CourseHighlightReelItem, double>? ClipClicked;
    public event Action<string, string, double, double>? ClipResized;
    public event Action<string, string>? ClipDeleted;
    public event Action<string>? StatusHintChanged;
    public event Action<bool, double, string, string>? HoverScrubChanged;

    public static readonly DependencyProperty ItemsProperty =
        DependencyProperty.Register(
            nameof(Items),
            typeof(IReadOnlyList<CourseHighlightReelItem>),
            typeof(CourseHighlightsReelTrack),
            new FrameworkPropertyMetadata(Array.Empty<CourseHighlightReelItem>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CourseNotesProperty =
        DependencyProperty.Register(
            nameof(CourseNotes),
            typeof(IReadOnlyList<CourseTimelineNote>),
            typeof(CourseHighlightsReelTrack),
            new FrameworkPropertyMetadata(Array.Empty<CourseTimelineNote>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TotalDurationProperty =
        DependencyProperty.Register(
            nameof(TotalDuration),
            typeof(double),
            typeof(CourseHighlightsReelTrack),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CurrentReelPositionProperty =
        DependencyProperty.Register(
            nameof(CurrentReelPosition),
            typeof(double),
            typeof(CourseHighlightsReelTrack),
            new FrameworkPropertyMetadata(-1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsHighlightsModeProperty =
        DependencyProperty.Register(
            nameof(IsHighlightsMode),
            typeof(bool),
            typeof(CourseHighlightsReelTrack),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<CourseHighlightReelItem> Items
    {
        get => (IReadOnlyList<CourseHighlightReelItem>)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public IReadOnlyList<CourseTimelineNote> CourseNotes
    {
        get => (IReadOnlyList<CourseTimelineNote>)GetValue(CourseNotesProperty);
        set => SetValue(CourseNotesProperty, value);
    }

    public double TotalDuration
    {
        get => (double)GetValue(TotalDurationProperty);
        set => SetValue(TotalDurationProperty, value);
    }

    public double CurrentReelPosition
    {
        get => (double)GetValue(CurrentReelPositionProperty);
        set => SetValue(CurrentReelPositionProperty, value);
    }

    public bool IsHighlightsMode
    {
        get => (bool)GetValue(IsHighlightsModeProperty);
        set => SetValue(IsHighlightsModeProperty, value);
    }

    public CourseHighlightsReelTrack()
    {
        Height = 28;
        SnapsToDevicePixels = true;

        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        _holdTimer.Tick += HoldTimer_Tick;
    }

    private readonly record struct ClipLayout(
        CourseHighlightReelItem Clip,
        int Index,
        double X1,
        double X2,
        double LiveDuration,
        double LiveReelStart,
        double DeleteCenterX,
        double DeleteCenterY);

    private List<ClipLayout> BuildLayout(double width, out double liveTotalSeconds)
    {
        var items = Items;
        var layouts = new List<ClipLayout>();
        liveTotalSeconds = 0.0;
        if (items is null || items.Count == 0 || width <= PadX * 2.0)
            return layouts;

        double usable = width - (PadX * 2.0);
        var durations = new double[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            double d = (_resizingClip is not null && items[i].SegmentId == _resizingClip.SegmentId)
                ? Math.Max(SegmentTimelineService.MinSegmentLength, _liveEndSec - _liveStartSec)
                : Math.Max(SegmentTimelineService.MinSegmentLength, items[i].DurationSeconds);
            durations[i] = d;
            liveTotalSeconds += d;
        }

        if (liveTotalSeconds <= 0.01) return layouts;

        // Visible physical gap between clips so Left & Right trim handles never collide!
        double gap = items.Count <= 1
            ? 0.0
            : Math.Min(5.0, Math.Max(2.0, (usable * 0.14) / (items.Count - 1)));
        double totalGap = gap * Math.Max(0, items.Count - 1);
        double clipsUsable = Math.Max(12.0, usable - totalGap);

        double minW = Math.Min(MinClipVisualWidth, clipsUsable / Math.Max(1, items.Count));
        var rawWidths = new double[items.Count];
        double rawSum = 0.0;
        for (int i = 0; i < items.Count; i++)
        {
            rawWidths[i] = Math.Max(minW, (durations[i] / liveTotalSeconds) * clipsUsable);
            rawSum += rawWidths[i];
        }

        double x = PadX;
        double reelAcc = 0.0;
        for (int i = 0; i < items.Count; i++)
        {
            double w = (rawWidths[i] / rawSum) * clipsUsable;
            double x1 = x;
            double x2 = (i == items.Count - 1) ? (PadX + usable) : (x + w);

            // Place Hold-to-Delete (×) badge neatly in top-right interior, safely clear of trim handles
            double delX = (x2 - x1) >= 34.0
                ? Math.Clamp(x2 - 12.5, x1 + 11.0, width - PadX - 8.0)
                : Math.Clamp((x1 + x2) * 0.5, PadX + 7.0, width - PadX - 7.0);
            double delY = 6.5;

            layouts.Add(new ClipLayout(items[i], i, x1, x2, durations[i], reelAcc, delX, delY));
            x = x2 + gap;
            reelAcc += durations[i];
        }

        return layouts;
    }

    public ReelHitResult UpdateHover(Point pt)
    {
        var hit = HitTestPoint(pt);
        string? nextId = hit.Clip?.SegmentId;
        if (nextId != _hoveredSegmentId || hit.Kind != _hoveredKind)
        {
            _hoveredSegmentId = nextId;
            _hoveredKind = hit.Kind;
            InvalidateVisual();
        }
        return hit;
    }

    public ReelHitResult HitTestPoint(Point pt)
    {
        double width = ActualWidth;
        var layouts = BuildLayout(width, out _);
        if (layouts.Count == 0) return ReelHitResult.None;

        // 1. Check active hovered clip's corner Hold-to-Delete (×) badge first (only while inside that clip)
        if (!string.IsNullOrEmpty(_hoveredSegmentId) && _resizingClip is null && !_isScrubbing)
        {
            var active = layouts.FirstOrDefault(l => l.Clip.SegmentId == _hoveredSegmentId);
            if (active.Clip is not null && pt.X >= active.X1 && pt.X <= active.X2)
            {
                double dx = pt.X - active.DeleteCenterX;
                double dy = pt.Y - active.DeleteCenterY;
                if ((dx * dx + dy * dy) <= (DeleteRadius + 1.8) * (DeleteRadius + 1.8))
                    return new ReelHitResult(ReelHitKind.DeleteButton, active.Clip, active.Index);
            }
        }

        // 2. Interior-biased hit testing across clips (zero handle-stealing across gaps!)
        for (int i = 0; i < layouts.Count; i++)
        {
            var l = layouts[i];
            double clipW = l.X2 - l.X1;
            if (pt.X >= l.X1 - 1.5 && pt.X <= l.X2 + 1.5)
            {
                double edgeZone = Math.Min(6.5, Math.Max(3.5, clipW * 0.28));

                if (pt.X <= l.X1 + edgeZone)
                    return new ReelHitResult(ReelHitKind.LeftHandle, l.Clip, l.Index);
                if (pt.X >= l.X2 - edgeZone)
                    return new ReelHitResult(ReelHitKind.RightHandle, l.Clip, l.Index);

                return new ReelHitResult(ReelHitKind.ClipBody, l.Clip, l.Index);
            }
        }

        return ReelHitResult.None;
    }

    public bool TryMapXToSeekTarget(double mouseX, out CourseHighlightReelItem? clip, out double localSec, out double reelSec)
    {
        clip = null;
        localSec = 0.0;
        reelSec = 0.0;

        var layouts = BuildLayout(ActualWidth, out _);
        if (layouts.Count == 0) return false;

        double clampedX = Math.Clamp(mouseX, layouts[0].X1, layouts[^1].X2);
        for (int i = 0; i < layouts.Count; i++)
        {
            var l = layouts[i];
            if (clampedX <= l.X2 || i == layouts.Count - 1)
            {
                double frac = (l.X2 > l.X1 + 0.5)
                    ? Math.Clamp((clampedX - l.X1) / (l.X2 - l.X1), 0.0, 0.995)
                    : 0.0;
                clip = l.Clip;
                localSec = l.Clip.StartSeconds + frac * l.Clip.DurationSeconds;
                reelSec = l.LiveReelStart + frac * l.LiveDuration;
                return true;
            }
            if (i + 1 < layouts.Count && clampedX < layouts[i + 1].X1)
            {
                // In the visual gap between clips -> snap cleanly to the closer edge
                bool closerToNext = (layouts[i + 1].X1 - clampedX) < (clampedX - l.X2);
                var chosen = closerToNext ? layouts[i + 1] : l;
                clip = chosen.Clip;
                localSec = closerToNext ? chosen.Clip.StartSeconds : chosen.Clip.EndSeconds - 0.1;
                reelSec = closerToNext ? chosen.LiveReelStart : chosen.LiveReelStart + chosen.LiveDuration;
                return true;
            }
        }
        return false;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        Point pt = e.GetPosition(this);
        var hit = UpdateHover(pt);
        if (hit.Clip is null) return;

        // 1. Corner (×) badge: start SAFE 0.85s press-and-hold
        if (hit.Kind == ReelHitKind.DeleteButton)
        {
            _holdDeleteClip = hit.Clip;
            _holdStartUtc = DateTime.UtcNow;
            _holdProgress = 0.02;
            _holdTimer.Start();
            HoverScrubChanged?.Invoke(false, 0, string.Empty, string.Empty);
            CaptureMouse();
            InvalidateVisual();
            StatusHintChanged?.Invoke($"Hold × for 1s to delete Clip #{hit.Index + 1} (or Right-click)");
            e.Handled = true;
            return;
        }

        // 2. Edge Handles: unmistakable live trim/extend with active callout
        if (hit.Kind is ReelHitKind.LeftHandle or ReelHitKind.RightHandle)
        {
            double usable = Math.Max(1.0, ActualWidth - PadX * 2.0);
            double total = Math.Max(1.0, TotalDuration);

            _resizingClip = hit.Clip;
            _resizingIndex = hit.Index;
            _resizingEdge = hit.Kind;
            _dragStartMouseX = pt.X;
            _dragScaleSecPerPx = Math.Clamp(total / usable, 0.04, 12.0);
            _liveStartSec = hit.Clip.StartSeconds;
            _liveEndSec = hit.Clip.EndSeconds;

            EmitActiveResizeCallout(pt.X);
            Cursor = Cursors.SizeWE;
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        // 3. Body: true seekbar click-and-drag scrubbing
        if (TryMapXToSeekTarget(pt.X, out var targetClip, out double localSec, out double reelSec) && targetClip is not null)
        {
            _isScrubbing = true;
            _scrubClip = targetClip;
            _scrubLocalSec = localSec;
            _scrubReelSec = reelSec;
            Cursor = Cursors.Hand;
            CaptureMouse();
            InvalidateVisual();
            HoverScrubChanged?.Invoke(true, pt.X, TimeFormatter.FormatDuration(reelSec), $"#{targetClip.EpisodeNumber} {targetClip.EpisodeTitle}");
            e.Handled = true;
        }
    }

    private void EmitActiveResizeCallout(double fallbackX)
    {
        if (_resizingClip is null) return;
        var layouts = BuildLayout(ActualWidth, out double liveTotal);
        var active = layouts.FirstOrDefault(l => l.Clip.SegmentId == _resizingClip.SegmentId);
        double anchorX = active.Clip is not null
            ? (_resizingEdge == ReelHitKind.LeftHandle ? active.X1 : active.X2)
            : Math.Clamp(fallbackX, PadX, ActualWidth - PadX);

        double clipLen = Math.Max(0, _liveEndSec - _liveStartSec);
        // Positive delta always means the highlight got LONGER; negative means SHORTER
        double deltaLen = _resizingEdge == ReelHitKind.LeftHandle
            ? (_resizingClip.StartSeconds - _liveStartSec)
            : (_liveEndSec - _resizingClip.EndSeconds);
        string deltaTag = Math.Abs(deltaLen) < 0.4
            ? "0s"
            : (deltaLen > 0 ? $"+{Math.Round(deltaLen):0}s" : $"{Math.Round(deltaLen):0}s");

        string badge = _resizingEdge == ReelHitKind.LeftHandle
            ? $"◀ {TimeFormatter.FormatDuration(_liveStartSec)} ({deltaTag})"
            : $"{TimeFormatter.FormatDuration(_liveEndSec)} ▶ ({deltaTag})";

        string sideLabel = _resizingEdge == ReelHitKind.LeftHandle ? "START" : "END";
        string epLabel = $"Clip #{_resizingIndex + 1} {sideLabel} · Len {TimeFormatter.FormatDuration(clipLen)}";

        HoverScrubChanged?.Invoke(true, anchorX, badge, epLabel);
        StatusHintChanged?.Invoke(
            $"Trimming Clip #{_resizingIndex + 1} {sideLabel} (#{_resizingClip.EpisodeNumber} {_resizingClip.EpisodeTitle}): {TimeFormatter.FormatDuration(_liveStartSec)}–{TimeFormatter.FormatDuration(_liveEndSec)} ({deltaTag})  ·  Total: {TimeFormatter.FormatCourseDuration(liveTotal)}");
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        Point pt = e.GetPosition(this);
        _isPointerOver = true;
        _hoverMouseX = pt.X;

        if (_holdDeleteClip is not null)
        {
            var layouts = BuildLayout(ActualWidth, out _);
            var active = layouts.FirstOrDefault(l => l.Clip.SegmentId == _holdDeleteClip.SegmentId);
            if (active.Clip is not null)
            {
                double dx = pt.X - active.DeleteCenterX;
                double dy = pt.Y - active.DeleteCenterY;
                if ((dx * dx + dy * dy) > (DeleteRadius + 6.0) * (DeleteRadius + 6.0))
                {
                    CancelHoldDelete(showHint: true);
                    if (IsMouseCaptured) ReleaseMouseCapture();
                }
            }
            return;
        }

        if (_isScrubbing && e.LeftButton == MouseButtonState.Pressed)
        {
            if (TryMapXToSeekTarget(pt.X, out var targetClip, out double localSec, out double reelSec) && targetClip is not null)
            {
                _scrubClip = targetClip;
                _scrubLocalSec = localSec;
                _scrubReelSec = reelSec;
                InvalidateVisual();
                HoverScrubChanged?.Invoke(true, Math.Clamp(pt.X, PadX, ActualWidth - PadX), TimeFormatter.FormatDuration(reelSec), $"#{targetClip.EpisodeNumber} {targetClip.EpisodeTitle}");
                StatusHintChanged?.Invoke($"Seek HL Reel: {TimeFormatter.FormatDuration(reelSec)} · #{targetClip.EpisodeNumber} {targetClip.EpisodeTitle} ({TimeFormatter.FormatDuration(localSec)})");
            }
            return;
        }

        if (_resizingClip is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            double deltaSec = (pt.X - _dragStartMouseX) * _dragScaleSecPerPx;
            double maxMediaDur = _resizingClip.MediaDurationSeconds > 0.5
                ? _resizingClip.MediaDurationSeconds
                : _resizingClip.EndSeconds + 180.0;

            if (_resizingEdge == ReelHitKind.LeftHandle)
            {
                _liveStartSec = Math.Clamp(
                    _resizingClip.StartSeconds + deltaSec,
                    0.0,
                    Math.Max(0.0, _resizingClip.EndSeconds - SegmentTimelineService.MinSegmentLength));
                _liveEndSec = _resizingClip.EndSeconds;
            }
            else
            {
                _liveStartSec = _resizingClip.StartSeconds;
                _liveEndSec = Math.Clamp(
                    _resizingClip.EndSeconds + deltaSec,
                    _resizingClip.StartSeconds + SegmentTimelineService.MinSegmentLength,
                    maxMediaDur);
            }

            InvalidateVisual();
            EmitActiveResizeCallout(pt.X);
            return;
        }

        var hit = UpdateHover(pt);
        InvalidateVisual();

        if (hit.Clip is null)
        {
            Cursor = Cursors.Arrow;
            ToolTip = null;
            HoverScrubChanged?.Invoke(false, 0, string.Empty, string.Empty);
            return;
        }

        if (hit.Kind == ReelHitKind.DeleteButton)
        {
            Cursor = Cursors.Hand;
            HoverScrubChanged?.Invoke(false, 0, string.Empty, string.Empty);
            ToolTip = $"Hold 1s to delete Clip #{hit.Index + 1} (#{hit.Clip.EpisodeNumber} {hit.Clip.EpisodeTitle}) — Undo available";
            return;
        }

        if (hit.Kind is ReelHitKind.LeftHandle or ReelHitKind.RightHandle)
        {
            Cursor = Cursors.SizeWE;
            ToolTip = null;
            var layouts = BuildLayout(ActualWidth, out _);
            var active = layouts.FirstOrDefault(l => l.Clip.SegmentId == hit.Clip.SegmentId);
            double edgeX = active.Clip is not null
                ? (hit.Kind == ReelHitKind.LeftHandle ? active.X1 : active.X2)
                : Math.Clamp(pt.X, PadX, ActualWidth - PadX);

            if (hit.Kind == ReelHitKind.LeftHandle)
            {
                HoverScrubChanged?.Invoke(true, edgeX, "◀ START",
                    $"Clip #{hit.Index + 1} · #{hit.Clip.EpisodeNumber} ({TimeFormatter.FormatDuration(hit.Clip.StartSeconds)}) — drag to resize");
                StatusHintChanged?.Invoke($"Drag LEFT handle of Clip #{hit.Index + 1} to extend/trim its start ({TimeFormatter.FormatDuration(hit.Clip.StartSeconds)})");
            }
            else
            {
                HoverScrubChanged?.Invoke(true, edgeX, "END ▶",
                    $"Clip #{hit.Index + 1} · #{hit.Clip.EpisodeNumber} ({TimeFormatter.FormatDuration(hit.Clip.EndSeconds)}) — drag to resize");
                StatusHintChanged?.Invoke($"Drag RIGHT handle of Clip #{hit.Index + 1} to extend/trim its end ({TimeFormatter.FormatDuration(hit.Clip.EndSeconds)})");
            }
            return;
        }

        Cursor = Cursors.Hand;
        ToolTip = null;
        if (TryMapXToSeekTarget(pt.X, out var hoverClip, out _, out double hoverReelSec) && hoverClip is not null)
        {
            HoverScrubChanged?.Invoke(true, Math.Clamp(pt.X, PadX, ActualWidth - PadX), TimeFormatter.FormatDuration(hoverReelSec), $"Clip #{hit.Index + 1} · #{hoverClip.EpisodeNumber} {hoverClip.EpisodeTitle}");
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        if (_holdDeleteClip is not null)
        {
            CancelHoldDelete(showHint: true);
            if (IsMouseCaptured) ReleaseMouseCapture();
            e.Handled = true;
            return;
        }

        if (_isScrubbing)
        {
            var clip = _scrubClip;
            double localSec = _scrubLocalSec;
            _isScrubbing = false;
            _scrubClip = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
            if (clip is not null)
                ClipClicked?.Invoke(clip, localSec);
            e.Handled = true;
            return;
        }

        if (_resizingClip is not null)
        {
            CommitResize();
            if (IsMouseCaptured) ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_holdDeleteClip is not null) CancelHoldDelete(showHint: false);
        if (_isScrubbing)
        {
            var clip = _scrubClip;
            double localSec = _scrubLocalSec;
            _isScrubbing = false;
            _scrubClip = null;
            InvalidateVisual();
            if (clip is not null) ClipClicked?.Invoke(clip, localSec);
        }
        if (_resizingClip is not null) CommitResize();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _isPointerOver = false;
        _hoverMouseX = -1.0;
        HoverScrubChanged?.Invoke(false, 0, string.Empty, string.Empty);

        if (_holdDeleteClip is null && _resizingClip is null && !_isScrubbing)
        {
            _hoveredSegmentId = null;
            _hoveredKind = ReelHitKind.None;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);

        var hit = HitTestPoint(e.GetPosition(this));
        if (hit.Clip is null) return;

        e.Handled = true;
        HoverScrubChanged?.Invoke(false, 0, string.Empty, string.Empty);

        var clip = hit.Clip;
        string span = $"{TimeFormatter.FormatDuration(clip.StartSeconds)}–{TimeFormatter.FormatDuration(clip.EndSeconds)}";
        var menu = new ContextMenu();

        var playItem = new MenuItem { Header = $"▶ Play Clip #{hit.Index + 1} · #{clip.EpisodeNumber} {clip.EpisodeTitle} ({span})" };
        playItem.Click += (_, _) => ClipClicked?.Invoke(clip, clip.StartSeconds);
        menu.Items.Add(playItem);

        menu.Items.Add(new Separator());

        var delItem = new MenuItem { Header = $"× Remove Clip #{hit.Index + 1} ({span})" };
        delItem.Click += (_, _) => ClipDeleted?.Invoke(clip.MediaItemId, clip.SegmentId);
        menu.Items.Add(delItem);

        menu.PlacementTarget = this;
        menu.IsOpen = true;
    }

    private void HoldTimer_Tick(object? sender, EventArgs e)
    {
        if (_holdDeleteClip is null)
        {
            _holdTimer.Stop();
            return;
        }

        double elapsed = (DateTime.UtcNow - _holdStartUtc).TotalMilliseconds;
        _holdProgress = Math.Clamp(elapsed / HoldDeleteDurationMs, 0.0, 1.0);
        InvalidateVisual();

        if (_holdProgress >= 1.0)
        {
            var clip = _holdDeleteClip;
            _holdTimer.Stop();
            _holdDeleteClip = null;
            _holdProgress = 0.0;
            _hoveredSegmentId = null;
            _hoveredKind = ReelHitKind.None;
            Cursor = Cursors.Arrow;
            if (IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
            ClipDeleted?.Invoke(clip.MediaItemId, clip.SegmentId);
        }
    }

    private void CancelHoldDelete(bool showHint)
    {
        bool wasHolding = _holdDeleteClip is not null;
        _holdTimer.Stop();
        _holdDeleteClip = null;
        _holdProgress = 0.0;
        InvalidateVisual();
        if (wasHolding && showHint)
            StatusHintChanged?.Invoke("Deletion cancelled — hold × for 1s (or Right-click) to remove a highlight");
    }

    private void CommitResize()
    {
        var clip = _resizingClip;
        double st = _liveStartSec;
        double en = _liveEndSec;

        _resizingClip = null;
        _resizingIndex = -1;
        _resizingEdge = ReelHitKind.None;
        Cursor = Cursors.Arrow;
        HoverScrubChanged?.Invoke(false, 0, string.Empty, string.Empty);
        InvalidateVisual();

        if (clip is not null)
            ClipResized?.Invoke(clip.MediaItemId, clip.SegmentId, st, en);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= PadX * 2.0 || height <= 6.0) return;

        double centerY = height * 0.5;
        double channelTop = 6.0;
        double channelH = Math.Max(8.0, height - 12.0);

        // 1. Sleek seekbar channel rail
        dc.DrawRoundedRectangle(TrackChannelBg, TrackChannelPen, new Rect(PadX - 2.0, channelTop, width - (PadX - 2.0) * 2.0, channelH), 5.0, 5.0);

        var layouts = BuildLayout(width, out double liveTotal);
        if (layouts.Count == 0 || liveTotal <= 0.01) return;

        bool hasLivePos = _isScrubbing || CurrentReelPosition >= 0.0;
        double activeReelPos = _isScrubbing ? _scrubReelSec : Math.Max(0.0, CurrentReelPosition);
        double thumbX = layouts[0].X1;

        if (hasLivePos)
        {
            for (int i = 0; i < layouts.Count; i++)
            {
                var l = layouts[i];
                if (activeReelPos >= l.LiveReelStart - 0.05 && activeReelPos <= l.LiveReelStart + l.LiveDuration + 0.05)
                {
                    double frac = l.LiveDuration > 0.01
                        ? Math.Clamp((activeReelPos - l.LiveReelStart) / l.LiveDuration, 0.0, 1.0)
                        : 0.0;
                    thumbX = l.X1 + frac * (l.X2 - l.X1);
                    break;
                }
                if (i == layouts.Count - 1 && activeReelPos > l.LiveReelStart + l.LiveDuration)
                    thumbX = l.X2;
            }
        }

        string? focusedId = _resizingClip?.SegmentId ?? _holdDeleteClip?.SegmentId ?? _hoveredSegmentId;
        ReelHitKind activeEdge = _resizingClip is not null ? _resizingEdge : _hoveredKind;
        bool isEdgeTrimFocus = !string.IsNullOrEmpty(focusedId) &&
                               (activeEdge is ReelHitKind.LeftHandle or ReelHitKind.RightHandle);

        ClipLayout? activeLayout = null;
        double barTop = channelTop + 2.0;
        double barH = Math.Max(6.0, channelH - 4.0);

        // 2. Render every clip as a distinct rounded capsule (with physical gap + neighbor dimming when trimming!)
        for (int i = 0; i < layouts.Count; i++)
        {
            var l = layouts[i];
            bool isTarget = l.Clip.SegmentId == focusedId;
            if (isTarget) activeLayout = l;

            double rx1 = l.X1;
            double rw = Math.Max(2.0, l.X2 - l.X1);
            Brush unplayed = (i % 2 == 0) ? UnplayedEvenFill : UnplayedOddFill;
            Brush played = (i % 2 == 0) ? PlayedEvenFill : PlayedOddFill;

            dc.DrawRoundedRectangle(unplayed, null, new Rect(rx1, barTop, rw, barH), 3.0, 3.0);

            if (hasLivePos && thumbX > rx1)
            {
                double playedW = Math.Clamp(thumbX - rx1, 0.0, rw);
                if (playedW > 0.5)
                    dc.DrawRoundedRectangle(played, null, new Rect(rx1, barTop, playedW, barH), 3.0, 3.0);
            }

            if (isEdgeTrimFocus && !isTarget)
            {
                // Dim non-target clips so the user sees unmistakably which clip owns the active edge!
                dc.DrawRoundedRectangle(DimNeighborOverlay, null, new Rect(rx1, barTop, rw, barH), 3.0, 3.0);
            }
            else if (isTarget)
            {
                dc.DrawRoundedRectangle(HoverTintFill, isEdgeTrimFocus ? TrimFocusClipPen : HoverClipPen,
                    new Rect(rx1, barTop, rw, barH), 3.0, 3.0);
            }
        }

        // 3. Cyan dots for Notes that sit inside highlighted clips
        var cNotes = CourseNotes;
        if (cNotes is not null && cNotes.Count > 0)
        {
            for (int i = 0; i < layouts.Count; i++)
            {
                var l = layouts[i];
                for (int j = 0; j < cNotes.Count; j++)
                {
                    var cn = cNotes[j];
                    if (cn.MediaItemId == l.Clip.MediaItemId &&
                        cn.Note.TimestampSeconds >= l.Clip.StartSeconds - 0.1 &&
                        cn.Note.TimestampSeconds <= l.Clip.EndSeconds + 0.1)
                    {
                        double frac = l.Clip.DurationSeconds > 0.01
                            ? Math.Clamp((cn.Note.TimestampSeconds - l.Clip.StartSeconds) / l.Clip.DurationSeconds, 0.0, 1.0)
                            : 0.5;
                        double nx = l.X1 + 3.0 + frac * Math.Max(1.0, (l.X2 - l.X1) - 6.0);
                        dc.DrawEllipse(NoteDotFill, NoteDotOutline, new Point(nx, channelTop + 1.5), 2.5, 2.5);
                    }
                }
            }
        }

        // 4. Hover Ghost Scrubber Line (only on clip body)
        if (_isPointerOver && !_isScrubbing && _resizingClip is null && _holdDeleteClip is null &&
            _hoveredKind == ReelHitKind.ClipBody && _hoverMouseX >= PadX && _hoverMouseX <= width - PadX)
        {
            dc.DrawLine(HoverGhostPen, new Point(_hoverMouseX, 3.0), new Point(_hoverMouseX, height - 3.0));
        }

        // 5. Inward-Facing Bracket Trim Handles ([ and ]) + SAFE corner Hold-to-Delete (×) badge
        if (activeLayout.HasValue && !_isScrubbing)
        {
            var a = activeLayout.Value;
            bool leftActive = activeEdge == ReelHitKind.LeftHandle;
            bool rightActive = activeEdge == ReelHitKind.RightHandle;

            DrawInwardTrimHandle(dc, a.X1, channelTop, channelH, isLeft: true, isActive: leftActive);
            DrawInwardTrimHandle(dc, a.X2, channelTop, channelH, isLeft: false, isActive: rightActive);

            if (_resizingClip is null && !isEdgeTrimFocus)
            {
                var c = new Point(a.DeleteCenterX, a.DeleteCenterY);
                bool isHoldingThis = _holdDeleteClip is not null && _holdDeleteClip.SegmentId == a.Clip.SegmentId;
                Brush bg = (isHoldingThis || _hoveredKind == ReelHitKind.DeleteButton) ? DeleteHoverBg : DeleteBg;

                dc.DrawEllipse(bg, DeleteBorderPen, c, DeleteRadius, DeleteRadius);

                const double r = 2.4;
                dc.DrawLine(DeleteCrossPen, new Point(c.X - r, c.Y - r), new Point(c.X + r, c.Y + r));
                dc.DrawLine(DeleteCrossPen, new Point(c.X + r, c.Y - r), new Point(c.X - r, c.Y + r));

                if (isHoldingThis && _holdProgress > 0.01)
                    DrawHoldProgressRing(dc, c, DeleteRadius + 1.8, _holdProgress);
            }
        }

        // 6. Round Seekbar Playhead Thumb (hidden while trimming edges so it never blocks trim handles)
        if (_resizingClip is null && !isEdgeTrimFocus)
        {
            bool prominent = IsHighlightsMode || hasLivePos;
            double radius = prominent ? 6.2 : 5.0;
            var center = new Point(Math.Clamp(thumbX, PadX, width - PadX), centerY);

            dc.DrawEllipse(null, ThumbOuterShadowPen, center, radius + 1.3, radius + 1.3);
            dc.DrawEllipse(
                prominent ? ThumbFill : ThumbIdleFill,
                prominent ? ThumbActiveRingPen : ThumbIdleRingPen,
                center, radius, radius);
        }
    }

    private static void DrawInwardTrimHandle(DrawingContext dc, double edgeX, double channelTop, double channelH, bool isLeft, bool isActive)
    {
        double w = isActive ? 5.5 : 3.6;
        double top = isActive ? (channelTop - 2.0) : (channelTop + 0.5);
        double h = isActive ? (channelH + 4.0) : (channelH - 1.0);
        double rectX = isLeft ? edgeX : (edgeX - w);

        dc.DrawRoundedRectangle(
            isActive ? ActiveEdgeHandleFill : PassiveHandleFill,
            DarkOutlinePen,
            new Rect(rectX, top, w, h),
            1.8, 1.8);

        if (isActive)
        {
            // Draw clear inward bracket lips ([ on left edge, ] on right edge) pointing INTO the target clip
            double inwardDir = isLeft ? 1.0 : -1.0;
            double lipStartX = isLeft ? edgeX + 1.0 : edgeX - 1.0;
            double lipEndX = lipStartX + inwardDir * 7.5;
            dc.DrawLine(ActiveEdgeBracketPen, new Point(lipStartX, top + 0.5), new Point(lipEndX, top + 0.5));
            dc.DrawLine(ActiveEdgeBracketPen, new Point(lipStartX, top + h - 0.5), new Point(lipEndX, top + h - 0.5));

            // Tiny crisp grip bar inside the active handle
            double midY = top + h * 0.5;
            double cx = rectX + w * 0.5;
            dc.DrawRectangle(ActiveEdgeChevronFill, null, new Rect(cx - 0.65, midY - 3.5, 1.3, 7.0));
        }
    }

    private static void DrawHoldProgressRing(DrawingContext dc, Point center, double radius, double progress)
    {
        double clamped = Math.Clamp(progress, 0.01, 0.999);
        double startRad = -Math.PI * 0.5;
        double endRad = startRad + clamped * Math.PI * 2.0;

        var startPt = new Point(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
        var endPt = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(startPt, isFilled: false, isClosed: false);
            ctx.ArcTo(endPt, new Size(radius, radius), 0.0, clamped > 0.5, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geom.Freeze();
        dc.DrawGeometry(null, HoldArcPen, geom);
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

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.Controls;

public enum SegmentHitKind
{
    None = 0,
    SegmentBody = 1,
    LeftHandle = 2,
    RightHandle = 3,
    DeleteButton = 4,
    NotePin = 5
}

public readonly record struct SegmentHitResult(SegmentHitKind Kind, VideoSegment? Segment, VideoNote? Note = null)
{
    public static SegmentHitResult None { get; } = new(SegmentHitKind.None, null, null);
}

/// <summary>
/// Dedicated interactive timeline lane below VideoSlider displaying:
/// - Gold Highlight bars & Crimson Skip bars with draggable Left/Right handles and (×) delete icon
/// - Crisp Cyan timestamped Note pins (hover to read, click to edit WITHOUT pausing, right-click to jump/delete)
/// - Live growing preview bar while marking a Highlight or Skip + synced Playhead needle
/// </summary>
public sealed class SegmentEditorTrack : FrameworkElement
{
    private const double TrackMargin = 7.0;
    private const double MinVisualWidth = 14.0;
    private const double DeleteRadius = 6.2;
    private const double HoldDeleteDurationMs = 850.0;

    private static readonly Brush LaneBg = CreateFrozenBrush(Color.FromRgb(24, 24, 28));
    private static readonly Pen LaneBorderPen = CreateFrozenPen(Color.FromRgb(46, 46, 52), 1.0);
    private static readonly Brush EmptyHintBrush = CreateFrozenBrush(Color.FromRgb(106, 106, 114));

    private static readonly Brush HighlightFill = CreateFrozenBrush(Color.FromArgb(205, 255, 214, 10));
    private static readonly Brush HighlightHoverFill = CreateFrozenBrush(Color.FromArgb(245, 255, 226, 66));
    private static readonly Brush SkipFill = CreateFrozenBrush(Color.FromArgb(205, 255, 69, 58));
    private static readonly Brush SkipDimmedFill = CreateFrozenBrush(Color.FromArgb(65, 255, 69, 58));
    private static readonly Pen HlModeBorderPen = CreateFrozenPen(Color.FromArgb(240, 255, 224, 66), 1.25);
    private static readonly Brush HlModeBg = CreateFrozenBrush(Color.FromRgb(30, 26, 14));
    private static readonly Brush SkipHoverFill = CreateFrozenBrush(Color.FromArgb(245, 255, 96, 86));
    private static readonly Brush EraseFill = CreateFrozenBrush(Color.FromArgb(220, 48, 209, 88));

    private static readonly Brush NoteFill = CreateFrozenBrush(Color.FromArgb(235, 100, 210, 255));
    private static readonly Brush NoteHoverFill = CreateFrozenBrush(Color.FromArgb(255, 160, 232, 255));
    private static readonly Pen NoteStemPen = CreateFrozenPen(Color.FromArgb(140, 100, 210, 255), 1.2);

    private static readonly Brush HandleFill = CreateFrozenBrush(Color.FromArgb(235, 240, 240, 244));
    private static readonly Brush HandleHoverFill = CreateFrozenBrush(Color.FromArgb(255, 255, 255, 255));
    private static readonly Brush DeleteBg = CreateFrozenBrush(Color.FromArgb(235, 185, 34, 26));
    private static readonly Brush DeleteHoverBg = CreateFrozenBrush(Color.FromArgb(255, 255, 69, 58));

    private static readonly Pen DarkOutlinePen = CreateFrozenPen(Color.FromArgb(225, 16, 16, 18), 1.1);
    private static readonly Pen LiveGlowPen = CreateFrozenPen(Color.FromArgb(240, 255, 255, 255), 1.3);
    private static readonly Pen PlayheadPen = CreateFrozenPen(Color.FromArgb(220, 10, 132, 255), 1.6);
    private static readonly Pen DeleteBorderPen = CreateFrozenPen(Color.FromArgb(220, 255, 255, 255), 1.0);
    private static readonly Pen DeleteCrossPen = CreateFrozenPen(Color.FromArgb(255, 255, 255, 255), 1.35);
    private static readonly Pen HoldArcPen = CreateFrozenPen(Color.FromArgb(255, 255, 69, 58), 2.3);
    private static readonly Typeface HintTypeface = new(new FontFamily("Vazirmatn, Segoe UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

    private string? _hoveredSegmentId;
    private string? _hoveredNoteId;
    private SegmentHitKind _hoveredKind = SegmentHitKind.None;

    private string? _resizingSegmentId;
    private SegmentHitKind _resizingEdge = SegmentHitKind.None;
    private VideoSegmentKind _resizingKind;
    private double _resizeOrigStart;
    private double _resizeOrigEnd;
    private double _resizeCurrentStart;
    private double _resizeCurrentEnd;
    private string? _holdDeleteSegId;
    private DateTime _holdStartUtc;
    private double _holdProgress;
    private readonly DispatcherTimer _holdTimer;

    public event Action<string>? SegmentDeleted;
    public event Action<string, double, double>? SegmentResized;
    public event Action<VideoSegment>? SegmentClicked;
    public event Action<string>? SegmentKindToggled;
    public event Action<VideoSegmentKind>? ClearKindRequested;
    public event Action<VideoNote>? NoteClicked;
    public event Action<string>? NoteDeleted;
    public event Action<VideoNote>? NoteJumpRequested;
    public event Action<string>? StatusHintChanged;

    public static readonly DependencyProperty SegmentsProperty =
        DependencyProperty.Register(
            nameof(Segments),
            typeof(IReadOnlyList<VideoSegment>),
            typeof(SegmentEditorTrack),
            new FrameworkPropertyMetadata(Array.Empty<VideoSegment>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty NotesProperty =
        DependencyProperty.Register(
            nameof(Notes),
            typeof(IReadOnlyList<VideoNote>),
            typeof(SegmentEditorTrack),
            new FrameworkPropertyMetadata(Array.Empty<VideoNote>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PreviewSegmentProperty =
        DependencyProperty.Register(
            nameof(PreviewSegment),
            typeof(VideoSegment),
            typeof(SegmentEditorTrack),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PreviewIsEraseProperty =
        DependencyProperty.Register(
            nameof(PreviewIsErase),
            typeof(bool),
            typeof(SegmentEditorTrack),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(
            nameof(Maximum),
            typeof(double),
            typeof(SegmentEditorTrack),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsHighlightsModeProperty =
        DependencyProperty.Register(
            nameof(IsHighlightsMode),
            typeof(bool),
            typeof(SegmentEditorTrack),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsHighlightsMode
    {
        get => (bool)GetValue(IsHighlightsModeProperty);
        set => SetValue(IsHighlightsModeProperty, value);
    }

    public static readonly DependencyProperty CurrentPositionProperty =
        DependencyProperty.Register(
            nameof(CurrentPosition),
            typeof(double),
            typeof(SegmentEditorTrack),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<VideoSegment> Segments
    {
        get => (IReadOnlyList<VideoSegment>)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public IReadOnlyList<VideoNote> Notes
    {
        get => (IReadOnlyList<VideoNote>)GetValue(NotesProperty);
        set => SetValue(NotesProperty, value);
    }

    public VideoSegment? PreviewSegment
    {
        get => (VideoSegment?)GetValue(PreviewSegmentProperty);
        set => SetValue(PreviewSegmentProperty, value);
    }

    public bool PreviewIsErase
    {
        get => (bool)GetValue(PreviewIsEraseProperty);
        set => SetValue(PreviewIsEraseProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double CurrentPosition
    {
        get => (double)GetValue(CurrentPositionProperty);
        set => SetValue(CurrentPositionProperty, value);
    }

    public SegmentEditorTrack()
    {
        Height = 28;
        SnapsToDevicePixels = true;
        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        _holdTimer.Tick += HoldTimer_Tick;
    }

    public SegmentHitResult UpdateHover(Point pt)
    {
        var hit = HitTestPoint(pt);
        string? nextSegId = hit.Segment?.Id;
        string? nextNoteId = hit.Note?.Id;
        if (nextSegId != _hoveredSegmentId || nextNoteId != _hoveredNoteId || hit.Kind != _hoveredKind)
        {
            _hoveredSegmentId = nextSegId;
            _hoveredNoteId = nextNoteId;
            _hoveredKind = hit.Kind;
            InvalidateVisual();
        }
        return hit;
    }

    public SegmentHitResult HitTestPoint(Point pt)
    {
        double max = Maximum;
        double width = ActualWidth;
        double height = ActualHeight;
        if (max <= 0.01 || width <= TrackMargin * 2.0)
            return SegmentHitResult.None;

        double centerY = height * 0.5;
        double usable = width - (TrackMargin * 2.0);

        // 1. Prioritize Note pins along the track so timestamped notes are always effortless to click/edit
        var notes = Notes;
        if (notes is not null && notes.Count > 0 && _resizingSegmentId is null)
        {
            VideoNote? bestNote = null;
            double bestDist = 8.5;
            for (int i = 0; i < notes.Count; i++)
            {
                double nx = TrackMargin + Math.Clamp(notes[i].TimestampSeconds / max, 0.0, 1.0) * usable;
                double dist = Math.Abs(pt.X - nx);
                if (dist <= bestDist)
                {
                    bestDist = dist;
                    bestNote = notes[i];
                }
            }
            if (bestNote is not null)
                return new SegmentHitResult(SegmentHitKind.NotePin, null, bestNote);
        }

        var segs = Segments;
        if (segs is null || segs.Count == 0)
            return SegmentHitResult.None;

        // 2. Check active hovered segment's delete button and handles
        if (!string.IsNullOrEmpty(_hoveredSegmentId) && _resizingSegmentId is null)
        {
            var active = segs.FirstOrDefault(s => s.Id == _hoveredSegmentId);
            if (active is not null)
            {
                var g = ComputeGeometry(active, max, width, centerY);

                double dx = pt.X - g.DeleteCenterX;
                double dy = pt.Y - g.DeleteCenterY;
                if ((dx * dx + dy * dy) <= (DeleteRadius + 2.5) * (DeleteRadius + 2.5))
                    return new SegmentHitResult(SegmentHitKind.DeleteButton, active);

                if (Math.Abs(pt.X - g.LeftHandleX) <= 6.5)
                    return new SegmentHitResult(SegmentHitKind.LeftHandle, active);
                if (Math.Abs(pt.X - g.RightHandleX) <= 6.5)
                    return new SegmentHitResult(SegmentHitKind.RightHandle, active);
            }
        }

        // 3. Hit-test handles and segment bodies across all segments
        VideoSegment? bestHandleSeg = null;
        SegmentHitKind bestHandleKind = SegmentHitKind.None;
        double bestHandleDist = 6.0;

        VideoSegment? bestBodySeg = null;
        double bestBodyDist = double.MaxValue;

        for (int i = 0; i < segs.Count; i++)
        {
            var seg = segs[i];
            var g = ComputeGeometry(seg, max, width, centerY);

            double dLeft = Math.Abs(pt.X - g.LeftHandleX);
            if (dLeft <= bestHandleDist)
            {
                bestHandleDist = dLeft;
                bestHandleSeg = seg;
                bestHandleKind = SegmentHitKind.LeftHandle;
            }

            double dRight = Math.Abs(pt.X - g.RightHandleX);
            if (dRight <= bestHandleDist)
            {
                bestHandleDist = dRight;
                bestHandleSeg = seg;
                bestHandleKind = SegmentHitKind.RightHandle;
            }

            if (pt.X >= g.VisX1 - 3.0 && pt.X <= g.VisX2 + 3.0)
            {
                double distMid = Math.Abs(pt.X - g.MidX);
                if (distMid < bestBodyDist)
                {
                    bestBodyDist = distMid;
                    bestBodySeg = seg;
                }
            }
        }

        if (bestHandleSeg is not null)
            return new SegmentHitResult(bestHandleKind, bestHandleSeg);
        if (bestBodySeg is not null)
            return new SegmentHitResult(SegmentHitKind.SegmentBody, bestBodySeg);

        return SegmentHitResult.None;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        Point pt = e.GetPosition(this);
        var hit = UpdateHover(pt);

        if (hit.Kind == SegmentHitKind.NotePin && hit.Note is not null)
        {
            NoteClicked?.Invoke(hit.Note);
            e.Handled = true;
            return;
        }

        if (hit.Segment is null) return;

        if (hit.Kind == SegmentHitKind.DeleteButton)
        {
            _holdDeleteSegId = hit.Segment.Id;
            _holdStartUtc = DateTime.UtcNow;
            _holdProgress = 0.02;
            _holdTimer.Start();
            CaptureMouse();
            InvalidateVisual();
            string k = hit.Segment.Kind == VideoSegmentKind.Highlight ? "Highlight" : "Skip";
            StatusHintChanged?.Invoke($"Hold × for 1s to remove {k} (or Right-click)");
            e.Handled = true;
            return;
        }

        if (hit.Kind is SegmentHitKind.LeftHandle or SegmentHitKind.RightHandle)
        {
            _resizingSegmentId = hit.Segment.Id;
            _resizingEdge = hit.Kind;
            _resizingKind = hit.Segment.Kind;
            _resizeOrigStart = hit.Segment.StartSeconds;
            _resizeOrigEnd = hit.Segment.EndSeconds;
            _resizeCurrentStart = _resizeOrigStart;
            _resizeCurrentEnd = _resizeOrigEnd;
            Cursor = Cursors.SizeWE;
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (hit.Kind == SegmentHitKind.SegmentBody)
        {
            SegmentClicked?.Invoke(hit.Segment);
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        Point pt = e.GetPosition(this);

        if (_resizingSegmentId is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            double sec = XToSeconds(pt.X);
            double maxDur = Math.Max(Maximum, _resizeOrigEnd);

            if (_resizingEdge == SegmentHitKind.LeftHandle)
            {
                _resizeCurrentStart = Math.Clamp(sec, 0.0, Math.Max(0.0, _resizeOrigEnd - SegmentTimelineService.MinSegmentLength));
                _resizeCurrentEnd = _resizeOrigEnd;
            }
            else
            {
                _resizeCurrentStart = _resizeOrigStart;
                _resizeCurrentEnd = Math.Clamp(sec, _resizeOrigStart + SegmentTimelineService.MinSegmentLength, maxDur);
            }

            InvalidateVisual();
            string label = _resizingKind == VideoSegmentKind.Highlight ? "Highlight" : "Skip";
            double len = Math.Max(0, _resizeCurrentEnd - _resizeCurrentStart);
            StatusHintChanged?.Invoke(
                $"Resize {label}: {TimeFormatter.FormatDuration(_resizeCurrentStart)} – {TimeFormatter.FormatDuration(_resizeCurrentEnd)} ({TimeFormatter.FormatDuration(len)})");
            return;
        }

        var hit = UpdateHover(pt);

        if (hit.Kind == SegmentHitKind.NotePin && hit.Note is not null)
        {
            Cursor = Cursors.Hand;
            ToolTip = $"Note ({hit.Note.TimeText}):\n{hit.Note.Text}\n\nClick to edit (without pausing) · Right-click to jump or delete";
            return;
        }

        if (hit.Segment is null)
        {
            Cursor = Cursors.Arrow;
            ToolTip = "Highlights (Gold), Skips (Red) & Notes (Cyan) · Click +HL, +Skip or +Note below";
            return;
        }

        Cursor = hit.Kind is SegmentHitKind.LeftHandle or SegmentHitKind.RightHandle
            ? Cursors.SizeWE
            : Cursors.Hand;

        string kindName = hit.Segment.Kind == VideoSegmentKind.Highlight ? "Highlight" : "Skip";
        string span = $"{TimeFormatter.FormatDuration(hit.Segment.StartSeconds)} – {TimeFormatter.FormatDuration(hit.Segment.EndSeconds)}";
        ToolTip = hit.Kind switch
        {
            SegmentHitKind.DeleteButton => $"Hold × for 1s to remove this {kindName} ({span}) · Undo available",
            SegmentHitKind.LeftHandle => $"Drag handle to change {kindName} start ({TimeFormatter.FormatDuration(hit.Segment.StartSeconds)})",
            SegmentHitKind.RightHandle => $"Drag handle to change {kindName} end ({TimeFormatter.FormatDuration(hit.Segment.EndSeconds)})",
            _ => $"{kindName} ({span}) · Click to jump · Drag handles to resize · Click × or Right-Click"
        };
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_holdDeleteSegId is not null) { CancelHoldDelete(showHint: true); if (IsMouseCaptured) ReleaseMouseCapture(); e.Handled = true; return; }
        if (_resizingSegmentId is null) return;

        CommitResize();
        if (IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_holdDeleteSegId is not null) CancelHoldDelete(showHint: false);
        if (_resizingSegmentId is not null)
            CommitResize();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_resizingSegmentId is null)
        {
            _hoveredSegmentId = null;
            _hoveredNoteId = null;
            _hoveredKind = SegmentHitKind.None;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);

        var hit = HitTestPoint(e.GetPosition(this));

        if (hit.Kind == SegmentHitKind.NotePin && hit.Note is not null)
        {
            e.Handled = true;
            var note = hit.Note;
            var noteMenu = new ContextMenu();

            var jumpNote = new MenuItem { Header = $"Jump to {note.TimeText}" };
            jumpNote.Click += (_, _) => NoteJumpRequested?.Invoke(note);
            noteMenu.Items.Add(jumpNote);

            var editNote = new MenuItem { Header = "Edit Note (without pausing)" };
            editNote.Click += (_, _) => NoteClicked?.Invoke(note);
            noteMenu.Items.Add(editNote);

            noteMenu.Items.Add(new Separator());

            var delNote = new MenuItem { Header = "× Delete Note" };
            delNote.Click += (_, _) => NoteDeleted?.Invoke(note.Id);
            noteMenu.Items.Add(delNote);

            noteMenu.PlacementTarget = this;
            noteMenu.IsOpen = true;
            return;
        }

        if (hit.Segment is null) return;

        e.Handled = true;
        var seg = hit.Segment;
        bool isHighlight = seg.Kind == VideoSegmentKind.Highlight;
        string kindName = isHighlight ? "Highlight" : "Skip";
        string span = $"{TimeFormatter.FormatDuration(seg.StartSeconds)} – {TimeFormatter.FormatDuration(seg.EndSeconds)}";

        var menu = new ContextMenu();

        var jumpItem = new MenuItem { Header = $"Jump to {kindName} ({span})" };
        jumpItem.Click += (_, _) => SegmentClicked?.Invoke(seg);
        menu.Items.Add(jumpItem);

        var convertItem = new MenuItem { Header = isHighlight ? "Convert to Skip (Red)" : "Convert to Highlight (Gold)" };
        convertItem.Click += (_, _) => SegmentKindToggled?.Invoke(seg.Id);
        menu.Items.Add(convertItem);

        menu.Items.Add(new Separator());

        var removeItem = new MenuItem { Header = $"× Remove this {kindName}" };
        removeItem.Click += (_, _) => SegmentDeleted?.Invoke(seg.Id);
        menu.Items.Add(removeItem);

        var clearAllItem = new MenuItem { Header = $"× Clear All {kindName}s in Video" };
        clearAllItem.Click += (_, _) => ClearKindRequested?.Invoke(seg.Kind);
        menu.Items.Add(clearAllItem);

        menu.PlacementTarget = this;
        menu.IsOpen = true;
    }

    private void CommitResize()
    {
        string? id = _resizingSegmentId;
        double st = _resizeCurrentStart;
        double en = _resizeCurrentEnd;

        _resizingSegmentId = null;
        _resizingEdge = SegmentHitKind.None;
        Cursor = Cursors.Arrow;
        InvalidateVisual();

        if (!string.IsNullOrEmpty(id))
            SegmentResized?.Invoke(id, st, en);
    }

    private double XToSeconds(double x)
    {
        double max = Maximum;
        double usable = Math.Max(1.0, ActualWidth - (TrackMargin * 2.0));
        double ratio = Math.Clamp((x - TrackMargin) / usable, 0.0, 1.0);
        return ratio * max;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= TrackMargin * 2.0 || height <= 4.0) return;

        dc.DrawRoundedRectangle(IsHighlightsMode ? HlModeBg : LaneBg, IsHighlightsMode ? HlModeBorderPen : LaneBorderPen, new Rect(0.5, 0.5, width - 1.0, height - 1.0), 6.0, 6.0);

        double max = Maximum;
        double centerY = height * 0.5;
        var segs = Segments;
        var notes = Notes;
        var preview = PreviewSegment;

        bool hasAny = (segs is { Count: > 0 }) || (notes is { Count: > 0 }) || preview is not null;
        if (!hasAny)
        {
            var ft = new FormattedText(
                "Highlights (Gold) · Skips (Red) · Notes (Cyan)  —  Click +HL, +Skip or +Note below",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                HintTypeface,
                10.0,
                EmptyHintBrush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);

            double tx = Math.Max(12.0, (width - ft.Width) * 0.5);
            double ty = (height - ft.Height) * 0.5;
            dc.DrawText(ft, new Point(tx, ty));
        }

        // 1. Saved Highlight & Skip bands
        if (segs is not null && segs.Count > 0 && max > 0.01)
        {
            VideoSegment? activeSeg = null;
            for (int i = 0; i < segs.Count; i++)
            {
                var seg = segs[i];
                if (seg.Id == _hoveredSegmentId || seg.Id == _resizingSegmentId)
                {
                    activeSeg = seg;
                    continue;
                }
                DrawSegment(dc, seg, max, width, centerY, isActive: false);
            }

            if (activeSeg is not null)
                DrawSegment(dc, activeSeg, max, width, centerY, isActive: true);
        }

        // 2. Live growing preview while marking Highlight / Skip
        if (preview is not null && max > 0.01)
        {
            double usable = width - (TrackMargin * 2.0);
            double x1 = TrackMargin + Math.Clamp(preview.StartSeconds / max, 0.0, 1.0) * usable;
            double x2 = TrackMargin + Math.Clamp(preview.EndSeconds / max, 0.0, 1.0) * usable;
            double w = Math.Max(6.0, x2 - x1);

            Brush fill = PreviewIsErase
                ? EraseFill
                : (preview.Kind == VideoSegmentKind.Highlight ? HighlightHoverFill : SkipHoverFill);

            dc.DrawRoundedRectangle(fill, LiveGlowPen, new Rect(x1, centerY - 8.0, w, 16.0), 4.0, 4.0);
        }

        // 3. Cyan Timestamped Note Pins (drawn cleanly on top so they are always visible & clickable)
        if (notes is not null && notes.Count > 0 && max > 0.01)
        {
            double usable = width - (TrackMargin * 2.0);
            VideoNote? hoveredNote = null;

            for (int i = 0; i < notes.Count; i++)
            {
                var n = notes[i];
                if (n.Id == _hoveredNoteId)
                {
                    hoveredNote = n;
                    continue;
                }
                double nx = TrackMargin + Math.Clamp(n.TimestampSeconds / max, 0.0, 1.0) * usable;
                DrawNotePin(dc, nx, height, isHovered: false);
            }

            if (hoveredNote is not null)
            {
                double nx = TrackMargin + Math.Clamp(hoveredNote.TimestampSeconds / max, 0.0, 1.0) * usable;
                DrawNotePin(dc, nx, height, isHovered: true);
            }
        }

        // 4. Synced Playhead needle
        if (max > 0.01)
        {
            double usable = width - (TrackMargin * 2.0);
            double px = TrackMargin + Math.Clamp(CurrentPosition / max, 0.0, 1.0) * usable;
            dc.DrawLine(PlayheadPen, new Point(px, 2.0), new Point(px, height - 2.0));
        }
    }

    private static void DrawNotePin(DrawingContext dc, double x, double height, bool isHovered)
    {
        dc.DrawLine(NoteStemPen, new Point(x, 4.0), new Point(x, height - 3.0));

        double r = isHovered ? 6.2 : 5.0;
        double cy = height * 0.5;
        Brush fill = isHovered ? NoteHoverFill : NoteFill;

        var diamond = new StreamGeometry();
        using (var ctx = diamond.Open())
        {
            ctx.BeginFigure(new Point(x, cy - r), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(x + r, cy), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(x, cy + r), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(x - r, cy), isStroked: true, isSmoothJoin: false);
        }
        diamond.Freeze();
        dc.DrawGeometry(fill, DarkOutlinePen, diamond);
    }

    private void DrawSegment(DrawingContext dc, VideoSegment seg, double max, double width, double centerY, bool isActive)
    {
        var g = ComputeGeometry(seg, max, width, centerY);
        double bandH = isActive ? 15.0 : 12.0;
        double topY = centerY - (bandH * 0.5);

        Brush fill = seg.Kind == VideoSegmentKind.Highlight
            ? (isActive ? HighlightHoverFill : HighlightFill)
            : (isActive ? SkipHoverFill : (IsHighlightsMode ? SkipDimmedFill : SkipFill));

        dc.DrawRoundedRectangle(fill, isActive ? DarkOutlinePen : null, new Rect(g.VisX1, topY, g.VisX2 - g.VisX1, bandH), 3.5, 3.5);

        if (!isActive)
        {
            dc.DrawRoundedRectangle(HandleFill, null, new Rect(g.VisX1, topY + 1.0, 2.2, bandH - 2.0), 1.0, 1.0);
            dc.DrawRoundedRectangle(HandleFill, null, new Rect(g.VisX2 - 2.2, topY + 1.0, 2.2, bandH - 2.0), 1.0, 1.0);
            return;
        }

        Brush leftFill = _hoveredKind == SegmentHitKind.LeftHandle ? HandleHoverFill : HandleFill;
        Brush rightFill = _hoveredKind == SegmentHitKind.RightHandle ? HandleHoverFill : HandleFill;

        dc.DrawRoundedRectangle(leftFill, DarkOutlinePen, new Rect(g.LeftHandleX - 3.0, centerY - 9.0, 6.0, 18.0), 2.5, 2.5);
        dc.DrawRoundedRectangle(rightFill, DarkOutlinePen, new Rect(g.RightHandleX - 3.0, centerY - 9.0, 6.0, 18.0), 2.5, 2.5);

        if (_resizingSegmentId is null)
        {
            var center = new Point(g.DeleteCenterX, g.DeleteCenterY);
            Brush bg = _hoveredKind == SegmentHitKind.DeleteButton ? DeleteHoverBg : DeleteBg;
            dc.DrawEllipse(bg, DeleteBorderPen, center, DeleteRadius, DeleteRadius);

            const double r = 2.8;
            dc.DrawLine(DeleteCrossPen, new Point(center.X - r, center.Y - r), new Point(center.X + r, center.Y + r));
            dc.DrawLine(DeleteCrossPen, new Point(center.X + r, center.Y - r), new Point(center.X - r, center.Y + r));
            if (_holdDeleteSegId == seg.Id && _holdProgress > 0.01) DrawHoldRing(dc, center, DeleteRadius + 1.8, _holdProgress);
        }
    }

    private SegmentVisualGeom ComputeGeometry(VideoSegment seg, double max, double width, double centerY)
    {
        double start = seg.Id == _resizingSegmentId ? _resizeCurrentStart : seg.StartSeconds;
        double end = seg.Id == _resizingSegmentId ? _resizeCurrentEnd : seg.EndSeconds;

        double usable = width - (TrackMargin * 2.0);
        double rawX1 = TrackMargin + Math.Clamp(start / max, 0.0, 1.0) * usable;
        double rawX2 = TrackMargin + Math.Clamp(end / max, 0.0, 1.0) * usable;

        double visW = Math.Max(MinVisualWidth, rawX2 - rawX1);
        double midX = (rawX1 + rawX2) * 0.5;
        double visX1 = Math.Clamp(midX - visW * 0.5, TrackMargin, Math.Max(TrackMargin, width - TrackMargin - visW));
        double visX2 = visX1 + visW;

        double leftHandleX = visX1;
        double rightHandleX = visX2;

        double deleteCenterX = (visX2 - visX1) >= 28.0
            ? (visX2 - 9.0)
            : (visX2 + 12.0 <= width - 10.0 ? visX2 + 12.0 : Math.Max(10.0, visX1 - 12.0));

        return new SegmentVisualGeom(visX1, visX2, midX, leftHandleX, rightHandleX, deleteCenterX, 7.5);
    }

    private readonly record struct SegmentVisualGeom(
        double VisX1,
        double VisX2,
        double MidX,
        double LeftHandleX,
        double RightHandleX,
        double DeleteCenterX,
        double DeleteCenterY);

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

    private void HoldTimer_Tick(object? sender, EventArgs e)
    {
        if (_holdDeleteSegId is null) { _holdTimer.Stop(); return; }
        _holdProgress = Math.Clamp((DateTime.UtcNow - _holdStartUtc).TotalMilliseconds / HoldDeleteDurationMs, 0.0, 1.0);
        InvalidateVisual();
        if (_holdProgress >= 1.0)
        {
            string id = _holdDeleteSegId;
            _holdTimer.Stop();
            _holdDeleteSegId = null;
            _holdProgress = 0.0;
            _hoveredSegmentId = null;
            _hoveredKind = SegmentHitKind.None;
            Cursor = Cursors.Arrow;
            if (IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
            SegmentDeleted?.Invoke(id);
        }
    }

    private void CancelHoldDelete(bool showHint)
    {
        bool was = _holdDeleteSegId is not null;
        _holdTimer.Stop();
        _holdDeleteSegId = null;
        _holdProgress = 0.0;
        InvalidateVisual();
        if (was && showHint)
            StatusHintChanged?.Invoke("Deletion cancelled — hold × for 1s (or Right-click) to remove");
    }

    private static void DrawHoldRing(DrawingContext dc, Point center, double radius, double progress)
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
}

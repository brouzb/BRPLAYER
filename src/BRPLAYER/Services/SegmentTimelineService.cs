using BRPLAYER.Models;

namespace BRPLAYER.Services;

/// <summary>
/// Pure, deterministic interval math & playback routing engine for video Highlights and Skips:
/// - Paint (Ctrl / D): clamps, trims conflicting kind, merges adjacent/overlapping ranges
/// - Erase (Alt / S): cleanly trims or splits existing intervals
/// - Resize & Delete: direct seek-bar handle editing and single-segment removal
/// - Playback routing: ApplySkips, IgnoreSkips, and HighlightsOnly decisions
/// </summary>
public sealed record CourseHighlightStats(
    int TotalHighlightClips,
    int HighlightedFileCount,
    double TotalHighlightSeconds,
    int TotalSkipClips,
    double TotalSkipSeconds,
    bool IsAllAudioSources);

public sealed record CourseHighlightJumpTarget(
    MediaItem Item,
    double StartSeconds,
    int ItemIndex);

public static class SegmentTimelineService
{
    public const double MinSegmentLength = 0.25;
    public const double MergeGapSeconds = 0.35;

    public static bool PaintRange(
        List<VideoSegment> segments,
        VideoSegmentKind kind,
        double rawStart,
        double rawEnd,
        double maxDuration)
    {
        var (start, end) = NormalizeBounds(rawStart, rawEnd, maxDuration);
        if (end - start < MinSegmentLength)
            return false;

        // Keep Highlights and Skips mutually exclusive so a timestamp never has ambiguous rules
        VideoSegmentKind opposite = kind == VideoSegmentKind.Highlight
            ? VideoSegmentKind.Skip
            : VideoSegmentKind.Highlight;
        SubtractRangeInPlace(segments, opposite, start, end);

        segments.Add(new VideoSegment
        {
            Kind = kind,
            StartSeconds = start,
            EndSeconds = end
        });

        NormalizeAndMergeInPlace(segments, maxDuration);
        return true;
    }

    public static bool EraseRange(
        List<VideoSegment> segments,
        VideoSegmentKind kind,
        double rawStart,
        double rawEnd,
        double maxDuration)
    {
        var (start, end) = NormalizeBounds(rawStart, rawEnd, maxDuration);
        if (end - start < 0.05)
            return false;

        bool changed = SubtractRangeInPlace(segments, kind, start, end);
        if (changed)
            NormalizeAndMergeInPlace(segments, maxDuration);
        return changed;
    }

    public static bool ResizeSegment(
        List<VideoSegment> segments,
        string segmentId,
        double rawStart,
        double rawEnd,
        double maxDuration)
    {
        var target = segments.FirstOrDefault(s => s.Id == segmentId);
        if (target is null) return false;

        var (start, end) = NormalizeBounds(rawStart, rawEnd, maxDuration);
        if (end - start < MinSegmentLength)
            return false;

        VideoSegmentKind kind = target.Kind;
        VideoSegmentKind opposite = kind == VideoSegmentKind.Highlight
            ? VideoSegmentKind.Skip
            : VideoSegmentKind.Highlight;

        target.StartSeconds = start;
        target.EndSeconds = end;

        SubtractRangeInPlace(segments, opposite, start, end);
        NormalizeAndMergeInPlace(segments, maxDuration);
        return true;
    }

    public static bool ToggleSegmentKind(List<VideoSegment> segments, string segmentId, double maxDuration)
    {
        var target = segments.FirstOrDefault(s => s.Id == segmentId);
        if (target is null) return false;

        VideoSegmentKind newKind = target.Kind == VideoSegmentKind.Highlight
            ? VideoSegmentKind.Skip
            : VideoSegmentKind.Highlight;
        double start = target.StartSeconds;
        double end = target.EndSeconds;

        segments.Remove(target);
        return PaintRange(segments, newKind, start, end, maxDuration);
    }

    public static bool RemoveSegment(List<VideoSegment> segments, string segmentId)
    {
        int removed = segments.RemoveAll(s => s.Id == segmentId);
        return removed > 0;
    }

    public static int ClearKind(List<VideoSegment> segments, VideoSegmentKind kind)
    {
        return segments.RemoveAll(s => s.Kind == kind);
    }

    public static SegmentPlaybackDecision EvaluatePlaybackAction(
        IReadOnlyList<VideoSegment> segments,
        SegmentPlaybackMode mode,
        double currentPos,
        double videoDuration)
    {
        if (segments.Count == 0 || mode == SegmentPlaybackMode.IgnoreSkips)
            return SegmentPlaybackDecision.Continue;

        if (mode == SegmentPlaybackMode.ApplySkips)
        {
            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                if (seg.Kind != VideoSegmentKind.Skip) continue;

                if (currentPos >= seg.StartSeconds - 0.05 && currentPos < seg.EndSeconds - 0.15)
                {
                    double jumpTo = seg.EndSeconds + 0.05;
                    if (videoDuration > 0.5 && jumpTo >= videoDuration - 0.15)
                        jumpTo = Math.Max(0.0, videoDuration - 0.1);

                    return new SegmentPlaybackDecision(true, jumpTo, false, "Skipped cut section");
                }
            }
            return SegmentPlaybackDecision.Continue;
        }

        if (mode == SegmentPlaybackMode.HighlightsOnly)
        {
            var highlights = segments
                .Where(s => s.Kind == VideoSegmentKind.Highlight && s.DurationSeconds >= MinSegmentLength)
                .OrderBy(s => s.StartSeconds)
                .ToList();

            if (highlights.Count == 0)
                return SegmentPlaybackDecision.Continue;

            // Already inside a highlight segment -> keep playing smoothly
            for (int i = 0; i < highlights.Count; i++)
            {
                var h = highlights[i];
                if (currentPos >= h.StartSeconds - 0.2 && currentPos < h.EndSeconds - 0.12)
                    return SegmentPlaybackDecision.Continue;
            }

            // Jump to the next highlight ahead of current position
            for (int i = 0; i < highlights.Count; i++)
            {
                var h = highlights[i];
                if (h.StartSeconds > currentPos - 0.1)
                    return new SegmentPlaybackDecision(true, h.StartSeconds, false, $"Highlight {i + 1}/{highlights.Count}");
            }

            // Passed the final highlight of this video
            return new SegmentPlaybackDecision(false, 0, true, "Finished all highlights in video");
        }

        return SegmentPlaybackDecision.Continue;
    }

    private static bool SubtractRangeInPlace(
        List<VideoSegment> segments,
        VideoSegmentKind kind,
        double eraseStart,
        double eraseEnd)
    {
        bool changed = false;
        var updated = new List<VideoSegment>(segments.Count + 1);

        foreach (var seg in segments)
        {
            if (seg.Kind != kind || seg.EndSeconds <= eraseStart || seg.StartSeconds >= eraseEnd)
            {
                updated.Add(seg);
                continue;
            }

            changed = true;

            // Left remainder before erased span
            if (seg.StartSeconds < eraseStart && (eraseStart - seg.StartSeconds) >= MinSegmentLength)
            {
                updated.Add(new VideoSegment
                {
                    Id = seg.Id,
                    Kind = kind,
                    StartSeconds = seg.StartSeconds,
                    EndSeconds = eraseStart
                });
            }

            // Right remainder after erased span
            if (seg.EndSeconds > eraseEnd && (seg.EndSeconds - eraseEnd) >= MinSegmentLength)
            {
                updated.Add(new VideoSegment
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Kind = kind,
                    StartSeconds = eraseEnd,
                    EndSeconds = seg.EndSeconds
                });
            }
        }

        if (changed)
        {
            segments.Clear();
            segments.AddRange(updated);
        }
        return changed;
    }

    private static void NormalizeAndMergeInPlace(List<VideoSegment> segments, double maxDuration)
    {
        var mergedAll = new List<VideoSegment>(segments.Count);

        foreach (var kind in new[] { VideoSegmentKind.Highlight, VideoSegmentKind.Skip })
        {
            var ordered = segments
                .Where(s => s.Kind == kind)
                .Select(s =>
                {
                    var (st, en) = NormalizeBounds(s.StartSeconds, s.EndSeconds, maxDuration);
                    s.StartSeconds = st;
                    s.EndSeconds = en;
                    return s;
                })
                .Where(s => s.DurationSeconds >= MinSegmentLength)
                .OrderBy(s => s.StartSeconds)
                .ToList();

            foreach (var seg in ordered)
            {
                if (mergedAll.Count > 0 &&
                    mergedAll[^1].Kind == kind &&
                    seg.StartSeconds <= mergedAll[^1].EndSeconds + MergeGapSeconds)
                {
                    mergedAll[^1].EndSeconds = Math.Max(mergedAll[^1].EndSeconds, seg.EndSeconds);
                }
                else
                {
                    mergedAll.Add(seg);
                }
            }
        }

        mergedAll.Sort((a, b) => a.StartSeconds.CompareTo(b.StartSeconds));
        segments.Clear();
        segments.AddRange(mergedAll);
    }

    private static (double Start, double End) NormalizeBounds(double a, double b, double maxDuration)
    {
        double start = Math.Min(a, b);
        double end = Math.Max(a, b);
        if (double.IsNaN(start) || double.IsInfinity(start) || start < 0) start = 0;
        if (double.IsNaN(end) || double.IsInfinity(end) || end < 0) end = 0;

        if (maxDuration > 0.1)
        {
            start = Math.Clamp(start, 0.0, maxDuration);
            end = Math.Clamp(end, 0.0, maxDuration);
        }
        return (Math.Round(start, 2), Math.Round(end, 2));
    }

    public static CourseHighlightStats GetCourseHighlightStats(CoursePlaylist? playlist)
    {
        if (playlist is null || playlist.Items.Count == 0)
            return new CourseHighlightStats(0, 0, 0, 0, 0, false);

        int hlClips = 0;
        int hlFiles = 0;
        double hlSec = 0.0;
        int skipClips = 0;
        double skipSec = 0.0;
        bool hasAnyHighlightedMedia = false;
        bool allAudio = true;

        foreach (var item in playlist.Items)
        {
            if (item.Segments is null || item.Segments.Count == 0) continue;

            bool itemHasHl = false;
            foreach (var seg in item.Segments)
            {
                if (seg.DurationSeconds < MinSegmentLength) continue;
                if (seg.Kind == VideoSegmentKind.Highlight)
                {
                    hlClips++;
                    hlSec += seg.DurationSeconds;
                    itemHasHl = true;
                }
                else if (seg.Kind == VideoSegmentKind.Skip)
                {
                    skipClips++;
                    skipSec += seg.DurationSeconds;
                }
            }

            if (itemHasHl)
            {
                hlFiles++;
                hasAnyHighlightedMedia = true;
                if (!item.IsAudio) allAudio = false;
            }
        }

        return new CourseHighlightStats(hlClips, hlFiles, hlSec, skipClips, skipSec, hasAnyHighlightedMedia && allAudio);
    }

    public static CourseHighlightJumpTarget? FindFirstHighlightedItem(
        CoursePlaylist? playlist,
        bool requireFileExistsOnDisk = true)
    {
        return FindHighlightedItemFromIndex(playlist, 0, requireFileExistsOnDisk);
    }

    public static CourseHighlightJumpTarget? FindNextHighlightedItemAfter(
        CoursePlaylist? playlist,
        string? currentItemId,
        bool requireFileExistsOnDisk = true)
    {
        if (playlist is null || playlist.Items.Count == 0) return null;

        int startIdx = 0;
        if (!string.IsNullOrEmpty(currentItemId))
        {
            int curIdx = playlist.Items.FindIndex(i => i.Id == currentItemId);
            startIdx = curIdx >= 0 ? curIdx + 1 : 0;
        }

        return FindHighlightedItemFromIndex(playlist, startIdx, requireFileExistsOnDisk);
    }

    private static CourseHighlightJumpTarget? FindHighlightedItemFromIndex(
        CoursePlaylist? playlist,
        int startIndex,
        bool requireFileExistsOnDisk)
    {
        if (playlist is null || startIndex < 0 || startIndex >= playlist.Items.Count)
            return null;

        for (int i = startIndex; i < playlist.Items.Count; i++)
        {
            var item = playlist.Items[i];
            if (requireFileExistsOnDisk && !item.ExistsOnDisk) continue;
            if (item.Segments is null || item.Segments.Count == 0) continue;

            var firstHl = item.Segments
                .Where(s => s.Kind == VideoSegmentKind.Highlight && s.DurationSeconds >= MinSegmentLength)
                .OrderBy(s => s.StartSeconds)
                .FirstOrDefault();

            if (firstHl is not null)
                return new CourseHighlightJumpTarget(item, firstHl.StartSeconds, i);
        }

        return null;
    }

    public static List<CourseHighlightReelItem> BuildCourseHighlightReel(CoursePlaylist? playlist)
    {
        var result = new List<CourseHighlightReelItem>();
        if (playlist is null || playlist.Items.Count == 0) return result;

        double acc = 0.0;
        for (int i = 0; i < playlist.Items.Count; i++)
        {
            var item = playlist.Items[i];
            if (item.Segments is null || item.Segments.Count == 0) continue;

            var ordered = item.Segments
                .Where(s => s.Kind == VideoSegmentKind.Highlight && s.DurationSeconds >= MinSegmentLength)
                .OrderBy(s => s.StartSeconds);

            foreach (var seg in ordered)
            {
                double dur = seg.DurationSeconds;
                result.Add(new CourseHighlightReelItem(
                    MediaItemId: item.Id,
                    EpisodeNumber: i + 1,
                    EpisodeTitle: item.Title,
                    SegmentId: seg.Id,
                    StartSeconds: seg.StartSeconds,
                    EndSeconds: seg.EndSeconds,
                    MediaDurationSeconds: item.DurationSeconds,
                    ReelStartSeconds: acc,
                    ReelEndSeconds: acc + dur));
                acc += dur;
            }
        }
        return result;
    }

    public static double MapToCourseReelPosition(
        IReadOnlyList<CourseHighlightReelItem> reel,
        string? activeMediaItemId,
        double activePositionSeconds)
    {
        if (reel.Count == 0 || string.IsNullOrEmpty(activeMediaItemId))
            return -1.0;

        for (int i = 0; i < reel.Count; i++)
        {
            var clip = reel[i];
            if (clip.MediaItemId == activeMediaItemId &&
                activePositionSeconds >= clip.StartSeconds - 0.15 &&
                activePositionSeconds <= clip.EndSeconds + 0.15)
            {
                double offset = Math.Clamp(activePositionSeconds - clip.StartSeconds, 0.0, clip.DurationSeconds);
                return clip.ReelStartSeconds + offset;
            }
        }
        return -1.0;
    }

    public static (List<CourseTimelineSegment> Segments, List<CourseTimelineNote> Notes) BuildCourseTimelineAnnotations(CoursePlaylist? playlist)
    {
        var segs = new List<CourseTimelineSegment>();
        var notes = new List<CourseTimelineNote>();
        if (playlist is null || playlist.Items.Count == 0)
            return (segs, notes);

        double acc = 0.0;
        for (int i = 0; i < playlist.Items.Count; i++)
        {
            var item = playlist.Items[i];
            double epDur = Math.Max(0.0, item.DurationSeconds);

            if (epDur > 0.01)
            {
                if (item.Segments is { Count: > 0 })
                {
                    foreach (var s in item.Segments)
                    {
                        if (s.DurationSeconds < MinSegmentLength) continue;
                        double localStart = Math.Clamp(s.StartSeconds, 0.0, epDur);
                        double localEnd = Math.Clamp(s.EndSeconds, localStart, epDur);
                        if (localEnd - localStart < MinSegmentLength) continue;

                        segs.Add(new CourseTimelineSegment(
                            MediaItemId: item.Id,
                            EpisodeNumber: i + 1,
                            EpisodeTitle: item.Title,
                            SegmentId: s.Id,
                            Kind: s.Kind,
                            CourseStartSeconds: acc + localStart,
                            CourseEndSeconds: acc + localEnd,
                            LocalStartSeconds: localStart,
                            LocalEndSeconds: localEnd));
                    }
                }

                if (item.Notes is { Count: > 0 })
                {
                    foreach (var n in item.Notes)
                    {
                        if (string.IsNullOrWhiteSpace(n.Text)) continue;
                        double localTs = Math.Clamp(n.TimestampSeconds, 0.0, epDur);
                        notes.Add(new CourseTimelineNote(
                            MediaItemId: item.Id,
                            EpisodeNumber: i + 1,
                            EpisodeTitle: item.Title,
                            CourseTimestampSeconds: acc + localTs,
                            Note: n.Clone()));
                    }
                }
            }

            acc += epDur;
        }

        segs.Sort((a, b) => a.CourseStartSeconds.CompareTo(b.CourseStartSeconds));
        notes.Sort((a, b) => a.CourseTimestampSeconds.CompareTo(b.CourseTimestampSeconds));
        return (segs, notes);
    }

    public static bool IsTimestampInHighlight(
        IReadOnlyList<VideoSegment>? segments,
        double seconds,
        double toleranceSeconds = 0.75)
    {
        if (segments is null || segments.Count == 0) return false;
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            if (s.Kind == VideoSegmentKind.Highlight &&
                s.DurationSeconds >= MinSegmentLength &&
                seconds >= s.StartSeconds - toleranceSeconds &&
                seconds <= s.EndSeconds + toleranceSeconds)
            {
                return true;
            }
        }
        return false;
    }
}

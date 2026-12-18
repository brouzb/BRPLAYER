using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;
using Microsoft.Data.Sqlite;

namespace BRPLAYER.Helpers;

public static class Phase18Verifier
{
    public static string RunAllChecks()
    {
        // 1. Interval Math: Paint, Merge, Opposite Trim, Split-Erase, Resize, Remove
        var segs = new List<VideoSegment>();
        SegmentTimelineService.PaintRange(segs, VideoSegmentKind.Highlight, 10, 30, 300);
        SegmentTimelineService.PaintRange(segs, VideoSegmentKind.Highlight, 30.2, 50, 300);
        bool mergeOk = segs.Count == 1 && segs[0].StartSeconds == 10 && segs[0].EndSeconds == 50;

        SegmentTimelineService.EraseRange(segs, VideoSegmentKind.Highlight, 20, 35, 300);
        bool splitEraseOk = segs.Count == 2 &&
                            segs[0].StartSeconds == 10 && segs[0].EndSeconds == 20 &&
                            segs[1].StartSeconds == 35 && segs[1].EndSeconds == 50;

        SegmentTimelineService.PaintRange(segs, VideoSegmentKind.Skip, 45, 80, 300);
        var hlAfterSkip = segs.Where(s => s.Kind == VideoSegmentKind.Highlight).ToList();
        var skAfterSkip = segs.Where(s => s.Kind == VideoSegmentKind.Skip).ToList();
        bool mutexOk = hlAfterSkip.Count == 2 && hlAfterSkip[1].EndSeconds == 45 &&
                       skAfterSkip.Count == 1 && skAfterSkip[0].StartSeconds == 45 && skAfterSkip[0].EndSeconds == 80;

        SegmentTimelineService.ResizeSegment(segs, skAfterSkip[0].Id, 42, 90, 300);
        var resizedSkip = segs.Single(s => s.Kind == VideoSegmentKind.Skip);
        bool resizeOk = resizedSkip.StartSeconds == 42 && resizedSkip.EndSeconds == 90 &&
                        segs.Where(s => s.Kind == VideoSegmentKind.Highlight).Last().EndSeconds == 42;

        // 2. Playback Routing Decisions
        var skipJump = SegmentTimelineService.EvaluatePlaybackAction(segs, SegmentPlaybackMode.ApplySkips, 50, 300);
        var ignoreSkip = SegmentTimelineService.EvaluatePlaybackAction(segs, SegmentPlaybackMode.IgnoreSkips, 50, 300);
        var hlStartJump = SegmentTimelineService.EvaluatePlaybackAction(segs, SegmentPlaybackMode.HighlightsOnly, 2, 300);
        var hlGapJump = SegmentTimelineService.EvaluatePlaybackAction(segs, SegmentPlaybackMode.HighlightsOnly, 25, 300);
        var hlEndCheck = SegmentTimelineService.EvaluatePlaybackAction(segs, SegmentPlaybackMode.HighlightsOnly, 95, 300);

        bool routerOk = skipJump.ShouldJump && Math.Abs(skipJump.TargetSeconds - 90.05) < 0.05 &&
                        !ignoreSkip.ShouldJump &&
                        hlStartJump.ShouldJump && hlStartJump.TargetSeconds == 10 &&
                        hlGapJump.ShouldJump && hlGapJump.TargetSeconds == 35 &&
                        !hlEndCheck.ShouldJump && hlEndCheck.ReachedEndOfHighlights;

        // 3. Verify ShortcutHintBar UserControl instantiates cleanly
        var dlg = new NoteEditorDialog(42.0);
        bool hintBarOk = dlg is not null;

        // 4. SQLite + JSON Persistence Roundtrip
        string tempMem = Path.Combine(Path.GetTempPath(), "BRPLAYER_P18_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempMem);
        try
        {
            var pl = new CoursePlaylist { Name = "Course Segments Test" };
            var item = new MediaItem { PlaylistId = pl.Id, FilePath = "test.mp4", Title = "Lesson 1", DurationSeconds = 300 };
            item.Segments = segs.Select(s => s.Clone()).ToList();
            pl.Items.Add(item);
            var state = new AppMemoryState();
            state.Playlists.Add(pl);

            using (var store = new MemoryStore(tempMem))
            {
                store.SaveFullState(state, forceSnapshot: true);
                SegmentTimelineService.RemoveSegment(item.Segments, item.Segments.First().Id);
                store.SaveMediaSegments(state, item, forceSnapshot: true);
                store.CheckpointAndFlush(state);
            }

            AppMemoryState reloadedSql;
            using (var store = new MemoryStore(tempMem))
                reloadedSql = store.LoadState();
            var sqlSegs = reloadedSql.Playlists[0].Items[0].Segments;
            bool sqliteOk = sqlSegs.Count == 2 &&
                            sqlSegs.Count(s => s.Kind == VideoSegmentKind.Highlight) == 1 &&
                            sqlSegs.Count(s => s.Kind == VideoSegmentKind.Skip) == 1;

            string dbPath = Path.Combine(tempMem, "brplayer_memory.db");
            foreach (string ext in new[] { "", "-wal", "-shm" })
            {
                string f = dbPath + ext;
                if (File.Exists(f)) File.Delete(f);
            }

            AppMemoryState recoveredJson;
            using (var store = new MemoryStore(tempMem))
                recoveredJson = store.LoadState();
            var jsonSegs = recoveredJson.Playlists[0].Items[0].Segments;
            bool jsonOk = jsonSegs.Count == 2 &&
                          jsonSegs.Count(s => s.Kind == VideoSegmentKind.Skip) == 1;

            return $"Merge:{mergeOk} | SplitErase:{splitEraseOk} | Mutex:{mutexOk} | Resize:{resizeOk} | Router:{routerOk} | HintBar:{hintBarOk} | SQLite:{sqliteOk} | JsonRecovery:{jsonOk}";
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tempMem)) Directory.Delete(tempMem, recursive: true); } catch { }
        }
    }
}


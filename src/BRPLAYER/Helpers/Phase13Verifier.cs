using System.Globalization;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase13Verifier
{
    public static string RunAllChecks()
    {
        string tempCourse = Path.Combine(Path.GetTempPath(), "BRPLAYER_SyncTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempCourse);
        try
        {
            string f1 = Path.Combine(tempCourse, "Lesson 1.mp4");
            string f2 = Path.Combine(tempCourse, "Lesson 2.mp4");
            string f3 = Path.Combine(tempCourse, "Lesson 10.mp4");
            string f4 = Path.Combine(tempCourse, "Lesson 3.mp4");
            File.WriteAllBytes(f1, new byte[] { 1 });
            File.WriteAllBytes(f2, new byte[] { 2 });
            File.WriteAllBytes(f3, new byte[] { 3 });

            var importer = new PlaylistImportService();
            var playlist = importer.CreatePlaylistFromFolder(tempCourse)
                ?? throw new InvalidOperationException("Failed to create test playlist.");

            // Give Lesson 2 watched progress (123s of 600s) before deleting it
            playlist.Items[1].DurationSeconds = 600;
            playlist.Items[1].PositionSeconds = 123;

            using var syncEvent = new ManualResetEventSlim(false);
            using var sync = new FolderSyncService();
            sync.PlaylistFolderChanged += _ => syncEvent.Set();
            sync.WatchAll(new[] { playlist });

            // 1. Delete Lesson 2 externally -> watcher fires -> reconcile removes it
            syncEvent.Reset();
            File.Delete(f2);
            bool deleteTriggered = syncEvent.Wait(TimeSpan.FromSeconds(4));
            var delRes = sync.ReconcilePlaylist(playlist);
            bool delOk = delRes.Changed && delRes.RemovedCount == 1 && playlist.Items.Count == 2;

            // 2. Restore Lesson 2 (simulating Recycle Bin restore) -> watcher fires -> restored in natural index 1 WITH progress!
            syncEvent.Reset();
            File.WriteAllBytes(f2, new byte[] { 2 });
            bool restoreTriggered = syncEvent.Wait(TimeSpan.FromSeconds(4));
            var restoreRes = sync.ReconcilePlaylist(playlist);
            bool restoreOrderOk = restoreRes.Changed && restoreRes.AddedCount == 1 &&
                                  playlist.Items.Count == 3 &&
                                  playlist.Items[1].Title == "Lesson 2";
            bool restoreProgressOk = Math.Abs(playlist.Items[1].PositionSeconds - 123.0) < 0.1;

            // 3. Add Lesson 3 -> inserted naturally between Lesson 2 and Lesson 10
            syncEvent.Reset();
            File.WriteAllBytes(f4, new byte[] { 4 });
            bool addTriggered = syncEvent.Wait(TimeSpan.FromSeconds(4));
            var addRes = sync.ReconcilePlaylist(playlist);
            string finalOrder = string.Join(" -> ", playlist.Items.Select(i => i.Title));
            bool addOrderOk = addRes.AddedCount == 1 && finalOrder == "Lesson 1 -> Lesson 2 -> Lesson 3 -> Lesson 10";

            // 4. Rename Lesson 1 -> preserves progress
            playlist.Items[0].PositionSeconds = 77;
            string f1Renamed = Path.Combine(tempCourse, "Lesson 1 Intro.mp4");
            File.Move(f1, f1Renamed);
            bool renameApplied = sync.ApplyInPlaceRename(playlist, f1, f1Renamed);
            sync.ReconcilePlaylist(playlist);
            bool renameOk = renameApplied && playlist.Items[0].Title == "Lesson 1 Intro" &&
                            Math.Abs(playlist.Items[0].PositionSeconds - 77.0) < 0.1;

            return string.Format(
                CultureInfo.InvariantCulture,
                "Watcher(Del:{0},Restore:{1},Add:{2}) | Delete:{3} | RestoreNaturalPos:{4} | RestoreProgress:{5} | AddNaturalOrder:{6} | RenameKeepPos:{7}",
                deleteTriggered, restoreTriggered, addTriggered, delOk, restoreOrderOk, restoreProgressOk, addOrderOk, renameOk);
        }
        finally
        {
            try { if (Directory.Exists(tempCourse)) Directory.Delete(tempCourse, recursive: true); } catch { }
        }
    }
}

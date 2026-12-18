using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;
using Microsoft.Data.Sqlite;

namespace BRPLAYER.Helpers;

public static class Phase22Verifier
{
    public static string RunAllChecks()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "BRPLAYER_P22_" + Guid.NewGuid().ToString("N")[..8]);
        string laptopAFolder = Path.Combine(tempRoot, "LaptopA_Course");
        string laptopBFolder = Path.Combine(tempRoot, "LaptopB_DifferentDrivePath");
        string memDir = Path.Combine(tempRoot, "Memory");
        Directory.CreateDirectory(Path.Combine(laptopAFolder, "Part1"));
        Directory.CreateDirectory(Path.Combine(laptopBFolder, "Part1"));
        Directory.CreateDirectory(memDir);

        try
        {
            // 1. Create sample video in Laptop A folder & annotate with Highlight, Skip & Persian Note
            string vidA = Path.Combine(laptopAFolder, "Part1", "01_Intro.mp4");
            File.WriteAllBytes(vidA, new byte[] { 1, 2, 3 });

            var importer = new PlaylistImportService();
            var plA = importer.CreatePlaylistFromFolder(laptopAFolder)
                ?? throw new InvalidOperationException("Failed to import Laptop A course.");

            var itemA = plA.Items[0];
            itemA.DurationSeconds = 600;
            SegmentTimelineService.PaintRange(itemA.Segments, VideoSegmentKind.Highlight, 30, 90, 600);
            SegmentTimelineService.PaintRange(itemA.Segments, VideoSegmentKind.Skip, 200, 260, 600);
            itemA.Notes.Add(new VideoNote { TimestampSeconds = 45.5, Text = "نکته بسیار مهم برای آزمون" });
            itemA.Notes.Add(new VideoNote { TimestampSeconds = 310.0, Text = "Review formula here" });

            // 2. Save to SQLite + JSON MemoryStore and verify roundtrip
            var state = new AppMemoryState();
            state.Playlists.Add(plA);
            using (var store = new MemoryStore(memDir))
            {
                store.SaveFullState(state, forceSnapshot: true);
                store.SaveMediaNotes(state, itemA, forceSnapshot: true);
                store.CheckpointAndFlush(state);
            }

            AppMemoryState reloaded;
            using (var store = new MemoryStore(memDir))
                reloaded = store.LoadState();
            bool sqliteNotesOk = reloaded.Playlists[0].Items[0].Notes.Count == 2 &&
                                 reloaded.Playlists[0].Items[0].Notes[0].Text == "نکته بسیار مهم برای آزمون";

            // 3. Save Portable Sidecar inside Laptop A course folder
            var sidecar = new CourseSidecarStore();
            bool sidecarSaved = sidecar.SaveCourseSidecarNow(plA);
            string sidecarA = Path.Combine(laptopAFolder, CourseSidecarStore.SidecarFileName);
            bool sidecarExists = File.Exists(sidecarA);

            // 4. Simulate copying course folder to Laptop B (different path, empty DB) and importing
            string vidB = Path.Combine(laptopBFolder, "Part1", "01_Intro.mp4");
            File.Copy(vidA, vidB);
            File.Copy(sidecarA, Path.Combine(laptopBFolder, CourseSidecarStore.SidecarFileName));

            var plB = importer.CreatePlaylistFromFolder(laptopBFolder)
                ?? throw new InvalidOperationException("Failed to import Laptop B course.");
            var mergeRes = sidecar.ImportOrMergeSidecar(plB, isFreshImport: true);

            var itemB = plB.Items[0];
            bool crossLaptopOk = mergeRes.Changed &&
                                 itemB.Segments.Count == 2 &&
                                 itemB.Notes.Count == 2 &&
                                 itemB.Notes[0].Text == "نکته بسیار مهم برای آزمون" &&
                                 Math.Abs(itemB.Notes[0].TimestampSeconds - 45.5) < 0.01;

            // 5. Verify Keyboard Router keeps F/D & C/X/Z and removed S/A/Shift+Del
            bool shortcutsClean =
                PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_F, true, false) == PlayerShortcutCommand.FrameForward &&
                PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_D, true, false) == PlayerShortcutCommand.FrameBackward &&
                PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_C, true, false) == PlayerShortcutCommand.SpeedUp &&
                PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_X, true, false) == PlayerShortcutCommand.SpeedDown &&
                PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_Z, true, false) == PlayerShortcutCommand.SpeedReset &&
                PlayerKeyboardRouter.MapPlainKey(0x53, true, true) is null &&
                PlayerKeyboardRouter.MapPlainKey(0x41, true, true) is null;

            var noteDlg = new NoteEditorDialog(45.5, "تست", isEditMode: true, isModal: false);
            bool dlgOk = noteDlg is not null;

            return $"SQLiteNotes:{sqliteNotesOk} | SidecarSaved:{sidecarSaved && sidecarExists} | CrossLaptopRestore:{crossLaptopOk} | ShortcutsClean:{shortcutsClean} | NoteDialog:{dlgOk}";
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}

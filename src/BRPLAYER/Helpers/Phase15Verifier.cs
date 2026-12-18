using System.Windows;
using System.Windows.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;

namespace BRPLAYER.Helpers;

public static class Phase15Verifier
{
    public static string RunAllChecks(ResourceDictionary appResources)
    {
        // 1. Parse embedded chapter-list JSON (English + Persian titles)
        const string sampleJson = """
            [
              {"title": "مقدمه دوره", "time": 0.0},
              {"title": "Pointers & Memory", "time": 900.5},
              {"title": "فصل سوم - درخت‌ها", "time": 2400.0},
              {"title": "", "time": 3600.0}
            ]
            """;
        var parsed = MpvEngine.ParseChapterListJson(sampleJson);
        bool parseOk = parsed.Count == 4 &&
                       parsed[0].DisplayTitle == "مقدمه دوره" &&
                       parsed[2].DisplayTitle == "فصل سوم - درخت‌ها" &&
                       parsed[3].DisplayTitle == "Chapter 4";

        // 2. Verify MainViewModel video chapter markers + prev/next navigation
        var vm = new MainViewModel();
        var pl = new CoursePlaylist { Name = "Test Course" };
        pl.Items.Add(new MediaItem { PlaylistId = pl.Id, FilePath = "1.mp4", Title = "Ep 1", DurationSeconds = 100 });
        pl.Items.Add(new MediaItem { PlaylistId = pl.Id, FilePath = "2.mp4", Title = "Ep 2", DurationSeconds = 200 });
        pl.Items.Add(new MediaItem { PlaylistId = pl.Id, FilePath = "3.mp4", Title = "Ep 3", DurationSeconds = 150 });
        var state = new AppMemoryState();
        state.Playlists.Add(pl);
        vm.LoadFromState(state, "Memory");
        vm.SetVideoChapters(parsed);

        var nextCh = vm.GetNextChapterTarget(905.0);
        var prevWithin = vm.GetPreviousChapterTarget(910.0); // >3s in -> start of ch 2
        var prevEarly = vm.GetPreviousChapterTarget(901.5);  // <=3s in -> ch 1
        bool navOk = nextCh?.Index == 2 && prevWithin?.Index == 1 && prevEarly?.Index == 0;

        // 3. Verify Course boundary markers (Start of each episode + End of final episode => 0, 100, 300, 450)
        var cMarkers = vm.CourseBoundaryMarkers;
        bool courseMarkersOk = cMarkers.Count == 4 &&
                               Math.Abs(cMarkers[0].Position - 0) < 0.01 &&
                               Math.Abs(cMarkers[1].Position - 100) < 0.01 &&
                               Math.Abs(cMarkers[2].Position - 300) < 0.01 &&
                               Math.Abs(cMarkers[3].Position - 450) < 0.01 &&
                               cMarkers[3].IsEndMarker;

        // 4. Verify ContextMenu custom ControlTemplate exists (eliminates white vertical strip)
        var cmStyle = appResources[typeof(ContextMenu)] as Style;
        bool hasCustomCmTemplate = cmStyle?.Setters.OfType<Setter>().Any(s => s.Property == Control.TemplateProperty) == true;

        // 5. Verify libmpv initializes cleanly with chapter-list observation
        bool mpvChapterObsOk;
        try
        {
            using var engine = new MpvEngine();
            engine.Initialize(IntPtr.Zero, headless: true, startEventLoop: false);
            var emptyCh = engine.RefreshChapters();
            mpvChapterObsOk = emptyCh.Count == 0;
        }
        catch
        {
            mpvChapterObsOk = false;
        }

        return $"ChapterParse:{parseOk} (4) | ChapterNav:{navOk} | CourseBoundaryPins:{courseMarkersOk} (0/100/300/450) | DarkContextMenuTemplate:{hasCustomCmTemplate} | MpvChapterObserve:{mpvChapterObsOk}";
    }
}

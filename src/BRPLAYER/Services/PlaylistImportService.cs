using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

/// <summary>
/// Converts dropped folders or media files into naturally sorted CoursePlaylists.
/// </summary>
public sealed class PlaylistImportService
{
    public List<string> CollectMediaFiles(IEnumerable<string> droppedPaths)
    {
        var collected = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawPath in droppedPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;

            if (Directory.Exists(rawPath))
            {
                var files = EnumerateFolderMedia(rawPath);
                foreach (string f in files)
                {
                    if (seen.Add(f)) collected.Add(f);
                }
            }
            else if (File.Exists(rawPath) && MediaFormats.IsSupportedMedia(rawPath))
            {
                string full = Path.GetFullPath(rawPath);
                if (seen.Add(full)) collected.Add(full);
            }
        }

        return collected;
    }

    public CoursePlaylist? CreatePlaylistFromFolder(string folderPath)
    {
        if (!Directory.Exists(folderPath)) return null;
        var files = EnumerateFolderMedia(folderPath);
        if (files.Count == 0) return null;

        string dirName = new DirectoryInfo(folderPath).Name;
        var playlist = new CoursePlaylist
        {
            Name = string.IsNullOrWhiteSpace(dirName) ? "Course Folder" : dirName,
            SourceFolderPath = Path.GetFullPath(folderPath)
        };

        AppendFilesToPlaylist(playlist, files);
        return playlist;
    }

    public CoursePlaylist? CreatePlaylistFromFiles(string playlistName, IEnumerable<string> filePaths)
    {
        var validFiles = CollectMediaFiles(filePaths);
        if (validFiles.Count == 0) return null;

        validFiles.Sort(NaturalSortComparer.Instance);
        string? commonDir = Path.GetDirectoryName(validFiles[0]);

        var playlist = new CoursePlaylist
        {
            Name = string.IsNullOrWhiteSpace(playlistName) ? "New Playlist" : playlistName.Trim(),
            SourceFolderPath = commonDir
        };

        AppendFilesToPlaylist(playlist, validFiles);
        return playlist;
    }

    public int AppendFilesToPlaylist(CoursePlaylist playlist, IEnumerable<string> mediaFiles)
    {
        var existing = new HashSet<string>(
            playlist.Items.Select(i => i.FilePath),
            StringComparer.OrdinalIgnoreCase);

        int added = 0;
        foreach (string file in mediaFiles)
        {
            string full = Path.GetFullPath(file);
            if (!MediaFormats.IsSupportedMedia(full) || !existing.Add(full))
                continue;

            playlist.Items.Add(new MediaItem
            {
                PlaylistId = playlist.Id,
                FilePath = full,
                Title = Path.GetFileNameWithoutExtension(full),
                OrderIndex = playlist.Items.Count
            });
            added++;
        }

        if (added > 0)
        {
            playlist.ReindexItems();
            playlist.UpdatedUtc = DateTime.UtcNow;
        }
        return added;
    }

    private static List<string> EnumerateFolderMedia(string rootFolder)
    {
        var files = new List<string>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(rootFolder, "*.*", SearchOption.AllDirectories))
            {
                if (MediaFormats.IsSupportedMedia(file))
                    files.Add(Path.GetFullPath(file));
            }
        }
        catch
        {
            // Skip inaccessible subfolders gracefully
        }

        files.Sort((a, b) =>
        {
            string relA = Path.GetRelativePath(rootFolder, a);
            string relB = Path.GetRelativePath(rootFolder, b);
            return NaturalSortComparer.Instance.Compare(relA, relB);
        });
        return files;
    }
}

namespace BRPLAYER.Models;

public sealed class AppMemoryState
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime LastSavedUtc { get; set; } = DateTime.UtcNow;
    public string? LastActivePlaylistId { get; set; }
    public double Volume { get; set; } = 100.0;
    public bool AutoVolumeBoostEnabled { get; set; } = true;
    public double AutoVolumeMaxGainPercent { get; set; } = 220.0;
    public double PlaybackSpeed { get; set; } = 1.0;
    public bool SubtitlesEnabled { get; set; } = true;
    public double SubtitleScale { get; set; } = 1.0;
    public List<CoursePlaylist> Playlists { get; set; } = new();

    public CoursePlaylist? GetLastActivePlaylist()
    {
        if (Playlists.Count == 0) return null;
        if (!string.IsNullOrEmpty(LastActivePlaylistId))
        {
            var found = Playlists.FirstOrDefault(p => p.Id == LastActivePlaylistId);
            if (found is not null) return found;
        }
        return Playlists[0];
    }
}


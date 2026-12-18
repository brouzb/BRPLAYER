using BRPLAYER.Helpers;

namespace BRPLAYER.Models;

public sealed record ChapterInfo(int Index, string Title, double StartSeconds)
{
    public string DisplayTitle =>
        string.IsNullOrWhiteSpace(Title) ? $"Chapter {Index + 1}" : Title.Trim();

    public string TimeText => TimeFormatter.FormatDuration(StartSeconds);

    public string MenuLabel => $"{TimeText}  ·  {DisplayTitle}";
}

public sealed record SeekMarkerItem(
    double Position,
    string Title,
    string TimeText,
    bool IsEndMarker = false)
{
    public string TooltipText =>
        string.IsNullOrWhiteSpace(Title) ? TimeText : $"{Title}  ({TimeText})";
}

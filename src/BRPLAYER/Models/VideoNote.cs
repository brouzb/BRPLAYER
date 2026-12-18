using BRPLAYER.Helpers;

namespace BRPLAYER.Models;

public sealed class VideoNote
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double TimestampSeconds { get; set; }
    public string Text { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public string TimeText => TimeFormatter.FormatDuration(TimestampSeconds);

    public string FirstLine
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Text)) return string.Empty;
            var lines = Text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            string first = lines.Length > 0 ? lines[0].Trim() : Text.Trim();
            if (first.Length > 90) first = first[..87] + "...";
            return lines.Length > 1 ? first + " ..." : first;
        }
    }

    public string ShortPreview
    {
        get
        {
            string singleLine = (Text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            return singleLine.Length > 70 ? singleLine[..67] + "..." : singleLine;
        }
    }

    public VideoNote Clone() => new()
    {
        Id = Id,
        TimestampSeconds = TimestampSeconds,
        Text = Text,
        CreatedUtc = CreatedUtc,
        UpdatedUtc = UpdatedUtc
    };
}

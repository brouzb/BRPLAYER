namespace BRPLAYER.Models;

public sealed record MediaTrackInfo(
    long Id,
    string Type,
    string Title,
    string Language,
    bool IsSelected,
    bool IsExternal)
{
    public string DisplayLabel
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Title)) parts.Add(Title.Trim());
            if (!string.IsNullOrWhiteSpace(Language)) parts.Add(Language.ToUpperInvariant());
            if (IsExternal) parts.Add("External");
            return parts.Count > 0 ? $"#{Id} {string.Join(" · ", parts)}" : $"Track #{Id}";
        }
    }
}

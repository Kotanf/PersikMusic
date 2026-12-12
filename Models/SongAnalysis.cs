namespace PersikMusic.Models;

public sealed class SongAnalysis
{
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public string Source { get; init; } = "local";
}

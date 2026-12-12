using PersikMusic.Core;

namespace PersikMusic.Core;

public class Track
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string CloudPath { get; set; } = string.Empty;
    public bool IsHiRes { get; set; }
    public bool IsExplicit { get; set; }
}

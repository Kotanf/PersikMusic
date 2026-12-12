using System.Collections.Generic;

namespace PersikMusic.Models
{
    public sealed class AiPlaylist
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string GradientStart { get; set; } = "#1E3264";
        public string GradientEnd { get; set; } = "#121212";
        public string AccentColor { get; set; } = "#1ED760";
        public string IconSymbol { get; set; } = "Sparkle24";
        public string? CoverUrl { get; set; }
        public List<SongItem> Songs { get; set; } = new();
        public int TrackCount => Songs.Count;
        public string DurationText => $"{Songs.Count} треков";
    }
}

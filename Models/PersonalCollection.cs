using System.Collections.Generic;

namespace PersikMusic.Models
{
    public sealed class PersonalCollection
    {
        public string Title { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public string Accent { get; init; } = "#3A2A55";
        public List<SongItem> Songs { get; init; } = new();
    }
}

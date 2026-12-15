using PersikMusic.Models;

namespace PersikMusic.Core;

internal static class LibraryView
{
    internal static string Album(SongItem song) =>
        string.IsNullOrWhiteSpace(song.FolderName) || song.FolderName == "ALL"
            ? string.IsNullOrWhiteSpace(song.Artist) ? "Без альбома" : song.Artist
            : song.FolderName;

    private static long Duration(string value)
    {
        long seconds = 0;
        foreach (var part in value.AsSpan().Split(':'))
        {
            if (!int.TryParse(value.AsSpan()[part], out var n) || n < 0 || seconds > int.MaxValue) return long.MaxValue;
            seconds = seconds * 60 + n;
        }
        return seconds;
    }

    internal static void Sort(List<SongItem> songs, string mode)
    {
        if (mode is not ("artist" or "title" or "duration")) return;
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        songs.Sort((a, b) =>
        {
            int order = mode switch
            {
                "artist" => comparer.Compare(a.Artist, b.Artist),
                "duration" => Duration(a.DurationFormatted).CompareTo(Duration(b.DurationFormatted)),
                _ => 0
            };
            return order != 0 ? order : comparer.Compare(a.Title, b.Title);
        });
    }
}

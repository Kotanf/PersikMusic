using PersikMusic.Models;

namespace PersikMusic.WinUI3;

internal sealed record YearRecap(DateOnly PeakDay, double PeakSeconds, int LongestStreak,
    int ArtistCount, IReadOnlyList<string> Ranking)
{
    internal static YearRecap Create(IReadOnlyList<ListeningEntry> entries)
    {
        var days = entries.GroupBy(e => e.Day).OrderBy(g => g.Key);
        DateOnly peak = default;
        double max = 0;
        int previous = -2, current = 0, longest = 0;
        foreach (var day in days)
        {
            current = day.Key.DayNumber == previous + 1 ? current + 1 : 1;
            previous = day.Key.DayNumber;
            longest = Math.Max(longest, current);
            double time = day.Sum(e => e.Seconds);
            if (time > max) (peak, max) = (day.Key, time);
        }

        var ranking = entries.GroupBy(e => e.TrackId, StringComparer.Ordinal)
            .Select(g => (Id: g.Key, Time: g.Sum(e => e.Seconds), Plays: g.Sum(e => (long)e.Plays)))
            .OrderByDescending(t => t.Time).ThenByDescending(t => t.Plays)
            .ThenBy(t => t.Id, StringComparer.Ordinal).Select(t => t.Id).ToArray();
        int artists = entries.Select(e => e.Artist.Trim()).Where(a => a.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return new(peak, max, longest, artists, ranking);
    }

    internal List<SongItem> Available(IEnumerable<SongItem> catalog)
    {
        var byId = catalog.ToLookup(t => t.Id, StringComparer.Ordinal);
        return Ranking.Select(id => byId[id].FirstOrDefault()).OfType<SongItem>().Take(50).ToList();
    }

    internal static string Csv(string value)
    {
        string clean = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Replace("\0", "");
        int i = 0;
        while (i < clean.Length && (char.IsWhiteSpace(clean[i]) || char.IsControl(clean[i]) ||
            char.GetUnicodeCategory(clean[i]) == System.Globalization.UnicodeCategory.Format)) i++;
        if (i < clean.Length && "=+-@＝＋－＠".Contains(clean[i])) clean = "'" + clean;
        return "\"" + clean.Replace("\"", "\"\"") + "\"";
    }
}

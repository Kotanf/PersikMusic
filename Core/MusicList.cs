using System.IO;
using System.Security.Cryptography;
using System.Text;
using PersikMusic.Models;

namespace PersikMusic.Core;

internal static class MusicList
{
    internal const int MaxBytes = 4 * 1024 * 1024;

    internal static IEnumerable<SongItem> SelectSongs(IEnumerable<SongItem> songs, string mode,
        IEnumerable<(string Id, DateOnly Day, int Plays)> history, DateOnly today)
    {
        var ordered = songs.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase);
        if (mode == "all") return ordered;
        var cutoff = today.AddDays(-29);
        var stats = history.Where(h => h.Plays > 0 && h.Day <= today).GroupBy(h => h.Id)
            .ToDictionary(g => g.Key, g => (Last: g.Max(h => h.Day),
                Count: g.Where(h => h.Day >= cutoff).Sum(h => (long)h.Plays)));
        return mode switch
        {
            "top" => ordered.Where(t => stats.GetValueOrDefault(t.Id).Count > 0)
                .OrderByDescending(t => stats[t.Id].Count).Take(50),
            "forgotten" => ordered.Where(t => stats.TryGetValue(t.Id, out var s) && s.Last < cutoff)
                .OrderBy(t => stats[t.Id].Last),
            "fresh" => ordered.Where(t => !stats.ContainsKey(t.Id)),
            _ => ordered
        };
    }

    // Only a library reference crosses the file boundary, never a signed streaming URL.
    private static string CloudKey(SongItem song) =>
        "persik://cloud/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(song.CloudPath)));

    internal static string Export(IEnumerable<SongItem> songs, IReadOnlyDictionary<string,string> paths)
    {
        var text = new StringBuilder("#EXTM3U\r\n");
        foreach (var song in songs)
        {
            string label = $"{song.Artist} - {song.Title}".Replace('\r', ' ').Replace('\n', ' ');
            text.AppendLine($"#EXTINF:-1,{label}");
            text.AppendLine(paths.TryGetValue(song.Id, out var path) ? path : CloudKey(song));
        }
        if (Encoding.UTF8.GetByteCount(text.ToString()) > MaxBytes)
            throw new InvalidDataException("Список превышает 4 МБ.");
        return text.ToString();
    }

    internal static (List<SongItem> Songs, int Missing) Import(IEnumerable<string> lines, string directory,
        IEnumerable<SongItem> catalog, IReadOnlyDictionary<string,string> paths)
    {
        var local = new Dictionary<string,SongItem>(StringComparer.OrdinalIgnoreCase);
        var cloud = new Dictionary<string,SongItem>(StringComparer.Ordinal);
        foreach (var song in catalog)
        {
            if (paths.TryGetValue(song.Id, out var path)) local[path] = song;
            else if (song.CloudPath.Length > 0) cloud[CloudKey(song)] = song;
        }
        List<SongItem> result = [];
        HashSet<string> seen = [];
        int missing = 0;
        foreach (string raw in lines)
        {
            string line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (!cloud.TryGetValue(line, out var track) && !line.Contains("://", StringComparison.Ordinal))
            {
                try { local.TryGetValue(Path.GetFullPath(line, directory), out track); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
            }
            if (track == null) missing++;
            else if (seen.Add(track.Id)) result.Add(track);
        }
        return (result, missing);
    }
}

using System.Text.Json;

namespace PersikMusic.WinUI3;

internal sealed class ListeningHistory
{
    private readonly string _path;
    private static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PersikMusic", "listening-history.json");
    private readonly Dictionary<(string Profile, DateOnly Day, string TrackId), ListeningEntry> _entries = [];
    private bool _dirty;
    private bool _readError;
    public bool ReadError => _readError;

    public ListeningHistory(string? path = null)
    {
        _path = path ?? DefaultPath;
        try
        {
            if (!File.Exists(_path))
                return;

            using var stream = File.OpenRead(_path);
            foreach (var entry in JsonSerializer.Deserialize<List<ListeningEntry>>(stream) ?? [])
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Profile) ||
                    string.IsNullOrWhiteSpace(entry.TrackId) || entry.Title == null || entry.Artist == null ||
                    entry.Day == default || !double.IsFinite(entry.Seconds) || entry.Seconds is <= 0 or > 90000 ||
                    entry.Plays is < 0 or > 90000) continue;
                _entries[(entry.Profile, entry.Day, entry.TrackId)] = entry;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Keep the original file if decoding failed. Never replace unreadable history.
            _readError = true;
            System.Diagnostics.Trace.TraceError(ex.Message);
        }
    }

    public void Record(string profile, DateOnly day, string trackId, string title, string artist, double seconds, bool qualifiedPlay)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return;
        var key = (profile, day, trackId);
        if (!_entries.TryGetValue(key, out var entry))
        {
            entry = new ListeningEntry(profile, day, trackId, title, artist);
            _entries.Add(key, entry);
        }
        entry.Seconds += seconds;
        if (qualifiedPlay)
            entry.Plays++;
        _dirty = true;
    }

    public IReadOnlyList<ListeningEntry> GetYear(string profile, int year) => _entries.Values
        .Where(item => item.Profile == profile && item.Day.Year == year)
        .OrderBy(item => item.Day).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    public IEnumerable<ListeningEntry> ForProfile(string profile) =>
        _entries.Values.Where(item => item.Profile == profile && item.Plays > 0);

    public IEnumerable<int> GetYears(string profile) =>
        _entries.Values.Where(item => item.Profile == profile).Select(item => item.Day.Year).Distinct();

    public void Save()
    {
        if (!_dirty || _readError)
            return;

        string pending = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (var stream = File.Create(pending))
                JsonSerializer.Serialize(stream, _entries.Values);
            File.Move(pending, _path, overwrite: true);
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceError(ex.Message);
        }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceError(ex.Message);
            }
        }
    }
}

internal sealed record ListeningEntry(string Profile, DateOnly Day, string TrackId, string Title, string Artist)
{
    public double Seconds { get; set; }
    public int Plays { get; set; }
}

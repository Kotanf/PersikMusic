using System.Text.Json;

namespace PersikMusic.WinUI3;

internal sealed class ListeningHistory
{
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PersikMusic", "listening-history.json");
    private readonly Dictionary<(string Profile, DateOnly Day, string TrackId), ListeningEntry> _entries = [];
    private bool _dirty;

    public ListeningHistory()
    {
        try
        {
            if (!File.Exists(_path))
                return;

            using var stream = File.OpenRead(_path);
            foreach (var entry in JsonSerializer.Deserialize<List<ListeningEntry>>(stream) ?? [])
                _entries[(entry.Profile, entry.Day, entry.TrackId)] = entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.TraceError(ex.Message);
        }
    }

    public void Record(string profile, DateOnly day, string trackId, string title, string artist, double seconds, bool qualifiedPlay)
    {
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
        if (!_dirty)
            return;

        string pending = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (var stream = File.Create(pending))
                JsonSerializer.Serialize(stream, _entries.Values.ToList());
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

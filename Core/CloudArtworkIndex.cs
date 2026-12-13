using System.IO;

namespace PersikMusic.Core;

public sealed class CloudArtworkIndex
{
    private readonly Dictionary<string, string> _paths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _normalizedPaths = new(StringComparer.OrdinalIgnoreCase);

    public CloudArtworkIndex(IEnumerable<string> keys)
    {
        foreach (string key in keys.Order(StringComparer.Ordinal))
        {
            if (!IsImageKey(key))
                continue;

            var path = key[..key.LastIndexOf('.')];
            _paths.TryAdd(path, key);
        }

        foreach (var (path, key) in _paths)
        {
            string normalized = path.Normalize();
            if (!_normalizedPaths.TryAdd(normalized, key))
                _normalizedPaths[normalized] = null;
        }
    }

    public static bool IsImageKey(string key) =>
        Path.GetExtension(key).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp";

    public string? Find(string trackKey, string? title = null)
    {
        int separator = trackKey.LastIndexOf('/');
        string folder = trackKey[..(separator + 1)];
        string stem = Path.GetFileNameWithoutExtension(trackKey);

        return FindPath(folder + stem)
            ?? FindPath("Pictures/" + folder + stem)
            ?? FindPath("Pictures/" + stem)
            ?? (!string.IsNullOrWhiteSpace(title) ? FindPath("Pictures/" + title) : null)
            ?? FindPath(folder + "cover")
            ?? FindPath(folder + "folder")
            ?? FindPath("Pictures/" + folder + "cover")
            ?? FindPath("Pictures/" + folder + "folder");
    }

    private string? FindPath(string path) => _paths.TryGetValue(path, out var exact)
        ? exact
        : _normalizedPaths.GetValueOrDefault(path.Normalize());
}

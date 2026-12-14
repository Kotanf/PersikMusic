using System.IO;

namespace PersikMusic.Core;

public static class CloudFolders
{
    public static IReadOnlyList<string> Listed { get; } =
        Array.AsReadOnly(new[] { "9may", "ALL", "Original", "Pictures", "Tekts", "new" });

    public static IReadOnlyList<string> Music { get; } =
        Array.AsReadOnly(new[] { "9may", "ALL", "Original", "new" });

    public static bool IsInMusicFolders(string key)
    {
        int separator = key.IndexOf('/');
        if (separator <= 0 || separator == key.Length - 1) return false;
        var folder = key.AsSpan(0, separator);
        for (int i = 0; i < Music.Count; i++)
            if (folder.SequenceEqual(Music[i])) return true;
        return false;
    }

    public static bool IsResourceFolder(string? folder) => folder is "Pictures" or "Tekts";

    public static bool IsResource(string? folder, string key) =>
        IsResourceFolder(folder) &&
        key.StartsWith(folder + "/", StringComparison.Ordinal) &&
        !key.Contains('\\') && key.Split('/').All(segment => segment is not ("" or "." or "..")) &&
        (folder == "Pictures" ? CloudArtworkIndex.IsImageKey(key)
            : Path.GetExtension(key).ToLowerInvariant() is ".txt" or ".lrc" or ".json");

    public static async Task<string?> ReadTextAsync(Stream stream, CancellationToken token)
    {
        const int maxCharacters = 512 * 1024;
        using var reader = new StreamReader(stream);
        var buffer = new char[8192];
        var text = new System.Text.StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            if (text.Length + count > maxCharacters)
                return null;
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }
}

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PersikMusic.Core.Audio;

namespace PersikMusic.Core;

public sealed class AudioCache
{
    private const long MaxCacheBytes = 1024L * 1024 * 1024; // 1 GB Hi-Fi cache
    private readonly string _folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PersikMusic", "audio-cache");
    private readonly object _sync = new();

    public AudioCache()
    {
        try { Directory.CreateDirectory(_folder); } catch { }
    }

    public string? TryGet(string key)
    {
        string hashPrefix = GetHashPrefix(key);
        lock (_sync)
        {
            if (!Directory.Exists(_folder))
                return null;

            // Search for any file with this hash name (e.g. {hash}.flac, {hash}.wav, {hash}.psc)
            var match = Directory.EnumerateFiles(_folder, hashPrefix + ".*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(f => !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

            if (match != null && File.Exists(match))
            {
                try { File.SetLastAccessTimeUtc(match, DateTime.UtcNow); } catch { }
                return match;
            }
        }
        return null;
    }

    public string GetHashPrefix(string key)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task<string> StoreAsync(string sourcePath, string key, CancellationToken cancellationToken)
    {
        string hashPrefix = GetHashPrefix(key);

        // Detect real container format from source bytes (.psc -> .flac / .wav / etc.)
        var detectedFormat = AudioFormatDetector.DetectFromFile(sourcePath);
        string extension = detectedFormat.ContainerType != AudioContainerType.Unknown
            ? detectedFormat.PreferredExtension
            : (Path.GetExtension(key) is { Length: > 0 } origExt ? origExt : ".flac");

        string target = Path.Combine(_folder, hashPrefix + extension);
        string temporary = target + $".{Guid.NewGuid():N}.tmp";

        Directory.CreateDirectory(_folder);

        await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read,
            FileShare.Read, 81920, useAsync: true))
        await using (var destination = new FileStream(temporary, FileMode.Create, FileAccess.Write,
            FileShare.None, 81920, useAsync: true))
        {
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }

        lock (_sync)
        {
            // Remove any old cached version for this key if extension differed
            foreach (var old in Directory.EnumerateFiles(_folder, hashPrefix + ".*"))
            {
                if (!old.Equals(temporary, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(old); } catch { }
                }
            }

            File.Move(temporary, target, true);
            try { File.SetLastAccessTimeUtc(target, DateTime.UtcNow); } catch { }
            Trim();
        }

        return target;
    }

    public void ClearAll()
    {
        lock (_sync)
        {
            try
            {
                if (Directory.Exists(_folder))
                {
                    foreach (var file in Directory.EnumerateFiles(_folder))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch { }
        }
    }

    public long GetCurrentCacheSizeBytes()
    {
        lock (_sync)
        {
            try
            {
                if (!Directory.Exists(_folder)) return 0;
                return new DirectoryInfo(_folder)
                    .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                    .Sum(f => f.Length);
            }
            catch { return 0; }
        }
    }

    private void Trim()
    {
        try
        {
            var files = new DirectoryInfo(_folder).EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                .Where(file => !file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(file => file.LastAccessTimeUtc)
                .ToList();
            long total = 0;

            foreach (FileInfo file in files)
            {
                total += file.Length;
                if (total <= MaxCacheBytes)
                    continue;

                try { file.Delete(); } catch { }
            }
        }
        catch { }
    }
}

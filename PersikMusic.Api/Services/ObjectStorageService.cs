using Amazon.S3;
using Amazon.S3.Model;
using PersikMusic.Api.Contracts;
using PersikMusic.Core;
using PersikMusic.Models;

namespace PersikMusic.Api.Services;

public sealed class ObjectStorageService : IDisposable
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".psc"
    };

    private readonly IAmazonS3 _s3;
    private readonly string _bucket;
    private readonly string _publicBaseUrl;
    private readonly bool _anonymousAccess;

    public ObjectStorageService(IConfiguration configuration)
    {
        string endpoint = configuration["Storage:Endpoint"]
            ?? throw new InvalidOperationException("Storage:Endpoint is not configured.");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var storageUri) || storageUri.Scheme != Uri.UriSchemeHttps ||
            storageUri.UserInfo.Length != 0 || storageUri.Query.Length != 0 || storageUri.Fragment.Length != 0)
            throw new InvalidOperationException("Storage:Endpoint must be an HTTPS address.");
        string region = configuration["Storage:Region"] ?? "ru-central1";
        _bucket = configuration["Storage:Bucket"]
            ?? throw new InvalidOperationException("Storage:Bucket is not configured.");
        string accessKey = configuration["Storage:AccessKey"] ?? string.Empty;
        string secretKey = configuration["Storage:SecretKey"] ?? string.Empty;
        if (string.IsNullOrWhiteSpace(accessKey) != string.IsNullOrWhiteSpace(secretKey))
            throw new InvalidOperationException("Both S3 credentials must be configured together.");

        _publicBaseUrl = $"{endpoint.TrimEnd('/')}/{Uri.EscapeDataString(_bucket)}";
        _anonymousAccess = accessKey.Length == 0 || secretKey.Length == 0;

        _s3 = new AmazonS3Client(
            _anonymousAccess
                ? new Amazon.Runtime.AnonymousAWSCredentials()
                : new Amazon.Runtime.BasicAWSCredentials(accessKey, secretKey),
            new AmazonS3Config
            {
                ServiceURL = endpoint,
                AuthenticationRegion = region,
                ForcePathStyle = true,
                Timeout = TimeSpan.FromSeconds(60)
            });
    }

    public async Task<IReadOnlyList<TrackResponse>> ListTracksAsync(string folder, CancellationToken cancellationToken)
    {
        string prefix = folder.Length == 0 ? string.Empty : folder + "/";

        var tracks = new List<TrackResponse>();
        var artworkKeys = new List<string>();
        await foreach (string key in ListObjectKeysAsync(prefix, cancellationToken))
        {
            if (CloudArtworkIndex.IsImageKey(key))
                artworkKeys.Add(key);
            if (!AudioExtensions.Contains(Path.GetExtension(key)))
                continue;

            string[] parts = key.Split('/');
            string title = Path.GetFileNameWithoutExtension(key);
            string artist = parts.Length >= 3 ? parts[^2] : "Persik Cloud";
            string[] label = title.Split(" - ", 2, StringSplitOptions.TrimEntries);
            if (label.Length == 2 && label[0].Length > 0 && label[1].Length > 0)
                (artist, title) = (label[0], label[1]);
            tracks.Add(new TrackResponse(key, title, artist, key));
        }

        var artwork = new CloudArtworkIndex(artworkKeys);
        return tracks
            .DistinctBy(track => track.Id, StringComparer.Ordinal)
            .Select(track => track with { CoverKey = artwork.Find(track.CloudPath, track.Title) })
            .OrderBy(track => track.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(track => track.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<List<string>> ListResourcesAsync(string folder, CancellationToken token)
    {
        if (!CloudFolders.IsResourceFolder(folder))
            return [];
        var keys = new List<string>();
        await foreach (string key in ListObjectKeysAsync(folder + "/", token))
        {
            if (CloudFolders.IsResource(folder, key))
                keys.Add(key);
        }
        return keys.Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async IAsyncEnumerable<string> ListObjectKeysAsync(string prefix,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);
        string? continuationToken = null;
        do
        {
            var response = await _s3.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = _bucket,
                Prefix = prefix,
                ContinuationToken = continuationToken
            }, cancellationToken);

            foreach (var item in response.S3Objects ?? [])
            {
                if (item.Size > 0 && IsSafeObjectKey(item.Key))
                    yield return item.Key;
            }

            continuationToken = response.IsTruncated == true ? response.NextContinuationToken : null;
            if (response.IsTruncated == true && (string.IsNullOrEmpty(continuationToken) || !seenTokens.Add(continuationToken)))
                throw new IOException("S3 returned an invalid catalog continuation token.");
        }
        while (!string.IsNullOrEmpty(continuationToken));

    }

    public Task<StreamUrlResponse?> CreateStreamUrlAsync(string objectKey, CancellationToken cancellationToken)
    {
        if (!IsSafeObjectKey(objectKey) || !AudioExtensions.Contains(Path.GetExtension(objectKey)))
            return Task.FromResult<StreamUrlResponse?>(null);

        return CreateMediaUrlAsync(objectKey, cancellationToken);
    }

    public Task<StreamUrlResponse?> CreateArtworkUrlAsync(string objectKey, CancellationToken cancellationToken)
    {
        if (!IsSafeObjectKey(objectKey) || !CloudArtworkIndex.IsImageKey(objectKey))
            return Task.FromResult<StreamUrlResponse?>(null);

        return CreateMediaUrlAsync(objectKey, cancellationToken);
    }

    private async Task<StreamUrlResponse?> CreateMediaUrlAsync(string objectKey, CancellationToken cancellationToken)
    {
        try
        {
            await _s3.GetObjectMetadataAsync(new GetObjectMetadataRequest
            {
                BucketName = _bucket,
                Key = objectKey
            }, cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        DateTime expiresAt = DateTime.UtcNow.AddMinutes(10);
        if (_anonymousAccess)
            return new StreamUrlResponse(BuildPublicUrl(objectKey), new DateTimeOffset(expiresAt));

        string url = _s3.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _bucket,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Expires = expiresAt
        });

        return new StreamUrlResponse(url, new DateTimeOffset(expiresAt));
    }

    private string BuildPublicUrl(string objectKey)
    {
        string[] segments = objectKey.Split('/');
        for (int i = 0; i < segments.Length; i++)
            segments[i] = Uri.EscapeDataString(segments[i]);

        return $"{_publicBaseUrl}/{string.Join('/', segments)}";
    }

    public async Task<string?> GetLyricsAsync(string objectKey, CancellationToken cancellationToken)
    {
        if (!IsSafeObjectKey(objectKey) ||
            !(Path.GetExtension(objectKey).Equals(".lrc", StringComparison.OrdinalIgnoreCase) ||
              Path.GetExtension(objectKey).Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
              CloudFolders.IsResource("Tekts", objectKey)))
            return null;

        try
        {
            using var response = await _s3.GetObjectAsync(new GetObjectRequest
            {
                BucketName = _bucket,
                Key = objectKey
            }, cancellationToken);

            if (response.ContentLength > 1_048_576)
                return null;

            return await CloudFolders.ReadTextAsync(response.ResponseStream, cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    internal static bool IsSafeObjectKey(string? objectKey)
        => !string.IsNullOrWhiteSpace(objectKey) &&
           objectKey.Length <= 1024 &&
           !objectKey.StartsWith('/') &&
           objectKey.Split('/').All(segment => segment is not ("" or "." or "..")) &&
           !objectKey.Contains('\\');

    public void Dispose() => _s3.Dispose();
}

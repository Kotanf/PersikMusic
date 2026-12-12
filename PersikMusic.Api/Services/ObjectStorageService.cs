using Amazon.S3;
using Amazon.S3.Model;
using PersikMusic.Api.Contracts;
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
        string region = configuration["Storage:Region"] ?? "ru-central1";
        _bucket = configuration["Storage:Bucket"]
            ?? throw new InvalidOperationException("Storage:Bucket is not configured.");
        string accessKey = configuration["Storage:AccessKey"] ?? string.Empty;
        string secretKey = configuration["Storage:SecretKey"] ?? string.Empty;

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
                if (string.IsNullOrWhiteSpace(item.Key) || item.Key.EndsWith('/') ||
                    !AudioExtensions.Contains(Path.GetExtension(item.Key)))
                    continue;

                string[] parts = item.Key.Split('/');
                tracks.Add(new TrackResponse(
                    item.Key,
                    Path.GetFileNameWithoutExtension(item.Key),
                    parts.Length >= 3 ? parts[^2] : "Persik Cloud",
                    item.Key));
            }

            continuationToken = response.IsTruncated == true ? response.NextContinuationToken : null;
        }
        while (!string.IsNullOrEmpty(continuationToken));

        return tracks
            .DistinctBy(track => track.Id, StringComparer.Ordinal)
            .OrderBy(track => track.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(track => track.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<StreamUrlResponse?> CreateStreamUrlAsync(string objectKey, CancellationToken cancellationToken)
    {
        if (!IsSafeObjectKey(objectKey) || !AudioExtensions.Contains(Path.GetExtension(objectKey)))
            return null;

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
              Path.GetExtension(objectKey).Equals(".txt", StringComparison.OrdinalIgnoreCase)))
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

            using var reader = new StreamReader(response.ResponseStream);
            return await reader.ReadToEndAsync(cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    internal static bool IsSafeObjectKey(string objectKey)
        => !string.IsNullOrWhiteSpace(objectKey) &&
           objectKey.Length <= 1024 &&
           !objectKey.StartsWith('/') &&
           objectKey.Split('/').All(segment => segment is not ("" or "." or "..")) &&
           !objectKey.Contains('\\');

    public void Dispose() => _s3.Dispose();
}

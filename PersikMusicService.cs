#pragma warning disable CA1416

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PersikMusic.Core;
using PersikMusic.Core.Audio;
using PersikMusic.Core.Networking;
using PersikMusic.Models;

namespace PersikMusic.Services
{

    public sealed class S3Config
    {
        public string Bucket { get; set; } = string.Empty;

        public string Endpoint { get; set; } = string.Empty;

        public string Region { get; set; } = string.Empty;
    }

    [SupportedOSPlatform("windows")]
    public sealed class PersikMusicService : IDisposable
    {
        private const string S3_BUCKET = "persikmusic";

        private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".psc"
        };

        private static readonly HttpClient MediaHttp = SecureHttpClientFactory.CreateForStreaming();
        private readonly AmazonS3Client? _s3Client;

        private readonly SemaphoreSlim _playLock = new(1, 1);

        private readonly object _stateLock = new();


        private readonly ConcurrentDictionary<string, string> _lyricsCache = new(StringComparer.OrdinalIgnoreCase);

        private readonly SemaphoreSlim _metadataLock = new(1, 1);

        private volatile bool _lyricsLoaded;

        private CancellationTokenSource? _playCts;

        private TaskCompletionSource<bool>? _playbackStoppedTcs;

        private WasapiPlayer? _output;

        private MediaFoundationReader? _reader;

        private SmoothVolumeProvider? _volumeProvider;
        private TransitionProvider? _transition;
        private SmoothVolumeProvider? _outgoingVolume;
        private Task _retirement = Task.CompletedTask;
        private CancellationTokenSource? _retirementStop;
        private bool _activeExclusive;
        private double _fadeSeconds = 1.5;
        public double FadeSeconds
        {
            get => Volatile.Read(ref _fadeSeconds);
            set => Volatile.Write(ref _fadeSeconds, TransitionProvider.ClampDuration(value));
        }
        public bool SmoothTransitions { get; set; }
        public bool ActiveExclusive => _activeExclusive;
        public long BufferedBytes => _activeMediaStream?.BufferedBytes ?? 0;
        public bool CanOverlap => SmoothTransitions && !_activeExclusive && !ExclusiveMode;
        public bool IsPaused => _output?.PlaybackState == PlaybackState.Paused;
        public bool IsTransitioning => !_retirement.IsCompleted;

        private PersikHiFiEngine? _hifiEngine;

        private HttpStreamingMediaStream? _activeMediaStream;

        private string _bucket = S3_BUCKET;

        private readonly string _publicBaseUrl = string.Empty;

        private readonly bool _anonymousAccess;
        private readonly string? _publicEndpoint;
        private readonly string? _publicRegion;
        public void RememberPublicCatalog()
        {
            if (_publicEndpoint == null || _publicRegion == null) return;
            try { AppSecrets.RememberPublicStorage(AppSecrets.StorageProfilePath, _publicEndpoint, _bucket, _publicRegion); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Could not save public storage profile ({0})", ex.GetType().Name);
            }
        }

        private float _currentVolume = 0.7f;

        private long _generation;

        private bool _disposed;

        private bool _stopping;

        private bool _suppressTrackEnded;

        private bool _trackEndedRaised;



        public event EventHandler? TrackEnded;

        public event EventHandler? TrackStarted;

        public event EventHandler<Exception>? PlaybackError;

        public event EventHandler? AudioFormatChanged;

        public AudioFormatInfo CurrentFormat { get; private set; } = AudioFormatInfo.Unknown;

        private string _streamFormat = string.Empty;
        public string StreamQualityBadge => ActiveDspPreset switch
        {
            _ when ActiveHeadphones is { } headphones => $"🎧 {headphones.Name} • {_streamFormat}",
            "edifier" => $"🔊 EDIFIER 2.1 • {_streamFormat}",
            "atmos" => $"🌌 DOLBY ATMOS • {_streamFormat}",
            _ => _streamFormat
        };

        public HeadphoneProfile? ActiveHeadphones { get; private set; }
        private MMDevice? _playingEndpoint;
        public string? PlayingDeviceName { get; private set; }
        public string? SelectedDeviceId { get; private set; }
        public string? SelectedDeviceName { get; private set; }

        public bool IsBitPerfect => _hifiEngine != null && !_hifiEngine.EnableLeveller && _hifiEngine.BassShelfDb == 0 && _hifiEngine.StereoWidth == 1f;


        public bool ExclusiveMode { get; set; }

        public PersikHiFiEngine? HiFiEngine => _hifiEngine;

        public string ActiveDspPreset { get; private set; } = "atmos";

        public (float Left, float Right) GetCurrentPeaks() => _hifiEngine?.GetCurrentPeaks() ?? (0f, 0f);

        public void ApplyDspPreset(string preset)
        {
            lock (_stateLock)
                ApplyPresetLocked(preset);
        }

        private void ApplyPresetLocked(string preset)
        {
            ActiveDspPreset = preset.ToLowerInvariant();
            bool headphones = HeadphoneProfile.IsHeadphoneMode(ActiveDspPreset);
            ActiveHeadphones = headphones
                ? HeadphoneProfile.ForOutput(ActiveDspPreset, PlayingDeviceName ?? SelectedDeviceName)
                : null;
            if (_hifiEngine == null) return;
            if (ActiveHeadphones is { } profile)
            {
                profile.Apply(_hifiEngine);
                return;
            }
            _hifiEngine.InputGainDb = 0;
            switch (ActiveDspPreset)
            {
                case "edifier":
                case "xm6":
                case "xm6pf":
                    ActiveDspPreset = "edifier";
                    _hifiEngine.EnableDolbyAtmos = true;
                    _hifiEngine.AtmosSpatializer.TargetMode = SpatialTargetMode.Speakers21;
                    _hifiEngine.AtmosSpatializer.EnableDeSibilance = false;
                    _hifiEngine.AtmosSpatializer.EnableSatellitePresence = true;
                    _hifiEngine.AtmosSpatializer.EnableSubsonicProtection = true;
                    _hifiEngine.AtmosSpatializer.SpatialWidth = 1.12f;
                    _hifiEngine.AtmosSpatializer.HeightImmersion = 0.25f;
                    _hifiEngine.AtmosSpatializer.RoomAmbience = 0.04f;
                    _hifiEngine.AtmosSpatializer.CenterClarity = 1.10f;
                    _hifiEngine.AtmosSpatializer.SubBassWeight = 1.25f; // Чистый, упругий кач 6.5" саба без перегруза
                    _hifiEngine.BassShelfDb = 2.0f;   // Точный панч без клиппинга
                    _hifiEngine.StereoWidth = 1.10f;
                    _hifiEngine.EnableLeveller = true; // Защитный лимитер против перегруза
                    _hifiEngine.Mode = PersikHiFiEngine.BypassMode.SoftLossless;
                    break;
                case "atmos":
                case "spatial":
                    ActiveDspPreset = "atmos";
                    _hifiEngine.EnableDolbyAtmos = true;
                    _hifiEngine.AtmosSpatializer.TargetMode = SpatialTargetMode.Headphones;
                    _hifiEngine.AtmosSpatializer.EnableDeSibilance = false;
                    _hifiEngine.AtmosSpatializer.EnableSatellitePresence = false;
                    _hifiEngine.AtmosSpatializer.EnableSubsonicProtection = false;
                    _hifiEngine.AtmosSpatializer.SpatialWidth = 1.30f;
                    _hifiEngine.AtmosSpatializer.HeightImmersion = 0.60f;
                    _hifiEngine.AtmosSpatializer.RoomAmbience = 0.18f;
                    _hifiEngine.AtmosSpatializer.CenterClarity = 1.05f;
                    _hifiEngine.AtmosSpatializer.SubBassWeight = 1.18f;
                    _hifiEngine.BassShelfDb = 1.5f;   // Плотный суб-бас с запасом по громкости
                    _hifiEngine.StereoWidth = 1.25f;
                    _hifiEngine.EnableLeveller = true; // Защитный лимитер против перегруза
                    _hifiEngine.Mode = PersikHiFiEngine.BypassMode.SoftLossless;
                    break;
                case "bass":
                    _hifiEngine.EnableDolbyAtmos = false;
                    _hifiEngine.AtmosSpatializer.EnableDeSibilance = false;
                    _hifiEngine.AtmosSpatializer.EnableSatellitePresence = false;
                    _hifiEngine.AtmosSpatializer.EnableSubsonicProtection = false;
                    _hifiEngine.BassShelfDb = 4.5f;   // Клубный глубокий панч без клиппинга
                    _hifiEngine.StereoWidth = 1.05f;
                    _hifiEngine.EnableLeveller = true; // Защитный лимитер против перегруза
                    _hifiEngine.Mode = PersikHiFiEngine.BypassMode.SoftLossless;
                    break;
                case "soundstage":
                    _hifiEngine.EnableDolbyAtmos = false;
                    _hifiEngine.AtmosSpatializer.EnableDeSibilance = false;
                    _hifiEngine.AtmosSpatializer.EnableSatellitePresence = false;
                    _hifiEngine.AtmosSpatializer.EnableSubsonicProtection = false;
                    _hifiEngine.BassShelfDb = 1.5f;   // Широкая сцена 130%
                    _hifiEngine.StereoWidth = 1.30f;
                    _hifiEngine.EnableLeveller = true; // Защитный лимитер против перегруза
                    _hifiEngine.Mode = PersikHiFiEngine.BypassMode.SoftLossless;
                    break;
                case "vocal":
                    _hifiEngine.EnableDolbyAtmos = false;
                    _hifiEngine.AtmosSpatializer.EnableDeSibilance = false;
                    _hifiEngine.AtmosSpatializer.EnableSatellitePresence = false;
                    _hifiEngine.AtmosSpatializer.EnableSubsonicProtection = false;
                    _hifiEngine.BassShelfDb = 0.5f;
                    _hifiEngine.StereoWidth = 1.15f;
                    _hifiEngine.EnableLeveller = true; // Защитный лимитер против перегруза
                    _hifiEngine.Mode = PersikHiFiEngine.BypassMode.SoftLossless;
                    break;
                case "bitperfect":
                default:
                    if (!headphones) ActiveDspPreset = "bitperfect";
                    _hifiEngine.EnableDolbyAtmos = false;
                    _hifiEngine.AtmosSpatializer.EnableDeSibilance = false;
                    _hifiEngine.AtmosSpatializer.EnableSatellitePresence = false;
                    _hifiEngine.AtmosSpatializer.EnableSubsonicProtection = false;
                    _hifiEngine.BassShelfDb = 0f;
                    _hifiEngine.StereoWidth = 1.0f;
                    _hifiEngine.EnableLeveller = false;
                    _hifiEngine.Mode = PersikHiFiEngine.BypassMode.TruePassthrough;
                    break;
            }
        }

        public static string? DetectRecommendedPreset(string? deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName)) return null;
            string name = deviceName.ToLowerInvariant();
            if (name.Contains("airpod"))
                return "airpods";
            if (HeadphoneProfile.ForOutput("headphones", deviceName) is { } profile)
                return profile.Id is "jbl" or "microsoft" or "xbox" ? profile.Id : "airpods";
            if (name.Contains("edifier") || name.Contains("xm6"))
                return "edifier";
            return null;
        }

        public PersikMusicService(S3Config? config = null, bool enableDirectStorage = true)
        {
            if (!enableDirectStorage)
                return;
            string configuredBucket = string.IsNullOrWhiteSpace(config?.Bucket)
                ? AppSecrets.S3Bucket
                : config.Bucket.Trim();
            _bucket = string.IsNullOrWhiteSpace(configuredBucket)
                ? S3_BUCKET
                : configuredBucket;
            string endpoint = string.IsNullOrWhiteSpace(config?.Endpoint)
                ? AppSecrets.S3Endpoint
                : config.Endpoint.Trim();
            string region = string.IsNullOrWhiteSpace(config?.Region)
                ? AppSecrets.S3Region
                : config.Region.Trim();
            if (string.IsNullOrWhiteSpace(region))
                region = "ru-central1";
            AmazonS3Client? s3Client = null;
            bool anonymousAccess = false;
            if (!string.IsNullOrWhiteSpace(_bucket) &&
                !string.IsNullOrWhiteSpace(endpoint) &&
                !string.IsNullOrWhiteSpace(region))
            {
                // S3 configuration is complete
                if (!endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    endpoint = "https://" + endpoint;
                }
                if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var serviceUri) ||
                    serviceUri.Scheme != Uri.UriSchemeHttps ||
                    serviceUri.UserInfo.Length != 0 || serviceUri.Query.Length != 0 || serviceUri.Fragment.Length != 0)
                {
                    throw new ArgumentException(
                        "Некорректный адрес сервиса S3.",
                        nameof(config));
                }
                string serviceUrl = serviceUri.ToString().TrimEnd('/');
                _publicBaseUrl = $"{serviceUrl}/{Uri.EscapeDataString(_bucket)}";

                var s3Config = new AmazonS3Config
                {
                    ServiceURL = serviceUrl,
                    AuthenticationRegion = region,
                    ForcePathStyle = true,
                    Timeout = TimeSpan.FromSeconds(60),
                    MaxConnectionsPerServer = 20,
                    HttpClientFactory = new CloudflareAmazonHttpClientFactory()
                };

                AWSCredentials credentials = AppSecrets.UseAnonymousS3
                    ? new AnonymousAWSCredentials()
                    : ResolveS3Credentials();
                anonymousAccess = credentials is AnonymousAWSCredentials;
                if (anonymousAccess && AppSecrets.UseAnonymousS3 && config == null)
                {
                    _publicEndpoint = serviceUrl;
                    _publicRegion = region;
                }
                s3Client = new AmazonS3Client(credentials, s3Config);
            }
            _s3Client = s3Client;
            _anonymousAccess = anonymousAccess;
        }

        public bool HasDirectStorage => _s3Client != null;

        /// <summary>
        /// Ключи из конфигурации → переменные AWS_* → анонимный доступ.
        /// Публичный бакет читается без подписи запросов.
        /// </summary>
        private static AWSCredentials ResolveS3Credentials()
        {
            string accessKey = AppSecrets.S3AccessKey;
            string secretKey = AppSecrets.S3SecretKey;
            bool hasAccessKey = !string.IsNullOrWhiteSpace(accessKey);
            bool hasSecretKey = !string.IsNullOrWhiteSpace(secretKey);
            if (hasAccessKey != hasSecretKey)
                throw new ArgumentException("Для S3 нужны одновременно Storage:AccessKey и Storage:SecretKey.");
            if (hasAccessKey)
                return new BasicAWSCredentials(accessKey, secretKey);

            string? envAccessKey = Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID")?.Trim();
            string? envSecretKey = Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY")?.Trim();
            if (!string.IsNullOrWhiteSpace(envAccessKey) && !string.IsNullOrWhiteSpace(envSecretKey))
            {
                string? token = Environment.GetEnvironmentVariable("AWS_SESSION_TOKEN")?.Trim();
                return string.IsNullOrWhiteSpace(token)
                    ? new BasicAWSCredentials(envAccessKey, envSecretKey)
                    : new SessionAWSCredentials(envAccessKey, envSecretKey, token);
            }

            System.Diagnostics.Debug.WriteLine("S3 keys are not configured; using anonymous access to the public bucket.");
            return new AnonymousAWSCredentials();
        }

        private static InvalidOperationException CreateS3UnavailableException()
            => new("S3-клиент не инициализирован. Проверьте Storage:Endpoint/Bucket/AccessKey/SecretKey в appsettings.json, переменные Storage__* / PERSIKMUSIC_S3_* или профиль AWS.");

        // ─────────────────────────────────────────
        // ИНИЦИАЛИЗАЦИЯ
        // Вызывается из App.xaml.cs до показа стартового окна. Настройки и
        // учётные данные S3 разрешаются в конструкторе; здесь нет сетевых запросов.
        // ─────────────────────────────────────────
        public void Initialize()
        {
            ThrowIfDisposed();
            if (_s3Client == null)
            {
                System.Diagnostics.Debug.WriteLine("S3 client is unavailable; check the Storage configuration and credentials.");
                return;
            }
        }

        // ─────────────────────────────────────────
        // СОСТОЯНИЕ ВОСПРОИЗВЕДЕНИЯ
        // ─────────────────────────────────────────
        /// <summary>Загружен ли сейчас какой-либо трек (не обязательно играющий).</summary>
        public bool HasAudioLoaded() => _reader != null && _output != null;

        /// <summary>Идёт ли сейчас активное воспроизведение (не на паузе и не остановлено).</summary>
        public bool IsPlaying()
        {
            var output = _output;
            return output != null && output.PlaybackState == PlaybackState.Playing;
        }

        /// <summary>Текущая позиция воспроизведения. TimeSpan.Zero, если ничего не загружено.</summary>
        public TimeSpan CurrentTime => _reader?.CurrentTime ?? TimeSpan.Zero;

        /// <summary>Общая длительность текущего трека. TimeSpan.Zero, если ничего не загружено.</summary>
        public TimeSpan TotalTime => _reader?.TotalTime ?? TimeSpan.Zero;

        /// <summary>Текущая громкость в диапазоне [0, 1].</summary>
        public float CurrentVolume => _currentVolume;

        public double GetProgress()
        {
            var reader = _reader;
            if (reader == null)
                return 0;
            double total = reader.TotalTime.TotalSeconds;
            if (total <= 0)
                return 0;
            double current = reader.CurrentTime.TotalSeconds;
            return Math.Clamp(current / total * 100.0, 0, 100);
        }

        public async Task ClearPlaybackCacheAsync(CancellationToken token)
        {
            await _metadataLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                _lyricsLoaded = false;
                _lyricsCache.Clear();
            }
            finally { _metadataLock.Release(); }
            _activeMediaStream?.TrimHistory();
        }

        private async Task EnsureLyricsLoadedAsync(CancellationToken cancellationToken)
        {
            if (_lyricsLoaded) return;
            await _metadataLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_lyricsLoaded) return;
                string? json = await GetTextAsync("Tekts/song_tekst.json", cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        var sb = new StringBuilder();
                        foreach (var item in prop.Value.EnumerateArray())
                        {
                            if (item.TryGetProperty("text", out var textProp))
                            {
                                string line = textProp.GetString() ?? string.Empty;
                                if (!string.IsNullOrWhiteSpace(line))
                                    sb.AppendLine(line);
                            }
                        }
                        string text = sb.ToString().Trim();
                        _lyricsCache[prop.Name] = text;
                        string keyWithoutExt = Path.GetFileNameWithoutExtension(prop.Name);
                        _lyricsCache[keyWithoutExt] = text;
                    }
                }
                _lyricsLoaded = true;
            }
            catch { }
            finally
            {
                _metadataLock.Release();
            }
        }

        public async Task<string?> GetLyricsForSongAsync(string objectKey, string title, CancellationToken cancellationToken = default)
        {
            await EnsureLyricsLoadedAsync(cancellationToken).ConfigureAwait(false);
            string fileName = Path.GetFileName(objectKey);
            string fileNameNoExt = Path.GetFileNameWithoutExtension(objectKey);
            if (_lyricsCache.TryGetValue(fileName, out var lyrics) ||
                _lyricsCache.TryGetValue(fileNameNoExt, out lyrics) ||
                _lyricsCache.TryGetValue(title, out lyrics))
            {
                return lyrics;
            }
            return null;
        }

        public async Task<List<SongItem>> GetSongsFromFolder(
            string? folderName,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (_s3Client == null)
                return [];

            string folder = folderName?.Trim().Trim('/') ?? string.Empty;
            string prefix = folder.Length == 0 ? string.Empty : folder + "/";
            var tracks = new List<SongItem>();
            var artworkKeys = new List<string>();
            await foreach (string key in ListObjectKeysAsync(prefix, cancellationToken).ConfigureAwait(false))
            {
                if (CloudArtworkIndex.IsImageKey(key))
                    artworkKeys.Add(key);
                if (!AudioExtensions.Contains(Path.GetExtension(key)))
                    continue;

                var parts = key.Split('/');
                string title = Path.GetFileNameWithoutExtension(key);
                string artist = parts.Length > 1 && !parts[^2].Equals("ALL", StringComparison.OrdinalIgnoreCase)
                    ? parts[^2]
                    : "Persik Cloud";
                string[] label = title.Split(" - ", 2, StringSplitOptions.TrimEntries);
                if (label.Length == 2 && label[0].Length > 0 && label[1].Length > 0)
                    (artist, title) = (label[0], label[1]);

                string extension = Path.GetExtension(key);
                tracks.Add(new SongItem
                {
                    Id = key, Title = title, Artist = artist,
                    QualityBadge = extension.TrimStart('.').ToUpperInvariant(),
                    IsHiRes = extension.Equals(".flac", StringComparison.OrdinalIgnoreCase),
                    FolderName = parts.Length > 1 ? string.Join('/', parts[..^1]) : string.Empty,
                    LyricsKey = "Tekts/song_tekst.json",
                    CloudPath = key
                });
            }

            if (prefix.Length != 0 && !prefix.Equals("Pictures/", StringComparison.Ordinal))
            {
                await foreach (string key in ListObjectKeysAsync("Pictures/", cancellationToken).ConfigureAwait(false))
                    artworkKeys.Add(key);
            }

            var artwork = new CloudArtworkIndex(artworkKeys);
            foreach (var track in tracks)
            {
                if (artwork.Find(track.CloudPath, track.Title) is { } coverKey)
                {
                    track.CoverKey = coverKey;
                    track.CoverUrl = GetArtworkUrl(coverKey);
                }
            }

            return tracks.DistinctBy(track => track.Id, StringComparer.Ordinal)
                .OrderBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(track => track.Id, StringComparer.Ordinal)
                .ToList();
        }

        private async IAsyncEnumerable<string> ListObjectKeysAsync(string prefix,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            string? continuation = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            do
            {
                var response = await _s3Client!.ListObjectsV2Async(new ListObjectsV2Request
                {
                    BucketName = _bucket, Prefix = prefix, ContinuationToken = continuation
                }, cancellationToken).ConfigureAwait(false);
                foreach (var item in response.S3Objects ?? [])
                {
                    if (item.Size > 0 && !string.IsNullOrEmpty(item.Key) && !item.Key.Contains('\\') &&
                        item.Key.Split('/').All(segment => segment is not ("" or "." or "..")))
                        yield return item.Key;
                }

                continuation = response.IsTruncated == true ? response.NextContinuationToken : null;
                if (response.IsTruncated == true && (string.IsNullOrEmpty(continuation) || !seen.Add(continuation)))
                    throw new IOException("S3 returned an invalid catalog continuation token.");
            } while (continuation != null);
        }

        public string? GetArtworkUrl(string key) =>
            _s3Client != null && CloudArtworkIndex.IsImageKey(key) ? GetPresignedUrl(key, 10) : null;

        public async Task<List<string>> GetCloudResourcesAsync(string folder, CancellationToken token)
        {
            ThrowIfDisposed();
            if (_s3Client == null || !CloudFolders.IsResourceFolder(folder))
                return [];

            var resources = new List<string>();
            await foreach (string key in ListObjectKeysAsync(folder + "/", token).ConfigureAwait(false))
            {
                if (CloudFolders.IsResource(folder, key))
                    resources.Add(key);
            }
            return resources.Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public async Task<List<string>> GetAvailableFoldersAsync(CancellationToken cancellationToken = default)
        {
            var tracks = await GetSongsFromFolder(null, cancellationToken).ConfigureAwait(false);
            return GetCatalogFolders(tracks);
        }

        public static List<string> GetCatalogFolders(IEnumerable<SongItem> tracks)
        {
            var folders = new HashSet<string>(StringComparer.Ordinal);
            foreach (var track in tracks)
            {
                string path = track.CloudPath;
                for (int separator = path.IndexOf('/'); separator > 0;
                    separator = path.IndexOf('/', separator + 1))
                    folders.Add(path[..separator]);
            }
            return folders.OrderBy(folder => folder, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(folder => folder, StringComparer.Ordinal).ToList();
        }

        public void SetOutputDevice(string? deviceId, bool exclusiveMode = false)
        {
            ThrowIfDisposed();
            using var selected = WindowsAudioDeviceManager.GetDeviceById(deviceId);
            lock (_stateLock)
            {
                SelectedDeviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
                SelectedDeviceName = selected?.FriendlyName;
                ExclusiveMode = exclusiveMode;
            }
        }

        public Task PlayStream(string objectKey, CancellationToken cancellationToken = default)
            => PlayAsync(objectKey, localFile: false, cancellationToken);

        public Task PlayAuthorizedStreamAsync(string objectKey, Func<CancellationToken, Task<string>> streamUrlProvider,
            CancellationToken cancellationToken = default)
            => PlayAsync(objectKey, localFile: false, cancellationToken, streamUrlProvider);

        public Task PlayFileAsync(string path, CancellationToken cancellationToken = default)
            => PlayAsync(Path.GetFullPath(path), localFile: true, cancellationToken);

        private async Task PlayAsync(
            string objectKey,
            bool localFile,
            CancellationToken cancellationToken,
            Func<CancellationToken, Task<string>>? streamUrlProvider = null)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(objectKey))
                throw new ArgumentException(
                    "Object key cannot be empty.",
                    nameof(objectKey));
            CancellationTokenSource cts;
            long generation;
            lock (_stateLock)
            {
                ThrowIfDisposed();
                var prevCts = _playCts;
                _playCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts = _playCts;
                generation = ++_generation;
                _suppressTrackEnded = true;
                _trackEndedRaised = false;
                try { prevCts?.Cancel(); } catch { }
            }
            bool lockAcquired = false;
            MediaFoundationReader? reader = null;
            HttpStreamingMediaStream? activeHttpStream = null;
            WasapiPlayer? output = null;
            MMDevice? endpoint = null;
            try
            {
                await _playLock.WaitAsync(cts.Token).ConfigureAwait(false);
                lockAcquired = true;
                cts.Token.ThrowIfCancellationRequested();
                lock (_stateLock)
                {
                    if (generation != _generation)
                        return;
                }
                await FinishTransitionAsync().ConfigureAwait(false);
                bool overlap = CanOverlap && IsPlaying() && _transition != null;
                if (!overlap) await StopPlaybackAsync(quick: true).ConfigureAwait(false);
                cts.Token.ThrowIfCancellationRequested();
                lock (_stateLock)
                {
                    if (generation != _generation)
                        return;
                }
                AudioFormatInfo detectedFormat = AudioFormatInfo.Unknown;
                Exception? lastException = null;
                for (int attempt = 1; attempt <= (localFile ? 1 : 3); attempt++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    try
                    {
                        var mfSettings = new MediaFoundationReader.MediaFoundationReaderSettings
                        {
                            RequestFloatOutput = true,
                            RepositionInRead = true
                        };
                        if (localFile)
                        {
                            reader = new MediaFoundationReader(objectKey, mfSettings);
                            detectedFormat = AudioFormatDetector.DetectFromFile(objectKey);
                            break;
                        }
                        var httpStream = await HttpStreamingMediaStream.CreateAsync(
                            streamUrlProvider ?? (_ => Task.FromResult(GetPresignedUrl(objectKey, 60))),
                            httpClient: MediaHttp, cancellationToken: cts.Token).ConfigureAwait(false);
                        activeHttpStream = httpStream;
                        using var cancelStartupRead = cts.Token.Register(httpStream.CancelPendingReads);
                        detectedFormat = httpStream.FormatInfo;
                        string extension = detectedFormat.ContainerType == AudioContainerType.Unknown
                            ? Path.GetExtension(objectKey)
                            : detectedFormat.PreferredExtension;
                        string originHint = "stream" + extension;
                        string mimeType = detectedFormat.MimeType;
                        // Создание 32-bit Float декодера без downsampling до 16-бит
                        reader = new StreamMediaFoundationReader(
                            httpStream,
                            mfSettings,
                            mimeType,
                            originHint);
                        break;
                    }
                    catch (Exception ex) when (ex is not (OperationCanceledException or UnauthorizedAccessException) ||
                        ex is OperationCanceledException { InnerException: TimeoutException } && !cts.IsCancellationRequested)
                    {
                        lastException = ex;
                        reader?.Dispose();
                        reader = null;
                        if (activeHttpStream != null)
                        {
                            try { activeHttpStream.Dispose(); } catch { }
                            activeHttpStream = null;
                        }
                        if (localFile || attempt >= 3)
                            break;
                        await Task.Delay(
                            TimeSpan.FromMilliseconds(200 * attempt),
                            cts.Token).ConfigureAwait(false);
                    }
                }
                if (reader == null)
                    throw lastException ??
                        new InvalidOperationException(
                            "Unable to create MediaFoundationReader.");
                cts.Token.ThrowIfCancellationRequested();
                var engine = new PersikHiFiEngine(
                    reader.ToSampleProvider());
                engine.Reset();
                string? deviceId;
                bool exclusive;
                lock (_stateLock)
                {
                    deviceId = SelectedDeviceId;
                    exclusive = ExclusiveMode;
                }
                endpoint = WindowsAudioDeviceManager.GetDeviceById(deviceId);
                string? outputName = endpoint?.FriendlyName;
                var volumeProvider = new SmoothVolumeProvider(engine)
                {
                    Volume = _currentVolume
                };
                var transition = new TransitionProvider(volumeProvider);
                var builder = new WasapiPlayerBuilder().WithLatency(100);
                if (endpoint is { } device)
                    builder.WithDevice(device);

                bool stereoFallback = false;
                try
                {
                    if (exclusive)
                    {
                        try
                        {
                            output = builder.WithExclusiveMode().Build();
                            output.Init(transition.ToWaveProvider());
                        }
                        catch when (!cts.IsCancellationRequested)
                        {
                            output?.Dispose();
                            output = null;
                        }
                    }
                    if (output == null)
                    {
                        output = builder.WithSharedMode().Build();
                        output.Init(transition.ToWaveProvider());
                    }
                }
                catch (CoreAudioException ex) when (volumeProvider.WaveFormat.Channels is >= 3 and <= 8 &&
                    !cts.IsCancellationRequested && ex.HResult is unchecked((int)0x80070057) or unchecked((int)0x88890008))
                {
                    output?.Dispose();
                    output = builder.WithSharedMode().Build();
                    output.Init(new SurroundStereoProvider(transition).ToWaveProvider());
                    stereoFallback = true;
                }
                var fmt = detectedFormat;
                CurrentFormat = fmt;
                int sampleRate = reader.WaveFormat.SampleRate;
                _streamFormat = fmt.IsLossless
                    ? $"{fmt.FriendlyName} • {sampleRate / 1000.0:0.#} kHz • 32-bit Float"
                    : $"{fmt.FriendlyName} • Stream";
                if (stereoFallback)
                    _streamFormat += $" • {volumeProvider.WaveFormat.Channels} кан. → стерео";
                output.PlaybackStopped += OnPlaybackStopped;
                lock (_stateLock)
                {
                    if (_disposed ||
                        generation != _generation ||
                        cts.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(cts.Token);
                    }
                    volumeProvider.Volume = _currentVolume;
                    bool blend = overlap && IsPlaying() && _playingEndpoint?.ID == endpoint?.ID;
                    double seconds = blend ? Math.Clamp((TotalTime - CurrentTime).TotalSeconds, .08, FadeSeconds) : 0;
                    if (blend) transition.StartSilent((int)(seconds * transition.WaveFormat.SampleRate));
                    PlayingDeviceName = outputName;
                    _hifiEngine = engine;
                    ApplyPresetLocked(ActiveDspPreset);
                    try { output.Play(); }
                    catch
                    {
                        PlayingDeviceName = null;
                        _hifiEngine = null;
                        throw;
                    }
                    if (overlap && _output is { } previous && _transition is { } oldTransition)
                    {
                        previous.PlaybackStopped -= OnPlaybackStopped;
                        _outgoingVolume = _volumeProvider;
                        oldTransition.FadeOut((int)(seconds * oldTransition.WaveFormat.SampleRate));
                        _retirementStop = new CancellationTokenSource();
                        _retirement = RetireAsync(previous, _reader, _activeMediaStream, _playingEndpoint,
                            seconds, _retirementStop.Token);
                    }
                    _activeExclusive = exclusive;
                    _transition = transition;
                    _playingEndpoint = endpoint;
                    endpoint = null;
                    _reader = reader;
                    _activeMediaStream = activeHttpStream;
                    _volumeProvider = volumeProvider;
                    _output = output;
                    _playbackStoppedTcs =
                        new TaskCompletionSource<bool>(
                            TaskCreationOptions.RunContinuationsAsynchronously);
                    _stopping = false;
                    _suppressTrackEnded = false;
                    _trackEndedRaised = false;
                }
                try
                {
                    AudioFormatChanged?.Invoke(this, EventArgs.Empty);
                    TrackStarted?.Invoke(this, EventArgs.Empty);
                }
                catch
                {
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // Запрос отменен более новым треком: очищаем ТОЛЬКО локально созданные ресурсы этой генерации
                if (output != null)
                {
                    try { output.PlaybackStopped -= OnPlaybackStopped; output.Dispose(); } catch { }
                    output = null;
                }
                if (reader != null)
                {
                    try { reader.Dispose(); } catch { }
                    reader = null;
                }
                if (activeHttpStream != null)
                {
                    try { activeHttpStream.Dispose(); } catch { }
                    activeHttpStream = null;
                }
            }
            catch (Exception ex)
            {
                lock (_stateLock)
                {
                    if (generation == _generation)
                        _suppressTrackEnded = true;
                }
                if (output != null)
                {
                    try { output.PlaybackStopped -= OnPlaybackStopped; output.Dispose(); } catch { }
                }
                if (reader != null)
                {
                    try { reader.Dispose(); } catch { }
                }
                if (activeHttpStream != null)
                {
                    try { activeHttpStream.Dispose(); } catch { }
                }
                lock (_stateLock)
                {
                    if (generation == _generation)
                    {
                        RaisePlaybackError(ex);
                        _suppressTrackEnded = false;
                    }
                }
                if (lockAcquired) await StopPlaybackAsync(quick: true).ConfigureAwait(false);
                throw;
            }
            finally
            {
                lock (_stateLock)
                {
                    if (ReferenceEquals(_playCts, cts))
                    {
                        _playCts = null;
                        if (!_disposed && generation == _generation)
                            _suppressTrackEnded = false;
                    }
                }
                endpoint?.Dispose();
                try { cts.Dispose(); } catch { }
                if (lockAcquired)
                {
                    _playLock.Release();
                }
            }
        }

        // ─────────────────────────────────────────
        // PRESIGNED URL
        // Даём NAudio читать поток напрямую по HTTPS-ссылке без загрузки
        // всего файла на диск (attempt 1 в PlayStream). Ссылка временная —
        // достаточно, чтобы MediaFoundationReader успел открыть и вычитать поток.
        // ─────────────────────────────────────────
        private string GetPresignedUrl(string objectKey, int expiryMinutes)
        {
            if (_anonymousAccess)
                return BuildPublicUrl(objectKey);

            var request = new GetPreSignedUrlRequest
            {
                BucketName = _bucket,
                Key = objectKey,
                Verb = HttpVerb.GET,
                Expires = DateTime.UtcNow.AddMinutes(expiryMinutes)
            };

            AmazonS3Client s3Client = _s3Client ?? throw CreateS3UnavailableException();
            return s3Client.GetPreSignedURL(request);
        }

        /// <summary>Прямая HTTPS-ссылка на объект публичного бакета (path-style).</summary>
        private string BuildPublicUrl(string objectKey)
        {
            if (string.IsNullOrEmpty(_publicBaseUrl))
                throw CreateS3UnavailableException();

            string[] segments = objectKey.Split('/');
            for (int i = 0; i < segments.Length; i++)
                segments[i] = Uri.EscapeDataString(segments[i]);

            return $"{_publicBaseUrl}/{string.Join('/', segments)}";
        }

        // ─────────────────────────────────────────
        // ТЕКСТ ПЕСНИ
        // Загружает произвольный текстовый объект из S3 (например, .lrc/.txt
        // с текстом песни по LyricsKey). Возвращает null, если ключ пуст,
        // объекта нет или он не текстовый — вызывающий код (MainWindow)
        // трактует null как "текста нет", а не как ошибку.
        // ─────────────────────────────────────────
        public async Task<string?> GetTextAsync(
            string? objectKey,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(objectKey))
                return null;
            try
            {
                string streamUrl = GetPresignedUrl(objectKey, 15);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var response = await MediaHttp.GetAsync(streamUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var text = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                return await CloudFolders.ReadTextAsync(text, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }
            catch (Exception ex)
            {
                RaisePlaybackError(ex);
                return null;
            }
        }

        private void OnPlaybackStopped(
            object? sender,
            StoppedEventArgs e)
        {
            TaskCompletionSource<bool>? tcs;
            bool naturalEnd;
            bool failed;
            lock (_stateLock)
            {
                if (!ReferenceEquals(sender, _output))
                    return;
                tcs = _playbackStoppedTcs;
                failed = !_stopping && !_suppressTrackEnded && e.Exception != null;
                naturalEnd =
                    !_disposed &&
                    !_stopping &&
                    !_suppressTrackEnded &&
                    !_trackEndedRaised &&
                    e.Exception == null;
                if (naturalEnd)
                    _trackEndedRaised = true;
            }
            // Главное: callback только сигнализирует.
            // Он НЕ уничтожает WasapiPlayer/Reader прямо здесь.
            tcs?.TrySetResult(true);
            if (failed && e.Exception != null)
                RaisePlaybackError(e.Exception);
            if (naturalEnd)
            {
                try
                {
                    TrackEnded?.Invoke(this, EventArgs.Empty);
                }
                catch
                {
                }
            }
        }

        private async Task RetireAsync(WasapiPlayer output, MediaFoundationReader? reader,
            HttpStreamingMediaStream? stream, MMDevice? endpoint, double seconds, CancellationToken token)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(seconds + .10), token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            _outgoingVolume = null;
            stream?.CancelPendingReads();
            try { output.Stop(); } catch { }
            try { output.Dispose(); } catch { }
            try { reader?.Dispose(); } catch { }
            try { stream?.Dispose(); } catch { }
            try { endpoint?.Dispose(); } catch { }
        }

        // Serialized by _playLock. Never retain more than one fading track.
        private async Task FinishTransitionAsync()
        {
            if (_retirementStop == null) return;
            _retirementStop.Cancel();
            await _retirement.ConfigureAwait(false);
            _retirementStop.Dispose();
            _retirementStop = null;
            _retirement = Task.CompletedTask;
            _outgoingVolume = null;
        }

        private async Task StopPlaybackAsync(bool quick = false)
        {
            await FinishTransitionAsync().ConfigureAwait(false);
            WasapiPlayer? output;
            TaskCompletionSource<bool>? stoppedTcs;
            lock (_stateLock)
            {
                _stopping = true;
                output = _output;
                stoppedTcs = _playbackStoppedTcs;
            }
            if (output == null)
            {
                CleanupPlaybackResources(null);
                lock (_stateLock)
                {
                    _stopping = false;
                    _playbackStoppedTcs = null;
                }
                return;
            }
            try
            {
                _activeMediaStream?.CancelPendingReads();
                if (output.PlaybackState != PlaybackState.Stopped)
                    output.Stop();
            }
            catch
            {
            }
            if (stoppedTcs != null)
            {
                try
                {
                    TimeSpan timeout = quick ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromMilliseconds(350);
                    await stoppedTcs.Task.WaitAsync(timeout).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // Быстрое переключение: не блокируем плеер, очищаем ресурсы сразу
                }
                catch
                {
                }
            }
            CleanupPlaybackResources(output);
            lock (_stateLock)
            {
                _stopping = false;
                _playbackStoppedTcs = null;
            }
        }

        private void CleanupPlaybackResources(
            WasapiPlayer? expectedOutput)
        {
            MMDevice? endpointToDispose = null;
            WasapiPlayer? outputToDispose = null;
            MediaFoundationReader? readerToDispose = null;
            PersikHiFiEngine? engineToReset = null;
            IDisposable? activeStreamToDispose = null;
            lock (_stateLock)
            {
                if (expectedOutput == null || ReferenceEquals(_output, expectedOutput))
                {
                    endpointToDispose = _playingEndpoint;
                    _playingEndpoint = null;
                    _transition = null;
                    PlayingDeviceName = null;
                }
                if (expectedOutput != null)
                {
                    if (ReferenceEquals(_output, expectedOutput))
                    {
                        outputToDispose = _output;
                        _output = null;
                        readerToDispose = _reader;
                        _reader = null;
                        engineToReset = _hifiEngine;
                        _hifiEngine = null;
                        activeStreamToDispose = _activeMediaStream;
                        _activeMediaStream = null;
                        _volumeProvider = null;
                    }
                    else
                    {
                        // _output уже занят более новым треком! Уничтожаем только старый expectedOutput
                        outputToDispose = expectedOutput;
                    }
                }
                else
                {
                    outputToDispose = _output;
                    _output = null;
                    readerToDispose = _reader;
                    _reader = null;
                    engineToReset = _hifiEngine;
                    _hifiEngine = null;
                    activeStreamToDispose = _activeMediaStream;
                    _activeMediaStream = null;
                    _volumeProvider = null;
                }
            }
            if (outputToDispose != null)
            {
                try
                {
                    outputToDispose.PlaybackStopped -= OnPlaybackStopped;
                }
                catch
                {
                }
                try
                {
                    outputToDispose.Dispose();
                }
                catch
                {
                }
            }
            endpointToDispose?.Dispose();
            if (readerToDispose != null)
            {
                try
                {
                    readerToDispose.Dispose();
                }
                catch
                {
                }
            }
            if (activeStreamToDispose != null)
            {
                try
                {
                    activeStreamToDispose.Dispose();
                }
                catch
                {
                }
            }
            if (engineToReset != null)
            {
                try
                {
                    engineToReset.Reset();
                }
                catch
                {
                }
            }
        }

        public void Stop()
        {
            long generation;
            lock (_stateLock)
            {
                if (_disposed)
                    return;
                generation = ++_generation;
                _playCts?.Cancel();
                _suppressTrackEnded = true;
            }

            _playLock.Wait();
            try
            {
                lock (_stateLock)
                {
                    if (generation != _generation)
                        return;
                }
                StopPlaybackAsync().GetAwaiter().GetResult();
            }
            finally
            {
                lock (_stateLock)
                {
                    if (generation == _generation)
                        _suppressTrackEnded = false;
                }
                _playLock.Release();
            }
        }

        public void Pause()
        {
            ThrowIfDisposed();
            try
            {
                if (_outgoingVolume is { } outgoing) outgoing.Volume = 0;
                _output?.Pause();
            }
            catch (Exception ex)
            {
                RaisePlaybackError(ex);
            }
        }

        public void Resume()
        {
            ThrowIfDisposed();
            try
            {
                _output?.Play();
            }
            catch (Exception ex)
            {
                RaisePlaybackError(ex);
            }
        }

        public void SetVolume(float volume)
        {
            ThrowIfDisposed();
            _currentVolume = Math.Clamp(volume, 0f, 1f);
            if (IsTransitioning && IsPlaying() && _outgoingVolume is { } old) old.Volume = _currentVolume;
            var provider = _volumeProvider;
            if (provider != null)
                provider.Volume = _currentVolume;
        }

        public void Seek(double percent)
        {
            ThrowIfDisposed();
            var reader = _reader;
            if (reader == null)
                return;
            try
            {
                percent = Math.Clamp(percent, 0, 100);
                reader.CurrentTime = TimeSpan.FromSeconds(
                    reader.TotalTime.TotalSeconds *
                    (percent / 100.0));
                _hifiEngine?.ResetOnNextRead();
            }
            catch (Exception ex)
            {
                RaisePlaybackError(ex);
            }
        }

        private void RaisePlaybackError(Exception exception)
        {
            try
            {
                PlaybackError?.Invoke(this, exception);
            }
            catch
            {
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(
                    nameof(PersikMusicService));
        }

        public void Dispose()
        {
            lock (_stateLock)
            {
                if (_disposed)
                    return;
                _disposed = true;
                ++_generation;
                _suppressTrackEnded = true;
                _playCts?.Cancel();
            }
            _playLock.Wait();
            try
            {
                StopPlaybackAsync()
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                _playLock.Release();
            }
            try
            {
                _s3Client?.Dispose();
            }
            catch
            {
            }
        }
    }
}

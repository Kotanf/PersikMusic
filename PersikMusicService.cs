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

        private readonly AmazonS3Client? _s3Client;

        private readonly SemaphoreSlim _playLock = new(1, 1);

        private readonly object _stateLock = new();


        private readonly ConcurrentDictionary<string, string> _coverCache = new(StringComparer.OrdinalIgnoreCase);

        private readonly ConcurrentDictionary<string, string> _lyricsCache = new(StringComparer.OrdinalIgnoreCase);

        private readonly SemaphoreSlim _metadataLock = new(1, 1);

        private bool _coversLoaded;

        private bool _lyricsLoaded;

        private CancellationTokenSource? _playCts;

        private TaskCompletionSource<bool>? _playbackStoppedTcs;

        private WasapiPlayer? _output;

        private MediaFoundationReader? _reader;

        private VolumeSampleProvider? _volumeProvider;

        private PersikHiFiEngine? _hifiEngine;

        private HttpStreamingMediaStream? _activeMediaStream;

        private string _bucket = S3_BUCKET;

        private readonly string _publicBaseUrl = string.Empty;

        private readonly bool _anonymousAccess;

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

        public string StreamQualityBadge { get; private set; } = "FLAC 24-bit";

        public bool IsBitPerfect => _hifiEngine != null && !_hifiEngine.EnableLeveller && _hifiEngine.BassShelfDb == 0 && _hifiEngine.StereoWidth == 1f;

        public MMDevice? SelectedDevice { get; set; }

        public bool ExclusiveMode { get; set; }

        public bool BitPerfectDirect { get; set; } = true;

        public PersikHiFiEngine? HiFiEngine => _hifiEngine;

        public string ActiveDspPreset { get; private set; } = "atmos";

        public (float Left, float Right) GetCurrentPeaks() => _hifiEngine?.GetCurrentPeaks() ?? (0f, 0f);

        public void ApplyDspPreset(string preset)
        {
            ActiveDspPreset = preset.ToLowerInvariant();
            if (_hifiEngine == null) return;
            switch (ActiveDspPreset)
            {
                case "airpods":
                    ActiveDspPreset = "airpods";
                    _hifiEngine.EnableDolbyAtmos = true;
                    _hifiEngine.AtmosSpatializer.TargetMode = SpatialTargetMode.Headphones;
                    _hifiEngine.AtmosSpatializer.EnableDeSibilance = true;
                    _hifiEngine.AtmosSpatializer.EnableSatellitePresence = false;
                    _hifiEngine.AtmosSpatializer.EnableSubsonicProtection = false;
                    _hifiEngine.AtmosSpatializer.SpatialWidth = 1.30f;
                    _hifiEngine.AtmosSpatializer.HeightImmersion = 0.60f;
                    _hifiEngine.AtmosSpatializer.RoomAmbience = 0.15f;
                    _hifiEngine.AtmosSpatializer.CenterClarity = 1.08f;
                    _hifiEngine.AtmosSpatializer.SubBassWeight = 1.20f;
                    _hifiEngine.BassShelfDb = 1.5f;   // Harman In-Ear Target sub-bass (+3.5 dB combined)
                    _hifiEngine.StereoWidth = 1.20f;
                    _hifiEngine.EnableLeveller = true; // Защитный лимитер против перегруза
                    _hifiEngine.Mode = PersikHiFiEngine.BypassMode.SoftLossless;
                    break;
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
                    ActiveDspPreset = "bitperfect";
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
                    (serviceUri.Scheme != Uri.UriSchemeHttp &&
                    serviceUri.Scheme != Uri.UriSchemeHttps) ||
                    serviceUri.UserInfo.Length != 0 || serviceUri.Query.Length != 0 || serviceUri.Fragment.Length != 0)
                {
                    throw new ArgumentException(
                        $"Некорректный S3 endpoint: {endpoint}",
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

                AWSCredentials credentials = ResolveS3Credentials();
                anonymousAccess = credentials is AnonymousAWSCredentials;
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
            {
                System.Diagnostics.Debug.WriteLine(
                    "S3: задан только один ключ (нужны Storage:AccessKey и Storage:SecretKey). Используется анонимный доступ.");
                return new AnonymousAWSCredentials();
            }
            if (hasAccessKey)
                return new BasicAWSCredentials(accessKey, secretKey);

            string? envAccessKey = Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID")?.Trim();
            string? envSecretKey = Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY")?.Trim();
            if (!string.IsNullOrWhiteSpace(envAccessKey) && !string.IsNullOrWhiteSpace(envSecretKey))
                return new BasicAWSCredentials(envAccessKey, envSecretKey);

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

        private async Task EnsureCoversLoadedAsync(CancellationToken cancellationToken)
        {
            var s3Client = _s3Client;
            if (s3Client == null || _coversLoaded) return;
            await _metadataLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_coversLoaded) return;
                var picResp = await s3Client.ListObjectsV2Async(new ListObjectsV2Request
                {
                    BucketName = _bucket,
                    Prefix = "Pictures/"
                }, cancellationToken).ConfigureAwait(false);
                if (picResp?.S3Objects != null)
                {
                    foreach (var obj in picResp.S3Objects)
                    {
                        if (obj != null && obj.Size > 0 && !string.IsNullOrWhiteSpace(obj.Key) && !obj.Key.EndsWith("/"))
                        {
                            string nameWithoutExt = Path.GetFileNameWithoutExtension(obj.Key);
                            _coverCache[nameWithoutExt] = obj.Key;
                        }
                    }
                }
                _coversLoaded = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _coversLoaded = true;
                System.Diagnostics.Debug.WriteLine($"Could not load optional S3 cover metadata: {ex}");
            }
            finally
            {
                _metadataLock.Release();
            }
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
            string folderName,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            if (_s3Client == null)
            {
                System.Diagnostics.Debug.WriteLine("S3 is not configured; the catalog is empty.");
                return new List<SongItem>();
            }

            AmazonS3Client s3Client = _s3Client;

            if (folderName == null)
                folderName = string.Empty;
            string normalizedFolder = folderName.Trim().Trim('/');
            string prefix = normalizedFolder.Equals("ALL", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : normalizedFolder + "/";
            var result = new List<SongItem>();
            string? continuationToken = null;
            try
            {
                await EnsureCoversLoadedAsync(cancellationToken).ConfigureAwait(false);
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var response = await s3Client.ListObjectsV2Async(
                        new ListObjectsV2Request
                        {
                            BucketName = _bucket,
                            Prefix = prefix,
                            ContinuationToken = continuationToken
                        },
                        cancellationToken);
                    if (response?.S3Objects != null)
                    {
                        foreach (var obj in response.S3Objects)
                        {
                            if (obj == null ||
                                string.IsNullOrWhiteSpace(obj.Key) ||
                                obj.Key.EndsWith("/") ||
                                !AudioExtensions.Contains(Path.GetExtension(obj.Key)))
                            {
                                continue;
                            }
                            var parts = obj.Key.Split('/');
                            string rawTitle = Path.GetFileNameWithoutExtension(obj.Key);
                            string artist = "Persik Cloud";
                            string title = rawTitle;
                            if (rawTitle.Contains(" - "))
                            {
                                var split = rawTitle.Split(" - ", 2, StringSplitOptions.TrimEntries);
                                artist = split[0];
                                title = split[1];
                            }
                            else if (parts.Length >= 3)
                            {
                                artist = parts[^2];
                            }
                            else if (parts.Length == 2 && !string.Equals(parts[0], "ALL", StringComparison.OrdinalIgnoreCase))
                            {
                                artist = parts[0];
                            }
                            string ext = Path.GetExtension(obj.Key).ToLowerInvariant();
                            string qualityBadge = ext switch
                            {
                                ".psc" => "FLAC 24-bit Hi-Res",
                                ".flac" => "FLAC Lossless",
                                ".wav" => "WAV 32-bit Float",
                                ".mp3" => "MP3 320 kbps",
                                _ => "Hi-Fi Audio"
                            };
                            string? coverUrl = null;
                            string? coverKey = null;
                            if (_coverCache.TryGetValue(rawTitle, out var matchedKey) ||
                                _coverCache.TryGetValue(title, out matchedKey))
                            {
                                coverKey = matchedKey;
                                coverUrl = GetPresignedUrl(matchedKey, 60 * 24);
                            }
                            result.Add(new SongItem
                            {
                                Id = obj.Key,
                                Title = title,
                                Artist = artist,
                                QualityBadge = qualityBadge,
                                IsHiRes = ext is ".psc" or ".flac" or ".wav",
                                FolderName = parts.Length > 1 ? string.Join('/', parts[..^1]) : string.Empty,
                                CoverKey = coverKey ?? string.Empty,
                                CoverUrl = coverUrl,
                                LyricsKey = "Tekts/song_tekst.json",
                                CloudPath = obj.Key
                            });
                        }
                    }
                    continuationToken =
                        response != null && response.IsTruncated == true
                            ? response.NextContinuationToken
                            : null;
                } while (!string.IsNullOrEmpty(continuationToken));
                return result
                    .DistinctBy(song => song.Id, StringComparer.Ordinal)
                    .OrderBy(song => song.Title, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(song => song.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RaisePlaybackError(ex);
                throw;
            }
        }

        public async Task<List<string>> GetAvailableFoldersAsync(CancellationToken cancellationToken = default)
        {
            var tracks = await GetSongsFromFolder("ALL", cancellationToken).ConfigureAwait(false);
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
            SelectedDevice = WindowsAudioDeviceManager.GetDeviceById(deviceId);
            ExclusiveMode = exclusiveMode;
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
                await StopPlaybackAsync(quick: true).ConfigureAwait(false);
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
                            cancellationToken: cts.Token).ConfigureAwait(false);
                        activeHttpStream = httpStream;
                        using var cancelStartupRead = cts.Token.Register(httpStream.CancelPendingReads);
                        detectedFormat = httpStream.FormatInfo;
                        string originHint = "stream" + (detectedFormat.PreferredExtension ?? ".flac");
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
                _hifiEngine = engine;
                ApplyDspPreset(ActiveDspPreset);
                var volumeProvider = new VolumeSampleProvider(engine)
                {
                    Volume = _currentVolume
                };
                var builder = new WasapiPlayerBuilder().WithLatency(100);
                if (SelectedDevice is { } device)
                    builder.WithDevice(device);

                bool exclusive = ExclusiveMode;
                try
                {
                    if (exclusive)
                        builder.WithExclusiveMode();
                    output = builder.Build();
                    output.Init(volumeProvider.ToWaveProvider());
                }
                catch when (exclusive && !cts.IsCancellationRequested)
                {
                    output?.Dispose();
                    output = null;
                    output = builder.WithSharedMode().Build();
                    output.Init(volumeProvider.ToWaveProvider());
                }
                var fmt = detectedFormat;
                CurrentFormat = fmt;
                int sampleRate = reader.WaveFormat.SampleRate;
                string atmosPrefix = ActiveDspPreset switch
                {
                    "airpods" => "🎧 AIRPODS PRO 3D • ",
                    "edifier" => "🔊 EDIFIER 2.1 • ",
                    "atmos" => "🌌 DOLBY ATMOS • ",
                    _ => (_hifiEngine?.EnableDolbyAtmos ?? false) ? "🌌 DOLBY ATMOS • " : ""
                };
                StreamQualityBadge = fmt.IsLossless
                    ? $"{atmosPrefix}{fmt.FriendlyName} • {sampleRate / 1000.0:0.#} kHz • 32-bit Float"
                    : $"{atmosPrefix}{fmt.FriendlyName} • Stream";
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
                    output.Play();
                    _reader = reader;
                    _activeMediaStream = activeHttpStream;
                    _hifiEngine = engine;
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
                using var http = SecureHttpClientFactory.Create(TimeSpan.FromSeconds(15));
                return await http.GetStringAsync(streamUrl, cancellationToken).ConfigureAwait(false);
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

        private async Task StopPlaybackAsync(bool quick = false)
        {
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
            WasapiPlayer? outputToDispose = null;
            MediaFoundationReader? readerToDispose = null;
            PersikHiFiEngine? engineToReset = null;
            IDisposable? activeStreamToDispose = null;
            lock (_stateLock)
            {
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

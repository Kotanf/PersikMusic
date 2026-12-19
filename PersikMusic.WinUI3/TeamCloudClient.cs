using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

internal sealed class TeamCloudClient
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        MaxResponseContentBufferSize = 16 * 1024 * 1024,
        Timeout = TimeSpan.FromSeconds(30)
    };
    private readonly Uri _baseUrl;
    private volatile string? _token;
    private readonly object _sessionLock = new();
    private long _signInVersion;
    private readonly HttpClient _client;

    internal TeamCloudClient(Uri baseUrl, HttpClient? client = null) =>
        (_baseUrl, _client) = (baseUrl, client ?? Http);

    public bool IsSignedIn => _token != null;

    public static TeamCloudClient? FromEnvironment()
    {
        string? value = Environment.GetEnvironmentVariable("PERSIKMUSIC_API_URL")?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;
        if (!Uri.TryCreate(value.TrimEnd('/') + "/", UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length != 0 ||
            url.Query.Length != 0 || url.Fragment.Length != 0)
            throw new InvalidOperationException("PERSIKMUSIC_API_URL должен быть адресом HTTPS.");
        return new TeamCloudClient(url);
    }

    public async Task SignInAsync(string username, string password, CancellationToken token)
    {
        long version;
        lock (_sessionLock) version = ++_signInVersion;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUrl, "api/auth/login"))
        {
            Content = JsonContent.Create(new { username, password })
        };
        using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException("Доступ к облаку для этого аккаунта не подтверждён.");
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<SignInResult>(cancellationToken: token).ConfigureAwait(false);
        var validated = result?.AccessToken is { Length: > 0 } accessToken
            ? accessToken
            : throw new InvalidDataException("Сервер не вернул токен.");
        lock (_sessionLock)
        {
            token.ThrowIfCancellationRequested();
            if (version != _signInVersion) throw new OperationCanceledException("Облачная сессия изменилась.");
            _token = validated;
        }
    }

    public void SignOut()
    {
        lock (_sessionLock)
        {
            _signInVersion++;
            _token = null;
        }
    }

    public async Task<List<SongItem>> GetCatalogAsync(CancellationToken token)
    {
        var tracks = await GetAsync<List<CloudTrack>>("api/tracks", token).ConfigureAwait(false);
        return (tracks ?? []).Select(track => new SongItem
        {
            Id = track.Id,
            Title = track.Title,
            Artist = track.Artist,
            CloudPath = track.CloudPath,
            CoverKey = track.CoverKey ?? string.Empty,
            FolderName = track.CloudPath.Contains('/') ? track.CloudPath[..track.CloudPath.LastIndexOf('/')] : string.Empty,
            QualityBadge = Path.GetExtension(track.CloudPath).TrimStart('.').ToUpperInvariant(),
            IsHiRes = false
        }).ToList();
    }

    public Func<CancellationToken, Task<string>> StreamUrlProvider(string key)
    {
        string session = GetSession();
        StreamLink? cached = null;
        var gate = new SemaphoreSlim(1);
        return async token =>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureCurrentSession(session);
                if (cached == null || cached.ExpiresAtUtc <= DateTimeOffset.UtcNow.AddMinutes(1))
                    cached = await GetAsync<StreamLink>("api/media/stream-url?key=" + Uri.EscapeDataString(key), token, session)
                        .ConfigureAwait(false);

                if (cached == null || !Uri.TryCreate(cached.Url, UriKind.Absolute, out var address) ||
                    address.Scheme != Uri.UriSchemeHttps || address.UserInfo.Length != 0 || address.Fragment.Length != 0)
                    throw new InvalidDataException("Сервер не вернул ссылку HTTPS.");
                return address.AbsoluteUri;
            }
            finally
            {
                gate.Release();
            }
        };
    }

    public async Task<string?> GetLyricsAsync(string trackKey, CancellationToken token)
    {
        string session = GetSession();
        foreach (string extension in new[] { ".lrc", ".txt" })
        {
            string key = Path.ChangeExtension(trackKey, extension);
            var result = await GetAsync<LyricsResult>("api/media/lyrics?key=" + Uri.EscapeDataString(key), token, session)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(result?.Text))
                return result.Text;
        }
        return null;
    }

    public async Task<string?> GetArtworkUrlAsync(string key, CancellationToken token)
    {
        try
        {
            var result = await GetAsync<StreamLink>("api/media/cover-url?key=" + Uri.EscapeDataString(key), token)
                .ConfigureAwait(false);
            return result?.Url;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<List<string>> GetResourcesAsync(string folder, CancellationToken token) =>
        await GetAsync<List<string>>("api/media/resources?folder=" + Uri.EscapeDataString(folder), token)
            .ConfigureAwait(false) ?? [];

    public async Task<string?> GetResourceTextAsync(string key, CancellationToken token) =>
        (await GetAsync<LyricsResult>("api/media/lyrics?key=" + Uri.EscapeDataString(key), token)
            .ConfigureAwait(false))?.Text;

    private string GetSession() => _token ?? throw new UnauthorizedAccessException("Войдите в командное облако.");

    private void EnsureCurrentSession(string accessToken)
    {
        if (!ReferenceEquals(_token, accessToken))
            throw new OperationCanceledException("Облачная сессия изменилась.");
    }

    private async Task<T?> GetAsync<T>(string relativeUrl, CancellationToken token, string? session = null)
    {
        var accessToken = session ?? GetSession();
        EnsureCurrentSession(accessToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUrl, relativeUrl));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
        EnsureCurrentSession(accessToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            Interlocked.CompareExchange(ref _token, null, accessToken);
            throw new UnauthorizedAccessException("Облачная сессия завершена. Войдите снова.");
        }
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<T>(cancellationToken: token).ConfigureAwait(false);
        EnsureCurrentSession(accessToken);
        return result;
    }

    private sealed record SignInResult(string AccessToken);
    private sealed record CloudTrack(string Id, string Title, string Artist, string CloudPath, string? CoverKey);
    private sealed record StreamLink(string Url, DateTimeOffset ExpiresAtUtc);
    private sealed record LyricsResult(string? Text);
}

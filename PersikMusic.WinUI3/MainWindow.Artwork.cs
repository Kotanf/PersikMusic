using System.Net.Http;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Imaging;
using PersikMusic.Models;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private const int MaxArtworkBytes = 8 * 1024 * 1024;
    private static readonly HttpClient ArtworkHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };
    private CancellationTokenSource? _artworkRequest;

    private void ClearArtwork()
    {
        _artworkRequest?.Cancel();
        if (_sheetOpen) StopCoverAnimation();
        Cover.Source = null;
        Cover.Visibility = Visibility.Collapsed;
    }

    private async Task LoadArtworkAsync(SongItem track)
    {
        ClearArtwork();
        string? album = _playlists.FirstOrDefault(p => p.Artwork != null &&
            p.SongIds.Count == _queue.Count && p.SongIds.SequenceEqual(_queue.Select(t => t.Id), IdComparer))?.Artwork;
        Cover.Source = Art(album ?? (track.Id.Aggregate(0, (hash, ch) => unchecked(hash * 31 + ch)) % 2 == 0 ? "Aurora" : "Sunset"));
        Cover.Visibility = Visibility.Visible;
        AutomationProperties.SetName(Cover, $"Иллюстрация для песни {track.Title}");
        RefreshCoverMotion();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        request.CancelAfter(TimeSpan.FromSeconds(15));
        _artworkRequest = request;
        var token = request.Token;
        try
        {
            var image = new BitmapImage { DecodePixelWidth = 512 };
            if (_localPaths.TryGetValue(track.Id, out var path))
            {
                var file = await StorageFile.GetFileFromPathAsync(path).AsTask(token);
                using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 512).AsTask(token);
                if (thumbnail == null || thumbnail.Type != ThumbnailType.Image)
                    return;
                await image.SetSourceAsync(thumbnail).AsTask(token);
            }
            else
            {
                var cloudImage = await LoadCloudImageAsync(track.CoverKey, token);
                if (cloudImage == null)
                    return;
                image = cloudImage;
            }

            if (!_closed && !token.IsCancellationRequested && ReferenceEquals(_current, track))
            {
                if (_sheetOpen) StopCoverAnimation();
                Cover.Source = image;
                Cover.Visibility = Visibility.Visible;
                AutomationProperties.SetName(Cover, $"Обложка: {track.Title}");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Could not display artwork ({0}).", ex.GetType().Name);
        }
        finally
        {
            if (ReferenceEquals(_artworkRequest, request))
                _artworkRequest = null;
        }
    }

    private async Task<BitmapImage?> LoadCloudImageAsync(string key, CancellationToken token)
    {
        if (key.Length == 0)
            return null;

        string? address = _teamCloud is { } cloud
            ? await cloud.GetArtworkUrlAsync(key, token)
            : _audio?.GetArtworkUrl(key);
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0)
            return null;

        using var response = await ArtworkHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxArtworkBytes)
            return null;
        await using var bytes = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var block = new byte[32 * 1024];
        int count;
        while ((count = await bytes.ReadAsync(block.AsMemory(), token)) != 0)
        {
            if (buffer.Length + count > MaxArtworkBytes)
                return null;
            buffer.Write(block, 0, count);
        }
        buffer.Position = 0;
        var image = new BitmapImage { DecodePixelWidth = 512 };
        using var source = buffer.AsRandomAccessStream();
        await image.SetSourceAsync(source).AsTask(token);
        return image;
    }
}

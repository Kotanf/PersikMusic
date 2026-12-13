using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PersikMusic.Core;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _djRequest;
    private SongItem? _djSeed;
    private List<SongItem> _djBatch = [];

    private void DjChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready) return;
        _settings.DjEnabled = DjToggle.IsOn;
        ResetDj();
        UpdateDjInfo();
        AppSettingsService.Save(_settings);
    }

    private void UpdateDjInfo()
    {
        RadioToggle.IsEnabled = !_settings.DjEnabled;
        DjInfo.Text = _settings.DjEnabled
            ? "Диджей продолжает очередь вместо обычного радио. Он учитывает оценки, избранное и недавние треки."
            : "Диджей подготовит продолжение очереди по вашему вкусу. Если доступна модель Windows, она выберет порядок песен.";
    }

    private void ResetDj()
    {
        _djRequest?.Cancel();
        _djSeed = null;
        _djBatch = [];
        DjStatus.Visibility = Visibility.Collapsed;
    }

    private List<SongItem> DjTracks(SongItem seed)
    {
        if (!ReferenceEquals(seed, _djSeed) || _djBatch.Count == 0)
            return _recommendations.BuildDjSet(seed, Catalog, _queue, HiddenIds, Ratings,
                FavoriteIds.ToHashSet(IdComparer), _settings.RecentTrackIds);

        var available = Catalog.DistinctBy(t => t.Id, IdComparer).ToDictionary(t => t.Id, IdComparer);
        foreach (var t in _queue) available.Remove(t.Id);
        var hidden = HiddenIds;
        return _djBatch.Where(t => available.ContainsKey(t.Id) && !hidden.Contains(t.Id))
            .Select(t => available[t.Id]).Take(12).ToList();
    }

    private async void PrepareDj()
    {
        if (!_settings.DjEnabled || _current is not { } seed || _pending != null || _queue.Count == 0 ||
            _sleepAtEnd || _settings.Shuffle || _settings.RepeatOne || _queue[^1].Id != seed.Id ||
            ReferenceEquals(seed, _djSeed) || _djRequest != null || _audio?.IsPlaying() != true) return;
        _djSeed = seed;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _djRequest = request;
        try
        {
            var candidates = _recommendations.BuildDjSet(seed, Catalog, _queue, HiddenIds, Ratings,
                FavoriteIds.ToHashSet(IdComparer), _settings.RecentTrackIds);
            _djBatch = candidates;
            if (candidates.Count == 0)
            {
                DjStatus.Text = "Диджей · нет новых песен в медиатеке";
                DjStatus.Visibility = Visibility.Visible;
                return;
            }
            DjStatus.Visibility = Visibility.Visible;
            DjStatus.Text = $"Диджей · далее {candidates[0].Title}";
            if (_assistantRequest != null || candidates.Count < 2) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(7));
            var selected = await SelectWithWindowsModelAsync(
                $"Arrange a smooth DJ set after {seed.Title} by {seed.Artist}. Vary artists and preserve energy.", candidates, timeout.Token);
            if (_closed || request.IsCancellationRequested || !ReferenceEquals(seed, _current) || selected.Count < 2) return;
            _djBatch = selected.Concat(candidates).DistinctBy(t => t.Id, IdComparer).ToList();
            DjStatus.Text = $"Диджей Windows · далее {_djBatch[0].Title}";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("DJ unavailable: {0}", ex.GetType().Name);
        }
        finally { _djRequest = null; }
    }
}

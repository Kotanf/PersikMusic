using PersikMusic.Core;
using PersikMusic.Core.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _meter = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private string Mood => (WaveMood.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";

    private void UpdateMeterState()
    {
        if (_sheetOpen && MotionAllowed && !_settings.HideMeters && _audio?.IsPlaying() == true)
            _meter.Start();
        else
        {
            _meter.Stop();
            LeftMeter.Value = RightMeter.Value = 0;
        }
    }

    private void MeterTick(object? sender, object args)
    {
        var (left, right) = _audio?.IsPlaying() == true ? _audio.GetCurrentPeaks() : (0f, 0f);
        LeftMeter.Value = Math.Clamp(left, 0, 1);
        RightMeter.Value = Math.Clamp(right, 0, 1);
    }

    private HashSet<string> HiddenIds
    {
        get
        {
            if (!_settings.HiddenRecommendations.TryGetValue(StatsProfile, out var ids) || ids == null)
                _settings.HiddenRecommendations[StatsProfile] = ids = new(IdComparer);
            return ids;
        }
    }

    private IEnumerable<SongItem> RecommendationCatalog
    {
        get
        {
            var hidden = HiddenIds;
            return Catalog.Where(t => !hidden.Contains(t.Id));
        }
    }

    private void RadioChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready) return;
        _settings.ContinueRadio = RadioToggle.IsOn;
        AppSettingsService.Save(_settings);
    }

    private void ToggleHidden(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem song }) return;
        bool hidden = HiddenIds.Add(song.Id);
        if (!hidden) HiddenIds.Remove(song.Id);
        RefreshRecommendations();
        ShowNotice(hidden ? "Песня скрыта из рекомендаций. Вернуть её можно через меню в медиатеке."
            : "Песня снова доступна в рекомендациях.");
    }

    private void ResetHidden(object sender, RoutedEventArgs args)
    {
        HiddenIds.Clear();
        RefreshRecommendations();
        ShowNotice("Все песни снова доступны в рекомендациях.");
    }

    private void RefreshRecommendations()
    {
        ResetDj();
        AppSettingsService.Save(_settings);
        GenerateWave();
        UpdateTrackList();
        UpdateAssistantResults();
    }

    private void SmoothChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready) return;
        _settings.SmoothTransitions = SmoothToggle.IsOn;
        FadeLength.IsEnabled = SmoothToggle.IsOn;
        if (_audio != null) _audio.SmoothTransitions = SmoothToggle.IsOn;
        AppSettingsService.Save(_settings);
    }

    private bool ShouldBlendNext()
    {
        if (_closed || _sleepAtEnd || _seekDelay.IsEnabled || _current == null || _pending != null || _settings.RepeatOne || _queue.Count == 0 ||
            _audio is not { CanOverlap: true, IsTransitioning: false } audio || !audio.IsPlaying()) return false;
        var duration = audio.TotalTime;
        if (!TransitionProvider.IsDue(duration.TotalSeconds, (duration - audio.CurrentTime).TotalSeconds, audio.FadeSeconds)) return false;
        return (_settings.Shuffle && _queue.Count > 1) || _playNextTrackId != null ||
            !IdComparer.Equals(_queue[^1].Id, _current.Id) ||
            (_settings.DjEnabled && ReferenceEquals(_djSeed, _current) && _djBatch.Count > 0);
    }

    private void WaveMoodChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_ready) return;
        Search.Text = "";
        GenerateWave();
        UpdateTrackList();
    }

    private void PlayLast(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem track }) return;
        if (IdComparer.Equals(track.Id, (_pending ?? _current)?.Id)) return;
        _queue.RemoveAll(t => IdComparer.Equals(t.Id, track.Id));
        if (_playNextTrackId == track.Id) _playNextTrackId = null;
        _queue.Add(track);
        if (_page == "queue") UpdateTrackList();
        ShowNotice("Трек добавлен в конец очереди.", InfoBarSeverity.Success);
    }

    private void SeedWave(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem track }) return;
        OpenSeedWave(track);
    }

    private void OpenSeedWave(SongItem track)
    {
        Navigation.SelectedItem = WaveItem;
        WaveMood.SelectedIndex = 0;
        Search.Text = "";
        _wave = [track, .. _recommendations.FindSimilarTracks(track, RecommendationCatalog, 24)];
        UpdateTrackList();
        ShowNotice($"Волна по треку «{track.Title}»");
    }

    private async void PlayVisibleWave(object sender, RoutedEventArgs args)
    {
        if (_visibleTracks.FirstOrDefault() is { } first) await PlayAsync(first, _visibleTracks);
    }

    private async void StartMix(object sender, RoutedEventArgs args)
    {
        var source = _visibleTracks;
        if (source.Count < 2)
        {
            ShowNotice("Для автомикса нужны хотя бы два трека.");
            return;
        }
        MixButton.IsEnabled = false;
        ShowNotice("Подбираю порядок треков…");
        try
        {
            var ordered = _recommendations.OrderMix(source);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var selected = await SelectWithWindowsModelAsync(
                "Sequence the first 12 songs for a continuous music mix. Prefer gradual energy changes and varied artists.", ordered, timeout.Token);
            if (_closed || _page != "wave" || !ReferenceEquals(source, _visibleTracks)) return;
            bool usedModel = selected.Count >= 2;
            _wave = usedModel ? selected.Concat(ordered).DistinctBy(t => t.Id, IdComparer).ToList() : ordered;
            Search.Text = "";
            UpdateTrackList();
            ShuffleButton.IsChecked = RepeatButton.IsChecked = false;
            ModeChanged(sender, args);
            ShowNotice(usedModel ? "Автомикс · порядок подобрала модель Windows." : "Автомикс · подбор по сходству из медиатеки.");
            await PlayAsync(_wave[0], _wave);
        }
        finally { if (!_closed) MixButton.IsEnabled = true; }
    }

    private async void SaveWave(object sender, RoutedEventArgs args) =>
        await SaveSelectionAsync("Моя волна", [.. _visibleTracks]);
}

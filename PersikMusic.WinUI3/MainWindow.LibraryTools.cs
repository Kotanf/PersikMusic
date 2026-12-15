using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PersikMusic.Core;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private double _lastAudibleVolume = 30;
    private string _sortMode = "default";

    private void ToggleMute(object sender, RoutedEventArgs args) =>
        VolumeSlider.Value = VolumeSlider.Value > 0 ? 0 : _lastAudibleVolume;

    private void UpdateMuteButton()
    {
        bool muted = VolumeSlider.Value == 0;
        if (!muted) _lastAudibleVolume = VolumeSlider.Value;
        VolumeIcon.Symbol = muted ? Symbol.Mute : Symbol.Volume;
        string label = muted ? "Включить звук" : "Выключить звук";
        AutomationProperties.SetName(MuteButton, label);
        ToolTipService.SetToolTip(MuteButton, label + " (Ctrl+Shift+M)");
    }

    private void RememberChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready) return;
        _settings.RememberPosition = RememberToggle.IsOn;
        AppSettingsService.Save(_settings);
    }

    private async void StreamDetails(object sender, RoutedEventArgs args)
    {
        if (_audio is not { } audio || !audio.HasAudioLoaded())
        {
            ShowNotice("Чтобы увидеть параметры потока, включите песню.");
            return;
        }
        try
        {
            string mode = audio.ActiveExclusive ? "WASAPI Exclusive" : "WASAPI Shared";
            string details = $"{audio.StreamQualityBadge}\n{audio.PlayingDeviceName}\n{mode}\n" +
                $"Профиль обработки · {audio.ActiveDspPreset}\nАудио в сетевом буфере · {audio.BufferedBytes / 1048576d:0.00} МиБ";
            await CreateDialog("Текущий аудиопоток", details).ShowAsync();
        }
        catch (Exception ex) { if (!_closed) ShowError("Не удалось показать параметры потока.", ex); }
    }

    private async void ClearPlayerCache(object sender, RoutedEventArgs args)
    {
        if (_audio is not { } audio) return;
        CacheButton.IsEnabled = false;
        try
        {
            await audio.ClearPlaybackCacheAsync(_lifetime.Token);
            if (!_closed) ShowNotice("Очищены кэш текстов и прошлые блоки аудио. Текущий буфер и ваши файлы сохранены.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_closed) ShowError("Не удалось очистить кэш.", ex); }
        finally { if (!_closed) CacheButton.IsEnabled = true; }
    }

    private void SortLibrary(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: string mode }) return;
        _sortMode = mode;
        UpdateTrackList();
        if (mode == "duration") ShowNotice("Длительность определяется при воспроизведении. Неизвестные длительности идут в конце.");
    }

    private async void OpenAlbums(object sender, RoutedEventArgs args)
    {
        var groups = _visibleTracks.GroupBy(LibraryView.Album).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (groups.Count == 0) return;
        var list = new ListView { MaxHeight = 340, MinWidth = 240, SelectedIndex = -1 };
        list.ItemsSource = groups.Select(g => $"{g.Key}  ·  {g.Count()}").ToList();
        list.SelectedIndex = 0;
        AutomationProperties.SetName(list, "Альбомы по папкам и исполнителям");
        var dialog = CreateDialog("Альбомы", list, "Слушать");
        dialog.SecondaryButtonText = "В очередь";
        dialog.DefaultButton = ContentDialogButton.Close;
        try
        {
            var result = await dialog.ShowAsync();
            if (_closed || list.SelectedIndex < 0 || result == ContentDialogResult.None) return;
            var songs = groups[list.SelectedIndex].ToList();
            if (result == ContentDialogResult.Primary) await PlayAsync(songs[0], songs);
            else
            {
                var ids = _queue.Select(t => t.Id).ToHashSet(IdComparer);
                int before = _queue.Count;
                _queue.AddRange(songs.Where(t => ids.Add(t.Id)));
                ShowNotice($"Добавлено в очередь: {_queue.Count - before}");
            }
        }
        catch (Exception ex) { if (!_closed) ShowError("Не удалось открыть альбом.", ex); }
    }

    private async void AnalyzeTrack(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem song }) return;
        try
        {
            var mood = _recommendations.GetTrackInsight(song).Mood;
            var text = new TextBlock
            {
                Text = $"{song.Artist} · {song.Title}\n\n{mood}\n\nПодсказка по названию и исполнителю. Плеер определяет настроение на этом устройстве, без отправки текста и звука.",
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
            };
            var dialog = CreateDialog("Разбор песни", text, "Волна по треку");
            dialog.DefaultButton = ContentDialogButton.Close;
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_closed)
                SeedWave(sender, args);
        }
        catch (Exception ex) { if (!_closed) ShowError("Не удалось открыть разбор.", ex); }
    }
}

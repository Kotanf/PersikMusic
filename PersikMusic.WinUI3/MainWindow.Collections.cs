using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using PersikMusic.Core;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private IEnumerable<SongItem> ApplyCollection(IEnumerable<SongItem> songs) =>
        CollectionPicker.SelectedItem is ComboBoxItem { Tag: "rated" }
            ? songs.Where(t => Ratings.GetValueOrDefault(t.Id) is 4 or 5)
                .OrderByDescending(t => Ratings[t.Id]).ThenBy(t => t.Title)
            : MusicList.SelectSongs(songs, (CollectionPicker.SelectedItem as ComboBoxItem)?.Tag as string ?? "all",
            _listening.ForProfile(StatsProfile).Select(h => (h.TrackId, h.Day, h.Plays)), DateOnly.FromDateTime(DateTime.Today));

    private void CollectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_ready && _page == "library") UpdateTrackList();
    }

    private void OpenArtist(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem song }) return;
        Navigation.SelectedItem = LibraryItem;
        Search.Text = "";
        CollectionPicker.SelectedIndex = FolderPicker.SelectedIndex = 0;
        ArtistPicker.SelectedItem = ArtistPicker.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
            StringComparer.CurrentCultureIgnoreCase.Equals(item.Tag as string, song.Artist));
        UpdateTrackList();
    }

    private async void ShuffleSelection(object sender, RoutedEventArgs args)
    {
        var songs = _visibleTracks.ToArray();
        if (songs.Length == 0) return;
        Random.Shared.Shuffle(songs);
        ShuffleButton.IsChecked = RepeatButton.IsChecked = false;
        ModeChanged(sender, args);
        await PlayAsync(songs[0], songs);
    }

    private void AppendSelection(object sender, RoutedEventArgs args) => AppendSongs(_visibleTracks, 0);

    private void AppendSongs(IEnumerable<SongItem> songs, int missing)
    {
        var ids = _queue.Select(t => t.Id).ToHashSet(IdComparer);
        int before = _queue.Count;
        _queue.AddRange(songs.Where(t => ids.Add(t.Id)));
        if (_page == "queue")
        {
            Search.Text = "";
            UpdateTrackList();
        }
        ShowNotice($"Добавлено в очередь: {_queue.Count - before}. Повторы пропущены." +
            (missing > 0 ? $" Не найдено в медиатеке: {missing}." : ""));
    }

    private bool IsActive(SongItem song) => song.Id == _pending?.Id || song.Id == _current?.Id;
    private int TailStart => _queue.FindIndex(t => t.Id == (_pending ?? _current)?.Id) + 1;

    private void MoveInQueue(SongItem song, int delta)
    {
        int i = _queue.FindIndex(t => t.Id == song.Id);
        int j = i + delta;
        if (i < 0 || j < 0 || j >= _queue.Count) return;
        (_queue[i], _queue[j]) = (_queue[j], _queue[i]);
        _playNextTrackId = null;
        UpdateTrackList();
        Tracks.ScrollIntoView(song);
    }

    private void ShuffleTail(object sender, RoutedEventArgs args)
    {
        int start = TailStart;
        var tail = _queue.Skip(start).ToArray();
        if (tail.Length < 2) return;
        Random.Shared.Shuffle(tail);
        for (int i = 0; i < tail.Length; i++) _queue[start+i] = tail[i];
        _playNextTrackId = null;
        ShuffleButton.IsChecked = false;
        ModeChanged(sender, args);
        UpdateTrackList();
    }

    private List<SongItem>? _previousQueue;

    private void ClearQueue(object sender, RoutedEventArgs args)
    {
        _previousQueue = [.. _queue];
        _queue.RemoveAll(t => !IsActive(t));
        _playNextTrackId = null;
        UndoClearButton.Visibility = Visibility.Visible;
        Search.Text = "";
        UpdateTrackList();
    }

    private void UndoClear(object sender, RoutedEventArgs args)
    {
        if (_previousQueue == null) return;
        var available = Catalog.ToLookup(t => t.Id, IdComparer);
        _queue = _previousQueue.SelectMany(t => available[t.Id]).Concat(_queue).DistinctBy(t => t.Id, IdComparer).ToList();
        _previousQueue = null;
        UndoClearButton.Visibility = Visibility.Collapsed;
        UpdateTrackList();
    }

    private async void SaveQueue(object sender, RoutedEventArgs args) =>
        await SaveSelectionAsync($"Очередь {DateTime.Today:dd.MM.yyyy}", [.. _queue]);

    private async void ExportList(object sender, RoutedEventArgs args)
    {
        try
        {
            string text = MusicList.Export(_queue, _localPaths);
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = "Persik Music" };
            picker.FileTypeChoices.Add("M3U8", [".m3u8"]);
            var file = await picker.PickSaveFileAsync();
            if (file == null || _closed) return;
            await File.WriteAllTextAsync(file.Path, text, Encoding.UTF8, _lifetime.Token);
            if (!_closed) ShowNotice("Очередь сохранена. Облачные треки открываются в Персик Музыке.");
        }
        catch (Exception ex) { if (!_closed) ShowError("Не удалось сохранить очередь.", ex); }
    }

    private async void ImportList(object sender, RoutedEventArgs args)
    {
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".m3u");
            picker.FileTypeFilter.Add(".m3u8");
            var file = await picker.PickSingleFileAsync();
            if (_closed || file == null) return;
            using var stream = File.OpenRead(file.Path);
            if (stream.Length > MusicList.MaxBytes)
            {
                ShowNotice("Выберите список размером до 4 МБ.");
                return;
            }
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            var text = await reader.ReadToEndAsync(_lifetime.Token);
            if (_closed) return;
            var catalog = Catalog.ToArray();
            var paths = new Dictionary<string,string>(_localPaths, _localPaths.Comparer);
            string directory = Path.GetDirectoryName(file.Path)!;
            var result = await Task.Run(() => MusicList.Import(text.Split('\n'), directory, catalog, paths));
            if (!_closed) AppendSongs(result.Songs, result.Missing);
        }
        catch (Exception ex) { if (!_closed) ShowError("Не удалось прочитать список. Проверьте кодировку UTF-8.", ex); }
    }
}

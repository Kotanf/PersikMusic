using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using PersikMusic.Core;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private static readonly StringComparer IdComparer = StringComparer.Ordinal;
    private static readonly string[] LocalExtensions = [".mp3", ".flac", ".wav", ".m4a", ".aac", ".wma"];
    private readonly Dictionary<string, string> _localPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SongItem> _localTracks = [];
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(170) };
    private List<SongItem> _cloudTracks = [];
    private List<SongItem> _visibleTracks = [];
    private List<SongItem> _wave = [];
    private List<Playlist> _playlists = [];
    private string _page = "home";

    private IEnumerable<SongItem> Catalog => _localTracks.Concat(_cloudTracks);
    private List<string> FavoriteIds => _user?.FavoriteDriveIds ?? _settings.GuestFavorites;

    private void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!_ready)
            return;

        _page = args.IsSettingsSelected ? "settings" : (args.SelectedItem as NavigationViewItem)?.Tag as string ?? "home";
        PageTitle.Text = _page switch
        {
            "favorites" => "Избранное",
            "playlists" => "Плейлисты",
            "wave" => "Моя волна",
            "queue" => "Очередь",
            "settings" => "Параметры",
            "home" => "Главная",
            "recap" => "Итоги года",
            _ => "Медиатека"
        };
        bool showTracks = _page is "library" or "favorites" or "playlists" or "wave" or "queue";
        if (_page != "library")
            ResetResourceFolder();
        LibraryCommands.Visibility = ShowWhen(_page == "library");
        QueueCommands.Visibility = ShowWhen(_page == "queue");
        PlaylistCommands.Visibility = ShowWhen(_page == "playlists");
        WaveCommands.Visibility = ShowWhen(_page == "wave");
        if (_sheetOpen) SetSheet(false, false);
        Settings.Visibility = ShowWhen(_page == "settings");
        Home.Visibility = ShowWhen(_page == "home");
        Recap.Visibility = ShowWhen(_page == "recap");
        SearchRow.Visibility = ShowWhen(showTracks);
        FolderPicker.Visibility = ShowWhen(_page == "library");
        ArtistPicker.Visibility = ShowWhen(_page == "library");
        TrackPanel.Visibility = ShowWhen(showTracks);
        Search.Text = string.Empty;
        if (_page == "wave" && _wave.Count == 0)
            GenerateWave();
        UpdateTrackList();
        UpdateMeterState();
        if (_page == "settings") _ = RefreshOutputsAsync();
        if (_page == "recap")
            RefreshYears();
        AnimateEntry(_page switch
        {
            "home" => Home, "recap" => Recap, "settings" => Settings, _ => TrackPanel
        });
    }

    private static Visibility ShowWhen(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void SearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_ready)
            return;

        _searchDelay.Stop();
        if (sender.Text.Length == 0)
            UpdateTrackList();
        else
            _searchDelay.Start();
    }

    private void UpdateTrackList()
    {
        string? resourceFolder = SelectedResourceFolder;
        CloudResourcePanel.Visibility = ShowWhen(resourceFolder != null);
        Tracks.Visibility = ShowWhen(resourceFolder == null);
        TrackListSummary.Visibility = ShowWhen(resourceFolder == null && (_page is "library" or "queue" or "wave"));
        SortButton.IsEnabled = AlbumsButton.IsEnabled = resourceFolder == null;
        CollectionPicker.Visibility = ShowWhen(resourceFolder == null);
        ShuffleSelectionButton.IsEnabled = AppendSelectionButton.IsEnabled = false;
        if (resourceFolder != null)
        {
            Search.Visibility = ArtistPicker.Visibility = EmptyMessage.Visibility = Visibility.Collapsed;
            _visibleTracks = [];
            _ = LoadResourceFolderAsync(resourceFolder);
            return;
        }

        ResetResourceFolder();
        Search.Visibility = Visibility.Visible;
        ArtistPicker.Visibility = ShowWhen(_page == "library");
        var selectedPlaylist = PlaylistPicker.SelectedItem as Playlist;
        var catalog = Catalog;
        var byId = _page == "playlists" ? catalog.ToLookup(track => track.Id, IdComparer) : null;
        var favorites = FavoriteIds.ToHashSet(IdComparer);

        foreach (var track in catalog)
        {
            bool isFavorite = favorites.Contains(track.Id);
            if (track.IsFavorite != isFavorite)
                track.IsFavorite = isFavorite;
        }

        IEnumerable<SongItem> source = _page switch
        {
            "favorites" => catalog.Where(track => track.IsFavorite),
            "playlists" => (selectedPlaylist?.SongIds ?? []).SelectMany(id => byId![id]),
            "wave" => _wave,
            "queue" => _queue,
            "settings" or "home" or "recap" => [],
            _ => ApplyCollection(FilterByArtist(FilterByFolder(catalog)))
        };

        string query = Search.Text.Trim();
        _visibleTracks = query.Length == 0 ? [.. source] : _recommendations.SmartSearch(query, source);
        if (_page == "library")
        {
            LibraryView.Sort(_visibleTracks, _sortMode);
            AlbumsButton.IsEnabled = _visibleTracks.Count > 0;
        }
        ShuffleSelectionButton.IsEnabled = AppendSelectionButton.IsEnabled = _visibleTracks.Count > 0;
        SaveQueueButton.IsEnabled = ExportListButton.IsEnabled = _queue.Count > 0;
        ClearQueueButton.IsEnabled = _queue.Any(t => !IsActive(t));
        ShuffleTailButton.IsEnabled = _queue.Count - TailStart >= 2;
        Tracks.ItemsSource = _visibleTracks;
        TrackListSummary.Text = $"Треков: {_visibleTracks.Count}";
        EmptyMessage.Visibility = ShowWhen(_visibleTracks.Count == 0);
        EmptyMessage.Text = query.Length > 0 ? "Ничего не найдено." : _page switch
        {
            "favorites" => "Добавьте треки в избранное через меню рядом с треком.",
            "playlists" when selectedPlaylist == null => "Создайте или выберите плейлист.",
            "playlists" => "Добавьте музыку через меню рядом с треком.",
            "wave" when Mood == "history" => "Здесь появятся песни после первых прослушиваний.",
            "wave" when Mood == "favorites" => "Добавьте треки в избранное.",
            "wave" when Mood == "discover" => "Нет новых рекомендаций. Выберите другое настроение.",
            "wave" => "Добавьте музыку в медиатеку, чтобы собрать подборку.",
            "queue" => "В меню трека можно выбрать «Играть следующим».",
            "library" when CollectionPicker.SelectedIndex > 0 => "В этой подборке пока нет треков. Выберите «Все песни» или смените папку.",
            "library" when FolderPicker.SelectedItem is ComboBoxItem { Tag: string prefix } && prefix.EndsWith('/') =>
                $"В папке {prefix[..^1]} пока нет доступных треков.",
            _ => "Добавьте файлы с компьютера или обновите облачный каталог."
        };
        string? artwork = _page == "playlists" ? selectedPlaylist?.Artwork : null;
        PlaylistArtFrame.Visibility = ShowWhen(artwork != null);
        PlaylistArt.Source = artwork == null ? null : Art(artwork);
        RefreshCoverMotion();
        RenameButton.IsEnabled = DeleteButton.IsEnabled = selectedPlaylist != null;
        PlayPlaylistButton.IsEnabled = selectedPlaylist?.SongIds.Count > 0;
        if (_page == "home")
            UpdateHome();
        UpdatePlayer();
    }

    private void AddLocalFile(string path, bool enumerated = false)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !LocalExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) || (!enumerated && !File.Exists(path)))
            return;

        string id = new Uri(path).AbsoluteUri;
        if (!_localPaths.TryAdd(id, path))
            return;

        string name = Path.GetFileNameWithoutExtension(path);
        string[] parts = name.Split(" - ", 2, StringSplitOptions.TrimEntries);
        _localTracks.Add(new SongItem
        {
            Id = id,
            Title = parts.Length == 2 ? parts[1] : name,
            Artist = parts.Length == 2 ? parts[0] : "Локальный файл",
            FolderName = Path.GetDirectoryName(path) ?? string.Empty,
            QualityBadge = Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
            IsHiRes = Path.GetExtension(path) is ".flac" or ".wav"
        });
    }

    private async void ImportFiles(object sender, RoutedEventArgs args)
    {
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            foreach (string extension in LocalExtensions)
                picker.FileTypeFilter.Add(extension);

            var files = await picker.PickMultipleFilesAsync();
            if (_closed || files.Count == 0)
                return;

            ImportLocalPaths(files.Select(file => file.Path));
        }
        catch (Exception ex)
        {
            if (!_closed)
                ShowError("Не удалось добавить файлы в медиатеку.", ex);
        }
    }

    private async void ImportFolder(object sender, RoutedEventArgs args)
    {
        ImportFolderButton.IsEnabled = false;
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id)
                { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            var folder = await picker.PickSingleFolderAsync();
            if (_closed || folder == null) return;

            string root = folder.Path;
            var token = _lifetime.Token;
            var paths = await Task.Run(() =>
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
                };
                List<string> found = [];
                foreach (string path in Directory.EnumerateFiles(root, "*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (LocalExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                        found.Add(path);
                }
                return found;
            }, token);
            if (!_closed) ImportLocalPaths(paths, enumerated: true);
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex)
        {
            if (!_closed) ShowError("Не удалось добавить папку.", ex);
        }
        finally
        {
            if (!_closed) ImportFolderButton.IsEnabled = true;
        }
    }

    private void ImportLocalPaths(IEnumerable<string> paths, bool enumerated = false)
    {
        int before = _localTracks.Count;
        foreach (string path in paths)
            AddLocalFile(path, enumerated);

        int added = _localTracks.Count - before;
        if (added == 0)
        {
            ShowNotice("Новых аудиофайлов не найдено.");
            return;
        }
        UpdateFolders();
        if (_page == "library")
        {
            CollectionPicker.SelectedIndex = 0;
            FolderPicker.SelectedItem = FolderPicker.Items.OfType<ComboBoxItem>().First(item => item.Tag is "");
            ArtistPicker.SelectedIndex = 0;
            Search.Text = string.Empty;
        }
        _settings.LocalTrackPaths = _settings.LocalTrackPaths.Concat(_localPaths.Values).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        AppSettingsService.Save(_settings);
        GenerateWave();
        UpdateTrackList();
        ShowNotice($"Добавлено треков: {added}.", InfoBarSeverity.Success);
    }

    private async void RefreshCloud(object sender, RoutedEventArgs args)
    {
        if (_teamCloud is { IsSignedIn: false })
            await SignIntoCloudAsync();
        else
            await LoadCloudAsync();
    }

    private async Task LoadCloudAsync()
    {
        if (_audio is not { } audio || !CloudButton.IsEnabled)
            return;

        CloudButton.IsEnabled = false;
        try
        {
            if (_teamCloud == null && !audio.HasDirectStorage)
            {
                ShowNotice("Укажите адрес командного API или подключите своё хранилище S3.", InfoBarSeverity.Warning);
                return;
            }

            var loaded = _teamCloud is { } cloud
                ? await cloud.GetCatalogAsync(_lifetime.Token)
                : await audio.GetSongsFromFolder(null, _lifetime.Token);
            if (_closed)
                return;

            if (_teamCloud == null && loaded.Count > 0) audio.RememberPublicCatalog();
            _cloudTracks = loaded;
            ResetDj();
            ResetResourceFolder();
            UpdateFolders();
            GenerateWave();
            UpdateTrackList();
        }
        catch (OperationCanceledException) { }
        catch (UnauthorizedAccessException ex)
        {
            if (!_closed)
            {
                ShowNotice(ex.Message, InfoBarSeverity.Warning);
                UpdateCloudAccount();
            }
        }
        catch (Exception ex)
        {
            if (!_closed)
                ShowError("Облачная медиатека недоступна. Проверьте подключение и настройки S3.", ex);
        }
        finally
        {
            if (!_closed)
                CloudButton.IsEnabled = true;
        }
    }

    private async void TrackClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is SongItem track)
            await PlayAsync(track, _page == "queue" ? _queue : _visibleTracks, restorePosition: true);
    }

    private void ShowTrackActions(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SongItem track } button)
            return;

        var actions = new MenuFlyout();
        var favorite = new ToggleMenuFlyoutItem { Text = "Избранное", Tag = track, IsChecked = track.IsFavorite };
        favorite.Click += FavoriteClicked;
        actions.Items.Add(favorite);
        AddRatingMenu(actions, track);
        AddAction("Разбор песни", AnalyzeTrack);
        AddAction("Скопировать название", CopyTrackTitle);
        if (!_sheetOpen)
        {
            AddAction("Играть следующим", PlayNext);
            AddAction("В конец очереди", PlayLast);
            AddAction("Волна по треку", SeedWave);
        }
        AddAction(HiddenIds.Contains(track.Id) ? "Вернуть в рекомендации" : "Не рекомендовать", ToggleHidden);
        if (!string.IsNullOrWhiteSpace(track.Artist))
            AddAction("Все песни исполнителя", OpenArtist);
        if (!_sheetOpen && _page == "queue" && string.IsNullOrWhiteSpace(Search.Text))
        {
            int index = _queue.FindIndex(t => IdComparer.Equals(t.Id, track.Id));
            if (index > 0) AddAction("Выше", (_, _) => MoveInQueue(track, -1));
            if (index >= 0 && index < _queue.Count - 1) AddAction("Ниже", (_, _) => MoveInQueue(track, 1));
        }
        if (_page == "queue" && !IsActive(track))
            AddAction("Убрать из очереди", RemoveFromQueue);
        AddAction("Добавить в плейлист", AddToPlaylist);
        if (!_sheetOpen && _page == "playlists")
            AddAction("Убрать из выбранного плейлиста", RemoveFromPlaylist);
        if (!_sheetOpen && _localPaths.ContainsKey(track.Id))
            AddAction("Убрать локальный файл из медиатеки", RemoveLocalFile);
        else if (!_localPaths.ContainsKey(track.Id))
            AddAction("Слова песни", ShowLyrics);
        actions.ShowAt(button);

        void AddAction(string title, RoutedEventHandler handler)
        {
            var item = new MenuFlyoutItem { Text = title, Tag = track };
            item.Click += (source, ev) =>
            {
                if (_sheetOpen) SetSheet(false, false);
                handler(source, ev);
            };
            actions.Items.Add(item);
        }
    }

    private async void RemoveLocalFile(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem track })
            return;

        if (!_localPaths.Remove(track.Id, out string? path))
        {
            ShowNotice("Это действие доступно для файлов, добавленных с компьютера.");
            return;
        }

        _localTracks.Remove(track);
        UpdateFolders();
        _queue.RemoveAll(item => IdComparer.Equals(item.Id, track.Id));
        ResetDj();
        _settings.LocalTrackPaths.RemoveAll(item => StringComparer.OrdinalIgnoreCase.Equals(item, path));
        _settings.RecentTrackIds.RemoveAll(item => IdComparer.Equals(item, track.Id));
        _settings.ResumePositions.Remove(track.Id);
        AppSettingsService.Save(_settings);
        GenerateWave();
        UpdateTrackList();
        if ((_pending ?? _current) is { } active && IdComparer.Equals(active.Id, track.Id))
            await StopAndClearPlaybackAsync();
    }

    private async void FavoriteClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not ToggleMenuFlyoutItem { Tag: SongItem track } item)
            return;

        await SetFavoriteAsync(track, item.IsChecked);
    }

    private async Task SetFavoriteAsync(SongItem track, bool add)
    {
        var updated = FavoriteIds.Where(id => !IdComparer.Equals(id, track.Id)).ToList();
        if (add)
            updated.Add(track.Id);

        if (_user != null)
        {
            try { await _profiles.UpdateFavoritesAsync(updated); }
            catch (Exception ex)
            {
                if (_closed) return;
                SetSheet(false, false);
                ShowError("Не удалось сохранить избранное.", ex);
                UpdateTrackList();
                return;
            }
            if (_closed) return;
        }
        else
        {
            _settings.GuestFavorites = updated;
            AppSettingsService.Save(_settings);
        }

        ResetDj();
        GenerateWave();
        UpdateTrackList();
    }

    private Dictionary<string, int> ProfilePlays() =>
        _listening.ForProfile(StatsProfile).GroupBy(entry => entry.TrackId, IdComparer)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Plays), IdComparer);

    private List<SongItem> RecommendWave(IEnumerable<SongItem> source) =>
        _recommendations.GenerateMyWaveQueue(source.ToList(), FavoriteIds.ToHashSet(IdComparer),
            _settings.RecentTrackIds, Mood, ProfilePlays(), Ratings);

    private void GenerateWave() => _wave = RecommendWave(RecommendationCatalog);

    private void ExtendWave(object sender, RoutedEventArgs args)
    {
        var used = _wave.Select(t => t.Id).ToHashSet(IdComparer);
        var extra = RecommendWave(RecommendationCatalog.Where(t => !used.Contains(t.Id))).Take(12).ToList();
        if (extra.Count == 0)
        {
            ShowNotice("Все подходящие песни уже в волне. Попробуйте другое настроение.");
            return;
        }
        Search.Text = "";
        bool playingWave = _wave.Count > 0 && _current != null &&
            _queue.Select(t => t.Id).SequenceEqual(_wave.Select(t => t.Id), IdComparer);
        if (playingWave) _queue.AddRange(extra);
        _wave.AddRange(extra);
        UpdateTrackList();
        Tracks.ScrollIntoView(extra[0]);
        ShowNotice($"В подборку добавлено песен: {extra.Count}.");
    }

    private void RefreshWave(object sender, RoutedEventArgs args)
    {
        GenerateWave();
        UpdateTrackList();
    }

    private void PlaylistChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_ready)
            UpdateTrackList();
    }

    private async Task LoadPlaylistsAsync(Guid? selectedId = null, bool selectLast = false)
    {
        _playlists = await _profiles.GetPlaylistsAsync();
        if (_closed)
            return;
        PlaylistPicker.ItemsSource = _playlists;
        PlaylistPicker.SelectedItem = selectLast ? _playlists.LastOrDefault() :
            _playlists.FirstOrDefault(playlist => playlist.Id == selectedId) ?? _playlists.FirstOrDefault();
        UpdateTrackList();
    }

    private async void CreatePlaylist(object sender, RoutedEventArgs args)
    {
        if (await AskPlaylistNameAsync("Новый плейлист") is { } name && !_closed)
        {
            try
            {
                var playlist = await _profiles.CreatePlaylistWithTracksAsync(name, []);
                await LoadPlaylistsAsync(playlist.Id);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException)
            {
                ShowError("Не удалось создать плейлист.", ex);
            }
        }
    }

    private async void PlayPlaylist(object sender, RoutedEventArgs args)
    {
        if (PlaylistPicker.SelectedItem is not Playlist playlist)
            return;

        var catalog = Catalog.ToLookup(track => track.Id, IdComparer);
        var tracks = playlist.SongIds.SelectMany(id => catalog[id]).ToList();
        if (tracks.Count == 0)
        {
            ShowNotice("Треки плейлиста пока недоступны в медиатеке.", InfoBarSeverity.Warning);
            return;
        }
        await PlayAsync(tracks[0], tracks);
    }

    private async void RenamePlaylist(object sender, RoutedEventArgs args)
    {
        if (PlaylistPicker.SelectedItem is Playlist playlist &&
            await AskPlaylistNameAsync("Переименовать плейлист", playlist.Name) is { } name && !_closed)
        {
            await _profiles.RenamePlaylistAsync(playlist.Id, name);
            await LoadPlaylistsAsync(playlist.Id);
        }
    }

    private async Task<string?> AskPlaylistNameAsync(string title, string initial = "")
    {
        var nameBox = new TextBox { Header = "Название", Text = initial, MaxLength = 100 };
        var dialog = CreateDialog(title, nameBox, "Сохранить");
        dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(initial);
        nameBox.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(nameBox.Text);
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? nameBox.Text.Trim() : null;
    }

    private async void DeletePlaylist(object sender, RoutedEventArgs args)
    {
        if (PlaylistPicker.SelectedItem is not Playlist playlist)
            return;

        var dialog = CreateDialog("Удалить плейлист?", new TextBlock { Text = playlist.Name, TextWrapping = TextWrapping.Wrap }, "Удалить");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_closed)
        {
            await _profiles.DeletePlaylistAsync(playlist.Id);
            await LoadPlaylistsAsync();
        }
    }

    private async void AddToPlaylist(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem track })
            return;
        if (_playlists.Count == 0)
        {
            ShowNotice("Сначала создайте плейлист.", InfoBarSeverity.Warning);
            return;
        }

        var picker = new ComboBox
        {
            Header = "Плейлист", ItemsSource = _playlists, DisplayMemberPath = nameof(Playlist.Name), SelectedIndex = 0
        };
        if (await CreateDialog("Добавить трек", picker, "Добавить").ShowAsync() == ContentDialogResult.Primary &&
            picker.SelectedItem is Playlist playlist && !_closed)
        {
            await _profiles.AddTrackToPlaylistAsync(playlist.Id, track.Id);
            await LoadPlaylistsAsync(playlist.Id);
        }
    }

    private async void RemoveFromPlaylist(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem track } || _page != "playlists" ||
            PlaylistPicker.SelectedItem is not Playlist playlist)
            return;

        await _profiles.RemoveTrackFromPlaylistAsync(playlist.Id, track.Id);
        await LoadPlaylistsAsync(playlist.Id);
    }

    private async void ShowLyrics(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem track } || _audio is not { } audio)
            return;

        if (_localPaths.ContainsKey(track.Id))
        {
            ShowNotice("Слова песни доступны для треков из облачного каталога.");
            return;
        }

        try
        {
            var text = _teamCloud is { } cloud
                ? await cloud.GetLyricsAsync(track.CloudPath, _lifetime.Token)
                : await audio.GetLyricsForSongAsync(track.CloudPath, track.Title, _lifetime.Token);
            if (_closed)
                return;

            if (string.IsNullOrWhiteSpace(text))
            {
                ShowNotice("Слова этой песни не найдены.");
                return;
            }

            var lyrics = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            await CreateDialog(track.Title, new ScrollViewer { Content = lyrics, MaxHeight = 440 }).ShowAsync();
        }
        catch (OperationCanceledException) { }
        catch (UnauthorizedAccessException ex)
        {
            if (!_closed)
            {
                ShowNotice(ex.Message, InfoBarSeverity.Warning);
                UpdateCloudAccount();
            }
        }
        catch (Exception ex)
        {
            if (!_closed)
                ShowError("Не удалось загрузить слова песни.", ex);
        }
    }

    private ContentDialog CreateDialog(string title, object content, string? action = null) => new()
    {
        XamlRoot = Root.XamlRoot,
        RequestedTheme = Root.RequestedTheme,
        Title = title,
        Content = content,
        PrimaryButtonText = action ?? string.Empty,
        CloseButtonText = action == null ? "Закрыть" : "Отмена",
        DefaultButton = action == null ? ContentDialogButton.Close : ContentDialogButton.Primary
    };
}

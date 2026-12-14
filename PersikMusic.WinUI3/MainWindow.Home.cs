using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PersikMusic.Models;
using PersikMusic.Core;
using PersikMusic.Services;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private List<SongItem> _recent = [];
    private Storyboard? _entryAnimation;
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private readonly Windows.UI.ViewManagement.AccessibilitySettings _accessibility = new();
    private static readonly object AllCloudFolders = new();
    private static readonly object AllMusicFolders = new();
    private object? _requestedCloudFolder;
    private bool? _compactHome;

    private void AnimateEntry(FrameworkElement element)
    {
        _entryAnimation?.Stop();
        if (!MotionAllowed)
            return;

        element.RenderTransform = new TranslateTransform();
        var transition = new Storyboard();
        var fade = new DoubleAnimation { From = 0.4, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(190)) };
        var move = new DoubleAnimation
        {
            From = 12, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        Storyboard.SetTarget(move, element.RenderTransform);
        Storyboard.SetTargetProperty(move, "Y");
        transition.Children.Add(fade);
        transition.Children.Add(move);
        _entryAnimation = transition;
        transition.Begin();
    }

    private void OpenLibrary(object sender, RoutedEventArgs args) => Navigation.SelectedItem = LibraryItem;

    private async void OpenHomeCloud(object sender, RoutedEventArgs args) =>
        await OpenCloudSelectionAsync(AllCloudFolders);

    private async void OpenMusicFolders(object sender, RoutedEventArgs args) =>
        await OpenCloudSelectionAsync(AllMusicFolders);

    private void SelectRequestedCloudFolder()
    {
        var cloud = FolderPicker.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, _requestedCloudFolder));
        if (cloud == null)
            return;

        _requestedCloudFolder = null;
        CollectionPicker.SelectedIndex = 0;
        FolderPicker.SelectedItem = cloud;
    }

    private async void OpenHomeFolder(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is string folder)
            await OpenCloudSelectionAsync(folder + "/", CloudFolders.IsResourceFolder(folder));
    }

    private async Task OpenCloudSelectionAsync(object selection, bool isResourceFolder = false)
    {
        _requestedCloudFolder = selection;
        Navigation.SelectedItem = LibraryItem;
        Search.Text = string.Empty;
        ArtistPicker.SelectedIndex = 0;
        if (_teamCloud is { IsSignedIn: false })
            await SignIntoCloudAsync();
        if (_closed || _page != "library")
            return;

        if (_requestedCloudFolder != null)
            SelectRequestedCloudFolder();
        if (!isResourceFolder && _cloudTracks.Count == 0 && _teamCloud is not { IsSignedIn: false })
            await LoadCloudAsync();
    }

    private async void ContinueListening(object sender, RoutedEventArgs args)
    {
        if (_pending != null)
            return;

        if (_current != null)
        {
            if (_audio?.IsPlaying() != true)
                await StartOrResumeAsync();
            return;
        }
        if (_recent.FirstOrDefault() is { } track)
            await PlayAsync(track, _recent, restorePosition: true);
    }

    private void OpenHomePlaylists(object sender, RoutedEventArgs args) => Navigation.SelectedItem = PlaylistsItem;

    private void OpenHomeQueue(object sender, RoutedEventArgs args) => Navigation.SelectedItem = QueueItem;

    private void HomeSizeChanged(object sender, SizeChangedEventArgs args)
    {
        bool compact = args.NewSize.Width < 620;
        HomeArt.Visibility = ShowWhen(!compact && !_accessibility.HighContrast);
        if (_compactHome == compact)
            return;
        _compactHome = compact;
        HomeHeading.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 180, 0);
        HomeQuickGrid.ColumnDefinitions[0].Width = new GridLength(compact ? 1 : 2, GridUnitType.Star);
        HomeQuickGrid.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        HomeQuickGrid.RowSpacing = compact ? 8 : 0;
        Grid.SetColumnSpan(HomeCloudButton, compact ? 2 : 1);
        Grid.SetRow(HomeWaveButton, compact ? 1 : 0);
        Grid.SetColumn(HomeWaveButton, compact ? 0 : 1);
        Grid.SetRow(HomeLibraryButton, compact ? 1 : 0);
        Grid.SetColumn(HomeLibraryButton, compact ? 1 : 2);
    }

    private async void PlayWave(object sender, RoutedEventArgs args)
    {
        GenerateWave();
        if (_wave.FirstOrDefault() is { } track)
            await PlayAsync(track, _wave);
        else
            Navigation.SelectedItem = LibraryItem;
    }

    private async void HomeTrackClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is SongItem track)
            await PlayAsync(track, _recent, restorePosition: true);
    }

    private void UpdateHome()
    {
        var recentIds = _settings.RecentTrackIds.ToHashSet(IdComparer);
        var byId = Catalog.Where(t => recentIds.Contains(t.Id)).ToLookup(track => track.Id, IdComparer);
        _recent = _settings.RecentTrackIds.SelectMany(id => byId[id]).Take(8).ToList();
        NoRecent.Visibility = ShowWhen(_recent.Count == 0);
        RecentTracks.ItemsSource = _recent;
        var resume = _current ?? _recent.FirstOrDefault();
        ContinueButton.IsEnabled = resume != null;
        ContinueTitle.Text = resume?.Title ?? "Здесь появится последний трек";
        ContinueArtist.Text = resume?.Artist ?? string.Empty;
        HomeCloudCount.Text = _cloudTracks.Count > 0
            ? $"{_cloudTracks.Count} в каталоге"
            : _teamCloud is { IsSignedIn: false } ? "Требуется вход" : "Открыть каталог";
        int musicCount = _cloudTracks.Count(track => CloudFolders.IsInMusicFolders(track.CloudPath));
        MusicFolderCount.Text = _cloudTracks.Count > 0 ? $"Треков: {musicCount}" : string.Empty;
        UpdateAssistantRequestControls();
        UpdateAssistantResults();
    }

    private void UpdateFolders()
    {
        object? selected = (FolderPicker.SelectedItem as ComboBoxItem)?.Tag;
        List<ComboBoxItem> folders = [new() { Content = "Вся медиатека" }];
        if (_localTracks.Count > 0)
            folders.Add(new() { Content = "На компьютере", Tag = string.Empty });
        folders.Add(new() { Content = "Всё облако", Tag = AllCloudFolders });
        folders.Add(new() { Content = "Все песни из 4 папок", Tag = AllMusicFolders });
        folders.AddRange(CloudFolders.Listed.Concat(PersikMusicService.GetCatalogFolders(_cloudTracks))
            .Distinct(StringComparer.Ordinal)
            .Select(folder => new ComboBoxItem { Content = folder, Tag = folder + "/" }));
        FolderPicker.ItemsSource = folders;
        FolderPicker.SelectedItem = folders.FirstOrDefault(folder => Equals(folder.Tag, selected)) ?? folders[0];
        if (_requestedCloudFolder != null && _page == "library")
            SelectRequestedCloudFolder();
        string? selectedArtist = (ArtistPicker.SelectedItem as ComboBoxItem)?.Tag as string;
        var artists = new List<ComboBoxItem> { new() { Content = "Все исполнители" } };
        artists.AddRange(Catalog.Select(track => track.Artist).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .Select(artist => new ComboBoxItem { Content = artist, Tag = artist }));
        ArtistPicker.ItemsSource = artists;
        ArtistPicker.SelectedItem = artists.FirstOrDefault(item => Equals(item.Tag, selectedArtist)) ?? artists[0];
    }

    private void FolderChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_ready && _page == "library")
            UpdateTrackList();
    }

    private IEnumerable<SongItem> FilterByFolder(IEnumerable<SongItem> catalog) =>
        (FolderPicker.SelectedItem as ComboBoxItem)?.Tag switch
        {
            object value when ReferenceEquals(value, AllCloudFolders) => _cloudTracks,
            object value when ReferenceEquals(value, AllMusicFolders) =>
                _cloudTracks.Where(track => CloudFolders.IsInMusicFolders(track.CloudPath)),
            "" => _localTracks,
            string prefix => _cloudTracks.Where(track => track.CloudPath.StartsWith(prefix, StringComparison.Ordinal)),
            _ => catalog
        };

    private void ArtistChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_ready && _page == "library")
            UpdateTrackList();
    }

    private IEnumerable<SongItem> FilterByArtist(IEnumerable<SongItem> tracks) =>
        ArtistPicker.SelectedItem is ComboBoxItem { Tag: string artist }
            ? tracks.Where(track => StringComparer.CurrentCultureIgnoreCase.Equals(track.Artist, artist))
            : tracks;
}

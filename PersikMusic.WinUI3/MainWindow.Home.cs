using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PersikMusic.Models;
using PersikMusic.Services;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private List<SongItem> _recent = [];
    private Storyboard? _entryAnimation;
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();

    private void AnimateEntry(FrameworkElement element)
    {
        _entryAnimation?.Stop();
        if (!_uiSettings.AnimationsEnabled)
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
        var byId = Catalog.ToLookup(track => track.Id, IdComparer);
        _recent = _settings.RecentTrackIds.SelectMany(id => byId[id]).Take(8).ToList();
        NoRecent.Visibility = ShowWhen(_recent.Count == 0);
        RecentTracks.ItemsSource = _recent;
    }

    private void UpdateFolders()
    {
        string? selected = (FolderPicker.SelectedItem as ComboBoxItem)?.Tag as string;
        List<ComboBoxItem> folders = [new() { Content = "Вся медиатека" }];
        if (_localTracks.Count > 0)
            folders.Add(new() { Content = "На компьютере", Tag = string.Empty });
        folders.AddRange(PersikMusicService.GetCatalogFolders(_cloudTracks)
            .Select(folder => new ComboBoxItem { Content = folder, Tag = folder + "/" }));
        FolderPicker.ItemsSource = folders;
        FolderPicker.SelectedItem = folders.FirstOrDefault(folder => Equals(folder.Tag, selected)) ?? folders[0];
    }

    private void FolderChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_ready && _page == "library")
            UpdateTrackList();
    }

    private IEnumerable<SongItem> FilterByFolder(List<SongItem> catalog) =>
        ((FolderPicker.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            null => catalog,
            "" => _localTracks,
            string prefix => _cloudTracks.Where(track => track.CloudPath.StartsWith(prefix, StringComparison.Ordinal))
        };
}

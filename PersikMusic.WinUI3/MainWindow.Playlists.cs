using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private void PlayNext(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem track })
            return;

        var active = _pending ?? _current;
        if (active != null && IdComparer.Equals(active.Id, track.Id))
            return;

        _queue.RemoveAll(item => IdComparer.Equals(item.Id, track.Id));
        int activeIndex = active == null ? -1 : _queue.FindIndex(item => IdComparer.Equals(item.Id, active.Id));
        _queue.Insert(activeIndex + 1, track);
        _playNextTrackId = activeIndex >= 0 ? track.Id : null;
        if (_page == "queue")
            UpdateTrackList();
        ShowNotice("Трек добавлен следующим в очередь.", InfoBarSeverity.Success);
    }

    private void RemoveFromQueue(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { Tag: SongItem track } &&
            !IdComparer.Equals(track.Id, (_pending ?? _current)?.Id))
        {
            _queue.RemoveAll(item => IdComparer.Equals(item.Id, track.Id));
            if (IdComparer.Equals(track.Id, _playNextTrackId))
                _playNextTrackId = null;
            UpdateTrackList();
        }
    }
}

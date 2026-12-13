using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private bool _sheetOpen;
    private Storyboard? _sheetAnimation;

    private void ToggleSheet(object sender, RoutedEventArgs args) => SetSheet(!_sheetOpen);

    private void SetSheet(bool open, bool animate = true)
    {
        if (_closed || (_sheetOpen == open && _sheetAnimation == null)) return;
        _sheetAnimation?.Stop();
        _sheetAnimation = null;
        _sheetOpen = open;
        SheetChevron.Glyph = open ? "\uE70D" : "\uE70E";
        string label = open ? "Свернуть плеер" : "Развернуть плеер";
        AutomationProperties.SetName(ExpandPlayerButton, label);
        ToolTipService.SetToolTip(ExpandPlayerButton, $"{label} · Ctrl+J");
        if (open)
        {
            Navigation.Visibility = Visibility.Collapsed;
            PlayerSheet.Visibility = Visibility.Visible;
            SheetScroll.ChangeView(null, 0, null, true);
            UpdatePlayer();
            CollapseSheetButton.Focus(FocusState.Programmatic);
        }
        UpdateMeterState();
        RefreshCoverMotion();

        void Finish()
        {
            if (_closed) return;
            _sheetAnimation?.Stop();
            _sheetAnimation = null;
            if (open) return;
            PlayerSheet.Visibility = Visibility.Collapsed;
            Navigation.Visibility = Visibility.Visible;
            if (animate) ExpandPlayerButton.Focus(FocusState.Programmatic);
        }

        if (!animate || !MotionAllowed)
        {
            Finish();
            return;
        }
        var offset = new TranslateTransform();
        PlayerSheet.RenderTransform = offset;
        var animation = new Storyboard();
        void Add(DependencyObject target, string property, double from, double to)
        {
            var change = new DoubleAnimation
            {
                From = from, To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(open ? 240 : 155)),
                EasingFunction = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            Storyboard.SetTarget(change, target);
            Storyboard.SetTargetProperty(change, property);
            animation.Children.Add(change);
        }
        Add(offset, "Y", open ? 64 : 0, open ? 0 : 48);
        Add(PlayerSheet, "Opacity", open ? 0 : 1, open ? 1 : 0);
        animation.Completed += (_, _) => { if (ReferenceEquals(_sheetAnimation, animation)) Finish(); };
        _sheetAnimation = animation;
        animation.Begin();
    }

    private void RefreshSheet(SongItem? track)
    {
        RefreshRating(track);
        PanelMore.DataContext = track;
        PanelMore.IsEnabled = PanelFavorite.IsEnabled = PanelWave.IsEnabled = track != null && _pending == null;
        PanelFavorite.IsChecked = track?.IsFavorite == true;
        int index = track == null ? -1 : _queue.FindIndex(t => t.Id == track.Id);
        var next = _playNextTrackId == null ? null : _queue.Find(t => t.Id == _playNextTrackId);
        UpNext.Text = index < 0 ? "" : _sleepAtEnd ? "После трека · пауза" :
            _settings.RepeatOne ? "Повтор трека" :
            next != null ? $"Далее · {next.Title}" :
            _settings.Shuffle && _queue.Count > 1 ? "Далее · случайный трек" :
            index + 1 < _queue.Count ? $"Далее · {_queue[index + 1].Title}" :
            _settings.DjEnabled ? (DjStatus.Visibility == Visibility.Visible ? "" : "Далее · ИИ-диджей") :
            _settings.ContinueRadio ? "Далее · подбор похожих песен" : "Конец очереди";
    }

    private async void PanelFavoriteClicked(object sender, RoutedEventArgs args)
    {
        if (_current is { } song && _pending == null)
            await SetFavoriteAsync(song, PanelFavorite.IsChecked == true);
    }

    private void PanelWaveClicked(object sender, RoutedEventArgs args)
    {
        if (_current == null || _pending != null) return;
        SetSheet(false, false);
        OpenSeedWave(_current);
    }

    private void PanelQueueClicked(object sender, RoutedEventArgs args)
    {
        SetSheet(false, false);
        Navigation.SelectedItem = QueueItem;
        Search.Text = "";
        UpdateTrackList();
        if (_current != null) Tracks.ScrollIntoView(_current);
    }
}

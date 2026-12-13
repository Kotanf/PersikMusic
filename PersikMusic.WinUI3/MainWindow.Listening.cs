using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using PersikMusic.Core;
using PersikMusic.Core.Audio;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private bool MotionAllowed => !_settings.ReduceMotion && _uiSettings.AnimationsEnabled;
    private readonly DispatcherTimer _fadeSave = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _syncRating;
    private Storyboard? _artAnimation;
    private Image? _animatedImage;
    private readonly Dictionary<string, BitmapImage> _art = [];

    private Dictionary<string, int> Ratings
    {
        get
        {
            if (!_settings.SongRatings.TryGetValue(StatsProfile, out var values) || values == null)
                _settings.SongRatings[StatsProfile] = values = new(IdComparer);
            return values;
        }
    }

    private void InitializeListeningOptions()
    {
        _settings.SongRatings ??= new();
        Stars.RegisterPropertyChangedCallback(RatingControl.ValueProperty, RatingChanged);
        _settings.FadeSeconds = TransitionProvider.ClampDuration(_settings.FadeSeconds);
        FadeLength.Value = _settings.FadeSeconds;
        FadeLength.Header = $"Длительность · {FadeLength.Value:0.#} с";
        FadeLength.IsEnabled = _settings.SmoothTransitions;
        _fadeSave.Tick += (_, _) => { _fadeSave.Stop(); AppSettingsService.Save(_settings); };
        ReduceMotion.IsOn = _settings.ReduceMotion;
        BiggerText.IsOn = _settings.LargePlayerText;
        Announce.IsOn = _settings.AnnounceTracks;
        NoMeters.IsOn = _settings.HideMeters;
        DjToggle.IsOn = _settings.DjEnabled;
        ApplyAccess();
        UpdateDjInfo();
    }

    private void FadeChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!_ready) return;
        _settings.FadeSeconds = args.NewValue;
        FadeLength.Header = $"Длительность · {args.NewValue:0.#} с";
        if (_audio != null) _audio.FadeSeconds = args.NewValue;
        _fadeSave.Stop();
        _fadeSave.Start();
    }

    private void AccessChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready) return;
        _settings.ReduceMotion = ReduceMotion.IsOn;
        _settings.LargePlayerText = BiggerText.IsOn;
        _settings.AnnounceTracks = Announce.IsOn;
        _settings.HideMeters = NoMeters.IsOn;
        ApplyAccess();
        AppSettingsService.Save(_settings);
    }

    private void ApplyAccess()
    {
        bool large = _settings.LargePlayerText;
        PlayerLabel.FontSize = large ? 19 : 14;
        NowTitle.FontSize = large ? 28 : 20;
        NowArtist.FontSize = UpNext.FontSize = large ? 19 : 14;
        Duration.FontSize = Elapsed.FontSize = Format.FontSize = large ? 16 : 12;
        Meters.Visibility = ShowWhen(!_settings.HideMeters && MotionAllowed);
        if (!MotionAllowed) _entryAnimation?.Stop();
        UpdateMeterState();
        RefreshCoverMotion();
    }

    private void AnnounceTrack(SongItem track)
    {
        if (!_settings.AnnounceTracks) return;
        try
        {
            FrameworkElementAutomationPeer.CreatePeerForElement(ExpandPlayerButton)?.RaiseNotificationEvent(
            AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent,
                $"{track.Title}, {track.Artist}", "PlayingTrack");
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            System.Diagnostics.Trace.TraceWarning("Announcement unavailable: {0}", ex.HResult);
        }
    }

    private void RefreshRating(SongItem? track)
    {
        _syncRating = true;
        Stars.IsEnabled = track != null && _pending == null;
        int rating = track == null ? 0 : Ratings.GetValueOrDefault(track.Id);
        double value = rating is >= 1 and <= 5 ? rating : -1;
        ClearStars.IsEnabled = value > 0 && Stars.IsEnabled;
        if (Stars.Value != value) Stars.Value = value;
        _syncRating = false;
    }

    private void ClearRating(object sender, RoutedEventArgs args)
    {
        if (_current != null && _pending == null) Rate(_current, 0);
    }

    private void RatingChanged(DependencyObject sender, DependencyProperty property)
    {
        if (!_syncRating && _ready && _current != null && _pending == null)
            Rate(_current, (int)Stars.Value);
    }

    private void Rate(SongItem track, int rating)
    {
        if (rating is >= 1 and <= 5) Ratings[track.Id] = rating;
        else Ratings.Remove(track.Id);
        AppSettingsService.Save(_settings);
        ResetDj();
        if (_page == "library" && CollectionPicker.SelectedItem is ComboBoxItem { Tag: "rated" })
            UpdateTrackList();
        if (_sheetOpen) RefreshRating(_current);
    }

    private void AddRatingMenu(MenuFlyout actions, SongItem song)
    {
        var menu = new MenuFlyoutSubItem { Text = Ratings.TryGetValue(song.Id, out int value)
            ? $"Моя оценка · {value} из 5" : "Оценить песню" };
        foreach (int i in new[] { 5, 4, 3, 2, 1, 0 })
        {
            var item = new MenuFlyoutItem { Text = i == 0 ? "Убрать оценку" : $"{i}  {new string('★', i)}" };
            item.Click += (_, _) => Rate(song, i);
            menu.Items.Add(item);
        }
        actions.Items.Add(menu);
    }

    private string SelectedArt => AlbumStyle.SelectedIndex == 1 ? "Aurora" : "Sunset";

    private BitmapImage Art(string key)
    {
        if (key != "Aurora") key = "Sunset";
        if (!_art.TryGetValue(key, out var image))
            _art[key] = image = new BitmapImage { DecodePixelWidth = 480,
                UriSource = new Uri($"ms-appx:///Assets/Home{key}.png") };
        return image;
    }

    private void AlbumStyleChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_ready) return;
        AlbumPreview.Source = Art(SelectedArt);
        RefreshCoverMotion();
    }

    private void StopCoverAnimation()
    {
        _artAnimation?.Stop();
        _artAnimation = null;
        _animatedImage = null;
    }

    private void RefreshCoverMotion()
    {
        if (!_ready || _closed || !MotionAllowed || _accessibility.HighContrast ||
            CompactPlayer.Visibility == Visibility.Visible)
        {
            StopCoverAnimation();
            return;
        }
        Image? target = _sheetOpen ? Cover :
            _page == "home" && AssistantResultPanel.Visibility == Visibility.Visible ? AlbumPreview :
            _page == "playlists" && PlaylistArtFrame.Visibility == Visibility.Visible ? PlaylistArt : null;
        if (target == _animatedImage && _artAnimation != null) return;
        StopCoverAnimation();
        if (target?.Source is not BitmapImage image || !_art.ContainsValue(image)) return;
        _animatedImage = target;
        var scale = new ScaleTransform();
        target.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
        target.RenderTransform = scale;
        var story = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
        foreach (string property in new[] { "ScaleX", "ScaleY" })
        {
            var zoom = new DoubleAnimation { From = 1, To = 1.075, Duration = new Duration(TimeSpan.FromSeconds(7)),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Storyboard.SetTarget(zoom, scale);
            Storyboard.SetTargetProperty(zoom, property);
            story.Children.Add(zoom);
        }
        _artAnimation = story;
        story.Begin();
    }
}

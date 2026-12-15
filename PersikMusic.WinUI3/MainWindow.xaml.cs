using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PersikMusic.Core;
using PersikMusic.Core.Audio;
using PersikMusic.Core.Networking;
using PersikMusic.Models;
using PersikMusic.Services;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettingsService.Load();
    private readonly BackendApiClient _profiles = BackendApiClient.Instance;
    private readonly AiPlaylistService _recommendations = new();
    private readonly WindowsSmtcService _mediaControls = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly CancellationTokenSource _lifetime = new();
    private PersikMusicService? _audio;
    private TeamCloudClient? _teamCloud;
    private bool _teamCloudConfigInvalid;
    private User? _user;
    private CancellationTokenSource? _playRequest;
    private List<SongItem> _queue = [];
    private string? _playNextTrackId;
    private SongItem? _current;
    private SongItem? _pending;
    private bool _ready;
    private bool _closed;
    private bool _updatingProgress;
    private bool _lastPlaying;
    private int _timelineTick;
    private readonly IReadOnlyList<string> _launchFiles;

    public MainWindow(IReadOnlyList<string>? launchFiles = null)
    {
        _launchFiles = launchFiles ?? [];
        InitializeComponent();
        HomeCloudFolders.ItemsSource = CloudFolders.Listed;
        PlayerTasks.Attach(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(WindowTitleBar);
        AppWindow.Changed += (window, change) =>
        {
            if (_closed || !change.DidPresenterChange) return;
            bool mini = window.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
            if (mini) SetSheet(false, false);
            Navigation.Visibility = PlayerBar.Visibility = ShowWhen(!mini);
            CompactPlayer.Visibility = ShowWhen(mini);
            UpdateMeterState();
            RefreshCoverMotion();
            if (mini) AnimateEntry(CompactPlayer);
        };

        _settings.HiddenRecommendations ??= new();
        InitializeListeningOptions();
        _settings.LocalTrackPaths ??= [];
        _settings.GuestFavorites ??= [];
        _settings.RecentTrackIds ??= [];
        _settings.ResumePositions ??= new(StringComparer.OrdinalIgnoreCase);
        VolumeSlider.Value = float.IsFinite(_settings.DefaultVolume)
            ? Math.Clamp(_settings.DefaultVolume, 0, 1) * 100
            : 70;
        RememberToggle.IsOn = _settings.RememberPosition;
        UpdateMuteButton();
        ShuffleButton.IsChecked = _settings.Shuffle;
        RepeatButton.IsChecked = _settings.RepeatOne;
        MediaKeysToggle.IsOn = _settings.EnableSmtc;
        RadioToggle.IsOn = _settings.ContinueRadio;
        SmoothToggle.IsOn = _settings.SmoothTransitions;
        ExclusiveToggle.IsOn = _settings.ExclusiveAudioMode;
        ThemePicker.SelectedItem = ThemePicker.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, _settings.Theme)) ?? ThemePicker.Items[0];
        PresetPicker.SelectedItem = PresetPicker.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, _settings.DspPreset)) ?? PresetPicker.Items[0];
        _settings.DspPreset = (PresetPicker.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
        Closed += OnClosed;
        Root.Loaded += StartAsync;
        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            UpdateTrackList();
        };
        _seekDelay.Tick += (_, _) =>
        {
            _seekDelay.Stop();
            if (!_closed && _pending == null) _audio?.Seek(SeekSlider.Value);
            UpdatePlayer();
        };
        _meter.Tick += MeterTick;
        _timer.Tick += async (_, _) =>
        {
            SamplePlayback();
            CheckSleepTimer();
            if (_pending != null || _audio?.IsPlaying() == true || _lastPlaying)
                UpdatePlayer();
            PrepareDj();
            if (ShouldBlendNext()) await MoveAsync(1, ended: true);
        };
        _ready = true;
        ApplyTheme();
        Navigation.SelectedItem = HomeItem;
        UpdatePlayer();
    }

    private async void StartAsync(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= StartAsync;
        RefreshModelState();
        foreach (string path in _settings.LocalTrackPaths)
            AddLocalFile(path);
        UpdateFolders();

        _profiles.SetAccessToken(SessionService.LoadSession()?.AccessToken);
        _user = await _profiles.GetCurrentUserAsync();
        await RefreshProfileAsync();
        UpdateTrackList();

        try
        {
            _teamCloud = TeamCloudClient.FromEnvironment();
            CloudAccountButton.Visibility = ShowWhen(_teamCloud != null);
        }
        catch (InvalidOperationException ex)
        {
            _teamCloudConfigInvalid = true;
            ShowNotice(ex.Message, InfoBarSeverity.Error);
        }

        try
        {
            try
            {
                _audio = new PersikMusicService(enableDirectStorage: _teamCloud == null && !_teamCloudConfigInvalid);
            }
            catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
            {
                _audio = new PersikMusicService(enableDirectStorage: false);
                ShowError("Проверьте настройки S3. Локальные файлы доступны.", ex);
            }
            _audio.FadeSeconds = _settings.FadeSeconds;
            _audio.SmoothTransitions = _settings.SmoothTransitions;
            _audio.TrackEnded += OnTrackEnded;
            _audio.PlaybackError += OnPlaybackError;
            _audio.SetVolume((float)(VolumeSlider.Value / 100));
            _audio.SetOutputDevice(_settings.AudioDeviceId, _settings.ExclusiveAudioMode);
            _audio.ApplyDspPreset((PresetPicker.SelectedItem as ComboBoxItem)?.Tag as string ?? "off");
            ConnectMediaControls();
            _timer.Start();
        }
        catch (Exception ex)
        {
            ShowError("Не удалось инициализировать аудиодвижок.", ex);
        }

        if (_launchFiles.Count > 0)
        {
            var launchTracks = new List<SongItem>();
            foreach (string path in _launchFiles)
            {
                if (Path.IsPathFullyQualified(path))
                {
                    AddLocalFile(path);
                    var track = _localTracks.Find(item => IdComparer.Equals(item.Id, new Uri(path).AbsoluteUri));
                    if (track != null)
                        launchTracks.Add(track);
                }
            }
            if (launchTracks.Count > 0)
            {
                UpdateFolders();
                Navigation.SelectedItem = LibraryItem;
                await PlayAsync(launchTracks[0], launchTracks, restorePosition: true);
                if (_closed) return;
            }
        }
        Windows.Media.Devices.MediaDevice.DefaultAudioRenderDeviceChanged += DefaultOutputChanged;
        await RefreshOutputsAsync();
        if (_closed) return;

        if (_audio?.HasDirectStorage == true)
            await LoadCloudAsync();
        if (!_closed && _launchFiles.Count == 1 && PlayerTasks.CommandIndex(_launchFiles[0]) >= 0)
            await StartOrResumeAsync();
    }

    internal void PlayerCommand(int command)
    {
        if (_closed || !_ready || _pending != null || _audio == null) return;
        if (command == 1) PlayClicked(this, new RoutedEventArgs());
        else if (command == 0) PreviousClicked(this, new RoutedEventArgs());
        else if (command == 2) NextClicked(this, new RoutedEventArgs());
    }

    private async Task PlayAsync(SongItem track, IReadOnlyList<SongItem>? queue = null, bool restorePosition = false, bool completed = false)
    {
        if (_audio is not { } audio || _closed)
            return;

        _seekDelay.Stop();
        if (!completed) SavePosition();
        SamplePlayback();
        if (queue != null)
        {
            if (!ReferenceEquals(queue, _queue))
            {
                _previousQueue = null;
                UndoClearButton.Visibility = Visibility.Collapsed;
            }
            _queue = [.. queue];
            _playNextTrackId = null;
        }
        _playRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _playRequest = request;
        var token = request.Token;
        ResetDj();
        _pending = track;
        ClearArtwork();
        UpdatePlayer();

        try
        {
            if (_localPaths.TryGetValue(track.Id, out string? path))
                await Task.Run(() => audio.PlayFileAsync(path, token), token);
            else if (_teamCloud is { } cloud)
                await Task.Run(() => audio.PlayAuthorizedStreamAsync(track.CloudPath, cloud.StreamUrlProvider(track.CloudPath), token), token);
            else
                await Task.Run(() => audio.PlayStream(track.CloudPath, token), token);

            if (token.IsCancellationRequested)
                return;

            _current = track;
            if (audio.TotalTime > TimeSpan.Zero) track.DurationFormatted = FormatTime(audio.TotalTime);
            UpdateHeadphoneDetails();
            ResetPlaybackSample();
            if (restorePosition && _settings.RememberPosition &&
                _settings.ResumePositions.TryGetValue(track.Id, out double seconds) &&
                seconds > 0 && seconds < audio.TotalTime.TotalSeconds - 2)
                audio.Seek(seconds * 100 / audio.TotalTime.TotalSeconds);

            _settings.RecentTrackIds = _settings.RecentTrackIds.Prepend(track.Id)
                .Distinct(IdComparer).Take(100).ToList();
            AppSettingsService.Save(_settings);
            if (_page == "home")
                UpdateHome();
            if (_page == "queue")
                UpdateTrackList();
            _ = LoadArtworkAsync(track);
            _mediaControls.UpdateMetadata(track.Title, track.Artist);
            AnnounceTrack(track);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (UnauthorizedAccessException ex)
        {
            if (!token.IsCancellationRequested)
            {
                _current = null;
                ClearArtwork();
                ShowNotice(ex.Message, InfoBarSeverity.Warning);
                UpdateCloudAccount();
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                _current = null;
                ClearArtwork();
                ShowError("Не удалось воспроизвести трек.", ex);
            }
        }
        finally
        {
            if (ReferenceEquals(_playRequest, request))
            {
                _playRequest = null;
                _pending = null;
                if (!_closed)
                    UpdatePlayer();
            }
        }
    }

    private async Task MoveAsync(int step, bool ended = false)
    {
        var anchor = _pending ?? _current;
        if (_closed || anchor == null || _queue.Count == 0)
            return;

        if (ended)
            _settings.ResumePositions.Remove(anchor.Id);

        if (ended && _sleepAtEnd)
        {
            SleepPicker.SelectedIndex = 0;
            UpdatePlayer();
            return;
        }
        if (ended && _settings.RepeatOne)
        {
            await PlayAsync(anchor);
            return;
        }

        int index = _queue.FindIndex(track => IdComparer.Equals(track.Id, anchor.Id));
        if (index < 0)
        {
            await PlayAsync(step < 0 ? _queue[^1] : _queue[0]);
            return;
        }
        int next = index + step;
        int requested = step > 0 && _playNextTrackId != null
            ? _queue.FindIndex(track => IdComparer.Equals(track.Id, _playNextTrackId))
            : -1;
        if (requested >= 0)
        {
            next = requested;
            _playNextTrackId = null;
        }
        else if (step > 0 && _settings.Shuffle && _queue.Count > 1)
            next = (index + Random.Shared.Next(1, _queue.Count)) % _queue.Count;

        if (ended && next >= _queue.Count && (_settings.ContinueRadio || _settings.DjEnabled))
        {
            var additions = _settings.DjEnabled ? DjTracks(anchor) : _recommendations.ContinueQueue(anchor, Catalog, _queue, HiddenIds);
            _queue.AddRange(additions);
            if (_page == "queue" && additions.Count > 0) UpdateTrackList();
        }

        if (ended && next >= _queue.Count)
        {
            UpdatePlayer();
            return;
        }

        await PlayAsync(_queue[(next + _queue.Count) % _queue.Count], completed: ended);
    }

    private async Task StartOrResumeAsync()
    {
        if (_pending != null || _audio == null)
            return;

        if (_audio.IsPlaying()) return;
        if (_current != null && _audio.IsPaused)
            _audio.Resume();
        else if (_current != null)
            await PlayAsync(_current);
        else
        {
            var available = _queue.Count > 0 ? _queue : _visibleTracks.Count > 0 ? _visibleTracks : Catalog.ToList();
            if (available.FirstOrDefault() is { } first)
                await PlayAsync(first, available, restorePosition: true);
        }
        UpdatePlayer();
    }

    private async void PlayClicked(object sender, RoutedEventArgs args)
    {
        if (_audio?.IsPlaying() == true)
        {
            SamplePlayback();
            _audio.Pause();
            SavePosition();
            UpdatePlayer();
        }
        else
            await StartOrResumeAsync();
    }

    private async void PreviousClicked(object sender, RoutedEventArgs args) => await MoveAsync(-1);
    private async void NextClicked(object sender, RoutedEventArgs args) => await MoveAsync(1);

    private async Task StopAndClearPlaybackAsync()
    {
        if (_audio is not { } audio)
            return;
        SamplePlayback();
        _playRequest?.Cancel();
        _current = null;
        ClearArtwork();
        await Task.Run(audio.Stop);
        if (!_closed)
            UpdatePlayer();
    }

    private void OnTrackEnded(object? sender, EventArgs args)
    {
        var ended = _current;
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (!_closed && _pending == null && ReferenceEquals(ended, _current) && _audio?.IsPlaying() == false)
                await MoveAsync(1, ended: true);
        });
    }

    private void OnPlaybackError(object? sender, Exception ex) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_closed && _pending == null && _current != null)
            ShowError("Ошибка аудиодвижка.", ex);
    });

    private void ConnectMediaControls()
    {
        _mediaControls.PlayRequested += async () => await StartOrResumeAsync();
        _mediaControls.PauseRequested += () => { if (!_closed) { _audio?.Pause(); UpdatePlayer(); } };
        _mediaControls.StopRequested += async () =>
        {
            if (_closed || _audio is not { } audio)
                return;
            SavePosition();
            SamplePlayback();
            _playRequest?.Cancel();
            await Task.Run(audio.Stop);
            if (!_closed)
                UpdatePlayer();
        };
        _mediaControls.NextRequested += async () => await MoveAsync(1);
        _mediaControls.PreviousRequested += async () => await MoveAsync(-1);
        _mediaControls.SeekRequested += position =>
        {
            if (!_closed && _audio is { } audio && audio.TotalTime > TimeSpan.Zero)
                audio.Seek(position.TotalSeconds * 100 / audio.TotalTime.TotalSeconds);
        };

        if (_settings.EnableSmtc)
            EnableMediaControls();
    }

    private void EnableMediaControls()
    {
        _mediaControls.Initialize(WinRT.Interop.WindowNative.GetWindowHandle(this),
            action => DispatcherQueue.TryEnqueue(() => { if (!_closed) action(); }));
        if (_current is { } track)
            _mediaControls.UpdateMetadata(track.Title, track.Artist);
    }

    private void ToggleMiniPlayer(object sender, RoutedEventArgs args)
    {
        try
        {
            AppWindow.SetPresenter(AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay
                ? AppWindowPresenterKind.Default : AppWindowPresenterKind.CompactOverlay);
        }
        catch (Exception ex)
        {
            ShowError("Windows не удалось переключить режим окна.", ex);
        }
    }

    private void UpdatePlayer()
    {
        var track = _pending ?? _current;
        bool readyToPlay = _current != null && _pending == null;
        bool playing = readyToPlay && _audio?.IsPlaying() == true;
        TimeSpan position = readyToPlay ? _audio?.CurrentTime ?? TimeSpan.Zero : TimeSpan.Zero;
        TimeSpan duration = readyToPlay ? _audio?.TotalTime ?? TimeSpan.Zero : TimeSpan.Zero;
        if (_sheetOpen) RefreshSheet(track);
        NowTitle.Text = track?.Title ?? "Выберите трек";
        NowArtist.Text = track?.Artist ?? string.Empty;
        PlayerLabel.Text = _pending != null ? $"Загрузка · {track?.Title}" : track?.Title ?? "Ничего не играет";
        Format.Text = track != null && _pending == null ? _audio?.StreamQualityBadge ?? string.Empty : string.Empty;
        if (playing != _lastPlaying)
        {
            _lastPlaying = playing;
            UpdateMeterState();
            PlayIcon.Symbol = playing ? Symbol.Pause : Symbol.Play;
            string playLabel = playing ? "Приостановить" : "Воспроизвести";
            AutomationProperties.SetName(PlayButton, playLabel);
            AutomationProperties.SetName(MiniPlayButton, playLabel);
            ToolTipService.SetToolTip(PlayButton, playLabel);
        }
        PlayButton.IsEnabled = _pending == null && (_current != null || Catalog.Any());
        SeekSlider.IsEnabled = duration > TimeSpan.Zero;
        _updatingProgress = true;
        if (!_seekDelay.IsEnabled) SeekSlider.Value = duration > TimeSpan.Zero ? Math.Clamp(position.TotalSeconds * 100 / duration.TotalSeconds, 0, 100) : 0;
        _updatingProgress = false;
        Elapsed.Text = FormatTime(position);
        Duration.Text = FormatTime(duration);
        if (duration > TimeSpan.Zero && position < duration)
            _mediaControls.SetPlaybackStatus(playing);
        else
            _mediaControls.SetStopped();
        if (++_timelineTick % 2 == 0)
            _mediaControls.UpdateTimeline(position, duration);
    }

    private static string FormatTime(TimeSpan value) =>
        value.TotalHours >= 1 ? value.ToString(@"h\:mm\:ss") : value.ToString(@"m\:ss");

    private void SeekChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_ready && !_updatingProgress && _pending == null)
        {
            _seekDelay.Stop();
            _seekDelay.Start();
        }
    }

    private void VolumeChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!_ready)
            return;

        UpdateMuteButton();
        _settings.DefaultVolume = (float)(args.NewValue / 100);
        _audio?.SetVolume(_settings.DefaultVolume);
    }

    private void ModeChanged(object sender, RoutedEventArgs args)
    {
        _settings.Shuffle = ShuffleButton.IsChecked == true;
        _settings.RepeatOne = RepeatButton.IsChecked == true;
        if (_sheetOpen) RefreshSheet(_pending ?? _current);
        AppSettingsService.Save(_settings);
    }

    private void SavePosition()
    {
        if (!_settings.RememberPosition || _current == null || _pending != null || _audio?.HasAudioLoaded() != true)
            return;

        double position = _audio.CurrentTime.TotalSeconds;
        if (position > 1 && position < _audio.TotalTime.TotalSeconds - 2)
            _settings.ResumePositions[_current.Id] = position;
        else
            _settings.ResumePositions.Remove(_current.Id);
    }

    private void ShowError(string message, Exception ex)
    {
        System.Diagnostics.Trace.TraceError("{0} ({1}, 0x{2:X8})", message, ex.GetType().Name, ex.HResult);
        ShowNotice(message, InfoBarSeverity.Error);
    }

    private void ShowNotice(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        Notice.Severity = severity;
        Notice.Message = message;
        Notice.IsOpen = true;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        PlayerTasks.Detach();
        Windows.Media.Devices.MediaDevice.DefaultAudioRenderDeviceChanged -= DefaultOutputChanged;
        _timer.Stop();
        _fadeSave.Stop();
        StopCoverAnimation();
        ResetDj();
        _sheetAnimation?.Stop();
        _meter.Stop();
        _searchDelay.Stop();
        _seekDelay.Stop();
        SamplePlayback();
        _listening.Save();
        SavePosition();
        AppSettingsService.Save(_settings);
        _lifetime.Cancel();
        _mediaControls.Dispose();
        _audio?.Dispose();
        _lifetime.Dispose();
    }
}

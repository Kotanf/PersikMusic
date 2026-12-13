#pragma warning disable CA1416

using PersikMusic.Core;
using PersikMusic.Core.Audio;
using PersikMusic.Core.Networking;
using PersikMusic.Core.Notifications;
using PersikMusic.Dialogs;
using PersikMusic.Models;
using PersikMusic.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Controls;

using TextBlock = System.Windows.Controls.TextBlock;
using MenuItem = System.Windows.Controls.MenuItem;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace PersikMusic
{
    [SupportedOSPlatform("windows")]
    public partial class MainWindow : FluentWindow
    {
        private readonly PersikMusicService _audioService = App.MusicService;
        private readonly BackendApiClient _dbService = BackendApiClient.Instance;
        private readonly AntiNeighborMode _antiNeighbor;
        private readonly AiPlaylistService _aiPlaylistService = new();

        private User? _currentUser;
        private List<SongItem> _catalogCache = new();
        private List<SongItem> _allSongs = new();
        private List<SongItem> _currentSongs = new();
        private List<SongItem> _currentPlaylistSongs = new();
        private List<SongItem> _waveQueue = new();
        private List<SongItem> _queue = new();
        private List<Playlist> _userPlaylists = new();
        private List<AiPlaylist> _aiPlaylists = new();
        private List<PersonalCollection> _personalCollections = new();
        private Playlist? _activePlaylist;
        private int _currentIndex = -1;

        private bool _isDraggingTimeline;
        private bool _isLoadingFolder;
        private bool _isTrackChanging;
        private CancellationTokenSource? _trackChangeCts;
        private string _activeWaveMood = "all";

        // Спектроанализатор
        private readonly float[] _spectrumHeights = new float[8];

        // Таймер сна
        private readonly DispatcherTimer _sleepCountdownTimer = new();
        private TimeSpan _sleepTimeRemaining = TimeSpan.Zero;
        private bool _sleepAtEndOfTrack;

        // Компактный режим Mini-Player
        private bool _isMiniPlayer;
        private double _prevWidth = 1320;
        private double _prevHeight = 860;
        private double _prevLeft = 100;
        private double _prevTop = 100;
        private WindowState _prevWindowState = WindowState.Normal;

        private readonly DispatcherTimer _progressTimer = new();
        private CancellationTokenSource? _searchDebounce;
        private readonly Random _random = new();
        private readonly YandexAiAnalyzer _aiAnalyzer = new();
        private AppSettings _settings = new();
        private DateTime _lastPositionSaveUtc;

        private readonly WindowsSmtcService _smtc = new();
        private bool _isMuted;
        private float _lastNonZeroVolume = 0.7f;
        private string? _activeDrawer;
        private bool _isSidebarCollapsed;
        private string _activePivotTab = "Songs";
        private int _sortMode = 0;
        private ImageSource? _taskbarPlayIcon;
        private ImageSource? _taskbarPauseIcon;
        private ImageSource? _taskbarPrevIcon;
        private ImageSource? _taskbarNextIcon;
        private FrameworkElement? _currentView;

        public AppSettings Settings => _settings;

        public MainWindow()
        {
            InitializeComponent();
            Wpf.Ui.Appearance.SystemThemeWatcher.Watch(this);
            InitTaskbarThumbnailButtons();

            _antiNeighbor = new AntiNeighborMode(_audioService);
            _antiNeighbor.ModeChanged += OnAntiNeighborModeChanged;

            _audioService.TrackEnded += (s, e) => Dispatcher.InvokeAsync(() =>
            {
                if (_sleepAtEndOfTrack)
                {
                    CancelSleepTimer();
                    _audioService.Pause();
                    PlayPauseIcon.Text = "▶";
                    UpdateTaskbarPlaybackState(false);
                    _smtc.SetPlaybackStatus(false);
                    return;
                }
                Next_Click(this, new RoutedEventArgs());
            });

            _audioService.AudioFormatChanged += (s, e) => Dispatcher.InvokeAsync(UpdateFormatBadge);

            _smtc.Initialize(new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle(),
                action => Dispatcher.BeginInvoke(action));
            _smtc.PlayRequested += () => Dispatcher.InvokeAsync(() => { if (!_audioService.IsPlaying()) PlayPause_Click(this, new RoutedEventArgs()); });
            _smtc.PauseRequested += () => Dispatcher.InvokeAsync(() => { if (_audioService.IsPlaying()) PlayPause_Click(this, new RoutedEventArgs()); });
            _smtc.NextRequested += () => Dispatcher.InvokeAsync(() => Next_Click(this, new RoutedEventArgs()));
            _smtc.PreviousRequested += () => Dispatcher.InvokeAsync(() => Prev_Click(this, new RoutedEventArgs()));

            _settings = AppSettingsService.Load();
            VolumeSlider.Value = _settings.DefaultVolume;
            _audioService.SetVolume(_settings.DefaultVolume);
            _audioService.SetOutputDevice(_settings.AudioDeviceId, _settings.ExclusiveAudioMode);
            ShuffleBtn.Opacity = _settings.Shuffle ? 1.0 : 0.55;
            RepeatBtn.Opacity = _settings.RepeatOne ? 1.0 : 0.55;
            if (!string.IsNullOrWhiteSpace(_settings.DspPreset))
            {
                _audioService.ApplyDspPreset(_settings.DspPreset);
            }
            else
            {
                string? rec = PersikMusicService.DetectRecommendedPreset(_audioService.SelectedDeviceName);
                if (rec != null)
                {
                    _audioService.ApplyDspPreset(rec);
                    _settings.DspPreset = rec;
                }
            }
            UpdateDspBadgeUI();

            // Таймер сна
            _sleepCountdownTimer.Interval = TimeSpan.FromSeconds(1);
            _sleepCountdownTimer.Tick += SleepCountdownTimer_Tick;

            // UI прогресс и спектроанализатор (50 мс для плавной анимации 20 fps)
            _progressTimer.Interval = TimeSpan.FromMilliseconds(50);
            _progressTimer.Tick += (s, e) => UpdateUIProgress();
            _progressTimer.Start();

            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_currentUser == null)
                {
                    ShowError("Пользователь не найден. Войдите снова.");
                    PerformLogout();
                    return;
                }

                HomeGreetingText.Text = GetTimeGreeting();

                var songs = await _audioService.GetSongsFromFolder(null);

                _catalogCache = songs;
                _allSongs = songs;
                ApplyFavoriteFlags(_catalogCache);
                UpdateFavoritesCountBadge();

                // Генерация ИИ-плейлистов и полок
                BuildAiPlaylists();
                BuildPersonalCollections();

                AiPlaylistsCardsView.ItemsSource = _aiPlaylists;
                PersonalCollectionsView.ItemsSource = _personalCollections;

                await RefreshPlaylistsAsync();
                RefreshDynamicFolders();

                ShowHomePage();
            }
            catch (Exception ex)
            {
                ShowError($"Ошибка инициализации библиотеки: {ex.Message}");
            }
        }

        private string GetTimeGreeting()
        {
            var hour = DateTime.Now.Hour;
            string prefix = hour switch
            {
                >= 5 and < 12 => "Доброе утро",
                >= 12 and < 18 => "Добрый день",
                >= 18 and < 23 => "Добрый вечер",
                _ => "Доброй ночи"
            };

            return _currentUser != null && !string.IsNullOrWhiteSpace(_currentUser.Username)
                ? $"{prefix}, {_currentUser.Username}"
                : prefix;
        }

        public void SetUser(User user)
        {
            _currentUser = user;
            AccountNameText.Text = user.Username;
            AccountInitialText.Text = string.IsNullOrEmpty(user.Username)
                ? "?"
                : user.Username[0].ToString().ToUpper();
            HomeGreetingText.Text = GetTimeGreeting();
            UpdateFavoritesCountBadge();
        }

        private void UpdateFavoritesCountBadge()
        {
            if (FavoritesCountBadge != null)
            {
                int count = _currentUser?.FavoriteDriveIds.Count ?? 0;
                FavoritesCountBadge.Text = count.ToString();
            }
        }

        private void BuildAiPlaylists()
        {
            _aiPlaylists = _aiPlaylistService.GenerateAiPlaylists(_allSongs);
        }

        private void BuildPersonalCollections()
        {
            var recentOrder = _settings.RecentTrackIds
                .Select((id, index) => (id, index))
                .ToDictionary(x => x.id, x => x.index);

            var recent = _catalogCache
                .Where(song => recentOrder.ContainsKey(song.Id))
                .OrderBy(song => recentOrder[song.Id])
                .Take(12)
                .ToList();

            var recentArtists = recent
                .GroupBy(song => song.Artist, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

            var favorites = _catalogCache
                .Where(song => song.IsFavorite)
                .OrderBy(song => recentOrder.TryGetValue(song.Id, out var index) ? index : int.MaxValue)
                .Take(12)
                .ToList();

            var favoriteArtists = favorites
                .GroupBy(song => song.Artist, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var recommendations = _catalogCache
                .Where(song => !recentOrder.ContainsKey(song.Id))
                .Select(song => new
                {
                    Song = song,
                    Score = (favoriteArtists.Contains(song.Artist) ? 100 : 0)
                        + (song.IsFavorite ? 40 : 0)
                        + (recentArtists.TryGetValue(song.Artist, out var artistCount) ? artistCount * 15 : 0)
                })
                .OrderByDescending(item => item.Score)
                .ThenBy(item => item.Song.Artist, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Song.Title, StringComparer.OrdinalIgnoreCase)
                .Select(item => item.Song)
                .GroupBy(song => song.Artist, StringComparer.OrdinalIgnoreCase)
                .SelectMany(group => group.Take(3))
                .Take(16)
                .ToList();

            if (recommendations.Count < 8)
            {
                recommendations = _catalogCache
                    .OrderByDescending(song => song.IsFavorite)
                    .ThenBy(song => recentOrder.TryGetValue(song.Id, out var index) ? index : int.MaxValue)
                    .Take(16)
                    .ToList();
            }

            var collections = new List<PersonalCollection>();

            if (recent.Count > 0)
            {
                collections.Add(new PersonalCollection
                {
                    Title = "Недавно прослушано",
                    Subtitle = "Продолжи воспроизведение с того места, где остановился",
                    Accent = "#49336B",
                    Songs = recent
                });
            }

            if (favorites.Count > 0)
            {
                collections.Add(new PersonalCollection
                {
                    Title = "Твои любимые треки",
                    Subtitle = "Музыка с отметкой «Нравится»",
                    Accent = "#1A4E38",
                    Songs = favorites
                });
            }

            if (recommendations.Count > 0)
            {
                collections.Add(new PersonalCollection
                {
                    Title = "Рекомендовано для тебя",
                    Subtitle = "На основе твоих любимых артистов и жанров",
                    Accent = "#245449",
                    Songs = recommendations
                });
            }

            var freshTracks = _catalogCache
                .Where(song => !recentOrder.ContainsKey(song.Id) && !favorites.Contains(song))
                .OrderBy(song => song.Artist, StringComparer.OrdinalIgnoreCase)
                .ThenBy(song => song.Title, StringComparer.OrdinalIgnoreCase)
                .Take(16)
                .ToList();

            if (freshTracks.Count > 0)
            {
                collections.Add(new PersonalCollection
                {
                    Title = "Открой новое в каталоге",
                    Subtitle = "Свежие треки студийного качества из Persik Cloud",
                    Accent = "#5A4525",
                    Songs = freshTracks
                });
            }

            _personalCollections = collections;
        }

        private void RefreshHomeCollections()
        {
            BuildPersonalCollections();
            PersonalCollectionsView.ItemsSource = null;
            PersonalCollectionsView.ItemsSource = _personalCollections;
            UpdateFavoritesCountBadge();
        }

        // ══════════════════════════════════════════════════════════════════════════
        // НАВИГАЦИЯ: HOME / MY MUSIC / DEDICATED PLAYLIST / MY WAVE / NOW PLAYING
        // ══════════════════════════════════════════════════════════════════════════

        private FrameworkElement? _previousView;

        private void ShowViewWithAnimation(FrameworkElement? activeView)
        {
            if (activeView == null) return;
            if (activeView == _currentView && activeView.Visibility == Visibility.Visible) return;

            var oldView = _currentView;
            _currentView = activeView;

            if (activeView != PlaylistViewContainer && activeView != NowPlayingViewContainer && activeView != MyWaveViewContainer)
            {
                _previousView = activeView;
            }

            var allViews = new FrameworkElement?[]
            {
                HomeViewContainer,
                MyMusicViewContainer,
                NowPlayingViewContainer,
                PlaylistViewContainer,
                MyWaveViewContainer
            };

            // Плавное угасание старого представления без резких скачков
            if (oldView != null && oldView != activeView && oldView.Visibility == Visibility.Visible)
            {
                AnimatePageOut(oldView, () =>
                {
                    oldView.Visibility = Visibility.Collapsed;
                });
            }

            foreach (var v in allViews)
            {
                if (v != null && v != activeView && v != oldView)
                {
                    v.Visibility = Visibility.Collapsed;
                }
            }

            activeView.Visibility = Visibility.Visible;
            AnimatePageIn(activeView);
        }

        private static void AnimatePageOut(FrameworkElement element, Action onCompleted)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation
            {
                From = element.Opacity,
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(130),
                EasingFunction = ease
            };

            fade.Completed += (_, _) =>
            {
                element.Opacity = 1.0;
                onCompleted();
            };

            element.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private static void AnimatePageIn(FrameworkElement element)
        {
            if (element.RenderTransform is not TranslateTransform tt)
            {
                tt = new TranslateTransform();
                element.RenderTransform = tt;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            var fade = new DoubleAnimation
            {
                From = 0.0,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(240),
                EasingFunction = ease
            };

            var slide = new DoubleAnimation
            {
                From = 18.0,
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(240),
                EasingFunction = ease
            };

            element.BeginAnimation(UIElement.OpacityProperty, fade);
            tt.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        private void ShowHomePage()
        {
            _activePlaylist = null;
            if (DeletePlaylistBtn != null) DeletePlaylistBtn.Visibility = Visibility.Collapsed;
            ShowViewWithAnimation(HomeViewContainer);
            ClearSidebarSelection(NavHome);
            if (HomeGreetingText != null) HomeGreetingText.Text = GetTimeGreeting();
            RefreshHomeCollections();
        }

        private void ShowMyMusicPage()
        {
            _activePlaylist = null;
            if (DeletePlaylistBtn != null) DeletePlaylistBtn.Visibility = Visibility.Collapsed;
            ShowViewWithAnimation(MyMusicViewContainer);
            ClearSidebarSelection(NavMyMusic);
            SwitchMyMusicPivotTab(_activePivotTab);
        }

        private void NavMyMusic_Click(object sender, RoutedEventArgs e) => ShowMyMusicPage();

        private void ShowDedicatedPlaylistView(
            string title,
            string subtitle,
            List<SongItem> songs,
            string? coverUrl = null,
            Playlist? activeUserPlaylist = null)
        {
            ShowViewWithAnimation(PlaylistViewContainer);

            _activePlaylist = activeUserPlaylist;
            if (DeletePlaylistBtn != null)
            {
                DeletePlaylistBtn.Visibility = activeUserPlaylist != null ? Visibility.Visible : Visibility.Collapsed;
            }
            _currentPlaylistSongs = songs.ToList();

            for (int i = 0; i < _currentPlaylistSongs.Count; i++)
            {
                _currentPlaylistSongs[i].DisplayIndex = i + 1;
            }

            PlaylistHeroTitle.Text = title;
            PlaylistHeroDescription.Text = subtitle;
            PlaylistHeroStats.Text = $"Groove Music • {_currentPlaylistSongs.Count} треков • Студийный звук";

            if (!string.IsNullOrEmpty(coverUrl))
            {
                try
                {
                    PlaylistHeroImage.Source = new BitmapImage(new Uri(coverUrl));
                    PlaylistHeroIcon.Visibility = Visibility.Collapsed;
                }
                catch
                {
                    PlaylistHeroImage.Source = null;
                    PlaylistHeroIcon.Visibility = Visibility.Visible;
                }
            }
            else
            {
                PlaylistHeroImage.Source = null;
                PlaylistHeroIcon.Visibility = Visibility.Visible;
            }

            PlaylistSearchBox.Text = string.Empty;
            PlaylistTracksListBox.ItemsSource = _currentPlaylistSongs;
        }

        private void ShowWaveView()
        {
            _activePlaylist = null;
            ShowViewWithAnimation(MyWaveViewContainer);
            ClearSidebarSelection(NavMyWave);
            GenerateWaveQueue();
        }

        private void ShowNowPlayingView()
        {
            ShowViewWithAnimation(NowPlayingViewContainer);
            ClearSidebarSelection(null);
            UpdateNowPlayingLargeUI();
        }

        private void BackToMyMusic_Click(object sender, RoutedEventArgs e)
        {
            if (_previousView == MyMusicViewContainer)
                ShowMyMusicPage();
            else
                ShowHomePage();
        }

        private void BottomCover_Click(object sender, MouseButtonEventArgs e) => ShowNowPlayingView();
        private void BottomCover_Click(object sender, RoutedEventArgs e) => ShowNowPlayingView();

        private void Hamburger_Click(object sender, RoutedEventArgs e)
        {
            _isSidebarCollapsed = !_isSidebarCollapsed;
            double targetWidth = _isSidebarCollapsed ? 52 : 240;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var anim = new DoubleAnimation
            {
                To = targetWidth,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = ease
            };

            if (_isSidebarCollapsed)
            {
                ToggleSidebarLabels(Visibility.Collapsed);
            }
            else
            {
                anim.Completed += (s, ev) => ToggleSidebarLabels(Visibility.Visible);
            }

            SidebarBorder.BeginAnimation(FrameworkElement.WidthProperty, anim);
        }

        private void ToggleSidebarLabels(Visibility v)
        {
            if (SidebarHeaderTitle != null) SidebarHeaderTitle.Visibility = v;
            if (SidebarHomeText != null) SidebarHomeText.Visibility = v;
            if (SidebarMyMusicText != null) SidebarMyMusicText.Visibility = v;
            if (SidebarMyWaveText != null) SidebarMyWaveText.Visibility = v;
            if (SidebarFavoritesText != null) SidebarFavoritesText.Visibility = v;
            if (FavoritesCountBadgeBorder != null) FavoritesCountBadgeBorder.Visibility = v;
            if (SidebarPlaylistsHeader != null) SidebarPlaylistsHeader.Visibility = v;
            if (CreatePlaylistBtn != null) CreatePlaylistBtn.Visibility = v;
            if (SidebarAiHeader != null) SidebarAiHeader.Visibility = v;
            if (SidebarS3Header != null) SidebarS3Header.Visibility = v;
            if (SidebarSettingsText != null) SidebarSettingsText.Visibility = v;
            if (SidebarAntiNeighborText != null) SidebarAntiNeighborText.Visibility = v;
            if (SidebarMediaScrollViewer != null) SidebarMediaScrollViewer.Visibility = v;
        }

        private void PivotTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is string tab)
            {
                SwitchMyMusicPivotTab(tab);
            }
        }

        private void SwitchMyMusicPivotTab(string tab)
        {
            _activePivotTab = tab;

            var inactiveBrush = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88));
            var activeBrush = Brushes.White;

            if (PivotSongsText != null) { PivotSongsText.Foreground = inactiveBrush; PivotSongsText.FontWeight = FontWeights.Normal; }
            if (PivotSongsUnderline != null) PivotSongsUnderline.Visibility = Visibility.Collapsed;

            if (PivotArtistsText != null) { PivotArtistsText.Foreground = inactiveBrush; PivotArtistsText.FontWeight = FontWeights.Normal; }
            if (PivotArtistsUnderline != null) PivotArtistsUnderline.Visibility = Visibility.Collapsed;

            if (PivotAlbumsText != null) { PivotAlbumsText.Foreground = inactiveBrush; PivotAlbumsText.FontWeight = FontWeights.Normal; }
            if (PivotAlbumsUnderline != null) PivotAlbumsUnderline.Visibility = Visibility.Collapsed;

            if (PivotPlaylistsText != null) { PivotPlaylistsText.Foreground = inactiveBrush; PivotPlaylistsText.FontWeight = FontWeights.Normal; }
            if (PivotPlaylistsUnderline != null) PivotPlaylistsUnderline.Visibility = Visibility.Collapsed;

            if (SongsViewContainer != null) SongsViewContainer.Visibility = Visibility.Collapsed;
            if (ArtistsViewContainer != null) ArtistsViewContainer.Visibility = Visibility.Collapsed;
            if (AlbumsViewContainer != null) AlbumsViewContainer.Visibility = Visibility.Collapsed;
            if (PlaylistsViewContainer != null) PlaylistsViewContainer.Visibility = Visibility.Collapsed;

            switch (tab)
            {
                case "Songs":
                    if (PivotSongsText != null) { PivotSongsText.Foreground = activeBrush; PivotSongsText.FontWeight = FontWeights.SemiBold; }
                    if (PivotSongsUnderline != null) PivotSongsUnderline.Visibility = Visibility.Visible;
                    if (SongsViewContainer != null)
                    {
                        SongsViewContainer.Visibility = Visibility.Visible;
                        AnimatePageIn(SongsViewContainer);
                    }
                    if (SongsListBox != null) SongsListBox.ItemsSource = _allSongs;
                    break;

                case "Artists":
                    if (PivotArtistsText != null) { PivotArtistsText.Foreground = activeBrush; PivotArtistsText.FontWeight = FontWeights.SemiBold; }
                    if (PivotArtistsUnderline != null) PivotArtistsUnderline.Visibility = Visibility.Visible;
                    if (ArtistsViewContainer != null)
                    {
                        ArtistsViewContainer.Visibility = Visibility.Visible;
                        AnimatePageIn(ArtistsViewContainer);
                    }
                    PopulateArtistsTab();
                    break;

                case "Albums":
                    if (PivotAlbumsText != null) { PivotAlbumsText.Foreground = activeBrush; PivotAlbumsText.FontWeight = FontWeights.SemiBold; }
                    if (PivotAlbumsUnderline != null) PivotAlbumsUnderline.Visibility = Visibility.Visible;
                    if (AlbumsViewContainer != null)
                    {
                        AlbumsViewContainer.Visibility = Visibility.Visible;
                        AnimatePageIn(AlbumsViewContainer);
                    }
                    PopulateAlbumsTab();
                    break;

                case "Playlists":
                    if (PivotPlaylistsText != null) { PivotPlaylistsText.Foreground = activeBrush; PivotPlaylistsText.FontWeight = FontWeights.SemiBold; }
                    if (PivotPlaylistsUnderline != null) PivotPlaylistsUnderline.Visibility = Visibility.Visible;
                    if (PlaylistsViewContainer != null)
                    {
                        PlaylistsViewContainer.Visibility = Visibility.Visible;
                        AnimatePageIn(PlaylistsViewContainer);
                    }
                    PopulatePlaylistsTab();
                    break;
            }
        }

        private void PopulateArtistsTab()
        {
            var groups = _allSongs
                .GroupBy(s => string.IsNullOrWhiteSpace(s.Artist) ? "Неизвестный исполнитель" : s.Artist)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ArtistGroupItem
                {
                    Name = g.Key,
                    TrackCount = g.Count(),
                    Songs = g.ToList(),
                    CoverUrl = g.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl
                })
                .ToList();

            ArtistsGridView.ItemsSource = groups;
        }

        private void PopulateAlbumsTab()
        {
            var groups = _allSongs
                .GroupBy(s => string.IsNullOrWhiteSpace(s.FolderName) || s.FolderName == "ALL"
                    ? (string.IsNullOrWhiteSpace(s.Artist) ? "Альбом" : s.Artist)
                    : s.FolderName)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new AlbumGroupItem
                {
                    Title = g.Key,
                    Artist = g.First().Artist,
                    TrackCount = g.Count(),
                    Songs = g.ToList(),
                    CoverUrl = g.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl,
                    QualityBadge = g.First().QualityBadge
                })
                .ToList();

            AlbumsGridView.ItemsSource = groups;
        }

        private void ArtistCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ArtistGroupItem artist)
            {
                ShowDedicatedPlaylistView(
                    artist.Name,
                    $"{artist.TrackCountFormatted} • Исполнитель в коллекции Groove Music",
                    artist.Songs,
                    artist.CoverUrl);
            }
        }

        private void AlbumCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is AlbumGroupItem album)
            {
                ShowDedicatedPlaylistView(
                    album.Title,
                    $"{album.Artist} • {album.TrackCountFormatted} • {album.QualityBadge}",
                    album.Songs,
                    album.CoverUrl);
            }
        }

        private async void PlayAlbumCard_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is AlbumGroupItem album && album.Songs.Count > 0)
            {
                _currentSongs = album.Songs.ToList();
                _queue = _currentSongs.ToList();
                await PlayAtIndex(0);
            }
        }

        private void PopulatePlaylistsTab()
        {
            if (AllPlaylistsGridView == null) return;

            var list = new List<PlaylistCardItem>();

            // 1. Избранное (❤)
            var favSongs = _allSongs.Where(s => s.IsFavorite).ToList();
            string? favCover = favSongs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl;
            if (string.IsNullOrEmpty(favCover))
            {
                favCover = AiCoverArtGenerator.GetOrCreateCover("fav-playlist", "ЛЮБИМОЕ", "2026", "✦ ИЗБРАННЫЕ ТРЕКИ", "ТВОЯ ПЕРСОНАЛЬНАЯ КОЛЛЕКЦИЯ", CoverTheme.FireCoral);
            }

            list.Add(new PlaylistCardItem
            {
                Title = "Любимые треки",
                Subtitle = $"{favSongs.Count} треков • Избранное",
                Songs = favSongs,
                CoverUrl = favCover
            });

            // 2. Пользовательские плейлисты
            var songMap = _catalogCache.ToDictionary(s => s.Id, s => s);
            foreach (var p in _userPlaylists.OrderBy(p => p.Name))
            {
                var pSongs = p.SongIds
                    .Select(id => songMap.TryGetValue(id, out var song) ? song : CreatePlaceholderSong(id))
                    .ToList();
                ApplyFavoriteFlags(pSongs);

                string? cover = pSongs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl;
                if (string.IsNullOrEmpty(cover))
                {
                    cover = AiCoverArtGenerator.GenerateCustomPlaylistCover(p.Name, $"{pSongs.Count} треков");
                }

                list.Add(new PlaylistCardItem
                {
                    Title = p.Name,
                    Subtitle = $"{pSongs.Count} треков • Плейлист",
                    Songs = pSongs,
                    UserPlaylist = p,
                    CoverUrl = cover
                });
            }

            // 3. ИИ-миксы
            foreach (var ai in _aiPlaylists)
            {
                list.Add(new PlaylistCardItem
                {
                    Title = ai.Title,
                    Subtitle = $"{ai.Songs.Count} треков • ИИ-Микс",
                    Songs = ai.Songs,
                    CoverUrl = ai.CoverUrl
                });
            }

            AllPlaylistsGridView.ItemsSource = list;
        }

        private void PlaylistCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is PlaylistCardItem item)
            {
                ShowDedicatedPlaylistView(
                    item.Title,
                    item.Subtitle,
                    item.Songs,
                    item.CoverUrl,
                    item.UserPlaylist);
            }
        }

        private async void PlayPlaylistCard_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is PlaylistCardItem item && item.Songs.Count > 0)
            {
                _currentSongs = item.Songs.ToList();
                _queue = _currentSongs.ToList();
                await PlayAtIndex(0);
            }
        }

        private void SortToggle_Click(object sender, RoutedEventArgs e)
        {
            _sortMode = (_sortMode + 1) % 3;
            switch (_sortMode)
            {
                case 0:
                    SortToggleText.Text = "По названию";
                    ApplySort(s => s.Title);
                    break;
                case 1:
                    SortToggleText.Text = "По исполнителю";
                    ApplySort(s => s.Artist);
                    break;
                case 2:
                    SortToggleText.Text = "По времени";
                    ApplySort(s => s.DurationFormatted);
                    break;
            }
        }

        private void ApplySort(Func<SongItem, string> keySelector)
        {
            var target = (PlaylistViewContainer != null && PlaylistViewContainer.Visibility == Visibility.Visible)
                ? PlaylistTracksListBox
                : SongsListBox;

            if (target?.ItemsSource is IEnumerable<SongItem> items)
            {
                var sorted = items.OrderBy(keySelector, StringComparer.OrdinalIgnoreCase).ToList();
                for (int i = 0; i < sorted.Count; i++) sorted[i].DisplayIndex = i + 1;
                target.ItemsSource = null;
                target.ItemsSource = sorted;
            }
        }

        private void GrooveFilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (SongsListBox == null) return;
            string q = GrooveFilterBox.Text.Trim();
            if (string.IsNullOrEmpty(q))
            {
                SongsListBox.ItemsSource = _allSongs;
            }
            else
            {
                var filtered = _allSongs.Where(s =>
                    s.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    s.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (s.FolderName != null && s.FolderName.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
                SongsListBox.ItemsSource = filtered;
            }
        }

        private void UpdateNowPlayingLargeUI()
        {
            if (_currentIndex >= 0 && _currentIndex < _currentSongs.Count)
            {
                var cur = _currentSongs[_currentIndex];
                NowPlayingLargeTitle.Text = cur.Title;
                NowPlayingLargeArtist.Text = cur.Artist;
                NowPlayingLargeBadge.Text = _audioService.StreamQualityBadge;
                if (!string.IsNullOrEmpty(cur.CoverUrl))
                {
                    try { NowPlayingLargeCover.Source = new BitmapImage(new Uri(cur.CoverUrl)); }
                    catch { NowPlayingLargeCover.Source = null; }
                }
                else
                {
                    NowPlayingLargeCover.Source = null;
                }

                // 🤖 ИИ-Инсайт звучания
                try
                {
                    var insight = _aiPlaylistService.GetTrackInsight(cur);
                    if (NowPlayingAiMoodText != null) NowPlayingAiMoodText.Text = insight.Mood;
                    if (NowPlayingAiDescText != null) NowPlayingAiDescText.Text = $"{insight.Description} {insight.RecommendationTip}";
                }
                catch
                {
                }
            }
            else
            {
                NowPlayingLargeTitle.Text = "Ничего не играет";
                NowPlayingLargeArtist.Text = "Выберите трек в библиотеке";
                NowPlayingLargeBadge.Text = "FLAC Lossless";
                NowPlayingLargeCover.Source = null;
                if (NowPlayingAiMoodText != null) NowPlayingAiMoodText.Text = "✨ ИИ-Инсайт: Ожидание трека";
                if (NowPlayingAiDescText != null) NowPlayingAiDescText.Text = "Выберите композицию в каталоге для запуска анализа.";
            }
            if (LargePlayPauseIcon != null && PlayPauseIcon != null)
                LargePlayPauseIcon.Text = PlayPauseIcon.Text;
        }

        private void GenerateWaveQueue()
        {
            var favIds = _currentUser?.FavoriteDriveIds.ToHashSet() ?? new HashSet<string>();
            _waveQueue = _aiPlaylistService.GenerateMyWaveQueue(_allSongs, favIds, _settings.RecentTrackIds, _activeWaveMood);
            WaveUpcomingListBox.ItemsSource = _waveQueue.Take(25).ToList();
        }

        // ══════════════════════════════════════════════════════════════════════════
        // САЙДБАР
        // ══════════════════════════════════════════════════════════════════════════

        private void NavHome_Click(object sender, RoutedEventArgs e) => ShowHomePage();
        private void MyWave_Click(object sender, RoutedEventArgs e) => ShowWaveView();

        private void AllSongs_Click(object sender, RoutedEventArgs e)
        {
            ShowMyMusicPage();
        }

        private void FavoritesPlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Wpf.Ui.Controls.Button btn)
                ClearSidebarSelection(btn);
            else if (NavFavoritesBtn != null)
                ClearSidebarSelection(NavFavoritesBtn);

            var favs = _catalogCache.Where(x => x.IsFavorite).ToList();
            ShowDedicatedPlaylistView(
                "Любимые треки",
                "Коллекция песен, отмеченных сердечком. Музыка, которая всегда с тобой.",
                favs,
                favs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl);
        }

        private void AiMixSidebar_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Wpf.Ui.Controls.Button btn || btn.Tag is not string mixId)
                return;

            ClearSidebarSelection(btn);
            var playlist = _aiPlaylists.FirstOrDefault(p => p.Id == mixId);
            if (playlist != null)
            {
                ShowDedicatedPlaylistView(playlist.Title, playlist.Description, playlist.Songs, playlist.CoverUrl);
            }
        }

        private void DynamicFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Wpf.Ui.Controls.Button btn || btn.Tag is not string folder)
                return;

            ClearSidebarSelection(btn);
            var songs = _catalogCache.Where(song =>
                song.CloudPath.StartsWith(folder + "/", StringComparison.Ordinal)).ToList();

            ShowDedicatedPlaylistView(
                $"Папка {folder}",
                "Треки из облачного хранилища Persik S3.",
                songs,
                songs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl);
        }

        private void UserPlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Wpf.Ui.Controls.Button btn || btn.Tag is not Playlist playlist)
                return;

            ClearSidebarSelection(btn);
            OpenPlaylist(playlist);
        }

        private void OpenPlaylist(Playlist playlist)
        {
            var songMap = _catalogCache.ToDictionary(s => s.Id, s => s);
            var songs = playlist.SongIds
                .Select(id => songMap.TryGetValue(id, out var song) ? song : CreatePlaceholderSong(id))
                .ToList();

            ApplyFavoriteFlags(songs);
            string? cover = songs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl;
            if (string.IsNullOrEmpty(cover))
            {
                cover = AiCoverArtGenerator.GenerateCustomPlaylistCover(playlist.Name, $"{songs.Count} треков");
            }

            ShowDedicatedPlaylistView(
                playlist.Name,
                "Твой персональный плейлист Persik Music.",
                songs,
                cover,
                playlist);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // БЫСТРЫЕ ПЛИТКИ ГЛАВНОЙ (SPOTIFY QUICK TILES)
        // ══════════════════════════════════════════════════════════════════════════

        private void QuickTileFavorites_Click(object sender, MouseButtonEventArgs e)
            => FavoritesPlaylist_Click(NavFavoritesBtn, new RoutedEventArgs());

        private void QuickTileMyWave_Click(object sender, MouseButtonEventArgs e)
            => ShowWaveView();

        private void QuickTileAllSongs_Click(object sender, MouseButtonEventArgs e)
            => ShowMyMusicPage();

        private void QuickTileAiMix_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is string mixId)
            {
                var playlist = _aiPlaylists.FirstOrDefault(p => p.Id == mixId);
                if (playlist != null)
                {
                    ShowDedicatedPlaylistView(playlist.Title, playlist.Description, playlist.Songs, playlist.CoverUrl);
                }
            }
        }

        private async void PlayFavorites_Click(object sender, RoutedEventArgs e)
        {
            var favs = _catalogCache.Where(x => x.IsFavorite).ToList();
            if (favs.Count > 0)
            {
                _currentSongs = favs;
                _queue = favs;
                await PlayAtIndex(0);
            }
        }

        private async void PlayAllSongs_Click(object sender, RoutedEventArgs e)
        {
            if (_allSongs.Count > 0)
            {
                _currentSongs = _allSongs;
                _queue = _allSongs;
                await PlayAtIndex(0);
            }
        }

        private async void PlayAiMixTile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is string mixId)
            {
                var playlist = _aiPlaylists.FirstOrDefault(p => p.Id == mixId);
                if (playlist != null && playlist.Songs.Count > 0)
                {
                    _currentSongs = playlist.Songs;
                    _queue = playlist.Songs;
                    await PlayAtIndex(0);
                }
            }
        }

        private void HeroWaveBanner_Click(object sender, MouseButtonEventArgs e)
            => ShowWaveView();

        private async void PlayWave_Click(object sender, RoutedEventArgs e)
        {
            if (_waveQueue.Count == 0)
            {
                GenerateWaveQueue();
            }

            if (_waveQueue.Count > 0)
            {
                _currentSongs = _waveQueue.ToList();
                _queue = _waveQueue.ToList();
                await PlayAtIndex(0);
            }
        }

        private void WaveMoodChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is string mood)
            {
                _activeWaveMood = mood;
                GenerateWaveQueue();
            }
        }

        private void ReshuffleWave_Click(object sender, RoutedEventArgs e)
            => GenerateWaveQueue();

        private async void WaveTrack_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (WaveUpcomingListBox.SelectedItem is SongItem song)
            {
                _currentSongs = _waveQueue.ToList();
                _queue = _currentSongs;
                int idx = _currentSongs.IndexOf(song);
                if (idx >= 0)
                {
                    await PlayAtIndex(idx);
                }
            }
        }

        private void AiPlaylistCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is AiPlaylist playlist)
            {
                ShowDedicatedPlaylistView(playlist.Title, playlist.Description, playlist.Songs, playlist.CoverUrl);
            }
        }

        private async void PlayAiPlaylistCard_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is AiPlaylist playlist && playlist.Songs.Count > 0)
            {
                _currentSongs = playlist.Songs;
                _queue = playlist.Songs;
                await PlayAtIndex(0);
            }
        }

        private async void PersonalSong_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is SongItem song)
            {
                _currentSongs = _catalogCache.ToList();
                _queue = _currentSongs.ToList();
                await PlayAtIndex(_currentSongs.FindIndex(item => item.Id == song.Id));
            }
        }

        private async void PlayCollection_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element || element.Tag is not PersonalCollection collection)
                return;

            _currentSongs = collection.Songs.ToList();
            _queue = _currentSongs.ToList();
            await PlayAtIndex(0);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // DEDICATED PLAYLIST VIEW
        // ══════════════════════════════════════════════════════════════════════════

        private void BackToHome_Click(object sender, RoutedEventArgs e)
            => ShowHomePage();

        private async void PlaylistPlayAll_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPlaylistSongs.Count > 0)
            {
                _currentSongs = _currentPlaylistSongs.ToList();
                _queue = _currentSongs.ToList();
                await PlayAtIndex(0);
            }
        }

        private async void PlaylistShuffle_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPlaylistSongs.Count > 0)
            {
                _currentSongs = _currentPlaylistSongs.OrderBy(_ => _random.Next()).ToList();
                _queue = _currentSongs.ToList();
                await PlayAtIndex(0);
            }
        }

        private async void PlaylistTrack_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            var target = sender as ListBox ?? ((PlaylistViewContainer != null && PlaylistViewContainer.Visibility == Visibility.Visible)
                ? PlaylistTracksListBox
                : SongsListBox);

            if (target?.SelectedItem is SongItem song)
            {
                var list = (target.ItemsSource as IEnumerable<SongItem>)?.ToList()
                           ?? (_currentPlaylistSongs.Count > 0 ? _currentPlaylistSongs : _allSongs);
                _currentSongs = list;
                _queue = list.ToList();
                int idx = _currentSongs.IndexOf(song);
                if (idx >= 0)
                {
                    await PlayAtIndex(idx);
                }
            }
        }

        private void PlaylistSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string query = PlaylistSearchBox.Text.Trim();
            if (string.IsNullOrEmpty(query))
            {
                PlaylistTracksListBox.ItemsSource = _currentPlaylistSongs;
            }
            else
            {
                var filtered = _currentPlaylistSongs.Where(s =>
                    s.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    s.Artist.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
                PlaylistTracksListBox.ItemsSource = filtered;
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // ВОСПРОИЗВЕДЕНИЕ ТРЕКОВ
        // ══════════════════════════════════════════════════════════════════════════

        private async Task PlayAtIndex(int index)
        {
            if (index < 0 || index >= _currentSongs.Count)
                return;

            var oldCts = _trackChangeCts;
            _trackChangeCts = new CancellationTokenSource();
            var token = _trackChangeCts.Token;
            try { oldCts?.Cancel(); } catch { }

            try
            {
                _isTrackChanging = true;

                if (_currentIndex >= 0 && _currentIndex < _currentSongs.Count)
                    _currentSongs[_currentIndex].IsPlaying = false;

                _currentIndex = index;
                var song = _currentSongs[_currentIndex];
                song.IsPlaying = true;

                _settings.RecentTrackIds.Remove(song.Id);
                _settings.RecentTrackIds.Insert(0, song.Id);
                if (_settings.RecentTrackIds.Count > 100)
                    _settings.RecentTrackIds.RemoveAt(_settings.RecentTrackIds.Count - 1);
                AppSettingsService.Save(_settings);

                NowPlayingTitle.Text = song.Title;
                NowPlayingArtist.Text = song.Artist;
                UpdatePlayerBarFavoriteState(song);

                if (!string.IsNullOrEmpty(song.CoverUrl))
                {
                    try { NowPlayingCoverImage.Source = new BitmapImage(new Uri(song.CoverUrl)); } catch { }
                }
                else
                {
                    NowPlayingCoverImage.Source = null;
                }

                UpdateFormatBadge();
                _smtc.UpdateMetadata(song.Title, song.Artist);
                _smtc.SetPlaybackStatus(true);
                UpdateNowPlayingLargeUI();

                // Уведомления о смене трека (Windows Toast + In-App Toast)
                ToastNotificationService.ShowTrackToast(song);
                ShowInAppTrackToast(song);

                if (PlaylistViewContainer.Visibility == Visibility.Visible)
                {
                    PlaylistTracksListBox?.ScrollIntoView(song);
                }
                else if (MyMusicViewContainer.Visibility == Visibility.Visible && SongsViewContainer.Visibility == Visibility.Visible)
                {
                    SongsListBox?.ScrollIntoView(song);
                }

                await _audioService.PlayStream(song.Id, token);

                if (token.IsCancellationRequested)
                    return;

                PlayPauseBtn.IsEnabled = true;
                PrevBtn.IsEnabled = _currentSongs.Count > 1;
                NextBtn.IsEnabled = _currentSongs.Count > 1;

                if (_settings.RememberPosition && _settings.ResumePositions.TryGetValue(song.Id, out double resumePosition) &&
                    resumePosition > 0 && resumePosition < 100)
                {
                    _audioService.Seek(resumePosition);
                }
                PlayPauseIcon.Text = "⏸";
                if (LargePlayPauseIcon != null) LargePlayPauseIcon.Text = "⏸";
                UpdateTaskbarPlaybackState(true);
            }
            catch (OperationCanceledException)
            {
                // Запрос был отменён в пользу более нового трека (быстрое листание): игнорируем
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                bool isCancelled = false;
                try { isCancelled = token.IsCancellationRequested; } catch { isCancelled = true; }
                if (isCancelled)
                    return;

                PlayPauseBtn.IsEnabled = false;
                PrevBtn.IsEnabled = _currentSongs.Count > 1;
                NextBtn.IsEnabled = _currentSongs.Count > 1;
                ShowError($"Не удалось воспроизвести трек: {ex.Message}");
            }
            finally
            {
                bool isCancelled = false;
                try { isCancelled = token.IsCancellationRequested; } catch { isCancelled = true; }
                if (!isCancelled)
                {
                    _isTrackChanging = false;
                }
            }
        }

        public void HandleExternalMediaCommand(IReadOnlyList<string> arguments)
        {
            if (arguments.Count == 0)
                return;

            string? command = arguments.FirstOrDefault(argument =>
                argument.Equals("--play-pause", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--next", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--previous", StringComparison.OrdinalIgnoreCase));

            if (string.IsNullOrWhiteSpace(command))
            {
                string? uriArgument = arguments.FirstOrDefault(argument =>
                    argument.StartsWith("persikmusic:", StringComparison.OrdinalIgnoreCase));

                if (!string.IsNullOrWhiteSpace(uriArgument) &&
                    Uri.TryCreate(uriArgument, UriKind.Absolute, out Uri? uri))
                {
                    command = uri.Host.ToLowerInvariant() switch
                    {
                        "play-pause" or "toggle" => "--play-pause",
                        "next" => "--next",
                        "previous" => "--previous",
                        _ => null
                    };
                }
            }

            if (string.IsNullOrWhiteSpace(command))
                return;

            switch (command.ToLowerInvariant())
            {
                case "--play-pause":
                    PlayPause_Click(this, new RoutedEventArgs());
                    break;
                case "--next":
                    Next_Click(this, new RoutedEventArgs());
                    break;
                case "--previous":
                    Prev_Click(this, new RoutedEventArgs());
                    break;
            }
        }

        private void PlayPause_Click(object sender, RoutedEventArgs e)
        {
            if (!_audioService.HasAudioLoaded())
                return;

            if (_audioService.IsPlaying())
                _audioService.Pause();
            else
                _audioService.Resume();

            bool isPlaying = _audioService.IsPlaying();
            PlayPauseIcon.Text = isPlaying ? "⏸" : "▶";
            if (LargePlayPauseIcon != null) LargePlayPauseIcon.Text = PlayPauseIcon.Text;
            _smtc.SetPlaybackStatus(isPlaying);
            UpdateTaskbarPlaybackState(isPlaying);
        }

        private async void Next_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSongs.Count == 0 && _queue.Count == 0)
                return;

            if (_currentSongs.Count == 0 && _queue.Count > 0)
            {
                _currentSongs = _queue.ToList();
            }

            if (_settings.RepeatOne && _currentIndex >= 0 && _currentIndex < _currentSongs.Count)
            {
                await PlayAtIndex(_currentIndex);
                return;
            }

            if (_settings.Shuffle && _currentSongs.Count > 1)
            {
                int nextRandom;
                do
                {
                    nextRandom = _random.Next(_currentSongs.Count);
                } while (nextRandom == _currentIndex && _currentSongs.Count > 1);

                await PlayAtIndex(nextRandom);
                return;
            }

            int nextIndex = _currentIndex + 1;
            if (nextIndex < _currentSongs.Count)
            {
                await PlayAtIndex(nextIndex);
            }
            else
            {
                // ══════════════════════════════════════════════════════════════
                // ИИ-АВТОПРОДОЛЖЕНИЕ (AI CONTINUOUS AUTOPLAY)
                // Если плейлист закончился, ИИ бесшовно подбирает похожие треки
                // ══════════════════════════════════════════════════════════════
                var currentTrack = _currentIndex >= 0 && _currentIndex < _currentSongs.Count
                    ? _currentSongs[_currentIndex]
                    : _allSongs.FirstOrDefault();

                if (currentTrack != null && _allSongs.Count > 0)
                {
                    var recommendations = _aiPlaylistService.FindSimilarTracks(currentTrack, _allSongs, count: 8);
                    var existingIds = _currentSongs.Select(s => s.Id).ToHashSet();
                    var newTracks = recommendations.Where(r => !existingIds.Contains(r.Id)).ToList();

                    if (newTracks.Count > 0)
                    {
                        int insertStart = _currentSongs.Count;
                        _currentSongs.AddRange(newTracks);
                        _queue = _currentSongs.ToList();

                        if (PlaylistViewContainer.Visibility == Visibility.Visible)
                        {
                            for (int i = 0; i < _currentSongs.Count; i++)
                                _currentSongs[i].DisplayIndex = i + 1;

                            PlaylistTracksListBox.ItemsSource = null;
                            PlaylistTracksListBox.ItemsSource = _currentSongs;
                        }
                        else if (MyMusicViewContainer.Visibility == Visibility.Visible && SongsViewContainer.Visibility == Visibility.Visible)
                        {
                            for (int i = 0; i < _currentSongs.Count; i++)
                                _currentSongs[i].DisplayIndex = i + 1;

                            if (SongsListBox != null)
                            {
                                SongsListBox.ItemsSource = null;
                                SongsListBox.ItemsSource = _currentSongs;
                            }
                        }

                        await PlayAtIndex(insertStart);
                        return;
                    }
                }

                if (_currentSongs.Count > 0)
                {
                    await PlayAtIndex(0);
                }
            }
        }

        private async void Prev_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSongs.Count > 0)
            {
                int previous = _currentIndex <= 0
                    ? _currentSongs.Count - 1
                    : _currentIndex - 1;
                await PlayAtIndex(previous);
            }
        }

        private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _audioService?.SetVolume((float)e.NewValue);
            _settings.DefaultVolume = (float)e.NewValue;
            AppSettingsService.Save(_settings);
        }

        private void Shuffle_Click(object sender, RoutedEventArgs e)
        {
            _settings.Shuffle = !_settings.Shuffle;
            AppSettingsService.Save(_settings);
            if (sender is UIElement element)
                element.Opacity = _settings.Shuffle ? 1.0 : 0.55;
        }

        private void Repeat_Click(object sender, RoutedEventArgs e)
        {
            _settings.RepeatOne = !_settings.RepeatOne;
            AppSettingsService.Save(_settings);
            if (sender is UIElement element)
                element.Opacity = _settings.RepeatOne ? 1.0 : 0.55;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // ФИШКИ WINUI 3: СПЕКТРОАНАЛИЗАТОР, DSP, ТАЙМЕР СНА, МИНИ-ПЛЕЕР
        // ══════════════════════════════════════════════════════════════════════════

        private void UpdateSpectrumVisualizer(float peak)
        {
            const float maxH = 22f;
            const float minH = 3f;

            for (int i = 0; i < 8; i++)
            {
                float bandWeight = i switch
                {
                    0 => 1.25f,
                    1 => 1.4f,
                    2 => 1.15f,
                    3 => 1.05f,
                    4 => 0.95f,
                    5 => 0.85f,
                    6 => 0.75f,
                    _ => 0.65f
                };

                float jitter = (float)(_random.NextDouble() * 0.35 + 0.85);
                float target = Math.Clamp(peak * bandWeight * jitter * maxH, minH, maxH);

                _spectrumHeights[i] = _spectrumHeights[i] < target
                    ? _spectrumHeights[i] * 0.4f + target * 0.6f
                    : _spectrumHeights[i] * 0.75f + target * 0.25f;
            }

            Bar0.Height = _spectrumHeights[0];
            Bar1.Height = _spectrumHeights[1];
            Bar2.Height = _spectrumHeights[2];
            Bar3.Height = _spectrumHeights[3];
            Bar4.Height = _spectrumHeights[4];
            Bar5.Height = _spectrumHeights[5];
            Bar6.Height = _spectrumHeights[6];
            Bar7.Height = _spectrumHeights[7];

            if (NowPlayingViewContainer != null && NowPlayingViewContainer.Visibility == Visibility.Visible && LargeBar0 != null)
            {
                LargeBar0.Height = Math.Clamp(_spectrumHeights[0] * 1.8f, 4f, 44f);
                LargeBar1.Height = Math.Clamp(_spectrumHeights[1] * 1.8f, 4f, 44f);
                LargeBar2.Height = Math.Clamp(_spectrumHeights[2] * 1.8f, 4f, 44f);
                LargeBar3.Height = Math.Clamp(_spectrumHeights[3] * 1.8f, 4f, 44f);
                LargeBar4.Height = Math.Clamp(_spectrumHeights[4] * 1.8f, 4f, 44f);
                LargeBar5.Height = Math.Clamp(_spectrumHeights[5] * 1.8f, 4f, 44f);
                LargeBar6.Height = Math.Clamp(_spectrumHeights[6] * 1.8f, 4f, 44f);
                LargeBar7.Height = Math.Clamp(_spectrumHeights[7] * 1.8f, 4f, 44f);
            }
        }

        private void DecaySpectrumVisualizer()
        {
            for (int i = 0; i < 8; i++)
            {
                _spectrumHeights[i] = Math.Max(2f, _spectrumHeights[i] * 0.65f);
            }
            Bar0.Height = _spectrumHeights[0];
            Bar1.Height = _spectrumHeights[1];
            Bar2.Height = _spectrumHeights[2];
            Bar3.Height = _spectrumHeights[3];
            Bar4.Height = _spectrumHeights[4];
            Bar5.Height = _spectrumHeights[5];
            Bar6.Height = _spectrumHeights[6];
            Bar7.Height = _spectrumHeights[7];

            if (NowPlayingViewContainer != null && NowPlayingViewContainer.Visibility == Visibility.Visible && LargeBar0 != null)
            {
                LargeBar0.Height = Math.Clamp(_spectrumHeights[0] * 1.8f, 4f, 44f);
                LargeBar1.Height = Math.Clamp(_spectrumHeights[1] * 1.8f, 4f, 44f);
                LargeBar2.Height = Math.Clamp(_spectrumHeights[2] * 1.8f, 4f, 44f);
                LargeBar3.Height = Math.Clamp(_spectrumHeights[3] * 1.8f, 4f, 44f);
                LargeBar4.Height = Math.Clamp(_spectrumHeights[4] * 1.8f, 4f, 44f);
                LargeBar5.Height = Math.Clamp(_spectrumHeights[5] * 1.8f, 4f, 44f);
                LargeBar6.Height = Math.Clamp(_spectrumHeights[6] * 1.8f, 4f, 44f);
                LargeBar7.Height = Math.Clamp(_spectrumHeights[7] * 1.8f, 4f, 44f);
            }
        }

        private void DolbyAtmosBtn_Click(object sender, RoutedEventArgs e)
        {
            if ((_audioService.ActiveDspPreset is "atmos" or "edifier" || HeadphoneProfile.IsHeadphoneMode(_audioService.ActiveDspPreset)))
            {
                _audioService.ApplyDspPreset("bitperfect");
            }
            else
            {
                string? rec = PersikMusicService.DetectRecommendedPreset(_audioService.SelectedDeviceName);
                _audioService.ApplyDspPreset(rec ?? "atmos");
            }
            _settings.DspPreset = _audioService.ActiveDspPreset;
            AppSettingsService.Save(_settings);
            UpdateDspBadgeUI();

            bool isAtmosActive = (_audioService.ActiveDspPreset is "atmos" or "edifier" || HeadphoneProfile.IsHeadphoneMode(_audioService.ActiveDspPreset));
            ShowInAppToast(
                title: "Dolby Atmos 3D",
                subtitle: isAtmosActive ? "Пространственное 3D-звучание активировано" : "Режим Bit-Perfect (DSP отключен)",
                badge: isAtmosActive ? "🌌 3D Audio" : "Bit-Perfect",
                symbol: SymbolRegular.SoundWaveCircle24);
        }

        private void DspPresetBtn_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();
            var header = new MenuItem { Header = "🎛  Hi-Fi DSP Профили и пресеты:", IsEnabled = false, FontWeight = FontWeights.SemiBold };
            menu.Items.Add(header);
            menu.Items.Add(new Separator());

            string devName = _audioService.SelectedDeviceName?.ToLowerInvariant() ?? "";
            bool isAirPodsDevice = devName.Contains("airpod");
            bool isEdifierDevice = devName.Contains("edifier") || devName.Contains("xm6");

            var presets = new (string id, string title)[]
            {

                ("headphones", "Наушники · авто"),
                ("airpods", isAirPodsDevice ? "AirPods (подключены)" : "AirPods"),
                ("jbl", "JBL"),
                ("microsoft", "Microsoft Surface и гарнитуры"),
                ("xbox", "Xbox"),
                ("edifier", "🔊  Edifier XM6PF 2.1 (Subwoofer 6.5\" Punch + 3\" Satellite Presence)" + (isEdifierDevice ? "  ⭐ [Подключено]" : "")),
                ("atmos", "🌌  Dolby Atmos 3D Spatial (Кинематографичный 3D звук + Sub-Bass Anchor)"),
                ("bass", "⚡  Bass Boost & Punch (Глубокий суб-бас +6.0 dB)"),
                ("soundstage", "🌐  3D Spatial Soundstage (Стерео 140% + плотный бас)"),
                ("vocal", "💎  Vocal Clarity & Air (Кристальный вокал)"),
                ("bitperfect", "🎧  Bit-Perfect Direct (Студийный чистый 32-bit Float)")
            };

            foreach (var (id, title) in presets)
            {
                var item = new MenuItem
                {
                    Header = title,
                    IsChecked = string.Equals(_audioService.ActiveDspPreset, id, StringComparison.OrdinalIgnoreCase)
                };
                item.Click += (_, _) =>
                {
                    _audioService.ApplyDspPreset(id);
                    _settings.DspPreset = _audioService.ActiveDspPreset;
                    AppSettingsService.Save(_settings);
                    UpdateDspBadgeUI();
                };
                menu.Items.Add(item);
            }

            menu.PlacementTarget = sender as UIElement;
            menu.IsOpen = true;
        }

        private void UpdateDspBadgeUI()
        {
            DspBadgeText.Text = _audioService.ActiveDspPreset switch
            {
                _ when HeadphoneProfile.IsHeadphoneMode(_audioService.ActiveDspPreset) => _audioService.ActiveHeadphones?.Name ?? "Без эффектов",
                "edifier" => "🔊 Edifier 2.1",
                "atmos" => "🌌 Atmos",
                "bass" => "⚡ Bass",
                "vocal" => "💎 Vocal",
                "soundstage" => "🌐 3D",
                _ => "🎧 Bit-Perfect"
            };

            bool isAtmos = (_audioService.ActiveDspPreset is "atmos" or "edifier" || HeadphoneProfile.IsHeadphoneMode(_audioService.ActiveDspPreset)) || (_audioService.HiFiEngine?.EnableDolbyAtmos ?? false);
            if (DolbyAtmosBtn != null)
            {
                DolbyAtmosBtn.Opacity = isAtmos ? 1.0 : 0.65;
                DolbyAtmosText.Foreground = isAtmos
                    ? new SolidColorBrush(Color.FromRgb(56, 229, 255))
                    : new SolidColorBrush(Color.FromRgb(150, 155, 170));
            }

            UpdateFormatBadge();
        }

        private void SleepTimerBtn_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();
            var header = new MenuItem { Header = "🌙  Таймер сна:", IsEnabled = false, FontWeight = FontWeights.SemiBold };
            menu.Items.Add(header);
            menu.Items.Add(new Separator());

            int[] minutes = { 15, 30, 45, 60 };
            foreach (int min in minutes)
            {
                var item = new MenuItem { Header = $"⏱  {min} минут" };
                item.Click += (_, _) => StartSleepTimer(TimeSpan.FromMinutes(min), false);
                menu.Items.Add(item);
            }

            var endOfTrackItem = new MenuItem { Header = "🎵  В конце текущего трека" };
            endOfTrackItem.Click += (_, _) => StartSleepTimer(TimeSpan.Zero, true);
            menu.Items.Add(endOfTrackItem);

            if (_sleepCountdownTimer.IsEnabled || _sleepAtEndOfTrack)
            {
                menu.Items.Add(new Separator());
                var offItem = new MenuItem { Header = "❌  Отключить таймер" };
                offItem.Click += (_, _) => CancelSleepTimer();
                menu.Items.Add(offItem);
            }

            menu.PlacementTarget = sender as UIElement;
            menu.IsOpen = true;
        }

        private void StartSleepTimer(TimeSpan duration, bool endOfTrack)
        {
            _sleepAtEndOfTrack = endOfTrack;
            if (endOfTrack)
            {
                _sleepCountdownTimer.Stop();
                SleepTimerBadge.Text = "⏱ Трек";
                SleepTimerBadge.Visibility = Visibility.Visible;
                SleepTimerBtn.Opacity = 1.0;
            }
            else
            {
                _sleepTimeRemaining = duration;
                _sleepCountdownTimer.Start();
                SleepTimerBadge.Text = $"⏱ {_sleepTimeRemaining.Minutes}м";
                SleepTimerBadge.Visibility = Visibility.Visible;
                SleepTimerBtn.Opacity = 1.0;
            }
        }

        private void CancelSleepTimer()
        {
            _sleepCountdownTimer.Stop();
            _sleepAtEndOfTrack = false;
            _sleepTimeRemaining = TimeSpan.Zero;
            SleepTimerBadge.Visibility = Visibility.Collapsed;
            SleepTimerBtn.Opacity = 0.75;
            _audioService.SetVolume(_settings.DefaultVolume);
        }

        private void SleepCountdownTimer_Tick(object? sender, EventArgs e)
        {
            if (_sleepTimeRemaining > TimeSpan.Zero)
            {
                _sleepTimeRemaining = _sleepTimeRemaining.Subtract(TimeSpan.FromSeconds(1));
                int minutesLeft = (int)Math.Ceiling(_sleepTimeRemaining.TotalMinutes);
                SleepTimerBadge.Text = $"⏱ {minutesLeft}м";
                SleepTimerBadge.Visibility = Visibility.Visible;

                if (_sleepTimeRemaining.TotalSeconds <= 8 && _sleepTimeRemaining.TotalSeconds > 0)
                {
                    float fadeFactor = (float)(_sleepTimeRemaining.TotalSeconds / 8.0);
                    _audioService.SetVolume(_settings.DefaultVolume * fadeFactor);
                }
                else if (_sleepTimeRemaining <= TimeSpan.Zero)
                {
                    _sleepCountdownTimer.Stop();
                    _audioService.Pause();
                    _audioService.SetVolume(_settings.DefaultVolume);
                    PlayPauseIcon.Text = "▶";
                    SleepTimerBadge.Visibility = Visibility.Collapsed;
                    SleepTimerBtn.Opacity = 0.75;
                    _smtc.SetPlaybackStatus(false);
                }
            }
        }

        private void MiniPlayerToggle_Click(object sender, RoutedEventArgs e)
        {
            if (!_isMiniPlayer)
            {
                _prevWidth = Width;
                _prevHeight = Height;
                _prevLeft = Left;
                _prevTop = Top;
                _prevWindowState = WindowState;

                if (WindowState == WindowState.Maximized)
                    WindowState = WindowState.Normal;

                _isMiniPlayer = true;
                Topmost = true;
                ResizeMode = ResizeMode.NoResize;

                SidebarColumn.Width = new GridLength(0);
                if (SidebarBorder != null) SidebarBorder.Visibility = Visibility.Collapsed;
                MainContentRow.Height = new GridLength(0);
                TitleBarAccountGrid.Visibility = Visibility.Collapsed;
                AccountBtn.Visibility = Visibility.Collapsed;
                SearchBox.Visibility = Visibility.Collapsed;
                if (HamburgerBtn != null) HamburgerBtn.Visibility = Visibility.Collapsed;
                AppTitleBar.ShowMaximize = false;

                MinWidth = 420;
                MinHeight = 135;
                Width = 460;
                Height = 140;

                SpectrumBarsPanel.Visibility = Visibility.Collapsed;
                DolbyAtmosBtn.Visibility = Visibility.Collapsed;
                DspPresetBtn.Visibility = Visibility.Collapsed;
                SleepTimerBtn.Visibility = Visibility.Collapsed;
                LyricsToggleBtn.Visibility = Visibility.Collapsed;
                QueueToggleBtn.Visibility = Visibility.Collapsed;
                DeviceSelectBtn.Visibility = Visibility.Collapsed;
                if (ExpandNowPlayingBtn != null) ExpandNowPlayingBtn.Visibility = Visibility.Collapsed;

                MiniPlayerIcon.Symbol = SymbolRegular.Maximize24;
                MiniPlayerBtn.ToolTip = "Полноэкранный режим (Развернуть)";
            }
            else
            {
                _isMiniPlayer = false;
                Topmost = false;
                ResizeMode = ResizeMode.CanResize;

                if (SidebarBorder != null)
                {
                    SidebarBorder.Visibility = Visibility.Visible;
                    SidebarBorder.Width = _isSidebarCollapsed ? 52 : 240;
                }
                SidebarColumn.Width = GridLength.Auto;
                MainContentRow.Height = new GridLength(1, GridUnitType.Star);
                TitleBarAccountGrid.Visibility = Visibility.Visible;
                AccountBtn.Visibility = Visibility.Visible;
                SearchBox.Visibility = Visibility.Visible;
                if (HamburgerBtn != null) HamburgerBtn.Visibility = Visibility.Visible;
                AppTitleBar.ShowMaximize = true;

                SpectrumBarsPanel.Visibility = Visibility.Visible;
                DolbyAtmosBtn.Visibility = Visibility.Visible;
                DspPresetBtn.Visibility = Visibility.Visible;
                SleepTimerBtn.Visibility = Visibility.Visible;
                LyricsToggleBtn.Visibility = Visibility.Visible;
                QueueToggleBtn.Visibility = Visibility.Visible;
                DeviceSelectBtn.Visibility = Visibility.Visible;
                if (ExpandNowPlayingBtn != null) ExpandNowPlayingBtn.Visibility = Visibility.Visible;

                MinWidth = 1020;
                MinHeight = 680;
                Width = _prevWidth;
                Height = _prevHeight;
                Left = _prevLeft;
                Top = _prevTop;
                WindowState = _prevWindowState;

                MiniPlayerIcon.Symbol = SymbolRegular.PictureInPicture24;
                MiniPlayerBtn.ToolTip = "Компактный мини-плеер";
            }
        }

        private void NowPlayingFavoriteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentIndex >= 0 && _currentIndex < _currentSongs.Count)
            {
                var song = _currentSongs[_currentIndex];
                ToggleFavoriteForSong(song);
                UpdatePlayerBarFavoriteState(song);
            }
        }

        private void UpdatePlayerBarFavoriteState(SongItem? song)
        {
            if (song != null)
            {
                NowPlayingFavoriteBtn.Content = song.IsFavorite ? "❤" : "🤍";
                NowPlayingFavoriteBtn.Foreground = song.FavoriteBrush;
            }
            else
            {
                NowPlayingFavoriteBtn.Content = "🤍";
                NowPlayingFavoriteBtn.Foreground = new SolidColorBrush(Color.FromRgb(0x8C, 0x90, 0x9B));
            }
        }

        private void RootWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is System.Windows.Controls.TextBox || e.OriginalSource is Wpf.Ui.Controls.TextBox)
                return;

            if (e.IsRepeat && e.Key is Key.Space or Key.M)
            {
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && SearchBox.IsVisible)
            {
                e.Handled = true;
                SearchBox.Focus();
                SearchBox.SelectAll();
            }
            else if (e.Key == Key.Space)
            {
                e.Handled = true;
                PlayPause_Click(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.Right && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                Next_Click(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.Left && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                Prev_Click(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.Up && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + 0.05, 0, 1);
            }
            else if (e.Key == Key.Down && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                VolumeSlider.Value = Math.Clamp(VolumeSlider.Value - 0.05, 0, 1);
            }
            else if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                Mute_Click(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.Escape)
            {
                if (_activeDrawer != null)
                {
                    e.Handled = true;
                    CloseDrawer();
                }
                else if (PlaylistViewContainer.Visibility == Visibility.Visible || MyWaveViewContainer.Visibility == Visibility.Visible)
                {
                    e.Handled = true;
                    ShowHomePage();
                }
            }
        }

        private void PlayerBar_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            double delta = e.Delta > 0 ? 0.04 : -0.04;
            VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + delta, 0, 1);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // ПОИСК
        // ══════════════════════════════════════════════════════════════════════════

        private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            var oldCts = _searchDebounce;
            _searchDebounce = new CancellationTokenSource();
            try { oldCts?.Cancel(); } catch { }

            try
            {
                await Task.Delay(250, _searchDebounce.Token);
                string query = SearchBox.Text.Trim();
                if (string.IsNullOrEmpty(query))
                {
                    ShowHomePage();
                }
                else
                {
                    // ИИ Умный поиск с нечетким сопоставлением, транслитерацией и тегами качества
                    var found = _aiPlaylistService.SmartSearch(query, _allSongs);

                    ShowDedicatedPlaylistView(
                        $"ИИ-Поиск: «{query}»",
                        $"Найдено {found.Count} треков с учётом синонимов, транслитерации и тегов.",
                        found);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // ИЗБРАННОЕ И ПЛЕЙЛИСТЫ
        // ══════════════════════════════════════════════════════════════════════════

        private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is SongItem song)
                ToggleFavoriteForSong(song);
        }

        private async void ToggleFavoriteForSong(SongItem song)
        {
            if (_currentUser == null)
                return;

            bool isAdding = !song.IsFavorite;

            if (isAdding)
            {
                if (!_currentUser.FavoriteDriveIds.Contains(song.Id))
                    _currentUser.FavoriteDriveIds.Add(song.Id);
            }
            else
            {
                _currentUser.FavoriteDriveIds.Remove(song.Id);
            }

            song.IsFavorite = isAdding;

            if (isAdding)
                ShowInAppToast("Любимые треки", $"«{song.Title}» добавлен в Избранное", "❤ Избранное", SymbolRegular.Heart24, song.CoverUrl);
            else
                ShowInAppToast("Любимые треки", $"«{song.Title}» удалён из Избранного", "", SymbolRegular.Heart24);

            if (_currentIndex >= 0 && _currentIndex < _currentSongs.Count && _currentSongs[_currentIndex].Id == song.Id)
            {
                UpdatePlayerBarFavoriteState(song);
            }

            UpdateFavoritesCountBadge();

            try
            {
                await _dbService.UpdateFavoritesAsync(_currentUser.FavoriteDriveIds);
                RefreshHomeCollections();
            }
            catch
            {
                song.IsFavorite = !isAdding;
                if (isAdding)
                    _currentUser.FavoriteDriveIds.Remove(song.Id);
                else if (!_currentUser.FavoriteDriveIds.Contains(song.Id))
                    _currentUser.FavoriteDriveIds.Add(song.Id);

                UpdateFavoritesCountBadge();
                ShowError("Не удалось сохранить избранное.");
            }
        }

        private async Task RefreshPlaylistsAsync()
        {
            if (_currentUser == null)
                return;

            _userPlaylists = await _dbService.GetPlaylistsAsync();
            RenderPlaylistSidebar();
        }

        private void RenderPlaylistSidebar()
        {
            PlaylistsPanel.Children.Clear();

            foreach (var playlist in _userPlaylists.OrderBy(p => p.Name))
            {
                var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var leftStack = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new SymbolIcon { Symbol = SymbolRegular.MusicNote224, FontSize = 13 },
                        new TextBlock
                        {
                            Text = playlist.Name,
                            Margin = new Thickness(8, 0, 0, 0),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            MaxWidth = 125
                        }
                    }
                };
                Grid.SetColumn(leftStack, 0);
                grid.Children.Add(leftStack);

                var deleteBtn = new Wpf.Ui.Controls.Button
                {
                    Appearance = ControlAppearance.Transparent,
                    Width = 24,
                    Height = 24,
                    Padding = new Thickness(0),
                    Margin = new Thickness(2, 0, 0, 0),
                    ToolTip = "Удалить плейлист",
                    Opacity = 0.45,
                    Content = new SymbolIcon { Symbol = SymbolRegular.Delete20, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(255, 95, 110)) }
                };
                deleteBtn.MouseEnter += (_, _) => deleteBtn.Opacity = 1.0;
                deleteBtn.MouseLeave += (_, _) => deleteBtn.Opacity = 0.45;
                deleteBtn.Click += async (s, e) =>
                {
                    e.Handled = true;
                    await DeletePlaylistAsync(playlist);
                };
                Grid.SetColumn(deleteBtn, 1);
                grid.Children.Add(deleteBtn);

                var btn = new Wpf.Ui.Controls.Button
                {
                    Tag = playlist,
                    ToolTip = playlist.Name,
                    Appearance = ControlAppearance.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Height = 34,
                    Margin = new Thickness(12, 1, 4, 1),
                    Padding = new Thickness(8, 0, 6, 0),
                    Style = (Style)FindResource("SidebarSubItem"),
                    Content = grid
                };

                btn.Click += UserPlaylist_Click;
                btn.PreviewMouseRightButtonUp += PlaylistButton_ContextMenu;
                PlaylistsPanel.Children.Add(btn);
            }
        }

        private async void CreatePlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (_currentUser == null)
                return;

            string? name = InputDialog.Show(this, "Новый плейлист", "Название плейлиста:");
            if (string.IsNullOrWhiteSpace(name))
                return;

            try
            {
                await _dbService.CreatePlaylistAsync(name);
                await RefreshPlaylistsAsync();
                PopulatePlaylistsTab();
                ShowInAppToast("Плейлист создан", $"Плейлист «{name}» успешно создан", "Коллекция", SymbolRegular.Add24);
            }
            catch (Exception ex)
            {
                ShowError($"Не удалось создать плейлист: {ex.Message}");
            }
        }

        private void PlaylistButton_ContextMenu(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Wpf.Ui.Controls.Button btn || btn.Tag is not Playlist playlist)
                return;

            e.Handled = true;

            var menu = new ContextMenu();

            var play = new MenuItem { Header = "▶  Воспроизвести" };
            play.Click += (_, _) => OpenPlaylist(playlist);
            menu.Items.Add(play);

            var rename = new MenuItem { Header = "✏  Переименовать" };
            rename.Click += async (_, _) => await RenamePlaylistAsync(playlist);
            menu.Items.Add(rename);

            menu.Items.Add(new Separator());

            var delete = new MenuItem { Header = "🗑  Удалить плейлист" };
            delete.Click += async (_, _) => await DeletePlaylistAsync(playlist);
            menu.Items.Add(delete);

            btn.ContextMenu = menu;
            menu.IsOpen = true;
        }

        private async Task RenamePlaylistAsync(Playlist playlist)
        {
            if (_currentUser == null)
                return;

            string? newName = InputDialog.Show(this, "Переименовать плейлист", "Новое название:", playlist.Name);
            if (string.IsNullOrWhiteSpace(newName) || newName == playlist.Name)
                return;

            try
            {
                await _dbService.RenamePlaylistAsync(playlist.Id, newName);
                playlist.Name = newName;
                await RefreshPlaylistsAsync();
                PopulatePlaylistsTab();

                if (_activePlaylist?.Id == playlist.Id)
                    PlaylistHeroTitle.Text = newName;

                ShowInAppToast("Плейлист переименован", $"Новое название: «{newName}»", "Коллекция", SymbolRegular.Edit24);
            }
            catch (Exception ex)
            {
                ShowError($"Не удалось переименовать: {ex.Message}");
            }
        }

        private async Task DeletePlaylistAsync(Playlist playlist)
        {
            if (_currentUser == null)
                return;

            var confirm = MessageBox.Show(
                $"Вы уверены, что хотите удалить плейлист «{playlist.Name}»?\nВсе композиции останутся в вашей общей медиатеке.",
                "Удаление плейлиста",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
                return;

            try
            {
                await _dbService.DeletePlaylistAsync(playlist.Id);
                _userPlaylists.RemoveAll(p => p.Id == playlist.Id);

                if (_activePlaylist?.Id == playlist.Id)
                {
                    _activePlaylist = null;
                    ShowMyMusicPage();
                }

                await RefreshPlaylistsAsync();
                PopulatePlaylistsTab();

                ShowInAppToast("Плейлист удален", $"Плейлист «{playlist.Name}» удален из медиатеки", "Коллекция", SymbolRegular.Delete24);
            }
            catch (Exception ex)
            {
                ShowError($"Не удалось удалить: {ex.Message}");
            }
        }

        private async void DeleteActivePlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (_activePlaylist != null)
            {
                await DeletePlaylistAsync(_activePlaylist);
            }
        }

        private void PlaylistCard_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is PlaylistCardItem item && item.UserPlaylist != null)
            {
                e.Handled = true;
                var menu = new ContextMenu();

                var play = new MenuItem { Header = "▶  Воспроизвести" };
                play.Click += (_, _) => ShowDedicatedPlaylistView(item.Title, item.Subtitle, item.Songs, item.CoverUrl, item.UserPlaylist);
                menu.Items.Add(play);

                var rename = new MenuItem { Header = "✏  Переименовать" };
                rename.Click += async (_, _) => await RenamePlaylistAsync(item.UserPlaylist);
                menu.Items.Add(rename);

                menu.Items.Add(new Separator());

                var del = new MenuItem { Header = "🗑  Удалить плейлист" };
                del.Click += async (_, _) => await DeletePlaylistAsync(item.UserPlaylist);
                menu.Items.Add(del);

                fe.ContextMenu = menu;
                menu.IsOpen = true;
            }
        }

        private void RefreshDynamicFolders()
        {
            try
            {
                DynamicFoldersPanel.Children.Clear();
                var folders = PersikMusicService.GetCatalogFolders(_catalogCache);
                foreach (var folder in folders)
                {
                    var btn = new Wpf.Ui.Controls.Button
                    {
                        Tag = folder,
                        ToolTip = $"Папка {folder}",
                        Style = (Style)FindResource("SidebarSubItem")
                    };

                    var sp = new StackPanel { Orientation = Orientation.Horizontal };
                    sp.Children.Add(new SymbolIcon { Symbol = SymbolRegular.Folder24, FontSize = 14 });
                    sp.Children.Add(new TextBlock { Text = folder, Margin = new Thickness(8, 0, 0, 0) });
                    btn.Content = sp;
                    btn.Click += DynamicFolder_Click;

                    DynamicFoldersPanel.Children.Add(btn);
                }
            }
            catch (Exception ex)
            {
                ShowError($"Не удалось обновить список облачных папок: {ex.Message}");
            }
        }

        private void SongListView_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            var element = e.OriginalSource as DependencyObject;
            while (element != null && element is not ListBoxItem)
                element = System.Windows.Media.VisualTreeHelper.GetParent(element);

            if (element is not ListBoxItem item || item.DataContext is not SongItem song)
                return;

            e.Handled = true;
            ShowSongContextMenu(song);
        }

        private void ShowSongContextMenu(SongItem song)
        {
            var menu = new ContextMenu();

            var play = new MenuItem { Header = "▶  Воспроизвести" };
            play.Click += async (_, _) =>
            {
                int index = _currentPlaylistSongs.IndexOf(song);
                if (index >= 0)
                {
                    _currentSongs = _currentPlaylistSongs;
                    _queue = _currentSongs;
                    await PlayAtIndex(index);
                }
            };
            menu.Items.Add(play);

            var favoriteHeader = song.IsFavorite ? "💔  Убрать из избранного" : "❤  Добавить в избранное";
            var favorite = new MenuItem { Header = favoriteHeader };
            favorite.Click += (_, _) => ToggleFavoriteForSong(song);
            menu.Items.Add(favorite);

            if (_userPlaylists.Count > 0)
            {
                var addToPlaylist = new MenuItem { Header = "➕  Добавить в плейлист" };
                foreach (var playlist in _userPlaylists)
                {
                    var plItem = new MenuItem { Header = playlist.Name, Tag = playlist };
                    plItem.Click += async (_, _) => await AddSongToPlaylistAsync(playlist, song);
                    addToPlaylist.Items.Add(plItem);
                }
                menu.Items.Add(addToPlaylist);
            }

            if (_activePlaylist != null)
            {
                menu.Items.Add(new Separator());
                var remove = new MenuItem { Header = "➖  Удалить из плейлиста" };
                remove.Click += async (_, _) => await RemoveSongFromActivePlaylistAsync(song);
                menu.Items.Add(remove);
            }

            menu.Items.Add(new Separator());
            var analyze = new MenuItem { Header = "🤖  AI-Анализ трека (YandexGPT)" };
            analyze.Click += async (_, _) => await RunAiAnalysisForSongAsync(song);
            menu.Items.Add(analyze);

            menu.IsOpen = true;
        }

        private async Task RunAiAnalysisForSongAsync(SongItem song)
        {
            try
            {
                string? lyrics = await _audioService.GetLyricsForSongAsync(song.Id, song.Title);
                SongAnalysis analysis = await _aiAnalyzer.AnalyzeAsync(song, lyrics);
                MessageBox.Show(
                    analysis.Summary,
                    $"AI-анализ: {song.Title}",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ShowError($"AI-анализ недоступен: {ex.Message}");
            }
        }

        private async Task AddSongToPlaylistAsync(Playlist playlist, SongItem song)
        {
            if (_currentUser == null)
                return;

            try
            {
                await _dbService.AddTrackToPlaylistAsync(playlist.Id, song.Id);

                if (!playlist.SongIds.Contains(song.Id))
                    playlist.SongIds.Add(song.Id);

                if (_activePlaylist?.Id == playlist.Id)
                    OpenPlaylist(playlist);
            }
            catch (Exception ex)
            {
                ShowError($"Не удалось добавить в плейлист: {ex.Message}");
            }
        }

        private async Task RemoveSongFromActivePlaylistAsync(SongItem song)
        {
            if (_currentUser == null || _activePlaylist == null)
                return;

            try
            {
                await _dbService.RemoveTrackFromPlaylistAsync(_activePlaylist.Id, song.Id);
                _activePlaylist.SongIds.Remove(song.Id);
                OpenPlaylist(_activePlaylist);
            }
            catch (Exception ex)
            {
                ShowError($"Не удалось удалить из плейлиста: {ex.Message}");
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // САЙДБАР СЕЛЕКШН
        // ══════════════════════════════════════════════════════════════════════════

        private void ClearSidebarSelection(Wpf.Ui.Controls.Button? selected)
        {
            if (NavHome != null) NavHome.Style = (Style)FindResource("SidebarItem");
            if (NavMyMusic != null) NavMyMusic.Style = (Style)FindResource("SidebarItem");
            if (NavMyWave != null) NavMyWave.Style = (Style)FindResource("SidebarItem");
            if (NavFavoritesBtn != null) NavFavoritesBtn.Style = (Style)FindResource("SidebarItem");

            foreach (var child in PlaylistsPanel.Children)
            {
                if (child is Wpf.Ui.Controls.Button btn)
                    btn.Style = (Style)FindResource("SidebarSubItem");
            }

            foreach (var child in AiPlaylistsPanel.Children)
            {
                if (child is Wpf.Ui.Controls.Button btn)
                    btn.Style = (Style)FindResource("SidebarSubItem");
            }

            foreach (var child in DynamicFoldersPanel.Children)
            {
                if (child is Wpf.Ui.Controls.Button btn)
                    btn.Style = (Style)FindResource("SidebarSubItem");
            }

            if (selected != null)
            {
                selected.Style = (Style)FindResource("SidebarItemSelected");
                AnimateSidebarButton(selected);
            }
        }

        private static void AnimateSidebarButton(Wpf.Ui.Controls.Button btn)
        {
            if (btn.RenderTransform is not ScaleTransform st)
            {
                st = new ScaleTransform(1.0, 1.0);
                btn.RenderTransformOrigin = new Point(0.0, 0.5);
                btn.RenderTransform = st;
            }

            var scaleX = new DoubleAnimation
            {
                From = 0.96,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };

            var scaleY = new DoubleAnimation
            {
                From = 0.94,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };

            st.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
        }

        private void ApplyFavoriteFlags(IEnumerable<SongItem> songs)
        {
            var favs = _currentUser?.FavoriteDriveIds.ToHashSet() ?? new HashSet<string>();
            foreach (var song in songs)
                song.IsFavorite = favs.Contains(song.Id);
        }

        private void MergeIntoCatalog(IEnumerable<SongItem> songs)
        {
            var existing = _catalogCache.Select(s => s.Id).ToHashSet();
            foreach (var song in songs)
            {
                if (existing.Add(song.Id))
                    _catalogCache.Add(song);
            }
        }

        private static SongItem CreatePlaceholderSong(string id) => new()
        {
            Id = id,
            Title = Path.GetFileNameWithoutExtension(id),
            Artist = "Persik Cloud",
            CloudPath = id
        };

        // ══════════════════════════════════════════════════════════════════════════
        // ТАЙМЛАЙН, ПЛЕЕР И DRAWER
        // ══════════════════════════════════════════════════════════════════════════

        private void TimelineSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e)
            => _isDraggingTimeline = true;

        private void TimelineSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            try
            {
                _audioService.Seek(TimelineSlider.Value);
            }
            catch
            {
            }

            _isDraggingTimeline = false;
        }

        private void UpdateUIProgress()
        {
            if (_isDraggingTimeline || !_audioService.HasAudioLoaded())
            {
                DecaySpectrumVisualizer();
                if (AppTaskbarInfo != null)
                {
                    AppTaskbarInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
                }
                return;
            }

            try
            {
                TimelineSlider.Value = _audioService.GetProgress();
                TimeElapsed.Text = _audioService.CurrentTime.ToString(@"m\:ss");
                TimeTotal.Text = _audioService.TotalTime.ToString(@"m\:ss");

                if (AppTaskbarInfo != null)
                {
                    if (_audioService.IsPlaying())
                    {
                        AppTaskbarInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Normal;
                        double totalSec = _audioService.TotalTime.TotalSeconds;
                        AppTaskbarInfo.ProgressValue = totalSec > 0
                            ? Math.Clamp(_audioService.CurrentTime.TotalSeconds / totalSec, 0, 1)
                            : 0;
                    }
                    else
                    {
                        AppTaskbarInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Paused;
                    }
                }

                if (_audioService.IsPlaying())
                {
                    var (left, right) = _audioService.GetCurrentPeaks();
                    float avgPeak = (left + right) * 0.5f;
                    UpdateSpectrumVisualizer(avgPeak);
                }
                else
                {
                    DecaySpectrumVisualizer();
                }

                if (_settings.RememberPosition &&
                    _currentIndex >= 0 && _currentIndex < _currentSongs.Count &&
                    DateTime.UtcNow - _lastPositionSaveUtc > TimeSpan.FromSeconds(5))
                {
                    _settings.ResumePositions[_currentSongs[_currentIndex].Id] = TimelineSlider.Value;
                    AppSettingsService.Save(_settings);
                    _lastPositionSaveUtc = DateTime.UtcNow;
                }
            }
            catch
            {
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // МИНИАТЮРА И ЭЛЕМЕНТЫ УПРАВЛЕНИЯ ПАНЕЛИ ЗАДАЧ WINDOWS (TASKBAR THUMBNAIL)
        // ══════════════════════════════════════════════════════════════════════════

        private void InitTaskbarThumbnailButtons()
        {
            try
            {
                _taskbarPlayIcon = CreateTaskbarVectorIcon("Play");
                _taskbarPauseIcon = CreateTaskbarVectorIcon("Pause");
                _taskbarPrevIcon = CreateTaskbarVectorIcon("Prev");
                _taskbarNextIcon = CreateTaskbarVectorIcon("Next");

                if (TaskbarPrevBtn != null)
                {
                    TaskbarPrevBtn.ImageSource = _taskbarPrevIcon;
                    TaskbarPrevBtn.IsEnabled = true;
                }

                if (TaskbarPlayBtn != null)
                {
                    TaskbarPlayBtn.ImageSource = _taskbarPlayIcon;
                    TaskbarPlayBtn.IsEnabled = true;
                }

                if (TaskbarNextBtn != null)
                {
                    TaskbarNextBtn.ImageSource = _taskbarNextIcon;
                    TaskbarNextBtn.IsEnabled = true;
                }
            }
            catch
            {
            }
        }

        private static ImageSource CreateTaskbarVectorIcon(string kind)
        {
            var geometry = kind switch
            {
                "Play" => Geometry.Parse("M 3 2 L 13 8 L 3 14 Z"),
                "Pause" => Geometry.Parse("M 3 2 H 6 V 14 H 3 Z M 10 2 H 13 V 14 H 10 Z"),
                "Prev" => Geometry.Parse("M 2 2 H 4 V 14 H 2 Z M 14 2 L 5 8 L 14 14 Z"),
                "Next" => Geometry.Parse("M 2 2 L 11 8 L 2 14 Z M 12 2 H 14 V 14 H 12 Z"),
                _ => Geometry.Parse("M 0 0 Z")
            };

            var drawing = new GeometryDrawing
            {
                Geometry = geometry,
                Brush = Brushes.White
            };

            var img = new DrawingImage(drawing);
            img.Freeze();
            return img;
        }

        private void TaskbarPrev_Click(object? sender, EventArgs e)
        {
            Prev_Click(this, new RoutedEventArgs());
        }

        private void TaskbarPlay_Click(object? sender, EventArgs e)
        {
            PlayPause_Click(this, new RoutedEventArgs());
        }

        private void TaskbarNext_Click(object? sender, EventArgs e)
        {
            Next_Click(this, new RoutedEventArgs());
        }

        private void UpdateTaskbarPlaybackState(bool isPlaying)
        {
            if (TaskbarPlayBtn != null)
            {
                TaskbarPlayBtn.ImageSource = isPlaying ? _taskbarPauseIcon : _taskbarPlayIcon;
                TaskbarPlayBtn.Description = isPlaying ? "Пауза" : "Воспроизведение";
            }
        }

        private void QueueToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_activeDrawer == "queue")
            {
                CloseDrawer();
            }
            else
            {
                OpenQueueDrawer();
            }
        }

        private async void LyricsToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_activeDrawer == "lyrics")
            {
                CloseDrawer();
            }
            else
            {
                await OpenLyricsDrawerAsync();
            }
        }

        private void CloseDrawer_Click(object sender, RoutedEventArgs e) => CloseDrawer();

        private void CloseDrawer()
        {
            _activeDrawer = null;
            RightDrawerBorder.Visibility = Visibility.Collapsed;
            RightDrawerColumn.Width = new GridLength(0);
        }

        private void OpenQueueDrawer()
        {
            _activeDrawer = "queue";
            RightDrawerTitle.Text = "Очередь воспроизведения";
            QueueViewContainer.Visibility = Visibility.Visible;
            LyricsViewContainer.Visibility = Visibility.Collapsed;
            RightDrawerBorder.Visibility = Visibility.Visible;
            RightDrawerColumn.Width = new GridLength(320);

            UpdateQueueDrawerUI();
        }

        private async Task OpenLyricsDrawerAsync()
        {
            _activeDrawer = "lyrics";
            RightDrawerTitle.Text = "Текст песни";
            QueueViewContainer.Visibility = Visibility.Collapsed;
            LyricsViewContainer.Visibility = Visibility.Visible;
            RightDrawerBorder.Visibility = Visibility.Visible;
            RightDrawerColumn.Width = new GridLength(320);

            if (_currentIndex >= 0 && _currentIndex < _currentSongs.Count)
            {
                var song = _currentSongs[_currentIndex];
                LyricsText.Text = "Поиск текста...";
                string? lyrics = song.Lyrics;
                if (string.IsNullOrWhiteSpace(lyrics))
                {
                    lyrics = await _audioService.GetLyricsForSongAsync(song.Id, song.Title);
                    if (string.IsNullOrWhiteSpace(lyrics) && !string.IsNullOrWhiteSpace(song.LyricsKey))
                    {
                        lyrics = await _audioService.GetTextAsync(song.LyricsKey);
                    }
                    song.Lyrics = lyrics;
                }
                LyricsText.Text = !string.IsNullOrWhiteSpace(lyrics)
                    ? lyrics
                    : $"Для трека «{song.Title}» текст пока не найден.";
            }
            else
            {
                LyricsText.Text = "Сейчас ничего не играет.";
            }
        }

        private void UpdateQueueDrawerUI()
        {
            if (_currentIndex >= 0 && _currentIndex < _currentSongs.Count)
            {
                var cur = _currentSongs[_currentIndex];
                DrawerCurrentTitle.Text = cur.Title;
                DrawerCurrentArtist.Text = cur.Artist;
                DrawerCurrentQuality.Text = _audioService.StreamQualityBadge;

                var nextList = _queue.Skip(_currentIndex + 1).Take(25).ToList();
                DrawerQueueList.ItemsSource = nextList;
            }
            else
            {
                DrawerCurrentTitle.Text = "Ничего не играет";
                DrawerCurrentArtist.Text = "—";
                DrawerQueueList.ItemsSource = null;
            }
        }

        private async void QueueItem_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is SongItem song)
            {
                int idx = _currentSongs.IndexOf(song);
                if (idx >= 0)
                {
                    await PlayAtIndex(idx);
                    UpdateQueueDrawerUI();
                }
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // WASAPI, НАСТРОЙКИ, АНТИСОСЕД
        // ══════════════════════════════════════════════════════════════════════════

        private void HiFiBadge_Click(object sender, MouseButtonEventArgs e)
        {
            string bitPerfect = _audioService.IsBitPerfect ? "Да (Bit-Perfect Direct Passthrough)" : "Включена DSP обработка";
            string excl = _audioService.ExclusiveMode ? "WASAPI Exclusive (Монопольный)" : "WASAPI Shared (Общий микшер)";
            string info = $"Формат потока: {_audioService.StreamQualityBadge}\n" +
                          $"Режим вывода: {excl}\n" +
                          $"Bit-Perfect: {bitPerfect}\n" +
                          $"DSP пресет: {_audioService.ActiveDspPreset}\n" +
                          $"Задержка: 50 мс (Event-driven WASAPI)";

            MessageBox.Show(info, "Параметры аудиопотока Hi-Fi", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void DeviceSelect_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();
            var devices = WindowsAudioDeviceManager.GetOutputDevices();

            var headerItem = new MenuItem { Header = "🔊  Устройства вывода WASAPI:", IsEnabled = false };
            menu.Items.Add(headerItem);

            foreach (var dev in devices)
            {
                var item = new MenuItem
                {
                    Header = $"{dev.DisplayTitle} ({dev.FormatBadge})",
                    IsChecked = _audioService.SelectedDeviceId == dev.Id || (_audioService.SelectedDeviceId == null && dev.IsDefault)
                };
                item.Click += async (_, _) =>
                {
                    _audioService.SetOutputDevice(dev.Id, _audioService.ExclusiveMode);

                    _settings.AudioDeviceId = dev.Id;

                    string? recPreset = PersikMusicService.DetectRecommendedPreset(dev.Name);
                    if (recPreset != null)
                    {
                        _audioService.ApplyDspPreset(recPreset);
                        _settings.DspPreset = recPreset;
                        UpdateDspBadgeUI();
                    }

                    AppSettingsService.Save(_settings);
                    if (_currentIndex >= 0)
                    {
                        await PlayAtIndex(_currentIndex);
                    }
                };
                menu.Items.Add(item);
            }

            menu.Items.Add(new Separator());

            var exclItem = new MenuItem
            {
                Header = "⚡  Монопольный режим (WASAPI Exclusive / Bit-Perfect)",
                IsChecked = _audioService.ExclusiveMode
            };
            exclItem.Click += async (_, _) =>
            {
                _audioService.ExclusiveMode = !_audioService.ExclusiveMode;
                _settings.ExclusiveAudioMode = _audioService.ExclusiveMode;
                AppSettingsService.Save(_settings);
                if (_currentIndex >= 0)
                {
                    await PlayAtIndex(_currentIndex);
                }
            };
            menu.Items.Add(exclItem);

            menu.PlacementTarget = sender as UIElement;
            menu.IsOpen = true;
        }

        private void Mute_Click(object sender, RoutedEventArgs e)
        {
            if (_isMuted)
            {
                _isMuted = false;
                VolumeSlider.Value = _lastNonZeroVolume > 0 ? _lastNonZeroVolume : 0.7;
            }
            else
            {
                _lastNonZeroVolume = (float)VolumeSlider.Value;
                _isMuted = true;
                VolumeSlider.Value = 0;
            }
        }

        private void UpdateFormatBadge()
        {
            if (HiFiBadgeText != null)
            {
                HiFiBadgeText.Text = _audioService.StreamQualityBadge;
            }
            if (HiFiBadgeBorder != null && HiFiBadgeText != null)
            {
                bool isAtmos = (_audioService.ActiveDspPreset is "atmos" or "edifier" || HeadphoneProfile.IsHeadphoneMode(_audioService.ActiveDspPreset)) || (_audioService.HiFiEngine?.EnableDolbyAtmos ?? false);
                if (isAtmos)
                {
                    HiFiBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(56, 229, 255));
                    HiFiBadgeBorder.Background = new SolidColorBrush(Color.FromRgb(15, 34, 50));
                    HiFiBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(56, 229, 255));
                }
                else
                {
                    HiFiBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 138, 61));
                    HiFiBadgeBorder.Background = new SolidColorBrush(Color.FromRgb(38, 33, 28));
                    HiFiBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(255, 170, 108));
                }
            }
            if (_activeDrawer == "queue")
            {
                UpdateQueueDrawerUI();
            }
        }

        private void AntiNeighbor_Click(object sender, RoutedEventArgs e)
            => _antiNeighbor.Toggle();

        private void OnAntiNeighborModeChanged(object? sender, AntiNeighborEventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                NowPlayingTitle.Text = e.IsActive ? "🔥 РЕЖИМ АНТИСОСЕД" : "Persik Hi·Fi";
                AntiNeighborBtn.Opacity = e.IsActive ? 1.0 : 0.8;
            });
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            var window = new SettingsWindow(_audioService) { Owner = this };
            window.ShowDialog();
            ApplySettings();
        }

        private void ApplySettings()
        {
            _settings = AppSettingsService.Load();
            _audioService.SetVolume(_settings.DefaultVolume);
            _audioService.SetOutputDevice(_settings.AudioDeviceId, _settings.ExclusiveAudioMode);
            VolumeSlider.Value = _settings.DefaultVolume;
            ShuffleBtn.Opacity = _settings.Shuffle ? 1.0 : 0.55;
            RepeatBtn.Opacity = _settings.RepeatOne ? 1.0 : 0.55;
            if (!string.IsNullOrWhiteSpace(_settings.DspPreset))
            {
                _audioService.ApplyDspPreset(_settings.DspPreset);
            }
            else
            {
                string? rec = PersikMusicService.DetectRecommendedPreset(_audioService.SelectedDeviceName);
                if (rec != null)
                {
                    _audioService.ApplyDspPreset(rec);
                    _settings.DspPreset = rec;
                }
            }
            UpdateDspBadgeUI();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                if (ResizeMode != ResizeMode.NoResize)
                {
                    WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                }
            }
            else if (e.LeftButton == MouseButtonState.Pressed)
            {
                if (e.OriginalSource is DependencyObject dep)
                {
                    DependencyObject? current = dep;
                    while (current != null && current != sender)
                    {
                        if (current is System.Windows.Controls.TextBox ||
                            current is Wpf.Ui.Controls.TextBox ||
                            current is System.Windows.Controls.Button ||
                            current is Wpf.Ui.Controls.Button ||
                            current is System.Windows.Controls.Primitives.ButtonBase)
                        {
                            return;
                        }
                        current = VisualTreeHelper.GetParent(current);
                    }
                }

                try
                {
                    if (WindowState == WindowState.Maximized)
                    {
                        var point = PointToScreen(e.GetPosition(this));
                        double percentHorizontal = e.GetPosition(this).X / (ActualWidth > 0 ? ActualWidth : 1320);
                        double restoreWidth = RestoreBounds.Width > 0 ? RestoreBounds.Width : 1320;
                        WindowState = WindowState.Normal;
                        Left = point.X - (restoreWidth * percentHorizontal);
                        Top = point.Y - 20;
                    }
                    DragMove();
                }
                catch
                {
                }
            }
        }

        private void Account_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();

            var header = new MenuItem
            {
                Header = _currentUser?.Username ?? "Аккаунт",
                IsEnabled = false,
                FontWeight = FontWeights.SemiBold
            };
            menu.Items.Add(header);
            menu.Items.Add(new Separator());

            var settings = new MenuItem { Header = "⚙  Настройки Hi-Fi" };
            settings.Click += (_, _) =>
            {
                var window = new SettingsWindow(_audioService) { Owner = this };
                window.ShowDialog();
                ApplySettings();
            };
            menu.Items.Add(settings);

            var createPlaylist = new MenuItem { Header = "➕  Создать плейлист" };
            createPlaylist.Click += CreatePlaylist_Click;
            menu.Items.Add(createPlaylist);

            menu.Items.Add(new Separator());

            var logout = new MenuItem { Header = "🚪  Выйти из аккаунта" };
            logout.Click += (_, _) => PerformLogout();
            menu.Items.Add(logout);

            if (sender is FrameworkElement fe)
            {
                fe.ContextMenu = menu;
                menu.PlacementTarget = fe;
            }

            menu.IsOpen = true;
        }

        private void PerformLogout()
        {
            _audioService.Stop();
            _smtc.SetPlaybackStatus(false);
            SessionService.Clear();
            _dbService.SetAccessToken(null);

            var login = new LoginWindow();
            Application.Current.MainWindow = login;
            login.Show();
            Close();
        }

        #region Уведомления (In-App Toast & Windows Native Toast) --------------------

        private DispatcherTimer? _inAppToastTimer;

        public void ShowInAppTrackToast(SongItem song)
        {
            if (song == null) return;
            ShowInAppToast(
                title: "Сейчас играет",
                subtitle: $"{song.Artist} — {song.Title}",
                badge: string.IsNullOrWhiteSpace(song.QualityBadge) ? "Hi-Res" : song.QualityBadge,
                symbol: SymbolRegular.MusicNote224,
                coverPath: song.CoverUrl);
        }

        public void ShowInAppToast(
            string title,
            string subtitle,
            string badge = "",
            SymbolRegular symbol = SymbolRegular.MusicNote224,
            string? coverPath = null)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (InAppToastBorder == null) return;

                InAppToastTitle.Text = title;
                InAppToastSubtitle.Text = subtitle;

                if (!string.IsNullOrWhiteSpace(badge))
                {
                    InAppToastBadge.Text = badge;
                    InAppToastBadgeBorder.Visibility = Visibility.Visible;
                }
                else
                {
                    InAppToastBadgeBorder.Visibility = Visibility.Collapsed;
                }

                if (!string.IsNullOrWhiteSpace(coverPath) && File.Exists(coverPath))
                {
                    try
                    {
                        InAppToastImage.Source = new BitmapImage(new Uri(coverPath));
                        InAppToastImage.Visibility = Visibility.Visible;
                        InAppToastIcon.Visibility = Visibility.Collapsed;
                    }
                    catch
                    {
                        InAppToastImage.Visibility = Visibility.Collapsed;
                        InAppToastIcon.Visibility = Visibility.Visible;
                        InAppToastIcon.Symbol = symbol;
                    }
                }
                else
                {
                    InAppToastImage.Visibility = Visibility.Collapsed;
                    InAppToastIcon.Visibility = Visibility.Visible;
                    InAppToastIcon.Symbol = symbol;
                }

                InAppToastBorder.Visibility = Visibility.Visible;

                // Анимация Slide-In
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var slideIn = new DoubleAnimation(60, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
                var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };

                InAppToastTranslate.BeginAnimation(TranslateTransform.XProperty, slideIn);
                InAppToastBorder.BeginAnimation(UIElement.OpacityProperty, fadeIn);

                // Анимация прогресса полосы
                InAppToastProgress.Value = 100;
                var progressAnim = new DoubleAnimation(100, 0, TimeSpan.FromMilliseconds(3500));
                InAppToastProgress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, progressAnim);

                _inAppToastTimer?.Stop();
                _inAppToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3500) };
                _inAppToastTimer.Tick += (_, _) =>
                {
                    _inAppToastTimer.Stop();
                    DismissInAppToast();
                };
                _inAppToastTimer.Start();
            });
        }

        private void DismissInAppToast()
        {
            if (InAppToastBorder == null || InAppToastBorder.Visibility != Visibility.Visible) return;

            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var slideOut = new DoubleAnimation(0, 80, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            fadeOut.Completed += (_, _) =>
            {
                InAppToastBorder.Visibility = Visibility.Collapsed;
            };

            InAppToastTranslate.BeginAnimation(TranslateTransform.XProperty, slideOut);
            InAppToastBorder.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }

        private void CloseInAppToast_Click(object sender, RoutedEventArgs e)
        {
            _inAppToastTimer?.Stop();
            DismissInAppToast();
        }

        private void InAppToast_Click(object sender, MouseButtonEventArgs e)
        {
            DismissInAppToast();
            BottomCover_Click(sender, e);
        }

        #endregion

        private static void ShowError(string msg) =>
            MessageBox.Show(msg, "Persik Music", MessageBoxButton.OK, MessageBoxImage.Warning);

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            _progressTimer.Stop();
            _sleepCountdownTimer.Stop();
            _searchDebounce?.Cancel();
            _antiNeighbor.Dispose();
            _smtc.Dispose();
        }
    }

    public class ArtistGroupItem
    {
        public string Name { get; set; } = string.Empty;
        public int TrackCount { get; set; }
        public string TrackCountFormatted => $"{TrackCount} {GetTrackWord(TrackCount)}";
        public string? CoverUrl { get; set; }
        public List<SongItem> Songs { get; set; } = new();

        private static string GetTrackWord(int count)
        {
            int rem100 = count % 100;
            int rem10 = count % 10;
            if (rem100 is >= 11 and <= 19) return "треков";
            if (rem10 == 1) return "трек";
            if (rem10 is >= 2 and <= 4) return "трека";
            return "треков";
        }
    }

    public class AlbumGroupItem
    {
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public int TrackCount { get; set; }
        public string TrackCountFormatted => $"{TrackCount} {GetTrackWord(TrackCount)}";
        public string? CoverUrl { get; set; }
        public string QualityBadge { get; set; } = "FLAC 24-bit";
        public List<SongItem> Songs { get; set; } = new();

        private static string GetTrackWord(int count)
        {
            int rem100 = count % 100;
            int rem10 = count % 10;
            if (rem100 is >= 11 and <= 19) return "треков";
            if (rem10 == 1) return "трек";
            if (rem10 is >= 2 and <= 4) return "трека";
            return "треков";
        }
    }

    public class PlaylistCardItem
    {
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string? CoverUrl { get; set; }
        public List<SongItem> Songs { get; set; } = new();
        public Playlist? UserPlaylist { get; set; }
    }
}

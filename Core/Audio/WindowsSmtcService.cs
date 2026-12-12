using System;
using System.IO;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;

namespace PersikMusic.Core.Audio
{
    /// <summary>
    /// Интеграция с системными медиа-клавишами и оверлеем Windows 11 (SMTC) для WPF-окна.
    /// Требует TargetFramework вида net8.0-windows10.0.19041.0 (Windows SDK projection).
    /// </summary>
    [SupportedOSPlatform("windows10.0.19041.0")]
    public sealed class WindowsSmtcService : IDisposable
    {
        private SystemMediaTransportControls? _smtc;
        private bool _isInitialized;
        private int _metadataVersion;
        private Action<Action>? _dispatch;

        public event Action? PlayRequested;
        public event Action? PauseRequested;
        public event Action? StopRequested;
        public event Action? NextRequested;
        public event Action? PreviousRequested;
        public event Action<TimeSpan>? SeekRequested;

        public bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

        /// <summary>Вызывать из UI-потока.</summary>
        public void Initialize(IntPtr hwnd, Action<Action> dispatch)
        {
            if (!IsSupported || _isInitialized || hwnd == IntPtr.Zero)
                return;

            try
            {
                // Раньше здесь был Type.GetTypeFromCLSID(<IID интерфейса>) — это не CLSID,
                // объект не создавался, и SMTC молча не работал вообще никогда.
                // Windows SDK projection даёт готовый интероп-хелпер.
                _smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
                _dispatch = dispatch;

                _smtc.IsEnabled = true;
                _smtc.IsPlayEnabled = true;
                _smtc.IsPauseEnabled = true;
                _smtc.IsStopEnabled = true;
                _smtc.IsNextEnabled = true;
                _smtc.IsPreviousEnabled = true;
                _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;

                _smtc.ButtonPressed += OnSmtcButtonPressed;
                _smtc.PlaybackPositionChangeRequested += OnPositionChangeRequested;
                _isInitialized = true;
            }
            catch
            {
                // SMTC опционален: без него плеер работает как обычно
                _smtc = null;
            }
        }

        private void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
        {
            var button = args.Button;
            RunOnUi(() =>
            {
                switch (button)
                {
                    case SystemMediaTransportControlsButton.Play: PlayRequested?.Invoke(); break;
                    case SystemMediaTransportControlsButton.Pause: PauseRequested?.Invoke(); break;
                    case SystemMediaTransportControlsButton.Stop: StopRequested?.Invoke(); break;
                    case SystemMediaTransportControlsButton.Next: NextRequested?.Invoke(); break;
                    case SystemMediaTransportControlsButton.Previous: PreviousRequested?.Invoke(); break;
                }
            });
        }

        private void OnPositionChangeRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
        {
            var pos = args.RequestedPlaybackPosition;
            RunOnUi(() => SeekRequested?.Invoke(pos));
        }

        // BeginInvoke вместо Invoke: SMTC-поток не блокируется, взаимных дедлоков с UI нет.
        private void RunOnUi(Action action) => _dispatch?.Invoke(action);

        public void SetPlaybackStatus(bool isPlaying)
        {
            if (_smtc == null) return;
            try
            {
                _smtc.PlaybackStatus = isPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            }
            catch { }
        }

        public void SetStopped()
        {
            if (_smtc == null) return;
            try { _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped; } catch { }
        }

        /// <summary>Прогресс-бар в оверлее Windows 11. Вызывать раз в 1–2 секунды.</summary>
        public void UpdateTimeline(TimeSpan position, TimeSpan duration)
        {
            if (_smtc == null || duration <= TimeSpan.Zero) return;
            try
            {
                if (position < TimeSpan.Zero) position = TimeSpan.Zero;
                if (position > duration) position = duration;

                _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
                {
                    StartTime = TimeSpan.Zero,
                    MinSeekTime = TimeSpan.Zero,
                    Position = position,
                    MaxSeekTime = duration,
                    EndTime = duration
                });
            }
            catch { }
        }

        public void UpdateMetadata(string title, string artist, string? coverPath = null)
            => _ = UpdateMetadataAsync(title, artist, coverPath);

        /// <summary>
        /// Текст применяется сразу, обложка подгружается асинхронно (раньше .GetResult() на UI-потоке
        /// мог подвешивать интерфейс). Версия защищает от «чужой» обложки при быстром листании треков.
        /// </summary>
        public async Task UpdateMetadataAsync(string title, string artist, string? coverPath = null)
        {
            if (_smtc == null) return;

            int version = System.Threading.Interlocked.Increment(ref _metadataVersion);

            try
            {
                var updater = _smtc.DisplayUpdater;
                updater.Type = MediaPlaybackType.Music;
                updater.MusicProperties.Title = string.IsNullOrWhiteSpace(title) ? "Persik Music" : title;
                updater.MusicProperties.Artist = string.IsNullOrWhiteSpace(artist) ? "Persik Cloud" : artist;
                updater.Thumbnail = null;
                updater.Update();

                if (string.IsNullOrWhiteSpace(coverPath) || !File.Exists(coverPath))
                    return;

                var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(coverPath)).AsTask().ConfigureAwait(false);

                if (version != _metadataVersion || _smtc == null)
                    return;

                var current = _smtc.DisplayUpdater;
                current.Thumbnail = RandomAccessStreamReference.CreateFromFile(file);
                current.Update();
            }
            catch { }
        }

        public void Dispose()
        {
            var smtc = _smtc;
            _smtc = null;
            _dispatch = null;
            _isInitialized = false;

            if (smtc == null) return;

            try
            {
                smtc.ButtonPressed -= OnSmtcButtonPressed;
                smtc.PlaybackPositionChangeRequested -= OnPositionChangeRequested;
                smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
                smtc.DisplayUpdater.ClearAll();
                smtc.DisplayUpdater.Update();
                smtc.IsEnabled = false;
            }
            catch { }
        }
    }
}

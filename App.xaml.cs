using PersikMusic.Core;
using PersikMusic.Core.Diagnostics;
using PersikMusic.Core.Networking;
using PersikMusic.Models;
using PersikMusic.Services;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Shell;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
// Wpf.Ui.Controls НЕ подключаем через using — там свой MessageBoxButton,
// который конфликтует с System.Windows.MessageBoxButton.

namespace PersikMusic
{
    [SupportedOSPlatform("windows")]
    public partial class App : Application
    {
        // ─────────────────────────────────────────
        // МУЗЫКАЛЬНЫЙ СЕРВИС (единственный на всё приложение)
        // Создаётся тут, окна берут готовый инстанс через App.MusicService,
        // а не плодят свои — иначе каждое окно держит свой WasapiOut/S3-клиент.
        // ─────────────────────────────────────────
        public static PersikMusicService MusicService { get; private set; } = null!;

        protected override async void OnStartup(StartupEventArgs e)
        {
            ErrorHandler.Initialize();
            NetworkBootstrap.Initialize();
            base.OnStartup(e);

            // Живём пока открыто хоть одно окно
            ShutdownMode = ShutdownMode.OnLastWindowClose;

            // Создаём и инициализируем сервис ДО стартового окна
            if (!InitializeMusicService())
                return;

            // Mica работает только на Windows 11 22621+. Если жёстко задать Mica
            // без проверки, WPF-UI на Windows 10 не откатывается сам.
            var backdrop = WindowBackdrop.IsSupported(WindowBackdropType.Mica)
                ? WindowBackdropType.Mica
                : WindowBackdropType.None;

            ApplicationThemeManager.Apply(
                ApplicationTheme.Dark,
                backdrop,
                updateAccent: true);

            Window startupWindow = await ResolveStartupWindowAsync();

            MainWindow = startupWindow;
            startupWindow.Show();

            ConfigureWindowsJumpList();
            ConfigureWindowsProtocol();
            if (startupWindow is MainWindow mainWindow)
            {
                await mainWindow.Dispatcher.InvokeAsync(() =>
                    mainWindow.HandleExternalMediaCommand(Environment.GetCommandLineArgs()));
            }
        }

        // ─────────────────────────────────────────
        // ОПРЕДЕЛЯЕМ СТАРТОВОЕ ОКНО
        // Мгновенный вход в приложение без ввода переменных и логинов
        // ─────────────────────────────────────────
        private static async Task<Window> ResolveStartupWindowAsync()
        {
            var savedSession = SessionService.LoadSession();
            if (savedSession != null && !string.IsNullOrWhiteSpace(savedSession.Username))
            {
                try
                {
                    BackendApiClient.Instance.SetAccessToken(savedSession.AccessToken);
                    User? user = await BackendApiClient.Instance.GetCurrentUserAsync();
                    if (user != null)
                    {
                        var main = new MainWindow();
                        main.SetUser(user);
                        return main;
                    }
                }
                catch
                {
                    // Fallback to login window if session failed
                }
            }

            // Открываем обновлённый экран входа / регистрации
            return new LoginWindow();
        }

        private static void ConfigureWindowsJumpList()
        {
            if (!OperatingSystem.IsWindows())
                return;

            try
            {
                string? executable = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(executable))
                    return;

                var jumpList = new JumpList();
                jumpList.JumpItems.Add(new JumpTask
                {
                    Title = "Воспроизведение / Пауза",
                    Description = "Переключить воспроизведение Persik Music",
                    ApplicationPath = executable,
                    Arguments = "--play-pause",
                    IconResourcePath = executable
                });
                jumpList.JumpItems.Add(new JumpTask
                {
                    Title = "Следующий трек",
                    Description = "Перейти к следующему треку",
                    ApplicationPath = executable,
                    Arguments = "--next",
                    IconResourcePath = executable
                });
                jumpList.JumpItems.Add(new JumpTask
                {
                    Title = "Предыдущий трек",
                    Description = "Вернуться к предыдущему треку",
                    ApplicationPath = executable,
                    Arguments = "--previous",
                    IconResourcePath = executable
                });

                jumpList.ShowFrequentCategory = true;
                jumpList.ShowRecentCategory = false;
                JumpList.SetJumpList(Current, jumpList);
                jumpList.Apply();
            }
            catch
            {
                // Jump List is optional and unavailable in some shell/security configurations.
            }
        }

        private static void ConfigureWindowsProtocol()
        {
            if (!OperatingSystem.IsWindows())
                return;

            try
            {
                string? executable = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(executable))
                    return;

                using RegistryKey? classes = Registry.CurrentUser.CreateSubKey("Software\\Classes\\persikmusic");
                if (classes == null)
                    return;

                classes.SetValue("", "URL:Persik Music Protocol");
                classes.SetValue("URL Protocol", "");

                using RegistryKey? command = classes.CreateSubKey("shell\\open\\command");
                command?.SetValue("", $"\"{executable}\" \"%1\"");
            }
            catch
            {
                // URI registration is optional and can be blocked by policy.
            }
        }

        // ─────────────────────────────────────────
        // МУЗЫКАЛЬНЫЙ СЕРВИС: СОЗДАНИЕ + ИНИЦИАЛИЗАЦИЯ
        // ─────────────────────────────────────────
        private bool InitializeMusicService()
        {
            try
            {
                // Check if S3 is configured
                bool hasS3Config = !string.IsNullOrWhiteSpace(AppSecrets.S3Bucket) &&
                                   !string.IsNullOrWhiteSpace(AppSecrets.S3Endpoint);

                var s3Config = new S3Config
                {
                    Bucket = AppSecrets.S3Bucket,
                    Endpoint = AppSecrets.S3Endpoint,
                    Region = AppSecrets.S3Region
                };

                MusicService = new PersikMusicService(s3Config);

                // Try to initialize S3, but don't crash if it's not configured
                try
                {
                    MusicService.Initialize();
                }
                catch (Exception ex) when (!hasS3Config)
                {
                    // S3 not configured - this is OK, we'll work offline
                    System.Diagnostics.Debug.WriteLine($"S3 not configured (optional): {ex.Message}");
                }

                return true;
            }
            catch (System.Exception ex)
            {
                System.Windows.MessageBox.Show(
                    $"Ошибка инициализации музыкального сервиса.\n\n{ex.Message}",
                    "Критическая ошибка",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);

                Shutdown();
                return false;
            }
        }

        // Освобождаем WasapiOut/S3-клиент при закрытии последнего окна
        protected override void OnExit(ExitEventArgs e)
        {
            MusicService?.Dispose();
            base.OnExit(e);
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace PersikMusic.Core.Diagnostics
{
    /// <summary>
    /// Единая точка обработки ошибок приложения.
    /// Регистрирует глобальные хендлеры (Dispatcher, TaskScheduler, AppDomain),
    /// пишет в лог-файл, пробрасывает в debug-консоль.
    /// UI-диалоги показываем только для критических ошибок —
    /// обычные ошибки тихо логируются чтобы не дёргать пользователя.
    /// </summary>
    public static class ErrorHandler
    {
        private static readonly object LogLock = new();
        private static string? _logFilePath;
        private static bool _initialized;

        public static void Initialize()
        {
            if (_initialized)
                return;
            _initialized = true;

            try
            {
                var logDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PersikMusic",
                    "Logs");
                Directory.CreateDirectory(logDir);
                _logFilePath = Path.Combine(
                    logDir,
                    $"persik-{DateTime.Now:yyyy-MM-dd}.log");
            }
            catch
            {
                _logFilePath = null;
            }

            if (Application.Current != null)
            {
                Application.Current.DispatcherUnhandledException += OnDispatcherUnhandledException;
            }

            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        }

        public static void Report(Exception exception, string? context = null, bool showToUser = false)
        {
            var message = FormatMessage(exception, context);
            WriteToLog(message);
            Debug.WriteLine(message);

            if (showToUser)
            {
                TryShowMessage(exception, context);
            }
        }

        public static void Report(string message, string? context = null)
        {
            var line = FormatMessage(message, context);
            WriteToLog(line);
            Debug.WriteLine(line);
        }

        private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Report(e.Exception, "Dispatcher");
            // Не убиваем приложение из-за одной UI-ошибки
            e.Handled = true;
        }

        private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            Report(e.Exception, "TaskScheduler.Unobserved");
            e.SetObserved();
        }

        private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex)
            {
                Report(ex, "AppDomain.Unhandled", showToUser: false);
            }
        }

        private static string FormatMessage(Exception ex, string? context)
        {
            var sb = new StringBuilder();
            sb.Append('[').Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append("] ");
            sb.Append("[ERROR]");
            if (!string.IsNullOrEmpty(context))
                sb.Append(" [").Append(context).Append(']');
            sb.Append(' ').Append(ex.GetType().Name).Append(": ").Append(ex.Message);
            if (ex.StackTrace != null)
                sb.AppendLine().Append(ex.StackTrace);
            if (ex.InnerException != null)
                sb.AppendLine().Append("  Inner: ").Append(ex.InnerException.Message);
            return sb.ToString();
        }

        private static string FormatMessage(string message, string? context)
        {
            return $"[{DateTime.Now:HH:mm:ss.fff}] [INFO]" +
                   (context != null ? $" [{context}]" : string.Empty) +
                   $" {message}";
        }

        private static void WriteToLog(string message)
        {
            if (_logFilePath == null)
                return;

            try
            {
                lock (LogLock)
                {
                    File.AppendAllText(_logFilePath, message + Environment.NewLine);
                }
            }
            catch
            {
                // Лог не должен ронять приложение
            }
        }

        private static void TryShowMessage(Exception ex, string? context)
        {
            try
            {
                var caption = context != null ? $"Persik Music — {context}" : "Persik Music";
                System.Windows.MessageBox.Show(
                    ex.Message,
                    caption,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch
            {
            }
        }
    }
}

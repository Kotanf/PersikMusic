using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security;
using PersikMusic.Models;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace PersikMusic.Core.Notifications
{
    [SupportedOSPlatform("windows10.0.19041.0")]
    public static class ToastNotificationService
    {
        private const string AppId = "PersikMusic.HiFi";

        /// <summary>
        /// Отправляет нативное Windows 10 / 11 Toast-уведомление в Центр уведомлений при смене трека.
        /// </summary>
        public static void ShowTrackToast(SongItem song)
        {
            if (song == null || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                return;

            try
            {
                string safeTitle = SecurityElement.Escape(song.Title ?? "Без названия");
                string safeArtist = SecurityElement.Escape(song.Artist ?? "Неизвестный исполнитель");
                string safeQuality = SecurityElement.Escape(string.IsNullOrWhiteSpace(song.QualityBadge) ? "Hi-Res Audio" : song.QualityBadge);

                string imageXml = string.Empty;
                if (!string.IsNullOrWhiteSpace(song.CoverUrl) && File.Exists(song.CoverUrl))
                {
                    string safePath = SecurityElement.Escape(song.CoverUrl);
                    imageXml = $"<image placement=\"appLogoOverride\" hint-crop=\"circle\" src=\"{safePath}\"/>";
                }

                string toastXml = $@"
<toast scenario=""reminder"">
    <visual>
        <binding template=""ToastGeneric"">
            <text hint-maxLines=""1"">{safeTitle}</text>
            <text hint-maxLines=""1"">{safeArtist}</text>
            <text hint-maxLines=""1"">🎵 {safeQuality}</text>
            {imageXml}
        </binding>
    </visual>
    <audio silent=""true""/>
</toast>";

                var xmlDoc = new XmlDocument();
                xmlDoc.LoadXml(toastXml);

                var toast = new ToastNotification(xmlDoc)
                {
                    ExpirationTime = DateTimeOffset.Now.AddSeconds(5),
                    Priority = ToastNotificationPriority.Default
                };

                // В распакованных Win32 приложениях пытаемся отправить через AppId или дефолтный notifier
                try
                {
                    var notifier = ToastNotificationManager.CreateToastNotifier(AppId);
                    notifier.Show(toast);
                }
                catch
                {
                    var defaultNotifier = ToastNotificationManager.CreateToastNotifier();
                    defaultNotifier.Show(toast);
                }
            }
            catch
            {
                // Нативные Toast-уведомления опциональны (если Центр действий отключен или режим «Не беспокоить»)
            }
        }
    }
}

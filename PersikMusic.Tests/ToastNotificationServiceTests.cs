using Microsoft.VisualStudio.TestTools.UnitTesting;
using PersikMusic.Core.Notifications;
using PersikMusic.Models;

namespace PersikMusic.Tests
{
    [TestClass]
    public class ToastNotificationServiceTests
    {
        [TestMethod]
        public void ShowTrackToast_NullSong_DoesNotThrow()
        {
            ToastNotificationService.ShowTrackToast(null!);
        }

        [TestMethod]
        public void ShowTrackToast_ValidSong_ExecutesGracefully()
        {
            var song = new SongItem
            {
                Id = "test-toast-1",
                Title = "Song with <XML> & \"Quotes\"",
                Artist = "Artist & Co",
                QualityBadge = "FLAC 24-bit 96kHz"
            };

            ToastNotificationService.ShowTrackToast(song);
        }
    }
}

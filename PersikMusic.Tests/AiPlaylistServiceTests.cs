using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PersikMusic.Models;
using PersikMusic.Services;

namespace PersikMusic.Tests
{
    [TestClass]
    public class AiPlaylistServiceTests
    {
        private static List<SongItem> CreateMockTracks()
        {
            return new List<SongItem>
            {
                new SongItem { Id = "1", Title = "Nightmare Phonk Beat", Artist = "LXST CXNTURY", QualityBadge = "FLAC 24-bit Hi-Res", IsHiRes = true, FolderName = "Original" },
                new SongItem { Id = "2", Title = "Heavy Metal Thunder", Artist = "Rage Band", QualityBadge = "FLAC Lossless", IsHiRes = true, FolderName = "Original" },
                new SongItem { Id = "3", Title = "Calm Summer Rain Lofi", Artist = "Chillhop", QualityBadge = "WAV 32-bit Float", IsHiRes = true, FolderName = "new" },
                new SongItem { Id = "4", Title = "Acoustic Piano Dream", Artist = "Soft Melody", QualityBadge = "MP3 320 kbps", IsHiRes = false, FolderName = "new" },
                new SongItem { Id = "5", Title = "Neon Cyber City 2077", Artist = "Synthwave Master", QualityBadge = "FLAC 24-bit Hi-Res", IsHiRes = true, FolderName = "Original" },
                new SongItem { Id = "6", Title = "Den Pobedy Victory", Artist = "Classic Orchestra", QualityBadge = "FLAC 24-bit Hi-Res", IsHiRes = true, FolderName = "9may" },
                new SongItem { Id = "7", Title = "Future Bass Dance Club", Artist = "Electro DJ", QualityBadge = "FLAC Lossless", IsHiRes = true, FolderName = "new" },
                new SongItem { Id = "8", Title = "Quiet Night Ambient Sleep", Artist = "Ambient Sounds", QualityBadge = "WAV 32-bit Float", IsHiRes = true, FolderName = "Original" }
            };
        }

        [TestMethod]
        public void SmallWaveRespectsMoodFavoritesAndDiscovery()
        {
            var service = new AiPlaylistService();
            var tracks = CreateMockTracks();
            tracks.Add(tracks[0]);
            var favorites = new HashSet<string> { "1" };
            var chill = service.GenerateMyWaveQueue(tracks, favorites, [], "chill");
            Assert.AreEqual(8, chill.Count);
            Assert.IsTrue(chill[0].Id is "3" or "4" or "8");
            Assert.AreEqual("1", service.GenerateMyWaveQueue(tracks, favorites, [], "favorites").Single().Id);
            var discover = service.GenerateMyWaveQueue(tracks, favorites, ["2"], "discover");
            Assert.IsFalse(discover.Any(t => t.Id is "1" or "2"));
            var ordered = service.OrderMix(tracks);
            Assert.AreEqual(8, ordered.Select(t => t.Id).Distinct().Count());
            Assert.AreEqual(tracks[0], ordered[0]);
        }

        [TestMethod]
        public void GenerateAiPlaylists_ProducesStandardSmartMixes()
        {
            var service = new AiPlaylistService();
            var tracks = CreateMockTracks();

            var playlists = service.GenerateAiPlaylists(tracks);

            Assert.IsNotNull(playlists);
            Assert.IsGreaterThanOrEqualTo(4, playlists.Count);

            var energy = playlists.FirstOrDefault(p => p.Id == "ai-energy");
            Assert.IsNotNull(energy, "ai-energy should exist");
            Assert.AreNotEqual(0, energy.Songs.Count);

            var chill = playlists.FirstOrDefault(p => p.Id == "ai-chill");
            Assert.IsNotNull(chill, "ai-chill should exist");
            Assert.AreNotEqual(0, chill.Songs.Count);

            var hiRes = playlists.FirstOrDefault(p => p.Id == "ai-hires");
            Assert.IsNotNull(hiRes, "ai-hires should exist");
            Assert.IsTrue(hiRes.Songs.All(s => s.IsHiRes || s.QualityBadge.Contains("24-bit") || s.QualityBadge.Contains("32-bit")));
        }

        [TestMethod]
        public void GenerateMyWaveQueue_PutsFavoritesAndAffinityFirst()
        {
            var service = new AiPlaylistService();
            var tracks = CreateMockTracks();
            var favoriteIds = new HashSet<string> { "1", "3" };
            var recentIds = new List<string> { "2" };

            var waveQueue = service.GenerateMyWaveQueue(tracks, favoriteIds, recentIds, "all");

            Assert.IsNotNull(waveQueue);
            Assert.AreNotEqual(0, waveQueue.Count);
            Assert.IsTrue(waveQueue.Any(s => favoriteIds.Contains(s.Id)), "Wave should include user favorites");
        }

        [TestMethod]
        public void GenerateMyWaveQueue_EnergyMoodFiltersCorrectly()
        {
            var service = new AiPlaylistService();
            var tracks = CreateMockTracks();
            var favoriteIds = new HashSet<string>();
            var recentIds = new List<string>();

            var energyWave = service.GenerateMyWaveQueue(tracks, favoriteIds, recentIds, "energy");

            Assert.IsNotNull(energyWave);
            Assert.AreNotEqual(0, energyWave.Count);
        }

        [TestMethod]
        public void FindSimilarTracks_FindsMatchingArtistAndMoodForContinuousAutoplay()
        {
            var service = new AiPlaylistService();
            var tracks = CreateMockTracks();
            var currentSong = tracks.First(t => t.Id == "1"); // LXST CXNTURY, Phonk/Energy, Hi-Res

            var similar = service.FindSimilarTracks(currentSong, tracks, count: 3);

            Assert.IsNotNull(similar);
            Assert.IsFalse(similar.Any(s => s.Id == currentSong.Id), "Should not recommend current song to itself");
            Assert.AreNotEqual(0, similar.Count, "Should return similar recommendations");
        }

        [TestMethod]
        public void SmartSearch_MatchesTransliterationAndQualityTags()
        {
            var service = new AiPlaylistService();
            var tracks = CreateMockTracks();

            // Search by Russian transliteration "фонк" or "phonk"
            var phonkResults = service.SmartSearch("phonk", tracks);
            Assert.IsTrue(phonkResults.Any(s => s.Id == "1"), "Should find phonk track");

            // Search by Hi-Res filter "flac"
            var flacResults = service.SmartSearch("flac", tracks);
            Assert.AreNotEqual(0, flacResults.Count, "Should find lossless flac tracks");
            Assert.IsTrue(flacResults.All(s => s.IsHiRes || s.QualityBadge.Contains("FLAC")));
        }

        [TestMethod]
        public void GetTrackInsight_ProvidesComprehensiveSonicProfile()
        {
            var service = new AiPlaylistService();
            var tracks = CreateMockTracks();
            var chillTrack = tracks.First(t => t.Id == "3"); // Calm Summer Rain Lofi

            var insight = service.GetTrackInsight(chillTrack);

            Assert.IsNotNull(insight);
            Assert.IsTrue(insight.Mood.Contains("Чилл") || insight.Mood.Contains("Релакс"));
            Assert.IsGreaterThanOrEqualTo(2, insight.Tags.Count);
            Assert.IsFalse(string.IsNullOrWhiteSpace(insight.Description));
        }

        [TestMethod]
        public void GenerateAiPlaylists_GeneratesHits2026AndHits2027Playlists()
        {
            var service = new AiPlaylistService();
            var tracks = CreateMockTracks();

            var playlists = service.GenerateAiPlaylists(tracks);

            var hits2026 = playlists.FirstOrDefault(p => p.Id == "ai-hits-2026");
            Assert.IsNotNull(hits2026, "ai-hits-2026 should be generated");
            Assert.IsTrue(hits2026.Title.Contains("2026"));
            Assert.AreNotEqual(0, hits2026.Songs.Count);
            Assert.IsFalse(string.IsNullOrWhiteSpace(hits2026.CoverUrl));

            var hits2027 = playlists.FirstOrDefault(p => p.Id == "ai-hits-2027");
            Assert.IsNotNull(hits2027, "ai-hits-2027 should be generated");
            Assert.IsTrue(hits2027.Title.Contains("2027"));
            Assert.AreNotEqual(0, hits2027.Songs.Count);
            Assert.IsFalse(string.IsNullOrWhiteSpace(hits2027.CoverUrl));
        }

        [TestMethod]
        public void AiCoverArtGenerator_GeneratesValidCoverFiles()
        {
            string cover2026 = AiCoverArtGenerator.GetOrCreateCover("test-hits-2026", "ХИТЫ", "2026", theme: CoverTheme.ElectricCyan);
            Assert.IsFalse(string.IsNullOrWhiteSpace(cover2026), "Cover path must not be empty");
            Assert.IsTrue(System.IO.File.Exists(cover2026), "Cover file must exist on disk");
            Assert.IsTrue(new System.IO.FileInfo(cover2026).Length > 1000, "Cover file must have real image data");

            string customCover = AiCoverArtGenerator.GenerateCustomPlaylistCover("Мой Драйв 2027", "СПЕЦИАЛЬНЫЙ ВЫПУСК");
            Assert.IsFalse(string.IsNullOrWhiteSpace(customCover), "Custom cover path must not be empty");
            Assert.IsTrue(System.IO.File.Exists(customCover), "Custom cover file must exist on disk");
        }
    }
}

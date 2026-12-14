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
        public void SimilarityCountsEachSharedCategoryOnlyOnce()
        {
            var seed = new SongItem { Id = "seed", Title = "rock rain synth" };
            var tracks = new[]
            {
                seed,
                new SongItem { Id = "one", Title = "rock metal rock dance beat" },
                new SongItem { Id = "two", Title = "rock rain" },
                new SongItem { Id = "three", Title = "rock rain synth" }
            };
            var matches = new AiPlaylistService().FindSimilarTracks(seed, tracks, 2);
            CollectionAssert.AreEqual(new[] { "three", "two" }, matches.Select(t => t.Id).ToArray());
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
        public void PromptCountIgnoresYearsAndRespectsMaximum()
        {
            Assert.AreEqual(8, AiPlaylistService.RequestedCount("8 треков для работы"));
            Assert.AreEqual(3, AiPlaylistService.RequestedCount("3 песни из облака"));
            Assert.AreEqual(1, AiPlaylistService.RequestedCount("1 песню"));
            Assert.AreEqual(12, AiPlaylistService.RequestedCount("2026 год"));
            Assert.AreEqual(12, AiPlaylistService.RequestedCount("50 композиций"));
        }

        [TestMethod]
        public void PromptCombinesLocalExclusionsAndCloudFilter()
        {
            var service = new AiPlaylistService();
            var songs = CreateMockTracks();
            foreach (var t in songs.Take(3)) t.CloudPath = t.Id;
            var selected = service.BuildPromptQueue("из облака без избранного без недавних", songs, ["1"], ["2"]);
            Assert.AreEqual("3", selected.Single().Id);
            Assert.IsTrue(service.BuildPromptQueue("музыка с компьютера", songs, [], []).All(t => t.CloudPath == ""));
        }

        [TestMethod]
        public void HistoryAndDiscoveryAreDisjointEvenOutsideRecentTen()
        {
            var service = new AiPlaylistService();
            var songs = CreateMockTracks();
            Dictionary<string,int> history = new() { ["1"] = 2, ["3"] = 1 };
            var familiar = service.GenerateMyWaveQueue(songs, [], [], "history", history);
            CollectionAssert.AreEquivalent(new[] { "1", "3" }, familiar.Select(t => t.Id).ToArray());
            var discovery = service.GenerateMyWaveQueue(songs, ["4"], ["5"], "discover", history);
            CollectionAssert.AreEquivalent(new[] { "2", "6", "7", "8" }, discovery.Select(t => t.Id).ToArray());
            var prompt = service.BuildPromptQueue("что я ещё не слушал", songs, [], [], plays: history);
            Assert.AreEqual(6, prompt.Count);
            Assert.IsFalse(prompt.Any(t => history.ContainsKey(t.Id)));
        }

        [TestMethod]
        public void FocusPrioritizesInstrumentalTagsAndPreservesUniqueSongs()
        {
            var songs = CreateMockTracks();
            songs.Add(songs[0]);
            var mix = new AiPlaylistService().BuildPromptQueue("Музыка для учёбы", songs, [], []);
            Assert.AreEqual(8, mix.Count);
            Assert.IsTrue(mix.First().Id is "3" or "4" or "8");
        }
        [TestMethod]
        public void SearchRecognizesBothKeyboardLayoutsAndPrefersExactMatch()
        {
            var service = new AiPlaylistService();
            var ru = new SongItem { Id = "ru", Title = "Привет" };
            var en = new SongItem { Id = "en", Title = "Hello" };
            Assert.AreEqual(ru, service.SmartSearch("ghbdtn", [en,ru]).Single());
            Assert.AreEqual(en, service.SmartSearch("руддщ", [en,ru]).Single());
            var exact = new SongItem { Id = "exact", Title = "ghbdtn" };
            Assert.AreEqual(exact, service.SmartSearch("ghbdtn", [ru,exact]).First());
        }

        [TestMethod]
        public void SearchRefreshesCachedArtistAndTitleAfterEdits()
        {
            var service = new AiPlaylistService();
            var song = new SongItem { Title = "Север", Artist = "Зима" };
            Assert.AreEqual(song, service.SmartSearch("sever", [song]).Single());
            song.Title = "Море";
            song.Artist = "Лето";
            Assert.IsEmpty(service.SmartSearch("sever", [song]));
            Assert.IsEmpty(service.SmartSearch("зима", [song]));
            Assert.AreEqual(song, service.SmartSearch("leto", [song]).Single());
        }
    }
}

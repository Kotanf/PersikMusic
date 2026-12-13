using System.IO;
using PersikMusic.Core;
using PersikMusic.Core.Networking;
using PersikMusic.Models;
using PersikMusic.Services;

namespace PersikMusic.Tests;

[TestClass]
public sealed class MigrationRegressionTests
{
    [TestMethod]
    public void CloudFolderShortcutsIncludeEmptyFoldersAndAllowOnlyExpectedResourceTypes()
    {
        CollectionAssert.AreEqual(new[] { "9may", "ALL", "Original", "Pictures", "Tekts", "new" }, CloudFolders.Listed.ToArray());
        Assert.IsTrue(CloudFolders.IsResource("Pictures", "Pictures/folder/cover.png"));
        Assert.IsTrue(CloudFolders.IsResource("Tekts", "Tekts/song_tekst.json"));
        Assert.IsFalse(CloudFolders.IsResource("Tekts", "Tekts/../config.json"));
        Assert.IsFalse(CloudFolders.IsResource("Pictures", "PicturesBackup/cover.png"));
        Assert.IsFalse(CloudFolders.IsResource("ALL", "ALL/cover.png"));
        Assert.IsFalse(CloudFolders.IsResource("Pictures", "Pictures/song.psc"));
    }

    [TestMethod]
    public void MusicFolderViewMatchesOnlyTheFourExactTopLevelPrefixes()
    {
        Assert.IsTrue(CloudFolders.IsInMusicFolders("ALL/song.psc"));
        Assert.IsTrue(CloudFolders.IsInMusicFolders("Original/nested/song.flac"));
        Assert.IsTrue(CloudFolders.IsInMusicFolders("new/song.aac"));
        Assert.IsTrue(CloudFolders.IsInMusicFolders("9may/song.wav"));
        Assert.IsFalse(CloudFolders.IsInMusicFolders("newer/song.psc"));
        Assert.IsFalse(CloudFolders.IsInMusicFolders("all/song.psc"));
        Assert.IsFalse(CloudFolders.IsInMusicFolders("Pictures/cover.png"));
        Assert.IsFalse(CloudFolders.IsInMusicFolders("9may/"));
    }

    [TestMethod]
    public void PromptQueueRespectsBothCloudAndFavoritesConstraints()
    {
        var recommendations = new AiPlaylistService();
        SongItem[] tracks =
        [
            new() { Id = "one", Title = "Вечер", CloudPath = "one.psc" },
            new() { Id = "two", Title = "Вечер в облаке", CloudPath = "two.psc" },
            new() { Id = "three", Title = "Вечер на ПК" }
        ];

        var queue = recommendations.BuildPromptQueue("Спокойная музыка из избранного из облака",
            tracks, new HashSet<string> { "one", "three" }, []);
        Assert.AreEqual("one", queue.Single().Id);
        Assert.IsEmpty(recommendations.BuildPromptQueue("Из избранного", tracks, [], []));
    }

    [TestMethod]
    public async Task PlaylistCreationSavesAllPickedTracksInOrder()
    {
        string path = Path.Combine(Path.GetTempPath(), $"persik-test-{Guid.NewGuid():N}.json");
        try
        {
            var guest = new BackendApiClient(path);
            await guest.CreatePlaylistWithTracksAsync("Подборка", ["two", "one", "two"]);
            var loaded = (await new BackendApiClient(path).GetPlaylistsAsync()).Single();
            CollectionAssert.AreEqual(new[] { "two", "one" }, loaded.SongIds);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ArtworkPrefersTrackOrFolderMatchAndIgnoresMissingImages()
    {
        var artwork = new CloudArtworkIndex([
            "Pictures/Track.jpg", "Pictures/Original/Track.webp", "Original/Track.png",
            "Live/cover.jpeg", "Pictures/recording.WAV", "Pictures/Трек.png"]);
        Assert.AreEqual("Original/Track.png", artwork.Find("Original/Track.psc"));
        Assert.AreEqual("Pictures/Track.jpg", artwork.Find("Another/Track.flac"));
        Assert.AreEqual("Live/cover.jpeg", artwork.Find("Live/Другой.psc"));
        Assert.AreEqual("Pictures/Трек.png", artwork.Find("Artist/Artist - трек.psc", "трек"));
        Assert.IsNull(artwork.Find("recording.psc"));
    }

    [TestMethod]
    public async Task GuestPlaylistsArePersistedAndIsolatedFromAccountPlaylists()
    {
        string store = Path.Combine(Path.GetTempPath(), $"persik-test-{Guid.NewGuid():N}.json");
        try
        {
            var guest = new BackendApiClient(store);
            await guest.CreatePlaylistAsync("Cloud favourites");
            var playlist = (await guest.GetPlaylistsAsync()).Single();
            await guest.AddTrackToPlaylistAsync(playlist.Id, "Cloud/song.psc");
            await guest.GetOrCreateDefaultUserAsync("member");
            Assert.IsEmpty(await guest.GetPlaylistsAsync());
            await guest.DeletePlaylistAsync(playlist.Id);
            var reopened = new BackendApiClient(store);
            CollectionAssert.AreEqual(new[] { "Cloud/song.psc" }, (await reopened.GetPlaylistsAsync()).Single().SongIds);
        }
        finally
        {
            File.Delete(store);
        }
    }

    [TestMethod]
    public async Task DisablingDirectStorageSkipsInvalidStorageConfiguration()
    {
        var config = new S3Config { Endpoint = "https://not a host", Bucket = "media", Region = "ru-central1" };
        using var audio = new PersikMusicService(config, enableDirectStorage: false);

        Assert.IsFalse(audio.HasDirectStorage);
        Assert.IsEmpty(await audio.GetSongsFromFolder("ALL"));
    }

    [TestMethod]
    public async Task DuplicateProfileAndQuickLoginCannotReplacePassword()
    {
        string store = Path.Combine(Path.GetTempPath(), $"persik-test-{Guid.NewGuid():N}.json");
        try
        {
            var profiles = new BackendApiClient(store);
            Assert.IsNotNull(await profiles.RegisterAsync("member", "original-passphrase"));
            Assert.IsNull(await profiles.RegisterAsync("MEMBER", "replacement-passphrase"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => profiles.GetOrCreateDefaultUserAsync("member"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => profiles.LoginAsync("member", ""));
            Assert.IsNotNull(await profiles.LoginAsync("member", "original-passphrase"));
            profiles.SetAccessToken(null);
            Assert.IsNull(await profiles.GetCurrentUserAsync());
        }
        finally
        {
            File.Delete(store);
        }
    }

    [TestMethod]
    public async Task PlaylistCannotBeChangedFromAnotherProfile()
    {
        string store = Path.Combine(Path.GetTempPath(), $"persik-test-{Guid.NewGuid():N}.json");
        try
        {
            var profiles = new BackendApiClient(store);
            await profiles.GetOrCreateDefaultUserAsync("first");
            await profiles.CreatePlaylistAsync("My playlist");
            var playlist = (await profiles.GetPlaylistsAsync()).Single();
            await profiles.GetOrCreateDefaultUserAsync("second");
            Assert.IsEmpty(await profiles.GetPlaylistsAsync());
            await profiles.AddTrackToPlaylistAsync(playlist.Id, "wrong-owner.mp3");
            await profiles.DeletePlaylistAsync(playlist.Id);
            await profiles.GetOrCreateDefaultUserAsync("first");
            Assert.IsEmpty((await profiles.GetPlaylistsAsync()).Single().SongIds);
        }
        finally
        {
            File.Delete(store);
        }
    }

    [TestMethod]
    public void CloudFoldersAreDerivedFromAllNestedKeysAndKeepCase()
    {
        SongItem[] tracks =
        [
            new() { CloudPath = "song.flac" },
            new() { CloudPath = "Original/song.flac" },
            new() { CloudPath = "original/концерт/песня.flac" },
            new() { CloudPath = "ALL/sub/set/song.wav" }
        ];

        CollectionAssert.AreEquivalent(
            new[] { "Original", "original", "original/концерт", "ALL", "ALL/sub", "ALL/sub/set" },
            PersikMusicService.GetCatalogFolders(tracks));
    }
}

using System.IO;
using PersikMusic.Core.Networking;
using PersikMusic.Models;
using PersikMusic.Services;

namespace PersikMusic.Tests;

[TestClass]
public sealed class MigrationRegressionTests
{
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

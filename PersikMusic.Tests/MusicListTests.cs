using PersikMusic.Core;
using PersikMusic.Models;

namespace PersikMusic.Tests;

[TestClass]
public sealed class MusicListTests
{
    private static readonly SongItem Cloud = new() { Id = "c", CloudPath = "ALL/Песня.flac", Title = "Песня\r\nhttp://bad" };
    private static readonly SongItem Local = new() { Id = "l", Title = "Музыка" };
    private static readonly Dictionary<string,string> Paths = new() { ["l"] = @"C:\Music\Трек.wav" };

    [TestMethod]
    public void MixedQueueRoundTripsWithoutDisclosingCloudKeyOrInjectingLines()
    {
        string text = MusicList.Export([Cloud, Local], Paths);
        Assert.IsFalse(text.Contains(Cloud.CloudPath));
        var result = MusicList.Import(text.Split('\n'), @"C:\Music", [Local, Cloud], Paths);
        Assert.AreEqual(0, result.Missing);
        CollectionAssert.AreEqual(new[] { Cloud, Local }, result.Songs);
    }

    [TestMethod]
    public void RelativePathsAreResolvedOnlyAgainstKnownSongs()
    {
        var result = MusicList.Import(["#EXTM3U", @"..\Трек.wav", @"C:\Music\трек.wav", "https://example.invalid", "missing.wav"],
            @"C:\Music\Lists", [Local], Paths);
        Assert.AreEqual(2, result.Missing);
        Assert.AreEqual(Local, result.Songs.Single());
    }

    [TestMethod]
    public void ListsRespectDateBoundaryAndQualifiedPlays()
    {
        DateOnly today = new(2026,12,13);
        var fresh = new SongItem { Id = "new" };
        SongItem Select(string mode) => MusicList.SelectSongs([Cloud, Local, fresh], mode,
            [("c", today.AddDays(-29), 1), ("l", today.AddDays(-30), 8), ("new", today, 0)], today).Single();
        Assert.AreEqual(Cloud, Select("top"));
        Assert.AreEqual(Local, Select("forgotten"));
        Assert.AreEqual(fresh, Select("fresh"));
    }

    [TestMethod]
    public void RankingAggregatesDaysAndKeepsFolderScope()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var songs = MusicList.SelectSongs([Local, Cloud], "top",
            [("l", today, 3), ("c", today, 2), ("c", today.AddDays(-1), 2), ("other", today, 20)], today);
        CollectionAssert.AreEqual(new[] { Cloud, Local }, songs.ToArray());
    }

    [TestMethod]
    public void RadioExcludesHiddenQueuedAndDuplicateTracks()
    {
        var radio = new PersikMusic.Services.AiPlaylistService();
        var hidden = new SongItem { Id = "hidden" };
        var first = new SongItem { Id = "first" };
        var result = radio.ContinueQueue(Cloud, [first, Local, Cloud, Local, hidden], [first, Cloud],
            new HashSet<string> { hidden.Id });
        Assert.AreEqual(Local, result.Single());
        Assert.AreEqual(0, radio.ContinueQueue(Local, [Cloud, Local], [Cloud, Local], new HashSet<string>()).Count);
    }

    [TestMethod]
    public void TransitionDurationIsBoundedAndShortSongsAreProtected()
    {
        Assert.AreEqual(1.5, Core.Audio.TransitionProvider.ClampDuration(double.NaN));
        Assert.AreEqual(.5, Core.Audio.TransitionProvider.ClampDuration(-1));
        Assert.AreEqual(10d, Core.Audio.TransitionProvider.ClampDuration(60));
        Assert.IsFalse(Core.Audio.TransitionProvider.IsDue(5, 1, 10));
        Assert.IsFalse(Core.Audio.TransitionProvider.IsDue(8, 5, 10));
        Assert.IsTrue(Core.Audio.TransitionProvider.IsDue(8, 4, 10));
        Assert.IsFalse(Core.Audio.TransitionProvider.IsDue(180, 6, 3));
        Assert.IsTrue(Core.Audio.TransitionProvider.IsDue(180, 6, 7));
    }

    [TestMethod]
    public void DjSkipsLowRatingsHiddenAndQueuedSongs()
    {
        var tracks = Enumerable.Range(1, 32).Select(i => new SongItem { Id = i.ToString(), Title = $"Song {i}" }).ToList();
        var service = new PersikMusic.Services.AiPlaylistService();
        var set = service.BuildDjSet(tracks[0], tracks, [tracks[1]], new HashSet<string>{"3"},
            new Dictionary<string,int>{{"4", 1},{"5", 2}}, [], []);
        Assert.AreEqual(12, set.Select(t => t.Id).Distinct().Count());
        Assert.IsFalse(set.Any(t => int.Parse(t.Id) <= 5));
    }

    [TestMethod]
    public void RatedRequestsUseOnlyHighRatings()
    {
        var service = new PersikMusic.Services.AiPlaylistService();
        var tracks = service.BuildPromptQueue("С высокой оценкой", [Cloud, Local], [], [],
            ratings: new Dictionary<string,int>{{Cloud.Id, 5},{Local.Id, 3}});
        Assert.AreEqual(Cloud, tracks.Single());
    }

    [TestMethod]
    public async Task AlbumPersistsCoverAndOrderAcrossRestart()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"album-{Guid.NewGuid():N}.json");
        try
        {
            var client = new Core.Networking.BackendApiClient(path);
            await client.CreatePlaylistWithTracksAsync("Альбом", ["a","b"], artwork:"Aurora");
            var list = (await new Core.Networking.BackendApiClient(path).GetPlaylistsAsync()).Single();
            Assert.AreEqual("Aurora", list.Artwork);
            CollectionAssert.AreEqual(new[] {"a","b"},list.SongIds);
        }
        finally { System.IO.File.Delete(path); }
    }
}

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
}

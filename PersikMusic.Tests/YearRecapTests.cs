using PersikMusic.Models;
using PersikMusic.WinUI3;

namespace PersikMusic.Tests;

[TestClass]
public sealed class YearRecapTests
{
    [TestMethod]
    public void RecapSeparatesYearsAndProfilesAndCountsConsecutiveDays()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "[null,{}]");
            var history = new ListeningHistory(path);
            DateOnly day = new(2026, 1, 1);
            history.Record("guest", day.AddDays(-1), "old", "Old", "Band", 60, true);
            history.Record("other", day, "private", "Private", "Band", 60, true);
            history.Record("guest", day, "a", "One", "Band", 20, true);
            history.Record("guest", day, "b", "Two", "band", 25, true);
            history.Record("guest", day.AddDays(1), "a", "One", "Band", 11, false);
            history.Record("guest", day.AddDays(3), "c", "Three", "Solo", 12, false);
            history.Save();
            var loaded = new ListeningHistory(path);
            Assert.IsFalse(loaded.ReadError);
            var recap = YearRecap.Create(loaded.GetYear("guest", 2026));
            Assert.AreEqual(day, recap.PeakDay);
            Assert.AreEqual(45d, recap.PeakSeconds);
            Assert.AreEqual(2, recap.LongestStreak);
            Assert.AreEqual(2, recap.ArtistCount);
            CollectionAssert.AreEqual(new[] { "a", "b", "c" }, recap.Ranking.ToArray());
            Assert.AreEqual(0, YearRecap.Create(loaded.GetYear("guest", 2027)).LongestStreak);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void UnreadableHistoryIsNeverOverwritten()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "[{");
            var history = new ListeningHistory(path);
            Assert.IsTrue(history.ReadError);
            history.Record("guest", new(2026, 1, 1), "a", "One", "Band", 30, true);
            history.Save();
            Assert.AreEqual("[{", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void AvailableTopFiftySkipsUnavailableTracksAndDuplicates()
    {
        var ids = Enumerable.Range(0, 60).Select(i => i.ToString()).ToArray();
        var recap = new YearRecap(default, 0, 0, 0, ids);
        var catalog = ids.Skip(3).Reverse().Append("3").Select(id => new SongItem { Id = id });
        CollectionAssert.AreEqual(ids[3..53], recap.Available(catalog).Select(t => t.Id).ToArray());
    }

    [TestMethod]
    public void CsvEscapesTitlesWithQuotesControlsAndFormulaPrefixes()
    {
        Assert.AreEqual("\"a,\"\"b\"\"\"", YearRecap.Csv("a,\"b\""));
        foreach (string value in new[] { "\uFEFF=1", " \t+1", "\r\n@x", "\0-1", "＝1" })
        {
            string cell = YearRecap.Csv(value);
            Assert.IsTrue(cell.StartsWith("\"'"));
            Assert.IsFalse(cell.Contains('\n'));
        }
    }

    private sealed class DelayedLogin : HttpMessageHandler
    {
        public readonly TaskCompletionSource<HttpResponseMessage> Response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Response.Task;
    }

    [TestMethod]
    public async Task SignOutInvalidatesPendingSignIn()
    {
        var handler = new DelayedLogin();
        using var http = new HttpClient(handler);
        var cloud = new TeamCloudClient(new Uri("https://example.invalid/"), http);
        var pending = cloud.SignInAsync("test", "test", CancellationToken.None);
        cloud.SignOut();
        handler.Response.SetResult(new HttpResponseMessage { Content = new StringContent("""{"accessToken":"mock"}""") });
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        Assert.IsFalse(cloud.IsSignedIn);
    }
}

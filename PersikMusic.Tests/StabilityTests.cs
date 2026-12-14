using System.IO;
using System.Text.Json;
using PersikMusic.Core;
using PersikMusic.Core.Networking;
using PersikMusic.Models;

namespace PersikMusic.Tests;

[TestClass]
public sealed class StabilityTests
{
    [TestMethod]
    public void StereoPeaksMatchScalarWithoutChangingSamples()
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "PersikPeaks.dll")))
        {
            Assert.IsFalse(NativePeaks.Available);
            return;
        }
        Assert.IsTrue(NativePeaks.Available);
        var random = new Random(23);
        for (int frames = 64; frames <= 1024; frames += 7)
        {
            var samples = Enumerable.Range(0, frames * 2 + 4).Select(_ => random.NextSingle() - .5f).ToArray();
            samples[0] = samples[^1] = 100;
            samples[3] = samples[16] = float.NaN;
            float left = 0, right = 0;
            for (int i = 3; i < frames * 2 + 3; i += 2)
            {
                if (Math.Abs(samples[i]) > left) left = Math.Abs(samples[i]);
                if (Math.Abs(samples[i + 1]) > right) right = Math.Abs(samples[i + 1]);
            }
            var copy = samples.ToArray();
            Assert.IsTrue(NativePeaks.TryMeasure(samples, 3, frames, out var l, out var r));
            Assert.AreEqual(left, l);
            Assert.AreEqual(right, r);
            CollectionAssert.AreEqual(copy, samples);
        }
    }

    [TestMethod]
    public void InvalidRangesNeverEnterNativeCode()
    {
        float[] data = new float[128];
        Assert.IsFalse(NativePeaks.TryMeasure(data, -1, 64, out _, out _));
        Assert.IsFalse(NativePeaks.TryMeasure(data, 1, 64, out _, out _));
        Assert.IsFalse(NativePeaks.TryMeasure(data, 0, int.MaxValue, out _, out _));
        Assert.IsFalse(NativePeaks.TryMeasure(data, 0, 63, out _, out _));
    }

    [TestMethod]
    public void UnreadableStoresAreNotOverwritten()
    {
        var path = Path.GetTempFileName();
        try
        {
            foreach (var json in new[] { "{", "null", "{}", """{"Users":[null],"Playlists":[]}""" })
            {
                File.WriteAllText(path, json);
                var client = new BackendApiClient(path);
                Assert.ThrowsExactly<IOException>(() => client.GetOrCreateDefaultUserAsync("test"));
                Assert.ThrowsExactly<IOException>(() => client.CreatePlaylistAsync("test"));
                Assert.AreEqual(json, File.ReadAllText(path));
            }
            File.WriteAllText(path, "[");
            Assert.IsTrue(AppSettingsService.Load(path).ReadOnlyAfterLoadError);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void BothClientsRetainNewerSettingsAndArtwork()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{"FutureSetting":{"value":15}}""");
        Assert.AreEqual(15, JsonSerializer.SerializeToElement(settings).GetProperty("FutureSetting").GetProperty("value").GetInt32());
        var playlist = JsonSerializer.Deserialize<Playlist>("""{"Artwork":"Aurora"}""");
        Assert.AreEqual("Aurora", JsonSerializer.SerializeToElement(playlist).GetProperty("Artwork").GetString());
    }

    [TestMethod]
    public void OversizedStoredHashIsRejected()
    {
        var hash = "PBKDF2$100000$" + new string('A', 1024) + "$" + Convert.ToBase64String(new byte[32]);
        Assert.IsFalse(SecurityHelper.VerifyPassword("test", hash));
        Assert.IsFalse(SecurityHelper.NeedsRehash(hash));
    }

    [TestMethod]
    public void SessionRequiresIntactWindowsProtection()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "old-user");
            Assert.IsNull(SessionService.LoadSession(path));
            Assert.AreEqual("old-user", File.ReadAllText(path));
            string token = new string('A', 64);
            SessionService.SaveSession("member", token, path);
            Assert.AreEqual(token, SessionService.LoadSession(path)?.AccessToken);
            var bytes = File.ReadAllBytes(path);
            bytes[^1] ^= 1;
            File.WriteAllBytes(path, bytes);
            Assert.IsNull(SessionService.LoadSession(path));
        }
        finally { File.Delete(path); }
    }
}

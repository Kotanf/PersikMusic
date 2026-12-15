using PersikMusic.Core;
using PersikMusic.Core.Audio;
using PersikMusic.Models;

namespace PersikMusic.Tests;

[TestClass]
public sealed class LibraryToolsTests
{
    [TestMethod]
    public void AlbumFallsBackToArtistAndDurationSortUsesNumericTime()
    {
        var shortSong = new SongItem { Title = "B", Artist = "Alfa", FolderName = "ALL", DurationFormatted = "9:59" };
        var longSong = new SongItem { Title = "A", Artist = "Beta", FolderName = "new", DurationFormatted = "10:01" };
        var unknown = new SongItem { Title = "C", Artist = "Beta" };
        List<SongItem> songs = [unknown, longSong, shortSong];
        Assert.AreEqual("Alfa", LibraryView.Album(shortSong));
        Assert.AreEqual("new", LibraryView.Album(longSong));
        LibraryView.Sort(songs, "duration");
        CollectionAssert.AreEqual(new[] { shortSong, longSong, unknown }, songs);
        LibraryView.Sort(songs, "title");
        Assert.AreSame(longSong, songs[0]);
        LibraryView.Sort(songs, "artist");
        Assert.AreSame(shortSong, songs[0]);
    }

    [TestMethod]
    public void GeneratedMusicHasNotesThroughTheFinalSection()
    {
        const int frames = 240 * 44100;
        for (int seed = 0; seed < 12; seed++)
        {
            var notes = MetalProvider.BuildEvents(frames, new Random(seed));
            int last = notes.Where(n => n.IsNoteOn).Max(n => n.Frame);
            Assert.IsTrue(last < frames && last > frames - 44100 * 10);
        }
    }
}

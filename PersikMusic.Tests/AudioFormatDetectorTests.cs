using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PersikMusic.Core.Audio;

[assembly: DoNotParallelize]

namespace PersikMusic.Tests
{
    [TestClass]
    public class AudioFormatDetectorTests
    {
        [TestMethod]
        public void DetectFromBytes_FlacHeader_ReturnsFlacContainer()
        {
            // FLAC starts with 'fLaC' magic bytes
            byte[] flacHeader = new byte[] { (byte)'f', (byte)'L', (byte)'a', (byte)'C', 0, 0, 0, 0 };

            var info = AudioFormatDetector.DetectFromBytes(flacHeader);

            Assert.AreEqual(AudioContainerType.Flac, info.ContainerType);
            Assert.AreEqual(".flac", info.PreferredExtension);
            Assert.IsTrue(info.IsLossless);
            StringAssert.Contains(info.FriendlyName, "FLAC");
        }

        [TestMethod]
        public void DetectFromBytes_WavHeader_ReturnsWaveContainer()
        {
            // WAV starts with 'RIFF' and has 'WAVE' at offset 8
            byte[] wavHeader = new byte[32];
            Encoding.ASCII.GetBytes("RIFF").CopyTo(wavHeader, 0);
            Encoding.ASCII.GetBytes("WAVE").CopyTo(wavHeader, 8);

            var info = AudioFormatDetector.DetectFromBytes(wavHeader);

            Assert.AreEqual(AudioContainerType.Wave, info.ContainerType);
            Assert.AreEqual(".wav", info.PreferredExtension);
            Assert.IsTrue(info.IsLossless);
            StringAssert.Contains(info.FriendlyName, "WAV");
        }

        [TestMethod]
        public void DetectFromBytes_Id3Header_ReturnsMp3Container()
        {
            // MP3 with ID3v2 tag starts with 'ID3'
            byte[] id3Header = new byte[] { (byte)'I', (byte)'D', (byte)'3', 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };

            var info = AudioFormatDetector.DetectFromBytes(id3Header);

            Assert.AreEqual(AudioContainerType.Mp3, info.ContainerType);
            Assert.AreEqual(".mp3", info.PreferredExtension);
            Assert.IsFalse(info.IsLossless);
            StringAssert.Contains(info.FriendlyName, "MP3");
        }

        [TestMethod]
        public void DetectFromFile_RealPscWithFlacBytes_IdentifiesAsFlacLossless()
        {
            // Create a temp file named with .psc extension containing FLAC magic bytes
            string tempPscFile = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.psc");
            try
            {
                byte[] flacBytes = new byte[64];
                Encoding.ASCII.GetBytes("fLaC").CopyTo(flacBytes, 0);
                File.WriteAllBytes(tempPscFile, flacBytes);

                var info = AudioFormatDetector.DetectFromFile(tempPscFile);

                Assert.AreEqual(AudioContainerType.Flac, info.ContainerType);
                Assert.AreEqual(".flac", info.PreferredExtension);
                Assert.IsTrue(info.IsLossless);
            }
            finally
            {
                if (File.Exists(tempPscFile))
                {
                    File.Delete(tempPscFile);
                }
            }
        }
    }
}

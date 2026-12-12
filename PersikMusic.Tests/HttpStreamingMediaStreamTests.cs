using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PersikMusic.Core.Audio;

namespace PersikMusic.Tests
{
    [TestClass]
    public class HttpStreamingMediaStreamTests
    {
        private sealed class MockHttpHandler : HttpMessageHandler
        {
            private readonly byte[] _payload;
            private readonly bool _shiftInitialRange;

            public MockHttpHandler(byte[] payload, bool shiftInitialRange = false)
            {
                _payload = payload;
                _shiftInitialRange = shiftInitialRange;
            }

            protected override HttpResponseMessage Send(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
                => SendAsync(request, cancellationToken).GetAwaiter().GetResult();

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK);

                if (request.Headers.Range != null && request.Headers.Range.Ranges.Count > 0)
                {
                    var range = System.Linq.Enumerable.First(request.Headers.Range.Ranges);
                    long from = range.From ?? 0;
                    long to = range.To ?? (_payload.Length - 1);
                    to = Math.Min(to, _payload.Length - 1);
                    if (from == 0 && _shiftInitialRange)
                        from = 1;

                    int length = (int)(to - from + 1);
                    byte[] slice = new byte[length];
                    Buffer.BlockCopy(_payload, (int)from, slice, 0, length);

                    response.StatusCode = HttpStatusCode.PartialContent;
                    response.Content = new ByteArrayContent(slice);
                    response.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, _payload.Length);
                }
                else
                {
                    response.Content = new ByteArrayContent(_payload);
                }

                return Task.FromResult(response);
            }
        }

        [TestMethod]
        public async Task HttpStreamingMediaStream_RejectsInitialRangeStartingAtWrongOffset()
        {
            using var client = new HttpClient(new MockHttpHandler(new byte[128 * 1024], shiftInitialRange: true));

            await Assert.ThrowsExactlyAsync<IOException>(() => HttpStreamingMediaStream.CreateAsync(
                () => "https://stream.persik.local/track.psc", client));
        }

        [TestMethod]
        public async Task HttpStreamingMediaStream_ReadsAndDetectsFlacCorrectly()
        {
            // Build 128 KB simulated FLAC payload
            byte[] simulatedFlac = new byte[128 * 1024];
            Encoding.ASCII.GetBytes("fLaC").CopyTo(simulatedFlac, 0);
            for (int i = 4; i < simulatedFlac.Length; i++)
                simulatedFlac[i] = (byte)(i % 251);

            var handler = new MockHttpHandler(simulatedFlac);
            using var client = new HttpClient(handler);

            using var stream = await HttpStreamingMediaStream.CreateAsync(
                () => "https://stream.persik.local/audio.psc",
                client,
                chunkSize: 16 * 1024);

            Assert.AreEqual(simulatedFlac.Length, stream.Length);
            Assert.AreEqual(AudioContainerType.Flac, stream.FormatInfo.ContainerType);
            Assert.AreEqual(".flac", stream.FormatInfo.PreferredExtension);
            Assert.AreEqual("audio/flac", stream.FormatInfo.MimeType);

            // Read first 64 bytes
            byte[] buf1 = new byte[64];
            int read1 = stream.Read(buf1, 0, 64);
            Assert.AreEqual(64, read1);
            Assert.AreEqual((byte)'f', buf1[0]);
            Assert.AreEqual((byte)'L', buf1[1]);
            Assert.AreEqual((byte)'a', buf1[2]);
            Assert.AreEqual((byte)'C', buf1[3]);

            // Seek and read across chunk boundaries
            stream.Seek(32 * 1024 - 10, SeekOrigin.Begin);
            Assert.AreEqual(32 * 1024 - 10, stream.Position);

            byte[] buf2 = new byte[100];
            int read2 = stream.Read(buf2, 0, 100);
            Assert.AreEqual(100, read2);
            for (int i = 0; i < 100; i++)
            {
                int expectedIndex = (32 * 1024 - 10) + i;
                Assert.AreEqual(simulatedFlac[expectedIndex], buf2[i]);
            }
        }

        [TestMethod]
        public async Task HttpStreamingMediaStream_ZeroDiskWritesConfirmed()
        {
            // Ensure streaming does not create temp files
            string tempDir = Path.GetTempPath();
            int fileCountBefore = Directory.GetFiles(tempDir, "persik-*").Length;

            byte[] wavBytes = new byte[32 * 1024];
            Encoding.ASCII.GetBytes("RIFF").CopyTo(wavBytes, 0);
            Encoding.ASCII.GetBytes("WAVE").CopyTo(wavBytes, 8);

            var handler = new MockHttpHandler(wavBytes);
            using var client = new HttpClient(handler);

            using var stream = await HttpStreamingMediaStream.CreateAsync(
                () => "https://stream.persik.local/track.psc",
                client,
                chunkSize: 8 * 1024);

            byte[] sink = new byte[1024];
            while (stream.Read(sink, 0, sink.Length) > 0) { }

            int fileCountAfter = Directory.GetFiles(tempDir, "persik-*").Length;
            Assert.AreEqual(fileCountBefore, fileCountAfter, "Streaming must not write files to disk!");
        }
    }
}

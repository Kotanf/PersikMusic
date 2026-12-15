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
            public bool ReplaceObject;
            public bool ReceivedCondition;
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

                    ReceivedCondition = request.Headers.IfMatch.Any(t => t.Tag == "\"a\"");
                    response.Headers.ETag = new(ReplaceObject ? "\"b\"" : "\"a\"");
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
        public async Task SmallStartupBlockSupportsSeekingAcrossBothBlockSizes()
        {
            var bytes = new byte[6 * 1024 * 1024 + 19];
            new Random(7).NextBytes(bytes);
            using var client = new HttpClient(new MockHttpHandler(bytes));
            using var stream = await HttpStreamingMediaStream.CreateAsync(() => "https://audio.example/music", client);
            Assert.AreEqual(128 * 1024L, stream.BufferedBytes);
            var buffer = new byte[256];
            foreach (int pos in new[] { 131071, 655350, bytes.Length - 20, 0, 131072, 655360 })
            {
                stream.Position = pos;
                int n = stream.Read(buffer);
                Assert.AreEqual(Math.Min(buffer.Length, bytes.Length - pos), n);
                Assert.IsTrue(bytes.AsSpan(pos, n).SequenceEqual(buffer.AsSpan(0, n)));
            }
        }

        [TestMethod]
        public async Task RejectsReplacementEvenIfServerIgnoresIfMatch()
        {
            var handler = new MockHttpHandler(new byte[500000]);
            using var client = new HttpClient(handler);
            using var stream = await HttpStreamingMediaStream.CreateAsync(() => "https://audio.example/music", client);
            handler.ReplaceObject = true;
            stream.Position = 200000;
            Assert.ThrowsExactly<InvalidDataException>(() => stream.ReadByte());
            Assert.IsTrue(handler.ReceivedCondition);
        }

        [TestMethod]
        public void PeakGuardLimitsFirstFrameAndSustainedPeaks()
        {
            var guard = new Core.TruePeakSafetyNet(2, 48000);
            float[] data = Enumerable.Repeat(2f, 9600).ToArray();
            guard.Process(data, 0, 4800, .9f);
            Assert.IsTrue(data.All(x => x > 0 && x <= .900001f));
        }

        private sealed class Peaks : NAudio.Wave.ISampleProvider
        {
            public NAudio.Wave.WaveFormat WaveFormat { get; } = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
            public int Read(Span<float> samples)
            {
                samples.Fill(.5f);
                samples[0] = 2;
                samples[1] = -1;
                samples[2] = float.NaN;
                samples[3] = float.PositiveInfinity;
                return samples.Length;
            }
        }

        [TestMethod]
        public void DirectOutputLinksChannelsAndRecoversAfterOverload()
        {
            var provider = new SmoothVolumeProvider(new Peaks());
            var samples = new float[96000];
            provider.Read(samples);
            Assert.IsTrue(samples.All(x => MathF.Abs(x) <= .892f));
            Assert.AreEqual(.89125f, samples[0], .00001f);
            Assert.AreEqual(samples[0], -2 * samples[1]);
            Assert.AreEqual(.5f, samples[^1], .0001f);
        }

        [TestMethod]
        public async Task SeekIsNotUndoneByPreviousReadCompletingLate()
        {
            const int size = 65536;
            using var client = new HttpClient(new MockHttpHandler(new byte[8 * size]));
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            using var stream = await HttpStreamingMediaStream.CreateAsync(async token =>
            {
                if (Interlocked.Increment(ref calls) == 2)
                {
                    started.TrySetResult();
                    await resume.Task.WaitAsync(token);
                }
                return "https://audio.example/music";
            }, client, size);
            stream.Position = size;
            var oldRead = Task.Run(() => stream.ReadByte());
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stream.Seek(5 * size, SeekOrigin.Begin);
            resume.SetResult();
            await oldRead;
            Assert.AreEqual(5L * size, stream.Position);
        }

        [TestMethod]
        public async Task RepeatedSeeksBoundCacheAndReleaseMemory()
        {
            const int size = 65536;
            byte[] data = new byte[128 * size];
            for (int i = 0; i < 128; i++) data[i * size] = (byte)i;
            using var client = new HttpClient(new MockHttpHandler(data));
            var stream = await HttpStreamingMediaStream.CreateAsync(() => "https://audio.example/music", client, size);
            for (int i = 0; i < 300; i++)
            {
                int index = i * 31 % 128;
                stream.Position = index * size;
                Assert.AreEqual(index, stream.ReadByte());
                Assert.IsTrue(stream.BufferUsage.Cached <= 8);
                Assert.IsTrue(stream.BufferUsage.Pending <= 5);
            }
            stream.Dispose();
            Assert.AreEqual((0, 0), stream.BufferUsage);
        }

        [TestMethod]
        public async Task TrimmingPastBlocksPreservesPositionAndCurrentAudio()
        {
            const int size = 65536;
            var bytes = new byte[3 * size];
            bytes[^2] = 15;
            bytes[^1] = 42;
            using var client = new HttpClient(new MockHttpHandler(bytes));
            using var stream = await HttpStreamingMediaStream.CreateAsync(() => "https://audio.example/music", client, size);
            stream.Position = bytes.Length - 2;
            Assert.AreEqual(15, stream.ReadByte());
            stream.TrimHistory();
            Assert.AreEqual(1, stream.BufferUsage.Cached);
            Assert.AreEqual(42, stream.ReadByte());
            stream.Position = 0;
            Assert.AreEqual(0, stream.ReadByte());
        }

        [TestMethod]
        public async Task CachedReadsDoNotAllocatePerCall()
        {
            const int size = 65536;
            using var client = new HttpClient(new MockHttpHandler(new byte[size]));
            using var stream = await HttpStreamingMediaStream.CreateAsync(() => "https://audio.example/music", client, size);
            var buffer = new byte[512];
            stream.ReadExactly(buffer);
            long start = GC.GetAllocatedBytesForCurrentThread();
            int total = 0;
            for (int i = 0; i < 10000; i++)
            {
                stream.Position = 0;
                total += stream.Read(buffer);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.AreEqual(buffer.Length * 10000, total);
            Assert.IsTrue(allocated < 4096, $"Cached reads allocated {allocated} bytes");
        }

        private sealed class ConstantTone : NAudio.Wave.ISampleProvider
        {
            public NAudio.Wave.WaveFormat WaveFormat => NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
            public int Read(Span<float> samples) { samples.Fill(1); return samples.Length; }
        }

        [TestMethod]
        public void VolumeRampsOverTenMillisecondsAndPreservesChannels()
        {
            var provider = new SmoothVolumeProvider(new ConstantTone()) { Volume = 0 };
            float[] block = new float[480];
            provider.Read(block);
            Assert.AreEqual(0f, block[0]);
            provider.Volume = 1;
            provider.Read(block);
            Assert.AreEqual(0.5f, block[^1], 0.0001f);
            for (int i = 0; i < block.Length; i += 2)
                Assert.AreEqual(block[i], block[i + 1]);
            provider.Read(block);
            Assert.AreEqual(1f, block[^1]);
            provider.Volume = 0;
            provider.Read(block);
            provider.Read(block);
            Assert.AreEqual(0f, block[^1]);
        }

        [TestMethod]
        public void RampHasSoftEdgesAndContinuesFromItsCurrentGain()
        {
            var ramp = new GainRamp(0);
            ramp.MoveTo(1, 100);
            float[] samples = Enumerable.Repeat(1f, 100).ToArray();
            ramp.Apply(samples, 2);
            Assert.IsTrue(samples[0] > 0 && samples[0] < .001f);
            Assert.AreEqual(.5f, samples[^1], .00001f);
            ramp.MoveTo(0, 100);
            Array.Fill(samples, 1f);
            ramp.Apply(samples, 2);
            Assert.IsTrue(samples[0] > .499f && samples[0] <= .5f);
            Array.Fill(samples, 1f);
            ramp.Apply(samples, 2);
            Assert.AreEqual(0f, samples[^1]);
            Assert.IsTrue(samples[^3] < .001f);
        }

        [TestMethod]
        public void RemovedPresetsFallBackToDryAudio()
        {
            using var audio = new Services.PersikMusicService(enableDirectStorage: false);
            foreach (string old in new[] { "bass", "soundstage", "vocal" })
            {
                audio.ApplyDspPreset("atmos");
                audio.ApplyDspPreset(old);
                Assert.AreEqual("off", audio.ActiveDspPreset);
                Assert.IsNull(audio.ActiveHeadphones);
            }
        }

        [TestMethod]
        public void TransitionPreservesStereoBalanceAndCombinedGain()
        {
            var first = new TransitionProvider(new ConstantTone());
            var second = new TransitionProvider(new ConstantTone());
            first.FadeOut(72000);
            second.StartSilent(72000);
            float[] a = new float[480], b = new float[480];
            for (int block = 0; block < 301; block++)
            {
                first.Read(a);
                second.Read(b);
                for (int i = 0; i < a.Length; i += 2)
                    Assert.IsTrue(a[i] == a[i+1] && b[i] == b[i+1] && Math.Abs(a[i] + b[i] - 1) < .002f);
            }
            Assert.AreEqual(0f, a[0]);
            Assert.AreEqual(1f, b[0]);
        }

        [TestMethod]
        public async Task RejectsInsecureOrAmbiguousStreamAddresses()
        {
            using var client = new HttpClient(new MockHttpHandler(new byte[1024]));
            foreach (string address in new[] { "http://audio.example/song", "https://user@audio.example/music",
                "https://audio.example/music#part", "file:///C:/music.wav", "relative/path" })
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                    HttpStreamingMediaStream.CreateAsync(() => address, client));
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

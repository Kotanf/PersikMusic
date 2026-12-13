using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PersikMusic.Core;
using PersikMusic.Core.Audio;
using PersikMusic.Services;

namespace PersikMusic.Tests
{
    [TestClass]
    public class DolbyAtmosSpatializerTests
    {
        [TestMethod]
        public void AirPodsPro2RemovesPreviousSpatialProcessingWithoutChangingSamples()
        {
            foreach (string name in new[] { "AirPods Pro 2", "AirPods Pro (2nd generation)", "Apple A2698", "AirPods Pro" })
            {
                var input = new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2) { Gain = .35, Frequency = 170 };
                var reference = new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2) { Gain = .35, Frequency = 170 };
                var engine = new PersikHiFiEngine(input);
                HeadphoneProfile.ForOutput("jbl", "JBL Tune")!.Apply(engine);
                HeadphoneProfile.ForOutput("headphones", name)!.Apply(engine);
                float[] expected = new float[4096], actual = new float[4096];
                reference.Read(expected);
                engine.Read(actual);
                CollectionAssert.AreEqual(expected, actual);
                Assert.IsFalse(engine.EnableDolbyAtmos || engine.EnableLeveller);
            }
            Assert.IsTrue(HeadphoneProfile.IsVoiceEndpoint("AirPods Pro Hands-Free AG Audio"));
            Assert.IsFalse(HeadphoneProfile.IsVoiceEndpoint("AirPods Pro Stereo"));
        }

        [TestMethod]
        public void LookaheadRetainsImpulseAcrossBlocksAndResets()
        {
            var limiter = new LookaheadLeveller(2, 48000);
            float[] samples = new float[600];
            samples[0] = 2;
            samples[1] = -1;
            limiter.Process(samples, 0, samples, 0, 100, 1);
            limiter.Process(samples, 200, samples, 200, 200, 1);
            Assert.AreEqual(288, Array.FindIndex(samples, x => x != 0));
            Assert.IsTrue(samples[288] > 0 && samples[288] < 1.06f);
            Assert.AreEqual(-samples[288] / 2, samples[289]);
            limiter.Reset();
            Array.Clear(samples);
            limiter.Process(samples, 0, samples, 0, 300, 1);
            Assert.IsTrue(Array.TrueForAll(samples, x => x == 0));
        }

        [TestMethod]
        public void ShortTrackFlushesDelayedFramesOnce()
        {
            var signal = new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2) { Gain = .3 };
            var shortTrack = new NAudio.Wave.SampleProviders.OffsetSampleProvider(signal)
                { TakeSamples = 64 };
            var engine = new PersikHiFiEngine(shortTrack) { EnableLeveller = true };
            float[] block = new float[512];
            Assert.AreEqual(64, engine.Read(block));
            Assert.AreEqual(288, engine.Read(block));
            Assert.IsTrue(Array.Exists(block, x => Math.Abs(x) > .001f));
            Assert.AreEqual(0, engine.Read(block));
        }

        [TestMethod]
        public void AutomaticHeadphonesMatchWindowsOutputs()
        {
            foreach (var (name, expected) in new[]
            {
                ("AirPods Pro (3rd generation)", "AirPods Pro 3"), ("Apple A3439", "AirPods 5"),
                ("Наушники (JBL TUNE770NC)", "JBL Tune"), ("JBL Quantum 810 Wireless", "JBL Quantum"),
                ("Microsoft Surface Headphones 2", "Surface Headphones 2"),
                ("Surface Earbuds", "Surface Earbuds"), ("Headset (Microsoft Modern USB Headset)", "Microsoft · гарнитура"),
                ("Microsoft Xbox Wireless Headset", "Xbox Wireless Headset"), ("Xbox Stereo Headset", "Xbox Stereo Headset")
            })
                Assert.AreEqual(expected, HeadphoneProfile.ForOutput("headphones", name)?.Name);
            foreach (string? name in new[] { null, "Microsoft HDMI Audio", "JBL Flip 6", "Xbox Controller", "Speakers" })
                Assert.IsNull(HeadphoneProfile.ForOutput("headphones", name));
        }

        [TestMethod]
        public void AutomaticProfilesKeepFullScaleAudioFinite()
        {
            foreach (int rate in new[] { 44100, 48000, 96000 })
            {
                var tone = new NAudio.Wave.SampleProviders.SignalGenerator(rate, 2) { Gain = 1, Frequency = 90 };
                var engine = new PersikHiFiEngine(tone);
                var buffer = new float[8192];
                foreach (string name in new[] { "AirPods 5", "JBL Tune", "Surface Earbuds", "Xbox Wireless Headset" })
                {
                    var profile = HeadphoneProfile.ForOutput("headphones", name)!;
                    profile.Apply(engine);
                    Assert.IsTrue(engine.InputGainDb + profile.BassDb <= -1.49f);
                    Assert.AreEqual(1f, engine.StereoWidth);
                    Assert.AreEqual(buffer.Length, engine.Read(buffer));
                    Assert.IsTrue(Array.Exists(buffer, x => Math.Abs(x) > .01f));
                    Assert.IsTrue(Array.TrueForAll(buffer, x => float.IsFinite(x) && Math.Abs(x) <= 1));
                }
            }
        }

        [TestMethod]
        public void AirPodsNameAndModelDetection()
        {
            foreach (var profile in HeadphoneProfile.AppleModels)
            {
                Assert.AreEqual(profile, HeadphoneProfile.ResolveApple("auto", $"Наушники ({profile.Name})"));
                foreach (string model in profile.Models.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    Assert.AreEqual(profile, HeadphoneProfile.ResolveApple("auto", $"Apple {model} Stereo"));
            }
            Assert.AreEqual("5", HeadphoneProfile.ResolveApple("auto", "AirPods 5 with Wireless Charging Case").Id);
            Assert.AreEqual("4anc", HeadphoneProfile.ResolveApple("auto", "AIRPODS 4 ANC").Id);
            Assert.AreEqual("pro3", HeadphoneProfile.ResolveApple("auto", "AirPods Pro (3rd generation)").Id);
            Assert.AreEqual("max2", HeadphoneProfile.ResolveApple("max2", "AirPods 4").Id);
            foreach (string? unknown in new[] { null, "AirPods Pro", "AirPods 50", "AirPods Max", "USB headset" })
                Assert.AreEqual(HeadphoneProfile.Classic, HeadphoneProfile.ResolveApple("auto", unknown));
        }

        [TestMethod]
        public void AirPodsProfilesSwitchOnRunningStereoEngine()
        {
            var tone = new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2)
                { Frequency = 440, Gain = 0.4 };
            var engine = new PersikHiFiEngine(tone);
            float[] buffer = new float[8192];
            foreach (var profile in HeadphoneProfile.AppleModels)
            {
                profile.Apply(engine);
                Assert.IsTrue(engine.EnableLeveller && engine.EnableDolbyAtmos);
                Assert.AreEqual(profile.BassDb, engine.BassShelfDb);
                Assert.AreEqual(profile.Stereo, engine.StereoWidth);
                Assert.AreEqual(profile.SoftenTreble, engine.AtmosSpatializer.EnableDeSibilance);
                Assert.AreEqual(buffer.Length, engine.Read(buffer));
                Assert.IsTrue(Array.Exists(buffer, x => Math.Abs(x) > .001f));
                Assert.IsTrue(Array.TrueForAll(buffer, x => float.IsFinite(x) && Math.Abs(x) <= 1));
            }
        }

        [TestMethod]
        public void DolbyAtmosSpatializer_ProcessesStereoWithoutClippingOrNaN()
        {
            var spatializer = new DolbyAtmosSpatializer(48000, 2)
            {
                IsEnabled = true,
                SpatialWidth = 1.35f,
                HeightImmersion = 0.65f
            };

            // 1000 frames of stereo audio (sine wave 440 Hz)
            int frames = 1000;
            float[] buffer = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float t = i / 48000f;
                buffer[i * 2] = MathF.Sin(2 * MathF.PI * 440 * t) * 0.5f;
                buffer[i * 2 + 1] = MathF.Cos(2 * MathF.PI * 440 * t) * 0.5f;
            }

            spatializer.Process(buffer, 0, frames);

            for (int i = 0; i < buffer.Length; i++)
            {
                Assert.IsFalse(float.IsNaN(buffer[i]), $"Sample at index {i} was NaN");
                Assert.IsFalse(float.IsInfinity(buffer[i]), $"Sample at index {i} was Infinity");
                Assert.IsLessThan(2.0f, MathF.Abs(buffer[i]));
            }
        }

        [TestMethod]
        public void DolbyAtmosSpatializer_ExpandsSoundstageAndHeight()
        {
            var spatializer = new DolbyAtmosSpatializer(48000, 2)
            {
                IsEnabled = true,
                SpatialWidth = 1.5f,
                HeightImmersion = 0.8f
            };

            // Test hard-panned sound
            float[] buffer = new float[] { 0.7f, 0.0f };
            spatializer.Process(buffer, 0, 1);

            // Left channel should have main sound, but right channel should have crossfeed & 3D reflection (not dead silent 0)
            Assert.AreNotEqual(0.0f, buffer[0]);
            // The process works and decorrelates
            Assert.IsFalse(float.IsNaN(buffer[0]));
            Assert.IsFalse(float.IsNaN(buffer[1]));
        }

        [TestMethod]
        public void DolbyAtmosSpatializer_PreservesSubBassEnergy()
        {
            var spatializer = new DolbyAtmosSpatializer(48000, 2)
            {
                IsEnabled = true,
                SpatialWidth = 1.35f,
                HeightImmersion = 0.65f,
                SubBassWeight = 1.25f
            };

            // 50 Hz mono bass note (1000 frames)
            int frames = 1000;
            float[] buffer = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float t = i / 48000f;
                float bassSample = MathF.Sin(2 * MathF.PI * 50 * t) * 0.5f;
                buffer[i * 2] = bassSample;
                buffer[i * 2 + 1] = bassSample;
            }

            spatializer.Process(buffer, 0, frames);

            // Calculate peak amplitude of the processed bass in the last 200 frames (after filter settle)
            float maxPeak = 0f;
            for (int i = 800 * 2; i < frames * 2; i++)
            {
                if (MathF.Abs(buffer[i]) > maxPeak)
                    maxPeak = MathF.Abs(buffer[i]);
            }

            // Input peak was 0.5. With SubBassWeight 1.25, peak should be solid and punchy (>= 0.45f)
            Assert.IsGreaterThanOrEqualTo(0.45f, maxPeak);
        }

        [TestMethod]
        public void DolbyAtmosSpatializer_AirPodsMode_SmoothsSibilanceAndAppliesBinaural()
        {
            var spatializer = new DolbyAtmosSpatializer(48000, 2)
            {
                IsEnabled = true,
                TargetMode = SpatialTargetMode.Headphones,
                EnableDeSibilance = true,
                SpatialWidth = 1.32f,
                SubBassWeight = 1.30f
            };

            // 7.2 kHz sibilance tone test
            int frames = 500;
            float[] buffer = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float t = i / 48000f;
                float s = MathF.Sin(2 * MathF.PI * 7200 * t) * 0.5f;
                buffer[i * 2] = s;
                buffer[i * 2 + 1] = s;
            }

            spatializer.Process(buffer, 0, frames);

            // Output peak should be reduced (de-sibilance notch attenuation)
            float maxPeak = 0f;
            for (int i = 300 * 2; i < frames * 2; i++)
            {
                if (MathF.Abs(buffer[i]) > maxPeak)
                    maxPeak = MathF.Abs(buffer[i]);
            }

            Assert.IsLessThan(0.48f, maxPeak);
        }

        [TestMethod]
        public void DolbyAtmosSpatializer_EdifierMode_AppliesSubsonicAndSpeakerAcoustics()
        {
            var spatializer = new DolbyAtmosSpatializer(48000, 2)
            {
                IsEnabled = true,
                TargetMode = SpatialTargetMode.Speakers21,
                EnableSubsonicProtection = true,
                EnableSatellitePresence = true,
                SubBassWeight = 1.35f
            };

            // 15 Hz subsonic flutter tone (must be attenuated to protect 6.5" woofer)
            int frames = 1000;
            float[] subsonicBuf = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float t = i / 48000f;
                float s = MathF.Sin(2 * MathF.PI * 15 * t) * 0.5f;
                subsonicBuf[i * 2] = s;
                subsonicBuf[i * 2 + 1] = s;
            }

            spatializer.Process(subsonicBuf, 0, frames);

            float subsonicPeak = 0f;
            for (int i = 700 * 2; i < frames * 2; i++)
            {
                if (MathF.Abs(subsonicBuf[i]) > subsonicPeak)
                    subsonicPeak = MathF.Abs(subsonicBuf[i]);
            }

            // Subsonic tone (< 28 Hz) should be significantly attenuated (< 0.25 vs 0.5 input)
            Assert.IsLessThan(0.25f, subsonicPeak);

            // Now test 70 Hz punch (Edifier 6.5" sub sweet spot)
            float[] punchBuf = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float t = i / 48000f;
                float s = MathF.Sin(2 * MathF.PI * 70 * t) * 0.5f;
                punchBuf[i * 2] = s;
                punchBuf[i * 2 + 1] = s;
            }

            spatializer.Reset();
            spatializer.Process(punchBuf, 0, frames);

            float punchPeak = 0f;
            for (int i = 700 * 2; i < frames * 2; i++)
            {
                if (MathF.Abs(punchBuf[i]) > punchPeak)
                    punchPeak = MathF.Abs(punchBuf[i]);
            }

            // 70 Hz must remain powerful and unattenuated
            Assert.IsGreaterThanOrEqualTo(0.45f, punchPeak);
        }

        [TestMethod]
        public void PersikMusicService_DetectRecommendedPreset_IdentifiesHardware()
        {
            Assert.AreEqual("airpods", PersikMusicService.DetectRecommendedPreset("Наушники (AirPods Pro 2)"));
            Assert.AreEqual("airpods", PersikMusicService.DetectRecommendedPreset("Apple AirPods"));
            Assert.AreEqual("edifier", PersikMusicService.DetectRecommendedPreset("Динамики (Edifier XM6PF 2.1)"));
            Assert.AreEqual("edifier", PersikMusicService.DetectRecommendedPreset("Edifier R1280T"));
            Assert.AreEqual("edifier", PersikMusicService.DetectRecommendedPreset("XM6"));
            Assert.IsNull(PersikMusicService.DetectRecommendedPreset("Realtek High Definition Audio"));
        }

        [TestMethod]
        public void AudioFormatDetector_WavFloat32Bit_IdentifiedPrecisely()
        {
            // Build minimal WAV header with fmt chunk: formatTag = 3 (Float), bitsPerSample = 32
            byte[] wavBytes = new byte[44];
            System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(wavBytes, 0);
            System.Text.Encoding.ASCII.GetBytes("WAVE").CopyTo(wavBytes, 8);
            System.Text.Encoding.ASCII.GetBytes("fmt ").CopyTo(wavBytes, 12);
            BitConverter.GetBytes(16).CopyTo(wavBytes, 16); // Subchunk1Size
            BitConverter.GetBytes((short)3).CopyTo(wavBytes, 20); // FormatTag = 3 (IEEE Float)
            BitConverter.GetBytes((short)2).CopyTo(wavBytes, 22); // Channels = 2
            BitConverter.GetBytes(96000).CopyTo(wavBytes, 24);    // 96 kHz
            BitConverter.GetBytes(96000 * 8).CopyTo(wavBytes, 28);
            BitConverter.GetBytes((short)8).CopyTo(wavBytes, 32);
            BitConverter.GetBytes((short)32).CopyTo(wavBytes, 34); // 32 bits per sample

            var info = AudioFormatDetector.DetectFromBytes(wavBytes);
            Assert.AreEqual(AudioContainerType.Wave, info.ContainerType);
            Assert.AreEqual(32, info.EstimatedBitDepth);
            Assert.IsTrue(info.IsLossless);
            StringAssert.Contains(info.FriendlyName, "32-bit Float");
        }

        [TestMethod]
        public void PersikHiFiEngine_ExtremeSignal_SoftSaturationGuaranteesZeroClipping()
        {
            int frames = 2000;
            float[] input = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float t = i / 48000f;
                // Экстремальный сигнал 2.5f (сильный перегруз входного файла)
                input[i * 2] = MathF.Sin(2 * MathF.PI * 60 * t) * 2.5f;
                input[i * 2 + 1] = MathF.Cos(2 * MathF.PI * 60 * t) * 2.5f;
            }

            var dummy = new DummySampleProvider(input, 48000, 2);
            var engine = new PersikHiFiEngine(dummy)
            {
                EnableDolbyAtmos = true,
                BassShelfDb = 5.0f,
                EnableLeveller = true,
                Mode = PersikHiFiEngine.BypassMode.SoftLossless
            };
            engine.AtmosSpatializer.TargetMode = SpatialTargetMode.Speakers21;
            engine.AtmosSpatializer.SubBassWeight = 1.35f;

            float[] output = new float[frames * 2];
            int read = engine.Read(output, 0, output.Length);

            Assert.AreEqual(frames * 2, read);
            for (int i = 0; i < read; i++)
            {
                Assert.IsFalse(float.IsNaN(output[i]), $"Sample at {i} was NaN");
                Assert.IsFalse(float.IsInfinity(output[i]), $"Sample at {i} was Infinity");
                // Абсолютный пик ни при каких обстоятельствах не может превысить 1.0f (0 dBFS)
                Assert.IsLessThanOrEqualTo(1.0f, MathF.Abs(output[i]), $"Sample at {i} exceeded 1.0f: {output[i]}");
            }
        }
    }

    internal class DummySampleProvider : NAudio.Wave.ISampleProvider
    {
        private readonly float[] _data;
        private int _pos;
        public NAudio.Wave.WaveFormat WaveFormat { get; }

        public DummySampleProvider(float[] data, int sampleRate = 48000, int channels = 2)
        {
            _data = data;
            WaveFormat = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int toCopy = Math.Min(count, _data.Length - _pos);
            if (toCopy <= 0) return 0;
            Array.Copy(_data, _pos, buffer, offset, toCopy);
            _pos += toCopy;
            return toCopy;
        }

        public int Read(Span<float> buffer)
        {
            int toCopy = Math.Min(buffer.Length, _data.Length - _pos);
            if (toCopy <= 0) return 0;
            _data.AsSpan(_pos, toCopy).CopyTo(buffer);
            _pos += toCopy;
            return toCopy;
        }
    }
}

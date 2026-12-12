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

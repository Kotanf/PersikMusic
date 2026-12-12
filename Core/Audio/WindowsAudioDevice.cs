using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace PersikMusic.Core.Audio
{
    [SupportedOSPlatform("windows")]
    public sealed record AudioDeviceInfo(
        string Id,
        string Name,
        bool IsDefault,
        int SampleRate,
        int Channels,
        int BitsPerSample,
        bool SupportsExclusive = false,
        int MaxExclusiveSampleRate = 0,
        int MaxExclusiveBitDepth = 0)
    {
        public string DisplayTitle => IsDefault ? $"{Name} (По умолчанию)" : Name;

        /// <summary>
        /// Если устройство принимает эксклюзивный WASAPI — показываем реальный потолок ЦАП,
        /// иначе формат микшера Windows (shared-режим, там всегда ресемплинг в формат микшера).
        /// </summary>
        public string FormatBadge => SupportsExclusive
            ? $"Exclusive: до {MaxExclusiveBitDepth}-bit / {MaxExclusiveSampleRate / 1000.0:0.#} kHz"
            : $"Микшер Windows: {BitsPerSample}-bit / {SampleRate / 1000.0:0.#} kHz";
    }

    /// <summary>
    /// Управляет списком устройств вывода WASAPI в Windows (ЦАП, звуковые карты, наушники)
    /// и подбирает формат для bit-perfect вывода в эксклюзивном режиме.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static class WindowsAudioDeviceManager
    {
        private static readonly int[] ProbeRates = { 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000 };
        private static readonly int[] ProbeBits = { 16, 24, 32 };

        public static IReadOnlyList<AudioDeviceInfo> GetOutputDevices(bool probeExclusive = true)
        {
            var list = new List<AudioDeviceInfo>();

            try
            {
                using var enumerator = new MMDeviceEnumerator();

                string defaultId = string.Empty;
                try
                {
                    using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    defaultId = def.ID;
                }
                catch
                {
                    // нет устройства по умолчанию
                }

                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    // Каждый MMDevice (и его AudioClient) — COM-объект: обязательно освобождаем.
                    using (device)
                    {
                        try
                        {
                            using var client = device.CreateAudioClient();
                            var mix = client.MixFormat;
                            bool isDef = string.Equals(device.ID, defaultId, StringComparison.OrdinalIgnoreCase);

                            bool exclusive = false;
                            int maxRate = 0, maxBits = 0;
                            if (probeExclusive)
                                exclusive = ProbeExclusive(device, out maxRate, out maxBits);

                            list.Add(new AudioDeviceInfo(
                                Id: device.ID,
                                Name: device.FriendlyName,
                                IsDefault: isDef,
                                SampleRate: mix.SampleRate,
                                Channels: mix.Channels,
                                BitsPerSample: mix.BitsPerSample,
                                SupportsExclusive: exclusive,
                                MaxExclusiveSampleRate: maxRate,
                                MaxExclusiveBitDepth: maxBits));
                        }
                        catch
                        {
                            // Endpoint временно недоступен
                        }
                    }
                }
            }
            catch
            {
                // MMDeviceEnumerator недоступен
            }

            if (list.Count == 0)
            {
                list.Add(new AudioDeviceInfo(
                    Id: string.Empty,
                    Name: "Основное устройство Windows",
                    IsDefault: true,
                    SampleRate: 48000,
                    Channels: 2,
                    BitsPerSample: 24));
            }

            return list.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name).ToList();
        }

        /// <summary>
        /// Возвращает устройство по Id. Если оно отключено/не найдено — устройство по умолчанию
        /// (раньше возвращался null, и воспроизведение падало после отключения ЦАП/наушников).
        /// Вызывающая сторона должна сделать Dispose() результата.
        /// </summary>
        public static MMDevice? GetDeviceById(string? deviceId)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();

                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    try
                    {
                        var dev = enumerator.GetDevice(deviceId);
                        if (dev.State == DeviceState.Active)
                            return dev;
                        dev.Dispose();
                    }
                    catch
                    {
                        // устройство пропало — падаем в default
                    }
                }

                return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Подбирает формат для эксклюзивного WASAPI БЕЗ ресемплинга: та же частота, что у трека,
        /// разрядность не ниже исходной (дополнение нулями до 24/32 бит остаётся bit-perfect).
        /// Возвращает null, если устройство не принимает такую частоту в эксклюзиве.
        /// </summary>
        public static WaveFormat? FindBestExclusiveFormat(MMDevice device, int sampleRate, int sourceBits, int channels = 2)
        {
            if (device == null || sampleRate <= 0) return null;

            try
            {
                using var client = device.CreateAudioClient();

                foreach (int bits in ProbeBits.Where(b => b >= sourceBits))
                {
                    foreach (var fmt in Candidates(sampleRate, bits, channels))
                    {
                        if (IsSupportedExclusive(client, fmt))
                            return fmt;
                    }
                }
            }
            catch
            {
                // устройство занято/недоступно
            }

            return null;
        }

        private static bool ProbeExclusive(MMDevice device, out int maxRate, out int maxBits)
        {
            maxRate = 0;
            maxBits = 0;

            try
            {
                using var client = device.CreateAudioClient();

                foreach (int rate in ProbeRates)
                {
                    foreach (int bits in ProbeBits)
                    {
                        bool ok = Candidates(rate, bits, 2).Any(f => IsSupportedExclusive(client, f));
                        if (!ok) continue;

                        if (rate > maxRate) maxRate = rate;
                        if (bits > maxBits) maxBits = bits;
                    }
                }
            }
            catch
            {
                // игнорируем
            }

            return maxRate > 0;
        }

        private static IEnumerable<WaveFormat> Candidates(int rate, int bits, int channels)
        {
            if (bits == 32)
            {
                yield return WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
                yield return new WaveFormatExtensible(rate, 32, channels);
            }
            else
            {
                yield return new WaveFormat(rate, bits, channels);
                yield return new WaveFormatExtensible(rate, bits, channels);
            }
        }

        private static bool IsSupportedExclusive(AudioClient client, WaveFormat format)
        {
            try
            {
                return client.IsFormatSupported(AudioClientShareMode.Exclusive, format);
            }
            catch
            {
                return false;
            }
        }
    }
}

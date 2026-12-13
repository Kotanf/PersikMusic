using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace PersikMusic.Core.Audio
{
    public enum AudioContainerType
    {
        Unknown,
        Flac,
        Wave,
        Mp3,
        Ogg,
        AacM4a
    }

    public readonly record struct AudioFormatInfo(
        AudioContainerType ContainerType,
        string PreferredExtension,
        string FriendlyName,
        bool IsLossless,
        int EstimatedBitDepth,
        int SampleRate = 0,
        int Channels = 0,
        bool IsFloat = false)
    {
        public string MimeType => ContainerType switch
        {
            AudioContainerType.Flac => "audio/flac",
            AudioContainerType.Wave => "audio/wav",
            AudioContainerType.Mp3 => "audio/mpeg",
            AudioContainerType.Ogg => "audio/ogg",
            AudioContainerType.AacM4a when PreferredExtension == ".aac" => "audio/aac",
            AudioContainerType.AacM4a => "audio/mp4",
            _ => "application/octet-stream"
        };

        /// <summary>Настоящий Hi-Res: lossless и (глубина > 16 бит ИЛИ частота > 48 кГц).</summary>
        public bool IsHiRes => IsLossless && (EstimatedBitDepth > 16 || SampleRate > 48000);

        // Запасные значения (когда заголовок не удалось прочитать). Разрядность НЕ выдумываем.
        public static readonly AudioFormatInfo Unknown = new(
            AudioContainerType.Unknown, ".bin", "Unknown Audio", false, 16);

        public static readonly AudioFormatInfo Flac = new(
            AudioContainerType.Flac, ".flac", "FLAC Lossless", true, 16);

        public static readonly AudioFormatInfo Wave = new(
            AudioContainerType.Wave, ".wav", "WAV PCM", true, 16);

        public static readonly AudioFormatInfo Mp3 = new(
            AudioContainerType.Mp3, ".mp3", "MP3 Audio", false, 16);

        public static readonly AudioFormatInfo Ogg = new(
            AudioContainerType.Ogg, ".ogg", "OGG Vorbis", false, 16);

        public static readonly AudioFormatInfo Adts = new(
            AudioContainerType.AacM4a, ".aac", "AAC (ADTS)", false, 16);

        public static readonly AudioFormatInfo AacM4a = new(
            AudioContainerType.AacM4a, ".m4a", "AAC/M4A Audio", false, 16);
    }

    /// <summary>
    /// Детектор контейнеров и Hi-Fi форматов по сигнатурам (magic bytes).
    /// Распознаёт настоящий формат файлов с «чужим» расширением (.psc и т.п.) и честно
    /// читает разрядность / частоту / каналы из заголовка FLAC STREAMINFO и WAV fmt-чанка.
    /// </summary>
    public static class AudioFormatDetector
    {
        private static readonly byte[] OpusHead = Encoding.ASCII.GetBytes("OpusHead");
        private static readonly byte[] VorbisTag = Encoding.ASCII.GetBytes("vorbis");
        private static readonly byte[] OggFlacTag = { 0x7F, 0x46, 0x4C, 0x41, 0x43 }; // 0x7F "FLAC"

        public static AudioFormatInfo DetectFromBytes(ReadOnlySpan<byte> header)
        {
            if (header.Length < 4)
                return AudioFormatInfo.Unknown;

            // ID3v2 может стоять перед чем угодно (в т.ч. перед fLaC): пропускаем тег.
            if (header[0] == (byte)'I' && header[1] == (byte)'D' && header[2] == (byte)'3')
            {
                int tagEnd = Id3TagLength(header);
                if (tagEnd > 0 && tagEnd + 4 <= header.Length)
                {
                    var inner = DetectFromBytes(header[tagEnd..]);
                    if (inner.ContainerType != AudioContainerType.Unknown)
                        return inner;
                }
                return AudioFormatInfo.Mp3;
            }

            // FLAC: 'fLaC'
            if (header[0] == 0x66 && header[1] == 0x4C && header[2] == 0x61 && header[3] == 0x43)
                return ParseFlac(header);

            // WAV: 'RIFF'/'RF64' .... 'WAVE'
            if (header.Length >= 12 &&
                ((header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F') ||
                 (header[0] == (byte)'R' && header[1] == (byte)'F' && header[2] == (byte)'6' && header[3] == (byte)'4')) &&
                header[8] == (byte)'W' && header[9] == (byte)'A' && header[10] == (byte)'V' && header[11] == (byte)'E')
                return ParseWave(header);

            // Ogg: 'OggS'
            if (header[0] == 0x4F && header[1] == 0x67 && header[2] == 0x67 && header[3] == 0x53)
                return ParseOgg(header);

            // M4A / MP4: '....ftyp'
            if (header.Length >= 8 &&
                header[4] == (byte)'f' && header[5] == (byte)'t' && header[6] == (byte)'y' && header[7] == (byte)'p')
                return AudioFormatInfo.AacM4a;

            if (header[0] == 0xFF && (header[1] & 0xE0) == 0xE0)
            {
                // ADTS AAC: layer = 00. MP3: layer != 00. Раньше ADTS ошибочно определялся как MP3.
                if ((header[1] & 0x06) == 0)
                    return AudioFormatInfo.Adts;

                // MP3 frame sync: версия не «reserved» (01), layer не «reserved» (00)
                if ((header[1] & 0x18) != 0x08)
                    return AudioFormatInfo.Mp3;
            }

            return AudioFormatInfo.Unknown;
        }

        public static AudioFormatInfo DetectFromFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return AudioFormatInfo.Unknown;

            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var buffer = new byte[256];
                int read = ReadFully(fs, buffer);

                if (read >= 4)
                {
                    var detected = DetectFromBytes(buffer.AsSpan(0, read));

                    // ID3-тег длиннее буфера (обложка): прыгаем за тег и смотрим, что внутри.
                    if (detected.ContainerType == AudioContainerType.Mp3 && read >= 10 &&
                        buffer[0] == (byte)'I' && buffer[1] == (byte)'D' && buffer[2] == (byte)'3')
                    {
                        int tagEnd = Id3TagLength(buffer.AsSpan(0, read));
                        if (tagEnd > read && tagEnd < fs.Length)
                        {
                            fs.Position = tagEnd;
                            int innerRead = ReadFully(fs, buffer);
                            if (innerRead >= 4)
                            {
                                var inner = DetectFromBytes(buffer.AsSpan(0, innerRead));
                                if (inner.ContainerType != AudioContainerType.Unknown)
                                    return inner;
                            }
                        }
                    }

                    if (detected.ContainerType != AudioContainerType.Unknown)
                        return detected;
                }
            }
            catch
            {
                // fallback to extension
            }

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            return ext switch
            {
                ".flac" => AudioFormatInfo.Flac,
                ".wav" => AudioFormatInfo.Wave,
                ".mp3" => AudioFormatInfo.Mp3,
                ".ogg" or ".opus" => AudioFormatInfo.Ogg,
                ".aac" => AudioFormatInfo.Adts,
                ".m4a" => AudioFormatInfo.AacM4a,
                _ => AudioFormatInfo.Unknown
            };
        }

        // ───────────────────────── FLAC ─────────────────────────

        private static AudioFormatInfo ParseFlac(ReadOnlySpan<byte> h)
        {
            int bitDepth = 0, sampleRate = 0, channels = 0;

            // 'fLaC'(4) + заголовок блока(4) + STREAMINFO. Первый блок обязан быть STREAMINFO (тип 0).
            // STREAMINFO: 2+2 blocksize, 3+3 framesize (offset 8..17), затем
            // 20 бит sample rate | 3 бита channels-1 | 5 бит bps-1 | 36 бит samples.
            if (h.Length >= 22 && (h[4] & 0x7F) == 0)
            {
                sampleRate = (h[18] << 12) | (h[19] << 4) | (h[20] >> 4);
                channels = ((h[20] >> 1) & 0x07) + 1;
                bitDepth = (((h[20] & 0x01) << 4) | (h[21] >> 4)) + 1;
            }

            // Допускаем любую валидную разрядность (раньше 20-bit терялся и подменялся на 24).
            if (bitDepth < 4 || bitDepth > 32)
                return new AudioFormatInfo(AudioContainerType.Flac, ".flac", "FLAC Lossless", true, 16);

            return new AudioFormatInfo(
                AudioContainerType.Flac, ".flac",
                $"FLAC {bitDepth}-bit{FormatRate(sampleRate)}",
                true, bitDepth, sampleRate, channels);
        }

        // ───────────────────────── WAV ─────────────────────────

        private static AudioFormatInfo ParseWave(ReadOnlySpan<byte> h)
        {
            int bits = 0, rate = 0, channels = 0;
            bool isFloat = false, found = false;

            // Проходим по чанкам (fmt может стоять не сразу, например после JUNK/ds64).
            long pos = 12;
            while (pos + 8 <= h.Length)
            {
                int p = (int)pos;
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(p + 4, 4));

                if (h[p] == (byte)'f' && h[p + 1] == (byte)'m' && h[p + 2] == (byte)'t' && h[p + 3] == (byte)' ')
                {
                    int d = p + 8;
                    if (d + 16 <= h.Length)
                    {
                        ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(d, 2));
                        channels = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(d + 2, 2));
                        rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(d + 4, 4));
                        int container = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(d + 14, 2));
                        bits = container;
                        isFloat = tag == 3;

                        // WAVE_FORMAT_EXTENSIBLE: реальная разрядность и тип (PCM/Float) в SubFormat GUID
                        if (tag == 0xFFFE && size >= 40 && d + 26 <= h.Length)
                        {
                            int valid = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(d + 18, 2));
                            if (valid > 0 && valid <= container)
                                bits = valid;
                            isFloat = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(d + 24, 2)) == 3;
                        }
                        found = true;
                    }
                    break;
                }

                pos += 8L + size + (size & 1);
            }

            if (!found || bits <= 0)
                return AudioFormatInfo.Wave;

            string kind = isFloat ? "Float" : "PCM";
            return new AudioFormatInfo(
                AudioContainerType.Wave, ".wav",
                $"WAV {bits}-bit {kind}{FormatRate(rate)}",
                true, bits, rate, channels, isFloat);
        }

        // ───────────────────────── OGG ─────────────────────────

        private static AudioFormatInfo ParseOgg(ReadOnlySpan<byte> h)
        {
            var head = h[..Math.Min(h.Length, 128)];

            if (head.IndexOf(OggFlacTag) >= 0)
                return new AudioFormatInfo(AudioContainerType.Ogg, ".ogg", "Ogg FLAC", true, 16);

            if (head.IndexOf(OpusHead) >= 0)
                return new AudioFormatInfo(AudioContainerType.Ogg, ".opus", "Opus", false, 16);

            if (head.IndexOf(VorbisTag) >= 0)
                return AudioFormatInfo.Ogg;

            return AudioFormatInfo.Ogg;
        }

        // ───────────────────────── helpers ─────────────────────────

        private static int Id3TagLength(ReadOnlySpan<byte> h)
        {
            if (h.Length < 10) return 0;
            int size = ((h[6] & 0x7F) << 21) | ((h[7] & 0x7F) << 14) | ((h[8] & 0x7F) << 7) | (h[9] & 0x7F);
            int footer = (h[5] & 0x10) != 0 ? 10 : 0;
            return 10 + size + footer;
        }

        private static int ReadFully(Stream s, byte[] buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int n = s.Read(buffer, total, buffer.Length - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        private static string FormatRate(int rate)
            => rate > 0 ? $" / {(rate / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)} kHz" : string.Empty;
    }
}

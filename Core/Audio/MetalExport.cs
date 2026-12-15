using MeltySynth;
using NAudio.Wave;

namespace PersikMusic.Core.Audio;

internal static class MetalExport
{
    internal static void Save(string bank, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.GetExtension(destination).Equals(".wav", StringComparison.OrdinalIgnoreCase) ||
            !Path.GetExtension(bank).Equals(".sf2", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Проверьте расширения файлов.");

        using var source = File.OpenRead(bank);
        if (source.Length is < 12 or > 128 * 1024 * 1024)
            throw new InvalidDataException("Нужен SoundFont размером до 128 МиБ.");
        using var synth = new MetalProvider(new SoundFont(source), Random.Shared, token);
        var samples = new float[8192];
        string temp = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var wav = new WaveFileWriter(temp, new WaveFormat(synth.WaveFormat.SampleRate, 16, 2)))
            {
                int count;
                while ((count = synth.Read(samples)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    for (int i = 0; i < count; i++)
                        samples[i] = Math.Clamp(samples[i], -1f, 1f);
                    wav.WriteSamples(samples, 0, count);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}

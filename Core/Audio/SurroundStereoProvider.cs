using NAudio.Wave;

namespace PersikMusic.Core.Audio;

// Default Windows channel order, with LFE excluded for 5.1 and larger layouts.
internal sealed class SurroundStereoProvider(ISampleProvider source) : ISampleProvider
{
    private readonly float[] _input = new float[8 * 2048];
    public WaveFormat WaveFormat { get; } = source.WaveFormat.Channels is >= 3 and <= 8
        ? WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2)
        : throw new ArgumentException("Expected 3 to 8 channels.", nameof(source));

    public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> output)
    {
        int channels = source.WaveFormat.Channels;
        const float side = .70710678f;
        float gain = 1 / (1 + side * (channels switch { 3 or 4 => 1, 5 or 6 => 2, _ => 3 }));
        int written = 0;
        while (output.Length - written >= 2)
        {
            int frames = Math.Min((output.Length - written) / 2, _input.Length / channels);
            int read = source.Read(_input.AsSpan(0, frames * channels));
            if (read < channels) break;
            for (int i = 0; i + channels <= read; i += channels)
            {
                float center = channels == 4 ? 0 : _input[i + 2];
                float left = center, right = center;
                if (channels >= 4)
                {
                    left += _input[i + channels - 2];
                    right += _input[i + channels - 1];
                }
                if (channels >= 7)
                {
                    left += _input[i + 4];
                    right += _input[i + (channels == 7 ? 4 : 5)];
                }
                output[written++] = (_input[i] + side * left) * gain;
                output[written++] = (_input[i + 1] + side * right) * gain;
            }
        }
        return written;
    }
}

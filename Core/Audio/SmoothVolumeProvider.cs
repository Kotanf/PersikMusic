using NAudio.Wave;

namespace PersikMusic.Core.Audio;

// Apply a 10 ms smooth ramp per frame, even when a read ends mid-ramp.
internal sealed class SmoothVolumeProvider(ISampleProvider source) : ISampleProvider
{
    private float _requested = 1;
    private GainRamp _ramp = new(1);
    private bool _initialized;
    private float _gain = 1f;
    private readonly float _release = MathF.Exp(-1f / (.08f * source.WaveFormat.SampleRate));
    public WaveFormat WaveFormat => source.WaveFormat;
    public float Volume
    {
        get => Volatile.Read(ref _requested);
        set => Volatile.Write(ref _requested, float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0);
    }

    public int Read(Span<float> samples)
    {
        int count = source.Read(samples);
        if (count == 0) return 0;
        float requested = Volume;
        if (!_initialized)
        {
            _ramp = new GainRamp(requested);
            _initialized = true;
        }
        else if (requested != _ramp.Target)
            _ramp.MoveTo(requested, WaveFormat.SampleRate / 100);

        _ramp.Apply(samples[..count], WaveFormat.Channels);
        // Guard direct playback too. Link channels and leave in-range PCM at unity.
        int channels = WaveFormat.Channels;
        for (int i = 0; i < count; i += channels)
        {
            var frame = samples.Slice(i, Math.Min(channels, count - i));
            float peak = 0;
            foreach (ref float sample in frame)
            {
                if (!float.IsFinite(sample)) sample = 0;
                peak = MathF.Max(peak, MathF.Abs(sample));
            }
            if (_gain == 1 && peak <= 1) continue;
            float limit = peak > 1 ? .89125094f / peak : 1f;
            float deficit = (1 - _gain) * _release;
            _gain = MathF.Min(limit, deficit < .00001f ? 1 : 1 - deficit);
            foreach (ref float sample in frame) sample *= _gain;
        }
        return count;
    }
}

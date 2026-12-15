using NAudio.Wave;

namespace PersikMusic.Core.Audio;

// Apply a 10 ms smooth ramp per frame, even when a read ends mid-ramp.
internal sealed class SmoothVolumeProvider(ISampleProvider source) : ISampleProvider
{
    private float _requested = 1;
    private GainRamp _ramp = new(1);
    private bool _initialized;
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
        return count;
    }
}

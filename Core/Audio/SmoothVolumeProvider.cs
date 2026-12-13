using NAudio.Wave;

namespace PersikMusic.Core.Audio;

// Apply a 10 ms linear ramp per frame, even when a read ends mid-ramp.
internal sealed class SmoothVolumeProvider(ISampleProvider source) : ISampleProvider
{
    private float _requested = 1, _target = 1, _gain = 1;
    private int _remaining;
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
            _gain = _target = requested;
            _initialized = true;
        }
        else if (requested != _target)
        {
            _target = requested;
            _remaining = Math.Max(1, WaveFormat.SampleRate / 100);
        }

        int channels = WaveFormat.Channels;
        int i = 0;
        while (_remaining > 0 && i < count)
        {
            _gain += (_target - _gain) / _remaining;
            if (--_remaining == 0) _gain = _target;
            int end = Math.Min(i + channels, count);
            while (i < end) samples[i++] *= _gain;
        }
        if (_gain == 0) samples[i..count].Clear();
        else if (_gain != 1)
            for (; i < count; i++) samples[i] *= _gain;
        return count;
    }
}

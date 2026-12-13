using NAudio.Wave;

namespace PersikMusic.Core.Audio;

// One gain per frame keeps channels aligned. No timers or allocations on the audio thread.
internal sealed class TransitionProvider(ISampleProvider source) : ISampleProvider
{
    internal static double ClampDuration(double seconds) =>
        double.IsFinite(seconds) ? Math.Clamp(seconds, .5, 10) : 1.5;

    internal static bool IsDue(double duration, double remaining, double seconds) =>
        duration >= 6 && remaining > 0 && remaining <= Math.Min(duration / 2, ClampDuration(seconds) + .3);

    private float _gain = 1;
    private int _remaining;
    private int _fadeOut;
    private float _target = 1;
    public WaveFormat WaveFormat => source.WaveFormat;

    public void StartSilent(int frames)
    {
        _gain = 0;
        _remaining = Math.Max(1, frames);
    }

    public void FadeOut(int frames) => Volatile.Write(ref _fadeOut, Math.Max(1, frames));

    public int Read(Span<float> samples)
    {
        int count = source.Read(samples);
        int request = Interlocked.Exchange(ref _fadeOut, 0);
        if (request > 0) { _target = 0; _remaining = request; }
        if (_remaining == 0 && _gain == 1) return count;
        int channels = WaveFormat.Channels;
        for (int i = 0; i < count; i += channels)
        {
            if (_remaining > 0)
            {
                _gain += (_target - _gain) / _remaining;
                if (--_remaining == 0) _gain = _target;
            }
            for (int c = i; c < Math.Min(count, i + channels); c++) samples[c] *= _gain;
        }
        return count;
    }
}

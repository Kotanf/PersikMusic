using NAudio.Wave;

namespace PersikMusic.Core.Audio;

// One gain per frame keeps channels aligned. No timers or allocations on the audio thread.
internal sealed class TransitionProvider(ISampleProvider source) : ISampleProvider
{
    internal static double ClampDuration(double seconds) =>
        double.IsFinite(seconds) ? Math.Clamp(seconds, .5, 10) : 1.5;

    internal static bool IsDue(double duration, double remaining, double seconds) =>
        duration >= 6 && remaining > 0 && remaining <= Math.Min(duration / 2, ClampDuration(seconds) + .3);

    private GainRamp _ramp = new(1f);
    private int _fadeOut;
    public WaveFormat WaveFormat => source.WaveFormat;

    public void StartSilent(int frames)
    {
        _ramp = new GainRamp(0);
        _ramp.MoveTo(1, frames);
    }

    public void FadeOut(int frames) => Volatile.Write(ref _fadeOut, Math.Max(1, frames));

    public int Read(Span<float> samples)
    {
        int count = source.Read(samples);
        int request = Interlocked.Exchange(ref _fadeOut, 0);
        if (request > 0) _ramp.MoveTo(0, request);
        _ramp.Apply(samples[..count], WaveFormat.Channels);
        return count;
    }
}

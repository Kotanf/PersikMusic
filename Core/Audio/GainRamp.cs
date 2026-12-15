namespace PersikMusic.Core.Audio;

// One gain per frame. Smoothstep has zero slope at both ends, and simultaneous
// fades of matching duration keep the sum of the two gains at unity.
internal struct GainRamp(float gain)
{
    private float _current = gain;
    private float _start = gain;
    private int _length, _frame;
    private float _step;
    public float Target { get; private set; } = gain;

    public void MoveTo(float target, int frames)
    {
        _start = _current;
        Target = target;
        _length = Math.Max(1, frames);
        _frame = 0;
        _step = 1f / _length;
    }

    public void Apply(Span<float> samples, int channels)
    {
        int i = 0;
        while (_frame < _length && i < samples.Length)
        {
            float t = ++_frame * _step;
            float weight = t * t * (3f - 2f * t);
            _current = _frame == _length ? Target : _start + (Target - _start) * weight;
            int end = Math.Min(i + channels, samples.Length);
            while (i < end) samples[i++] *= _current;
        }
        if (_current == 0) samples[i..].Clear();
        else if (_current != 1)
            for (; i < samples.Length; i++) samples[i] *= _current;
    }
}

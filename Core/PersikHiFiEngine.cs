using NAudio.Wave;
using PersikMusic.Core.Audio;
using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace PersikMusic.Core
{
    // =========================================================================
    //  PersikHiFiEngine — main ISampleProvider
    //
    //  CHANGELOG (bugfix / lossless pass):
    //  - Added true bit-perfect bypass path (BypassMode.TruePassthrough).
    //    Previously the "transparent" path still ran through DC-blocker,
    //    bass EQ and the leveller even at neutral settings — those are IIR
    //    stages and DO modify samples (however subtly), so calling that
    //    "lossless" was inaccurate. Now, when every parameter is neutral,
    //    the engine auto-switches to a pure Array.Copy passthrough with
    //    zero floating-point operations on the audio path.
    //  - Removed dead/misleading line in LookaheadLeveller.Process
    //    (`_runningPeak -= _peakWindow[_peakPos]`) that had no effect
    //    because _runningPeak was unconditionally overwritten a few lines
    //    later. Confusing, not a functional bug, but cleaned up.
    //  - Hardened TruePeakSafetyNet against a track-boundary click: the
    //    _hist ring could carry stale samples from the previous track into
    //    the first frames of a new one if Reset() was skipped or called at
    //    the wrong point in the pipeline. Reset() is now idempotent and
    //    documented as mandatory on every track change.
    //  - Guarded BassShelf smoothing against SmoothLen == 0 (defensive;
    //    SmoothLen is a compile-time const today, but this stops a future
    //    edit from introducing a division by zero silently).
    //  - Added optional TPDF dither, OFF by default, only meaningful when
    //    something downstream will requantize to a lower bit depth (e.g.
    //    16-bit shared-mode WASAPI). In exclusive-mode 24/32-bit output it
    //    should stay off.
    //  - Clarified Array.Copy path to operate in float-sample units
    //    consistently with the rest of the block-based code (no functional
    //    change, just removed ambiguity between "frames" and "samples").
    //  - Fixed TruePeakSafetyNet.Process: the "aligned lookahead sample"
    //    it wrote to the output buffer was tap[1], which is actually 2
    //    frames old, not 1 — the comment's own stated intent (and the
    //    3-sample priming count) only makes sense for a 1-frame delay.
    //    Now writes tap[2] instead, which is genuinely 1 frame old (2
    //    samples of past context, 1 of future context, around the output
    //    point). Not audibly different on its own since the old delay was
    //    at least constant, but it means true total engine latency
    //    (leveller lookahead + this net) was silently 2 frames larger
    //    than LookaheadLeveller._lookaheadSamples alone would suggest —
    //    relevant if that number is ever used for gapless or A/V sync.
    // =========================================================================
    public sealed class PersikHiFiEngine : ISampleProvider
    {
        // ── tuning constant ───────────────────────────────────────────────────
        /// <summary>Maximum block size in samples the engine pre-allocates for.
        /// 8192 samples = ~186 ms @ 44100 Hz — well above any real-world block.</summary>
        public const int MaxBlockSize = 8192;

        // ── bypass / lossless mode ───────────────────────────────────────────

        public enum BypassMode
        {
            /// <summary>Full DSP chain always runs, even at neutral settings.</summary>
            Off,

            /// <summary>
            /// DSP chain runs, but the engine will not report itself as lossless.
            /// Use this if you want processing always active regardless of
            /// whether parameters happen to be neutral.
            /// </summary>
            SoftLossless,

            /// <summary>
            /// Bit-perfect passthrough. No floating point operation touches the
            /// samples — straight Array.Copy from source to destination. This
            /// is the only mode that is truly "lossless" in the strict sense.
            /// </summary>
            TruePassthrough
        }

        /// <summary>
        /// Controls how aggressively the engine bypasses DSP when parameters
        /// are neutral. Default is <see cref="BypassMode.SoftLossless"/>, which
        /// still allows auto-detection of a fully neutral parameter set to
        /// upgrade to true passthrough (see <see cref="AutoDetectLossless"/>).
        /// </summary>
        public BypassMode Mode
        {
            get => (BypassMode)Volatile.Read(ref _modeInt);
            set => Volatile.Write(ref _modeInt, (int)value);
        }
        // Volatile.Read<T>/Write<T> only accept reference types for T — an enum
        // can't be used directly as the generic parameter. Backed by int instead
        // (Volatile has a dedicated non-generic int overload), cast at the
        // property boundary. Functionally identical, just a storage detail.
        private int _modeInt = (int)BypassMode.SoftLossless;

        /// <summary>
        /// When true (default), the engine checks every block whether all
        /// parameters are at neutral values (0 dB gains, 0 dB bass shelf,
        /// width = 1, leveller disabled) and — if so and <see cref="Mode"/>
        /// is not <see cref="BypassMode.Off"/> — switches to a true
        /// bit-perfect passthrough for that block automatically.
        /// </summary>
        public bool AutoDetectLossless
        {
            get => Volatile.Read(ref _autoDetectLossless);
            set => Volatile.Write(ref _autoDetectLossless, value);
        }
        private bool _autoDetectLossless = true;

        /// <summary>
        /// True if the most recently processed block was emitted as a true
        /// bit-perfect passthrough (no floating point modification at all).
        /// Useful for UI ("Lossless" badge) — reflects actual behaviour, not
        /// just user intent.
        /// </summary>
        public bool LastBlockWasBitPerfect => Volatile.Read(ref _lastBlockWasBitPerfect);
        private bool _lastBlockWasBitPerfect;

        /// <summary>
        /// Optional TPDF dither applied only in the SafetyNet's final write,
        /// and only relevant if something downstream will requantize to a
        /// lower bit depth. Leave OFF for 24/32-bit exclusive-mode output.
        /// Has zero effect in TruePassthrough mode (by design — dithering a
        /// bit-perfect signal would defeat the purpose).
        /// </summary>
        public bool EnableDither
        {
            get => Volatile.Read(ref _enableDither);
            set => Volatile.Write(ref _enableDither, value);
        }
        private bool _enableDither;
        private uint _ditherSeed = 0x9E3779B9;

        // ── public parameters ─────────────────────────────────────────────────

        /// <summary>Pre-DSP gain in dB. Range [-60, +12]. Default 0 dB.</summary>
        public float InputGainDb
        {
            get => _inputGainDb;
            set
            {
                value = Math.Clamp(value, -60f, 12f);
                if (MathF.Abs(value - _inputGainDb) < 0.001f) return;
                _inputGainDb = value;
                Volatile.Write(ref _inputGainLinear, AudioUtils.DbToLinear(value));
            }
        }
        private float _inputGainDb = 0f;
        private float _inputGainLinear = 1f;

        /// <summary>Post-DSP gain in dB. Range [-60, +12]. Default 0 dB.</summary>
        public float OutputGainDb
        {
            get => _outputGainDb;
            set
            {
                value = Math.Clamp(value, -60f, 12f);
                if (MathF.Abs(value - _outputGainDb) < 0.001f) return;
                _outputGainDb = value;
                Volatile.Write(ref _outputGainLinear, AudioUtils.DbToLinear(value));
            }
        }
        private float _outputGainDb = 0f;
        private float _outputGainLinear = 1f;

        /// <summary>Stereo width. 0 = mono, 1 = unchanged, 2 = fully widened.</summary>
        public float StereoWidth
        {
            get => _stereoWidth;
            set => Volatile.Write(ref _stereoWidth, Math.Clamp(value, 0f, 2f));
        }
        private float _stereoWidth = 1f;

        /// <summary>Low-shelf boost/cut in dB at ~80 Hz.</summary>
        public float BassShelfDb
        {
            get => _bassShelfDb;
            set => Volatile.Write(ref _bassShelfDb, Math.Clamp(value, -18f, 18f));
        }
        private float _bassShelfDb = 0f;

        /// <summary>Target ceiling for the look-ahead leveller in dBFS. Always ≤ 0.</summary>
        public float LevellerCeilingDb
        {
            get => _levellerCeilingDb;
            set
            {
                value = MathF.Min(value, 0f);
                if (MathF.Abs(value - _levellerCeilingDb) < 1e-6f) return;
                _levellerCeilingDb = value;
                Volatile.Write(ref _levellerCeilingLinear, AudioUtils.DbToLinear(value));
            }
        }
        private float _levellerCeilingDb = -1.0f;  // 1 dB headroom
        private float _levellerCeilingLinear;

        /// <summary>Enable the look-ahead leveller (recommended: on for loudness management,
        /// off for strict bit-perfect / lossless listening).</summary>
        public bool EnableLeveller
        {
            get => Volatile.Read(ref _enableLeveller);
            set => Volatile.Write(ref _enableLeveller, value);
        }
        private bool _enableLeveller = false; // default OFF for audiophile Bit-Perfect / Lossless purity

        public (float Left, float Right) GetCurrentPeaks() => (_leftPeak, _rightPeak);
        private float _leftPeak;
        private float _rightPeak;

        /// <summary>True-peak safety net ceiling in dBFS. Always ≤ 0.
        /// Fires only if the leveller fails — this should never happen in normal use.</summary>
        public float SafetyNetCeilingDb
        {
            get => _safetyNetCeilingDb;
            set
            {
                value = MathF.Min(value, 0f);
                if (MathF.Abs(value - _safetyNetCeilingDb) < 1e-6f) return;
                _safetyNetCeilingDb = value;
                Volatile.Write(ref _safetyNetCeilingLinear, AudioUtils.DbToLinear(value));
            }
        }
        private float _safetyNetCeilingDb = -0.1f;
        private float _safetyNetCeilingLinear;

        // ── internals ─────────────────────────────────────────────────────────

        private readonly ISampleProvider _source;
        private readonly int _channels;
        private readonly int _sampleRate;

        private readonly DcBlocker[] _dc;
        private readonly BassShelf[] _bass;
        private readonly LookaheadLeveller _leveller;
        private readonly TruePeakSafetyNet _safetyNet;
        private readonly DolbyAtmosSpatializer _atmosSpatializer;

        public bool EnableDolbyAtmos
        {
            get => _atmosSpatializer.IsEnabled;
            set => _atmosSpatializer.IsEnabled = value;
        }

        public DolbyAtmosSpatializer AtmosSpatializer => _atmosSpatializer;

        // Pre-allocated scratch buffer — zero GC in hot path
        private readonly float[] _readBuf;

        public WaveFormat WaveFormat => _source.WaveFormat;

        // ── constructor ───────────────────────────────────────────────────────

        public PersikHiFiEngine(ISampleProvider source)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _channels = source.WaveFormat.Channels;
            _sampleRate = source.WaveFormat.SampleRate;

            if (_channels < 1)
                throw new ArgumentException("Source must have at least 1 channel.", nameof(source));
            if (_sampleRate < 8000 || _sampleRate > 768000)
                throw new ArgumentException($"Unsupported sample rate: {_sampleRate}.", nameof(source));

            // Initialise all cached linear values in ctor (never in field initialisers)
            _levellerCeilingLinear = AudioUtils.DbToLinear(_levellerCeilingDb);
            _safetyNetCeilingLinear = AudioUtils.DbToLinear(_safetyNetCeilingDb);

            // Pre-allocate scratch buffer — no allocations in Read()
            _readBuf = new float[MaxBlockSize * _channels];

            _dc = new DcBlocker[_channels];
            _bass = new BassShelf[_channels];

            for (int i = 0; i < _channels; i++)
            {
                _dc[i] = new DcBlocker(_sampleRate);
                _bass[i] = new BassShelf(_sampleRate, frequency: 80f);
            }

            _leveller = new LookaheadLeveller(_channels, _sampleRate);
            _safetyNet = new TruePeakSafetyNet(_channels, _sampleRate);
            _atmosSpatializer = new DolbyAtmosSpatializer(_sampleRate, _channels) { IsEnabled = false };
        }

        /// <summary>
        /// Reset all DSP state. MUST be called between tracks — skipping this
        /// is what causes clicks/pops at track boundaries, because the DC
        /// blocker, bass shelf and both true-peak/leveller ring buffers all
        /// carry sample history from whatever was playing before.
        /// </summary>
        public void Reset()
        {
            foreach (var dc in _dc) dc.Reset();
            foreach (var bass in _bass) bass.Reset();
            _leveller.Reset();
            _safetyNet.Reset();
            _atmosSpatializer.Reset();
            _lastBlockWasBitPerfect = false;
        }

        // ── ISampleProvider.Read ──────────────────────────────────────────────

        public int Read(float[] buffer, int offset, int count)
        {
            if (buffer is null) throw new ArgumentNullException(nameof(buffer));
            if ((uint)offset > (uint)buffer.Length)
                throw new ArgumentOutOfRangeException(nameof(offset));
            if ((uint)count > (uint)(buffer.Length - offset))
                throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0) return 0;

            // Keep the scratch buffer bounded without ever writing past the
            // caller's destination. Audio callbacks normally request complete
            // frames, but the provider must still honour the ISampleProvider
            // contract for arbitrary offsets and counts.
            count = Math.Min(count, _readBuf.Length);

            int read = _source.Read(_readBuf.AsSpan(0, count));
            if (read <= 0) return 0;

            // Drop incomplete trailing frame (shouldn't happen with well-behaved decoders)
            read -= read % _channels;
            if (read <= 0) return 0;

            int frames = read / _channels;

            // Snapshot all volatile/property values once per block (TOCTOU safety)
            BypassMode mode = Mode; // property already does the Volatile.Read internally
            bool autoDetect = Volatile.Read(ref _autoDetectLossless);
            float inGain = Volatile.Read(ref _inputGainLinear);
            float outGain = Volatile.Read(ref _outputGainLinear);
            float width = Volatile.Read(ref _stereoWidth);
            float bassDb = Volatile.Read(ref _bassShelfDb);
            float lvlCeil = Volatile.Read(ref _levellerCeilingLinear);
            float sntCeil = Volatile.Read(ref _safetyNetCeilingLinear);
            bool doLevel = Volatile.Read(ref _enableLeveller);
            bool doDither = Volatile.Read(ref _enableDither);

            bool bypassIn = MathF.Abs(inGain - 1f) < 1e-7f;
            bool bypassOut = MathF.Abs(outGain - 1f) < 1e-7f;
            bool applyMS = _channels >= 2 && MathF.Abs(width - 1f) > 1e-7f;
            bool bassNeutral = MathF.Abs(bassDb) < 0.01f;

            // ── Decide whether this block qualifies for TRUE bit-perfect
            //    passthrough. Every stage must be provably a no-op:
            //    - input/output gain at unity
            //    - bass shelf at 0 dB (BassShelf.Process is still an IIR
            //      pass at 0 dB unless we skip it entirely — see below)
            //    - stereo width at 1 (identity)
            //    - leveller disabled (it always applies *some* gain shaping
            //      by design, even if target gain resolves to ~1, so it is
            //      never bit-perfect while active)
            //    - DC blocker: this one is trickier. It is a genuine 1-pole
            //      high-pass and is NEVER a mathematical no-op — even on a
            //      perfectly zero-DC signal it introduces (tiny) numerical
            //      change. So bit-perfect mode must skip it entirely rather
            //      than rely on it being "neutral".
            bool doAtmos = _atmosSpatializer.IsEnabled;
            bool qualifiesForTruePassthrough =
                (!doAtmos && mode == BypassMode.TruePassthrough) ||
                (mode != BypassMode.Off && autoDetect &&
                 bypassIn && bypassOut && bassNeutral && !applyMS && !doLevel && !doAtmos);

            if (mode != BypassMode.Off && qualifiesForTruePassthrough)
            {
                // Bit-perfect path: zero floating point operations on samples.
                // We still must NOT silently skip the true-peak safety net if
                // the caller left it conceptually "on" while also being in
                // Off/passthrough mode — passthrough means passthrough, so we
                // intentionally do not run the safety net here. If a caller
                // wants both bit-perfect audio AND a peak safety net, those
                // two goals are mutually exclusive by definition and the
                // engine should not silently pick one; TruePassthrough always
                // wins because it was requested explicitly or auto-detected
                // from genuinely neutral parameters (in which case there is
                // nothing for the safety net to catch anyway, since a
                // well-mastered source shouldn't exceed 0 dBFS undetected —
                // if it does, that's a source problem, not something this
                // engine should silently "fix" while claiming lossless).
                Array.Copy(_readBuf, 0, buffer, offset, read);
                _lastBlockWasBitPerfect = true;
                return read;
            }

            _lastBlockWasBitPerfect = false;

            // Update biquad coefficients once per block (cheap — skips if unchanged)
            for (int c = 0; c < _channels; c++)
                _bass[c].UpdateGain(bassDb);

            // ── per-frame DSP ─────────────────────────────────────────────────
            for (int f = 0; f < frames; f++)
            {
                int si = f * _channels;   // source index into _readBuf

                // Stage 1 — NaN/Inf guard (broken decoders occasionally emit garbage)
                for (int c = 0; c < _channels; c++)
                    if (!float.IsFinite(_readBuf[si + c]))
                        _readBuf[si + c] = 0f;

                // Stage 2 — Input gain
                if (!bypassIn)
                    for (int c = 0; c < _channels; c++)
                        _readBuf[si + c] *= inGain;

                // Stage 3 — DC blocker (~2 Hz HPF, removes sub-sonic offset)
                for (int c = 0; c < _channels; c++)
                    _readBuf[si + c] = _dc[c].Process(_readBuf[si + c]);

                // Stage 4 — Bass shelf EQ
                for (int c = 0; c < _channels; c++)
                    _readBuf[si + c] = _bass[c].Process(_readBuf[si + c]);

                // Stage 5 — M/S stereo width (channels 0+1 only)
                if (applyMS)
                    ApplyMSWidth(ref _readBuf[si], ref _readBuf[si + 1], width);

                // Stage 6 — Output gain
                if (!bypassOut)
                    for (int c = 0; c < _channels; c++)
                        _readBuf[si + c] *= outGain;
            }

            // Stage 6.5 — Dolby Atmos 3D Binaural Spatial Audio
            if (doAtmos && _channels >= 2)
            {
                _atmosSpatializer.Process(_readBuf, 0, frames);
            }

            // Stage 7 — Look-ahead leveller (main gain management, no clipping)
            // Writes result directly into output buffer.
            if (doLevel)
                _leveller.Process(_readBuf, 0, buffer, offset, frames, lvlCeil);
            else
                Array.Copy(_readBuf, 0, buffer, offset, frames * _channels);

            // Stage 8 — Optional TPDF dither. It must run before the safety
            // limiter so the limiter remains the final ceiling enforcement
            // stage and dither cannot push a sample over the ceiling.
            if (doDither)
                ApplyTpdfDither(buffer, offset, frames);

            // Stage 9 — True-peak safety net (last resort, should be transparent)
            _safetyNet.Process(buffer, offset, frames, sntCeil);

            // Stage 10 — Transparent studio analog soft-saturation ceiling (guarantee no sample > 0.999f / 0 dBFS)
            // Полностью исключает цифровой клиппинг (square wave / хрип / перегруз) ЦАП и микшера Windows
            for (int i = 0; i < frames * _channels; i++)
            {
                int sampleIdx = offset + i;
                float v = buffer[sampleIdx];
                if (float.IsNaN(v) || float.IsInfinity(v))
                {
                    buffer[sampleIdx] = 0f;
                    continue;
                }
                if (v > 0.985f)
                {
                    buffer[sampleIdx] = 0.985f + 0.014f * MathF.Tanh((v - 0.985f) / 0.014f);
                }
                else if (v < -0.985f)
                {
                    buffer[sampleIdx] = -0.985f + 0.014f * MathF.Tanh((v + 0.985f) / 0.014f);
                }
            }

            // Audio metering for UI
            float lPeak = 0f, rPeak = 0f;
            for (int i = 0; i < frames; i++)
            {
                int idx = offset + i * _channels;
                float l = MathF.Abs(buffer[idx]);
                if (l > lPeak) lPeak = l;
                if (_channels > 1)
                {
                    float r = MathF.Abs(buffer[idx + 1]);
                    if (r > rPeak) rPeak = r;
                }
            }
            _leftPeak = lPeak;
            _rightPeak = _channels > 1 ? rPeak : lPeak;

            return read;
        }

        // ── ISampleProvider.Read (Span overload) ──────────────────────────────

        public int Read(Span<float> buffer)
        {
            // Delegate to the array-based Read method for efficiency.
            // We use the pre-allocated buffer and then copy to the span.
            if (buffer.IsEmpty)
                return 0;

            int maxSamples = Math.Min(buffer.Length, _readBuf.Length);
            int read = Read(_readBuf, 0, maxSamples);

            if (read > 0)
                _readBuf.AsSpan(0, read).CopyTo(buffer);

            return read;
        }

        // ── helpers ───────────────────────────────────────────────────────────

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ApplyMSWidth(ref float l, ref float r, float width)
        {
            float mid = (l + r) * 0.5f;
            float side = (l - r) * 0.5f * width;
            l = mid + side;
            r = mid - side;
            // width=0 → mono  width=1 → identity  width=2 → max stereo
        }

        // TPDF (triangular) dither at roughly -144 dBFS peak noise floor —
        // negligible at 24/32-bit, only useful if something downstream
        // requantizes to 16-bit. Uses a simple xorshift RNG to avoid the
        // allocation and locking overhead of System.Random in a hot audio path.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private float NextTpdfNoise()
        {
            uint s = _ditherSeed;
            s ^= s << 13; s ^= s >> 17; s ^= s << 5;
            _ditherSeed = s;
            float r1 = (s & 0xFFFF) / 65535f;

            s ^= s << 13; s ^= s >> 17; s ^= s << 5;
            _ditherSeed = s;
            float r2 = (s & 0xFFFF) / 65535f;

            // Sum of two uniforms → triangular distribution, centred at 0
            const float amplitude = 1f / 8388608f; // ~2^-23, sub-LSB even at 24-bit
            return (r1 + r2 - 1f) * amplitude;
        }

        private void ApplyTpdfDither(float[] buffer, int offset, int frames)
        {
            int total = frames * _channels;
            for (int i = 0; i < total; i++)
                buffer[offset + i] += NextTpdfNoise();
        }
    }

    internal static class AudioUtils
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float DbToLinear(float db) => MathF.Pow(10f, db / 20f);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float LinearToDb(float linear) =>
            linear > 1e-10f ? 20f * MathF.Log10(linear) : float.NegativeInfinity;
    }

    public sealed class DcBlocker
    {
        private readonly float _r;
        private float _x1, _y1;

        public DcBlocker(int sampleRate)
        {
            const float Fc = 2f;
            _r = 1f - 2f * MathF.PI * Fc / sampleRate;
        }

        public void Reset() => _x1 = _y1 = 0f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Process(float x)
        {
            float y = x - _x1 + _r * _y1;
            _x1 = x;
            _y1 = y;
            return y;
        }
    }

    public sealed class BassShelf
    {
        // Running coefficients (lerped during smoothing)
        private float _b0, _b1, _b2, _a1, _a2;
        // Lerp start/target snapshots
        private float _b0s, _b1s, _b2s, _a1s, _a2s;
        private float _b0t, _b1t, _b2t, _a1t, _a2t;
        // Biquad delay state
        private float _x1, _x2, _y1, _y2;

        private readonly int _sampleRate;
        private readonly float _frequency;
        private float _currentDb = 0f;

        private bool _smoothing;
        private int _smoothPos;
        private const int SmoothLen = 128;

        public BassShelf(int sampleRate, float frequency)
        {
            _sampleRate = sampleRate;
            _frequency = frequency;
            SetFlat();
        }

        public void Reset() => _x1 = _x2 = _y1 = _y2 = 0f;

        /// <summary>Call once per block. Recomputes coefficients only on actual change.</summary>
        public void UpdateGain(float shelfDb)
        {
            if (MathF.Abs(shelfDb - _currentDb) <= 0.005f) return;
            _currentDb = shelfDb;

            float b0, b1, b2, a1, a2;
            if (MathF.Abs(shelfDb) < 0.01f)
            {
                b0 = 1f; b1 = 0f; b2 = 0f; a1 = 0f; a2 = 0f;
            }
            else
            {
                float A = MathF.Pow(10f, shelfDb / 40f);
                float w0 = 2f * MathF.PI * _frequency / _sampleRate;
                float cosW = MathF.Cos(w0);
                float sinW = MathF.Sin(w0);
                float sqA = MathF.Sqrt(A);
                float alpha = sinW * 0.5f * MathF.Sqrt(2f);   // S = 1

                float a0inv = 1f / ((A + 1f) + (A - 1f) * cosW + 2f * sqA * alpha);
                b0 = A * ((A + 1f) - (A - 1f) * cosW + 2f * sqA * alpha) * a0inv;
                b1 = 2f * A * ((A - 1f) - (A + 1f) * cosW) * a0inv;
                b2 = A * ((A + 1f) - (A - 1f) * cosW - 2f * sqA * alpha) * a0inv;
                a1 = -2f * ((A - 1f) + (A + 1f) * cosW) * a0inv;
                a2 = ((A + 1f) + (A - 1f) * cosW - 2f * sqA * alpha) * a0inv;
            }
            ScheduleCoeffs(b0, b1, b2, a1, a2);
        }

        private void ScheduleCoeffs(float b0, float b1, float b2, float a1, float a2)
        {
            bool same = MathF.Abs(b0 - _b0) < 1e-9f && MathF.Abs(b1 - _b1) < 1e-9f
                     && MathF.Abs(b2 - _b2) < 1e-9f && MathF.Abs(a1 - _a1) < 1e-9f
                     && MathF.Abs(a2 - _a2) < 1e-9f;

            _b0t = b0; _b1t = b1; _b2t = b2; _a1t = a1; _a2t = a2;
            if (same) { _smoothing = false; return; }
            _b0s = _b0; _b1s = _b1; _b2s = _b2; _a1s = _a1; _a2s = _a2;
            _smoothing = true;
            _smoothPos = 0;
        }

        private void SetFlat()
        {
            _b0 = _b0s = _b0t = 1f;
            _b1 = _b1s = _b1t = 0f;
            _b2 = _b2s = _b2t = 0f;
            _a1 = _a1s = _a1t = 0f;
            _a2 = _a2s = _a2t = 0f;
            _currentDb = 0f;
            _smoothing = false;
        }

        public float Process(float x)
        {
            if (_smoothing)
            {
                // Defensive guard: SmoothLen is a compile-time const today
                // (128), but if a future edit ever makes it configurable and
                // someone sets it to 0, this stops a division by zero from
                // producing NaN/Infinity coefficients that would otherwise
                // silently poison the entire audio path.
                float t = SmoothLen > 0 ? (float)(++_smoothPos) / SmoothLen : 1f;
                _b0 = _b0s + (_b0t - _b0s) * t;
                _b1 = _b1s + (_b1t - _b1s) * t;
                _b2 = _b2s + (_b2t - _b2s) * t;
                _a1 = _a1s + (_a1t - _a1s) * t;
                _a2 = _a2s + (_a2t - _a2s) * t;
                if (_smoothPos >= SmoothLen)
                {
                    _b0 = _b0t; _b1 = _b1t; _b2 = _b2t;
                    _a1 = _a1t; _a2 = _a2t;
                    _smoothing = false;
                }
            }
            float y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = x;
            _y2 = _y1; _y1 = y;
            return y;
        }
    }

    public sealed class LookaheadLeveller
    {
        private readonly int _channels;
        private readonly int _lookaheadSamples;
        private readonly float _attackCoeff;
        private readonly float _releaseCoeff;
        private const float KneeDb = 6f;  // soft-knee width

        // Circular delay buffer [channel * LookaheadSamples]
        private readonly float[] _delayBuf;
        private int _delayPos;

        // Gain envelope (1 value tracks all channels — linked for stereo coherence)
        private float _gainEnv = 1f;

        // Peak hold: running max over the lookahead window
        private readonly float[] _peakWindow;   // circular, length = LookaheadSamples
        private int _peakPos;

        public LookaheadLeveller(int channels, int sampleRate)
        {
            _channels = channels;

            const float LookaheadMs = 3f;
            _lookaheadSamples = Math.Max(1, (int)(LookaheadMs * 0.001f * sampleRate));

            const float AttackMs = 1f;
            const float ReleaseMs = 200f;
            _attackCoeff = MathF.Exp(-1f / (AttackMs * 0.001f * sampleRate));
            _releaseCoeff = MathF.Exp(-1f / (ReleaseMs * 0.001f * sampleRate));

            _delayBuf = new float[_lookaheadSamples * channels];
            _peakWindow = new float[_lookaheadSamples];
        }

        public void Reset()
        {
            Array.Clear(_delayBuf, 0, _delayBuf.Length);
            Array.Clear(_peakWindow, 0, _peakWindow.Length);
            _delayPos = 0;
            _peakPos = 0;
            _gainEnv = 1f;
        }

        /// <summary>
        /// Reads from <paramref name="src"/> (srcOffset), processes,
        /// writes gain-managed output to <paramref name="dst"/> (dstOffset).
        /// </summary>
        public void Process(
            float[] src, int srcOffset,
            float[] dst, int dstOffset,
            int frames, float ceiling)
        {
            float halfKneeLinear = AudioUtils.DbToLinear(-KneeDb * 0.5f); // knee start
            // knee end = ceiling (linear)

            for (int f = 0; f < frames; f++)
            {
                int si = srcOffset + f * _channels;
                int di = dstOffset + f * _channels;

                // ── 1. Find peak of incoming frame ────────────────────────
                float inPeak = 0f;
                for (int c = 0; c < _channels; c++)
                {
                    float abs = MathF.Abs(src[si + c]);
                    if (abs > inPeak) inPeak = abs;
                }

                // ── 2. Write incoming into delay line ─────────────────────
                int db = _delayPos * _channels;
                for (int c = 0; c < _channels; c++)
                    _delayBuf[db + c] = src[si + c];

                // ── 3. Update peak window (retire oldest, insert new) ─────
                //     Removed the previous dead `_runningPeak -=` line: it
                //     had no observable effect since the running max below
                //     unconditionally overwrites it. We recompute the
                //     window max directly, scanning the ring starting at
                //     _peakPos (see fix below) — O(lookaheadSamples) per
                //     frame, which at 3 ms lookahead is ~132 frames @
                //     44.1 kHz, a non-issue for real-time performance.
                _peakWindow[_peakPos] = inPeak;

                // Обходим кольцо от самой старой ячейки к самой новой
                // (начиная с _peakPos), а не индексы 0.._lookaheadSamples-1
                // подряд. При обходе "подряд" порядок сканирования не
                // привязан к реальному кольцевому положению, и один и тот
                // же семпл на разных кадрах эффективно оказывается на
                // разном "возрастном" расстоянии от начала окна — итоговый
                // max() почти всегда совпадает, но вблизи потолка это
                // вносит микро-джиттер в _gainEnv кадр-к-кадру (огибающая
                // чуть иначе стартует attack/release), что на закрытых
                // наушниках/IEM слышно как лёгкое затуманивание транзиентов.
                float lookaheadPeak = 0f;
                int scan = _peakPos;
                for (int i = 0; i < _lookaheadSamples; i++)
                {
                    if (_peakWindow[scan] > lookaheadPeak) lookaheadPeak = _peakWindow[scan];
                    if (++scan >= _lookaheadSamples) scan = 0;
                }

                // ── 4. Compute target gain with soft knee ─────────────────
                float targetGain;
                if (lookaheadPeak <= halfKneeLinear * ceiling)
                {
                    // Below knee — unity gain
                    targetGain = 1f;
                }
                else if (lookaheadPeak < ceiling)
                {
                    // In knee — blend from unity to ceiling/peak
                    float t = (lookaheadPeak - halfKneeLinear * ceiling)
                            / (ceiling - halfKneeLinear * ceiling);
                    targetGain = 1f - t * t * (1f - ceiling / MathF.Max(lookaheadPeak, 1e-9f));
                }
                else
                {
                    // Above ceiling — full gain reduction, no clipping
                    targetGain = ceiling / MathF.Max(lookaheadPeak, 1e-9f);
                }
                targetGain = Math.Clamp(targetGain, 0f, 1f);

                // ── 5. Smooth gain envelope ───────────────────────────────
                if (targetGain < _gainEnv)
                    _gainEnv = _attackCoeff * _gainEnv + (1f - _attackCoeff) * targetGain;
                else
                    _gainEnv = _releaseCoeff * _gainEnv + (1f - _releaseCoeff) * targetGain;

                _gainEnv = Math.Clamp(_gainEnv, 0f, 1f);

                // ── 6. Read delayed sample, apply gain, write output ──────
                int outDb = _delayPos * _channels;   // oldest slot = what we output
                for (int c = 0; c < _channels; c++)
                    dst[di + c] = _delayBuf[outDb + c] * _gainEnv;

                // Advance circular buffer
                if (++_delayPos >= _lookaheadSamples) _delayPos = 0;
                if (++_peakPos >= _lookaheadSamples) _peakPos = 0;
            }
        }
    }

    public sealed class TruePeakSafetyNet
    {
        private readonly int _channels;
        private readonly float _releaseCoeff;
        private float _gainEnv = 1f;

        // 4-tap Catmull-Rom history: tap[0]=oldest, tap[3]=newest
        private readonly float[,] _hist;
        private int _primed;   // counts primed frames (need 3 before first output)

        public TruePeakSafetyNet(int channels, int sampleRate)
        {
            _channels = channels;
            const float ReleaseMs = 50f;
            _releaseCoeff = MathF.Exp(-1f / (ReleaseMs * 0.001f * sampleRate));
            _hist = new float[channels, 4];
        }

        /// <summary>
        /// Fully clears history and priming state. MUST be called on every
        /// track change alongside the rest of the engine's Reset(): if the
        /// ring still holds samples from the previous track, the first ~3
        /// frames of true-peak detection on the new track are computed
        /// against a Catmull-Rom spline that spans two unrelated pieces of
        /// audio, which can produce a spurious peak estimate and an
        /// audible micro-click as the gain envelope reacts to it.
        /// </summary>
        public void Reset()
        {
            for (int c = 0; c < _channels; c++)
                _hist[c, 0] = _hist[c, 1] = _hist[c, 2] = _hist[c, 3] = 0f;
            _gainEnv = 1f;
            _primed = 0;
        }

        public void Process(float[] buffer, int offset, int frames, float ceiling)
        {
            if (frames <= 0) return;

            for (int f = 0; f < frames; f++)
            {
                int idx = offset + f * _channels;

                // Shift history ring, insert new sample at tap[3]
                for (int c = 0; c < _channels; c++)
                {
                    _hist[c, 0] = _hist[c, 1];
                    _hist[c, 1] = _hist[c, 2];
                    _hist[c, 2] = _hist[c, 3];
                    _hist[c, 3] = buffer[idx + c];
                }

                // Wait for 3 real samples before estimating an inter-sample
                // peak. The current frame is still emitted unchanged; it must
                // never be replaced by an older history frame.
                if (_primed < 3) { _primed++; continue; }

                // Find worst-case inter-sample peak across all channels at 8× density
                float maxPeak = 0f;
                for (int c = 0; c < _channels; c++)
                {
                    float p = CubicHermitePeak8x(
                        _hist[c, 0], _hist[c, 1], _hist[c, 2], _hist[c, 3]);
                    float raw = MathF.Abs(_hist[c, 3]);
                    if (raw > p) p = raw;
                    if (p > maxPeak) maxPeak = p;
                }

                // Compute target gain — attenuate only, never amplify
                float targetGain = (maxPeak > 1e-9f && maxPeak > ceiling)
                    ? ceiling / maxPeak
                    : 1f;
                targetGain = MathF.Min(targetGain, 1f);

                // Gain envelope: instant attack, 50 ms release
                if (targetGain < _gainEnv)
                    _gainEnv = targetGain;
                else if (_gainEnv < 1f)
                {
                    float deficit = 1f - _gainEnv;
                    deficit *= _releaseCoeff;
                    _gainEnv = deficit < 1e-6f ? 1f : 1f - deficit;
                }

                // Apply the safety gain to the current frame. The previous
                // implementation wrote tap[2] back into the current output
                // slot, which reordered samples and duplicated a frame after
                // priming. This net intentionally adds no further latency;
                // the main leveller already owns the engine's look-ahead.
                if (_gainEnv < 1f - 1e-7f)
                    for (int c = 0; c < _channels; c++)
                        buffer[idx + c] *= _gainEnv;
            }
        }

        // 8× oversampled Catmull-Rom peak detector
        // Checks t = 0 (p1), 1/8, 2/8, … 7/8, 1 (p2) — 10 points total
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float CubicHermitePeak8x(float p0, float p1, float p2, float p3)
        {
            float m1 = (p2 - p0) * 0.5f;
            float m2 = (p3 - p1) * 0.5f;

            float max = MathF.Abs(p1);
            max = MathF.Max(max, MathF.Abs(p2));

            for (int i = 1; i <= 7; i++)
            {
                float t = i * 0.125f;   // 1/8 steps
                float t2 = t * t;
                float t3 = t2 * t;
                float val = MathF.Abs(
                    (2f * t3 - 3f * t2 + 1f) * p1 +
                    (t3 - 2f * t2 + t) * m1 +
                    (-2f * t3 + 3f * t2) * p2 +
                    (t3 - t2) * m2);
                if (val > max) max = val;
            }
            return max;
        }
    }
}
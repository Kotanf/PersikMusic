using System;
using System.Runtime.CompilerServices;

namespace PersikMusic.Core.Audio
{
    /// <summary>
    /// Режим оптимизации пространственного звучания под тип акустического излучателя.
    /// </summary>
    public enum SpatialTargetMode
    {
        /// <summary>
        /// Наушники (в т.ч. AirPods Pro 2): бинауральный кроссфид (~300 мкс ITD, с ФНЧ ~700 Гц),
        /// виртуальная высота, опциональный de-sibilance против Bluetooth-артефактов.
        /// </summary>
        Headphones,

        /// <summary>
        /// Настольные 2.1 системы (Edifier XM6PF): кроссфид отключён (комната уже смешивает каналы),
        /// бас сводится в моно для единственного сабвуфера, опциональная сабсоник-защита (28 Гц HPF)
        /// и презенс сателлитов (+2.2 дБ @ 3.2 кГц).
        /// </summary>
        Speakers21
    }

    /// <summary>
    /// Biquad (Audio EQ Cookbook) в double-точности, Transposed Direct Form II.
    /// Float32-версия давала шум и дрейф на низких частотах (28/140 Гц при 96–192 кГц),
    /// у которых полюса почти на единичной окружности.
    /// </summary>
    public struct BiquadFilter
    {
        private double _b0, _b1, _b2, _a1, _a2;
        private double _z1, _z2;

        public void SetPeakingEq(float sampleRate, float f0, float q, float gainDb)
        {
            double fs = sampleRate;
            double w0 = 2.0 * Math.PI * Math.Min(f0, fs * 0.45) / fs;
            double alpha = Math.Sin(w0) / (2.0 * Math.Max(0.1, q));
            double A = Math.Pow(10.0, gainDb / 40.0);
            double cos = Math.Cos(w0);

            double a0 = 1.0 + alpha / A;
            Store(
                (1.0 + alpha * A) / a0,
                (-2.0 * cos) / a0,
                (1.0 - alpha * A) / a0,
                (-2.0 * cos) / a0,
                (1.0 - alpha / A) / a0);
        }

        public void SetHighPass(float sampleRate, float f0, float q = 0.7071f)
        {
            double fs = sampleRate;
            double w0 = 2.0 * Math.PI * Math.Min(f0, fs * 0.45) / fs;
            double alpha = Math.Sin(w0) / (2.0 * Math.Max(0.1, q));
            double cos = Math.Cos(w0);

            double a0 = 1.0 + alpha;
            Store(
                ((1.0 + cos) * 0.5) / a0,
                (-(1.0 + cos)) / a0,
                ((1.0 + cos) * 0.5) / a0,
                (-2.0 * cos) / a0,
                (1.0 - alpha) / a0);
        }

        public void SetLowPass(float sampleRate, float f0, float q = 0.7071f)
        {
            double fs = sampleRate;
            double w0 = 2.0 * Math.PI * Math.Min(f0, fs * 0.45) / fs;
            double alpha = Math.Sin(w0) / (2.0 * Math.Max(0.1, q));
            double cos = Math.Cos(w0);

            double a0 = 1.0 + alpha;
            Store(
                ((1.0 - cos) * 0.5) / a0,
                (1.0 - cos) / a0,
                ((1.0 - cos) * 0.5) / a0,
                (-2.0 * cos) / a0,
                (1.0 - alpha) / a0);
        }

        private void Store(double b0, double b1, double b2, double a1, double a2)
        {
            _b0 = b0; _b1 = b1; _b2 = b2; _a1 = a1; _a2 = a2;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double Process(double x)
        {
            double y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;

            // Защита от денормалов (CPU-спайки и «шорох» в тишине)
            if (Math.Abs(_z1) < 1e-25) _z1 = 0.0;
            if (Math.Abs(_z2) < 1e-25) _z2 = 0.0;
            return y;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Process(float x) => (float)Process((double)x);

        public void Reset()
        {
            _z1 = _z2 = 0.0;
        }
    }

    /// <summary>
    /// 3D Spatial процессор (Atmos-style) для стерео Hi-Res потоков.
    ///
    /// Принципы чистого звука:
    ///  • по умолчанию ВЫКЛЮЧЕН — тогда Process() не трогает буфер (bit-perfect);
    ///  • вся DSP-математика в double, на выходе единственное приведение к float;
    ///  • при нейтральных настройках (width=1, height=0, ambience=0, crossfeed=0, bass=1, headroom=0 дБ)
    ///    выход в точности равен входу (полосы 140 Гц комплементарны: low + (in − low) = in);
    ///  • параметры и флаги плавно сглаживаются (20 мс) — никаких щелчков при переключении;
    ///  • ранние отражения — feed-forward с ФНЧ (без обратной связи): нет звона и comb-«мыла»;
    ///  • уровень выравнивается общим headroom, а не занижением только средних/высоких;
    ///  • NaN/Inf во входе не «заражают» состояния фильтров.
    /// </summary>
    public sealed class DolbyAtmosSpatializer
    {
        private readonly int _sampleRate;
        private readonly int _channels;
        private readonly double _smoothK;

        // Кроссовер 140 Гц: однополюсный ФНЧ + комплементарная верхняя полоса (идеальная реконструкция)
        private readonly double _bassAlpha;
        private double _lowL, _lowR;

        // Кроссфид (ITD ≈ 300 мкс) + ФНЧ ~700 Гц на контралатеральном сигнале
        private readonly float[] _delayL;
        private readonly float[] _delayR;
        private int _delayIdx;
        private readonly int _delayLen;
        private BiquadFilter _crossLpL, _crossLpR;

        // Ранние отражения (11 мс и 17 мс), перекрёстные, с ФНЧ 6 кГц
        private readonly float[] _erL;
        private readonly float[] _erR;
        private int _erIdxL, _erIdxR;
        private BiquadFilter _erLpL, _erLpR;

        // Виртуальная высота: peaking +3 дБ @ 12.5 кГц на side-компоненте
        private BiquadFilter _height;

        // Калибровочные фильтры
        private BiquadFilter _deSibL, _deSibR;
        private BiquadFilter _presenceL, _presenceR;
        private BiquadFilter _subsonicL, _subsonicR;

        // Сглаженные значения параметров
        private bool _primed;
        private bool _wasEnabled;
        private double _width, _heightAmt, _ambience, _center, _bass, _cross, _trim;
        private double _mixDeSib, _mixPresence, _mixSubsonic;

        // ── Параметры ──
        public bool IsEnabled { get; set; } = false;                  // false = bit-perfect bypass
        public SpatialTargetMode TargetMode { get; set; } = SpatialTargetMode.Headphones;
        public float SpatialWidth { get; set; } = 1.15f;
        public float HeightImmersion { get; set; } = 0.35f;
        public float RoomAmbience { get; set; } = 0.10f;
        public float CenterClarity { get; set; } = 1.0f;
        public float SubBassWeight { get; set; } = 1.0f;
        public float CrossfeedAmount { get; set; } = 0.12f;           // только Headphones
        public float HeadroomDb { get; set; } = -1.0f;                // общий запас от клиппинга

        public bool EnableDeSibilance { get; set; } = false;          // AirPods Pro 2: −1.8 дБ @ 7.2 кГц
        public bool EnableSatellitePresence { get; set; } = false;    // Edifier XM6PF: +2.2 дБ @ 3.2 кГц
        public bool EnableSubsonicProtection { get; set; } = false;   // Edifier XM6PF: HPF 28 Гц на басе

        public DolbyAtmosSpatializer(int sampleRate, int channels)
        {
            _sampleRate = sampleRate > 0 ? sampleRate : 48000;
            _channels = channels >= 1 ? channels : 2;

            _smoothK = 1.0 - Math.Exp(-1.0 / (0.020 * _sampleRate));

            double dt = 1.0 / _sampleRate;
            double rc = 1.0 / (2.0 * Math.PI * 140.0);
            _bassAlpha = dt / (rc + dt);

            _delayLen = Math.Max(2, (int)Math.Round(_sampleRate * 0.00030));
            _delayL = new float[_delayLen];
            _delayR = new float[_delayLen];

            _erL = new float[Math.Max(8, (int)(_sampleRate * 0.011))];
            _erR = new float[Math.Max(8, (int)(_sampleRate * 0.017))];

            float fs = _sampleRate;
            _crossLpL.SetLowPass(fs, 700f);
            _crossLpR.SetLowPass(fs, 700f);
            _erLpL.SetLowPass(fs, 6000f);
            _erLpR.SetLowPass(fs, 6000f);
            _height.SetPeakingEq(fs, 12500f, 1.4f, 3.0f);
            _deSibL.SetPeakingEq(fs, 7200f, 2.0f, -1.8f);
            _deSibR.SetPeakingEq(fs, 7200f, 2.0f, -1.8f);
            _presenceL.SetPeakingEq(fs, 3200f, 1.2f, 2.2f);
            _presenceR.SetPeakingEq(fs, 3200f, 1.2f, 2.2f);
            _subsonicL.SetHighPass(fs, 28f);
            _subsonicR.SetHighPass(fs, 28f);
        }

        /// <summary>Сбрасывает состояния (коэффициенты не меняются). Вызывать при seek/смене трека.</summary>
        public void Reset()
        {
            Array.Clear(_delayL);
            Array.Clear(_delayR);
            Array.Clear(_erL);
            Array.Clear(_erR);
            _delayIdx = _erIdxL = _erIdxR = 0;
            ResetStates();
            _primed = false;
        }

        private void ResetStates()
        {
            _lowL = _lowR = 0.0;
            _crossLpL.Reset(); _crossLpR.Reset();
            _erLpL.Reset(); _erLpR.Reset();
            _height.Reset();
            _deSibL.Reset(); _deSibR.Reset();
            _presenceL.Reset(); _presenceR.Reset();
            _subsonicL.Reset(); _subsonicR.Reset();
        }

        public void Process(float[] buffer, int offset, int frames)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));

            if (!IsEnabled)
            {
                _wasEnabled = false;   // при повторном включении стартуем с чистого состояния
                return;
            }

            if (_channels < 2 || frames <= 0 || offset < 0)
                return;

            int maxFrames = (buffer.Length - offset) / _channels;
            if (frames > maxFrames) frames = maxFrames;
            if (frames <= 0) return;

            if (!_wasEnabled)
            {
                Reset();
                _wasEnabled = true;
            }

            bool speaker = TargetMode == SpatialTargetMode.Speakers21;

            // Целевые значения (читаем один раз за буфер: UI может менять свойства из другого потока)
            double tWidth = Math.Clamp(SpatialWidth, 0f, 2.5f);
            double tHeight = Math.Clamp(HeightImmersion, 0f, 1f);
            double tAmb = Math.Clamp(RoomAmbience, 0f, 0.5f) * (speaker ? 0.2 : 1.0);
            double tCenter = Math.Clamp(CenterClarity, 0.5f, 2f);
            double tBass = Math.Clamp(SubBassWeight, 0f, 2f);
            double tCross = speaker ? 0.0 : Math.Clamp(CrossfeedAmount, 0f, 0.5f);
            double tTrim = Math.Pow(10.0, Math.Clamp(HeadroomDb, -12f, 0f) / 20.0);
            double tDeSib = EnableDeSibilance ? 1.0 : 0.0;
            double tPres = EnableSatellitePresence ? 1.0 : 0.0;
            double tSub = EnableSubsonicProtection ? 1.0 : 0.0;

            if (!_primed)
            {
                _width = tWidth; _heightAmt = tHeight; _ambience = tAmb; _center = tCenter;
                _bass = tBass; _cross = tCross; _trim = tTrim;
                _mixDeSib = tDeSib; _mixPresence = tPres; _mixSubsonic = tSub;
                _primed = true;
            }

            double k = _smoothK;
            int ch = _channels;

            for (int f = 0; f < frames; f++)
            {
                int idx = offset + f * ch;
                double inL = buffer[idx];
                double inR = buffer[idx + 1];
                if (!double.IsFinite(inL)) inL = 0.0;
                if (!double.IsFinite(inR)) inR = 0.0;

                // Сглаживание параметров
                _width += (tWidth - _width) * k;
                _heightAmt += (tHeight - _heightAmt) * k;
                _ambience += (tAmb - _ambience) * k;
                _center += (tCenter - _center) * k;
                _bass += (tBass - _bass) * k;
                _cross += (tCross - _cross) * k;
                _trim += (tTrim - _trim) * k;
                _mixDeSib += (tDeSib - _mixDeSib) * k;
                _mixPresence += (tPres - _mixPresence) * k;
                _mixSubsonic += (tSub - _mixSubsonic) * k;

                // 1. Кроссовер 140 Гц: бас остаётся нетронутым пространственной обработкой
                _lowL += _bassAlpha * (inL - _lowL);
                _lowR += _bassAlpha * (inR - _lowR);
                double bassL = _lowL;
                double bassR = _lowR;
                double highL = inL - _lowL;
                double highR = inR - _lowR;

                // Единственный сабвуфер 2.1 получает моно-бас (убирает фазовые провалы между каналами)
                if (speaker)
                {
                    double mono = (bassL + bassR) * 0.5;
                    bassL = bassR = mono;
                }

                // Сабсоник-фильтр: фильтры идут всегда (состояния непрерывны), в сигнал подмешиваются плавно
                double subL = _subsonicL.Process(bassL);
                double subR = _subsonicR.Process(bassR);
                bassL += (subL - bassL) * _mixSubsonic;
                bassR += (subR - bassR) * _mixSubsonic;

                // 2. Калибровка средних/высоких
                double dsL = _deSibL.Process(highL);
                double dsR = _deSibR.Process(highR);
                highL += (dsL - highL) * _mixDeSib;
                highR += (dsR - highR) * _mixDeSib;

                double prL = _presenceL.Process(highL);
                double prR = _presenceR.Process(highR);
                highL += (prL - highL) * _mixPresence;
                highR += (prR - highR) * _mixPresence;

                // 3. Mid/Side: чёткость центра и ширина сцены
                double mid = (highL + highR) * 0.5 * _center;
                double side = (highL - highR) * 0.5 * _width;

                // 4. Виртуальная высота (блендинг исходного и «приподнятого» side)
                double sideHeight = _height.Process(side);
                double elevated = side + (sideHeight - side) * _heightAmt;

                // 5. Кроссфид с задержкой ITD и ФНЧ на контралатеральном канале
                double dL = _delayL[_delayIdx];
                double dR = _delayR[_delayIdx];
                _delayL[_delayIdx] = (float)highL;
                _delayR[_delayIdx] = (float)highR;
                if (++_delayIdx >= _delayLen) _delayIdx = 0;

                double crossL = _crossLpL.Process(dR) * _cross;
                double crossR = _crossLpR.Process(dL) * _cross;

                // 6. Ранние отражения: перекрёстные, feed-forward, с ФНЧ
                double erL = _erL[_erIdxL];
                double erR = _erR[_erIdxR];
                _erL[_erIdxL] = (float)highR;
                _erR[_erIdxR] = (float)highL;
                if (++_erIdxL >= _erL.Length) _erIdxL = 0;
                if (++_erIdxR >= _erR.Length) _erIdxR = 0;

                erL = _erLpL.Process(erL) * _ambience;
                erR = _erLpR.Process(erR) * _ambience;

                // 7. Сборка. Общий trim по всему сигналу — тональный баланс не нарушается.
                double outL = (bassL * _bass + mid + elevated + crossL + erL) * _trim;
                double outR = (bassR * _bass + mid - elevated + crossR + erR) * _trim;

                if (!double.IsFinite(outL) || !double.IsFinite(outR))
                {
                    ResetStates();
                    outL = outR = 0.0;
                }

                buffer[idx] = (float)SoftLimit(outL);
                buffer[idx + 1] = (float)SoftLimit(outR);
            }
        }

        /// <summary>Прозрачен до ±0.98, дальше — гладкое колено (потолок ≈ 0.995).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double SoftLimit(double x)
        {
            const double threshold = 0.98;
            const double knee = 0.015;

            double a = Math.Abs(x);
            if (a <= threshold) return x;

            double y = threshold + knee * Math.Tanh((a - threshold) / knee);
            return x < 0.0 ? -y : y;
        }
    }
}

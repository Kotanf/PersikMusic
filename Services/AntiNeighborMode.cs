using MeltySynth;

using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace PersikMusic.Services
{
    // ═══════════════════════════════════════════════════════════
    //  AntiNeighborMode  —  публичный фасад
    // ═══════════════════════════════════════════════════════════

    /// <summary>
    /// Режим «Антисосед».
    ///
    /// ТРЕБОВАНИЯ:
    ///   NuGet  : MeltySynth 2.4.1
    ///   SF2    : Assets/metal.sf2  (GeneralUser GS, бесплатный ~30 МБ)
    ///            https://schristiancollins.com/generaluser.php
    ///   .csproj:
    ///     &lt;Content Include="Assets/metal.sf2"&gt;
    ///       &lt;CopyToOutputDirectory&gt;PreserveNewest&lt;/CopyToOutputDirectory&gt;
    ///     &lt;/Content&gt;
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class AntiNeighborMode : IDisposable
    {
        private const string SoundFontPath = "Assets/metal.sf2";
        private const double FadeMs = 1200.0;

        public event EventHandler<AntiNeighborEventArgs>? ModeChanged;

        private readonly PersikMusicService _audio;

        private volatile bool _isActive;
        private bool _disposed;
        private CancellationTokenSource? _cts;
        private Task? _pipeline;

        public bool IsActive => _isActive;

        public AntiNeighborMode(PersikMusicService audioService)
            => _audio = audioService;

        // ── Public API ───────────────────────────

        public bool Toggle()
        {
            if (_isActive) Deactivate(); else Activate();
            return _isActive;
        }

        public void Activate()
        {
            if (_isActive) return;
            _isActive = true;
            ModeChanged?.Invoke(this, new AntiNeighborEventArgs(true));

            var old = Interlocked.Exchange(ref _cts, new CancellationTokenSource());
            old?.Cancel();
            old?.Dispose();

            _pipeline = Task.Run(() => RunAsync(_cts!.Token));
        }

        public void Deactivate()
        {
            if (!_isActive) return;
            _isActive = false;
            _cts?.Cancel();
            ModeChanged?.Invoke(this, new AntiNeighborEventArgs(false));
        }

        // ── Pipeline ─────────────────────────────

        private async Task RunAsync(CancellationToken ct)
        {
            try
            {
                await FadeOutAsync(ct);
                ct.ThrowIfCancellationRequested();
                await PlayAsync(ct);
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                RestoreAudio();
                if (_isActive)
                {
                    _isActive = false;
                    ModeChanged?.Invoke(this, new AntiNeighborEventArgs(false));
                }
            }
        }

        private async Task FadeOutAsync(CancellationToken ct)
        {
            const int steps = 25;
            float vol = _audio.CurrentVolume;
            int stepMs = (int)(FadeMs / steps);

            for (int i = 0; i < steps; i++)
            {
                ct.ThrowIfCancellationRequested();
                _audio.SetVolume(Math.Max(0f, vol * (1f - (float)(i + 1) / steps)));
                await Task.Delay(stepMs, ct);
            }
            _audio.Pause();
        }

        private void RestoreAudio()
        {
            _audio.Resume();
            _audio.SetVolume(0.7f);
        }

        private async Task PlayAsync(CancellationToken ct)
        {
            if (!File.Exists(SoundFontPath))
                throw new FileNotFoundException(
                    $"SoundFont не найден: {SoundFontPath}");

            var sf = new SoundFont(SoundFontPath);
            using var provider = new MetalProvider(sf, new Random(), ct);
            var fader = new FadeInOutSampleProvider(provider, initiallySilent: true);
            fader.BeginFadeIn(FadeMs);

            using var waveOut = new WasapiOut(AudioClientShareMode.Shared, false, 100);
            waveOut.Init(fader);

            var tcs = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            void Stopped(object? s, StoppedEventArgs e)
            {
                waveOut.PlaybackStopped -= Stopped;
                tcs.TrySetResult(true);
            }

            waveOut.PlaybackStopped += Stopped;
            waveOut.Play();

            double waitMs = MetalProvider.TotalDurationSec * 1000.0 - FadeMs;
            try
            {
                await Task.Delay((int)Math.Max(0, waitMs), ct);
            }
            catch (OperationCanceledException)
            {
                fader.BeginFadeOut(400);
                await Task.Delay(450);
                return;
            }

            fader.BeginFadeOut(FadeMs);
            await Task.WhenAny(tcs.Task, Task.Delay((int)FadeMs + 600));
        }

        // ── Dispose ──────────────────────────────

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var cts = Interlocked.Exchange(ref _cts, null);
            cts?.Cancel();
            cts?.Dispose();
            try { _pipeline?.Wait(2000); } catch { }
        }
    }

    // ═══════════════════════════════════════════════════════════
    //  MetalProvider  —  ISampleProvider, стримит PCM на лету
    // ═══════════════════════════════════════════════════════════

    [SupportedOSPlatform("windows")]
    internal sealed class MetalProvider : ISampleProvider, IDisposable
    {
        // ── Аудио-параметры ──────────────────────

        public const double TotalDurationSec = 4 * 60.0;
        private const int SR = 44100;
        private const int ChunkSize = 512;   // мелкие чанки → меньше латентность

        // ── GM Channels ──────────────────────────

        private const int ChLead = 0;   // lead guitar
        private const int ChRhythm = 1;   // rhythm guitar  (power chords)
        private const int ChMute = 2;   // palm-mute
        private const int ChBass = 3;   // bass
        private const int ChDrum = 9;   // drums (GM fixed)

        // ── GM Patches ───────────────────────────

        private const int POverdrive = 29;  // Overdriven Guitar
        private const int PDistortion = 30;  // Distortion Guitar
        private const int PMuted = 28;  // Electric Guitar (muted)
        private const int PPickBass = 34;  // Electric Bass (pick)

        // ── GM Drum notes ────────────────────────

        private const int Kick = 36;
        private const int Snare = 38;
        private const int SnareEl = 40;  // Electric Snare
        private const int Rim = 37;
        private const int HHClosed = 42;
        private const int HHOpen = 46;
        private const int HHPedal = 44;
        private const int Crash1 = 49;
        private const int Crash2 = 57;
        private const int Ride = 51;
        private const int RideBell = 53;
        private const int Tom1 = 50;
        private const int Tom2 = 48;
        private const int Tom3 = 45;
        private const int Tom4 = 41;

        // ── ISampleProvider ──────────────────────

        public WaveFormat WaveFormat { get; } =
            WaveFormat.CreateIeeeFloatWaveFormat(SR, 2);

        // ── Состояние ────────────────────────────

        private readonly Synthesizer _synth;
        private readonly List<MidiNote> _notes;       // (frame, ch, note) активных нот
        private readonly List<MidiEv> _events;
        private readonly CancellationToken _ct;

        // Переиспользуемые чанк-буферы — 0 аллокаций при Read()
        private readonly float[] _L = new float[ChunkSize];
        private readonly float[] _R = new float[ChunkSize];

        private int _evIdx;
        private int _framePos;
        private readonly int _totalFrames;
        private bool _disposed;

        // ── Конструктор ──────────────────────────

        public MetalProvider(SoundFont sf, Random rng, CancellationToken ct)
        {
            _ct = ct;
            _totalFrames = (int)(TotalDurationSec * SR);
            _notes = new List<MidiNote>(64);

            // Полифония намеренно ограничена — устраняет «пердёж»
            var settings = new SynthesizerSettings(SR)
            {
                MaximumPolyphony = 32
            };
            _synth = new Synthesizer(sf, settings);

            // Патчи
            SendPC(ChLead, POverdrive);
            SendPC(ChRhythm, PDistortion);
            SendPC(ChMute, PMuted);
            SendPC(ChBass, PPickBass);

            // ── DNA трека ──
            var dna = new TrackDna(rng);
            _events = BuildEvents(dna, _totalFrames, rng);
            _events.Sort(static (a, b) => a.Frame.CompareTo(b.Frame));
        }

        private void SendPC(int ch, int patch)
            => _synth.ProcessMidiMessage(ch, 0xC0, patch, 0);

        // ── Read ─────────────────────────────────

        public int Read(float[] buffer, int offset, int count)
        {
            if (_disposed || _ct.IsCancellationRequested) return 0;

            int frames = count / 2;
            int read = 0;
            int pos = offset;

            while (read < frames)
            {
                if (_framePos >= _totalFrames) break;

                int chunk = Math.Min(ChunkSize, Math.Min(frames - read, _totalFrames - _framePos));
                int chunkEnd = _framePos + chunk;

                // Отправляем события текущего чанка
                while (_evIdx < _events.Count && _events[_evIdx].Frame < chunkEnd)
                {
                    var ev = _events[_evIdx++];
                    if (ev.IsNoteOn)
                    {
                        // Сначала снимаем любую старую ноту на этом канале/pitch
                        // — главная причина «пердёжа»: накопленные незакрытые ноты
                        ForceNoteOff(ev.Channel, ev.Data1);
                        _synth.NoteOn(ev.Channel, ev.Data1, ev.Data2);
                        _notes.Add(new MidiNote(ev.Frame, ev.Channel, ev.Data1));
                    }
                    else
                    {
                        ForceNoteOff(ev.Channel, ev.Data1);
                    }
                }

                // Аварийное снятие нот старше 2 секунд — подстраховка
                PurgeStaleNotes(chunkEnd);

                _synth.Render(_L, _R);

                for (int i = 0; i < chunk; i++)
                {
                    buffer[pos++] = _L[i];
                    buffer[pos++] = _R[i];
                }

                _framePos += chunk;
                read += chunk;
            }

            int tail = (frames - read) * 2;
            if (tail > 0) buffer.AsSpan(pos, tail).Clear();
            return frames * 2;
        }

        public int Read(Span<float> buffer)
        {
            // Use array pooling or temporary buffer for Span support
            float[] tempBuffer = new float[buffer.Length];
            int read = Read(tempBuffer, 0, buffer.Length);
            if (read > 0)
                tempBuffer.AsSpan(0, read).CopyTo(buffer);
            return read;
        }

        private void ForceNoteOff(int channel, int note)
        {
            for (int i = _notes.Count - 1; i >= 0; i--)
            {
                if (_notes[i].Channel == channel && _notes[i].Note == note)
                {
                    _synth.NoteOff(channel, note);
                    _notes.RemoveAt(i);
                    return;
                }
            }
        }

        // Снимаем ноты живущие дольше 2 секунд (2*SR фреймов)
        private void PurgeStaleNotes(int currentFrame)
        {
            const int maxAge = SR * 2;
            for (int i = _notes.Count - 1; i >= 0; i--)
            {
                if (currentFrame - _notes[i].StartFrame > maxAge)
                {
                    _synth.NoteOff(_notes[i].Channel, _notes[i].Note);
                    _notes.RemoveAt(i);
                }
            }
        }

        public void Dispose() => _disposed = true;

        // ═══════════════════════════════════════════
        //  TrackDna  —  уникальная «личность» трека
        // ═══════════════════════════════════════════

        private sealed class TrackDna
        {
            public readonly int Bpm;
            public readonly double S16;           // секунд на одну 16-ю ноту

            public readonly int Root;           // MIDI корень E1–A2
            public readonly int[] Scale;

            // Длины секций в барах (1 бар = 16 шестнадцатых)
            public readonly int IntroLen, VerseLen, ChorusLen, BridgeLen, OutroLen;

            // Уникальные риффы
            public readonly int[] RiffIntro, RiffVerse, RiffChorus, RiffBridge;

            // Power chords для ритм-гитары
            public readonly int[] PChord;

            // Барабаны
            public readonly int DrumGroove;   // 0=thrash 1=death 2=groove 3=power
            public readonly bool HasBlast;     // blast beat в припеве
            public readonly int SnareNote;

            public TrackDna(Random rng)
            {
                Bpm = 140 + rng.Next(9) * 10;   // 140–220, шаг 10
                S16 = (60.0 / Bpm) / 4.0;

                Root = 28 + rng.Next(7);         // E2–B2
                Scale = rng.Next(3) switch
                {
                    0 => Phygian(Root),
                    1 => Aeolian(Root),
                    _ => MinPenta(Root),
                };

                IntroLen = 2 + rng.Next(3);   // 2–4
                VerseLen = 4 + rng.Next(5);   // 4–8
                ChorusLen = 4 + rng.Next(3);   // 4–6
                BridgeLen = 2 + rng.Next(4);   // 2–5
                OutroLen = 2 + rng.Next(3);   // 2–4

                RiffIntro = Riff(rng, Scale, 16, 0.10);
                RiffVerse = Riff(rng, Scale, 16, 0.18);
                RiffChorus = Riff(rng, Scale, 8, 0.12);
                RiffBridge = Riff(rng, Scale, 8, 0.40);   // много пауз → брейкдаун

                PChord = new[] { Root, Root + 7, Root + 12, Root + 7 + 12 };

                DrumGroove = rng.Next(4);
                HasBlast = rng.Next(3) != 0;
                SnareNote = rng.Next(2) == 0 ? Snare : SnareEl;
            }

            // ── Лады ─────────────────────────────

            private static int[] Phygian(int r)
            {
                // 0 1 3 5 7 8 10 (фригийский) — самый тёмный и агрессивный
                int[] iv = { 0, 1, 3, 5, 7, 8, 10, 12, 13, 15, 17, 19, 20, 22 };
                return Map(r, iv);
            }

            private static int[] Aeolian(int r)
            {
                // 0 2 3 5 7 8 10 (натуральный минор)
                int[] iv = { 0, 2, 3, 5, 7, 8, 10, 12, 14, 15, 17, 19, 20, 22 };
                return Map(r, iv);
            }

            private static int[] MinPenta(int r)
            {
                int[] iv = { 0, 3, 5, 7, 10, 12, 15, 17, 19, 22 };
                return Map(r, iv);
            }

            private static int[] Map(int root, int[] iv)
            {
                var a = new int[iv.Length];
                for (int i = 0; i < iv.Length; i++)
                    a[i] = Clamp(root + iv[i], 0, 127);
                return a;
            }

            // ── Генератор риффа ──────────────────

            private static int[] Riff(Random rng, int[] scale, int len, double pPause)
            {
                var r = new int[len];
                for (int i = 0; i < len; i++)
                {
                    if (rng.NextDouble() < pPause) { r[i] = 0; continue; }

                    // Металл: нижние ноты чаще (bias через квадратный корень)
                    int idx = (int)(Math.Sqrt(rng.NextDouble()) * scale.Length);
                    idx = Clamp(idx, 0, scale.Length - 1);

                    // Редкий октавный прыжок (1 из 7)
                    r[i] = i > 0 && r[i - 1] > 0 && rng.Next(7) == 0
                        ? Clamp(r[i - 1] + 12, 0, 127)
                        : scale[idx];
                }
                return r;
            }
        }

        // ═══════════════════════════════════════════
        //  Построение MIDI-событий
        // ═══════════════════════════════════════════

        private enum Section { Intro, Verse, Chorus, Bridge, Outro }

        private static List<MidiEv> BuildEvents(
            TrackDna dna, int totalFrames, Random rng)
        {
            var ev = new List<MidiEv>(32768);
            int bar = 16;   // 16 шестнадцатых = 1 бар 4/4
            int s = 0;

            s = Emit(ev, dna, s, dna.IntroLen * bar, totalFrames, Section.Intro, rng);
            s = Emit(ev, dna, s, dna.VerseLen * bar, totalFrames, Section.Verse, rng);
            s = Emit(ev, dna, s, dna.ChorusLen * bar, totalFrames, Section.Chorus, rng);
            s = Emit(ev, dna, s, dna.VerseLen * bar, totalFrames, Section.Verse, rng);
            s = Emit(ev, dna, s, dna.ChorusLen * bar, totalFrames, Section.Chorus, rng);
            s = Emit(ev, dna, s, dna.BridgeLen * bar, totalFrames, Section.Bridge, rng);
            s = Emit(ev, dna, s, dna.ChorusLen * bar, totalFrames, Section.Chorus, rng);
            Emit(ev, dna, s, dna.OutroLen * bar, totalFrames, Section.Outro, rng);

            return ev;
        }

        private static int Emit(
            List<MidiEv> ev, TrackDna dna,
            int start, int count, int totalFrames,
            Section sec, Random rng)
        {
            bool isBlast = sec == Section.Chorus && dna.HasBlast;
            bool isBreakdown = sec == Section.Bridge;
            bool isIntro = sec == Section.Intro;
            bool isOutro = sec == Section.Outro;

            int[] riff = sec switch
            {
                Section.Intro => dna.RiffIntro,
                Section.Verse => dna.RiffVerse,
                Section.Chorus => dna.RiffChorus,
                Section.Bridge => dna.RiffBridge,
                _ => dna.RiffVerse,
            };

            // Velocity modifier по секции
            int vMod = sec switch
            {
                Section.Chorus => +8,
                Section.Bridge => -12,
                Section.Outro => -18,
                _ => 0,
            };

            for (int i = 0; i < count; i++)
            {
                int step = start + i;
                int frame = F(step, dna.S16);
                if (frame >= totalFrames) return step + 1;

                int barPos = i % 16;    // 0–15 внутри бара
                int beatPos = barPos % 4; // 0–3 внутри доли
                int beatNum = barPos / 4; // номер доли 0–3

                // ── Lead guitar ─────────────────────────────
                {
                    int note = riff[i % riff.Length];
                    if (note > 0)
                    {
                        // Длительность ноты — чётко ограничена, никакого overlap
                        // Breakdown: staccato 50%, обычно 70–80%
                        double pct = isBreakdown ? 0.50 : isIntro ? 0.85 : 0.72;
                        int len = D(pct, dna.S16);
                        int vel = Clamp(104 + vMod + rng.Next(-4, 5), 60, 127);

                        ev.Add(MidiEv.On(frame, ChLead, note, vel));
                        ev.Add(MidiEv.Off(frame + len, ChLead, note));
                    }
                }

                // ── Rhythm guitar — power chords ────────────
                if (!isIntro && !isOutro && beatPos == 0)
                {
                    int pcNote = dna.PChord[beatNum % 2 == 0 ? 0 : 2];
                    int fifth = Clamp(pcNote + 7, 0, 127);
                    int pcVel = Clamp(98 + vMod, 65, 127);
                    // Хорд: строго ограничен 90% длины доли — нет overlap
                    int pcLen = D(isBreakdown ? 0.45 : 0.88, dna.S16) * 4;

                    ev.Add(MidiEv.On(frame, ChRhythm, pcNote, pcVel));
                    ev.Add(MidiEv.Off(frame + pcLen, ChRhythm, pcNote));
                    ev.Add(MidiEv.On(frame, ChRhythm, fifth, pcVel - 8));
                    ev.Add(MidiEv.Off(frame + pcLen, ChRhythm, fifth));
                }

                // ── Palm mute — на слабых долях ─────────────
                if (!isIntro && !isOutro && !isBreakdown && beatNum is 1 or 3)
                {
                    int muteVel = Clamp(80 + vMod, 50, 105);
                    int muteLen = D(0.42, dna.S16);
                    ev.Add(MidiEv.On(frame, ChMute, dna.Root, muteVel));
                    ev.Add(MidiEv.Off(frame + muteLen, ChMute, dna.Root));
                }

                // ── Bass ─────────────────────────────────────
                if (beatPos == 0)
                {
                    int bn = Clamp(dna.Root - 12, 0, 127);
                    int bv = Clamp(108 + vMod, 70, 127);
                    // Длина: строго меньше длины доли (3.7 вместо 4)
                    int bLen = D(isBreakdown ? 1.4 : 3.7, dna.S16);
                    ev.Add(MidiEv.On(frame, ChBass, bn, bv));
                    ev.Add(MidiEv.Off(frame + bLen, ChBass, bn));
                }
                // Синкопа баса на «и» (beatPos==2)
                if (!isBreakdown && beatPos == 2 && rng.Next(3) != 0)
                {
                    int bn = Clamp(dna.Root - 12, 0, 127);
                    int bv = Clamp(88 + vMod, 60, 110);
                    int bLen = D(1.7, dna.S16);
                    ev.Add(MidiEv.On(frame, ChBass, bn, bv));
                    ev.Add(MidiEv.Off(frame + bLen, ChBass, bn));
                }

                // ── Drums ────────────────────────────────────
                EmitDrums(ev, dna, frame, step, barPos, beatPos, beatNum,
                          isBlast, isBreakdown, isIntro, isOutro, rng);
            }

            return start + count;
        }

        // ═══════════════════════════════════════════
        //  Барабаны
        // ═══════════════════════════════════════════

        private static void EmitDrums(
            List<MidiEv> ev, TrackDna dna,
            int frame, int step, int barPos, int beatPos, int beatNum,
            bool blast, bool breakdown, bool intro, bool outro, Random rng)
        {
            // Все ударные — короткие ноты (32–40% 16-й)
            // Это устраняет «пердёж»: барабаны не держат ноты долго
            int S = D(0.32, dna.S16);
            int M = D(0.55, dna.S16);

            void Hit(int note, int vel)
            {
                ev.Add(MidiEv.On(frame, ChDrum, note, Clamp(vel, 40, 127)));
                ev.Add(MidiEv.Off(frame + S, ChDrum, note));
            }

            // ─── BLAST BEAT ──────────────────────────────────
            if (blast)
            {
                Hit(Kick, 127);
                Hit(dna.SnareNote, beatPos % 2 == 0 ? 110 : 90);
                Hit(HHClosed, beatPos == 0 ? 85 : 65);
                return;
            }

            // ─── BREAKDOWN ───────────────────────────────────
            if (breakdown)
            {
                // Только kick на 1/3 + snare на 2/4 — тяжело и пусто
                if (beatPos == 0)
                {
                    if (beatNum is 0 or 2)
                    {
                        Hit(Kick, 127);
                        // Crash на первой доле бара
                        if (barPos == 0)
                        {
                            ev.Add(MidiEv.On(frame, ChDrum, Crash1, 120));
                            ev.Add(MidiEv.Off(frame + M, ChDrum, Crash1));
                        }
                    }
                    if (beatNum is 1 or 3)
                    {
                        Hit(dna.SnareNote, 127);
                        ev.Add(MidiEv.On(frame, ChDrum, Crash2, 110));
                        ev.Add(MidiEv.Off(frame + M, ChDrum, Crash2));
                    }
                }
                return;
            }

            // ─── KICK ────────────────────────────────────────
            bool kick = dna.DrumGroove switch
            {
                0 => barPos is 0 or 3 or 6 or 8 or 11 or 14,          // thrash
                1 => barPos is 0 or 2 or 4 or 6 or 8 or 10 or 12 or 14, // death
                2 => barPos is 0 or 3 or 7 or 8 or 11 or 13,           // groove
                _ => barPos is 0 or 4 or 6 or 8 or 12 or 14,           // power
            };
            if (kick && !intro)
            {
                int kv = barPos == 0 ? 127 : Clamp(112 + rng.Next(-6, 7), 90, 127);
                Hit(Kick, kv);
            }

            // ─── SNARE ───────────────────────────────────────
            if (beatPos == 0 && beatNum is 1 or 3)
                Hit(dna.SnareNote, Clamp(115 + rng.Next(-4, 8), 90, 127));

            // Rimshot лёгкий (не в intro)
            if (!intro && barPos is 6 or 14 && rng.Next(4) == 0)
                Hit(Rim, 75);

            // ─── HI-HAT ──────────────────────────────────────
            if (!intro)
            {
                bool useRide = dna.DrumGroove == 1;
                int hhNote = useRide
                    ? (barPos % 8 == 0 ? RideBell : Ride)
                    : (beatPos == 2 ? HHOpen : HHClosed);
                int hhVel = beatPos == 0 ? 88 : beatPos == 2 ? 68 : 58;
                hhVel = Clamp(hhVel + rng.Next(-4, 5), 45, 105);
                Hit(hhNote, hhVel);

                // Педальный hi-hat (groove feel, не blast)
                if (dna.DrumGroove is 2 or 3 && beatPos == 1)
                    Hit(HHPedal, 48);
            }

            // ─── TOM FILL перед downbeat ─────────────────────
            if (barPos is 13 or 14 or 15)
            {
                int[] toms = { Tom1, Tom2, Tom3, Tom4 };
                Hit(toms[barPos - 13], Clamp(102 + rng.Next(-8, 9), 80, 127));
            }

            // ─── CRASH на начале бара ────────────────────────
            if (barPos == 0 && !outro)
            {
                int crash = step % 32 == 0 ? Crash2 : Crash1;
                ev.Add(MidiEv.On(frame, ChDrum, crash, 127));
                ev.Add(MidiEv.Off(frame + M, ChDrum, crash));
            }
        }

        // ── Helpers ──────────────────────────────

        /// <summary>Шаг → фрейм</summary>
        private static int F(int step, double s16)
            => (int)(step * s16 * SR);

        /// <summary>Доля 16-й → длительность в фреймах</summary>
        private static int D(double beats16, double s16)
            => Math.Max(1, (int)(beats16 * s16 * SR));

        private static int Clamp(int v, int lo, int hi)
            => v < lo ? lo : v > hi ? hi : v;
    }

    // ═══════════════════════════════════════════
    //  Вспомогательные типы
    // ═══════════════════════════════════════════

    internal readonly struct MidiNote
    {
        public readonly int StartFrame;
        public readonly int Channel;
        public readonly int Note;

        public MidiNote(int frame, int ch, int note)
            => (StartFrame, Channel, Note) = (frame, ch, note);
    }

    internal readonly struct MidiEv
    {
        public readonly int Frame;
        public readonly bool IsNoteOn;
        public readonly int Channel;
        public readonly int Data1;
        public readonly int Data2;

        private MidiEv(int f, bool on, int ch, int d1, int d2)
            => (Frame, IsNoteOn, Channel, Data1, Data2) = (f, on, ch, d1, d2);

        public static MidiEv On(int f, int ch, int n, int v)
            => new(f, true, ch, n, v);
        public static MidiEv Off(int f, int ch, int n)
            => new(f, false, ch, n, 0);
    }

    public sealed class AntiNeighborEventArgs : EventArgs
    {
        public bool IsActive { get; }
        public AntiNeighborEventArgs(bool isActive) => IsActive = isActive;
    }
}
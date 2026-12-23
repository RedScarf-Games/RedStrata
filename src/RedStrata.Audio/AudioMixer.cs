using System;
using System.Threading;
using RedStrata.Platform;

namespace RedStrata.Audio;

/// <summary>
/// Software mixer. The game thread calls Play/SetVoice/Stop/SetBusVolume; the audio thread calls Render.
/// <para>
/// Threading: commands travel through a single-producer single-consumer ring of structs (Volatile indices).
/// Voice slots are chosen on the game thread. <c>_busyGen[i]</c> holds the generation of the handle that owns slot i
/// (0 = free); the game thread writes it on Play, the audio thread clears it with a compare-exchange when the voice
/// ends, so a stolen slot is never freed by the voice it replaced. Handle = (generation &lt;&lt; 8) | index, so
/// stale handles never stop a reused slot. When all slots are busy the oldest non-looping voice is stolen;
/// if every voice loops, Play returns -1. Maximum 255 voices.
/// </para>
/// </summary>
public sealed class AudioMixer : IAudioRenderCallback
{
    private const int ChunkFrames = 2048;

    private enum CommandKind : byte { Play, Stop, BusVolume, SetVoice }

    private struct Command
    {
        public CommandKind Kind;
        public int Handle;
        public AudioClip? Clip;
        public float Volume;
        public float Pitch;
        public float Pan;
        public AudioBus Bus;
        public bool Loop;
    }

    private struct Voice
    {
        public AudioClip? Clip;
        public int Handle;
        public double Position;
        public double Step;
        public float GainL; // volume and pan, without the buses
        public float GainR;
        public float TargetL;
        public float TargetR;
        public int RampFrames; // frames left until the gain reaches the target
        public AudioBus Bus;
        public bool Loop;
    }

    private readonly AudioFormat _format;
    private readonly int _outChannels;
    private readonly Command[] _ring;
    private uint _head; // consumer; free-running, wraps naturally
    private uint _tail; // producer
    private readonly int _reserve; // ring slots only Stop may use
    private readonly int[] _pendingStops = new int[16]; // game thread; Stops that found the ring full
    private int _pendingStopCount;

    // Game-thread state.
    private readonly int[] _generation;
    private readonly long[] _playSequence;
    private readonly bool[] _looping;
    private long _sequence;

    private readonly int[] _busyGen;

    // Audio-thread state.
    private readonly Voice[] _voices;
    private readonly float[] _busVolume = new float[(int)AudioBus.Count];
    private readonly float[] _accum = new float[ChunkFrames * 2];
    private int _blockFrames; // length of a gain ramp
    private volatile bool _paused;

    /// <summary>While set, Render takes commands but outputs silence and voices hold their position.</summary>
    internal bool Paused
    {
        get => _paused;
        set => _paused = value;
    }

    /// <summary>Creates a mixer for a 1- or 2-channel output format.</summary>
    public AudioMixer(AudioFormat format, int maxVoices = 32, int commandCapacity = 256)
    {
        if (format.Channels < 1 || format.Channels > 2) throw new ArgumentOutOfRangeException(nameof(format));
        if (format.SampleRate < 8000 || format.SampleRate > 96000) throw new ArgumentOutOfRangeException(nameof(format));
        if (maxVoices < 1 || maxVoices > 255) throw new ArgumentOutOfRangeException(nameof(maxVoices));
        if (commandCapacity < 1 || commandCapacity > 65536) throw new ArgumentOutOfRangeException(nameof(commandCapacity));
        _format = format;
        _outChannels = format.Channels;
        _ring = new Command[commandCapacity];
        _reserve = Math.Min(16, commandCapacity / 4);
        _generation = new int[maxVoices];
        _playSequence = new long[maxVoices];
        _looping = new bool[maxVoices];
        _busyGen = new int[maxVoices];
        _voices = new Voice[maxVoices];
        Array.Fill(_busVolume, 1f);
    }

    /// <summary>Starts a clip (game thread). Returns a voice handle, or -1 if the ring is full or no voice can be taken.</summary>
    public int Play(AudioClip clip, in PlayParams p)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if ((uint)p.Bus >= (uint)AudioBus.Count || clip.FrameCount <= 0) return -1;
        FlushPendingStops();
        if (RingFree() <= _reserve) return -1;
        float volume = float.IsFinite(p.Volume) ? Math.Clamp(p.Volume, 0f, 16f) : 1f;
        float pitch = float.IsFinite(p.Pitch) ? Math.Clamp(p.Pitch, 0.01f, 16f) : 1f;
        float pan = float.IsFinite(p.Pan) ? Math.Clamp(p.Pan, -1f, 1f) : 0f;

        int index = -1;
        for (int i = 0; i < _busyGen.Length; i++)
        {
            if (Volatile.Read(ref _busyGen[i]) == 0) { index = i; break; }
        }

        if (index < 0)
        {
            long oldest = long.MaxValue;
            for (int i = 0; i < _busyGen.Length; i++)
            {
                if (!_looping[i] && _playSequence[i] < oldest) { oldest = _playSequence[i]; index = i; }
            }
            if (index < 0) return -1;
        }

        int gen = (_generation[index] + 1) & 0x7FFFFF;
        if (gen == 0) gen = 1;
        _generation[index] = gen;
        _playSequence[index] = ++_sequence;
        _looping[index] = p.Loop;
        int handle = (gen << 8) | index;
        Volatile.Write(ref _busyGen[index], handle);

        Push(new Command
        {
            Kind = CommandKind.Play,
            Handle = handle,
            Clip = clip,
            Volume = volume,
            Pitch = pitch,
            Pan = pan,
            Bus = p.Bus,
            Loop = p.Loop,
        });
        return handle;
    }

    /// <summary>Stops a voice (game thread). Stale or invalid handles are ignored.</summary>
    public void Stop(int voice)
    {
        if (voice <= 0) return;
        FlushPendingStops();
        if (_pendingStopCount == 0 && Push(new Command { Kind = CommandKind.Stop, Handle = voice })) return;
        // Ring full (Stop may use the reserve, but even that can run out): keep it for the next call.
        if (_pendingStopCount < _pendingStops.Length) _pendingStops[_pendingStopCount++] = voice;
    }

    /// <summary>Sets a bus volume (game thread); applied at the next Render.</summary>
    public void SetBusVolume(AudioBus bus, float volume)
    {
        if ((uint)bus >= (uint)AudioBus.Count) return;
        FlushPendingStops();
        if (RingFree() <= _reserve) return;
        Push(new Command { Kind = CommandKind.BusVolume, Bus = bus, Volume = volume });
    }

    /// <summary>
    /// Changes volume and pan of a running voice (game thread). The gain moves to the new value over one block, so there
    /// is no click. Stale handles and non-finite values are ignored; a full command ring drops the change.
    /// </summary>
    public void SetVoice(int voice, float volume, float pan)
    {
        if (voice <= 0 || !float.IsFinite(volume) || !float.IsFinite(pan)) return;
        FlushPendingStops();
        if (RingFree() <= _reserve) return;
        Push(new Command
        {
            Kind = CommandKind.SetVoice,
            Handle = voice,
            Volume = Math.Clamp(volume, 0f, 16f),
            Pan = Math.Clamp(pan, -1f, 1f),
        });
    }

    private void FlushPendingStops()
    {
        int n = _pendingStopCount;
        if (n == 0) return;
        int kept = 0;
        for (int i = 0; i < n; i++)
        {
            if (!Push(new Command { Kind = CommandKind.Stop, Handle = _pendingStops[i] }))
            {
                _pendingStops[kept++] = _pendingStops[i];
            }
        }
        _pendingStopCount = kept;
    }

    private int RingFree() => _ring.Length - (int)(Volatile.Read(ref _tail) - Volatile.Read(ref _head));

    private bool Push(in Command c)
    {
        uint tail = _tail;
        if (tail - Volatile.Read(ref _head) >= (uint)_ring.Length) return false;
        _ring[(int)(tail % (uint)_ring.Length)] = c;
        Volatile.Write(ref _tail, tail + 1);
        return true;
    }

    /// <summary>Fills an interleaved buffer (audio thread). Allocation-free.</summary>
    public void Render(Span<short> interleaved)
    {
        int ch = _outChannels;
        int totalFrames = interleaved.Length / ch;
        int done = 0;
        _blockFrames = Math.Clamp(totalFrames, 1, ChunkFrames);
        if (_paused)
        {
            DrainCommands();
            interleaved.Clear();
            return;
        }
        while (done < totalFrames)
        {
            int frames = Math.Min(ChunkFrames, totalFrames - done);
            DrainCommands();
            Mix(frames);
            Span<short> dest = interleaved.Slice(done * ch, frames * ch);
            for (int i = 0; i < dest.Length; i++)
            {
                float v = _accum[i];
                if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                dest[i] = (short)(v * 32767f);
            }
            done += frames;
        }
        // Odd trailing sample (non-multiple of channels) is silenced.
        for (int i = totalFrames * ch; i < interleaved.Length; i++) interleaved[i] = 0;
    }

    private void DrainCommands()
    {
        uint head = _head;
        uint tail = Volatile.Read(ref _tail);
        while (head != tail)
        {
            ref Command c = ref _ring[(int)(head % (uint)_ring.Length)];
            switch (c.Kind)
            {
                case CommandKind.Play: StartVoice(in c); break;
                case CommandKind.Stop: StopVoice(c.Handle); break;
                case CommandKind.BusVolume: _busVolume[(int)c.Bus] = Math.Max(0f, c.Volume); break;
                case CommandKind.SetVoice: RampVoice(in c); break;
            }
            c.Clip = null;
            head++;
        }
        Volatile.Write(ref _head, head);
    }

    private void StartVoice(in Command c)
    {
        int index = c.Handle & 0xFF;
        AudioClip clip = c.Clip!;
        PanGains(c.Volume, c.Pan, clip.Channels, out float gl, out float gr);
        float pitch = c.Pitch > 0.01f ? c.Pitch : 0.01f;
        _voices[index] = new Voice
        {
            Clip = clip,
            Handle = c.Handle,
            Position = 0.0,
            Step = (double)clip.SampleRate / _format.SampleRate * pitch,
            GainL = gl,
            GainR = gr,
            TargetL = gl,
            TargetR = gr,
            Bus = c.Bus,
            Loop = c.Loop,
        };
    }

    private static void PanGains(float volume, float pan, int clipChannels, out float left, out float right)
    {
        double angle = (pan + 1.0) * (Math.PI / 4.0);
        float gain = Math.Max(0f, volume) * (clipChannels == 2 ? 1.41421356f : 1f);
        left = (float)Math.Cos(angle) * gain;
        right = (float)Math.Sin(angle) * gain;
    }

    private void RampVoice(in Command c)
    {
        int index = c.Handle & 0xFF;
        if (index >= _voices.Length) return;
        ref Voice v = ref _voices[index];
        if (v.Clip == null || v.Handle != c.Handle) return;
        PanGains(c.Volume, c.Pan, v.Clip.Channels, out v.TargetL, out v.TargetR);
        v.RampFrames = _blockFrames;
    }

    private void StopVoice(int handle)
    {
        int index = handle & 0xFF;
        if (index >= _voices.Length) return;
        ref Voice v = ref _voices[index];
        if (v.Clip != null && v.Handle == handle) EndVoice(index);
    }

    private void EndVoice(int index)
    {
        ref Voice v = ref _voices[index];
        int handle = v.Handle;
        v.Clip = null;
        Interlocked.CompareExchange(ref _busyGen[index], 0, handle);
    }

    private void Mix(int frames)
    {
        int ch = _outChannels;
        Array.Clear(_accum, 0, frames * ch);
        float master = _busVolume[(int)AudioBus.Master];
        for (int vi = 0; vi < _voices.Length; vi++)
        {
            if (_voices[vi].Clip == null) continue;
            try
            {
                MixVoice(vi, frames, master);
            }
            catch (Exception)
            {
                // A failing voice ends instead of throwing on every Render.
                EndVoice(vi);
            }
        }
    }

    private void MixVoice(int vi, int frames, float master)
    {
        int ch = _outChannels;
        {
            ref Voice v = ref _voices[vi];
            AudioClip clip = v.Clip!;

            short[] s = clip.Samples;
            int count = clip.FrameCount;
            int clipCh = clip.Channels;
            float scale = master * (v.Bus == AudioBus.Master ? 1f : _busVolume[(int)v.Bus]) * (1f / 32768f);
            float gl = v.GainL * scale;
            float gr = v.GainR * scale;
            int ramp = Math.Min(v.RampFrames, frames);
            float rampL = 0f;
            float rampR = 0f;
            if (ramp > 0)
            {
                rampL = (v.TargetL - v.GainL) / v.RampFrames;
                rampR = (v.TargetR - v.GainR) / v.RampFrames;
            }
            float stepL = rampL * scale;
            float stepR = rampR * scale;
            double pos = v.Position;
            double step = v.Step;
            bool ended = false;

            for (int f = 0; f < frames; f++)
            {
                if (pos >= count)
                {
                    if (v.Loop) pos -= count * Math.Floor(pos / count);
                    else { ended = true; break; }
                }
                int i0 = (int)pos;
                float frac = (float)(pos - i0);
                int i1 = i0 + 1;
                if (i1 >= count) i1 = v.Loop ? 0 : count - 1;

                float l, r;
                if (clipCh == 1)
                {
                    float m = s[i0] + (s[i1] - s[i0]) * frac;
                    l = m; r = m;
                }
                else
                {
                    l = s[i0 * 2] + (s[i1 * 2] - s[i0 * 2]) * frac;
                    r = s[i0 * 2 + 1] + (s[i1 * 2 + 1] - s[i0 * 2 + 1]) * frac;
                }

                if (f < ramp)
                {
                    gl += stepL;
                    gr += stepR;
                }

                if (ch == 2)
                {
                    _accum[f * 2] += l * gl;
                    _accum[f * 2 + 1] += r * gr;
                }
                else
                {
                    _accum[f] += (l * gl + r * gr) * 0.70710678f;
                }
                pos += step;
            }

            v.Position = pos;
            if (ramp > 0)
            {
                v.RampFrames -= ramp;
                v.GainL = v.RampFrames == 0 ? v.TargetL : v.GainL + rampL * ramp;
                v.GainR = v.RampFrames == 0 ? v.TargetR : v.GainR + rampR * ramp;
            }
            if (ended || (!v.Loop && pos >= count)) EndVoice(vi);
        }
    }
}

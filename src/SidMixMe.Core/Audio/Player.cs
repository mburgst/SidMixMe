using SidMixMe.Interop;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

/// <summary>
/// Plays the mix, or a single tune from the browser. One thread owns the device and
/// computes the sound a little ahead; everything else only leaves it a request.
/// </summary>
public sealed unsafe class Player : IDisposable
{
    public const int SampleRate = 44100;
    /// <summary>How long the device is kept after the last sound.</summary>
    public const int IdleMilliseconds = 10000;

    private const int StalledMilliseconds = 1000;
    private const int RingFrames = 8192, AheadFrames = 5000, ChunkFrames = 512;

    private abstract record Request;
    private sealed record PlayMix(double From, PlaybackLoop? Loop = null) : Request;
    private sealed record PlayTune(byte[] Sid, int Song, C64Roms Roms, ChipSound? Sound) : Request;
    private sealed record StopAll : Request;

    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly MixRenderer _renderer = new(SampleRate);
    private Request? _request;
    private volatile MixPlan _plan = MixPlan.Empty;
    private volatile bool _closing, _playing, _auditioning, _looping;
    private long _heardFrame;
    private float _peak;

    /// <summary>Raised on the audio thread when playing has ended or failed.</summary>
    public event Action<string?>? Stopped;

    public Player()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "SidMixMe audio", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public MixPlan Plan { get => _plan; set => _plan = value; }
    public bool IsPlaying => _playing;
    public bool IsAuditioning => _auditioning;
    public bool IsLooping => _playing && _looping;

    /// <summary>How often the device asked for sound that was not ready, since it was opened.</summary>
    public int Underruns { get; private set; }

    /// <summary>How often the device took no more sound and was opened again.</summary>
    public int Reopened { get; private set; }

    /// <summary>What is heard now, in seconds of the timeline.</summary>
    public double Position => Interlocked.Read(ref _heardFrame) / (double)SampleRate;

    /// <summary>The largest magnitude since the last call.</summary>
    public float TakePeak() => Interlocked.Exchange(ref _peak, 0);

    public void Play(double from) => Ask(new PlayMix(Math.Max(0, from)));
    public void PlayLoop(double from, double to)
    {
        if (!double.IsFinite(from) || !double.IsFinite(to) || from < 0 || to - from < 0.05 || to > long.MaxValue / SampleRate)
            throw new ArgumentOutOfRangeException(nameof(to));
        Ask(new PlayMix(from, new PlaybackLoop((long)(from * SampleRate), (long)(to * SampleRate))));
    }
    public void Audition(byte[] sid, int song, C64Roms roms, ChipSound? sound = null) => Ask(new PlayTune(sid, song, roms, sound?.Reduced));
    public void Stop() => Ask(new StopAll());

    private void Ask(Request request)
    {
        Interlocked.Exchange(ref _request, request);
        _wake.Set();
    }

    private void Run()
    {
        nint audio = 0, tune = 0;
        long next = 0;
        PlaybackLoop? loop = null;
        int lastQueued = -1;
        long movedAt = 0;
        var stereo = new float[ChunkFrames * 2];
        var mono = new short[ChunkFrames];
        while (!_closing)
        {
            try
            {
                if (Interlocked.Exchange(ref _request, null) is { } request)
                {
                    if (audio != 0)
                        SidMixNative.sidmix_audio_stop(audio);
                    CloseTune();
                    (_playing, _auditioning) = (false, false);
                    if (request is StopAll)
                    {
                        Stopped?.Invoke(null);
                        continue;
                    }

                    if (audio == 0 && (audio = SidMixNative.sidmix_audio_open(SampleRate, RingFrames)) == 0)
                        throw new InvalidOperationException("No audio device can be opened.");
                    if (request is PlayTune play)
                    {
                        NativeSound sound = new(play.Sound ?? ChipSound.Default);
                        fixed (byte* data = play.Sid, kernal = play.Roms.Kernal, basic = play.Roms.Basic, chargen = play.Roms.Chargen)
                            tune = SidMixNative.sidmix_preview_open(data, play.Sid.Length, play.Song, SampleRate, kernal, basic, chargen,
                                play.Sound is null ? null : &sound, (int)(play.Sound?.Chip ?? 0) - 1);
                        if (tune == 0)
                            throw new InvalidDataException(SidMixNative.LastError);
                        _auditioning = true;
                    }
                    else
                    {
                        var mix = (PlayMix)request;
                        loop = mix.Loop;
                        _looping = loop.HasValue;
                        next = (long)(mix.From * SampleRate);
                        Interlocked.Exchange(ref _heardFrame, next);
                        _playing = true;
                    }
                    Fill();
                    (lastQueued, movedAt) = (-1, Environment.TickCount64);
                    if (SidMixNative.sidmix_audio_start(audio) != 0)
                    {
                        // The device is gone, a headset for example. Open the next one once.
                        SidMixNative.sidmix_audio_close(audio);
                        audio = SidMixNative.sidmix_audio_open(SampleRate, RingFrames);
                        if (audio == 0 || SidMixNative.sidmix_audio_start(audio) != 0)
                            throw new InvalidOperationException("The audio device does not start.");
                    }
                }

                if (!_playing && !_auditioning)
                {
                    // The device runs on in silence, so that the next start is quick.
                    if (audio == 0)
                        _wake.WaitOne();
                    else if (!_wake.WaitOne(IdleMilliseconds))
                    {
                        SidMixNative.sidmix_audio_close(audio);
                        audio = 0;
                    }
                    continue;
                }

                // Before filling up: the ring is as full as last time when nothing was taken.
                int left = SidMixNative.sidmix_audio_queued(audio);
                if (left != lastQueued)
                    movedAt = Environment.TickCount64;
                else if (Environment.TickCount64 - movedAt > StalledMilliseconds)
                {
                    // Sound servers can stop taking sound without a word; WSL's does.
                    next -= left;
                    SidMixNative.sidmix_audio_close(audio);
                    Reopened++;
                    audio = SidMixNative.sidmix_audio_open(SampleRate, RingFrames);
                    if (audio == 0)
                        throw new InvalidOperationException("The audio device is gone.");
                    Fill();
                    if (SidMixNative.sidmix_audio_start(audio) != 0)
                        throw new InvalidOperationException("The audio device does not start.");
                    movedAt = Environment.TickCount64;
                }

                Fill();
                lastQueued = SidMixNative.sidmix_audio_queued(audio);
                Underruns = SidMixNative.sidmix_audio_underruns(audio);
                int queued = SidMixNative.sidmix_audio_queued(audio);
                if (_playing)
                {
                    long heard = loop?.At(next - queued) ?? next - queued;
                    Interlocked.Exchange(ref _heardFrame, heard);
                    if (heard >= _plan.Length * SampleRate)
                    {
                        SidMixNative.sidmix_audio_stop(audio);
                        _playing = false;
                        Stopped?.Invoke(null);
                    }
                }
                _wake.WaitOne(8);
            }
            catch (Exception e)
            {
                if (audio != 0)
                    SidMixNative.sidmix_audio_stop(audio);
                (_playing, _auditioning) = (false, false);
                Stopped?.Invoke(e.Message);
            }
        }
        CloseTune();
        if (audio != 0)
            SidMixNative.sidmix_audio_close(audio);

        void Fill()
        {
            while (SidMixNative.sidmix_audio_queued(audio) < AheadFrames && Volatile.Read(ref _request) is null && !_closing)
            {
                if (tune != 0)
                {
                    fixed (short* output = mono)
                    {
                        if (SidMixNative.sidmix_preview_read(tune, output, ChunkFrames) < ChunkFrames)
                            throw new InvalidDataException(SidMixNative.LastError);
                    }
                    for (int i = 0; i < ChunkFrames; i++)
                        stereo[i * 2] = stereo[i * 2 + 1] = mono[i] / 32768f;
                }
                else
                {
                    if (loop is { } range)
                        range.Render(_renderer, _plan, next, stereo);
                    else
                        _renderer.Render(_plan, next, stereo);
                    next += ChunkFrames;
                }

                float peak = 0;
                foreach (float value in stereo)
                    peak = Math.Max(peak, Math.Abs(value));
                if (peak > _peak)
                    Interlocked.Exchange(ref _peak, peak);
                fixed (float* input = stereo)
                    SidMixNative.sidmix_audio_write(audio, input, ChunkFrames);
            }
        }

        void CloseTune()
        {
            if (tune != 0)
                SidMixNative.sidmix_preview_close(tune);
            tune = 0;
        }
    }

    public void Dispose()
    {
        _closing = true;
        _wake.Set();
        _thread.Join(3000);
    }

}

/// <summary>Keep the device clock monotonic, wrapping only when reading the mix or showing the playhead.</summary>
internal readonly record struct PlaybackLoop(long Start, long End)
{
    public long At(long frame) => Start + (frame - Start) % (End - Start);

    public void Render(MixRenderer renderer, MixPlan plan, long frame, Span<float> stereo)
    {
        if (stereo.Length % 2 != 0 || End <= Start || frame < Start)
            throw new ArgumentException("Expected whole stereo frames inside a valid loop.");
        const int fade = Player.SampleRate / 250;
        while (!stereo.IsEmpty)
        {
            long at = At(frame);
            int count = (int)Math.Min(End - at, stereo.Length / 2);
            renderer.Render(plan, at, stereo[..(count * 2)]);
            // These are arbitrary points in the music. Soften both sides of the jump.
            if (at < Start + fade || at + count > End - fade)
                for (int i = 0; i < count; i++)
                {
                    float gain = Math.Min(fade, Math.Min(at + i - Start, End - at - i - 1)) / (float)fade;
                    stereo[2 * i] *= gain;
                    stereo[2 * i + 1] *= gain;
                }
            frame += count;
            stereo = stereo[(count * 2)..];
        }
    }
}

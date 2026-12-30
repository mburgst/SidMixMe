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
    private const int ChunkFrames = 512;
    public const int DefaultBufferMilliseconds = 100;
    public static IReadOnlyList<int> BufferSizes { get; } = Array.AsReadOnly<int>([50, 100, 150, 250, 500]);
    internal static int RingFrames => SampleRate * BufferSizes[^1] / 1000 + ChunkFrames;

    private abstract record Request;
    private sealed record PlayMix(double From, PlaybackLoop? Loop = null, PreviewPass? Preview = null, BeatClick? Click = null) : Request;
    private sealed record PlayTune(byte[] Sid, int Song, C64Roms Roms, ChipSound? Sound) : Request;
    private sealed record StopAll : Request;

    private readonly Thread _thread;
    private readonly IAudioDevice _device;
    private readonly Func<long> _milliseconds;
    // A separate cue player owns its own device, queue and sample clock. It
    // may never fall back to the main output, even during a reconnect.
    private readonly Player? _program;
    private volatile float _monitorGain = 1;
    private volatile string _deviceId = "";
    private volatile int _bufferMilliseconds = DefaultBufferMilliseconds;
    private volatile IReadOnlyList<AudioEndpoint>? _devices;
    private int _scanning;
    private volatile bool _waiting;
    private volatile int _underruns, _reopened;
    private readonly AutoResetEvent _wake = new(false);
    private readonly PlaybackBuffer _buffer = new(ChunkFrames);
    private Request? _request;
    private volatile MixPlan _plan = MixPlan.Empty;
    private volatile bool _closing, _playing, _auditioning, _looping;
    private long _heardFrame;
    private float _peak;

    /// <summary>Raised on the audio thread when playing has ended or failed.</summary>
    public event Action<string?>? Stopped;

    public Player() : this(new AudioDevice()) { }

    internal Player(IAudioDevice device, Player? program = null, Func<long>? milliseconds = null)
    {
        _device = device;
        _milliseconds = milliseconds ?? (() => Environment.TickCount64);
        _program = program;
        _thread = new Thread(Run) { IsBackground = true, Name = program is null ? "SidMixMe audio" : "SidMixMe headphones", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    internal Player CreateMonitor() => new(new AudioDevice(), this);
    internal float MonitorGain
    {
        get => _monitorGain;
        set => _monitorGain = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    }

    internal static string? MonitorProblem(string program, string cue, IReadOnlyList<AudioEndpoint> devices)
    {
        if (cue.Length == 0 || !devices.Any(d => d.Id == cue))
            return "Headphones unavailable. Reconnect and start the preview again.";
        if (program.Length == 0) program = devices.FirstOrDefault(d => d.IsDefault)?.Id ?? "";
        return program.Length == 0 || program == cue
            ? "Choose different devices for the mix and headphones." : null;
    }

    public MixPlan Plan { get => _plan; set => _plan = value; }
    public bool IsPlaying => _playing;
    public bool IsAuditioning => _auditioning;
    public bool IsLooping => _playing && _looping;

    /// <summary>How often the device asked for sound that was not ready, across all devices.</summary>
    public int Underruns => _underruns;

    /// <summary>Successful reconnects, including changes of output during playback.</summary>
    public int Reopened => _reopened;
    public bool WaitingForOutput => _waiting;
    public int BufferMilliseconds => _bufferMilliseconds;
    public IReadOnlyList<AudioEndpoint>? Devices => _devices;

    /// <summary>An empty ID follows the system default. An explicit device is
    /// never silently replaced by speakers when it is unplugged.</summary>
    public void ConfigureOutput(string deviceId, int bufferMilliseconds)
    {
        if (!BufferSizes.Contains(bufferMilliseconds))
            throw new ArgumentOutOfRangeException(nameof(bufferMilliseconds));
        _bufferMilliseconds = bufferMilliseconds;
        _deviceId = deviceId;
        _wake.Set();
    }

    public void RefreshDevices()
    {
        if (_closing || Interlocked.Exchange(ref _scanning, 1) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                var list = _device.Enumerate();
                if (_devices is null || !_devices.SequenceEqual(list))
                {
                    _devices = Array.AsReadOnly(list);
                    _wake.Set();
                }
            }
            finally { Volatile.Write(ref _scanning, 0); }
        });
    }

    /// <summary>What is heard now, in seconds of the timeline.</summary>
    public double Position => Interlocked.Read(ref _heardFrame) / (double)SampleRate;

    /// <summary>The largest magnitude since the last call.</summary>
    public float TakePeak() => Interlocked.Exchange(ref _peak, 0);

    public void Play(double from) => Ask(new PlayMix(Math.Max(0, from)));
    public void PlayLoop(double from, double to, MixPlan? plan = null, BeatClick? click = null)
    {
        if (!double.IsFinite(from) || !double.IsFinite(to) || from < 0 || to - from < 0.05 || to > long.MaxValue / SampleRate)
            throw new ArgumentOutOfRangeException(nameof(to));
        var loop = new PlaybackLoop((long)(from * SampleRate), (long)(to * SampleRate));
        Ask(new PlayMix(from, loop, plan is null ? null : new PreviewPass(loop, plan, click), click));
    }

    // Updating rendered stems or faders doesn't flush the output ring or start
    // another loop. A handle cannot affect a different preview or the main plan.
    internal sealed class PreviewPass(PlaybackLoop range, MixPlan plan, BeatClick? click)
    {
        internal PlaybackLoop Range { get; } = range;
        internal volatile MixPlan Plan = plan;
        internal volatile BeatClick? Click = click;
        internal volatile bool Wrapped;
        internal volatile string? Error;
    }

    internal PreviewPass Preview(PreviewPass? pass, double from, double to, MixPlan plan, BeatClick? click)
    {
        var range = new PlaybackLoop((long)(from * SampleRate), (long)(to * SampleRate));
        if (from < 0 || range.End <= range.Start) throw new ArgumentOutOfRangeException(nameof(to));
        if (pass is not null && pass.Range == range)
        {
            pass.Click = click;
            pass.Plan = plan;
            return pass;
        }
        var next = new PreviewPass(range, plan, click);
        Ask(new PlayMix(from, range, next));
        return next;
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
        using var audio = _device;
        nint tune = 0;
        long next = 0;
        PlaybackLoop? loop = null;
        PreviewPass? preview = null;
        BeatClick? click = null;
        long lastHeard = -1, movedAt = 0, scanAt = 0, idleAt = 0;
        bool attached = false, start = false, reconnect = false;
        string id = _deviceId;
        var known = Devices;
        string? checkedProgram = null, checkedCue = null;
        var stereo = new float[ChunkFrames * 2];
        var mono = new short[ChunkFrames];
        while (!_closing)
        {
            try
            {
                if (Interlocked.Exchange(ref _request, null) is { } request)
                {
                    // Stop atomically freezes consumption and reports the exact
                    // unplayed tail. A refreshed A/B preview can keep its place.
                    int discarded = audio.Stop();
                    _buffer.Reset(seek: _playing);
                    long resume = preview is not null && _playing && loop is { } previous
                        ? previous.At(next - discarded) : -1;
                    CloseTune();
                    preview = null;
                    (_playing, _auditioning, _waiting, reconnect) = (false, false, false, false);
                    Interlocked.Exchange(ref _peak, 0);
                    if (request is StopAll)
                    {
                        idleAt = _milliseconds();
                        Stopped?.Invoke(null);
                        continue;
                    }

                    if (request is PlayTune play)
                    {
                        NativeSound sound = new(play.Sound ?? ChipSound.Default);
                        fixed (byte* data = play.Sid, kernal = play.Roms.Kernal, basic = play.Roms.Basic, chargen = play.Roms.Chargen)
                            tune = SidMixNative.sidmix_preview_open(data, play.Sid.Length, play.Song, SampleRate, kernal, basic, chargen,
                                play.Sound is null ? null : &sound, (int)(play.Sound?.Chip ?? 0) - 1);
                        if (tune == 0)
                            throw new InvalidDataException(SidMixNative.LastError);
                        next = 0;
                        _auditioning = true;
                    }
                    else
                    {
                        var mix = (PlayMix)request;
                        loop = mix.Loop;
                        preview = mix.Preview;
                        click = mix.Click;
                        _looping = loop.HasValue;
                        next = (long)(mix.From * SampleRate);
                        if (preview is not null && loop is { } range && resume >= range.Start && resume < range.End)
                            next = resume;
                        Interlocked.Exchange(ref _heardFrame, next);
                        _playing = true;
                    }
                    start = true;
                }

                if (!_playing && !_auditioning)
                {
                    // The device runs on in silence, so that the next start is quick.
                    if (!attached)
                        _wake.WaitOne();
                    else if (id != _deviceId || !_wake.WaitOne((int)Math.Max(0, idleAt + IdleMilliseconds - _milliseconds())))
                    {
                        audio.Disconnect();
                        attached = false;
                    }
                    continue;
                }

                long now = _milliseconds();
                if (now >= scanAt)
                {
                    RefreshDevices();
                    scanAt = now + (_program is null ? 2000 : 500);
                }

                var devices = Devices;
                if (_program is not null)
                {
                    // Fail closed on missing hardware, a vanished default or
                    // a main output change. Never retry a private preview.
                    string program = _program._deviceId, cue = _deviceId;
                    if (start || known != devices || checkedProgram != program || checkedCue != cue)
                    {
                        if (MonitorProblem(program, cue, start ? audio.Enumerate() : devices ?? []) is { } problem)
                            throw new InvalidOperationException(problem);
                        checkedProgram = program;
                        checkedCue = cue;
                    }
                }
                bool changed = known != devices && known is not null && devices is not null &&
                    (id.Length == 0
                        ? known.FirstOrDefault(d => d.IsDefault)?.Id != devices.FirstOrDefault(d => d.IsDefault)?.Id
                        : known.Any(d => d.Id == id) && !devices.Any(d => d.Id == id));
                known = devices;
                // Compare the consumer clock, even when a callback ran during Fill.
                // Preview emulation cannot seek backwards. Keep the queue itself
                // across every reconnect, including a failure on the first Start.
                long heard = next - audio.Queued;
                if (heard != lastHeard)
                    (lastHeard, movedAt) = (heard, now);
                string requested = _deviceId;
                if (attached && (id != requested || changed || (!start && now - movedAt > StalledMilliseconds)))
                {
                    audio.Disconnect();
                    attached = false;
                    if (_program is not null && !start)
                        throw new InvalidOperationException("Headphone output interrupted. Start the preview again.");
                    start = reconnect = true;
                }
                id = requested;
                Fill();
                if (_closing || Volatile.Read(ref _request) is not null) continue;
                if (start)
                {
                    if (!audio.Start(id))
                    {
                        attached = false;
                        if (_program is not null)
                            throw new InvalidOperationException("Cannot open the headphone output. Check Audio and cache.");
                        reconnect = _waiting = true;
                        if (_playing) UpdatePosition();
                        _wake.WaitOne(1000);
                        continue;
                    }
                    if (reconnect) _reopened++;
                    attached = true;
                    start = reconnect = _waiting = false;
                    movedAt = _milliseconds();
                }
                _underruns = audio.Underruns;
                if (_playing)
                {
                    if (UpdatePosition() >= (preview?.Plan ?? _plan).Length * SampleRate)
                    {
                        audio.Stop();
                        preview = null;
                        _buffer.Reset(false);
                        _playing = false;
                        idleAt = _milliseconds();
                        Stopped?.Invoke(null);
                    }
                }
                _wake.WaitOne(8);
            }
            catch (Exception e)
            {
                audio.Stop();
                if (_program is not null)
                {
                    audio.Disconnect();
                    attached = false;
                }
                if (preview is not null) preview.Error = e.Message;
                preview = null;
                _buffer.Reset(false);
                CloseTune();
                idleAt = _milliseconds();
                (_playing, _auditioning, _waiting) = (false, false, false);
                Stopped?.Invoke(e.Message);
            }
        }
        CloseTune();

        long UpdatePosition()
        {
            long frame = next - audio.Queued;
            long at = loop?.At(frame) ?? frame;
            if (preview is not null && frame >= preview.Range.End) preview.Wrapped = true;
            Interlocked.Exchange(ref _heardFrame, at);
            return at;
        }

        void Fill()
        {
            int ahead = SampleRate * _bufferMilliseconds / 1000;
            while (audio.Queued < ahead && Volatile.Read(ref _request) is null && !_closing)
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
                    _buffer.Fill(preview?.Plan ?? _plan, loop, next, stereo);
                    if (loop is { } range)
                        (preview is null ? click : preview.Click)?.Add(range, next, stereo);
                }

                float gain = _monitorGain;
                if (gain != 1)
                    for (int i = 0; i < stereo.Length; ++i) stereo[i] *= gain;
                audio.Write(stereo);
                next += ChunkFrames;
                float peak = 0;
                foreach (float value in stereo)
                    peak = Math.Max(peak, Math.Abs(value));
                if (peak > _peak)
                    Interlocked.Exchange(ref _peak, peak);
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

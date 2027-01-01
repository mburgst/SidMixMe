using System.Diagnostics;
using System.Runtime.CompilerServices;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

/// <summary>
/// Plays the mix, or a single tune from the browser. One thread owns the device and
/// computes the sound a little ahead; everything else only leaves it a request.
/// </summary>
public sealed class Player : IDisposable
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
    private volatile OutputBuffer _output = new("", DefaultBufferMilliseconds);
    private string DeviceId => _output.Device;
    private volatile IReadOnlyList<AudioEndpoint>? _devices;
    private readonly AutoResetEvent _scanWake = new(false);
    private volatile bool _waiting;
    private volatile int _underruns, _reopened;
    internal PlaybackEvents Events { get; } = new();
    internal RenderBudget? Budget { get; set; }
    internal int Pressure => _playing || _auditioning ? Events.Pressure(_milliseconds()) : 0;
    private readonly AutoResetEvent _wake = new(false);
    private readonly PlaybackBuffer _buffer = new(ChunkFrames);
    private Request? _request;
    private volatile MixPlan _plan = MixPlan.Empty;
    private volatile bool _closing, _playing, _auditioning, _looping;
    private readonly PlaybackClock[] _clocks = new PlaybackClock[2];
    private int _clockVersion;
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

    /// <summary>Hold the warning across UI polls and allow time for the queue to recover.</summary>
    public bool BufferLow => Pressure != 0;

    /// <summary>Successful reconnects, including changes of output during playback.</summary>
    public int Reopened => _reopened;
    private volatile int _deviceChanges;
    public int DeviceChanges => _deviceChanges;
    public bool WaitingForOutput => _waiting;
    public int BufferMilliseconds => _output.Target;
    public bool AutomaticBuffer => _output.Automatic;
    public IReadOnlyList<AudioEndpoint>? Devices => _devices;

    /// <summary>An empty ID follows the system default. An explicit device is
    /// never silently replaced by speakers when it is unplugged.</summary>
    public void ConfigureOutput(string deviceId, int bufferMilliseconds) =>
        ConfigureOutput(deviceId, bufferMilliseconds, null);

    internal void ConfigureOutput(string deviceId, int bufferMilliseconds,
        System.Collections.Concurrent.ConcurrentDictionary<string, int>? learned)
    {
        _output = new OutputBuffer(deviceId, bufferMilliseconds, learned);
        _wake.Set();
    }

    public void RefreshDevices()
    {
        if (!_closing) _scanWake.Set();
    }

    // Only signal from the producer. Keep thread-pool scheduling and native
    // discovery out of the refill path. Requests during a scan coalesce.
    private void ScanDevices()
    {
        AudioEndpoint[]? previous = null;
        while (true)
        {
            _scanWake.WaitOne();
            if (_closing) return;
            AudioEndpoint[] list;
            try { list = _device.Enumerate(); }
            catch (Exception)
            {
                // A failed probe must not terminate the worker. A private
                // cue cannot safely continue without a verified route.
                if (_program is null) continue;
                list = [];
            }
            if (_closing) return;
            // A cue may have passed a synchronous start check since the
            // last empty scan. Publish each failure as a fresh observation.
            if (previous is null || (_program is not null && list.Length == 0) ||
                !previous.AsSpan().SequenceEqual(list))
            {
                previous = list;
                _devices = new System.Collections.ObjectModel.ReadOnlyCollection<AudioEndpoint>(list);
                _wake.Set();
            }
        }
    }

    /// <summary>What is heard now, in seconds of the timeline.</summary>
    public double Position => Clock.Frame / (double)SampleRate;

    // Publish a single observation of the consumer. UI scheduling must not
    // change the interval represented by a pair of frame counts.
    internal readonly record struct PlaybackClock(long Started, long FirstFrame, long At, long Frame);
    // One writer fills the inactive slot before publishing its version.
    // A suspended reader can never hold up a refill. If the writer reused
    // a slot while it was being copied, retry the whole observation.
    private void PublishClock(PlaybackClock clock)
    {
        int version = unchecked(_clockVersion + 1);
        _clocks[version & 1] = clock;
        Interlocked.Exchange(ref _clockVersion, version);
    }

    internal PlaybackClock Clock
    {
        get
        {
            while (true)
            {
                int version = Volatile.Read(ref _clockVersion);
                var clock = _clocks[version & 1];
                Interlocked.MemoryBarrier();
                if (version == Volatile.Read(ref _clockVersion)) return clock;
            }
        }
    }

    /// <summary>The largest magnitude since the last call.</summary>
    public float TakePeak() => Interlocked.Exchange(ref _peak, 0);

    public void Play(double from) => Ask(new PlayMix(Math.Max(0, from)));
    public void PlayLoop(double from, double to, MixPlan? plan = null, BeatClick? click = null)
    {
        if (!double.IsFinite(from) || !double.IsFinite(to) || from < 0 || to - from < 0.05 || to > long.MaxValue / SampleRate)
            throw new ArgumentOutOfRangeException(nameof(to));
        var loop = new PlaybackLoop((long)(from * SampleRate), (long)(to * SampleRate));
        Ask(new PlayMix(from, loop, plan is null ? null : new PreviewPass(new(new(loop, plan, click, null))), click));
    }

    // Updating rendered stems or faders doesn't flush the output ring or start
    // another loop. A handle cannot affect a different preview or the main plan.
    internal sealed record PreviewSlice(PlaybackLoop Range, MixPlan Plan, BeatClick? Click, ComparePoint? Cue, object? Tag = null,
        float[]? Captured = null);
    internal sealed record PreviewProgram(PreviewSlice First, PreviewSlice? Second = null, int Bars = 0);
    internal sealed class PreviewPass(PreviewProgram program)
    {
        // Publish the range, clock and plan together for the next audio block.
        internal volatile PreviewProgram Current = program;
        internal volatile object? Audible;
        internal long Written;
        internal volatile bool Wrapped;
        internal volatile bool Mono;
        internal volatile string? Error;
    }

    internal PreviewPass Preview(PreviewPass? pass, double from, double to, MixPlan plan, BeatClick? click, ComparePoint? cue = null)
    {
        var range = new PlaybackLoop((long)(from * SampleRate), (long)(to * SampleRate));
        return Preview(pass, new(new(range, plan, click, cue)));
    }

    internal PreviewPass Preview(PreviewPass? pass, PreviewProgram program, bool mono = false)
    {
        var first = program.First;
        static bool Valid(PlaybackLoop r) => r.Start >= 0 && r.End > r.Start;
        if (!Valid(first.Range) || (program.Second is { } other &&
            (!Valid(other.Range) || first.Cue is not { BeatFrames: > 0 } || other.Cue is not { BeatFrames: > 0 }
             || program.Bars is not (2 or 4 or 8 or 16 or 32))))
            throw new ArgumentOutOfRangeException(nameof(program));
        if (pass is not null && (pass.Current.First.Range == first.Range || first.Cue.HasValue && pass.Current.First.Cue.HasValue))
        {
            pass.Current = program;
            pass.Mono = mono;
            return pass;
        }
        var next = new PreviewPass(program) { Mono = mono };
        Ask(new PlayMix(first.Range.Start / (double)SampleRate, first.Range, next));
        return next;
    }
    public void Audition(byte[] sid, int song, C64Roms roms, ChipSound? sound = null) => Ask(new PlayTune(sid, song, roms, sound?.Reduced));
    public void Stop() => Ask(new StopAll());

    private void Ask(Request request)
    {
        Interlocked.Exchange(ref _request, request);
        _wake.Set();
    }

    // Compile the long-lived loop before starting the device. Synchronous
    // on-stack replacement during playback can exhaust a 100 ms queue.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Run()
    {
        using var audio = _device;
        var scanner = new Thread(ScanDevices) { IsBackground = true, Name = "SidMixMe devices" };
        scanner.Start();
        PlaybackClock clock = default;
        SidPreview? tune = null;
        long next = 0;
        PlaybackLoop? loop = null;
        PreviewPass? preview = null;
        PreviewSlice? active = null;
        PreviewProgram? playing = null;
        long boundary = long.MaxValue;
        bool second = false;
        long offset = 0;
        // A switch changes the writer immediately. The reader can still be
        // several switches behind it, including across output reconnects.
        var outgoingClocks = new Queue<(long Until, PlaybackLoop Range, long Offset, object? Tag)>(RingFrames / ChunkFrames + 4);
        BeatClick? click = null;
        long lastHeard = -1, movedAt = 0, scanAt = 0, idleAt = 0;
        bool attached = false, start = false, reconnect = false;
        var buffer = _output;
        string id = buffer.Device;
        string? lastOutput = null;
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
                    long resume = preview is not null && _playing ? PositionAt(next - discarded) : -1;
                    outgoingClocks.Clear();
                    active = null;
                    playing = null;
                    second = false;
                    boundary = long.MaxValue;
                    offset = 0;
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
                        tune = new SidPreview(play.Sid, play.Song, SampleRate, play.Roms, play.Sound);
                        next = 0;
                        _auditioning = true;
                    }
                    else
                    {
                        var mix = (PlayMix)request;
                        loop = mix.Loop;
                        preview = mix.Preview;
                        active = preview?.Current.First;
                        if (active is not null) loop = active.Range;
                        click = mix.Click;
                        _looping = loop.HasValue;
                        next = (long)(mix.From * SampleRate);
                        if (active is not null) next = active.Range.Start;
                        if (preview is not null && loop is { } range && resume >= range.Start && resume < range.End)
                            next = resume;
                        long started = Stopwatch.GetTimestamp();
                        clock = new(started, next, started, next);
                        PublishClock(clock);
                        _playing = true;
                    }
                    start = true;
                }

                if (!_playing && !_auditioning)
                {
                    // The device runs on in silence, so that the next start is quick.
                    if (!attached)
                        _wake.WaitOne();
                    else if (id != DeviceId || !_wake.WaitOne((int)Math.Max(0, idleAt + IdleMilliseconds - _milliseconds())))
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
                buffer = _output;
                if (_program is not null)
                {
                    // Fail closed on missing hardware, a vanished default or
                    // a main output change. Never retry a private preview.
                    string program = _program.DeviceId, cue = buffer.Device;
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
                if (attached && !start && lastOutput == null && id.Length == 0)
                    lastOutput = devices?.FirstOrDefault(d => d.IsDefault)?.Id;
                known = devices;
                // Compare the consumer clock, even when a callback ran during Fill.
                // Preview emulation cannot seek backwards. Keep the queue itself
                // across every reconnect, including a failure on the first Start.
                int queued = audio.Queued;
                long heard = next - queued;
                bool low = !start && queued < SampleRate * buffer.Target / (buffer.Automatic ? 2000 : 4000);
                if (!start) Events.Observe(queued, buffer.Target, now);
                if (heard != lastHeard)
                    (lastHeard, movedAt) = (heard, now);
                string requested = buffer.Device;
                if (attached && (id != requested || changed || (!start && now - movedAt > StalledMilliseconds)))
                {
                    audio.Disconnect();
                    attached = false;
                    if (_program is not null && !start)
                        throw new InvalidOperationException("Headphone output interrupted. Start the preview again.");
                    start = reconnect = true;
                }
                id = requested;
                buffer.Follow(devices, now, start);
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
                    string? actual = id.Length > 0 ? id : devices?.FirstOrDefault(d => d.IsDefault)?.Id;
                    if (actual != null)
                    {
                        if (lastOutput != null && lastOutput != actual) _deviceChanges++;
                        lastOutput = actual;
                    }
                    if (reconnect) _reopened++;
                    attached = true;
                    start = reconnect = _waiting = false;
                    movedAt = _milliseconds();
                    // A device can consume several periods inside Start. Restore
                    // the configured lead before the first polling wait.
                    Fill();
                }
                OutputLoss loss = audio.Loss;
                int missed = Math.Max(0, loss.Count - _underruns);
                if (missed != 0)
                {
                    string name = id.Length == 0 ? lastOutput ?? "" : id;
                    if (devices != null)
                        for (int i = 0; i < devices.Count; i++)
                            if (devices[i].Id == name || name.Length == 0 && devices[i].IsDefault)
                            {
                                name = devices[i].Name;
                                break;
                            }
                    var source = tune != null ? PlaybackSource.Browser :
                        preview != null ? PlaybackSource.Preview : PlaybackSource.Timeline;
                    Events.Record(_milliseconds(), loss, missed, PositionAt(heard), source,
                        name.Length > 0 ? name : "System default", queued, buffer.Target, Budget);
                }
                buffer.Observe(missed, low || BufferLow, now);
                _underruns = loss.Count;
                if (_playing)
                {
                    if (UpdatePosition() >= (active?.Plan ?? _plan).Length * SampleRate && outgoingClocks.Count == 0)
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
        // Release the output and MMCSS even if a driver is slow to return
        // from discovery. Finish the last probe before disposing the device.
        if (attached) audio.Disconnect();
        _scanWake.Set();
        scanner.Join();

        long UpdatePosition()
        {
            long consumed = next - audio.Queued;
            long timestamp = Stopwatch.GetTimestamp();
            long frame = PositionAt(consumed);
            clock = clock with { At = timestamp, Frame = frame };
            PublishClock(clock);
            return frame;
        }

        long PositionAt(long consumed)
        {
            if (loop is not { } range) return consumed;
            long shift = offset;
            object? heard = active?.Tag;
            while (outgoingClocks.TryPeek(out var old))
            {
                if (consumed < old.Until)
                {
                    (range, shift, heard) = (old.Range, old.Offset, old.Tag);
                    break;
                }
                if (preview is not null && old.Until + old.Offset >= old.Range.End) preview.Wrapped = true;
                outgoingClocks.Dequeue();
            }
            long frame = consumed + shift;
            if (preview is not null) preview.Audible = heard;
            if (preview is not null && frame >= range.End) preview.Wrapped = true;
            return range.At(Math.Max(range.Start, frame));
        }

        // Compile the block loops on the initial prefill, before Start.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Fill()
        {
            int ahead = SampleRate * buffer.Target / 1000;
            while (audio.Queued < ahead && Volatile.Read(ref _request) is null && !_closing)
            {
                int frames = ChunkFrames;
                if (tune is not null)
                {
                    tune.Read(mono);
                    for (int i = 0; i < ChunkFrames; i++)
                        stereo[i * 2] = stereo[i * 2 + 1] = mono[i] / 32768f;
                }
                else
                {
                    PlaybackLoop? outgoing = null;
                    long oldFrame = next + offset;
                    if (preview is not null)
                    {
                        var requested = preview.Current;
                        if (!ReferenceEquals(playing, requested))
                        {
                            // A stem or gain refresh shares its layer identity. Preserve
                            // the scheduled bar even when the new plan arrives on B.
                            if (playing?.Second is null || requested.Second is null || requested.First.Tag is null ||
                                !ReferenceEquals(playing.First.Tag, requested.First.Tag) || playing.Bars != requested.Bars)
                            {
                                boundary = long.MaxValue;
                                second = false;
                            }
                            playing = requested;
                        }
                        if (next == boundary)
                        {
                            second = !second;
                            boundary = long.MaxValue;
                        }
                        var slice = second ? playing.Second! : playing.First;
                        if (!ReferenceEquals(active, slice) && active?.Cue is { } a && slice.Cue is { } b &&
                            (active.Range != slice.Range || a != b || !ReferenceEquals(active.Tag, slice.Tag)))
                        {
                            outgoing = active.Range;
                            outgoingClocks.Enqueue((next, active.Range, offset, active.Tag));
                            offset = a.Map(active.Range.At(oldFrame), active.Range, b, slice.Range) - next;
                        }
                        active = slice;
                        loop = slice.Range;
                        if (playing.Second is not null && boundary == long.MaxValue)
                            boundary = next + slice.Cue!.Value.FramesUntil(slice.Range.At(next + offset), slice.Range, playing.Bars);
                        // Split an output block exactly at the scheduled downbeat.
                        // Device latency and UI timer jitter cannot displace it.
                        frames = (int)Math.Min(frames, boundary - next);
                        Interlocked.Add(ref preview.Written, frames);
                    }
                    var block = stereo.AsSpan(0, frames * 2);
                    if (active?.Captured is { } pcm)
                        active.Range.RenderCaptured(pcm, next + offset, block);
                    else
                        _buffer.Fill(active?.Plan ?? _plan, loop, next + offset, block, outgoing, oldFrame);
                    if (loop is { } range)
                        (active is null ? click : active.Click)?.Add(range, next + offset, block);
                }

                float gain = _monitorGain;
                var output = stereo.AsSpan(0, frames * 2);
                if (preview?.Mono == true) FoldMono(output);
                if (gain != 1)
                    for (int i = 0; i < output.Length; ++i) output[i] *= gain;
                audio.Write(output);
                next += frames;
                float peak = 0;
                foreach (float value in output)
                    peak = Math.Max(peak, Math.Abs(value));
                if (peak > _peak)
                    Interlocked.Exchange(ref _peak, peak);
            }
        }

        void CloseTune()
        {
            tune?.Dispose();
            tune = null;
        }
    }

    internal static void FoldMono(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i += 2)
            samples[i] = samples[i + 1] = (samples[i] + samples[i + 1]) * 0.5f;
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

    internal void RenderCaptured(float[] pcm, long frame, Span<float> stereo) =>
        RenderCore(null, null, pcm, frame, stereo);

    public void Render(MixRenderer renderer, MixPlan plan, long frame, Span<float> stereo) =>
        RenderCore(renderer, plan, null, frame, stereo);

    private void RenderCore(MixRenderer? renderer, MixPlan? plan, float[]? pcm, long frame, Span<float> stereo)
    {
        if (stereo.Length % 2 != 0 || End <= Start || frame < Start)
            throw new ArgumentException("Expected whole stereo frames inside a valid loop.");
        const int fade = Player.SampleRate / 250;
        while (!stereo.IsEmpty)
        {
            long at = At(frame);
            int count = (int)Math.Min(End - at, stereo.Length / 2);
            if (pcm == null) renderer!.Render(plan!, at, stereo[..(count * 2)]);
            else pcm.AsSpan((int)(at - Start) * 2, count * 2).CopyTo(stereo);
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

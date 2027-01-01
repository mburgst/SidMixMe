using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Audition a private arrangement. Only prepare clips intersecting the requested loop.</summary>
internal sealed class DraftLoop : IDisposable
{
    internal sealed record Partner(Mix Mix, double From, double To, Clip Incoming, int Bars);

    private sealed class Layer(Mix source, double from, double to, Clip? incoming, BeatClick? click)
    {
        // Only this identity travels through the output queue. Holding the
        // entire layer there would retain a large draft for every fader move.
        public readonly object Id = new();
        public readonly Mix Source = source;
        public readonly Mix Audible = Filter(source, from, to);

        private static Mix Filter(Mix mix, double start, double end)
        {
            bool solo = mix.Clips.Any(c => c.Solo);
            return new() { Gain = mix.Gain,
                Clips = [.. mix.Clips.Where(c => c.Start < end && MixPlan.EndOf(c) > start && !c.Mute && (!solo || c.Solo))] };
        }
        public readonly PlaybackLoop Range = new((long)(from * Player.SampleRate), (long)(to * Player.SampleRate));
        public readonly ComparePoint? Cue = incoming is null ? null : ComparePoint.For(incoming, to);
        public readonly BeatClick? Click = click;
        public StemSet?[] Last = [];
        public CancellationTokenSource? Meter;
        public Player.PreviewSlice? Slice;
    }

    private readonly MixDocument _document;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Layer? _first, _other;
    private int _bars;
    private bool _match;
    private Player.PreviewPass? _pass;
    private bool _mono;
    internal bool Mono
    {
        get => _mono;
        set
        {
            _mono = value;
            if (_pass != null) _pass.Mono = value;
        }
    }
    internal Mix? HeardMix => _pass?.Audible is not { } heard ? null :
        _first is { } primary && primary.Id == heard ? primary.Source :
        _other is { } partner && partner.Id == heard ? partner.Source : null;
    public bool Wrapped => _pass?.Wrapped == true;
    internal bool Ready => _pass is not null;
    public bool Active => _timer.IsEnabled;
    public Action<string>? Status { get; set; }
    internal Action<Mix?>? Heard { get; set; }
    internal bool Alternating => _other != null;

    public DraftLoop(MixDocument document)
    {
        _document = document;
        _timer.Tick += (_, _) => { Refresh(); Heard?.Invoke(HeardMix); };
    }

    public void Start(Mix mix, double from, double to, BeatClick? click = null)
        => Begin(mix, from, to, click, null, false, null);

    public void Compare(Mix mix, double from, double to, Clip incoming, bool match, Partner? other = null)
        => Begin(mix, from, to, null, incoming, match, other);

    private void Begin(Mix mix, double from, double to, BeatClick? click, Clip? incoming, bool match, Partner? other)
    {
        _first?.Meter?.Cancel();
        _other?.Meter?.Cancel();
        _match = match;
        _bars = other?.Bars ?? 0;
        from = Math.Max(0, from);
        to = Math.Min(AutoMix.Duration(mix.Clips), to);
        if (to - from < 0.05) { Stop(); Status?.Invoke("This selection is too short to loop."); return; }
        _first = new(mix, from, to, incoming, click);
        if (_first.Audible.Clips.Count == 0) { Stop(); Status?.Invoke("No audible tune here."); return; }
        _other = null;
        if (other != null && _first.Cue is { BeatFrames: > 0 })
        {
            double lo = Math.Max(0, other.From), hi = Math.Min(AutoMix.Duration(other.Mix.Clips), other.To);
            if (hi - lo >= 0.05) _other = new(other.Mix, lo, hi, other.Incoming, null);
            if (_other?.Cue is not { BeatFrames: > 0 } || _other.Audible.Clips.Count == 0) _other = null;
        }
        _document.Stems.HoldPreview(this, _other == null ? _first.Audible.Clips :
            [.. _first.Audible.Clips, .. _other.Audible.Clips]);
        _document.Stems.Audition(null);
        _document.Stems.Prioritize(from, from, to);
        _timer.Start();
        Refresh();
    }

    private void Refresh()
    {
        if (_first is null) return;
        if (_pass?.Error is { } problem)
        {
            Stop();
            Status?.Invoke(problem);
            return;
        }
        bool changed = Prepare(_first);
        if (_first is null) return;
        if (_other is { } partner) changed |= Prepare(partner);
        if (_first is null) return;
        if (_first.Slice == null)
        {
            if (_first.Cue.HasValue && _pass is not null)
            {
                Status?.Invoke("Preparing comparison · continuing previous loop…");
                return;
            }
            if (_pass is not null || _document.Monitor.IsPlaying || _document.Monitor.IsAuditioning)
                _document.Monitor.Stop();
            _pass = null;
            Status?.Invoke("Preparing preview…");
            return;
        }
        if (!changed) return;
        Publish();
        var range = _first.Range;
        Status?.Invoke(_other != null && _other.Slice == null ? "Preparing second loop…" :
            $"Loop  {TimelineView.Clock(range.Start / (double)Player.SampleRate, true)} – {TimelineView.Clock(range.End / (double)Player.SampleRate, true)}");
    }

    private bool Prepare(Layer layer)
    {
        ClipSound[] sounds = [.. layer.Audible.Clips.Select(_document.Stems.Get)];
        if (sounds.FirstOrDefault(c => c.Error is not null) is { } failed)
        {
            Stop();
            Status?.Invoke(failed.Error!);
            return false;
        }
        if (sounds.Any(c => c.Sound is null) ||
            layer.Last.Length == sounds.Length && sounds.Select((s, i) => s.Sound == layer.Last[i]).All(v => v)) return false;
        layer.Last = [.. sounds.Select(s => s.Sound)];
        int index = 0;
        var plan = MixPlan.Create(layer.Audible, _ => sounds[index++]);
        layer.Slice = new(layer.Range, plan, layer.Click, layer.Cue, layer.Id);
        layer.Meter?.Cancel();
        if (_match && sounds.All(s => s.IsFinal)) _ = MatchLevel(layer, plan, layer.Meter = new());
        return true;
    }

    private void Publish()
    {
        if (_first?.Slice is { } first)
        {
            _pass = _document.Monitor.Preview(_pass, new(first, _other?.Slice, _bars), _mono);
        }
    }

    private async Task MatchLevel(Layer layer, MixPlan plan, CancellationTokenSource work)
    {
        // Meter both private plans independently. Updating their gains retains
        // the scheduled bar and cannot alter the master or a later comparison.
        long start = layer.Range.Start, end = layer.Range.End;
        if (layer.Cue is { } cue) start = Math.Max(start, cue.Entry - 2 * Player.SampleRate);
        end = Math.Min(end, start + 12 * Player.SampleRate);
        try
        {
            double db = await Task.Run(() =>
            {
                var meter = new MasterCheck();
                var renderer = new MixRenderer(Player.SampleRate);
                var block = new float[4096];
                for (long at = start; at < end; at += block.Length / 2)
                {
                    work.Token.ThrowIfCancellationRequested();
                    var samples = block.AsSpan(0, 2 * (int)Math.Min(end - at, block.Length / 2));
                    renderer.Render(plan, at, samples);
                    meter.Add(samples, renderer.TakeMinimumGain());
                }
                return Math.Clamp(meter.Finish().GainDb(-18), -12, 6);
            }, work.Token);
            if (work.IsCancellationRequested || !Active || layer.Slice is null) return;
            layer.Slice = layer.Slice with { Plan = plan.PreviewGain(Math.Pow(10, db / 20)) };
            Publish();
            Status?.Invoke($"Preview level {db:+0.0;-0.0;0} dB");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!work.IsCancellationRequested) Status?.Invoke(e.Message); }
        finally { if (layer.Meter == work) layer.Meter = null; work.Dispose(); }
    }

    public void Stop()
    {
        if (!_timer.IsEnabled) return;
        _first?.Meter?.Cancel();
        _other?.Meter?.Cancel();
        _first = _other = null;
        _timer.Stop();
        _document.Monitor.Stop();
        _pass = null;
        _document.Stems.HoldPreview(this, null);
        Status?.Invoke("");
        Heard?.Invoke(null);
    }

    public void Dispose()
    {
        Stop();
        _document.Stems.Keep(_document.Mix.Clips);
    }
}

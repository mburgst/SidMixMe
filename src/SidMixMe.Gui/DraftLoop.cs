using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Audition a private arrangement. Only prepare clips intersecting the requested loop.</summary>
internal sealed class DraftLoop : IDisposable
{
    private readonly MixDocument _document;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Mix _mix = new();
    private double _from, _to;
    private BeatClick? _click;
    private ComparePoint? _cue;
    private bool _match;
    private CancellationTokenSource? _meter;
    private long _since;
    internal bool EightBars => _pass is { } pass && _cue is { BeatFrames: > 0 } cue &&
        Interlocked.Read(ref pass.Written) - _since >= 32 * cue.BeatFrames && _last.Length > 0;
    private Player.PreviewPass? _pass;
    public bool Wrapped => _pass?.Wrapped == true;
    internal bool Ready => _pass is not null;
    private StemSet?[] _last = [];
    public bool Active => _timer.IsEnabled;
    public Action<string>? Status { get; set; }

    public DraftLoop(MixDocument document)
    {
        _document = document;
        _timer.Tick += (_, _) => Refresh();
    }

    public void Start(Mix mix, double from, double to, BeatClick? click = null)
        => Begin(mix, from, to, click, null, false);

    public void Compare(Mix mix, double from, double to, Clip incoming, bool match)
        => Begin(mix, from, to, null, ComparePoint.For(incoming), match);

    private void Begin(Mix mix, double from, double to, BeatClick? click, ComparePoint? cue, bool match)
    {
        _meter?.Cancel();
        _cue = cue;
        _match = match;
        _since = _pass is null ? 0 : Interlocked.Read(ref _pass.Written);
        _from = Math.Max(0, from);
        _to = Math.Min(AutoMix.Duration(mix.Clips), to);
        if (_to - _from < 0.05) { Stop(); Status?.Invoke("This selection is too short to loop."); return; }
        _mix = new Mix { Gain = mix.Gain, Clips = [.. mix.Clips.Where(c => c.Start < _to && MixPlan.EndOf(c) > _from)] };
        if (mix.Clips.Any(c => c.Solo)) _mix.Clips.RemoveAll(c => !c.Solo);
        _mix.Clips.RemoveAll(c => c.Mute);
        if (_mix.Clips.Count == 0) { Stop(); Status?.Invoke("No audible tune here."); return; }
        _click = click;
        _last = [];
        _document.Stems.HoldPreview(this, _mix.Clips);
        _document.Stems.Audition(null);
        _document.Stems.Prioritize(_from, _from, _to);
        _timer.Start();
        Refresh();
    }

    private void Refresh()
    {
        if (_pass?.Error is { } problem)
        {
            Stop();
            Status?.Invoke(problem);
            return;
        }
        ClipSound[] sounds = [.. _mix.Clips.Select(_document.Stems.Get)];
        if (sounds.FirstOrDefault(c => c.Error is not null) is { } failed)
        {
            Stop();
            Status?.Invoke(failed.Error!);
            return;
        }
        if (sounds.Any(c => c.Sound is null))
        {
            _last = [];
            if (_cue.HasValue && _pass is not null)
            {
                Status?.Invoke("Preparing comparison · continuing previous loop…");
                _since = Interlocked.Read(ref _pass.Written);
                return;
            }
            if (_pass is not null || _document.Monitor.IsPlaying || _document.Monitor.IsAuditioning)
                _document.Monitor.Stop();
            _pass = null;
            Status?.Invoke("Preparing preview…");
            return;
        }
        if (_last.Length == sounds.Length && sounds.Select((s, i) => s.Sound == _last[i]).All(v => v)) return;
        _last = [.. sounds.Select(s => s.Sound)];
        int index = 0;
        var plan = MixPlan.Create(_mix, _ => sounds[index++]);
        _meter?.Cancel();
        _pass = _document.Monitor.Preview(_pass, _from, _to, plan, _click, _cue);
        Status?.Invoke($"Loop  {TimelineView.Clock(_from, true)} – {TimelineView.Clock(_to, true)}");
        if (_match && sounds.All(s => s.IsFinal)) _ = MatchLevel(plan, _meter = new());
    }

    private async Task MatchLevel(MixPlan plan, CancellationTokenSource work)
    {
        // Meter only the local handover, never the entire preceding mix. The
        // preview uses a private gain, and a pending meter cannot affect a new edit.
        long start = (long)(_from * Player.SampleRate), end = (long)(_to * Player.SampleRate);
        if (_cue is { } cue) start = Math.Max(start, cue.Entry - 2 * Player.SampleRate);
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
            if (work.IsCancellationRequested || !Active || _pass is null) return;
            var balanced = plan.PreviewGain(Math.Pow(10, db / 20));
            _document.Monitor.Preview(_pass, _from, _to, balanced, _click, _cue);
            Status?.Invoke($"Preview level {db:+0.0;-0.0;0} dB");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!work.IsCancellationRequested) Status?.Invoke(e.Message); }
        finally { if (_meter == work) _meter = null; work.Dispose(); }
    }

    public void Stop()
    {
        if (!_timer.IsEnabled) return;
        _meter?.Cancel();
        _timer.Stop();
        _document.Monitor.Stop();
        _pass = null;
        _document.Stems.HoldPreview(this, null);
        _last = [];
        Status?.Invoke("");
    }

    public void Dispose()
    {
        Stop();
        _document.Stems.Keep(_document.Mix.Clips);
    }
}

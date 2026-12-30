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
    {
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
        _pass = _document.Monitor.Preview(_pass, _from, _to, plan, _click);
        Status?.Invoke($"Loop  {TimelineView.Clock(_from, true)} – {TimelineView.Clock(_to, true)}");
    }

    public void Stop()
    {
        if (!_timer.IsEnabled) return;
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

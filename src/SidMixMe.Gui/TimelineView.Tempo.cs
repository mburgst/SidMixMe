using Avalonia;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class TimelineView
{
    private sealed record TempoLabel(Rect Area, TimeMap Time, double HeardIn, double End, string Text);
    private readonly Dictionary<Clip, TempoLabel> _tempos = [];
    private static readonly IBrush Faster = Brush.Parse("#77EDAD"), Slower = Brush.Parse("#FFBC72");
    private double _lastTempoUpdate = -1;
    internal Rect? TempoArea(Clip clip) => _tempos.GetValueOrDefault(clip)?.Area;

    private TempoReading Reading(Clip c, TimeMap time, double heardIn) =>
        TempoReading.At(c, time.ToArranged(heardIn + Math.Max(0, Playhead - c.Start)), time);

    internal static string Description(TempoReading r) =>
        $"Original {r.Original:0.#} · Now {r.Current:0.#} · Target {r.Target:0.#} BPM ({r.Factor - 1:+0.0%;-0.0%;0%})";

    private string TempoHint(Clip c, TimeMap time) =>
        $"{Description(Reading(c, time, time.ToHeard(c.In)))} · Double-click or R to reset";

    private static string Label(TempoReading r, double width)
    {
        if (r.Current is null) return "— BPM";
        if (width >= 206 && (Math.Abs(r.Factor - 1) > 0.0005 || r.Target != r.Current))
            return $"{r.Original:0.#} → {r.Current:0.#} → {r.Target:0.#} BPM  {r.Factor - 1:+0.0%;-0.0%;0%}";
        string suffix = width >= 112 && Math.Abs(r.Factor - 1) > 0.0005 ? $" {r.Factor - 1:+0.0%;-0.0%}" : "";
        return $"{r.Current:0.#} BPM{suffix}";
    }

    private double DrawTempo(DrawingContext context, Clip clip, TimeMap time, double x, Rect strip)
    {
        double heardIn = time.ToHeard(clip.In);
        var reading = Reading(clip, time, heardIn);
        double room = strip.Right - x - 2;
        var ink = reading.Factor > 1.0005 ? Faster : reading.Factor < 0.9995 ? Slower : Accent;
        string text = Label(reading, room);
        var formatted = Format(text, 11, ink, FontWeight.SemiBold);
        if (formatted.Width > room)
        {
            room = Math.Min(110, room);
            text = Label(reading, room);
            formatted = Format(text, 11, ink);
        }
        var box = new Rect(x, strip.Top + 1, formatted.Width, TitleHeight);
        _tempos[clip] = new(box, time, heardIn, clip.Start + time.ToHeard(clip.Out) - heardIn, text);
        context.DrawText(formatted, new Point(x, strip.Top + 3));
        return formatted.Width;
    }

    // Ordinary playback only repaints the playhead. Repaint the timeline when
    // a visible, time-varying value actually changes at display precision.
    private void UpdateTempos()
    {
        if (Math.Abs(Playhead - _lastTempoUpdate) < 0.12 && _document?.Player.IsPlaying == true) return;
        double previous = _lastTempoUpdate;
        _lastTempoUpdate = Playhead;
        foreach (var (c, badge) in _tempos)
        {
            if (c.Tempo.IsEmpty && c.GridAnchors is not { Length: > 0 }) continue;
            if (Math.Max(previous, Playhead) < c.Start || Math.Min(previous, Playhead) >= badge.End) continue;
            double room = Area(c).Right - badge.Area.X - 2;
            if (Label(Reading(c, badge.Time, badge.HeardIn), room) == badge.Text) continue;
            InvalidateVisual();
            break;
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>One of two aligned lanes in the transition editor. The playhead moves independently.</summary>
internal sealed class TransitionWave(Colours.Tune colour, bool incoming, bool hideCue = false) : Control
{
    private static readonly Pen Bar = new(Brush.Parse("#777D8A9B"), 1);
    private static readonly Pen Beat = new(Brush.Parse("#3C7D8A9B"), 1);
    private static readonly Pen Volume = new(new SolidColorBrush(Colours.OfMode(EditMode.Volume)), 1.8);
    private static readonly Pen Bass = new(new SolidColorBrush(Colours.OfMode(EditMode.Bass)), 1.6);
    private static readonly Pen Marker = new(Brushes.White, 2);
    private static readonly Pen Divider = new(Brushes.Black, 1);
    private static readonly Pen[] Voices = [new(Brushes.Cyan, 1.5), new(Brushes.LimeGreen, 1.5), new(Brushes.HotPink, 1.5)];
    private Clip? _clip;
    private StemSet? _sound;
    private double _from, _to;
    private Func<double, double>? _drag;
    public event Action<double, bool>? PointChanged;
    internal IReadOnlyList<HandoverSpan> Spans { get; set; } = [];
    internal int SelectedSpan { get; set; } = -1;
    internal double ScreenX(double seconds) => (seconds - _from) * Bounds.Width / (_to - _from);
    internal event Action<int>? HearSpan;
    private const int Strip = 9;

    internal static IBrush Highlight(HandoverRisk risk) => risk switch
    {
        HandoverRisk.Clear => Brushes.MediumSeaGreen,
        HandoverRisk.Timing => Brushes.Gold,
        HandoverRisk.Bass => Brushes.DarkOrange,
        HandoverRisk.Melody => Brushes.Orchid,
        HandoverRisk.Clash => Brushes.Tomato,
        _ => Brushes.SlateGray
    };

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_clip is not { } clip || Bounds.Width <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Spans.Count > 0 && e.GetPosition(this).Y >= Bounds.Height - Strip)
        {
            double at = _from + (_to - _from) * e.GetPosition(this).X / Bounds.Width;
            for (int i = 0; i < Spans.Count; i++)
                if (at >= Spans[i].From && at < Spans[i].To)
                {
                    HearSpan?.Invoke(i);
                    e.Handled = true;
                    return;
                }
        }
        // Moving the in point changes the timeline's origin. Freeze the inverse
        // mapping for this drag so the second move does not apply the offset twice.
        var time = new TimeMap(clip.Speed, clip.Tempo);
        double origin = _from - clip.Start + time.ToHeard(clip.In);
        double step = (_to - _from) / Bounds.Width;
        _drag = x => time.ToArranged(origin + x * step);
        e.Pointer.Capture(this);
        Drag(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Drag(e);
    }

    private void Drag(PointerEventArgs e)
    {
        if (_drag is null) return;
        PointChanged?.Invoke(_drag(e.GetPosition(this).X), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag is null) return;
        _drag = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _drag = null;
        base.OnPointerCaptureLost(e);
    }

    public void Show(Clip clip, StemSet? sound, (double From, double To) range)
    {
        (_clip, _sound, (_from, _to)) = (clip, sound, range);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_clip is not { } clip || _to <= _from || Bounds.Width <= 0) return;
        var time = new TimeMap(clip.Speed, clip.Tempo);
        double offset = clip.Start - time.ToHeard(clip.In), scale = Bounds.Width / (_to - _from);
        double X(double at) => (offset + time.ToHeard(at) - _from) * scale;
        double At(double x) => time.ToArranged(_from + x / scale - offset);
        double left = Math.Max(0, X(clip.In)), right = Math.Min(Bounds.Width, X(clip.Out));
        context.FillRectangle(Brush.Parse(Colours.Panel), new Rect(Bounds.Size));
        if (right <= left) return;
        // Keep the entire fader envelope visible above the warning strip.
        double laneHeight = Spans.Count == 0 ? Bounds.Height : Math.Max(0, Bounds.Height - Strip);
        var area = new Rect(left, 0, right - left, laneHeight);
        using var limit = context.PushClip(new Rect(Bounds.Size));
        context.FillRectangle(colour.Back, area);
        foreach (var (at, number) in Beats.Lines(clip, At(left), At(right)))
        {
            double x = Math.Round(X(at)) + 0.5;
            context.DrawLine(number % 4 == 0 ? Bar : Beat, new Point(x, 0), new Point(x, area.Height));
        }

        if (_sound is { } sound)
        {
            sound.UpdatePeaks();
            double middle = area.Height / 2, level = clip.Gain * clip.LevelFactor;
            var wave = new StreamGeometry();
            using (var path = wave.Open())
            {
                for (int x = (int)left; x < right; x++)
                {
                    double at = At(x), source = clip.ToTune(at), to = clip.ToTune(At(x + 1));
                    if (source < 0) continue;
                    double peak = TimelineView.Peak(sound, -1, source, to > source ? to : source + 0.01);
                    double height = Math.Clamp(peak * level * clip.Volume.At(at), 0, 1) * (middle - 3);
                    if (height < 0.4) continue;
                    path.BeginFigure(new Point(x, middle - height), true);
                    path.LineTo(new Point(x + 1, middle - height));
                    path.LineTo(new Point(x + 1, middle + height));
                    path.LineTo(new Point(x, middle + height));
                    path.EndFigure(true);
                }
            }
            context.DrawGeometry(clip.Mute ? colour.Off : colour.Wave, null, wave);
        }
        void Envelope(Func<double, double> value, Pen pen)
        {
            Point PointAt(double x) => new(x, area.Height - 3 - Math.Clamp(value(At(x)), 0, 1) * (area.Height - 6));
            var trace = new StreamGeometry();
            using (var path = trace.Open())
            {
                path.BeginFigure(PointAt(left), false);
                for (double x = left + 2; x < right; x += 2)
                    path.LineTo(PointAt(x));
                path.LineTo(PointAt(right));
                path.EndFigure(false);
            }
            context.DrawGeometry(null, pen, trace);
        }
        BlendMark? fade = incoming ? clip.FadeIn : clip.FadeOut;
        if (fade?.Voice is { PerVoice: true } voice)
        {
            int first = (voice.Voice - 1) / 3 * SidMixMe.Mixing.Clip.TracksPerChip;
            for (int i = 0; i < Voices.Length; i++)
                Envelope(at => clip.Volume.At(at) * voice.Gain(first + i, at, fade, incoming), Voices[i]);
        }
        else Envelope(at => clip.Volume.At(at), Volume);
        if (fade?.Voice?.Mode == VoiceTransition.FilterSweep)
            Envelope(at => Math.Abs(VoiceFade.Filter(clip, at)), Voices[0]);
        if (!clip.Bass.Curve.IsEmpty) Envelope(at => clip.Bass.Curve.At(at), Bass);
        if (hideCue) return;
        double marker = X(fade?.From ?? (incoming ? clip.In : clip.Out));
        marker = Math.Clamp(marker, 1, Math.Max(1, Bounds.Width - 1));
        context.DrawLine(Marker, new Point(marker, 0), new Point(marker, area.Height));
        context.FillRectangle(Brushes.White, new Rect(marker - 5, 0, 10, 7), 2);
        for (int i = 0; i < Spans.Count; i++)
        {
            var span = Spans[i];
            double x = ScreenX(span.From), width = (span.To - span.From) * scale;
            context.FillRectangle(Highlight(span.Risk), new Rect(x, area.Height, width, Strip));
            context.DrawLine(Divider, new Point(x, area.Height), new Point(x, Bounds.Height));
            if (i == SelectedSpan)
                context.DrawRectangle(null, Marker, new Rect(x + 1, area.Height + 1, Math.Max(1, width - 2), Strip - 2));
        }
    }
}

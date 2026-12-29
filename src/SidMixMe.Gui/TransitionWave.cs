using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>One of two aligned lanes in the transition editor. The playhead moves independently.</summary>
internal sealed class TransitionWave(Colours.Tune colour) : Control
{
    private static readonly Pen Bar = new(Brush.Parse("#777D8A9B"), 1);
    private static readonly Pen Beat = new(Brush.Parse("#3C7D8A9B"), 1);
    private static readonly Pen Volume = new(new SolidColorBrush(Colours.OfMode(EditMode.Volume)), 1.8);
    private static readonly Pen Bass = new(new SolidColorBrush(Colours.OfMode(EditMode.Bass)), 1.6);
    private Clip? _clip;
    private StemSet? _sound;
    private double _from, _to;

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
        var area = new Rect(left, 0, right - left, Bounds.Height);
        using var limit = context.PushClip(area);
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
        void Envelope(Curve curve, Pen pen)
        {
            Point PointAt(double x) => new(x, area.Height - 3 - Math.Clamp(curve.At(At(x)), 0, 1) * (area.Height - 6));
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
        Envelope(clip.Volume, Volume);
        if (!clip.Bass.Curve.IsEmpty) Envelope(clip.Bass.Curve, Bass);
    }
}

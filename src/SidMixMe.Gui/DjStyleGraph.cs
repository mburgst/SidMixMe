using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Source-phrase view. Each oscillator keeps its own pickup,
/// repetition period and release. The bass band marks the EQ crossover.</summary>
internal sealed class DjStyleGraph : Control
{
    private Clip? _left, _right;
    private const int X0 = 132;
    private double PlotWidth => Math.Max(1, Bounds.Width - X0 - 8);
    private int _drag = -2;
    private DjHandle _handle;
    internal Action<int>? Picked { get; set; }
    internal Action? Changed { get; set; }
    internal DjAlternative? Alternative { get; private set; }
    internal int FocusTrack { get; set; } = -1;
    private static readonly IBrush Dark = Brush.Parse("#0B1018"), Blue = Brush.Parse("#399ADE"),
        Violet = Brush.Parse("#916AE3"), Green = Brush.Parse("#77D39A"), Ink = Brush.Parse("#DEE4EE");

    internal void Show(Clip left, Clip right, DjAlternative? candidate)
    {
        Alternative = candidate;
        (_left, _right) = (left, right);
        _drag = -2;
        InvalidateVisual();
    }

    private static double VoiceY(int row) => 40 + row * 28;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (Alternative is not { } pair || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(this);
        if (point.Y <= 31 && pair.Choice.BassAt != null)
            _drag = -1;
        else
        {
            int row = 0;
            foreach (var (index, track) in pair.Left.Tracks.Index())
            {
                if (track.Loop is not { Dj: true } loop) continue;
                if (Math.Abs(point.Y - VoiceY(row++) - 6) > 13) continue;
                _drag = index;
                double x = (point.X - X0) / PlotWidth;
                _handle = new[] { (DjHandle.Start, loop.From), (DjHandle.Length, loop.To), (DjHandle.Release, loop.Until) }
                    .MinBy(a => Math.Abs(x - pair.Position(a.Item2))).Item1;
                break;
            }
        }
        if (_drag == -2) return;
        Picked?.Invoke(_drag);
        if (pair.Held(false, _drag)) { _drag = -2; e.Handled = true; return; }
        if (point.X >= X0 - 4)
        {
            e.Pointer.Capture(this);
            Move(e);
        }
        else _drag = -2;
        e.Handled = true;
    }

    private void Move(PointerEventArgs e)
    {
        if (Alternative is not { } pair || _drag == -2) return;
        bool bars = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        double fraction = (e.GetPosition(this).X - X0) / PlotWidth;
        var swap = pair.Choice.BassAt;
        var loop = _drag < 0 ? null : pair.Left.Tracks[_drag].Loop;
        if (_drag < 0) pair.Bass(fraction, bars);
        else pair.Adjust(_drag, _handle, fraction, bars);
        if (_drag < 0 ? swap != pair.Choice.BassAt : loop != pair.Left.Tracks[_drag].Loop)
        {
            InvalidateVisual();
            Changed?.Invoke();
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e) => Move(e);
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_drag == -2) return;
        Move(e);
        _drag = -2;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _drag = -2;
        base.OnPointerCaptureLost(e);
    }

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        dc.FillRectangle(Dark, new Rect(Bounds.Size));
        void Label(string text, double y) => dc.DrawText(
            new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Ink),
            new Point(8, y));
        if (_left is not { FadeOut: { } fade } a || _right?.FadeIn?.Dj is not { } style ||
            fade.To <= fade.From || Bounds.Width <= 150)
        {
            Label("No DJ loops on this transition", 36);
            return;
        }
        const double x = X0;
        double width = PlotWidth;
        void Handle(double pos, double y, IBrush brush)
        {
            dc.FillRectangle(Dark, new Rect(pos - 4, y - 2, 8, 18));
            dc.FillRectangle(brush, new Rect(pos - 2, y, 4, 14));
        }
        double X(double at) => x + width * Math.Clamp((at - fade.From) / (fade.To - fade.From), 0, 1);
        int bars = _right.FadeIn.Automatic?.Bars ?? 4;
        for (int i = 0; i <= Math.Min(64, bars); i++)
            dc.FillRectangle(Brushes.DimGray, new Rect(x + width * i / bars, 6, 1, 84));
        string swap = style.BassAt is double at ? $"Bass → bar {1 + at * bars:0.#}" : "Bass · no swap";
        if (Alternative?.Held(false, -1) == true) swap += " · kept";
        Label(swap, 9);
        if (style.BassAt != null)
        {
            // Show the actual outgoing and incoming EQ curves. A brief
            // return of the original bass is visible after the crossover.
            var incoming = _right.FadeIn;
            for (int i = 0; i < width; i++)
            {
                double position = Math.Min(1, (i + 0.5) / width);
                double l = Math.Clamp(a.Bass.At(fade.From + position * (fade.To - fade.From)), 0, 1);
                double r = Math.Clamp(_right.Bass.At(incoming.From + position * (incoming.To - incoming.From)), 0, 1);
                if (l > 0) dc.FillRectangle(Blue, new Rect(x + i, 17 - 8 * l, 1, 8 * l));
                if (r > 0) dc.FillRectangle(Green, new Rect(x + i, 18, 1, 8 * r));
            }
        }
        if (style.BassAt is double t && Alternative != null)
            Handle(x + t * width, 10, FocusTrack == -1 ? Brushes.Gold : Ink);
        int row = 0;
        foreach (var (index, track) in a.Tracks.Index())
        {
            if (track.Loop is not { Dj: true } loop || row == 2) continue;
            double period = loop.To - loop.From;
            if (!(period > 0)) continue;
            double y = VoiceY(row);
            bool muted = Alternative?.Muted(false, index) == true;
            if (muted) dc.FillRectangle(Violet, new Rect(0, y - 5, X0 - 3, 23));
            Label($"V{index - index / 4 + 1} · {period * bars * 4 / (fade.To - fade.From):0.#} beats{(Alternative?.Held(false, index) == true ? " · kept" : "")}", y - 2);
            for (int n = 0; n < 128 && loop.From + period * n < loop.Until; n++)
            {
                double begin = X(loop.From + period * n), end = X(Math.Min(loop.Until, loop.From + period * (n + 1)));
                if (end > begin) dc.FillRectangle(n == 0 ? Blue : Violet, new Rect(begin, y, Math.Max(1, end - begin - 1), 13));
            }
            if (Alternative != null)
            {
                var grip = FocusTrack == index ? Brushes.Gold : Ink;
                Handle(X(loop.From), y, grip);
                Handle(X(loop.To), y, Green);
                Handle(X(loop.Until), y, grip);
            }
            row++;
        }
    }
}

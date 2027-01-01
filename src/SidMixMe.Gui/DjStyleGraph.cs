using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Source-phrase view. Each oscillator keeps its own pickup,
/// repetition period and release. The bass band marks the EQ crossover.</summary>
internal sealed class DjStyleGraph : Control
{
    private Clip? _left, _right;
    private static readonly IBrush Dark = Brush.Parse("#0B1018"), Blue = Brush.Parse("#399ADE"),
        Violet = Brush.Parse("#916AE3"), Green = Brush.Parse("#77D39A"), Ink = Brush.Parse("#DEE4EE");

    internal void Show(Clip left, Clip right)
    {
        (_left, _right) = (left, right);
        InvalidateVisual();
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
        const double x = 132;
        double width = Bounds.Width - x - 8;
        double X(double at) => x + width * Math.Clamp((at - fade.From) / (fade.To - fade.From), 0, 1);
        int bars = _right.FadeIn.Automatic?.Bars ?? 4;
        for (int i = 0; i <= Math.Min(64, bars); i++)
            dc.FillRectangle(Brushes.DimGray, new Rect(x + width * i / bars, 6, 1, 84));
        string swap = style.BassAt is double at ? $"Bass → bar {1 + at * bars:0.#}" : "Bass · no swap";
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
        int row = 0;
        foreach (var (index, track) in a.Tracks.Index())
        {
            if (track.Loop is not { Dj: true } loop || row == 2) continue;
            double period = loop.To - loop.From;
            if (!(period > 0)) continue;
            double y = 40 + row * 28;
            Label($"V{index - index / 4 + 1} · {period * bars * 4 / (fade.To - fade.From):0.#} beats", y - 2);
            for (int n = 0; n < 128 && loop.From + period * n < loop.Until; n++)
            {
                double begin = X(loop.From + period * n), end = X(Math.Min(loop.Until, loop.From + period * (n + 1)));
                if (end > begin) dc.FillRectangle(n == 0 ? Blue : Violet, new Rect(begin, y, Math.Max(1, end - begin - 1), 13));
            }
            row++;
        }
    }
}

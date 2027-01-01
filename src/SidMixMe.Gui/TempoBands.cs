using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

// Two ranges on a common BPM axis. Separate text labels carry all readings
// so a narrow intersection or a protected (zero-width) band remains legible.
internal sealed class TempoBands : Control
{
    private static readonly IBrush Track = Brush.Parse("#273445");
    private static readonly IBrush Left = Brush.Parse("#4AB8FF");
    private static readonly IBrush Right = Brush.Parse("#EFA75D");
    private static readonly IBrush Shared = Brush.Parse("#64DC95");
    private static readonly IBrush Gap = Brush.Parse("#FC7D6E");
    internal TempoMatch? Match { get; private set; }

    internal void Update(TempoMatch? match)
    {
        Match = match;
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        if (Match is not { } m || Bounds.Width <= 10) return;
        double min = Math.Min(m.Left.Low, m.Right.Low), max = Math.Max(m.Left.High, m.Right.High);
        if (max - min < 1) { min -= 1; max += 1; }
        double X(double value) => 4 + (Bounds.Width - 8) * (value - min) / (max - min);
        void Row(TempoBand band, IBrush colour, double y)
        {
            dc.FillRectangle(Track, new Rect(0, y - 4, Bounds.Width, 8));
            dc.FillRectangle(colour, new Rect(X(band.Low) - 1, y - 4, X(band.High) - X(band.Low) + 2, 8));
            dc.FillRectangle(Brushes.White, new Rect(X(band.Original) - 1, y - 7, 2, 14));
        }
        double half = Bounds.Height / 2;
        Row(m.Left, Left, half / 2);
        Row(m.Right, Right, 1.5 * half);
        double lo = X(Math.Min(m.Low, m.High)), hi = X(Math.Max(m.Low, m.High));
        dc.FillRectangle(m.Shared ? Shared : Gap, new Rect(lo - 1, half - 2, hi - lo + 2, 4));
    }
}

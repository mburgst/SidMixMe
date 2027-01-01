using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed class TempoCurveView(TempoCurveEdit edit) : Control
{
    private static readonly IBrush Panel = Brush.Parse("#131720"), Manual = Brush.Parse(Colours.Accent),
        Glide = Brush.Parse(Colours.Warning), Text = Brush.Parse(Colours.Soft), Outside = Brush.Parse("#27FF5968"),
        Selected = Brush.Parse("#244CB8FF");
    private static readonly Pen Grid = new(Brush.Parse(Colours.Outline)), Base = new(Brushes.White, 1, DashStyle.Dash),
        Blue = new(Manual, 2), Amber = new(Glide, 2), Edge = new(Panel), Bad = new(Brush.Parse(Colours.Bad), 2);
    private Point _origin;
    private CurvePoint[]? _before;
    private int _collapse = -1;
    internal double? HoldAt { get; set; }
    private bool _full;
    internal Action? Update;
    private double _low = 0.75, _high = 1.25;
    private double WidthScale => Math.Max(1, Bounds.Width - 56) / Math.Max(1e-6, edit.Draft.Out - edit.Draft.In);
    private double HeightScale => Math.Max(1, Bounds.Height - 36) / (_high - _low);
    internal Point Position(double at, double factor) =>
        new(45 + (at - edit.Draft.In) * WidthScale, 10 + (_high - factor) * HeightScale);

    internal void Fit(bool full)
    {
        _full = full;
        _low = full ? 0.5 : Math.Min(0.75, edit.Scale);
        _high = full ? 2 : Math.Max(1.25, edit.Scale);
        foreach (var p in edit.Points)
        {
            _low = Math.Min(_low, p.Value * edit.Scale);
            _high = Math.Max(_high, p.Value * edit.Scale);
        }
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        var clip = edit.Draft;
        double X(double at) => Position(at, 1).X;
        double Y(double factor) => Position(0, factor).Y;
        double left = X(clip.In), right = X(clip.Out), top = Y(_high), bottom = Y(_low);
        dc.FillRectangle(Panel, new Rect(Bounds.Size));
        if (right <= left || bottom <= top) return;
        void Label(double x, double y, string value)
        {
            var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Inter, $Default"), 11, Text);
            dc.DrawText(text, new(Math.Min(x, Bounds.Width - text.Width - 3), y));
        }

        double high = Math.Min(_high, 1 + edit.Limits.Up), low = Math.Max(_low, 1 - edit.Limits.Down);
        dc.FillRectangle(Outside, new Rect(left, top, right - left, Y(high) - top));
        dc.FillRectangle(Outside, new Rect(left, Y(low), right - left, bottom - Y(low)));
        if (edit.HasRange)
        {
            double begin = X(edit.Points[edit.First].At), end = X(edit.Points[edit.Last].At);
            dc.FillRectangle(Selected, new Rect(begin, top, end - begin, bottom - top));
        }
        for (int i = 0; i <= 5; i++)
        {
            double x = left + (right - left) * i / 5;
            double factor = _high - (_high - _low) * i / 5;
            dc.DrawLine(Grid, new(x, top), new(x, bottom));
            dc.DrawLine(Grid, new(left, Y(factor)), new(right, Y(factor)));
            Label(4, Y(factor) - 7, $"{factor * 100:0}%");
            Label(x - 15, bottom + 7, TimelineView.Clock(clip.In + (clip.Out - clip.In) * i / 5, true));
        }
        dc.DrawLine(Base, new(left, Y(1)), new(right, Y(1)));
        if (HoldAt is double atHold)
            dc.DrawLine(new Pen(Glide, 2, DashStyle.Dash), new(X(atHold), top), new(X(atHold), bottom));
        Point previous = Position(clip.In, clip.Tempo.At(clip.In) * edit.Scale);
        double prevAt = clip.In;
        void Line(double at, double factor)
        {
            Point pt = Position(at, factor);
            var pen = Blend.AutomaticAt(clip, (prevAt + at) / 2) ? Amber : Blue;
            dc.DrawLine(pen, previous, pt);
            previous = pt;
            prevAt = at;
        }
        int first = clip.Tempo.UpperBound(Math.BitDecrement(clip.In)), until = clip.Tempo.UpperBound(clip.Out);
        for (int i = first; i < until; i++) Line(edit.Points[i].At, edit.Points[i].Value * edit.Scale);
        Line(clip.Out, clip.Tempo.At(clip.Out) * edit.Scale);
        for (int i = first; i < until; i++)
        {
            var p = edit.Points[i];
            double factor = p.Value * edit.Scale;
            Point pt = Position(p.At, factor);
            bool auto = Blend.AutomaticAt(clip, p.At);
            double radius = edit.Focus == i ? 6 : 4;
            var fill = i >= edit.First && i <= edit.Last ? Brushes.White : auto ? Glide : Manual;
            var border = edit.Outside(factor) ? Bad : Edge;
            if (auto) dc.DrawRectangle(fill, border, new Rect(pt.X - radius, pt.Y - radius, 2 * radius, 2 * radius));
            else dc.DrawEllipse(fill, border, pt, radius, radius);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed) return;
        _origin = e.GetPosition(this);
        int hit = -1;
        double best = 100;
        for (int i = 0; i < edit.Points.Count; i++)
        {
            var p = edit.Points[i];
            if (p.At < edit.Draft.In || p.At > edit.Draft.Out) continue;
            Point pos = Position(p.At, p.Value * edit.Scale);
            double d = Math.Pow(pos.X - _origin.X, 2) + Math.Pow(pos.Y - _origin.Y, 2);
            if (d < best) (hit, best) = (i, d);
        }
        bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (hit < 0 && props.IsRightButtonPressed) return;
        if (hit < 0 && (_origin.X < 45 || _origin.X > Bounds.Width - 11 ||
            _origin.Y < 10 || _origin.Y > Bounds.Height - 26)) return;
        _collapse = hit >= 0 && !extend && edit.HasRange && hit >= edit.First && hit <= edit.Last ? hit : -1;
        Focus();
        if (hit < 0)
            edit.Add(edit.Draft.In + (_origin.X - 45) / WidthScale, _high - (_origin.Y - 10) / HeightScale, extend);
        else if (extend || hit < edit.First || hit > edit.Last)
            edit.Select(hit, extend);

        if (props.IsRightButtonPressed) edit.Remove();
        else
        {
            _before = edit.Selection();
            e.Pointer.Capture(this);
        }
        Update?.Invoke();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_before == null) return;
        var delta = e.GetPosition(this) - _origin;
        if (_collapse >= 0 && Math.Abs(delta.X) < 2 && Math.Abs(delta.Y) < 2) return;
        _collapse = -1;
        edit.Move(_before, delta.X / WidthScale, -delta.Y / HeightScale);
        Update?.Invoke();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_before != null && _collapse >= 0)
        {
            edit.Select(_collapse, false);
            Update?.Invoke();
        }
        _before = null;
        Fit(_full);
        e.Pointer.Capture(null);
        base.OnPointerReleased(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _before = null;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Left or Key.Right)
        {
            int index = edit.Selected ? edit.Focus + (e.Key == Key.Right ? 1 : -1) :
                edit.Draft.Tempo.UpperBound(Math.BitDecrement(edit.Draft.In));
            edit.Select(index, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }
        else if (e.Key is Key.Up or Key.Down)
            edit.Move(edit.Selection(), 0, e.Key == Key.Up ? 0.01 : -0.01);
        else if (e.Key == Key.Insert)
        {
            // Insert a handle halfway to the next point, on the current line.
            double from = edit.At;
            int next = edit.Draft.Tempo.UpperBound(from);
            double to = next < edit.Points.Count ? Math.Min(edit.Draft.Out, edit.Points[next].At) : edit.Draft.Out;
            if (to - from > 1e-5)
            {
                double at = (from + to) / 2;
                edit.Add(at, edit.Draft.Tempo.At(at) * edit.Scale, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            }
        }
        else if (e.Key == Key.Delete) edit.Remove();
        else return;
        Fit(_full);
        Update?.Invoke();
        e.Handled = true;
    }
}

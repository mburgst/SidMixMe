using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Two overlaid curves in arranged seconds. A drag on empty space
/// selects a punch range. Dragging a node moves the selected nodes together.</summary>
internal sealed class TakeCurveView : Control
{
    internal Clip? Tune;
    internal PatternLane Lane;
    private StreamGeometry? _referenceTrace, _takeTrace;
    private readonly List<(Point Point, double At)> _markers = [];
    private Size _size;
    private Curve _original = new(), _draft = new();
    internal Curve Original { get => _original; set { _original = value; _referenceTrace = null; } }
    internal Curve Draft { get => _draft; set { _draft = value; _takeTrace = null; } }
    internal CurveSelection Visible, Selection;
    internal double? Position;
    internal Action<CurveSelection>? SelectRange;
    internal Action<CurveSelection, Curve, double, double>? Shift;
    internal Action? Released;
    private Point? _origin;
    private Curve? _source;
    private CurveSelection _selection;
    private bool _all;
    private const int Padding = 6;
    private static readonly Pen Grid = new(Brushes.DimGray, 1);
    private static readonly Pen OriginalPen = new(Brushes.LightSlateGray, 3);
    private static readonly Pen DraftPen = new(Brushes.DeepSkyBlue, 1.5);
    private static readonly Pen PositionPen = new(Brushes.Orange, 2);
    private static readonly Pen Boundary = new(Brushes.LightSkyBlue, 1);
    private static readonly IBrush Selected = new SolidColorBrush(Color.FromArgb(48, 65, 143, 226));

    private double WidthScale => Math.Max(1, Bounds.Width - 2 * Padding) / Math.Max(1e-6, Visible.To - Visible.From);
    private double HeightScale => Math.Max(1, Bounds.Height - 2 * Padding) / (LiveTake.Bounds(Lane).Max - LiveTake.Bounds(Lane).Min);
    private double X(double at) => Padding + (at - Visible.From) * WidthScale;
    private double Y(double value) => Padding + (LiveTake.Bounds(Lane).Max - value) * HeightScale;
    private double Time(double x) => Math.Clamp(Visible.From + (x - Padding) / WidthScale, Visible.From, Visible.To);

    internal void ResetRange(CurveSelection area)
    {
        Visible = Selection = area;
        _referenceTrace = _takeTrace = null;
        _all = false;
    }

    internal void SelectAll()
    {
        SelectRange?.Invoke(Visible);
        _all = true;
        Released?.Invoke();
    }

    public override void Render(DrawingContext dc)
    {
        if (Tune is null || Visible.To <= Visible.From) return;
        double w = Bounds.Width, h = Bounds.Height;
        using var limit = dc.PushClip(new Rect(Bounds.Size));
        dc.FillRectangle(Brush.Parse(Colours.Panel), new Rect(Bounds.Size));
        void Mark(double at, Pen pen) => dc.DrawLine(pen, new(X(at), 0), new(X(at), h));
        var selected = new Rect(X(Selection.From), 0, Math.Max(0, X(Selection.To) - X(Selection.From)), h);
        dc.FillRectangle(Selected, selected);
        double neutral = LiveTake.Bounds(Lane).Neutral;
        dc.DrawLine(Grid, new(0, Y(neutral)), new(w, Y(neutral)));
        if (Tune.Bpm.HasValue)
        {
            double previous = -20;
            foreach (var b in Beats.Lines(Tune, Visible.From, Visible.To))
                if (b.Number % 4 == 0 && X(b.At) - previous > 12)
                {
                    Mark(b.At, Grid);
                    previous = X(b.At);
                }
        }
        Mark(Selection.From, Boundary);
        Mark(Selection.To, Boundary);

        // The orange playhead advances at 30 Hz even with the fader still.
        // Retain both paths until their data or their display scale changes.
        if (_size != Bounds.Size)
        {
            _size = Bounds.Size;
            _referenceTrace = _takeTrace = null;
        }
        StreamGeometry Trace(Curve curve, bool nodes)
        {
            int a = curve.UpperBound(Math.BitDecrement(Visible.From)), b = curve.UpperBound(Visible.To);
            double marker = -10;
            if (nodes) _markers.Clear();
            var trace = new StreamGeometry();
            using (var path = trace.Open())
            {
                path.BeginFigure(new(X(Visible.From), Y(curve.At(Visible.From, neutral))), false);
                for (int i = a; i < b; i++)
                {
                    var p = curve.Points[i];
                    Point pt = new(X(p.At), Y(p.Value));
                    path.LineTo(pt);
                    if (!nodes || pt.X - marker < 5) continue;
                    _markers.Add((pt, p.At));
                    marker = pt.X;
                }
                path.LineTo(new(X(Visible.To), Y(curve.At(Visible.To, neutral))));
                path.EndFigure(false);
            }
            return trace;
        }
        dc.DrawGeometry(null, OriginalPen, _referenceTrace ??= Trace(Original, false));
        dc.DrawGeometry(null, DraftPen, _takeTrace ??= Trace(Draft, true));
        foreach (var (pt, time) in _markers)
        {
            bool active = time >= Selection.From && time <= Selection.To;
            dc.DrawEllipse(active ? Brushes.White : Brushes.SlateGray, null, pt, 3, 3);
        }
        if (Position is double at) Mark(at, PositionPen);
        if (IsFocused) dc.DrawRectangle(null, Boundary, new Rect(Bounds.Size));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        var point = e.GetPosition(this);
        _origin = point;
        int a = Draft.UpperBound(Time(point.X - 7) - 1e-8), b = Draft.UpperBound(Time(point.X + 7));
        double best = 64;
        CurvePoint? hit = null;
        for (int i = a; i < b; i++)
        {
            var p = Draft.Points[i];
            double dx = point.X - X(p.At), dy = point.Y - Y(p.Value);
            double d = dx * dx + dy * dy;
            if (d < best) { best = d; hit = p; }
        }
        if (hit != null)
        {
            bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (extend) SelectRange?.Invoke(new(Math.Min(hit.At, Selection.From), Math.Max(hit.At, Selection.To)));
            else if (!_all && Selection == Visible || hit.At < Selection.From || hit.At > Selection.To)
                SelectRange?.Invoke(new(hit.At, hit.At));
            _source = Draft;
            _selection = Selection;
        }
        else _all = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_origin is not { } down) return;
        Point now = e.GetPosition(this);
        if (_source is { } source)
            Shift?.Invoke(_selection, source, (now.X - down.X) / WidthScale, (down.Y - now.Y) / HeightScale);
        else
            SelectRange?.Invoke(new(Time(Math.Min(down.X, now.X)), Time(Math.Max(down.X, now.X))));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_origin is null) return;
        e.Pointer.Capture(null);
        Finish();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        Finish();
        base.OnPointerCaptureLost(e);
    }

    private void Finish()
    {
        if (_origin is null) return;
        _origin = null;
        _source = null;
        Released?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 0.01;
        if (e.Key == Key.A && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            SelectAll();
            e.Handled = true;
            return;
        }
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
            Shift?.Invoke(Selection, Draft, e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0,
                e.Key == Key.Down ? -step : e.Key == Key.Up ? step : 0);
        else return;
        Released?.Invoke();
        e.Handled = true;
    }
}

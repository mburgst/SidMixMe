using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>A whole-set view in the horizontal scroll track. Motion uses cached time ranges, never PCM.</summary>
internal sealed class MixNavigator : Control
{
    private readonly record struct Block(double Start, double End, int Lane, IBrush Colour);
    private Block[] _blocks = [];
    private double[] _warnings = [];
    private MixMarker[] _markers = [];
    private MixRange? _range;
    private double _duration, _left, _width, _position, _down, _grab;
    private bool _moving, _pressed;
    private static readonly IBrush Ground = Brush.Parse("#101218"), Shade = Brush.Parse("#A8101218"),
        Selection = Brush.Parse("#5A7DF09A"), Alert = Brush.Parse(Colours.Bad);
    private static readonly Pen Border = new(Brush.Parse("#B7E2FF"), 1);
    public event Action<double>? ScrollTo;
    public event Action<double>? JumpTo;

    public void ShowMix(Mix mix, IReadOnlyList<TransitionInfo> transitions)
    {
        _duration = AutoMix.Duration(mix.Clips);
        _blocks = [.. mix.Clips.Select((c, i) => new Block(c.Start, MixPlan.EndOf(c), c.Lane & 1,
            Colours.Tunes[Math.Abs((c.Colour ?? i) % Colours.Tunes.Length)].Wave))];
        _warnings = [.. transitions.Where(t => t.HasIssue).Select(t => t.To.Start)];
        _markers = [.. mix.Markers];
        _range = mix.Range;
        InvalidateVisual();
    }

    public void View(double offset, double seconds)
    {
        _left = offset;
        _width = seconds;
        InvalidateVisual();
    }

    public void MoveTo(double seconds)
    {
        if (_position == seconds) return;
        _position = seconds;
        InvalidateVisual();
    }

    private double X(double at) => _duration <= 0 ? 0 : Math.Clamp(at / _duration, 0, 1) * Bounds.Width;
    private double At(double x) => Math.Clamp(x / Math.Max(1, Bounds.Width), 0, 1) * _duration;

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        context.FillRectangle(Ground, new Rect(Bounds.Size));
        if (_duration <= 0 || w < 4 || h < 8) return;
        double half = (h - 5) / 2;
        foreach (var b in _blocks)
        {
            double x = X(b.Start);
            context.FillRectangle(b.Colour, new Rect(x, 2 + b.Lane * (half + 1), Math.Max(1, X(b.End) - x), half));
        }
        if (_range is { } range)
            context.FillRectangle(Selection, new Rect(X(range.From), 0, Math.Max(0, X(range.To) - X(range.From)), h));
        double left = Math.Min(w - 3, X(_left)), right = Math.Max(left + 3, X(_left + _width));
        if (left > 0) context.FillRectangle(Shade, new Rect(0, 0, left, h));
        if (right < w) context.FillRectangle(Shade, new Rect(right, 0, w - right, h));
        foreach (var marker in _markers)
            context.FillRectangle(Colours.Tunes[Math.Abs(marker.Colour % Colours.Tunes.Length)].Title,
                new Rect(Math.Clamp(X(marker.At) - 1, 0, w - 2), 0, 2, h - 4));
        foreach (double warning in _warnings)
            context.FillRectangle(Alert, new Rect(Math.Clamp(X(warning) - 2, 0, w - 4), h - 5, 4, 5));
        context.DrawRectangle(null, Border, new Rect(left + 0.5, 0.5, right - left - 1, h - 1), 2, 2);
        context.FillRectangle(Brushes.White, new Rect(Math.Clamp(X(_position) - 1, 0, w - 2), 0, 2, h));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_duration <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        _moving = false;
        _down = e.GetPosition(this).X;
        double time = At(_down);
        _grab = time >= _left && time <= _left + _width ? time - _left : _width / 2;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void Pan(double seconds) => ScrollTo?.Invoke(Math.Clamp(seconds, 0, Math.Max(0, _duration - _width)));

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (!_pressed) return;
        double x = e.GetPosition(this).X;
        _moving |= Math.Abs(x - _down) > 2;
        if (_moving) Pan(At(x) - _grab);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        if (!_moving)
        {
            double at = At(e.GetPosition(this).X);
            Pan(at - _width / 2);
            JumpTo?.Invoke(at);
        }
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _pressed = false;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (_duration <= 0) return;
        Pan(_left - (e.Delta.Y + e.Delta.X) * _width / 5);
        e.Handled = true;
    }
}

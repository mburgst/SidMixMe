using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Whole tune in heard time. The grey reference follows the local
/// source grid. The dotted line is the base speed before tempo automation.</summary>
internal sealed class TempoGraph : Control
{
    private static readonly Pen Source = new(Brush.Parse(Colours.Soft), 1);
    private static readonly Pen Base = new(Brushes.White, 1, DashStyle.Dash);
    private static readonly Pen Manual = new(Brush.Parse(Colours.Accent), 2);
    private static readonly Pen Auto = new(Brush.Parse(Colours.Warning), 2);
    private static readonly Pen CursorLine = new(Brushes.White, 1);
    private static readonly IBrush Panel = Brush.Parse("#131720");
    private (double Source, double Base, double Heard, bool Glide)[] _curve = [];
    private double _from, _to, _low, _high;
    internal Action<double>? Seek;
    internal double At { get; set; }
    internal void Update(Clip clip)
    {
        var time = new TimeMap(clip.Speed, clip.Tempo);
        double start = time.ToHeard(clip.In), length = time.ToHeard(clip.Out) - start;
        _from = clip.Start;
        _to = _from + length;
        _curve = new (double, double, double, bool)[641];
        _low = double.PositiveInfinity;
        _high = double.NegativeInfinity;
        for (int i = 0; i < _curve.Length; i++)
        {
            double at = Math.Clamp(time.ToArranged(start + length * i / (_curve.Length - 1)), clip.In, clip.Out);
            var r = TempoReading.At(clip, at, time);
            double src = r.Original ?? 100, basis = src * clip.Speed, heard = src * r.Factor;
            _low = Math.Min(_low, Math.Min(src, Math.Min(basis, heard)));
            _high = Math.Max(_high, Math.Max(src, Math.Max(basis, heard)));
            _curve[i] = (src, basis, heard, Blend.AutomaticAt(clip, at));
        }
        if (_high - _low < 2) { _low -= 1; _high += 1; }
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_to <= _from || Bounds.Width <= 0) return;
        Seek?.Invoke(_from + (_to - _from) * Math.Clamp(e.GetPosition(this).X / Bounds.Width, 0, 1));
        e.Handled = true;
    }

    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(Panel, new Rect(Bounds.Size));
        if (_curve.Length == 0 || _to <= _from) return;
        double X(int i) => Bounds.Width * i / (_curve.Length - 1);
        double Y(double bpm) => 4 + (Bounds.Height - 8) * (_high - bpm) / (_high - _low);
        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            for (int i = 0; i < _curve.Length; i++)
            {
                var point = new Point(X(i), Y(_curve[i].Base));
                if (i == 0) ctx.BeginFigure(point, false);
                else ctx.LineTo(point);
            }
            ctx.EndFigure(false);
        }
        dc.DrawGeometry(null, Base, path);
        for (int i = 1; i < _curve.Length; i++)
        {
            var a = _curve[i - 1];
            var b = _curve[i];
            dc.DrawLine(Source, new(X(i - 1), Y(a.Source)), new(X(i), Y(b.Source)));
            dc.DrawLine(b.Glide ? Auto : Manual, new(X(i - 1), Y(a.Heard)), new(X(i), Y(b.Heard)));
        }
        if (At >= _from && At <= _to)
        {
            double x = Bounds.Width * (At - _from) / (_to - _from);
            dc.DrawLine(CursorLine, new(x, 0), new(x, Bounds.Height));
        }
    }
}

internal sealed partial class MainWindow
{
    private async void ResetProjectTempo(bool clear)
    {
        if (_export != null || _document.IsEditing) { Say("Finish the current operation first."); return; }
        if (_document.Mix.Clips.Count < 128) { _document.ResetTempo(null, clear); return; }
        using var task = new CancellationTokenSource();
        _export = task;
        WorkBar.Value = 0;
        WorkBar.IsVisible = CancelButton.IsVisible = true;
        ShowSetlistButtons();
        var progress = new Progress<double>(p =>
        {
            if (_export != task) return;
            WorkBar.Value = p;
            Say($"Resetting tempo   {p:P0}");
        });
        try
        {
            await _document.ResetLargeMix(clear, ((IProgress<double>)progress).Report, task.Token);
        }
        catch (OperationCanceledException) { Say("Tempo reset cancelled. Timeline unchanged."); }
        catch (InvalidOperationException e) { Say(e.Message); }
        finally
        {
            _export = null;
            WorkBar.IsVisible = CancelButton.IsVisible = false;
            ShowSetlistButtons();
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal enum NavigatorMode { Timeline, Tempo, Energy, Loudness, DJ, AudioCheck }

/// <summary>A whole-set view in the horizontal scroll track. Motion uses cached time ranges, never PCM.</summary>
internal sealed partial class MixNavigator : Control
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

    private Mix? _mix;
    private NavigatorMode _mode;
    internal NavigatorMode CurrentMode => _mode;
    private MixSample[]? _profile;
    private Sid.TuneAnalysis?[] _analysis = [];
    internal bool AnalysisChanged(Mix mix)
    {
        if (mix.Clips.Count != _analysis.Length) return true;
        for (int i = 0; i < _analysis.Length; i++)
            if (!ReferenceEquals(_analysis[i], mix.Clips[i].Analysis)) return true;
        return false;
    }
    private Size _graphSize;
    private readonly List<PolylineGeometry> _lines = [];
    private readonly List<(IBrush Ink, Rect Area)> _flags = [];
    private static readonly IBrush Quiet = Brush.Parse("#80857BDC");
    private static readonly Pen[] Pens = [new(Brushes.Transparent), new(Brush.Parse("#5CE1FF"), 2),
        new(Brush.Parse("#7DF09A"), 2), new(Brush.Parse("#FFC04A"), 2)];

    public MixNavigator()
    {
        var menu = new ContextMenu();
        foreach (var mode in Enum.GetValues<NavigatorMode>())
        {
            var item = new MenuItem { Header = mode == NavigatorMode.AudioCheck ? "Audio Check" : mode.ToString() };
            item.Click += (_, _) =>
            {
                Switch(mode);
                if (mode == NavigatorMode.AudioCheck && !Measured) RequestScan?.Invoke();
            };
            menu.Items.Add(item);
        }
        var scan = new MenuItem { Header = "Measure whole mix…" };
        scan.Click += (_, _) => RequestScan?.Invoke();
        menu.Items.Add(new Separator());
        menu.Items.Add(scan);
        var review = new MenuItem { Header = "Guided audio check…" };
        review.Click += (_, _) => RequestAudioReview?.Invoke();
        menu.Items.Add(review);
        ContextMenu = menu;
    }

    internal void Switch(NavigatorMode mode)
    {
        _mode = mode;
        Height = mode is NavigatorMode.DJ or NavigatorMode.AudioCheck ? 32 : 17;
        _dj = null;
        _graphSize = default;
        InvalidateVisual();
    }

    private (double Low, double High) _goalRange;

    private void Plot(DrawingContext context)
    {
        if (_mix is null || _duration <= 0) return;
        _profile ??= MixSample.Profile(_mix, _duration);
        if (_graphSize != Bounds.Size)
        {
            _graphSize = Bounds.Size;
            _lines.Clear();
            _flags.Clear();
            double w = Bounds.Width / _profile.Length;
            double low = _mode == NavigatorMode.Loudness ? -50 : 0;
            double high = _mode == NavigatorMode.Energy ? 1 : 0;
            if (_mode == NavigatorMode.Energy && _mix.Options?.Energy != null)
            {
                double?[] values = [.. _mix.Clips.Select(c => EnergyGoal.Activity(c, c.Out))];
                _goalRange = (values.Min() ?? 0, values.Max() ?? 1);
            }
            if (_mode == NavigatorMode.Tempo)
            {
                var tempos = _profile.Select(s => s.Bpm).OfType<double>().ToArray();
                low = tempos.DefaultIfEmpty(50).Min() - 3;
                high = tempos.DefaultIfEmpty(180).Max() + 3;
            }
            List<Point> points = [];
            void Finish()
            {
                if (points.Count > 1) _lines.Add(new PolylineGeometry(points, false));
                points = [];
            }
            int quiet = -1;
            for (int i = 0; i < _profile.Length; i++)
            {
                var sample = _profile[i];
                if (sample.Quiet && quiet < 0) quiet = i;
                if (quiet >= 0 && (!sample.Quiet || i == _profile.Length - 1))
                {
                    _flags.Add((Quiet, new Rect(w * quiet, 2, Math.Max(1, w * (i - quiet)), Bounds.Height - 4)));
                    quiet = -1;
                }
                if (sample.Jump) _flags.Add((Alert, new Rect(w * i - 1, 2, 2, Bounds.Height - 4)));
                double? value = _mode switch
                {
                    NavigatorMode.Tempo => sample.Bpm,
                    NavigatorMode.Energy => sample.Energy,
                    _ => sample.Loudness
                };
                if (value is double v)
                    points.Add(new Point((i + 0.5) * w, 2 + (Bounds.Height - 4) * Math.Clamp((high - v) / (high - low), 0, 1)));
                else if (points.Count > 0) Finish();
            }
            Finish();
        }
        foreach (var flag in _flags) context.FillRectangle(flag.Ink, flag.Area);
        foreach (var line in _lines) context.DrawGeometry(null, Pens[(int)_mode], line);
        if (_mode == NavigatorMode.Energy && _mix.Options?.Energy is { } goal)
            EnergyChart.DrawGoal(context, Bounds.Size, goal, _goalRange.Low, _goalRange.High);
    }

    public void ShowMix(Mix mix, IReadOnlyList<TransitionInfo> transitions, long revision = 0)
    {
        _revision = revision;
        _duration = AutoMix.Duration(mix.Clips);
        _mix = mix;
        _analysis = [.. mix.Clips.Select(clip => clip.Analysis)];
        _profile = null;
        _graphSize = default;
        _blocks = [.. mix.Clips.Select((c, i) => new Block(c.Start, MixPlan.EndOf(c), c.Lane,
            Colours.Tunes[Math.Abs((c.Colour ?? i) % Colours.Tunes.Length)].Wave))];
        _dj = null;
        _hasThird = _blocks.Any(b => b.Lane >= 2);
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
        int lanes = _hasThird ? 3 : 2;
        double height = (h - 3) / lanes - 1;
        if (_mode == NavigatorMode.DJ) DrawDj(context);
        else if (_mode == NavigatorMode.AudioCheck) DrawAudio(context);
        else if (_mode != NavigatorMode.Timeline) Plot(context);
        else foreach (var b in _blocks)
        {
            double x = X(b.Start);
            context.FillRectangle(b.Colour, new Rect(x, 2 + Math.Clamp(b.Lane, 0, lanes - 1) * (height + 1), Math.Max(1, X(b.End) - x), height));
        }
        if (_range is { } range)
            context.FillRectangle(Selection, new Rect(X(range.From), 0, Math.Max(0, X(range.To) - X(range.From)), h));
        double left = Math.Min(w - 3, X(_left)), right = Math.Max(left + 3, X(_left + _width));
        if (left > 0) context.FillRectangle(Shade, new Rect(0, 0, left, h));
        if (right < w) context.FillRectangle(Shade, new Rect(right, 0, w - right, h));
        if (_mode != NavigatorMode.AudioCheck)
        {
            foreach (var marker in _markers)
                context.FillRectangle(Colours.Tunes[Math.Abs(marker.Colour % Colours.Tunes.Length)].Title,
                    new Rect(Math.Clamp(X(marker.At) - 1, 0, w - 2), 0, 2, h - 4));
            foreach (double warning in _warnings)
                context.FillRectangle(Alert, new Rect(Math.Clamp(X(warning) - 2, 0, w - 4), h - 5, 4, 5));
        }
        else DrawCaption(context);
        context.DrawRectangle(null, Border, new Rect(left + 0.5, 0.5, right - left - 1, h - 1), 2, 2);
        context.FillRectangle(Brushes.White, new Rect(Math.Clamp(X(_position) - 1, 0, w - 2), 0, 2, h));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_duration <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        _doubleClick = e.ClickCount == 2;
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
        if (!_pressed)
        {
            string hint = "Click to seek, drag to pan. Right-click for DJ, tempo, energy, loudness or Audio Check.";
            if (_mode == NavigatorMode.AudioCheck) hint = AudioHint(e.GetPosition(this));
            else if (_mode == NavigatorMode.DJ)
            {
                var point = e.GetPosition(this);
                var item = FindDj(point);
                hint = item == null ? "DJ · Click a lane to select a tune or sample. Gold marks Must Play, red marks conflicts." :
                    $"{TimelineView.Clock(At(point.X), true)}   ·   {item.Label}   ·   {item.Clip.Title}";
            }
            else if (_mode != NavigatorMode.Timeline && _profile is { Length: > 0 })
            {
                double at = At(e.GetPosition(this).X);
                var sample = _profile[Math.Clamp((int)(at / _duration * _profile.Length), 0, _profile.Length - 1)];
                string value = _mode switch
                {
                    NavigatorMode.Tempo when sample.Bpm is double bpm => $"{bpm:0.#} BPM",
                    NavigatorMode.Energy when sample.Energy is double energy => $"SID activity {energy:P0}",
                    NavigatorMode.Loudness when sample.Loudness is double level => $"≈ {level:0.#} LUFS before effects",
                    _ => "No measurement"
                };
                if (_mode == NavigatorMode.Energy && _mix?.Options?.Energy is { } goal)
                    value += $"   ·   Relative goal {goal.At(at / _duration):P0} (dashed)";
                hint = $"{TimelineView.Clock(at, true)}   ·   {value}{(sample.Quiet ? "   ·   Quiet" : "")}{(sample.Jump ? "   ·   Tempo jump" : "")}";
            }
            ToolTip.SetTip(this, hint);
            return;
        }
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
            var point = e.GetPosition(this);
            double at = At(point.X);
            if (_mode == NavigatorMode.DJ && FindDj(point) is { } item)
            {
                at = Math.Clamp(at, item.Start, item.End);
                Chosen?.Invoke(item.Clip);
            }
            var issue = _mode == NavigatorMode.AudioCheck ? FindIssue(point) : null;
            if (issue != null) at = Math.Clamp(issue.At, 0, _duration);
            Pan(at - _width / 2);
            if (issue != null && _doubleClick) LoopIssue?.Invoke(issue);
            else JumpTo?.Invoke(at);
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

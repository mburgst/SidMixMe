using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal enum EditMode { Move, Volume, Tempo, Loop, Bass, Mid, Treble, Filter }

/// <summary>
/// The timeline: lanes with clips, each clip a header for the whole tune and a strip
/// for every voice. It draws itself and does the mouse work; the playhead is another
/// control on top, so that playing does not redraw all of this.
/// </summary>
internal sealed partial class TimelineView : Control
{
    public const double RulerHeight = 26;
    private const double TitleHeight = 18, EmptyLane = 60;
    private const double Grip = 6, PointRadius = 4.5, ButtonSize = 16;
    private const double MaxVolume = 1.25, MaxBand = 2, MinTempo = 0.5, MaxTempo = 2;

    private static readonly IBrush Back = Brush.Parse(Colours.Ground), LaneBack = Brush.Parse("#181B21"), StripBack = Brush.Parse("#60101217"),
        Text = Brush.Parse(Colours.Text), Soft = Brush.Parse(Colours.Soft), Accent = Brush.Parse(Colours.Accent), Dark = Brush.Parse(Colours.Panel), Ink = Brush.Parse("#0E1116"),
        MuteOn = Brush.Parse(Colours.Bad), SoloOn = Brush.Parse(Colours.Warning), ButtonBack = Brush.Parse(Colours.Outline), Cue = Brush.Parse("#FFFFFF"), ErrorText = Brush.Parse(Colours.Bad);
    private static readonly Color LoopColour = Colours.OfMode(EditMode.Loop);
    private static readonly IBrush LoopBrush = new SolidColorBrush(LoopColour), LoopFill = new SolidColorBrush(LoopColour, 0.32), RepeatFill = new SolidColorBrush(LoopColour, 0.13);
    private static readonly Pen Line = new(Brush.Parse(Colours.Outline)), BeatLine = new(Brush.Parse("#26FFFFFF")), BarLine = new(Brush.Parse("#5CFFFFFF")),
        LoopPen = new(LoopBrush, 1.5), SelectedPen = new(Brush.Parse("#FFFFFF"), 1.6), UnityPen = new(Brush.Parse("#60FFFFFF"), 1, DashStyle.Dash),
        CuePen = new(Cue, 1.2), CurveEdge = new(Brush.Parse("#C0101217"), 4.5), PointEdge = new(Brush.Parse("#101217"), 1.5);
    private static readonly Typeface Face = new("Inter, $Default");

    private enum Drag { None, Clip, TrimLeft, TrimRight, Point, LoopNew, LoopFrom, LoopTo, LoopEnd, Playhead, Pan, Highlight, Range, Marquee }
    private Rect? _marquee;
    private TimelineBlock? _dragGroup;
    private bool _extend, _moved;
    private MixRange? _previewRange;
    private string? _rulerHint;
    private static readonly IBrush RangeFill = Brush.Parse("#254CB8FF");
    public event Action<double>? RangeRequested;

    /// <param name="Track">-1 for the header.</param>
    private readonly record struct Hit(Clip Clip, int Track, Rect Strip);

    private MixDocument? _document;
    private double _scale = 12, _offsetX, _offsetY;
    private Drag _drag;
    private Clip? _clip;
    private int _track;
    private Point _pressed;
    private double _grabbed, _anchor, _originalStart, _originalIn, _originalOut;
    private int _originalLane;
    private Curve? _curve;
    private CurvePoint? _point;
    private double? _dropAt;
    private int _dropLane;

    public MixDocument? Document
    {
        get => _document;
        set
        {
            if (_document != null) _document.Changed -= InvalidateViewport;
            _document = value;
            if (value != null) value.Changed += InvalidateViewport;
            InvalidateViewport();
        }
    }
    public EditMode Mode { get; private set; }
    public bool SnapToBeat { get; set; } = true;

    private string? _voiceOf;
    private int _voice = -1;

    /// <summary>
    /// The voice of the chosen tune that keys work on, or -1 for the tune as a whole.
    /// Only where voices have something of their own: their volume and their loops.
    /// </summary>
    public int Voice => Mode is EditMode.Volume or EditMode.Loop && _document?.Selected is { } clip && clip.Id == _voiceOf && _voice < clip.Tracks.Count ? _voice : -1;

    /// <summary>Goes on to the next voice and after the last one back to the whole tune.</summary>
    public string ChooseVoice(Clip clip, int direction)
    {
        if (Mode is not (EditMode.Volume or EditMode.Loop))
            return "Voices have a volume and loops of their own: press 2 or 4 first.";
        int[] all = [-1, .. Enumerable.Range(0, clip.Tracks.Count).Where(i => IsShown(clip, i))];
        int next = all[(Array.IndexOf(all, Voice) + direction + all.Length) % all.Length];
        (_voiceOf, _voice) = (clip.Id, next);
        // A multi-SID tune can be taller than the viewport. Follow the selected
        // strip while keeping the part of the tune being edited in view.
        Reveal(Strips(clip, Area(clip)).First(s => s.Track == next).Strip, showStart: false);
        return next < 0 ? $"{clip.Title}, the whole tune." : $"{clip.Title}, {VoiceName(clip, next)}.";
    }

    private static string VoiceName(Clip clip, int track) =>
        (track % 4 == 3 ? "samples" : $"voice {track % 4 + 1}") + (clip.Tracks.Count > Mixing.Clip.TracksPerChip ? $" of chip {track / 4 + 1}" : "");

    /// <summary>Where the playhead stands, for snapping to it.</summary>
    private double _playhead;
    public double Playhead
    {
        get => _playhead;
        set
        {
            if (_playhead == value) return;
            _playhead = value;
            UpdateTempos();
        }
    }

    /// <summary>Seconds at the left edge.</summary>
    public double OffsetX { get => _offsetX; set { _offsetX = Math.Max(0, value); Moved(); } }
    public double OffsetY { get => _offsetY; set { _offsetY = Math.Max(0, value); Moved(); } }

    /// <summary>Pixels for a second.</summary>
    public double Scale => _scale;

    public event Action? ViewChanged;
    public event Action<double>? SeekRequested;
    public event Action<string>? Hint;

    /// <summary>A right-click that has removed nothing: the clip, if one was hit, and the second of the timeline.</summary>
    public event Action<Clip?, double>? MenuRequested;

    private readonly DispatcherTimer _edge = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private Point _pointer;
    private bool _free;
    private Vector _panned;

    public TimelineView()
    {
        ClipToBounds = true;
        Focusable = true;
        SizeChanged += (_, _) => InvalidateViewport();
        _edge.Tick += (_, _) => ScrollAtEdge();
    }

    private void Moved()
    {
        InvalidateViewport();
        ViewChanged?.Invoke();
    }

    public void SetMode(EditMode mode)
    {
        Mode = mode;
        InvalidateVisual();
        Hint?.Invoke(mode switch
        {
            EditMode.Volume => "Volume: click a tune's header or a voice to set a point, drag it, right-click removes it.",
            EditMode.Tempo => "Tempo · Cyan circles are manual, amber squares automatic. Drag to edit, right-click to remove.",
            EditMode.Bass or EditMode.Mid or EditMode.Treble => $"{mode}: click a tune's header to set a point, drag it to the bottom to take the {mode.ToString().ToLowerInvariant()} out, right-click removes it.",
            EditMode.Filter => "Filter: click a tune's header to set a point. Below the middle the treble goes, above it the bass. Right-click removes it.",
            EditMode.Loop => "Loop: drag across a voice, or across the header for the whole tune. Drag its edges and its end, right-click removes it.",
            _ => "Ctrl-click selects tunes, Alt-drag across a header creates Must Play. Shift-drag bypasses snapping."
        });
    }

    public void Zoom(double factor, double atX)
    {
        double seconds = _offsetX + atX / _scale;
        _scale = Math.Clamp(_scale * factor, 0.5, 2000);
        _offsetX = Math.Max(0, seconds - atX / _scale);
        Moved();
    }

    /// <summary>Scrolls as little as needed to have a clip in view.</summary>
    public void Reveal(Clip clip) => Reveal(Area(clip), showStart: true);

    private void Reveal(Rect area, bool showStart)
    {
        if ((showStart ? area.X < 0 : area.Right <= 0) || area.X > Bounds.Width - 60)
            _offsetX = Math.Max(0, ToSeconds(area.X - 40));
        if (area.Y < RulerHeight || area.Bottom > Bounds.Height)
        {
            double margin = Math.Clamp((Bounds.Height - RulerHeight - area.Height) / 2, 0, 4);
            double top = area.Y - RulerHeight - margin;
            double bottom = area.Bottom - Bounds.Height + margin;
            // If both edges cannot fit, keep the header just below the ruler.
            double by = area.Y < RulerHeight ? top : Math.Min(top, bottom);
            _offsetY = Math.Clamp(_offsetY + by, 0, Math.Max(0, ContentHeight - Bounds.Height));
        }
        Moved();
    }

    public void ZoomToFit()
    {
        double length = _document?.Mix.Clips.Select(MixPlan.EndOf).DefaultIfEmpty(60).Max() ?? 60;
        _scale = Math.Clamp((Bounds.Width - 20) / length, 0.5, 2000);
        _offsetX = 0;
        Moved();
    }

    public double ToX(double seconds) => (seconds - _offsetX) * _scale;
    public double ToSeconds(double x) => _offsetX + x / _scale;

    // ---- layout ----------------------------------------------------------------

    // Fit two three-voice decks where possible. Leave at least 14 px for editing
    // each curve and the full 16 px hit targets for mute and solo.
    private double LaneBudget => Math.Floor((Bounds.Height - RulerHeight - 4) / 2);
    internal double LaneGap => LaneBudget >= 144 ? 8 : 4;
    internal double StripHeight => Math.Clamp(Math.Floor((LaneBudget - LaneGap) / 5), 18, 28);
    internal double HeaderHeight => Math.Clamp(LaneBudget - LaneGap - 3 * StripHeight, 36, 52);

    private double HeightOf(Clip clip)
    {
        int shown = 0;
        for (int i = 0; i < clip.Tracks.Count; i++)
            if (IsShown(clip, i)) shown++;
        return HeaderHeight + shown * StripHeight;
    }

    /// <summary>Do not retain references to tunes from every project ever opened.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Clip, bool[]> SamplesOf = new();

    private static bool IsShown(Clip clip, int track) =>
        track % Mixing.Clip.TracksPerChip != 3 || SamplesOf.TryGetValue(clip, out bool[]? has) && track / 4 < has.Length && has[track / 4];

    private int LaneCount => (_document?.Mix.Clips.Select(c => c.Lane).DefaultIfEmpty(-1).Max() ?? -1) + 2;

    private double LaneHeight(int lane) =>
        (_document?.Mix.Clips.Where(c => c.Lane == lane).Select(HeightOf).DefaultIfEmpty(EmptyLane).Max() ?? EmptyLane) + LaneGap;

    private double LaneTop(int lane) => RulerHeight + 4 - _offsetY + Enumerable.Range(0, lane).Sum(LaneHeight);

    private int LaneAt(double y)
    {
        int lane = 0;
        while (lane < LaneCount - 1 && y >= LaneTop(lane + 1))
            lane++;
        return lane;
    }

    /// <summary>The height of all lanes, for the scroll bar.</summary>
    public double ContentHeight => RulerHeight + 4 + Enumerable.Range(0, LaneCount).Sum(LaneHeight);

    private Rect Area(Clip clip)
    {
        double left = ToX(clip.Start);
        return new Rect(left, LaneTop(clip.Lane), Math.Max(4, ToX(MixPlan.EndOf(clip)) - left), HeightOf(clip));
    }

    private IEnumerable<(int Track, Rect Strip)> Strips(Clip clip, Rect area)
    {
        yield return (-1, new Rect(area.X, area.Y, area.Width, HeaderHeight));
        double y = area.Y + HeaderHeight;
        for (int i = 0; i < clip.Tracks.Count; i++)
        {
            if (!IsShown(clip, i))
                continue;
            yield return (i, new Rect(area.X, y, area.Width, StripHeight));
            y += StripHeight;
        }
    }

    /// <summary>The part of a strip that holds waveform and curve.</summary>
    private static Rect Plot(int track, Rect strip) => track < 0
        ? new Rect(strip.X, strip.Y + TitleHeight, strip.Width, strip.Height - TitleHeight - 2)
        : new Rect(strip.X, strip.Y + 2, strip.Width, strip.Height - 4);

    /// <summary>Mute and solo stay in view when the clip begins left of the window.</summary>
    private (Rect Mute, Rect Solo) Buttons(Rect strip)
    {
        double x = Math.Max(strip.X, 0) + 5, y = strip.Y + (strip.Height > HeaderHeight - 1 ? 2 : (strip.Height - ButtonSize) / 2);
        return (new Rect(x, y, ButtonSize, ButtonSize), new Rect(x + ButtonSize + 3, y, ButtonSize, ButtonSize));
    }

    private Hit? HitTest(Point at)
    {
        if (_document is null || at.Y < RulerHeight)
            return null;
        // Painting and pointer input use the same visible rectangles, with
        // the selected clip on top. Never scan hidden lanes for a hover.
        var visible = Viewport().Visible;
        for (int i = visible.Count - 1; i >= 0; i--)
        {
            var (clip, area) = visible[i];
            if (!area.Inflate(new Thickness(Grip / 2, 0)).Contains(at))
                continue;
            foreach ((int track, Rect strip) in Strips(clip, area))
                if (at.Y >= strip.Y && at.Y < strip.Bottom)
                    return new Hit(clip, track, strip);
        }
        return null;
    }

    internal Clip? ClipAt(Point at) => HitTest(at)?.Clip;

    private sealed class Layout
    {
        public readonly List<(Clip Clip, Rect Area)> Visible = [];
        public readonly List<Rect> Lanes = [];
        public bool Solo;
        public bool Dirty = true;
    }
    private readonly Layout _layout = new();

    private void InvalidateViewport()
    {
        _layout.Dirty = true;
        InvalidateVisual();
    }

    private Layout Viewport()
    {
        if (!_layout.Dirty || _document == null) return _layout;
        _layout.Dirty = false;
        _layout.Visible.Clear();
        _layout.Lanes.Clear();
        _layout.Solo = false;
        int count = Math.Min(LaneCount, 1 + (int)Math.Ceiling((Bounds.Height + _offsetY) / Math.Min(HeaderHeight, EmptyLane)));
        var top = new double[Math.Max(0, count)];
        foreach (Clip clip in _document.Mix.Clips)
        {
            _layout.Solo |= clip.Solo;
            if ((uint)clip.Lane < top.Length) top[clip.Lane] = Math.Max(top[clip.Lane], HeightOf(clip));
        }
        double y = RulerHeight + 4 - _offsetY;
        for (int lane = 0; lane < count; lane++)
        {
            double height = top[lane] == 0 ? EmptyLane : top[lane];
            top[lane] = y;
            if (y + height > RulerHeight && y < Bounds.Height)
                _layout.Lanes.Add(new Rect(0, y, Bounds.Width, height));
            y += height + LaneGap;
        }
        (Clip Clip, Rect Area)? selected = null;
        foreach (Clip clip in _document.Mix.Clips)
        {
            if ((uint)clip.Lane >= top.Length || top[clip.Lane] >= Bounds.Height) continue;
            double left = ToX(clip.Start);
            if (left > Bounds.Width + Grip) continue;
            // Even the slowest permitted playback cannot reach the viewport.
            if (left + Math.Max(4, _scale * (clip.Out - clip.In) / TimeMap.MinTempo) < -Grip) continue;
            double height = HeightOf(clip);
            if (top[clip.Lane] + height <= RulerHeight) continue;
            var area = new Rect(left, top[clip.Lane], Math.Max(4, ToX(MixPlan.EndOf(clip)) - left), height);
            if (area.Right < -Grip) continue;
            if (clip.Id == _document.SelectedId) selected = (clip, area);
            else _layout.Visible.Add((clip, area));
        }
        if (selected is { } last) _layout.Visible.Add(last);
        return _layout;
    }

    // ---- drawing ----------------------------------------------------------------

    public override void Render(DrawingContext context)
    {
        _tempos.Clear();
        _badges.Clear();
        context.FillRectangle(Back, new Rect(Bounds.Size));
        if (_document is null)
            return;

        var layout = Viewport();
        foreach (var lane in layout.Lanes) context.FillRectangle(LaneBack, lane);
        _currentWaves.Clear();
        foreach (var (clip, area) in layout.Visible)
            if (area.Right >= 0 && area.X <= Bounds.Width)
                DrawClip(context, clip, area, layout.Solo);
        (_currentWaves, _lastWaves) = (_lastWaves, _currentWaves);
        _currentWaves.Clear();
        if (_dropAt is double drop)
            context.DrawRectangle(LoopFill, LoopPen, new Rect(ToX(drop), LaneTop(_dropLane), 120, HeaderHeight));
        if (_marquee is { } areaToSelect)
            context.DrawRectangle(RangeFill, SelectedPen, areaToSelect);
        DrawRuler(context);
    }

    private void DrawRuler(DrawingContext context)
    {
        context.FillRectangle(Dark, new Rect(0, 0, Bounds.Width, RulerHeight));
        if ((_previewRange ?? _document!.Mix.Range)?.Within(_document!.Player.Plan.Length) is { } range)
        {
            double left = ToX(range.From), right = ToX(range.To);
            if (right > 0 && left < Bounds.Width)
            {
                var span = new Rect(Math.Max(0, left), 0, Math.Min(Bounds.Width, right) - Math.Max(0, left), Bounds.Height);
                context.FillRectangle(RangeFill, span);
                context.FillRectangle(Accent, new Rect(span.X, 0, span.Width, 2));
            }
        }
        double[] steps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600];
        double step = steps.FirstOrDefault(s => s * _scale >= 70, 1200);
        for (double at = Math.Floor(_offsetX / step) * step; ToX(at) < Bounds.Width; at += step)
        {
            double x = Math.Round(ToX(at)) + 0.5;
            context.DrawLine(Line, new Point(x, 12), new Point(x, RulerHeight));
            FormattedText label = Format(Clock(at, step < 1), 11, Soft);
            if (x + 4 >= 0 && x + 4 + label.Width <= Bounds.Width)
                context.DrawText(label, new Point(x + 4, 5));
        }
        context.DrawLine(Line, new Point(0, RulerHeight), new Point(Bounds.Width, RulerHeight));
        foreach (var marker in _document!.Mix.Markers)
        {
            double x = ToX(marker.At);
            if (x < -5 || x > Bounds.Width + 5) continue;
            var ink = Colours.Tunes[marker.Colour].Wave;
            context.FillRectangle(ink, new Rect(x - 0.5, 0, 1, RulerHeight));
            context.FillRectangle(ink, new Rect(x - 4, RulerHeight - 5, 8, 5));
            if (marker.Anchor is not null) context.FillRectangle(Dark, new Rect(x - 2, RulerHeight - 4, 4, 3));
        }
    }

    public static string Clock(double seconds, bool tenths)
    {
        long all = (long)Math.Round(seconds * 10);
        return $"{all / 600}:{all / 10 % 60:00}{(tenths ? $".{all % 10}" : "")}";
    }

    private void DrawClip(DrawingContext context, Clip clip, Rect area, bool anySolo)
    {
        bool selected = _document!.IsSelected(clip);
        ClipSound sound = _document.Stems.InspectTimeline(clip, out StemSet? original);
        if (original is { } stems)
        {
            if (!SamplesOf.TryGetValue(clip, out var previous) || previous != stems.HasSamples)
            {
                SamplesOf.AddOrUpdate(clip, stems.HasSamples);
                if (!_layout.Dirty && (previous?.Any(x => x) == true || stems.HasSamples.Any(x => x)))
                {
                    // This is a render callback. Mark layout stale now, then
                    // schedule one repaint after the current pass finishes.
                    _layout.Dirty = true;
                    Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Background);
                }
            }
            stems.UpdatePeaks();
        }

        using DrawingContext.PushedState _ = context.PushClip(new RoundedRect(area, 5));
        Colours.Tune colours = Colours.OfClip(_document.Mix, clip);
        context.FillRectangle(selected ? colours.SelectedBack : colours.Back, area);
        var time = new TimeMap(clip.Speed, clip.Tempo);
        double heardIn = time.ToHeard(clip.In);
        bool voiceSolo = clip.Tracks.Any(t => t.Solo);
        bool clipOn = !clip.Mute && (!anySolo || clip.Solo);

        foreach ((int track, Rect strip) in Strips(clip, area))
        {
            Rect plot = Plot(track, strip);
            if (track >= 0)
                context.FillRectangle(StripBack, plot);
            Track? voice = track < 0 ? null : clip.Tracks[track];
            bool on = clipOn && (voice is null || !voice.Mute && (!voiceSolo || voice.Solo));
            if (original is not null)
                DrawWave(context, clip, time, heardIn, original, track, plot, !on ? colours.Off : CurveOf(clip, track) is null ? colours.Wave : colours.Dimmed);
        }
        DrawBeats(context, clip, time, heardIn, area);
        foreach ((int track, Rect strip) in Strips(clip, area))
        {
            DrawLoop(context, clip, time, heardIn, track, Plot(track, strip));
            DrawCurve(context, clip, time, heardIn, track, Plot(track, strip));
            DrawLabels(context, clip, track, strip, sound, colours, time);
            if (selected && track >= 0 && track == Voice)
                context.DrawRectangle(null, SelectedPen, strip.Deflate(new Thickness(1.5, 1)));
        }
        foreach (double cue in clip.Cues.Where(c => c >= clip.In && c <= clip.Out))
        {
            double x = Math.Round(ToX(clip.Start + time.ToHeard(cue) - heardIn)) + 0.5;
            context.DrawLine(CuePen, new Point(x, area.Y + TitleHeight), new Point(x, area.Bottom));
            context.DrawGeometry(Cue, null, new PolylineGeometry([new Point(x - 5, area.Y + TitleHeight - 1), new Point(x + 5, area.Y + TitleHeight - 1), new Point(x, area.Y + TitleHeight + 7)], true));
        }
        if (clip.HotCues is { } cues)
            foreach (var cue in cues)
            {
                double at = clip.ArrangedCue(cue);
                if (at < clip.In || at >= clip.Out) continue;
                double x = Math.Round(ToX(clip.Start + time.ToHeard(at) - heardIn));
                var ink = Colours.Tunes[cue.Colour].Title;
                context.FillRectangle(ink, new Rect(x, area.Y + TitleHeight, 1, area.Height - TitleHeight));
                context.FillRectangle(ink, new Rect(x - 3, area.Y + TitleHeight, 7, 7));
                if (selected && cue.Kind != HotCueKind.Auto)
                {
                    string role = cue.Kind switch { HotCueKind.MixIn => "IN", HotCueKind.MixOut => "OUT", _ => cue.Kind.ToString() };
                    var label = Format($"{(char)('A' + cue.Slot)} {role}", 10, ink);
                    if (x + 7 + label.Width < area.Right)
                    {
                        context.FillRectangle(Dark, new Rect(x + 4, area.Y + TitleHeight, label.Width + 4, label.Height));
                        context.DrawText(label, new Point(x + 6, area.Y + TitleHeight));
                    }
                }
            }
        PaintHighlights(context, clip, area);
        if (selected)
            context.DrawRectangle(null, SelectedPen, new RoundedRect(area.Deflate(0.75), 5));
    }

    /// <summary>The clip as it is before tempo and loops: the waveform is drawn from that.</summary>
    internal static Clip Plain(Clip clip) => new() { File = clip.File, Song = clip.Song, Length = clip.Length, Title = clip.Title, Sound = clip.Sound };

    // Retain geometry only for immutable stems from the previous viewport.
    // Fader, palette and selection changes repaint with a new brush but do
    // not resample the waveform. The exact tempo points are compared too.
    private readonly record struct WaveKey(StemSet Stems, Rect Plot, double Width, double Offset,
        double Scale, double Start, double In, double Out, double Length, double Speed,
        TuneLoop? Loop, VoiceLoop? Voice);
    private sealed record WavePath(WaveKey Key, CurvePoint[] Tempo, StreamGeometry Geometry);
    private Dictionary<(Clip, int), WavePath> _currentWaves = [], _lastWaves = [];

    private void DrawWave(DrawingContext context, Clip clip, TimeMap time, double heardIn, StemSet stems, int track, Rect plot, IBrush brush)
    {
        int from = (int)Math.Max(plot.X, 0), to = (int)Math.Min(plot.Right, Bounds.Width);
        if (to <= from)
            return;
        VoiceLoop? loop = track < 0 ? null : clip.Tracks[track].Loop;
        var key = new WaveKey(stems, plot, Bounds.Width, _offsetX, _scale, clip.Start, clip.In,
            clip.Out, clip.Length, clip.Speed, clip.Loop, loop);
        if (!stems.IsLive && _lastWaves.TryGetValue((clip, track), out var cached) &&
            key == cached.Key && clip.Tempo.Points.SequenceEqual(cached.Tempo))
        {
            _currentWaves[(clip, track)] = cached;
            context.DrawGeometry(brush, null, cached.Geometry);
            return;
        }
        Piece[] pieces = Arrangement.Of(clip, loop);
        double middle = plot.Center.Y, half = plot.Height / 2;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            double At(int x) => time.ToArranged(ToSeconds(x) - clip.Start + heardIn);
            int current = 0;
            double at = At(from);
            for (int x = from; x < to; x++)
            {
                double next = At(x + 1), height = 0;
                // A pixel can span multiple loop seams. Walk the pieces once.
                while (current < pieces.Length && pieces[current].To <= at) current++;
                for (int p = current; p < pieces.Length && pieces[p].From < next; p++)
                {
                    Piece piece = pieces[p];
                    if (piece.Source < 0) continue;
                    double begin = piece.Source + Math.Max(0, at - piece.From);
                    double end = piece.Source + Math.Min(piece.To, next) - piece.From;
                    if (end > begin) height = Math.Max(height, Peak(stems, track, begin, end) * half);
                }
                if (height >= 0.4)
                {
                    path.BeginFigure(new Point(x, middle - height), true);
                    path.LineTo(new Point(x + 1, middle - height));
                    path.LineTo(new Point(x + 1, middle + height));
                    path.LineTo(new Point(x, middle + height));
                    path.EndFigure(true);
                }
                at = next;
            }
        }
        if (!stems.IsLive && _currentWaves.Count < 512)
            _currentWaves[(clip, track)] = new(key, [.. clip.Tempo.Points], geometry);
        context.DrawGeometry(brush, null, geometry);
    }

    internal static double Peak(StemSet stems, int track, double from, double to)
    {
        int first = (int)(from * StemSet.PeaksPerSecond), last = Math.Max(first, (int)(to * StemSet.PeaksPerSecond) - 1);
        double Of(int index) => stems.RangePeak(index, first, last + 1) / 32768.0;

        // One voice reaches about a third of what a chip can give.
        if (track >= 0)
            return track < stems.TrackCount ? Math.Min(1, Of(track) * 2.6) : 0;
        double sum = 0;
        for (int i = 0; i < stems.TrackCount; i++)
            sum += Of(i);
        return Math.Min(1, sum * 1.1 / (stems.TrackCount / Mixing.Clip.TracksPerChip));
    }

    private void DrawBeats(DrawingContext context, Clip clip, TimeMap time, double heardIn, Rect area)
    {
        if (clip.Bpm is not double bpm)
            return;
        double beat = 60 / bpm;
        if (beat * _scale / time.TempoAt(clip.In) < 7)
            return;
        double left = time.ToArranged(ToSeconds(Math.Max(0, area.X)) - clip.Start + heardIn);
        double right = time.ToArranged(ToSeconds(Math.Min(Bounds.Width, area.Right)) - clip.Start + heardIn);
        foreach ((double line, long number) in Beats.Lines(clip, left, right))
        {
            double x = Math.Round(ToX(clip.Start + time.ToHeard(line) - heardIn)) + 0.5;
            context.DrawLine(number % 4 == 0 ? BarLine : BeatLine, new Point(x, area.Y + TitleHeight), new Point(x, area.Bottom));
        }
    }

    private void DrawLoop(DrawingContext context, Clip clip, TimeMap time, double heardIn, int track, Rect plot)
    {
        if (LoopOf(clip, track) is not (double from, double to, double end))
            return;
        double X(double arranged) => ToX(clip.Start + time.ToHeard(arranged) - heardIn);
        context.FillRectangle(LoopFill, new Rect(new Point(X(from), plot.Y), new Point(X(to), plot.Bottom)));
        context.FillRectangle(RepeatFill, new Rect(new Point(X(to), plot.Y), new Point(Math.Max(X(to), X(end)), plot.Bottom)));
        foreach (double edge in new[] { from, to, end })
            context.DrawLine(LoopPen, new Point(X(edge), plot.Y), new Point(X(edge), plot.Bottom));
        double count = (end - from) / (to - from);
        FormattedText label = Format($"× {count:0.#}", 11, LoopBrush);
        var corner = new Point(X(to) + 4, plot.Bottom - label.Height - 1);
        context.FillRectangle(Dark, new Rect(corner, new Size(label.Width, label.Height)).Inflate(new Thickness(2, 0)));
        context.DrawText(label, corner);
    }

    /// <summary>A loop in arranged time, the tune's own as well as a voice's.</summary>
    private static (double From, double To, double End)? LoopOf(Clip clip, int track) => track < 0
        ? clip.Loop is { } loop ? (loop.From, loop.To, loop.From + loop.Times * (loop.To - loop.From)) : null
        : clip.Tracks[track].Loop is { } voice ? (voice.From, voice.To, voice.Until) : null;

    private Curve? CurveOf(Clip clip, int track) => Mode switch
    {
        EditMode.Volume => track < 0 ? clip.Volume : clip.Tracks[track].Volume,
        EditMode.Tempo when track < 0 && !clip.ProtectTempo => clip.Tempo,
        EditMode.Bass when track < 0 => clip.Bass.Curve,
        EditMode.Mid when track < 0 => clip.Mid.Curve,
        EditMode.Treble when track < 0 => clip.Treble.Curve,
        EditMode.Filter when track < 0 => clip.FilterCurve,
        _ => null
    };

    /// <summary>The value at which a curve changes nothing.</summary>
    private double Neutral => Mode == EditMode.Filter ? 0 : 1;

    private double Highest => Mode is EditMode.Bass or EditMode.Mid or EditMode.Treble ? MaxBand : MaxVolume;

    private double ToY(double value, Rect plot) => Mode == EditMode.Tempo
        ? plot.Bottom - Math.Log2(Math.Clamp(value, MinTempo, MaxTempo) / MinTempo) / Math.Log2(MaxTempo / MinTempo) * plot.Height
        : Mode == EditMode.Filter ? plot.Bottom - (Math.Clamp(value, -1, 1) + 1) / 2 * plot.Height
        : plot.Bottom - Math.Clamp(value, 0, Highest) / Highest * plot.Height;

    private double ToValue(double y, Rect plot)
    {
        double share = Math.Clamp((plot.Bottom - y) / plot.Height, 0, 1);
        double value = Mode == EditMode.Tempo ? MinTempo * Math.Pow(MaxTempo / MinTempo, share) : Mode == EditMode.Filter ? share * 2 - 1 : share * Highest;
        // Keep values above unity reachable even on a compact 14 px voice curve.
        return Math.Abs(ToY(Neutral, plot) - y) < Math.Min(3, plot.Height * 0.1) ? Neutral : value;
    }

    private void DrawCurve(DrawingContext context, Clip clip, TimeMap time, double heardIn, int track, Rect plot)
    {
        if (CurveOf(clip, track) is not { } curve)
            return;
        var brush = new SolidColorBrush(Colours.OfMode(Mode));
        double unity = ToY(Neutral, plot);
        context.DrawLine(UnityPen, new Point(Math.Max(0, plot.X), unity), new Point(Math.Min(Bounds.Width, plot.Right), unity));
        if (Mode >= EditMode.Bass)
        {
            FormattedText name = Format(Mode.ToString(), 11, brush);
            context.DrawText(name, new Point(Math.Min(plot.Right, Bounds.Width) - name.Width - 6, plot.Y - 13));
        }
        if (curve.IsEmpty)
            return;

        // Straight in the tune's time, so bent where the tempo changes.
        int from = (int)Math.Max(plot.X, 0), to = (int)Math.Min(plot.Right, Bounds.Width);
        var line = new PolylineGeometry([.. Enumerable.Range(0, Math.Max(0, to - from) / 3 + 1).Select(i => from + i * 3)
            .Select(x => new Point(x, ToY(curve.At(time.ToArranged(ToSeconds(x) - clip.Start + heardIn), Neutral), plot)))], false);
        // The dark edge keeps it apart from a waveform of any colour.
        context.DrawGeometry(null, CurveEdge, line);
        context.DrawGeometry(null, new Pen(brush, 2), line);
        if (Mode == EditMode.Tempo)
        {
            void DrawGlide(Glide? glide)
            {
                if (glide is null) return;
                double left = Math.Max(from, ToX(clip.Start + time.ToHeard(glide.From) - heardIn));
                double right = Math.Min(to, ToX(clip.Start + time.ToHeard(glide.To) - heardIn));
                if (right <= left) return;
                using (context.PushClip(new Rect(left, plot.Top, right - left, plot.Height)))
                    context.DrawGeometry(null, new Pen(SoloOn, 2), line);
            }
            DrawGlide(clip.FadeIn?.Tempo);
            DrawGlide(clip.FadeOut?.Tempo);
        }
        int first = curve.UpperBound(Math.BitDecrement(time.ToArranged(ToSeconds(-PointRadius) - clip.Start + heardIn)));
        int end = curve.UpperBound(time.ToArranged(ToSeconds(Bounds.Width + PointRadius) - clip.Start + heardIn));
        for (int i = first; i < end; i++)
        {
            CurvePoint point = curve.Points[i];
            var center = new Point(ToX(clip.Start + time.ToHeard(point.At) - heardIn), ToY(point.Value, plot));
            if (Mode == EditMode.Tempo && Blend.AutomaticAt(clip, point.At))
                context.DrawRectangle(point == _point ? Text : SoloOn, PointEdge,
                    new Rect(center.X - PointRadius, center.Y - PointRadius, PointRadius * 2, PointRadius * 2));
            else context.DrawEllipse(point == _point ? Text : brush, PointEdge, center, PointRadius, PointRadius);
        }
        if (_drag == Drag.Point && _clip == clip && _track == track && _point is not null)
        {
            string value = Mode == EditMode.Tempo && clip.Bpm is double bpm ? $"{_point.Value * clip.Speed * bpm:F1} BPM"
                : Mode == EditMode.Filter ? FilterText(clip.Filter + _point.Value) : $"{_point.Value:P0}";
            double x = ToX(clip.Start + time.ToHeard(_point.At) - heardIn);
            double y = Math.Clamp(ToY(_point.Value, plot) - 7, plot.Y, Math.Max(plot.Y, plot.Bottom - 14));
            context.DrawText(Format(value, 11, Text), new Point(x + 8, y));
        }
    }

    /// <summary>A setting of the filter in words.</summary>
    public static string FilterText(double position)
    {
        position = Math.Clamp(position, -1, 1);
        if (position == 0) return "open";
        double hz = Audio.ClipEffects.CutOff(position);
        return (position < 0 ? "below " : "above ") + (hz < 1000 ? $"{hz:F0} Hz" : $"{hz / 1000:F1} kHz");
    }

    private void DrawLabels(DrawingContext context, Clip clip, int track, Rect strip, ClipSound sound, Colours.Tune colours, TimeMap time)
    {
        (Rect mute, Rect solo) = Buttons(strip);
        Track? voice = track < 0 ? null : clip.Tracks[track];
        DrawButton(context, mute, "M", voice?.Mute ?? clip.Mute, MuteOn);
        DrawButton(context, solo, "S", voice?.Solo ?? clip.Solo, SoloOn);
        double x = solo.Right + 6;
        if (track >= 0)
        {
            string chip = clip.Tracks.Count > Mixing.Clip.TracksPerChip ? $"{track / Mixing.Clip.TracksPerChip + 1}." : "";
            FormattedText name = Format(track % 4 == 3 ? $"{chip}samples" : $"{chip}{track % 4 + 1}", 11, Text);
            // The wave runs behind it.
            context.FillRectangle(colours.Back, new Rect(mute.X - 2, strip.Y + 1, x + name.Width + 5 - mute.X, strip.Height - 3));
            DrawButton(context, mute, "M", voice!.Mute, MuteOn);
            DrawButton(context, solo, "S", voice.Solo, SoloOn);
            context.DrawText(name, new Point(x, strip.Y + (strip.Height - name.Height) / 2));
            DrawRoles(context, clip, track, strip, time, x + name.Width + 6);
            return;
        }

        FormattedText title = Format((clip.Locked ? "[L] " : clip.LockTransition ? "[T] " : "") + clip.Title, 12, colours.Title, FontWeight.SemiBold);
        double room = strip.Right - x;
        double maxTitle = Math.Max(30, room - (clip.Bpm.HasValue ? 92 : 0));
        if (title.Width > maxTitle)
        {
            title.MaxTextWidth = maxTitle;
            title.MaxLineCount = 1;
            title.Trimming = TextTrimming.CharacterEllipsis;
        }
        context.DrawText(title, new Point(x, strip.Y + 2));
        x += title.Width + 10;
        if (clip.Bpm.HasValue && strip.Right - x >= 54)
            x += DrawTempo(context, clip, time, x, strip) + 8;
        string facts = string.Join("  ", new[]
        {
            Sid.MusicKey.OfClip(clip), clip.UsesEqualiser ? "EQ" : null, clip.UsesFilter ? "Filter" : null
        }.OfType<string>());
        FormattedText detail = Format(facts, 11, Soft);
        context.DrawText(detail, new Point(x, strip.Y + 3));
        x += detail.Width + 10;
        if (sound.Error is { } error)
            context.DrawText(Format(error, 11, ErrorText), new Point(x, strip.Y + 3));
        else if (!sound.IsFinal)
            context.DrawText(Format(MainWindow.RenderLabel(sound), 11, Accent), new Point(x, strip.Y + 3));
    }

    private static void DrawButton(DrawingContext context, Rect at, string letter, bool on, IBrush color)
    {
        context.DrawRectangle(on ? color : ButtonBack, null, new RoundedRect(at, 3));
        FormattedText text = Format(letter, 10, on ? Ink : Soft, FontWeight.Bold);
        context.DrawText(text, new Point(at.Center.X - text.Width / 2, at.Center.Y - text.Height / 2));
    }

    private static FormattedText Format(string text, double size, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Face.FontFamily, weight: weight), size, brush);

    // ---- mouse --------------------------------------------------------------------

    private double ToArranged(Clip clip, double x)
    {
        var time = new TimeMap(clip.Speed, clip.Tempo);
        return time.ToArranged(ToSeconds(x) - clip.Start + time.ToHeard(clip.In));
    }

    private double ToX(Clip clip, double arranged)
    {
        var time = new TimeMap(clip.Speed, clip.Tempo);
        return ToX(clip.Start + time.ToHeard(arranged) - time.ToHeard(clip.In));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_document is null || _drag != Drag.None)
            return;
        Focus();
        Point at = e.GetPosition(this);
        PointerPointProperties buttons = e.GetCurrentPoint(this).Properties;
        e.Handled = true;
        _pressed = at;
        _moved = _extend = false;
        _dragGroup = null;
        if (at.Y < RulerHeight)
        {
            double position = Math.Clamp(ToSeconds(at.X), 0, _document.Player.Plan.Length);
            if (buttons.IsRightButtonPressed)
                RangeRequested?.Invoke(position);
            else if (buttons.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                _anchor = position;
                Capture(e, Drag.Range);
            }
            else if (buttons.IsLeftButtonPressed)
            {
                Capture(e, Drag.Playhead);
                SeekRequested?.Invoke(Math.Max(0, ToSeconds(at.X)));
            }
            return;
        }

        if (buttons.IsMiddleButtonPressed)
        {
            _panned = new Vector(_offsetX, _offsetY);
            Capture(e, Drag.Pan);
            return;
        }

        if (HitTest(at) is not { } hit)
        {
            if (buttons.IsLeftButtonPressed && Mode == EditMode.Move)
            {
                _extend = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0;
                _anchor = ToSeconds(at.X);
                Capture(e, Drag.Marquee);
            }
            else
            {
                _document.Select(null);
                if (buttons.IsRightButtonPressed) MenuRequested?.Invoke(null, ToSeconds(at.X));
            }
            return;
        }
        (Clip clip, int track, Rect strip) = hit;
        if (buttons.IsLeftButtonPressed && BeginHighlight(e, hit, at)) return;
        if (buttons.IsLeftButtonPressed && e.KeyModifiers == KeyModifiers.None && BadgeAt(hit, at) is { } badge)
        {
            _document.Select(clip);
            RolesRequested?.Invoke(clip, badge.Region.From);
            return;
        }
        if (track < 0 && buttons.IsLeftButtonPressed && e.ClickCount == 2 && e.KeyModifiers == KeyModifiers.None &&
            _tempos.TryGetValue(clip, out var label) && label.Area.Contains(at))
        {
            if (Blend.Protected(_document.Mix).Contains(clip)) Hint?.Invoke("Unlock this tune or transition to reset tempo.");
            else { _document.Select(clip); _document.ResetTempo(clip); }
            return;
        }
        if (Mode == EditMode.Move && buttons.IsLeftButtonPressed &&
            (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            _document.ToggleSelection(clip);
            return;
        }
        _extend = Mode == EditMode.Move && buttons.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (Mode == EditMode.Move && _document.IsSelected(clip) && _document.SelectionCount > 1)
            _document.SelectMany(_document.Selection, clip, keepAnchor: true);
        else if (!_extend)
            _document.Select(clip);
        (_clip, _track) = (clip, track);
        (_voiceOf, _voice) = (clip.Id, track);
        InvalidateVisual();
        if (buttons.IsRightButtonPressed)
        {
            RightClick(clip, track, strip, at);
            return;
        }
        if (!buttons.IsLeftButtonPressed)
            return;

        (Rect mute, Rect solo) = Buttons(strip);
        if (mute.Contains(at) || solo.Contains(at))
        {
            bool isMute = mute.Contains(at);
            _document.Edit(() =>
            {
                if (track < 0 && isMute) clip.Mute = !clip.Mute;
                else if (track < 0) clip.Solo = !clip.Solo;
                else if (isMute) clip.Tracks[track].Mute = !clip.Tracks[track].Mute;
                else clip.Tracks[track].Solo = !clip.Tracks[track].Solo;
            });
            return;
        }

        Rect plot = Plot(track, strip);
        if (Mode == EditMode.Tempo && clip.ProtectTempo && at.Y >= plot.Y)
            Hint?.Invoke("Original tempo protected. Open Tempo assistant to unlock.");
        else if (CurveOf(clip, track) is { } curve && at.Y >= plot.Y)
            PressCurve(e, clip, curve, plot, at);
        else if (Mode == EditMode.Loop && at.Y >= plot.Y)
            PressLoop(e, clip, track, at);
        else
        {
            Rect area = Area(clip);
            (_originalStart, _originalLane, _originalIn, _originalOut) = (clip.Start, clip.Lane, clip.In, clip.Out);
            _grabbed = ToSeconds(at.X) - clip.Start;
            Drag drag = Math.Abs(at.X - area.X) <= Grip ? Drag.TrimLeft : Math.Abs(at.X - area.Right) <= Grip ? Drag.TrimRight : Drag.Clip;
            if (drag == Drag.Clip) _dragGroup = _document.SelectedBlock(clip);
            Capture(e, drag);
        }
    }

    private void Capture(PointerPressedEventArgs e, Drag drag)
    {
        _drag = drag;
        _pointer = e.GetPosition(this);
        if (drag == Drag.Point && Mode != EditMode.Tempo && _clip != null)
            _document!.BeginControl(_clip, $"Edit {Mode.ToString().ToLowerInvariant()} curve");
        else if (drag is not (Drag.Playhead or Drag.Pan or Drag.Highlight or Drag.Range or Drag.Marquee))
            _document!.Begin(drag switch
            {
                Drag.Clip => _dragGroup is null ? "Move tune" : "Move selection",
                Drag.TrimLeft or Drag.TrimRight => "Trim tune",
                Drag.Point => $"Edit {Mode.ToString().ToLowerInvariant()} curve",
                _ => "Edit loop"
            });
        e.Pointer.Capture(this);
        if (drag != Drag.Pan)
            _edge.Start();
    }

    private CurvePoint? PointAt(Clip clip, Curve curve, Rect plot, Point at) => curve.Points
        .Where(p => Math.Abs(ToX(clip, p.At) - at.X) <= 8 && Math.Abs(ToY(p.Value, plot) - at.Y) <= 10)
        .MinBy(p => Math.Abs(ToX(clip, p.At) - at.X));

    private void PressCurve(PointerPressedEventArgs e, Clip clip, Curve curve, Rect plot, Point at)
    {
        Capture(e, Drag.Point);
        _curve = curve;
        _point = PointAt(clip, curve, plot, at);
        if (_point is null)
        {
            // Ends to bend between: a single point would move the whole line.
            if (curve.IsEmpty)
            {
                curve.Add(clip.In, Neutral);
                curve.Add(clip.Out, Neutral);
            }
            _point = curve.Add(Math.Clamp(ToArranged(clip, at.X), clip.In, clip.Out), ToValue(at.Y, plot));
            if (Mode == EditMode.Tempo) Blend.TakeTempoPoint(clip, _point.At);
        }
        _document!.Touch();
    }

    private void PressLoop(PointerPressedEventArgs e, Clip clip, int track, Point at)
    {
        Drag drag = Drag.LoopNew;
        if (LoopOf(clip, track) is (double from, double to, double end))
        {
            double x = at.X;
            if (Math.Abs(x - ToX(clip, end)) <= Grip) drag = Drag.LoopEnd;
            else if (Math.Abs(x - ToX(clip, to)) <= Grip) drag = Drag.LoopTo;
            else if (Math.Abs(x - ToX(clip, from)) <= Grip) drag = Drag.LoopFrom;
        }
        _anchor = ToArranged(clip, at.X);
        Capture(e, drag);
    }

    private void RightClick(Clip clip, int track, Rect strip, Point at)
    {
        Rect plot = Plot(track, strip);
        if (CurveOf(clip, track) is { } curve && PointAt(clip, curve, plot, at) is { } point)
        {
            _document!.EditControl(clip, () =>
            {
                if (Mode == EditMode.Tempo) Blend.TakeTempoPoint(clip, point.At);
                Take(curve, point);
            }, "Remove curve point", Mode == EditMode.Tempo);
        }
        else if (Mode == EditMode.Loop && LoopOf(clip, track) is not null)
        {
            _document!.Edit(() =>
            {
                if (track < 0) clip.SetLoop(null);
                else clip.Tracks[track].Loop = null;
            });
        }
        else
            MenuRequested?.Invoke(clip, ToSeconds(at.X));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point at = e.GetPosition(this);
        if (_drag == Drag.None || _document is null)
        {
            var hovered = HitTest(at);
            if (at.Y < RulerHeight && _document is not null)
            {
                var mark = _document.Mix.Markers.FirstOrDefault(m => Math.Abs(ToX(m.At) - at.X) <= 5);
                string hint = mark is null
                    ? "Shift-drag the ruler to select a range. Right-click for markers."
                    : $"{Clock(mark.At, true)}   ·   {mark.Name}   ·   {(mark.Anchor is null ? "Fixed" : "Follows tune")}   ·   Right-click to edit";
                if (_rulerHint != hint) Hint?.Invoke(hint);
                _rulerHint = hint;
            }
            else if (hovered is { } marked && HighlightAt(marked, at) is { } part)
            {
                string hint = $"Must Play   {Clock(part.Part.From, true)} – {Clock(part.Part.To, true)}   ·   " +
                    (part.To == 0 ? "Trimmed out. Click to edit the protected range." :
                        (part.Conflict ? "Conflict with trim, fade or DJ sample. " : "") + "Click to loop, drag to move or resize.");
                if (_rulerHint != hint) Hint?.Invoke(hint);
                _rulerHint = hint;
            }
            else if (hovered is { Track: < 0 } hit && _tempos.TryGetValue(hit.Clip, out var label) && label.Area.Contains(at))
            {
                string hint = TempoHint(hit.Clip, label.Time);
                if (_rulerHint != hint) Hint?.Invoke(hint);
                _rulerHint = hint;
            }
            else if (hovered is { } voiceHit && BadgeAt(voiceHit, at) is { } badge)
            {
                if (_rulerHint != badge.Hint) Hint?.Invoke(badge.Hint);
                _rulerHint = badge.Hint;
            }
            else _rulerHint = null;
            Cursor = CursorAt(at, hovered);
            return;
        }
        (_pointer, _free) = (at, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        _byBar = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        DragTo(at);
    }

    /// <summary>A drag held at the edge of the window moves the mix along under it.</summary>
    private void ScrollAtEdge()
    {
        const double Edge = 24;
        double beyond = _pointer.X < Edge ? _pointer.X - Edge : Math.Max(0, _pointer.X - (Bounds.Width - Edge));
        if (_drag == Drag.None || beyond == 0 || beyond < 0 && _offsetX == 0 || Math.Abs(_pointer.X - _pressed.X) < 3)
            return;
        OffsetX += Math.Clamp(beyond, -60, 60) * 0.5 / _scale;
        DragTo(_pointer);
    }

    public bool IsDragging => _drag != Drag.None;

    /// <summary>
    /// Moves the curve shown, the tune's or the chosen voice's, by a step at a place, for work by key.
    /// 0 takes the point there away. Returns what the curve says there now.
    /// </summary>
    public string BendCurve(Clip clip, double at, int direction)
    {
        if (Mode == EditMode.Tempo && clip.ProtectTempo) return "Original tempo protected. Open Tempo assistant to unlock.";
        Curve curve = CurveOf(clip, Voice)!;
        CurvePoint? there = curve.Points.Where(p => Math.Abs(p.At - at) < 0.05).MinBy(p => Math.Abs(p.At - at));
        if (direction == 0 && there is null)
            return "The curve has no point here.";
        _document!.EditControl(clip, () =>
        {
            if (Mode == EditMode.Tempo) Blend.TakeTempoPoint(clip, there?.At ?? at);
            if (direction == 0)
            {
                Take(curve, there!);
                return;
            }
            double now = curve.At(at, Neutral);
            if (curve.IsEmpty)
            {
                curve.Add(clip.In, Neutral);
                curve.Add(clip.Out, Neutral);
                there = curve.Points.FirstOrDefault(p => Math.Abs(p.At - at) < 0.05);
            }
            double next = Mode == EditMode.Tempo ? Math.Clamp(now * (direction > 0 ? 1.01 : 1 / 1.01), MinTempo, MaxTempo)
                : Math.Clamp(now + direction * 0.05, Mode == EditMode.Filter ? -1 : 0, Mode == EditMode.Filter ? 1 : Highest);
            if (Math.Abs(next - Neutral) < 0.004)
                next = Neutral;
            if (there is null) curve.Add(at, next);
            else curve.Points[curve.Points.IndexOf(there)] = there with { Value = next };
        }, "Bend curve", Mode == EditMode.Tempo);
        double value = curve.At(at, Neutral);
        return $"{Mode}{(Voice < 0 ? "" : $" of {VoiceName(clip, Voice)}")}: " + (Mode == EditMode.Tempo && clip.Bpm is double bpm ? $"{value * clip.Speed * bpm:F1} BPM" : Mode == EditMode.Filter ? FilterText(clip.Filter + value) : $"{value:P0}");
    }

    /// <summary>
    /// Changes the loop of the tune or the chosen voice, for work by key: by whole repeats,
    /// or its length by beats. Null takes it away. Returns what there is now.
    /// </summary>
    public string ChangeLoop(Clip clip, int repeats, int? beats)
    {
        int track = Voice;
        if (LoopOf(clip, track) is not (double from, double to, double end))
            return "There is no loop yet. L sets one at the playhead.";
        double length = to - from, beat = clip.Bpm is double bpm ? 60 / bpm : 0.5;
        // One that ends within a repeat goes to the nearest whole one in that direction.
        double times = (end - from) / length;
        times = repeats > 0 ? Math.Floor(times + 1e-6) + repeats : repeats < 0 ? Math.Ceiling(times - 1e-6) + repeats : times;
        double longer = length + (beats ?? 0) * beat, room = (track < 0 ? clip.Length : clip.ArrangedLength) - from;
        if (longer < beat / 2 || longer > room + 1e-6)
            longer = length;
        _document!.Edit(() =>
        {
            if (track < 0)
                clip.SetLoop(beats is null ? null : new TuneLoop(from, from + longer, Math.Clamp((int)Math.Round(times), 2, 999)));
            else if (beats is null)
                clip.Tracks[track].Loop = null;
            else
            {
                double last = Math.Max(clip.Out, clip.ArrangedLength), until = repeats == 0 ? end : from + times * length;
                clip.Tracks[track].Loop = new VoiceLoop(from, from + longer, Math.Clamp(until, from + longer, Math.Max(from + longer, last)));
            }
        });
        if (LoopOf(clip, track) is not (double first, double second, double stop))
            return "The loop is gone.";
        string size = clip.Bpm is null ? $"{second - first:F1} s" : $"{(second - first) / beat:0.##} beats";
        return $"Loop{(track < 0 ? "" : $" of {VoiceName(clip, track)}")}: {size}, {(stop - first) / (second - first):0.#} times.";
    }

    private void Take(Curve curve, CurvePoint point)
    {
        curve.Points.Remove(point);
        // The ends that came with the first point go with the last.
        if (curve.Points.All(p => p.Value == Neutral))
            curve.Points.Clear();
    }

    /// <summary>Gives up a drag and puts everything back.</summary>
    public bool CancelDrag()
    {
        if (_drag == Drag.None)
            return false;
        bool edits = _drag is not (Drag.Playhead or Drag.Pan or Drag.Highlight or Drag.Range or Drag.Marquee);
        (_highlightEdit, _movingPart) = (null, null);
        _previewRange = null;
        _marquee = null;
        _dragGroup = null;
        InvalidateVisual();
        (_drag, _point, _curve, _clip) = (Drag.None, null, null, null);
        _edge.Stop();
        if (edits)
            _document!.Cancel();
        return true;
    }

    private void DragTo(Point at)
    {
        bool snap = SnapToBeat && !_free;
        if (_drag == Drag.Highlight) { MoveHighlight(at); return; }
        if (_drag == Drag.Marquee)
        {
            _marquee = new Rect(new Point(Math.Min(ToX(_anchor), at.X), Math.Min(_pressed.Y, at.Y)),
                new Point(Math.Max(ToX(_anchor), at.X), Math.Max(_pressed.Y, at.Y)));
            InvalidateVisual();
            return;
        }
        if (_drag == Drag.Range)
        {
            double other = Math.Clamp(ToSeconds(at.X), 0, _document!.Player.Plan.Length);
            _previewRange = Math.Abs(_anchor - other) < 0.001 ? null : new(Math.Min(_anchor, other), Math.Max(_anchor, other));
            if (_previewRange is { } selection)
                Hint?.Invoke($"Range   {Clock(selection.From, true)} – {Clock(selection.To, true)}   ·   Ctrl+L to loop   ·   Ctrl+Shift+M for markers");
            InvalidateVisual();
            return;
        }
        if (_drag == Drag.Pan)
        {
            OffsetX = _panned.X - (at.X - _pressed.X) / _scale;
            OffsetY = Math.Min(Math.Max(0, ContentHeight - Bounds.Height), _panned.Y - (at.Y - _pressed.Y));
            return;
        }
        if (_drag == Drag.Playhead)
        {
            SeekRequested?.Invoke(Math.Max(0, ToSeconds(at.X)));
            return;
        }
        // A click is no drag.
        if (_clip is not { } clip || _drag != Drag.Point && Math.Abs(at.X - _pressed.X) < 3 && Math.Abs(at.Y - _pressed.Y) < 3)
            return;

        if (!_moved && _extend && _dragGroup is null) _document!.Select(clip);
        _moved = true;
        switch (_drag)
        {
            case Drag.Clip:
                if (_dragGroup is { Protected: true })
                {
                    Hint?.Invoke("Unlock the selected tunes and transitions first.");
                    return;
                }
                double startAt = Math.Max(0, ToSeconds(at.X) - _grabbed);
                if (snap) startAt = SnapStart(clip, startAt);
                int lane = LaneAt(at.Y - (_pressed.Y - LaneTop(_originalLane)) + HeaderHeight / 2);
                if (_dragGroup is not null) _dragGroup.Translate(startAt - _originalStart, lane - _originalLane);
                else (clip.Start, clip.Lane) = (startAt, lane);
                break;
            case Drag.TrimLeft:
            {
                // What stays keeps its place in the mix.
                var time = new TimeMap(clip.Speed, clip.Tempo);
                double wanted = time.ToArranged(ToSeconds(at.X) - _originalStart + time.ToHeard(_originalIn));
                if (snap) wanted = SnapEdge(clip, wanted);
                wanted = Math.Clamp(wanted, 0, _originalOut - 0.1);
                double start = _originalStart + time.ToHeard(wanted) - time.ToHeard(_originalIn);
                if (start < 0)
                    (wanted, start) = (time.ToArranged(time.ToHeard(_originalIn) - _originalStart), 0);
                (clip.In, clip.Start) = (wanted, start);
                break;
            }
            case Drag.TrimRight:
            {
                double wanted = ToArranged(clip, at.X);
                if (snap) wanted = SnapEdge(clip, wanted);
                // Past its end a tune is silent, unless a voice goes on in a loop.
                double most = clip.Tracks.Any(t => t.Loop is not null) ? clip.ArrangedLength + 600 : clip.ArrangedLength;
                double old = clip.Out;
                clip.Out = Math.Clamp(wanted, clip.In + 0.1, most);
                foreach (Track track in clip.Tracks.Where(t => t.Loop?.Until == old))
                    track.Loop = track.Loop! with { Until = Math.Max(clip.Out, track.Loop.To) };
                break;
            }
            case Drag.Point:
                DragPoint(clip, at);
                break;
            default:
                DragLoop(clip, at, snap);
                break;
        }
        _document!.Touch();
    }

    private void DragPoint(Clip clip, Point at)
    {
        Rect plot = Plot(_track, Strips(clip, Area(clip)).First(s => s.Track == _track).Strip);
        int index = _curve!.Points.IndexOf(_point!);
        if (index < 0)
            return;
        double value = ToValue(at.Y, plot);
        if (Mode == EditMode.Tempo) Blend.TakeTempoPoint(clip, _point!.At);
        double low = index == 0 ? 0 : _curve.Points[index - 1].At + 0.001;
        double high = index == _curve.Points.Count - 1 ? Math.Max(clip.Out, low) : _curve.Points[index + 1].At - 0.001;
        // Where the pointer is depends on the tempo, which this very point changes:
        // the value goes first, and the time is worked out with it.
        _curve.Points[index] = _point = _point! with { Value = value };
        double wanted = ToArranged(clip, at.X);
        _curve.Points[index] = _point = _point with { At = Math.Clamp(wanted, low, Math.Max(low, high)) };
        if (Mode == EditMode.Tempo) Blend.TakeTempoPoint(clip, _point.At);
    }

    private void DragLoop(Clip clip, Point at, bool snap)
    {
        double here = ToArranged(clip, at.X);
        double Snapped(double value) => snap ? Beats.Snap(clip, value) : value;
        double shortest = 0.02;
        if (_track >= 0)
        {
            Track track = clip.Tracks[_track];
            VoiceLoop? loop = track.Loop;
            double longest = Math.Max(clip.Out, clip.ArrangedLength);
            switch (_drag)
            {
                case Drag.LoopNew:
                    double from = Math.Max(0, Snapped(Math.Min(_anchor, here))), to = Math.Min(clip.ArrangedLength, Snapped(Math.Max(_anchor, here)));
                    if (to - from >= shortest)
                        track.Loop = new VoiceLoop(from, to, Math.Max(to, clip.Out));
                    break;
                case Drag.LoopFrom when loop is not null:
                    track.Loop = loop with { From = Math.Clamp(Snapped(here), 0, loop.To - shortest) };
                    break;
                case Drag.LoopTo when loop is not null:
                    double end = Math.Clamp(Snapped(here), loop.From + shortest, clip.ArrangedLength);
                    track.Loop = loop with { To = end, Until = Math.Max(end, loop.Until) };
                    break;
                case Drag.LoopEnd when loop is not null:
                    track.Loop = loop with { Until = Math.Clamp(Snapped(here), loop.To, longest) };
                    break;
            }
            return;
        }

        TuneLoop? whole = clip.Loop;
        switch (_drag)
        {
            case Drag.LoopNew:
                double first = Math.Max(0, Snapped(Math.Min(_anchor, here))), last = Snapped(Math.Max(_anchor, here));
                if (whole is not null)
                {
                    // Start over without the old loop; the pointer is meant in its time.
                    (first, last) = (clip.ToTune(first), clip.ToTune(last));
                    _anchor = clip.ToTune(_anchor);
                }
                last = Math.Min(last, clip.Length);
                if (last - first >= shortest)
                    clip.SetLoop(new TuneLoop(first, last, 2));
                break;
            case Drag.LoopFrom when whole is not null:
                clip.SetLoop(whole with { From = Math.Clamp(Snapped(here), 0, whole.To - shortest) });
                break;
            case Drag.LoopTo when whole is not null:
                clip.SetLoop(whole with { To = Math.Clamp(Snapped(Math.Min(here, clip.Length)), whole.From + shortest, clip.Length) });
                break;
            case Drag.LoopEnd when whole is not null:
                clip.SetLoop(whole with { Times = Math.Clamp((int)Math.Round((here - whole.From) / (whole.To - whole.From)), 1, 999) });
                break;
        }
    }

    /// <summary>To the edges of other clips and the playhead, else beat on beat.</summary>
    private double SnapStart(Clip clip, double start)
    {
        double length = MixPlan.EndOf(clip) - clip.Start, reach = 8 / _scale;
        bool Other(Clip other) => other != clip && (_dragGroup is null || !_document!.IsSelected(other));
        double[] marks = [0, Playhead, .. _document!.Mix.Clips.Where(Other).SelectMany(c => c.CuePoints.Where(q => q > c.In && q < c.Out).Select(q => MixDocument.PlaceOf(c, q)).Append(c.Start).Append(MixPlan.EndOf(c)))];
        // The clip takes hold with its start, its end and its cues.
        double[] holds = [0, length, .. clip.CuePoints.Where(c => c > clip.In && c < clip.Out).Select(c => MixDocument.PlaceOf(clip, c) - clip.Start)];
        double best = marks.SelectMany(m => holds.Select(h => m - h)).Where(m => m >= 0).MinBy(m => Math.Abs(m - start));
        if (Math.Abs(best - start) <= reach)
            return best;
        double[] aligned = [.. _document.Mix.Clips.Where(Other).Select(c => Beats.Align(clip, start, c)).OfType<double>()];
        return aligned.Length == 0 ? start : Math.Max(0, aligned.MinBy(a => Math.Abs(a - start)));
    }

    /// <summary>An edge goes to a cue nearby, else to a beat.</summary>
    private double SnapEdge(Clip clip, double wanted)
    {
        double[] near = [.. clip.CuePoints.Where(c => Math.Abs(ToX(clip, c) - ToX(clip, wanted)) <= 8)];
        return near.Length > 0 ? near.MinBy(c => Math.Abs(c - wanted)) : Beats.Snap(clip, wanted);
    }

    private Cursor CursorAt(Point at, Hit? hovered)
    {
        StandardCursorType type = StandardCursorType.Arrow;
        if (hovered is { } hit)
        {
            Rect area = hit.Strip;
            if (HighlightAt(hit, at) is { } mark)
                type = Math.Min(at.X - mark.Band.X, mark.Band.Right - at.X) <= Math.Min(Grip, mark.Band.Width / 3)
                    ? StandardCursorType.SizeWestEast : StandardCursorType.Hand;
            else if (Mode == EditMode.Move && (Math.Abs(at.X - area.X) <= Grip || Math.Abs(at.X - area.Right) <= Grip))
                type = StandardCursorType.SizeWestEast;
            else if (BadgeAt(hit, at) != null)
                type = StandardCursorType.Hand;
            else if (Mode == EditMode.Loop && at.Y >= Plot(hit.Track, hit.Strip).Y)
                type = LoopOf(hit.Clip, hit.Track) is (double from, double to, double end)
                    && new[] { from, to, end }.Any(edge => Math.Abs(at.X - ToX(hit.Clip, edge)) <= Grip) ? StandardCursorType.SizeWestEast : StandardCursorType.Ibeam;
            else if (CurveOf(hit.Clip, hit.Track) is not null && at.Y >= Plot(hit.Track, hit.Strip).Y)
                type = StandardCursorType.Cross;
        }
        if (_cursorType != type)
            (_cursorType, _cursor) = (type, new Cursor(type));
        return _cursor;
    }

    private StandardCursorType _cursorType = StandardCursorType.Arrow;
    private Cursor _cursor = new(StandardCursorType.Arrow);

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        Finish();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Finish();
    }

    private void Finish()
    {
        if (_drag == Drag.None)
            return;
        Drag done = _drag;
        var target = _clip;
        (_drag, _point, _curve, _clip) = (Drag.None, null, null, null);
        _edge.Stop();
        if (done == Drag.Highlight && target != null) FinishHighlight(target);
        else if (done == Drag.Marquee && _document is { } doc)
        {
            var selected = _extend ? doc.Selection.ToList() : [];
            if (_marquee is { } box && (box.Width >= 3 || box.Height >= 3))
                selected.AddRange(doc.Mix.Clips.Where(c => box.Intersects(Area(c))));
            _marquee = null;
            doc.SelectMany(selected);
        }
        else if (done == Drag.Range)
        {
            if (_previewRange is { } range && _document is { } document)
                document.Edit(() => document.Mix.Range = range);
            _previewRange = null;
            InvalidateVisual();
        }
        else if (done is not (Drag.Playhead or Drag.Pan))
        {
            if (_moved) _dragGroup?.KeepReviews(_document!.Mix);
            _document!.End();
            if (!_moved && target is not null && done is Drag.Clip or Drag.TrimLeft or Drag.TrimRight)
            {
                if (_extend) _document.SelectThrough(target);
                else if (_dragGroup is not null) _document.Select(target);
            }
        }
        _dragGroup = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
            Zoom(Math.Pow(1.25, e.Delta.Y), e.GetPosition(this).X);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            OffsetY = Math.Min(Math.Max(0, ContentHeight - Bounds.Height), OffsetY - e.Delta.Y * 40);
        else
            OffsetX -= (e.Delta.Y + e.Delta.X) * 80 / _scale;
    }

    // ---- dropping -------------------------------------------------------------------

    /// <summary>Shows where a tune dragged over the timeline would go; null hides it.</summary>
    public void ShowDrop(Point? at, bool sample = false)
    {
        _dropAt = at is { } point ? Math.Max(0, ToSeconds(point.X)) : null;
        if (at is { } p)
            _dropLane = sample ? 2 : LaneAt(p.Y);
        InvalidateVisual();
    }

    public (double Start, int Lane) DropPlace(Point at) => (Math.Max(0, ToSeconds(at.X)), LaneAt(at.Y));
}

/// <summary>The line at the playing position, on top of the timeline.</summary>
internal sealed class Playhead : Control
{
    private static readonly Pen Pen = new(Brush.Parse("#FFFFFF"), 1.5);
    private static readonly IBrush Head = Brush.Parse("#FFFFFF");
    private double _x = -1;

    public Playhead() => IsHitTestVisible = false;

    public void MoveTo(double x)
    {
        if (Math.Abs(x - _x) < 0.1)
            return;
        _x = x;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_x < 0 || _x > Bounds.Width)
            return;
        context.DrawLine(Pen, new Point(_x, 0), new Point(_x, Bounds.Height));
        context.DrawGeometry(Head, null, new PolylineGeometry([new Point(_x - 6, 0), new Point(_x + 6, 0), new Point(_x, 9)], true));
    }
}

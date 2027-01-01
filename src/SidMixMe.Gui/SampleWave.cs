using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Show the selected oscillator using the normal cancellable stem
/// cache. Paint only the saved period. Never synthesize in Render.</summary>
internal sealed class SampleWave : Control
{
    private readonly StemService _stems;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private static readonly IBrush Ink = Brush.Parse(Colours.Accent);
    private Clip? _clip;
    private int _voice;
    private short[]? _peaks;
    private bool _requested;
    internal bool HasWave => _peaks is { Length: > 0 };

    internal SampleWave(StemService stems)
    {
        _stems = stems;
        Name = "SampleWave";
        Height = 32;
        Width = 214;
        ToolTip.SetTip(this, "Selected SID voice · one loop before mix effects");
        _timer.Tick += (_, _) => Read();
    }

    internal void Show(LibrarySample? entry)
    {
        _timer.Stop();
        if (_requested) _stems.HoldPreview(this, null);
        _requested = false;
        _peaks = null;
        _clip = entry == null ? null : DjMix.SampleSource(entry);
        if (entry != null)
        {
            // Peek queues the original only. Request that key so completion
            // also stops polling for bookmarks saved with a pitch shift.
            _clip!.Semitones = 0;
            _voice = entry.Voice - 1 + (entry.Voice - 1) / 3;
            _timer.Start();
        }
        InvalidateVisual();
    }

    private void Read()
    {
        if (_clip == null) return;
        try
        {
            if (!_requested)
            {
                _stems.HoldPreview(this, [_clip]);
                _requested = true;
            }
            var state = _stems.Peek(_clip);
            if (state.IsFinal || state.Error != null)
            {
                _timer.Stop();
                InvalidateVisual();
            }
            if (state.Sound is not { } sound || _voice >= sound.TrackCount) return;
            sound.UpdatePeaks();
            _peaks = sound.Peaks[_voice];
            InvalidateVisual();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or InvalidDataException or NotSupportedException)
        { Show(null); }
    }

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        double width = Bounds.Width, mid = Bounds.Height / 2;
        if (_clip == null) return;
        dc.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (_peaks is not { Length: > 0 } peaks)
        {
            var text = new FormattedText(_timer.IsEnabled ? "Loading waveform…" : "Waveform unavailable",
                System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.LightGray);
            dc.DrawText(text, new Point(8, mid - text.Height / 2));
            return;
        }
        int from = Math.Clamp((int)(_clip.In * StemSet.PeaksPerSecond), 0, peaks.Length - 1);
        int end = Math.Clamp((int)Math.Ceiling(_clip.Out * StemSet.PeaksPerSecond), from + 1, peaks.Length);
        int max = 1;
        for (int i = from; i < end; i++) max = Math.Max(max, (int)peaks[i]);
        for (int x = 0; x < width; x += 2)
        {
            int a = from + (int)(x * (end - from) / width);
            int b = Math.Min(end, from + (int)Math.Ceiling((x + 2) * (end - from) / width));
            int level = 0;
            for (int i = a; i < b; i++) level = Math.Max(level, (int)peaks[i]);
            double height = Math.Max(0.5, (mid - 1) * level / max);
            dc.FillRectangle(Ink, new Rect(x, mid - height, 1.5, 2 * height));
        }
    }
}

using System.Globalization;
using Avalonia;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

// Store small findings only. Keeping a MixInspection alive would also pin
// every rendered stem and the original mix after the project is closed.
internal sealed partial class MixNavigator
{
    internal event Action? RequestScan;
    internal event Action? RequestAudioReview;
    internal event Action<MasterIssue>? LoopIssue;
    private static readonly IBrush[] Bands = [Brush.Parse("#FF646E"), Brush.Parse("#FFA840"),
        Brush.Parse("#BC93FF"), Brush.Parse("#54B0FF")];
    private static readonly IBrush Scanned = Brush.Parse("#233F3D");
    private MasterIssue[]? _findings;
    private MixRange? _checkedRange;
    private long _scanRevision, _revision;
    private bool _doubleClick;
    internal bool Measured => _findings != null && _scanRevision == _revision;
    internal int FindingCount => _findings?.Length ?? 0;

    internal void SetReport(MasterReport report, MixRange? range, long revision)
    {
        _findings = [.. report.Issues.OrderBy(i => i.At)];
        _checkedRange = range;
        _scanRevision = revision;
        InvalidateVisual();
    }

    private static int Band(MasterProblem kind) => kind switch
    {
        MasterProblem.Limiter or MasterProblem.Peak => 0,
        MasterProblem.Silence => 2,
        MasterProblem.Phase or MasterProblem.BassPhase or MasterProblem.Channel => 3,
        _ => 1
    };

    private string? AudioCaption => _findings == null ? "Audio Check   ·   Right-click to measure the mix"
        : !Measured ? "Audio Check   ·   Mix changed. Right-click to measure again."
        : _findings.Length == 0 ? (_checkedRange == null ? "No audio warnings" : "No warnings in measured range")
        : null;

    private Rect Area(MasterIssue issue)
    {
        double x = X(issue.At), end = X(issue.At + issue.Duration);
        double h = (Bounds.Height - 4) / Bands.Length;
        double width = Math.Clamp(end - x, 5, Bounds.Width);
        return new Rect(Math.Clamp(x - Math.Max(0, width - (end - x)) / 2, 0, Bounds.Width - width),
            2 + Band(issue.Kind) * h, width, h - 1);
    }

    private void DrawAudio(DrawingContext dc)
    {
        if (Bounds.Width < 5) return;
        if (Measured)
        {
            double from = X(_checkedRange?.From ?? 0);
            dc.FillRectangle(Scanned, new Rect(from, 1, X(_checkedRange?.To ?? _duration) - from, Bounds.Height - 2));
            foreach (var issue in _findings!) dc.FillRectangle(Bands[Band(issue.Kind)], Area(issue));
        }
    }

    internal MasterIssue? FindIssue(Point point)
    {
        if (!Measured || Bounds.Width < 5 || Bounds.Height < 8) return null;
        MasterIssue? best = null;
        double distance = double.MaxValue;
        foreach (var issue in _findings!)
        {
            var r = Area(issue);
            if (point.X < r.Left - 1 || point.X > r.Right + 1) continue;
            double d = Math.Abs(point.Y - r.Center.Y) + Math.Abs(point.X - X(issue.At)) / Bounds.Width;
            if (d < distance) (best, distance) = (issue, d);
        }
        return best;
    }

    private string AudioHint(Point p)
    {
        if (FindIssue(p) is { } issue)
            return $"{TimelineView.Clock(issue.At, true)}   ·   {issue.Description}\nClick to seek. Double-click to loop.";
        if (_checkedRange is { } r && Measured && (At(p.X) < r.From || At(p.X) >= r.To))
            return "Outside the measured range. Right-click to measure the whole mix.";
        return AudioCaption ?? "Red · peak or limiter     Orange · level, bass or click\nViolet · silence     Blue · stereo or mono compatibility";
    }

    private void DrawCaption(DrawingContext dc)
    {
        if (AudioCaption is not { } caption) return;
        var label = new FormattedText(caption, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 12, _findings != null && !Measured ? Brushes.Orange : Brushes.White);
        dc.DrawText(label, new Point(7, (Bounds.Height - label.Height) / 2));
    }
}

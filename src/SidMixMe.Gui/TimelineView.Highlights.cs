using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MixDocument
{
    internal void UpdateHighlights(Clip tune, MixRange[] parts)
    {
        if (!Mix.Setlist.Contains(tune) && !Mix.Clips.Contains(tune)) return;
        var source = Mix.Setlist.FirstOrDefault(c => c.Id == tune.SourceId && c.Song == tune.Song &&
            c.File == tune.File && c.Length == tune.Length) ?? tune;
        var targets = Mix.Decks.Where(c => c.SourceId == source.Id && c.Song == source.Song &&
            c.File == source.File && c.Length == source.Length).Append(source).Distinct().ToArray();
        if (targets.All(c => (c.MustPlay ?? []).SequenceEqual(parts))) return;
        Edit(() =>
        {
            foreach (var clip in targets)
            {
                bool built = MixUpdate.StillAutomatic(clip);
                clip.MustPlay = parts.Length == 0 ? null : [.. parts];
                if (built) MixUpdate.MarkBuilt(clip);
            }
        }, "Must Play");
    }
}

internal sealed partial class TimelineView
{
    internal event Action<MixRange>? PreviewHighlight;
    internal event Action<Clip>? EditHighlight;
    private static readonly IBrush ProtectedArea = Brush.Parse("#45FFD34D"), ConflictArea = Brush.Parse("#66F35355");
    private sealed record Highlight(Clip Tune, Piece Piece, MixRange Part, Rect Band, double From, double To, bool Conflict);
    private sealed record HighlightEdit(Piece Piece, Highlight? Hit, double Grab, int Edge, long Revision);
    private HighlightEdit? _highlightEdit;
    private MixRange? _movingPart;
    private bool _byBar;

    private IEnumerable<Highlight> Bands(Clip clip, Rect area)
    {
        bool editing = _drag == Drag.Highlight && _clip == clip && _movingPart != null;
        if (!clip.HasHighlights && !editing) yield break;
        IEnumerable<MixRange> ranges = clip.MustPlay ?? [];
        if (editing)
            ranges = ranges.Where(p => p != _highlightEdit?.Hit?.Part).Append(_movingPart!);
        var time = new TimeMap(clip.Speed, clip.Tempo);
        double offset = clip.Start - time.ToHeard(clip.In);
        // Entirely trimmed passages still need a visible warning and a way
        // back into the source editor, even though no notes can be looped here.
        foreach (var part in ranges)
        {
            bool before = clip.Expand(part.To, true) <= clip.In;
            if (!before && clip.Expand(part.From, false) < clip.Out) continue;
            double width = Math.Min(8, area.Width);
            var warning = new Rect(before ? area.X : area.Right - width, area.Y + HeaderHeight - 10, width, 9);
            yield return new(clip, default, part, warning, 0, 0, true);
        }
        foreach (var piece in Arrangement.Of(clip, null))
        {
            if (piece.Source < 0 || piece.To <= clip.In || piece.From >= clip.Out) continue;
            foreach (var part in ranges)
            {
                double a = Math.Max(Math.Max(piece.From, clip.In), part.From + piece.From - piece.Source);
                double b = Math.Min(Math.Min(piece.To, clip.Out), part.To + piece.From - piece.Source);
                if (b <= a) continue;
                double from = offset + time.ToHeard(a), to = offset + time.ToHeard(b);
                var band = new Rect(ToX(from), area.Y + HeaderHeight - 10, Math.Max(2, ToX(to) - ToX(from)), 9);
                bool conflict = a < (clip.FadeIn?.To ?? clip.In) - 1e-6 || b > (clip.FadeOut?.From ?? clip.Out) + 1e-6 ||
                    part.From < clip.ToTune(clip.In) - 1e-6 && piece.From == 0 ||
                    clip.Expand(part.To, true) > clip.Out + 1e-6 ||
                    _document!.Mix.Clips.Any(c => c.Sample?.HostId == clip.Id && c.Start < to && Audio.MixPlan.EndOf(c) > from);
                yield return new(clip, piece, part, band, from, to, conflict);
            }
        }
    }

    private void PaintHighlights(DrawingContext dc, Clip clip, Rect area)
    {
        foreach (var mark in Bands(clip, area))
        {
            var r = mark.Band;
            var colour = mark.Conflict ? ErrorText : Brushes.Gold;
            dc.FillRectangle(mark.Conflict ? ConflictArea : ProtectedArea, r);
            dc.FillRectangle(colour, new Rect(r.X, r.Bottom - 2, r.Width, 2));
            dc.FillRectangle(colour, new Rect(r.X, r.Y, 2, r.Height));
            dc.FillRectangle(colour, new Rect(r.Right - 2, r.Y, 2, r.Height));
        }
    }

    internal Rect? FirstHighlightBand(Clip clip) => Bands(clip, Area(clip)).FirstOrDefault()?.Band;
    private Highlight? HighlightAt(Hit hit, Point at) => Mode != EditMode.Move || hit.Track >= 0 ||
        at.Y < hit.Strip.Bottom - 11 ? null : Bands(hit.Clip, hit.Strip).FirstOrDefault(h => h.Band.Inflate(1).Contains(at));

    private bool BeginHighlight(PointerPressedEventArgs e, Hit hit, Point at)
    {
        if (Mode != EditMode.Move || hit.Track >= 0 || hit.Clip.Sample != null) return false;
        var mark = HighlightAt(hit, at);
        if (mark == null && !e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return false;
        var clip = hit.Clip;
        if (mark is { To: 0 })
        {
            EditHighlight?.Invoke(clip);
            e.Handled = true;
            return true;
        }
        double start = Math.Clamp(ToArranged(clip, at.X), clip.In, clip.Out);
        Piece piece = mark?.Piece ?? Arrangement.Of(clip, null).FirstOrDefault(p => p.From <= start && p.To >= start);
        if (piece.Source < 0 || piece.To <= piece.From) return false;
        int edge = 0;
        if (mark != null)
        {
            double grip = Math.Min(Grip, mark.Band.Width / 3);
            edge = at.X <= mark.Band.X + grip ? -1 : at.X >= mark.Band.Right - grip ? 1 : 0;
        }
        _document!.Select(clip);
        _clip = clip;
        _highlightEdit = new(piece, mark, start - piece.From + piece.Source, edge, _document.Revision);
        Capture(e, Drag.Highlight);
        return true;
    }

    private void MoveHighlight(Point at)
    {
        if (_clip == null || _highlightEdit is not { } edit || Math.Abs(at.X - _pressed.X) < 3 && !_moved) return;
        _moved = true;
        var clip = _clip;
        var piece = edit.Piece;
        double offset = piece.From - piece.Source;
        double lo = Math.Max(clip.In, piece.From) - offset, hi = Math.Min(clip.Out, piece.To) - offset;
        double Snap(double source)
        {
            if (!_free && (SnapToBeat || _byBar))
            {
                var (origin, bpm, until) = Beats.Grid(clip, source);
                if (bpm is double tempo)
                {
                    double step = (_byBar ? 240 : 60) / tempo;
                    source = Math.Min(until, origin + Math.Round((source - origin) / step) * step);
                }
            }
            return Math.Clamp(source, lo, hi);
        }
        double cursor = ToArranged(clip, at.X) - offset;
        double a = Snap(edit.Grab), b = Snap(cursor);
        if (edit.Hit is { Part: var part })
        {
            if (edit.Edge == 0)
            {
                double width = part.To - part.From;
                a = Math.Clamp(Snap(part.From + cursor - edit.Grab), 0, Math.Max(0, clip.Length - width));
                b = Math.Min(clip.Length, a + width);
            }
            else if (edit.Edge < 0) (a, b) = (Math.Min(b, part.To), part.To);
            else (a, b) = (part.From, Math.Max(part.From, b));
        }
        _movingPart = Math.Abs(a - b) < 0.05 ? null : new(Math.Max(0, Math.Min(a, b)), Math.Min(clip.Length, Math.Max(a, b)));
        if (_movingPart is { } p)
            Hint?.Invoke($"Must Play   {Clock(p.From, true)} – {Clock(p.To, true)}   ·   Ctrl for bars, Shift for free, Esc to cancel");
        InvalidateVisual();
    }

    private void FinishHighlight(Clip clip)
    {
        var edit = _highlightEdit;
        var moved = _movingPart;
        (_movingPart, _highlightEdit) = (null, null);
        InvalidateVisual();
        if (edit == null || _document!.Revision != edit.Revision) return;
        if (!_moved && edit.Hit is { } mark)
            PreviewHighlight?.Invoke(new(mark.From, mark.To));
        else if (moved is { IsValid: true })
            _document.UpdateHighlights(clip, Mixing.Clip.MergeHighlights((clip.MustPlay ?? [])
                .Where(p => p != edit.Hit?.Part).Append(moved)));
    }
}

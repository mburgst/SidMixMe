using Avalonia;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using Tune = SidMixMe.Mixing.Clip;

namespace SidMixMe.Gui;

internal sealed partial class MixNavigator
{
    internal sealed record DjMark(Tune Clip, double Start, double End, int Lane, IBrush Ink, string Label, bool Stripe = false);
    internal event Action<Tune>? Chosen;
    private static readonly IBrush Layer = Brush.Parse("#4FD5ED"), Duck = Brush.Parse("#DE93FF"), Swap = Brush.Parse("#AAED9D");
    private bool _hasThird;
    private DjMark[]? _dj;

    private DjMark[] Marks()
    {
        if (_dj != null) return _dj;
        if (_mix == null) return [];
        List<DjMark> blocks = [], changes = [], highlights = [];
        var hosts = _mix.Decks.ToLookup(c => c.Id);
        var inserts = _mix.Clips.Where(c => c.Sample != null && !c.Mute && c.Gain > 0).ToLookup(c => c.Sample!.HostId);
        foreach (var (i, c) in _mix.Clips.Index())
        {
            var b = _blocks[i];
            int lane = Math.Clamp(c.Lane, 0, 2);
            if (c.Sample is { } sample)
            {
                var host = hosts[sample.HostId].FirstOrDefault();
                bool conflict = host == null || b.Start < host.Start || b.End > MixPlan.EndOf(host) ||
                    host.CoversHighlight(sample.At, sample.Until) || sample.At < host.FadeIn?.To || sample.Until > host.FadeOut?.From;
                bool duck = !sample.Layer && sample.HostVoice > 0;
                string detail = duck ? $"Duck V{sample.HostVoice}" : "Layer";
                blocks.Add(new(c, b.Start, b.End, 2, c.Mute ? Quiet : conflict ? Alert : duck ? Duck : Layer,
                    (c.Mute ? "Muted · " : conflict ? "Conflict · " : "") + detail));
                if (duck && host != null && !c.Mute && c.Gain > 0)
                    changes.Add(new(host, b.Start, b.End, Math.Clamp(host.Lane, 0, 2), conflict ? Alert : Duck, detail, true));
                continue;
            }
            blocks.Add(new(c, b.Start, b.End, lane, c.Mute ? Quiet : b.Colour, $"Lane {b.Lane + 1}"));
            double At(double position) => MixDocument.PlaceOf(c, position);
            foreach (var fade in new[] { c.FadeIn, c.FadeOut })
            {
                if (fade == null || fade.Voice == null && fade.KeepBass) continue;
                string label = fade.Voice is { } voice
                    ? $"Voice · {voice.Mode}" + (fade.KeepBass ? "" : " · Bass swap")
                    : "Bass swap";
                changes.Add(new(c, At(fade.From), At(fade.To), lane, Swap, label, true));
            }
            foreach (var track in c.Tracks.Where(t => t.Loop != null))
            {
                var loop = track.Loop!;
                if (loop.Until > c.In && loop.From < c.Out)
                    changes.Add(new(c, At(Math.Max(c.In, loop.From)), At(Math.Min(c.Out, loop.Until)), lane, Swap, "Voice loop", true));
            }
            if (!c.HasHighlights) continue;
            var pieces = Arrangement.Of(c, null);
            foreach (var part in c.MustPlay!)
            {
                bool shown = false;
                foreach (var piece in pieces)
                {
                    if (piece.Source < 0) continue;
                    double offset = piece.From - piece.Source;
                    double a = Math.Max(Math.Max(c.In, piece.From), part.From + offset);
                    double z = Math.Min(Math.Min(c.Out, piece.To), part.To + offset);
                    if (z <= a) continue;
                    shown = true;
                    double start = At(a), end = At(z);
                    bool conflict = c.Expand(part.From, false) < (c.FadeIn?.To ?? c.In) - 1e-6 ||
                        c.Expand(part.To, true) > (c.FadeOut?.From ?? c.Out) + 1e-6 ||
                        inserts[c.Id].Any(s => s.Start < end && MixPlan.EndOf(s) > start);
                    highlights.Add(new(c, start, end, lane, conflict ? Alert : Brushes.Gold,
                        conflict ? "Must Play · conflict" : "Must Play"));
                }
                if (!shown)
                {
                    double at = c.Expand(part.To, true) <= c.In ? b.Start : b.End;
                    highlights.Add(new(c, at, at, lane, Alert, "Must Play · trimmed out"));
                }
            }
        }
        return _dj = [.. blocks, .. changes, .. highlights];
    }

    private Rect BoundsOf(DjMark mark)
    {
        double dy = (Bounds.Height - 2) / 3;
        double x = Math.Max(0, Math.Min(X(mark.Start), Bounds.Width - 2));
        return new Rect(x, 1 + dy * mark.Lane, Math.Max(2, X(mark.End) - x), mark.Stripe ? 3 : Math.Max(1, dy - 1));
    }

    internal DjMark? FindDj(Point point)
    {
        var marks = Marks();
        for (int i = marks.Length - 1; i >= 0; i--)
            if (BoundsOf(marks[i]).Contains(point)) return marks[i];
        return null;
    }

    private void DrawDj(DrawingContext dc)
    {
        foreach (var mark in Marks()) dc.FillRectangle(mark.Ink, BoundsOf(mark));
    }
}

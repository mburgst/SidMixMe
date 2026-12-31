using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class TimelineView
{
    internal event Action<Clip, double>? RolesRequested;

    private sealed record RoleBadge(Clip Clip, int Track, VoiceRegion Region, Rect Band, Rect Label, string Hint);
    private sealed record Detection(object Sections, double Length, VoiceMap? Map);
    private readonly ConditionalWeakTable<Clip, Detection> _detections = new();
    private readonly List<RoleBadge> _badges = [];
    private static readonly IBrush[] RoleColours =
        [Brush.Parse("#71C9FF"), Brush.Parse("#FFBD6A"), Brush.Parse("#8CE3B0"), Brush.Parse("#E2A8FF")];
    private static readonly VoiceRole[] RoleNames = Enum.GetValues<VoiceRole>();

    private VoiceMap? DisplayRoles(Clip clip)
    {
        if (clip.RoleMap != null) return clip.RoleMap;
        if (clip.Analysis?.Sections is not { } sections) return null;
        if (_detections.TryGetValue(clip, out var cached) &&
            ReferenceEquals(cached.Sections, sections) && cached.Length == clip.Length) return cached.Map;
        var map = VoiceMap.Detect(clip);
        _detections.AddOrUpdate(clip, new(sections, clip.Length, map));
        return map;
    }

    private RoleBadge? BadgeAt(Hit hit, Point point)
    {
        if (Mode != EditMode.Move || hit.Track < 0) return null;
        foreach (var b in _badges)
            if (hit.Clip == b.Clip && hit.Track == b.Track && (b.Label.Contains(point) || b.Band.Contains(point)))
                return b;
        return null;
    }

    internal Rect? RoleArea(Clip clip, int track, double from) =>
        _badges.FirstOrDefault(b => b.Clip == clip && b.Track == track && b.Region.From == from)?.Label;

    // Follow the same source jumps as the waveform, including loops of a single voice.
    private void DrawRoles(DrawingContext context, Clip clip, int track, Rect strip, TimeMap time, double left)
    {
        double right = Math.Min(Bounds.Width, strip.Right - Grip);
        left = Math.Max(left, 0);
        if (Mode != EditMode.Move || track % 4 == 3 || left >= right || DisplayRoles(clip) is not { } map) return;
        int voice = track + 1 - track / 4;
        double offset = clip.Start - time.ToHeard(clip.In);
        double start = time.ToArranged(ToSeconds(left) - offset), end = time.ToArranged(ToSeconds(right) - offset);
        double X(double arranged) => ToX(offset + time.ToHeard(arranged));
        void Segment(Piece piece)
        {
            if (piece.Source < 0 || piece.To <= start || piece.From >= end) return;
            double shift = piece.From - piece.Source;
            int first = map.IndexAt(Math.Max(start, piece.From) - shift);
            for (int i = first; i < map.Regions.Length; ++i)
            {
                var region = map.Regions[i];
                if (region.From + shift >= Math.Min(end, piece.To)) break;
                double x = Math.Max(left, X(Math.Max(piece.From, region.From + shift)));
                double until = Math.Min(right, X(Math.Min(piece.To, region.To + shift)));
                if (until - x < 3) continue;
                string label = "", brief = "", hint = "";
                double? firstConfidence = null;
                int roles = 0;
                var evidence = clip.Analysis?.Sections?.At(region.From)?.VoiceEvidence;
                IBrush colour = Soft;
                foreach (var role in RoleNames)
                {
                    if (region.Number(role) != voice) continue;
                    bool manual = region.Changes[role] >= 0;
                    double? score = role switch
                    {
                        VoiceRole.Bass => evidence?.Bass, VoiceRole.Drums => evidence?.Drums,
                        VoiceRole.Melody => evidence?.Melody, _ => evidence?.Arpeggio
                    };
                    if (roles++ == 0)
                    {
                        colour = RoleColours[(int)role];
                        firstConfidence = manual ? null : score;
                    }
                    else { label += "+"; hint += " · "; }
                    label += role == VoiceRole.Arpeggio ? "Arp" : role.ToString();
                    brief += role.ToString()[0];
                    if (manual) { label += "*"; brief += "*"; }
                    hint += role + (manual ? " (manual)" : score.HasValue ? $" {score.Value:P0}" : "");
                }
                if (label.Length == 0) continue;
                var band = new Rect(x, strip.Y + 1, until - x - 1, 3);
                if (roles == 1) context.FillRectangle(colour, band);
                else
                {
                    int stripe = 0;
                    foreach (var role in RoleNames)
                        if (region.Number(role) == voice)
                            context.FillRectangle(RoleColours[(int)role],
                                new Rect(x + stripe++ * band.Width / roles, band.Y, band.Width / roles, band.Height));
                }
                Rect area = band;
                if (band.Width > 12)
                {
                    if (roles == 1 && band.Width >= 118 && firstConfidence is double value) label += $" {value:P0}";
                    var tag = Format(label, 10, colour, FontWeight.SemiBold);
                    if (tag.Width + 6 > band.Width) tag = Format(brief, 10, colour, FontWeight.SemiBold);
                    if (tag.Width + 6 <= band.Width)
                    {
                        area = new Rect(x, band.Bottom, tag.Width + 6, Math.Min(strip.Height - 5, tag.Height + 2));
                        context.FillRectangle(Ink, area);
                        context.DrawText(tag, new Point(x + 3, area.Center.Y - tag.Height / 2));
                    }
                }
                _badges.Add(new(clip, track, region, band, area, $"{hint} · {Clock(region.From, false)} – {Clock(region.To, false)} · Click to edit this section"));
            }
        }
        var loop = clip.Tracks[track].Loop;
        if (clip.Loop == null && loop == null) Segment(new Piece(clip.In, Math.Min(clip.Length, clip.Out), clip.In));
        else foreach (var piece in Arrangement.Of(clip, loop)) Segment(piece);
    }
}

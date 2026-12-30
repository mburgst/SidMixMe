namespace SidMixMe.Mixing;

/// <summary>Source seconds plus the repetition, keeping the same note when a loop changes.</summary>
public sealed record MarkerAnchor(string ClipId, double Source, int Repeat)
{
    internal bool IsValid => !string.IsNullOrWhiteSpace(ClipId) && double.IsFinite(Source) && Source >= 0 && Repeat >= 0;

    public static MarkerAnchor At(Clip clip, double arranged)
    {
        double source = clip.ToTune(arranged);
        int repeat = clip.Loop is { } loop && source >= loop.From && source < loop.To
            ? (int)Math.Round((arranged - source) / (loop.To - loop.From)) : 0;
        return new(clip.Id, source, repeat);
    }

    public double Position(Clip clip) => clip.Loop is { } loop && Source >= loop.From
        ? Source + (loop.To - loop.From) * (Source >= loop.To ? loop.Times - 1 : Math.Min(Repeat, loop.Times - 1))
        : Source;
}

/// <summary>Project seconds. A bound marker keeps its last position if the tune is removed.</summary>
public sealed record MixMarker(double At, string Name, int Colour, MarkerAnchor? Anchor = null)
{
    internal bool IsValid => double.IsFinite(At) && At >= 0 && At <= int.MaxValue
        && Anchor is not { IsValid: false }
        && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 100 && !Name.Any(char.IsControl) && Colour is >= 0 and < 8;
}

public sealed partial class Mix
{
    public void FollowMarkers(IReadOnlyList<Clip>? previous = null)
    {
        if (!Markers.Exists(m => m.Anchor is not null)) return;
        Dictionary<string, Clip> clips = [];
        foreach (var clip in Clips) clips[clip.Id] = clip;
        Dictionary<Clip, TimeMap> times = [];
        for (int i = 0; i < Markers.Count; i++)
        {
            var marker = Markers[i];
            if (marker.Anchor is not { } link) continue;
            if (!clips.TryGetValue(link.ClipId, out var clip))
            {
                var prior = previous?.FirstOrDefault(c => c.Id == link.ClipId);
                clip = prior?.SourceId is string id
                    ? Clips.Find(c => c.SourceId == id && c.Song == prior.Song && c.File == prior.File) : null;
                if (clip is null)
                {
                    Markers[i] = marker with { Anchor = null };
                    continue;
                }
                link = link with { ClipId = clip.Id };
            }
            if (!times.TryGetValue(clip, out var time)) times[clip] = time = new TimeMap(clip.Speed, clip.Tempo);
            // A temporary trim parks the marker at the nearest edge without losing its note.
            double position = Math.Clamp(link.Position(clip), clip.In, clip.Out);
            double at = clip.Start + (time.ToHeard(position) - time.ToHeard(clip.In));
            if (marker.At != at || marker.Anchor != link) Markers[i] = marker with { At = at, Anchor = link };
        }
    }
}

/// <summary>Inclusive start, exclusive end. Shortening a project never discards its saved selection.</summary>
public sealed record MixRange(double From, double To)
{
    internal bool IsValid => double.IsFinite(From) && From >= 0 && double.IsFinite(To) && To > From && To <= int.MaxValue;

    public MixRange? Within(double length) => IsValid && length > From ? new(From, Math.Min(To, length)) : null;
}

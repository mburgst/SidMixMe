namespace SidMixMe.Mixing;

/// <summary>Arranged time From to To plays the tune from Source on; a negative Source is silence.</summary>
public readonly record struct Piece(double From, double To, double Source)
{
    // At From, use the fade belonging to the loop that caused this jump.
    // A voice can encounter both its own and the whole tune's seams.
    internal int? CrossfadeMs { get; init; }
}

/// <summary>Writes the loops of a clip out into pieces that play straight through.</summary>
public static class Arrangement
{
    public static Piece[] Of(Clip clip, VoiceLoop? voice)
    {
        double end = Math.Max(clip.ArrangedLength, clip.Out);
        var tune = new List<Piece>();
        if (clip.Loop is { } loop)
        {
            double length = loop.To - loop.From, at = loop.To;
            Add(tune, 0, loop.To, 0);
            for (int i = 1; i < loop.Times; i++, at += length)
                Add(tune, at, at + length, loop.From, loop.CrossfadeMs);
            Add(tune, at, clip.ArrangedLength, loop.To);
        }
        else
            Add(tune, 0, clip.Length, 0);
        Add(tune, clip.ArrangedLength, end, -1);
        if (voice is null)
            return [.. tune];

        var pieces = new List<Piece>();
        double repeat = voice.To - voice.From, until = Math.Min(voice.Until, end);
        Cut(tune, pieces, 0, Math.Min(voice.To, end), 0);
        for (double at = voice.To; at < until; at += repeat)
            Cut(tune, pieces, at, Math.Min(at + repeat, until), voice.From, voice.CrossfadeMs);
        Cut(tune, pieces, Math.Max(voice.To, until), end, Math.Max(voice.To, until), voice.CrossfadeMs);
        return [.. pieces];
    }

    /// <summary>The same up to a time.</summary>
    public static Piece[] Until(this Piece[] pieces, double end) =>
        [.. pieces.Where(p => p.From < end - 1e-6).Select(p => p with { To = Math.Min(p.To, end) })];

    private static void Add(List<Piece> pieces, double from, double to, double source, int? crossfadeMs = null)
    {
        if (to - from < 1e-6)
            return;
        // What simply goes on is one piece: every seam costs a crossfade.
        if (pieces.Count > 0 && pieces[^1] is var last && Math.Abs(last.To - from) < 1e-9
            && (last.Source < 0 ? source < 0 : source >= 0 && Math.Abs(last.Source + last.To - last.From - source) < 1e-9))
            pieces[^1] = last with { To = to };
        else
            pieces.Add(new Piece(from, to, source) { CrossfadeMs = crossfadeMs });
    }

    private static void Cut(List<Piece> tune, List<Piece> result, double from, double to, double start, int? crossfadeMs = null)
    {
        foreach (Piece piece in tune)
        {
            double a = Math.Max(piece.From, start), b = Math.Min(piece.To, start + to - from);
            if (b > a)
                Add(result, from + a - start, from + b - start, piece.Source < 0 ? -1 : piece.Source + a - piece.From,
                    a == start ? crossfadeMs : piece.CrossfadeMs);
        }
    }
}

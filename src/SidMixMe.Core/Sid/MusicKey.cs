using SidMixMe.Mixing;

namespace SidMixMe.Sid;

/// <summary>Which keys go together, by the circle of fifths that DJs know as the Camelot wheel.</summary>
public static class MusicKey
{
    private static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    /// <summary>The place on the circle; a minor key stands with its relative major.</summary>
    private static (int Place, bool Minor)? Parse(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return null;
        bool minor = key.EndsWith('m');
        int root = Array.IndexOf(Names, minor ? key[..^1] : key);
        return root < 0 ? null : ((minor ? root + 3 : root) * 7 % 12, minor);
    }

    /// <summary>
    /// 0 for the same key, 1 for the relative one, 2 for a fifth up or down and 3 for the
    /// relative of that: their scales differ in one note at most. Null for keys that clash.
    /// </summary>
    public static int? Distance(string? a, string? b)
    {
        if (Parse(a) is not { } x || Parse(b) is not { } y)
            return null;
        int apart = Math.Abs(x.Place - y.Place);
        apart = Math.Min(apart, 12 - apart);
        return apart == 0 ? x.Minor == y.Minor ? 0 : 1 : apart == 1 ? x.Minor == y.Minor ? 2 : 3 : null;
    }

    public static bool Fits(string? a, string? b) => Distance(a, b) is not null;

    /// <summary>The key after a shift in pitch, rounded to whole semitones.</summary>
    public static string? Shift(string? key, double semitones)
    {
        if (key is null)
            return null;
        bool minor = key.EndsWith('m');
        int root = Array.IndexOf(Names, minor ? key[..^1] : key);
        return root < 0 ? key : Names[((root + (int)Math.Round(semitones)) % 12 + 12) % 12] + (minor ? "m" : "");
    }

    /// <summary>What tempo and pitch together do to a clip, in semitones.</summary>
    private static double Offset(Clip clip) => clip.Semitones + ByTempo(clip);

    private static double ByTempo(Clip clip) => clip.KeepPitch ? 0 : 12 * Math.Log2(clip.Speed * clip.Tempo.At(clip.In));

    /// <summary>The key as it is heard, with every change of pitch in it.</summary>
    public static string? OfClip(Clip clip) => Shift(clip.Key, Offset(clip));

    /// <summary>
    /// The smallest setting of the pitch at which a tune fits another. Tunes are tuned a
    /// little differently, and that is evened out as well. Null when a key is unknown.
    /// </summary>
    public static double? PitchToFit(Clip clip, Clip other)
    {
        if (Parse(clip.Key) is null || OfClip(other) is not { } wanted || Parse(wanted) is null)
            return null;
        double offset = Offset(other);
        double tuning = other.Tuning + offset - Math.Round(offset) - clip.Tuning - ByTempo(clip);
        int middle = (int)Math.Round(-tuning);
        return Enumerable.Range(middle - 6, 13).Where(n => Fits(Shift(clip.Key, n), wanted))
            .OrderBy(n => Math.Round(Math.Abs(n + tuning))).ThenBy(n => Distance(Shift(clip.Key, n), wanted)).ThenBy(n => Math.Abs(n + tuning))
            .Select(n => (double?)Math.Round(n + tuning, 2)).FirstOrDefault();
    }
}

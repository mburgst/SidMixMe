namespace SidMixMe.Mixing;

/// <summary>Absolute project seconds. Unlike clip cues these stay fixed when a tune moves.</summary>
public sealed record MixMarker(double At, string Name, int Colour)
{
    internal bool IsValid => double.IsFinite(At) && At >= 0 && At <= int.MaxValue
        && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 100 && !Name.Any(char.IsControl) && Colour is >= 0 and < 8;
}

/// <summary>Inclusive start, exclusive end. Shortening a project never discards its saved selection.</summary>
public sealed record MixRange(double From, double To)
{
    internal bool IsValid => double.IsFinite(From) && From >= 0 && double.IsFinite(To) && To > From && To <= int.MaxValue;

    public MixRange? Within(double length) => IsValid && length > From ? new(From, Math.Min(To, length)) : null;
}

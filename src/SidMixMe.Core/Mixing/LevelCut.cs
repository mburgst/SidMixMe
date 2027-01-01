using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

// A separate envelope multiplies the user's faders, DJ curves and ducking.
// A manual point on a voice fader could otherwise disable a sample exchange.
// Positions are arranged seconds, just like the volume automation.
internal readonly record struct LevelCut(int Track, double From, double Start, double End, double To, double Gain)
{
    internal bool Valid => Track is >= -1 and < 12 && Gain is > 0 and < 1 &&
        double.IsFinite(From) && double.IsFinite(To) && From <= Start && Start <= End && End <= To;

    internal double At(double position)
    {
        if (position < From || position > To) return 1;
        double t = position < Start ? (position - From) / (Start - From)
            : position > End ? (To - position) / (To - End) : 1;
        return 1 + (Gain - 1) * (t * t * (3 - 2 * t));
    }

    internal LevelCut Move(Func<double, double> move) =>
        this with { From = move(From), Start = move(Start), End = move(End), To = move(To) };
}

public sealed partial class Clip
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal LevelCut[]? LevelCuts { get; set; }

    internal double CutFactor(int track, double arranged)
    {
        double gain = 1;
        if (LevelCuts != null)
            foreach (var cut in LevelCuts)
                if (cut.Track < 0 || cut.Track == track) gain *= cut.At(arranged);
        return gain;
    }
}

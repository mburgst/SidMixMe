using System.Text.Json.Serialization;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>Playback values shared by the register renderer and export cache.
/// An editor annotation on a point or loop cannot change their audio identity.</summary>
internal static class PlaybackShape
{
    internal readonly record struct Point(double At, double Value);
    internal readonly record struct Repeat(double From, double To, double Until,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CrossfadeMs);

    internal static IEnumerable<Point> Points(Curve curve) =>
        curve.Points.Select(static p => new Point(p.At, p.Value));

    internal static Repeat? Loop(VoiceLoop? loop) =>
        loop == null ? null : new Repeat(loop.From, loop.To, loop.Until, loop.CrossfadeMs);
}

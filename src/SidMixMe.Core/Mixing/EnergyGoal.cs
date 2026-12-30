using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

/// <summary>Relative activity at the start, quarter points and end of the set.
/// Store the points themselves so a project keeps its curve across versions.</summary>
public sealed record EnergyGoal(int Start, int First, int Middle, int Last, int End)
{
    public static EnergyGoal WarmUp { get; } = new(0, 20, 45, 70, 100);
    public static EnergyGoal Party { get; } = new(35, 95, 70, 85, 100);
    public static EnergyGoal Festival { get; } = new(10, 55, 85, 100, 25);
    public static EnergyGoal Wave { get; } = new(15, 100, 10, 100, 15);

    [JsonIgnore]
    internal bool IsValid => Start is >= 0 and <= 100 && First is >= 0 and <= 100 &&
        Middle is >= 0 and <= 100 && Last is >= 0 and <= 100 && End is >= 0 and <= 100;

    public double At(double fraction)
    {
        ReadOnlySpan<int> values = [Start, First, Middle, Last, End];
        double p = 4 * Math.Clamp(fraction, 0, 1);
        int i = Math.Min(3, (int)p);
        return (values[i] + (p - i) * (values[i + 1] - values[i])) / 100;
    }

    internal static double? Activity(Clip clip, double until)
    {
        if (clip.Analysis?.Sections is not { } sections) return null;
        double sum = 0, seconds = 0;
        foreach (var part in sections.Items)
        {
            if (part.From >= until) break;
            if (part.Energy is not double value) continue;
            double span = Math.Max(0, Math.Min(until, part.To) - Math.Max(clip.In, part.From));
            sum += span * value;
            seconds += span;
        }
        return seconds > 0 ? sum / seconds : null;
    }
}

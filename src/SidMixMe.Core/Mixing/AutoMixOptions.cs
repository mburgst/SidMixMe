using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

public enum SampleIntensity { Balanced, Subtle, Creative }
public enum DjMode { Club, Classic, Creative }

/// <summary>Project settings shared by the setlist and timeline. Zero seconds means the whole tune.</summary>
public sealed record AutoMixOptions(int MostSeconds = 180, int Bars = 8, bool SwapBass = true, bool MedianTempo = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int MaxTempoPercent = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool LevelVolumes = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool SmartTransitions = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int TargetSeconds = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] EnergyGoal? Energy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DjMix = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public SampleIntensity Intensity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DjMode Mode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int SampleGap { get; init; }
    // Local file references are injected into one plan only, never into a project.
    [JsonIgnore] internal LibrarySample[]? LocalSamples { get; init; }
    [JsonIgnore] internal DjPreview? Preview { get; init; }

    [JsonIgnore]
    public bool IsValid => MostSeconds is 0 or 60 or 90 or 120 or 180 or 240 && Bars is 2 or 4 or 8 or 16 or 32
        && MaxTempoPercent is 0 or 6 or 10 or 15 && TargetSeconds is >= 0 and <= 86400 && Energy is not { IsValid: false }
        && Enum.IsDefined(Mode) && Enum.IsDefined(Intensity) && SampleGap is >= 0 and <= 600 && !(MedianTempo && DjMix);

    [JsonIgnore]
    public BlendOptions Blend => new(Bars, SwapBass, MedianTempo ? MixTempo.Median : MixTempo.Own, MaxTempoPercent, SmartTransitions, DjMix)
        { Mode = Mode, Energy = Energy, Intensity = Intensity, SampleGap = SampleGap, LocalSamples = LocalSamples, Preview = Preview };
}

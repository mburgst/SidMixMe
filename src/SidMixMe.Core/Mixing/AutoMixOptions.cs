using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

/// <summary>Project settings shared by the setlist and timeline. Zero seconds means the whole tune.</summary>
public sealed record AutoMixOptions(int MostSeconds = 180, int Bars = 8, bool SwapBass = true, bool MedianTempo = false)
{
    [JsonIgnore]
    public bool IsValid => MostSeconds is 0 or 60 or 90 or 120 or 180 or 240 && Bars is 2 or 4 or 8 or 16 or 32;

    [JsonIgnore]
    public BlendOptions Blend => new(Bars, SwapBass, MedianTempo ? MixTempo.Median : MixTempo.Own);
}

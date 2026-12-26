using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

[JsonConverter(typeof(JsonStringEnumConverter<SoundEngine>))]
public enum SoundEngine { ReSidFp, SidLite }

[JsonConverter(typeof(JsonStringEnumConverter<ChipChoice>))]
public enum ChipChoice { AsTune, Mos6581, Mos8580 }

/// <summary>Which capacitors sit at the filter of the 6581.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FilterCapacitors>))]
public enum FilterCapacitors { Pf470, Pf2200, Pf330 }

[JsonConverter(typeof(JsonStringEnumConverter<CombinedWaveforms>))]
public enum CombinedWaveforms { Average, Weak, Strong }

/// <summary>
/// How the SID chips of a tune are emulated: everything libresidfp lets one set. The
/// numbers run from 0 to 1 but for the noise. SIDLite knows the engine and the chip only.
/// </summary>
public sealed record ChipSound
{
    public static readonly ChipSound Default = new();

    public SoundEngine Engine { get; init; }
    public ChipChoice Chip { get; init; }

    /// <summary>From dark to bright.</summary>
    public double Curve6581 { get; init; } = 0.5;
    /// <summary>How far up the filter of the 6581 opens.</summary>
    public double Range6581 { get; init; } = 0.5;
    /// <summary>From dark to bright.</summary>
    public double Curve8580 { get; init; } = 0.5;
    public FilterCapacitors Capacitors6581 { get; init; }
    public CombinedWaveforms CombinedWaveforms { get; init; }
    /// <summary>How much the converters of the 6581 leak, which bends its waves.</summary>
    public double DacLeakage { get; init; } = 1;
    /// <summary>How loud the 6581 plays samples.</summary>
    public double Offset6581 { get; init; } = 1;
    /// <summary>The high-pass behind the chip: 0 is 1.6 Hz, 1 is 16 Hz.</summary>
    public double DcBlocker { get; init; }
    /// <summary>0 to 8.</summary>
    public int Noise { get; init; } = 5;
    public bool StrongPulseSaw { get; init; }
    /// <summary>Makes samples of the volume register audible on the 8580.</summary>
    public bool DigiBoost { get; init; }
    public bool FilterOff { get; init; }

    /// <summary>Without what makes no difference for its engine, and null when nothing is left to say.</summary>
    [JsonIgnore]
    public ChipSound? Reduced
    {
        get
        {
            ChipSound sound = Engine == SoundEngine.SidLite ? new ChipSound { Engine = Engine, Chip = Chip } : this;
            return sound == Default ? null : sound;
        }
    }

    [JsonIgnore]
    public bool IsValid => new[] { Curve6581, Range6581, Curve8580, DacLeakage, Offset6581, DcBlocker }.All(v => v is >= 0 and <= 1)
        && Noise is >= 0 and <= 8 && Enum.IsDefined(Engine) && Enum.IsDefined(Chip) && Enum.IsDefined(Capacitors6581) && Enum.IsDefined(CombinedWaveforms);
}

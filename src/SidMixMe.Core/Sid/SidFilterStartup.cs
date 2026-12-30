using ReSidFp;
using SidMixMe.Mixing;
using SidPlayFp;

namespace SidMixMe.Sid;

/// <summary>
/// SidMixMe 0.5.6 loaded a standard preview while the last 6581 range and
/// capacitors were still selected. They affect the warm-up before the first
/// audio block. Only the range and capacitors of the immutable profile are reused.
/// </summary>
internal static class SidFilterStartup
{
    private static ChipSound? _previous;

    internal static void Remember(ChipSound? sound) => Volatile.Write(ref _previous, sound);

    internal static double Range(ChipSound? sound) =>
        sound is null or { Range6581: 0.5 } ? 19.0 / 39 : sound.Range6581;

    internal static CapsType Caps(ChipSound? sound) => sound?.Capacitors6581 switch
    {
        FilterCapacitors.Pf2200 => CapsType.Pf2200,
        FilterCapacitors.Pf330 => CapsType.Pf330,
        _ => CapsType.Pf470
    };

    internal static ReSidFpBuilder CreateBuilder()
    {
        var builder = new ReSidFpBuilder();
        var previous = Volatile.Read(ref _previous);
        if (previous is not null)
        {
            builder.FilterRange6581 = Range(previous);
            builder.Capacitors6581 = Caps(previous);
        }
        return builder;
    }

    internal static void Reset(ReSidFpBuilder builder)
    {
        builder.FilterRange6581 = Range(null);
        builder.Capacitors6581 = Caps(null);
    }
}

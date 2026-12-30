using SidPlayFp;
using SidMixMe.Mixing;

namespace SidMixMe.Sid;

public enum SidModel { Mos6581, Mos8580 }

/// <summary>
/// Everything a tune wrote to its SID chips. Each voice is rendered from this, at
/// any tempo and pitch, without running the tune again.
/// </summary>
public sealed class SidRecording
{
    public required SidWrite[] Writes { get; init; }
    public required double CpuHz { get; init; }
    public required long StartCycle { get; init; }
    public required long EndCycle { get; init; }
    public required IReadOnlyList<SidModel> Chips { get; init; }
    public int Songs { get; init; }
    public int Song { get; init; }

    /// <summary>The tune also plays an FM chip, which is not part of the recording.</summary>
    public bool HasOpl { get; init; }

    /// <summary>How the chips are emulated; null is the normal way.</summary>
    public ChipSound? Sound { get; private init; }

    public double Seconds => (EndCycle - StartCycle) / CpuHz;

    /// <summary>The same tune with other writes and another end.</summary>
    public SidRecording With(SidWrite[] writes, long endCycle) => With(writes, endCycle, Chips, Sound);

    /// <summary>The same tune on other chips.</summary>
    public SidRecording With(ChipSound? sound) => With(Writes, EndCycle,
        sound is null or { Chip: ChipChoice.AsTune } ? Chips : [.. Chips.Select(_ => sound.Chip == ChipChoice.Mos8580 ? SidModel.Mos8580 : SidModel.Mos6581)], sound);

    private SidRecording With(SidWrite[] writes, long endCycle, IReadOnlyList<SidModel> chips, ChipSound? sound) => new()
    {
        Writes = writes,
        CpuHz = CpuHz,
        StartCycle = StartCycle,
        EndCycle = endCycle,
        Chips = chips,
        Sound = sound,
        Songs = Songs,
        Song = Song,
        HasOpl = HasOpl
    };

    public static SidRecording Record(byte[] sid, int song, double seconds, C64Roms roms, CancellationToken cancel = default) =>
        Record(sid, song, seconds, roms, cancel, null);

    internal static SidRecording Record(byte[] sid, int song, double seconds, C64Roms roms, CancellationToken cancel,
        Action<SidRecording>? progress)
    {
        cancel.ThrowIfCancellationRequested();
        if (sid.Length == 0 || !double.IsFinite(seconds) || seconds <= 0)
            throw new InvalidDataException("Nothing to record.");

        var tune = SidTune.Parse(sid);
        using var builder = new RecordingBuilder(cancel);
        using var player = SidPlayback.Start(tune, song, 44100, roms, builder);
        double hz = SidPlayback.ClockRate(player);
        long start = player.Clock;
        long end = checked(start + (long)Math.Round(seconds * hz, MidpointRounding.AwayFromZero));
        var chips = new SidModel[Math.Min(3, player.ChipCount)];
        for (int i = 0; i < chips.Length; i++)
            chips[i] = SidPlayback.ModelOf(player, i);

        // Snapshot the growing bus log, never the player. The emulation continues
        // from the same clock, including the end of the last block at each cut.
        void RunTo(long until)
        {
            while (player.Clock < until)
            {
                cancel.ThrowIfCancellationRequested();
                SidPlayback.Step(player);
            }
            cancel.ThrowIfCancellationRequested();
        }
        SidRecording Snapshot(long until) => new()
        {
            Writes = [.. builder.Writes],
            CpuHz = hz,
            StartCycle = start,
            EndCycle = until,
            Chips = chips,
            Songs = tune.Songs,
            Song = player.Song,
            HasOpl = player.InstalledOpl
        };
        if (progress is not null)
        {
            foreach (int duration in new[] { 30, TuneAnalysis.GridSeconds })
            {
                long cut = start + (long)Math.Round(duration * hz, MidpointRounding.AwayFromZero);
                if (cut >= end) break;
                RunTo(cut);
                progress(Snapshot(cut));
            }
        }
        RunTo(end);
        return Snapshot(end);
    }

    /// <summary>Renders the voices of a mask (bit 0 is voice 1) of one chip.</summary>
    public short[] Render(int chip, uint voices, int sampleRate, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        short[] samples = NewBuffer(sampleRate);
        int count = new ManagedChip.Reader(this, chip, voices, sampleRate).Read(samples, cancel);
        Array.Resize(ref samples, count);
        return samples;
    }

    /// <summary>Room for a whole recording including SIDLite's fractional sample clock.</summary>
    internal short[] NewBuffer(int sampleRate) => new short[(long)Math.Ceiling(Seconds * sampleRate * 1.003) + 64];

    /// <summary>The first chip through the full C64 player for comparison with the write replay.</summary>
    public static short[] Reference(byte[] sid, int song, int samples, int sampleRate, C64Roms roms)
    {
        using var player = new SidPreview(sid, song, sampleRate, roms, null, firstChipOnly: true);
        var buffer = new short[samples];
        player.Read(buffer);
        return buffer;
    }
}

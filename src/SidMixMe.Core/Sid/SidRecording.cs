using SidMixMe.Interop;
using SidMixMe.Mixing;

namespace SidMixMe.Sid;

public enum SidModel { Mos6581, Mos8580 }

/// <summary>
/// Everything a tune wrote to its SID chips. Each voice is rendered from this, at
/// any tempo and pitch, without running the tune again.
/// </summary>
public sealed unsafe class SidRecording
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

    public static SidRecording Record(byte[] sid, int song, double seconds, C64Roms roms, CancellationToken cancel = default)
    {
        int stop = 0;
        int* stopAt = &stop;
        using CancellationTokenRegistration registration = cancel.Register(() => Volatile.Write(ref *stopAt, 1));

        nint handle;
        fixed (byte* data = sid, kernal = roms.Kernal, basic = roms.Basic, chargen = roms.Chargen)
            handle = SidMixNative.sidmix_record(data, sid.Length, song, seconds, kernal, basic, chargen, stopAt);
        if (handle == 0)
        {
            cancel.ThrowIfCancellationRequested();
            throw new InvalidDataException(SidMixNative.LastError);
        }

        try
        {
            NativeRecordingInfo info;
            SidMixNative.sidmix_recording_info(handle, &info);
            var chips = new SidModel[info.Chips];
            for (int i = 0; i < chips.Length; i++)
                chips[i] = info.Models[i] == 1 ? SidModel.Mos8580 : SidModel.Mos6581;
            return new SidRecording
            {
                Writes = new ReadOnlySpan<SidWrite>(SidMixNative.sidmix_recording_writes(handle), checked((int)info.WriteCount)).ToArray(),
                CpuHz = info.CpuHz,
                StartCycle = info.StartCycle,
                EndCycle = info.EndCycle,
                Chips = chips,
                Songs = info.Songs,
                Song = info.Song,
                HasOpl = info.HasOpl != 0
            };
        }
        finally
        {
            SidMixNative.sidmix_recording_free(handle);
        }
    }

    /// <summary>Renders the voices of a mask (bit 0 is voice 1) of one chip.</summary>
    public short[] Render(int chip, uint voices, int sampleRate, CancellationToken cancel = default) =>
        RenderWithProgress(chip, voices, sampleRate, null, cancel);

    /// <param name="progress">Holds the number of samples done so far; may be null.</param>
    internal short[] RenderWithProgress(int chip, uint voices, int sampleRate, long* progress, CancellationToken cancel)
    {
        short[] samples = NewBuffer(sampleRate);
        Array.Resize(ref samples, RenderInto(samples, chip, voices, sampleRate, progress, cancel));
        return samples;
    }

    /// <summary>Room for a rendering of the whole recording; SIDLite gives up to 0.2 % more than asked for.</summary>
    internal short[] NewBuffer(int sampleRate) => new short[(long)Math.Ceiling(Seconds * sampleRate * 1.003) + 64];

    /// <summary>Renders into a buffer others may already read up to the progress. Returns the number of samples.</summary>
    internal int RenderInto(short[] samples, int chip, uint voices, int sampleRate, long* progress, CancellationToken cancel)
    {
        int stop = 0;
        int* stopAt = &stop;
        using CancellationTokenRegistration registration = cancel.Register(() => Volatile.Write(ref *stopAt, 1));

        long count;
        NativeSound sound = new(Sound ?? ChipSound.Default);
        fixed (SidWrite* writes = Writes)
        fixed (short* output = samples)
            count = SidMixNative.sidmix_render(writes, Writes.Length, CpuHz, StartCycle, EndCycle,
                chip, (int)Chips[chip], voices, sampleRate, Sound is null ? null : &sound, output, samples.Length, stopAt, progress);
        cancel.ThrowIfCancellationRequested();
        if (count < 0)
            throw new InvalidOperationException(SidMixNative.LastError);
        return (int)count;
    }

    /// <summary>The first chip as libsidplayfp plays it by itself, for the checks.</summary>
    public static short[] Reference(byte[] sid, int song, int samples, int sampleRate, C64Roms roms)
    {
        var buffer = new short[samples];
        long count;
        fixed (byte* data = sid, kernal = roms.Kernal, basic = roms.Basic, chargen = roms.Chargen)
        fixed (short* output = buffer)
            count = SidMixNative.sidmix_reference(data, sid.Length, song, sampleRate, kernal, basic, chargen, output, samples);
        return count == samples ? buffer : throw new InvalidDataException(SidMixNative.LastError);
    }
}

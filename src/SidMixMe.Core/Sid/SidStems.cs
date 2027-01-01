using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Sid;

/// <summary>
/// Renders the audio the timeline works with: for each chip its three voices and a
/// rest. The rest is what the chip's mix has beyond the sum of its voices: samples
/// played through the volume register, and the little the voices do to each other in
/// the analogue filter. The four together give exactly the original.
/// </summary>
public static class SidStems
{
    private const int VolumeRegister = 0x18;

    /// <param name="arrange">Makes the recording a track is rendered from; null leaves the tune as it is.</param>
    /// <param name="hasOwnLoop">Tracks that go their own way. What is left for the rest is
    /// then worked out from the voice without its loop.</param>
    /// <param name="live">Is given the tracks while they grow, for an unarranged tune.</param>
    public static StemData Render(SidRecording recording, int sampleRate,
        Func<SidRecording, int?, SidRecording>? arrange, Func<int, bool>? hasOwnLoop, Action<double>? progress, CancellationToken cancel,
        Action<LiveStems>? live = null) =>
        Render(recording, sampleRate, arrange, hasOwnLoop, progress, cancel, live, RenderPool.Default);

    internal static StemData Render(SidRecording recording, int sampleRate,
        Func<SidRecording, int?, SidRecording>? arrange, Func<int, bool>? hasOwnLoop, Action<double>? progress,
        CancellationToken cancel, Action<LiveStems>? live, RenderBudget budget, OriginalPcm.Lease? shared = null)
    {
        const int PerChip = Clip.TracksPerChip, Rest = PerChip - 1;
        const uint All = 7;
        int chips = recording.Chips.Count;
        var profiles = Profile(recording, cancel);
        bool[] hasSamples = [.. profiles.Select(p => p.HasSamples)];
        var zeroRest = new bool[chips];
        var jobs = new List<(int Track, bool Plain, SidRecording Source, uint Voices)>();
        SidRecording mixed = arrange?.Invoke(recording, null) ?? recording;
        for (int chip = 0; chip < chips; chip++)
        {
            SidRecording clean = !hasSamples[chip] ? recording : WithoutSamples(recording, chip, profiles[chip], cancel);
            SidRecording voices = hasSamples[chip] ? arrange?.Invoke(clean, null) ?? clean : mixed;
            for (int voice = 0; voice < Rest; voice++)
            {
                int track = chip * PerChip + voice;
                // A voice that never gets a waveform is only the chip's constant, which the rest keeps.
                bool silent = (profiles[chip].Sounding & (1 << voice)) == 0;
                // A live render publishes progress in track order. Only it
                // needs placeholder jobs for absent oscillators.
                if (silent && (live is null || arrange is not null)) continue;
                bool own = arrange is not null && hasOwnLoop?.Invoke(track) == true;
                jobs.Add((track, true, voices, silent ? 0 : 1u << voice));
                if (own && !silent)
                    jobs.Add((track, false, arrange!(clean, track), 1u << voice));
            }
            // If disabling the other two voices changes no control writes,
            // the isolated voice already is the chip mix. An independent loop
            // still uses its own render, just as with a nonzero residual.
            zeroRest[chip] = !hasSamples[chip] && profiles[chip].Sounding is 1 or 2 or 4 &&
                SameAsMix(mixed, chip, profiles[chip].Sounding, cancel);
            if (!zeroRest[chip] || live is not null && arrange is null)
                jobs.Add((chip * PerChip + Rest, true, mixed, zeroRest[chip] ? 0 : All));
        }

        var plain = new short[chips * PerChip][];
        var looped = new short[chips * PerChip][];
        LiveStems? growing = null;
        if (live is not null && arrange is null)
        {
            for (int i = 0; i < plain.Length; i++)
                plain[i] = recording.NewBuffer(sampleRate);
            growing = new LiveStems([.. plain], hasSamples, recording.Seconds, RateOf(recording, sampleRate))
            {
                ZeroRest = zeroRest
            };
            live(growing);
        }
        RunJobs();
        if (growing is not null)
            return growing.Finish();

        for (int chip = 0; chip < chips; chip++)
        {
            int track = chip * PerChip;
            if (zeroRest[chip])
            {
                int length = plain[track + System.Numerics.BitOperations.TrailingZeroCount((uint)profiles[chip].Sounding)].Length;
                for (int i = 0; i < PerChip; i++) plain[track + i] ??= new short[length];
                continue;
            }
            short[] rest = plain[track + Rest];
            for (int voice = 0; voice < Rest; voice++)
                plain[track + voice] ??= new short[rest.Length];
            short[] a = plain[track], b = plain[track + 1], c = plain[track + 2];
            for (int i = 0; i < rest.Length; i++)
                rest[i] = (short)Math.Clamp(rest[i] - a[i] - b[i] - c[i], short.MinValue, short.MaxValue);
        }
        return new StemData([.. plain.Select((samples, i) => looped[i] ?? samples)], hasSamples, mixed.Seconds, plain[0].Length);

        void RunJobs()
        {
            var done = new long[jobs.Count];
            double total = jobs.Count * mixed.Seconds * sampleRate;
            using var ended = new ManualResetEvent(false);
            var timer = new Timer(_ =>
            {
                progress?.Invoke(Math.Min(1, done.Sum(d => Math.Min(d, total / jobs.Count)) / total));
                growing?.Advance(done);
            }, null, 100, 100);
            try
            {
                var readers = new IChipReader?[jobs.Count];
                RenderPool.Run(jobs.Count, budget, cancel, i =>
                {
                    cancel.ThrowIfCancellationRequested();
                    var job = jobs[i];
                    if (job.Voices == 0)
                    {
                        Volatile.Write(ref done[i], long.MaxValue / jobs.Count);
                        if (growing is not null)
                            growing.Lengths[i] = int.MaxValue;
                        return false;
                    }
                    int chip = job.Track / PerChip;
                    var reader = readers[i] ??= shared != null && arrange == null && (job.Voices == All || zeroRest[chip])
                        ? shared.Reader(chip) : new ManagedChip.Reader(job.Source, chip, job.Voices, sampleRate);
                    ref short[] samples = ref (job.Plain ? plain : looped)[job.Track];
                    samples ??= job.Source.NewBuffer(sampleRate);
                    int at = (int)done[i];
                    int length = Math.Min(8192, samples.Length - at);
                    int count = reader.Read(samples.AsSpan(at, length), cancel);
                    Volatile.Write(ref done[i], at + count);
                    if (count == length && at + count < samples.Length) return true;
                    if (growing is not null)
                        growing.Lengths[i] = at + count;
                    else
                        Array.Resize(ref samples, at + count);
                    return false;
                });
            }
            finally
            {
                // A last call may still be running, and it reads the tracks.
                if (timer.Dispose(ended))
                    ended.WaitOne();
            }
        }
    }

    // Test the actual arranged stream, including any loop-boundary writes.
    // ManagedChip masks every inactive control register with 0x0e. If that
    // would alter even a gate on a silent oscillator, render the full mix.
    private static bool SameAsMix(SidRecording mixed, int chip, int mask, CancellationToken cancel)
    {
        if (mixed.Sound?.DigiBoost == true) return false;
        int control = 4 + 7 * System.Numerics.BitOperations.TrailingZeroCount((uint)mask);
        for (int i = 0; i < mixed.Writes.Length; i++)
        {
            if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
            ref readonly var write = ref mixed.Writes[i];
            if (write.Chip == chip && write.Register != control && write.Register is 4 or 11 or 18 &&
                (write.Value & 0xf1) != 0) return false;
        }
        return true;
    }

    private const int SampleWritesPerWindow = 10;

    private struct ChipProfile
    {
        public int Sounding;
        public bool HasSamples;
        public Dictionary<long, int>? VolumeChanges;
    }

    /// <summary>One bus scan across all chips, including silent voices. The
    /// register stream remains immutable while the jobs run in parallel.</summary>
    private static ChipProfile[] Profile(SidRecording recording, CancellationToken cancel)
    {
        var profiles = new ChipProfile[recording.Chips.Count];
        long window = (long)(recording.CpuHz / 50);
        var source = recording.Writes;
        for (int i = 0; i < source.Length; i++)
        {
            if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
            ref readonly SidWrite write = ref source[i];
            ref ChipProfile profile = ref profiles[write.Chip];
            if (write.Register == VolumeRegister && write.Cycle >= recording.StartCycle)
            {
                var counts = profile.VolumeChanges ??= [];
                long frame = write.Cycle / window;
                int count = counts.GetValueOrDefault(frame);
                if (count < SampleWritesPerWindow && (counts[frame] = count + 1) == SampleWritesPerWindow)
                    profile.HasSamples = true;
            }
            else if ((write.Value & 0xf0) != 0)
                profile.Sounding |= write.Register switch { 4 => 1, 11 => 2, 18 => 4, _ => 0 };
        }
        return profiles;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(double, int, SoundEngine), double> Rates = new();

    /// <summary>The rate the resampler really gives, measured on a little silence. The
    /// length of a rendering tells it more exactly, but only when that is done.</summary>
    private static double RateOf(SidRecording recording, int sampleRate) => Rates.GetOrAdd((recording.CpuHz, sampleRate, recording.Sound?.Engine ?? SoundEngine.ReSidFp), _ =>
    {
        SidRecording silence = recording.With([], recording.StartCycle + (long)(recording.CpuHz * 2));
        return silence.Render(0, 0, sampleRate).Length / silence.Seconds;
    });

    /// <summary>
    /// Holds the volume at its maximum wherever a tune plays samples through it. Every
    /// voice would otherwise carry its own copy of them. Ordinary fades stay.
    /// </summary>
    private static SidRecording WithoutSamples(SidRecording recording, int chip, ChipProfile profile, CancellationToken cancel)
    {
        long window = (long)(recording.CpuHz / 50);
        var writes = (SidWrite[])recording.Writes.Clone();
        for (int i = 0; i < writes.Length; i++)
        {
            if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
            if (writes[i].Chip == chip && writes[i].Register == VolumeRegister
                && profile.VolumeChanges!.GetValueOrDefault(writes[i].Cycle / window) >= SampleWritesPerWindow)
                writes[i].Value |= 0x0f;
        }
        return recording.With(writes, recording.EndCycle);
    }
}

/// <summary>Tracks that can be read up to <see cref="Ready"/> while the rest is still being rendered.</summary>
public sealed class LiveStems(short[][] tracks, bool[] hasSamples, double seconds, double samplesPerSecond)
{
    private const int Margin = 1024;
    private int _ready;

    public short[][] Tracks { get; } = tracks;
    public bool[] HasSamples => hasSamples;
    public double Seconds => seconds;
    public double SamplesPerSecond => samplesPerSecond;

    internal bool[]? ZeroRest { get; init; }

    /// <summary>Samples that are final in all tracks.</summary>
    public int Ready => Volatile.Read(ref _ready);

    /// <summary>What each track's rendering returned.</summary>
    internal int[] Lengths { get; } = new int[tracks.Length];

    internal void Advance(long[] done)
    {
        long least = long.MaxValue;
        for (int i = 0; i < done.Length; i++)
            least = Math.Min(least, Volatile.Read(ref done[i]));
        TakeVoicesFromMix((int)Math.Max(0, least - Margin));
    }

    /// <summary>The fourth track of a chip is rendered as its mix and becomes what the voices leave of it.</summary>
    private void TakeVoicesFromMix(int to)
    {
        lock (Tracks)
        {
            if (to <= _ready)
                return;
            for (int first = 0; first < Tracks.Length; first += Clip.TracksPerChip)
            {
                if (ZeroRest?[first / Clip.TracksPerChip] == true) continue;
                short[] a = Tracks[first], b = Tracks[first + 1], c = Tracks[first + 2], rest = Tracks[first + 3];
                for (int i = _ready; i < to; i++)
                    rest[i] = (short)Math.Clamp(rest[i] - a[i] - b[i] - c[i], short.MinValue, short.MaxValue);
            }
            Volatile.Write(ref _ready, to);
        }
    }

    internal StemData Finish()
    {
        int length = Lengths.Min();
        TakeVoicesFromMix(length);
        return new StemData(Tracks, hasSamples, seconds, length);
    }
}

/// <param name="Tracks">Four for each chip; only <paramref name="Length"/> samples of each count.</param>
/// <param name="HasSamples">For each chip, whether it plays samples through the volume register.</param>
public sealed record StemData(short[][] Tracks, bool[] HasSamples, double Seconds, int Length);

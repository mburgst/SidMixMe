using System.Numerics;
using System.Text.Json.Serialization;
using SidMixMe.Mixing;

namespace SidMixMe.Sid;

public sealed partial record TuneAnalysis
{
    [JsonInclude] internal DjPatterns? Patterns { get; init; }
}

// One cell per oscillator and complete bar on the recording's long grid.
// Gates and noise are separate: a kick and a pitched bass often share a voice.
internal readonly record struct DjCell(ushort Gates, ushort Noise, ushort Notes, byte Height)
{
    // Four 12-bit pitch-class masks. Keeping them separate preserves the
    // order of a moving bass even if two bars contain the same chord.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ulong BeatNotes { get; init; }

    internal int Hits => BitOperations.PopCount((uint)(Gates | Noise));
    internal double Similarity(DjCell other)
    {
        int same = BitOperations.PopCount((uint)(Gates & other.Gates)) + BitOperations.PopCount((uint)(Noise & other.Noise));
        int any = BitOperations.PopCount((uint)(Gates | other.Gates)) + BitOperations.PopCount((uint)(Noise | other.Noise));
        return any == 0 ? 0 : (double)same / any;
    }
}

internal sealed partial record DjPatterns(int Voices, DjCell[] Cells, byte[] Pulse)
{
    public bool MeasuredBeats { get; init; }
    internal const int MaxBars = 4096;
    public bool Equals(DjPatterns? other) => ReferenceEquals(this, other) || other is not null && Voices == other.Voices &&
        MeasuredBeats == other.MeasuredBeats && Cells.AsSpan().SequenceEqual(other.Cells) && Pulse.AsSpan().SequenceEqual(other.Pulse);
    public override int GetHashCode() => HashCode.Combine(Voices, Pulse.Length);

    internal bool Valid => Voices is 3 or 6 or 9 && Pulse is { Length: <= MaxBars } &&
        Cells?.Length == Pulse.Length * Voices && Cells.All(c => c.Notes < 4096 && c.Height <= 108 && c.BeatNotes >> 48 == 0)
        && Pulse.All(p => p <= 100);

    internal DjCell Cell(int bar, int voice) => bar >= 0 && bar < Pulse.Length && voice > 0 && voice <= Voices
        ? Cells[bar * Voices + voice - 1] : default;

    internal static DjPatterns? Measure(SidRecording recording, TuneAnalysis grid, CancellationToken cancel)
    {
        if (grid.Bpm is not (>= Beats.MinBpm and <= Beats.MaxBpm)) return null;
        double period = 240 / grid.Bpm.Value;
        int n = recording.Chips.Count * 3;
        double count = Math.Floor((recording.Seconds - grid.FirstBeat) / period);
        if (count is < 1 or > MaxBars || n is not (3 or 6 or 9)) return null;
        var cells = new DjCell[(int)count * n];
        var pulse = new byte[(int)count];
        var control = new int[n];
        var frequency = new int[n];
        var pitches = new int[n * 12];
        var beatPitches = new int[n * 12];
        var sum = new int[n];
        var pitched = new int[n];
        int cursor = 0;
        for (int bar = 0; bar < pulse.Length; bar++)
        {
            cancel.ThrowIfCancellationRequested();
            double start = grid.FirstBeat + bar * period;
            Array.Clear(pitches);
            Array.Clear(sum);
            Array.Clear(pitched);
            int attacks = 0;
            double x3 = 0, y3 = 0, x4 = 0, y4 = 0;
            // Sample settled registers three times per sixteenth, after both
            // frequency bytes have landed. Keep short gate and noise attacks too.
            for (int tick = 0; tick < 48; tick++)
            {
                double until = start + (tick + 1) * period / 48;
                while (cursor < recording.Writes.Length)
                {
                    if ((cursor & 4095) == 0) cancel.ThrowIfCancellationRequested();
                    ref readonly var w = ref recording.Writes[cursor];
                    double at = (w.Cycle - recording.StartCycle) / recording.CpuHz;
                    if (at >= until) break;
                    cursor++;
                    int v = w.Register / 7, offset = w.Register % 7;
                    if (v >= 3 || offset is not (0 or 1 or 4)) continue;
                    int i = w.Chip * 3 + v;
                    if (offset == 0) frequency[i] = (frequency[i] & 0xff00) | w.Value;
                    else if (offset == 1) frequency[i] = (frequency[i] & 255) | (w.Value << 8);
                    else
                    {
                        int rise = w.Value & ~control[i];
                        control[i] = w.Value;
                        if ((rise & 0x81) == 0) continue;
                        double fraction = (at - start) / period;
                        int slot = (int)Math.Round(fraction * 16);
                        int target = bar + (slot == 16 ? 1 : 0);
                        if (slot < 0 || target >= pulse.Length) continue;
                        ref var cell = ref cells[target * n + i];
                        int bit = 1 << (slot % 16);
                        if ((rise & 128) != 0) cell = cell with { Noise = (ushort)(cell.Noise | bit) };
                        if ((rise & 1) == 0) continue;
                        cell = cell with { Gates = (ushort)(cell.Gates | bit) };
                        // A stable triplet subdivision can also be interpreted as
                        // straight sixteenths at 3/4 tempo in a short section scan.
                        double phase = fraction * 8 * Math.PI;
                        var (s3, c3) = Math.SinCos(phase * 3);
                        var (s4, c4) = Math.SinCos(phase * 4);
                        x3 += c3; y3 += s3; x4 += c4; y4 += s4;
                        attacks++;
                    }
                }
                for (int i = 0; i < n; i++)
                {
                    if ((control[i] & 0x81) != 1 || (control[i] & 0x70) == 0 || frequency[i] <= 100) continue;
                    int note = (int)Math.Round(69 + 12 * Math.Log2(frequency[i] * recording.CpuHz / (1 << 24) / 440) - grid.Tuning);
                    if (note is < 20 or > 108) continue;
                    pitches[i * 12 + note % 12]++;
                    beatPitches[i * 12 + note % 12]++;
                    sum[i] += note;
                    pitched[i]++;
                }
                if (tick % 12 == 11)
                {
                    for (int i = 0; i < n; i++)
                    {
                        ulong mask = 0;
                        for (int j = 0; j < 12; j++)
                            if (beatPitches[i * 12 + j] >= 2) mask |= 1UL << j;
                        ref var beat = ref cells[bar * n + i];
                        beat = beat with { BeatNotes = beat.BeatNotes | (mask << (tick / 12 * 12)) };
                    }
                    Array.Clear(beatPitches);
                }
            }
            if (attacks >= 4)
                pulse[bar] = (byte)Math.Round(100 * Math.Sqrt(Math.Max(x3 * x3 + y3 * y3, x4 * x4 + y4 * y4)) / attacks);
            for (int i = 0; i < n; i++)
            {
                if (pitched[i] < 3) continue;
                ushort notes = 0;
                for (int j = 0; j < 12; j++)
                    if (pitches[i * 12 + j] * 5 >= pitched[i]) notes |= (ushort)(1 << j);
                ref var cell = ref cells[bar * n + i];
                cell = cell with { Notes = notes, Height = (byte)(sum[i] / pitched[i]) };
            }
        }
        return new(n, cells, pulse) { MeasuredBeats = true };
    }
}

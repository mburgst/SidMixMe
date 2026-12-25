using SidMixMe.Interop;
using SidMixMe.Mixing;

namespace SidMixMe.Sid;

/// <summary>
/// Rearranges a recording: loops written out, tempo and pitch changed. The chips then
/// play the result as if the C64 had played it that way.
/// </summary>
public static class SidArranger
{
    /// <summary>
    /// Writes closer together than this belong to one call of the play routine. Their
    /// spacing is kept: hard restarts and waveform tricks depend on it. Only the idle
    /// time between the calls is stretched, as if the routine were called more slowly.
    /// </summary>
    private const long BurstGapCycles = 1500;

    private const int Registers = 25;

    public static SidRecording Apply(SidRecording source, IReadOnlyList<Piece> pieces, TimeMap time, double semitones)
    {
        SidWrite[] writes = Pitch(source.Writes, Math.Pow(2, semitones / 12));
        long start = source.StartCycle;
        int first = LowerBound(writes, start);
        var result = new List<SidWrite>(writes.Length + 64);
        for (int i = 0; i < first; i++)
            result.Add(writes[i]);

        long last = start;
        double expected = 0;
        foreach (Piece piece in pieces)
        {
            long begin = Target(piece.From);
            if (piece.Source < 0)
            {
                Silence(result, source.Chips.Count, Math.Max(begin, last + 1));
                expected = -1;
                continue;
            }

            long from = start + (long)Math.Round(piece.Source * source.CpuHz);
            long to = from + (long)Math.Round((piece.To - piece.From) * source.CpuHz);
            int index = LowerBound(writes, from), end = LowerBound(writes, to);
            if (Math.Abs(piece.Source - expected) > 1e-6)
            {
                last = Math.Max(begin, last + 1);
                Restore(result, writes, index, source.Chips.Count, last);
            }
            expected = piece.Source + piece.To - piece.From;

            long previous = long.MinValue / 2, burstSource = 0, burstTarget = 0;
            for (; index < end; index++)
            {
                SidWrite write = writes[index];
                if (write.Cycle - previous > BurstGapCycles)
                {
                    burstSource = write.Cycle;
                    // A call that no longer fits before its turn follows the last directly.
                    burstTarget = Math.Max(Target(piece.From + (write.Cycle - from) / source.CpuHz), last + 1);
                }
                previous = write.Cycle;
                last = burstTarget + (write.Cycle - burstSource);
                result.Add(write with { Cycle = last });
            }
        }

        return source.With([.. result], Target(pieces[^1].To));

        long Target(double arranged) => start + (long)Math.Round(time.ToHeard(arranged) * source.CpuHz);
    }

    private static int LowerBound(SidWrite[] writes, long cycle)
    {
        int low = 0, high = writes.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (writes[middle].Cycle < cycle) low = middle + 1; else high = middle;
        }
        return low;
    }

    /// <summary>After a jump the chips get every register as it was at that place of the tune.</summary>
    private static void Restore(List<SidWrite> result, SidWrite[] writes, int end, int chips, long cycle)
    {
        var values = new byte[chips * 32];
        for (int i = 0; i < end; i++)
            values[writes[i].Chip * 32 + (writes[i].Register & 31)] = writes[i].Value;
        for (int chip = 0; chip < chips; chip++)
            for (int register = 0; register < Registers; register++)
                result.Add(new SidWrite { Cycle = cycle, Chip = (byte)chip, Register = (byte)register, Value = values[chip * 32 + register] });
    }

    private static void Silence(List<SidWrite> result, int chips, long cycle)
    {
        for (int chip = 0; chip < chips; chip++)
            for (int voice = 0; voice < 3; voice++)
                result.Add(new SidWrite { Cycle = cycle, Chip = (byte)chip, Register = (byte)(voice * 7 + 4), Value = 0 });
    }

    /// <summary>
    /// Scales the 16-bit frequencies. A tune writes them one byte at a time and often
    /// only one of the two, so both bytes are written whenever either changes.
    /// </summary>
    private static SidWrite[] Pitch(SidWrite[] writes, double factor)
    {
        if (factor == 1)
            return (SidWrite[])writes.Clone();

        Span<int> frequency = stackalloc int[3 * 3];
        var result = new List<SidWrite>(writes.Length + writes.Length / 2);
        foreach (SidWrite write in writes)
        {
            int voice = write.Register / 7;
            int offset = write.Register % 7;
            if (voice > 2 || offset > 1)
            {
                result.Add(write);
                continue;
            }

            ref int value = ref frequency[write.Chip * 3 + voice];
            value = offset == 0 ? (value & 0xff00) | write.Value : (value & 0x00ff) | (write.Value << 8);
            // The register ends at 65535, near 3.9 kHz; what would go beyond stays there.
            int scaled = Math.Min(0xffff, (int)Math.Round(value * factor));
            result.Add(write with { Register = (byte)(voice * 7), Value = (byte)scaled });
            result.Add(write with { Register = (byte)(voice * 7 + 1), Value = (byte)(scaled >> 8) });
        }

        return result.ToArray();
    }
}

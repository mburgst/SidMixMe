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
        // Count the exact output once. A long loop should not need a second
        // copy of the complete bus log, or repeated growth of a large List.
        var ranges = new (long From, int Index, int End, bool Jump)[pieces.Count];
        int chips = source.Chips.Count, length = first;
        double expected = 0;
        for (int i = 0; i < pieces.Count; i++)
        {
            Piece piece = pieces[i];
            if (piece.Source < 0)
            {
                length = checked(length + chips * 3);
                expected = -1;
                continue;
            }

            long from = start + (long)Math.Round(piece.Source * source.CpuHz);
            long to = from + (long)Math.Round((piece.To - piece.From) * source.CpuHz);
            int index = LowerBound(writes, from), end = LowerBound(writes, to);
            bool jump = Math.Abs(piece.Source - expected) > 1e-6;
            ranges[i] = (from, index, end, jump);
            length = checked(length + Math.Max(0, end - index) + (jump ? chips * Registers : 0));
            expected = piece.Source + piece.To - piece.From;
        }

        var result = new SidWrite[length];
        writes.AsSpan(0, first).CopyTo(result);
        int at = first, restored = 0;
        byte[] registers = new byte[chips * 32];
        long last = start;
        for (int i = 0; i < pieces.Count; i++)
        {
            Piece piece = pieces[i];
            if (piece.Source < 0)
            {
                long silence = Math.Max(Target(piece.From), last + 1);
                for (int chip = 0; chip < chips; chip++)
                    for (int voice = 0; voice < 3; voice++)
                        result[at++] = new SidWrite { Cycle = silence, Chip = (byte)chip, Register = (byte)(voice * 7 + 4) };
                continue;
            }
            var (from, index, end, jump) = ranges[i];
            if (jump)
            {
                last = Math.Max(Target(piece.From), last + 1);
                // Repeated entries into a loop need the exact same register
                // snapshot. Advance only the difference to the next jump.
                if (index < restored) { Array.Clear(registers); restored = 0; }
                for (; restored < index; restored++)
                {
                    SidWrite w = writes[restored];
                    registers[w.Chip * 32 + (w.Register & 31)] = w.Value;
                }
                for (int chip = 0; chip < chips; chip++)
                    for (int reg = 0; reg < Registers; reg++)
                        result[at++] = new SidWrite { Cycle = last, Chip = (byte)chip, Register = (byte)reg,
                            Value = registers[chip * 32 + reg] };
            }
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
                result[at++] = write with { Cycle = last };
            }
        }

        return source.With(result, Target(pieces[^1].To));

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

    /// <summary>
    /// Scales the 16-bit frequencies. A tune writes them one byte at a time and often
    /// only one of the two, so both bytes are written whenever either changes.
    /// </summary>
    private static SidWrite[] Pitch(SidWrite[] writes, double factor)
    {
        if (factor == 1)
            return writes; // read-only throughout Apply

        Span<int> frequency = stackalloc int[3 * 3];
        frequency.Clear();
        int extra = 0;
        foreach (SidWrite write in writes)
            if (write.Register is 0 or 1 or 7 or 8 or 14 or 15) extra++;
        var result = new SidWrite[checked(writes.Length + extra)];
        int at = 0;
        foreach (SidWrite write in writes)
        {
            int voice = write.Register / 7;
            int offset = write.Register % 7;
            if (voice > 2 || offset > 1)
            {
                result[at++] = write;
                continue;
            }

            ref int value = ref frequency[write.Chip * 3 + voice];
            value = offset == 0 ? (value & 0xff00) | write.Value : (value & 0x00ff) | (write.Value << 8);
            // The register ends at 65535, near 3.9 kHz; what would go beyond stays there.
            int scaled = Math.Min(0xffff, (int)Math.Round(value * factor));
            result[at++] = write with { Register = (byte)(voice * 7), Value = (byte)scaled };
            result[at++] = write with { Register = (byte)(voice * 7 + 1), Value = (byte)(scaled >> 8) };
        }

        return result;
    }
}

using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal sealed record LoopSuggestion(TuneLoop Loop, int Bars, int Score, string Reason)
{
    public override string ToString() =>
        $"{Score,3}/100   ·   {Bars} bars   ·   {TimeSpan.FromSeconds(Loop.From):h\\:mm\\:ss\\.fff}   ·   +{Loop.To - Loop.From:0.##} s";
}

/// <summary>Compare the state immediately before two candidate downbeats. The SID's
/// registers identify held notes and retriggers even when a voice changes roles.</summary>
internal static class LoopFinder
{
    private sealed record Edge(byte[] Registers, int Attacks);

    public static LoopSuggestion[] Find(Clip source, SidRecording recording, double cursor, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var clip = source.Copy();
        cursor = clip.ToTune(cursor);
        if (clip.Loop is not null) clip.SetLoop(null);
        double end = Math.Min(clip.Out, clip.Length);
        var beats = Beats.Lines(clip, clip.In, end + 1e-6).Where(b => b.At >= clip.In && b.At <= end).ToArray();
        if (beats.Length < 9) return [];
        var registers = new byte[recording.Chips.Count * 32];
        var edges = new Edge[beats.Length];
        int write = 0;
        // A single linear pass serves all five lengths, including multi-SID sources.
        for (int i = 0; i < beats.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            long until = recording.StartCycle + (long)Math.Round(beats[i].At * recording.CpuHz);
            int attacks = 0;
            while (write < recording.Writes.Length && recording.Writes[write].Cycle < until)
            {
                if ((write & 4095) == 0) cancel.ThrowIfCancellationRequested();
                var w = recording.Writes[write++];
                if (w.Chip >= recording.Chips.Count || w.Register >= 32) continue;
                int index = w.Chip * 32 + w.Register;
                if (w.Register is 4 or 11 or 18 && (registers[index] & 1) == 0 && (w.Value & 1) != 0) attacks++;
                registers[index] = w.Value;
            }
            edges[i] = new Edge([.. registers], attacks);
        }

        int Nearest(double time)
        {
            int best = 0;
            for (int k = 1; k < beats.Length; k++)
                if (Math.Abs(beats[k].At - time) < Math.Abs(beats[best].At - time)) best = k;
            return best;
        }
        var cues = (clip.HotCues ?? []).Where(c => c.Kind == HotCueKind.Loop && c.At >= clip.In && c.At <= end)
            .Select(c => Nearest(c.At)).ToHashSet();
        int focus = Nearest(cursor);
        List<LoopSuggestion> best = [];
        foreach (int bars in new[] { 2, 4, 8, 16, 32 })
        {
            List<LoopSuggestion> candidates = [];
            for (int i = 0, j = 4 * bars; j < beats.Length; i++, j++)
            {
                if (beats[i].Number % 4 != 0 && !cues.Contains(i) && i != focus) continue;
                cancel.ThrowIfCancellationRequested();
                double from = beats[i].At, to = beats[j].At;
                if (to - from < 0.1) continue;
                var a = edges[i].Registers;
                var b = edges[j].Registers;
                double levelGap = 0, voices = 0;
                for (int chip = 0; chip < a.Length; chip += 32)
                {
                    levelGap = Math.Max(levelGap, Math.Abs((a[chip + 24] & 15) - (b[chip + 24] & 15)) / 15d);
                    for (int v = chip; v < chip + 21; v += 7)
                    {
                        bool first = (a[v + 4] & 1) != 0, last = (b[v + 4] & 1) != 0;
                        if (first != last) voices += 1;
                        else if (first)
                        {
                            int f = a[v] + a[v + 1] * 256, g = b[v] + b[v + 1] * 256;
                            if ((a[v + 4] >> 4) != (b[v + 4] >> 4) || Math.Abs(f - g) > Math.Max(f, g) * 0.03)
                                voices += 0.8;
                        }
                    }
                }
                var head = clip.Analysis?.Sections?.At(from);
                var tail = clip.Analysis?.Sections?.At(Math.Max(from, to - 0.001));
                double? db = Math.Abs((head?.Loudness - tail?.Loudness) ?? 0);
                if (head?.Loudness is null || tail?.Loudness is null) db = null;
                if (db is double gap) levelGap = Math.Max(levelGap, Math.Min(1, gap / 9));
                double pulse = Math.Min(1, Math.Abs((beats[i + 1].At - from) / (to - beats[j - 1].At) - 1) * 4);
                // Compare the rhythm approaching the seam with the original lead-in.
                int history = Math.Min(4, i);
                double rhythm = 0;
                for (int n = 0; n < history; n++)
                {
                    int x = edges[i - n].Attacks, y = edges[j - n].Attacks;
                    rhythm += (double)Math.Abs(x - y) / Math.Max(1, x + y) / history;
                }
                bool repeated = tail?.RepeatOf is double seen && head is not null && seen >= head.From && seen < head.To;
                double raw = 92 - 30 * Math.Min(1, voices / 3) - 28 * levelGap - 20 * rhythm - 18 * pulse;
                if (cues.Contains(i)) raw += 6;
                if (repeated) raw += 5;
                if (i == focus) raw += 2;
                if (history == 0) raw -= 4;
                if (head?.Energy is <= 0.005 || tail?.Energy is <= 0.005) raw -= 24;
                string levels = db is double difference ? $"Level gap {difference:0.#} LU" : $"SID volume gap {levelGap:P0}";
                string timing = pulse > 0.1 || rhythm > 0.35 ? "Check rhythm" : history > 0 ? "Similar pulse" : "No lead-in";
                string details = (cues.Contains(i) ? "Loop cue · " : "") + (repeated ? "Repeated phrase · " : "") +
                    $"{timing} · {levels} · " + (voices > 0 ? "Held voices change" : "Voice gates match");
                candidates.Add(new(new(from, to, 2), bars, Math.Clamp((int)Math.Round(raw), 0, 100), details));
            }
            best.AddRange(candidates.OrderByDescending(c => c.Score).ThenBy(c => Math.Abs(c.Loop.From - cursor)).Take(3));
        }
        return [.. best.OrderByDescending(c => c.Score).ThenBy(c => Math.Abs(c.Loop.From - cursor))];
    }
}

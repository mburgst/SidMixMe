namespace SidMixMe.Sid;

/// <summary>Register evidence, independent of beat confidence. Scores express how
/// distinct each oscillator's activity is, not a probability of correct classification.</summary>
internal sealed record VoiceEvidence(double Bass, double Drums, double Melody, double Arpeggio, int ArpeggioVoice)
{
    internal bool Valid => Bass is >= 0 and <= 1 && Drums is >= 0 and <= 1 && Melody is >= 0 and <= 1 &&
        Arpeggio is >= 0 and <= 1 && ArpeggioVoice is >= 0 and <= 9 && (ArpeggioVoice > 0) == (Arpeggio > 0);

    internal static VoiceEvidence Measure(VoiceRoles roles, int[] noise, int[] strikes, double[] played,
        double[] pitch, ArpeggioEvidence[] arps)
    {
        int bass = roles.Bass - 1, melody = roles.Melody - 1, drums = roles.Drums - 1;
        double Tonal(int voice, bool low)
        {
            if (played[voice] <= 0.01) return 0;
            double current = pitch[voice] / played[voice], gap = 24;
            if (bass == melody)
                return (current < 52) == low ? Math.Min(0.55, played[voice]) : 0;
            for (int i = 0; i < played.Length; i++)
                if (i != voice && played[i] > 0.01) gap = Math.Min(gap, Math.Abs(current - pitch[i] / played[i]));
            return Math.Min(1, played[voice]) * (0.25 + 0.75 * Math.Min(1, gap / 12));
        }
        double percussion = noise[drums] > 0
            ? Math.Min(1, noise[drums] / 4.0) * noise[drums] / noise.Sum()
            : Math.Min(0.4, strikes[drums] * 0.025 / (1 + played[drums]));
        int rapid = 0;
        for (int i = 1; i < arps.Length; i++) if (arps[i].Repeats > arps[rapid].Repeats) rapid = i;
        double arp = arps[rapid].Repeats < 6 ? 0 : Math.Min(1, arps[rapid].Repeats / 18.0);
        return new(Tonal(bass, true), percussion, Tonal(melody, false), arp, arp == 0 ? 0 : rapid + 1);
    }
}

/// <summary>Recognise a recurring three-note cycle. Reject sub-frame register writes,
/// tiny vibrato, sustained notes and a fast scale with no repeating chord.</summary>
internal struct ArpeggioEvidence
{
    private int _a, _b, _c, _count;
    private double _last;
    internal int Repeats { get; private set; }

    internal void Note(double at, double seconds, double semitone)
    {
        if (seconds < 0.004) return;
        int key = (int)Math.Round(semitone);
        if (at - _last > 0.10) _count = 0;
        if (_count > 0 && key == _c) return;
        if (_count >= 3 && key == _a && Math.Abs(_a - _b) >= 2 && Math.Abs(_b - _c) >= 2 &&
            Math.Abs(_c - _a) >= 2) Repeats++;
        (_a, _b, _c) = (_b, _c, key);
        _last = at;
        _count++;
    }
}

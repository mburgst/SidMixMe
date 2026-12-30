namespace SidMixMe.Mixing;

/// <summary>Fixed cost per visible time slice. Levels are estimates before EQ,
/// effects and limiting, based on the K-weighted source analysis and faders.</summary>
internal readonly record struct MixSample(double? Bpm, double? Loudness, double? Energy, bool Jump, bool Quiet)
{
    internal static MixSample[] Profile(Mix mix, double duration, int count = 1024)
    {
        if (duration <= 0 || count < 2) return [];
        var result = new MixSample[count];
        double span = duration / count;
        var strongest = new double[count];
        var powers = new double[count];
        bool solo = mix.Clips.Any(c => c.Solo);
        foreach (Clip clip in mix.Clips)
        {
            if (clip.Mute || solo && !clip.Solo) continue;
            var map = new TimeMap(clip.Speed, clip.Tempo);
            double begin = map.ToHeard(clip.In);
            double end = clip.Start + map.ToHeard(clip.Out) - begin;
            int first = Math.Clamp((int)Math.Floor(clip.Start / span), 0, count - 1);
            int last = Math.Clamp((int)Math.Ceiling(end / span), 0, count);
            bool voiceSolo = clip.Tracks.Any(t => t.Solo);
            for (int i = first; i < last; i++)
            {
                double midpoint = Math.Clamp((i + 0.5) * span, clip.Start, end);
                double at = map.ToArranged(begin + midpoint - clip.Start);
                double voiceGain = clip.Tracks.Count == 0 ? 1 : 0;
                for (int v = 0; v < clip.Tracks.Count; v++)
                {
                    var track = clip.Tracks[v];
                    if (track.Mute || voiceSolo && !track.Solo) continue;
                    voiceGain = Math.Max(voiceGain, track.Gain * track.Volume.At(at) * VoiceFade.Gain(clip, v, at));
                }
                double gain = voiceGain * mix.Gain * clip.Gain * clip.LevelFactor * clip.Volume.At(at);
                if (gain <= 0) continue;
                var section = clip.Analysis?.Sections?.At(clip.ToTune(at));
                ref var point = ref result[i];
                if (gain > strongest[i] && Beats.Tempo(clip, at) is double tempo)
                {
                    point = point with { Bpm = tempo * map.TempoAt(at) };
                    strongest[i] = gain;
                }
                if ((section?.Loudness ?? clip.Analysis?.Loudness) is double lufs)
                    powers[i] += Math.Pow(10, lufs / 10) * gain * gain;
                if (section?.Energy is double energy)
                    point = point with { Energy = Math.Min(1, (point.Energy ?? 0) + energy * gain) };
            }
        }
        int start = -1;
        for (int i = 0; i <= count; i++)
        {
            if (i < count)
            {
                var point = result[i];
                bool jump = i > 0 && result[i - 1].Bpm is double old && point.Bpm is double now && old > 0 && Math.Abs(now / old - 1) > 0.10;
                double? level = powers[i] > 0 ? 10 * Math.Log10(powers[i]) : null;
                result[i] = point with { Loudness = level, Jump = jump };
                if (level is < -42 || point.Energy is < 0.035)
                {
                    if (start < 0) start = i;
                    continue;
                }
            }
            if (start >= 0 && (i - start) * span >= 8)
                for (int q = start; q < i; q++) result[q] = result[q] with { Quiet = true };
            start = -1;
        }
        return result;
    }
}

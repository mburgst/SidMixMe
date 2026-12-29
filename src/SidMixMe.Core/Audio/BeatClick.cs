using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>Short monitoring pulses, mixed at the device after rendering. No change to a project or export plan.</summary>
public sealed class BeatClick
{
    private readonly (long Frame, bool Accent)[] _pulses;
    private static readonly float[] Beat = Pulse(920, 0.18), Bar = Pulse(1450, 0.28);

    public BeatClick(Clip clip, double from, double to)
    {
        var map = new TimeMap(clip.Speed, clip.Tempo);
        double offset = clip.Start - map.ToHeard(clip.In);
        double begin = Math.Max(clip.In, map.ToArranged(from - offset));
        double end = Math.Min(clip.Out, map.ToArranged(to - offset));
        _pulses = [.. Beats.Lines(clip, begin, end).Select(b =>
            ((long)Math.Round((offset + map.ToHeard(b.At)) * Player.SampleRate), b.Number % 4 == 0))];
    }

    private static float[] Pulse(int frequency, double amplitude)
    {
        var pulse = new float[Player.SampleRate / 40];
        for (int i = 0; i < pulse.Length; i++)
            pulse[i] = (float)(amplitude * Math.Sin(Math.Tau * frequency * i / Player.SampleRate) * Math.Exp(-6.0 * i / pulse.Length));
        return pulse;
    }

    internal void Add(PlaybackLoop loop, long frame, Span<float> stereo)
    {
        while (!stereo.IsEmpty)
        {
            long start = loop.At(frame);
            int size = (int)Math.Min(loop.End - start, stereo.Length / 2);
            foreach (var (beat, accent) in _pulses)
            {
                if (beat >= start + size) break;
                var pulse = accent ? Bar : Beat;
                if (beat + pulse.Length <= start) continue;
                for (long f = Math.Max(start, beat); f < Math.Min(beat + pulse.Length, start + size); f++)
                {
                    int i = (int)(f - start) * 2;
                    float value = pulse[f - beat];
                    stereo[i] = Math.Clamp(stereo[i] + value, -1, 1);
                    stereo[i + 1] = Math.Clamp(stereo[i + 1] + value, -1, 1);
                }
            }
            stereo = stereo[(size * 2)..];
            frame += size;
        }
    }
}

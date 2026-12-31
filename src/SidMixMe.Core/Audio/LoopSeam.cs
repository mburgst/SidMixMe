using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>Score two small, aligned PCM windows. Both endpoints move by
/// the same number of samples, retaining the exact musical repeat period.</summary>
internal readonly record struct LoopSeam(TuneLoop Loop, int Frames, double Before, double After)
{
    internal static LoopSeam Refine(Clip clip, StemSet sound, TuneLoop loop, int voice, CancellationToken token)
    {
        if (sound.DisplayOnly || sound.IsLive) throw new InvalidOperationException("Wait for the final audio.");
        var copy = clip.Copy();
        if (copy.Loop != null) copy.SetLoop(null);
        copy.Mute = false;
        var plan = MixPlan.Create(new Mix { Clips = [copy] }, _ => new(sound, false, true, 1, null)).Clips.Single();
        double rate = sound.SamplesPerSecond;
        int range = (int)Math.Round(rate * 0.005), half = 16, centre = range + half + 1, count = 2 * centre + 1;
        int begin = (int)Math.Round(loop.From * rate), end = (int)Math.Round(loop.To * rate);
        var signals = new List<(double[] A, double[] B, double Weight)>();
        double[] leftA = new double[count], leftB = new double[count], rightA = new double[count], rightB = new double[count];
        foreach (var t in plan.Tracks)
        {
            if (voice >= 0 && voice != t.Index) continue;
            double ga = voice >= 0 ? 1 : plan.GainAt(t, loop.From);
            double gb = voice >= 0 ? 1 : plan.GainAt(t, loop.To);
            if (ga == 0 && gb == 0) continue;
            var a = new double[count];
            var b = new double[count];
            using var track = sound.ReadTrack(t.Index);
            for (int i = 0; i < count; i++)
            {
                int first = begin + i - centre, last = end + i - centre;
                if ((uint)first < track.Samples.Length) a[i] = track.Samples[first] * ga;
                if ((uint)last < track.Samples.Length) b[i] = track.Samples[last] * gb;
                leftA[i] += a[i] * t.Left;
                leftB[i] += b[i] * t.Left;
                rightA[i] += a[i] * t.Right;
                rightB[i] += b[i] * t.Right;
            }
            signals.Add((a, b, 0.35));
        }
        if (signals.Count == 0) throw new InvalidOperationException("Select an audible voice.");
        signals.Add((leftA, leftB, 1));
        signals.Add((rightA, rightB, 1));

        double Cost(int shift)
        {
            int k = centre + shift;
            double cost = 0;
            foreach (var (a, b, weight) in signals)
            {
                // Outgoing last sample, first returning sample, slope and phase.
                double phase = 0;
                for (int j = k - half; j < k + half; j++)
                    phase += Math.Abs(a[j] - b[j]);
                double jump = Math.Abs(a[k] - b[k - 1]);
                double slope = Math.Abs(a[k + 1] - a[k] - b[k - 1] + b[k - 2]);
                double zero = Math.Abs(a[k]) + Math.Abs(b[k - 1]);
                if (Math.Sign(a[k]) != Math.Sign(a[k - 1]) && Math.Sign(b[k]) != Math.Sign(b[k - 1])) zero *= 0.25;
                cost += weight * (jump + slope * 0.2 + zero * 0.12 + phase / (4 * half));
            }
            return cost;
        }

        double before = Cost(0), best = before;
        int chosen = 0;
        for (int shift = -range; shift <= range; shift++)
        {
            token.ThrowIfCancellationRequested();
            double delta = shift / rate;
            if (loop.From + delta < copy.In || loop.To + delta > Math.Min(copy.Length, copy.Out)) continue;
            double cost = Cost(shift);
            if (cost < best || cost == best && Math.Abs(shift) < Math.Abs(chosen)) (chosen, best) = (shift, cost);
        }
        return new(loop with { From = loop.From + chosen / rate, To = loop.To + chosen / rate }, chosen, before, best);
    }
}

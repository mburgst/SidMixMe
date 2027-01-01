namespace SidMixMe.Mixing;

// The saved handover already contains the curves. Store just the part
// selection so an editor reopened after a save can preserve the same parts.
internal sealed record DjPartLocks(bool Bass = false, int Outgoing = 0, int Incoming = 0)
{
    internal bool Voice(bool incoming, int track) =>
        (uint)track < 12 && ((incoming ? Incoming : Outgoing) & (1 << track)) != 0;
}

// A lock ties the parts to their original source phrases. A different
// oscillator, cue or loop source would defeat the purpose of the lock.
internal sealed class DjHeldParts(Clip left, Clip right, DjPartLocks locks)
{
    internal DjPartLocks Locks => locks;
    internal int Bars => right.FadeIn!.Automatic!.Bars;

    internal static DjHeldParts? From(Clip a, Clip b) =>
        a.FadeOut != null && b.FadeIn is { Automatic: { }, Dj.Locks: { } kept }
            ? new(a.Copy(), b.Copy(), kept) : null;

    internal bool Matches(DjMix.Match section) => section.Bars == Bars &&
        Math.Abs(left.FadeOut!.From - section.Leave) < 1e-6 &&
        Math.Abs(right.FadeIn!.From - section.Enter) < 1e-6;

    internal bool Apply(Clip a, Clip b, DjTrial plan)
    {
        static bool Same(BlendMark? x, BlendMark? y) => x != null && y != null &&
            Math.Abs(x.From - y.From) < 1e-6 && Math.Abs(x.To - y.To) < 1e-6;
        if (!Same(left.FadeOut, a.FadeOut) || !Same(right.FadeIn, b.FadeIn) ||
            a.Tracks.Count != left.Tracks.Count || b.Tracks.Count != right.Tracks.Count) return false;

        var original = right.FadeIn!.Dj!;
        if (locks.Bass)
        {
            if (original.BassAt is not double at || b.FadeIn!.KeepBass) return false;
            plan.Swap = at;
            a.Bass.Curve = left.Bass.Curve.Copy();
            b.Bass.Curve = right.Bass.Curve.Copy();
        }
        int guide = original.Guide;
        if (guide is >= 1 and <= 9 && locks.Voice(true, guide - 1 + (guide - 1) / 3))
            plan.Guide = guide;

        void Keep(Clip source, Clip target, bool incoming, int bass)
        {
            var side = incoming ? DjSide.Entry : DjSide.Exit;
            foreach (var (i, dst) in target.Tracks.Index())
            {
                if (!locks.Voice(incoming, i) && !(locks.Bass && i == bass)) continue;
                var src = source.Tracks[i];
                dst.Volume.Points.RemoveAll(p => p.Dj == side);
                dst.Volume.Points.AddRange(src.Volume.Points.Where(p => p.Dj == side));
                dst.Volume.Points = [.. dst.Volume.Points.OrderBy(p => p.At)];
                if (!incoming) dst.Loop = src.Loop;
            }
        }
        Keep(left, a, false, plan.OutBassTrack);
        Keep(right, b, true, plan.InBassTrack);
        return DjMix.LoopVoices(a).Count() <= 2;
    }
}

internal sealed partial class DjAlternative
{
    internal bool Held(bool incoming, int track) => Choice.Locks is { } parts &&
        (track < 0 ? parts.Bass : parts.Voice(incoming, track) ||
            parts.Bass && track == (incoming ? _inBass : _outBass));

    internal void Keep(bool incoming, int track, bool value)
    {
        var locks = Choice.Locks ?? new DjPartLocks();
        // A voice locked while Swap bass was off can still be released
        // independently after switching to a take with a bass exchange.
        if (track < 0 || Choice.BassAt != null && track == (incoming ? _inBass : _outBass)
            && !locks.Voice(incoming, track))
            locks = locks with { Bass = value };
        else
        {
            int mask = 1 << track;
            int Set(int current) => value ? current | mask : current & ~mask;
            locks = incoming ? locks with { Incoming = Set(locks.Incoming) }
                : locks with { Outgoing = Set(locks.Outgoing) };
        }
        SetLocks(locks == new DjPartLocks() ? null : locks);
    }

    internal void SetLocks(DjPartLocks? locks) =>
        Right.FadeIn = Entry with { Dj = Choice with { Locks = locks } };
}

using SidMixMe.Mixing;

namespace SidMixMe.Gui;

// Work in arranged seconds. A drag uses the same horizontal axis as the
// untouched source, even though its result changes the duration in playback.
internal sealed class TempoCurveEdit(Clip original, int projectLimit)
{
    internal Clip Draft { get; private set; } = original.Copy();
    internal List<CurvePoint> Points => Draft.Tempo.Points;
    internal (double Down, double Up) Limits { get; } = original.TempoLimits(projectLimit);
    internal int Anchor { get; private set; } = -1;
    internal int Focus { get; private set; } = -1;
    internal int First => Math.Min(Anchor, Focus);
    internal int Last => Math.Max(Anchor, Focus);
    internal bool Selected => First >= 0;
    internal bool HasRange => Selected && First != Last;
    internal bool Changed => !original.Tempo.Points.SequenceEqual(Points);
    internal double At => Selected ? Points[Focus].At : Draft.In;
    internal double Scale => Draft.Speed;
    internal bool Outside(double factor) => factor < 1 - Limits.Down - 1e-6 || factor > 1 + Limits.Up + 1e-6;

    internal void Revert()
    {
        Draft = original.Copy();
        Anchor = Focus = -1;
    }

    internal void Select(int index, bool extend)
    {
        if ((uint)index >= Points.Count || Points[index].At < Draft.In || Points[index].At > Draft.Out) return;
        if (!extend || Anchor < 0) Anchor = index;
        Focus = index;
    }

    internal void Add(double at, double factor, bool extend)
    {
        at = Math.Clamp(at, Draft.In, Draft.Out);
        if (Points.Count == 0)
        {
            Draft.Tempo.Add(Draft.In, 1);
            Draft.Tempo.Add(Draft.Out, 1);
        }
        int i = Draft.Tempo.UpperBound(at - 1e-6);
        double value = Math.Clamp(factor, 0.5, 2) / Scale;
        if (i < Points.Count && Math.Abs(Points[i].At - at) < 1e-6)
            Points[i] = new(Points[i].At, value);
        else
        {
            Points.Insert(i, new(at, value));
            if (Anchor >= i) Anchor++;
        }
        Blend.TakeTempoPoint(Draft, at);
        Select(i, extend);
    }

    // Only the touched glide changes ownership. Unrelated automatic
    // transitions retain their reset information and their amber colour.
    private void Own(double from, double to)
    {
        foreach (var mark in new[] { Draft.FadeIn, Draft.FadeOut })
            if (mark?.Tempo is { } glide && glide.From <= to && glide.To >= from)
                Blend.TakeTempoPoint(Draft, Math.Max(from, glide.From));
    }

    internal void Move(CurvePoint[] before, double seconds, double factor)
    {
        if (!Selected || before.Length != Last - First + 1) return;
        double low = First > 0 ? Math.Max(Draft.In, Points[First - 1].At + 1e-6) : Draft.In;
        double high = Last + 1 < Points.Count ? Math.Min(Draft.Out, Points[Last + 1].At - 1e-6) : Draft.Out;
        seconds = Math.Clamp(seconds, Math.Min(0, low - before[0].At), Math.Max(0, high - before[^1].At));
        factor = Math.Clamp(factor, Math.Min(0, 0.5 - before.Min(p => p.Value) * Scale),
            Math.Max(0, 2 - before.Max(p => p.Value) * Scale));
        if (seconds == 0 && factor == 0 && before[0] == Points[First] && before[^1] == Points[Last]) return;
        Own(before[0].At + Math.Min(0, seconds), before[^1].At + Math.Max(0, seconds));
        for (int i = 0; i < before.Length; i++)
            Points[First + i] = new(before[i].At + seconds, before[i].Value + factor / Scale);
    }

    internal CurvePoint[] Selection() => Selected ? [.. Points.GetRange(First, Last - First + 1)] : [];

    internal void Remove()
    {
        if (!Selected) return;
        Own(Points[First].At, Points[Last].At);
        Points.RemoveRange(First, Last - First + 1);
        Anchor = Focus = -1;
    }

    internal void Original()
    {
        if (!Selected) return;
        Own(Points[First].At, Points[Last].At);
        for (int i = First; i <= Last; i++)
            Points[i] = new(Points[i].At, 1 / Scale);
    }

    // Bake to portable linear segments. Playback, save, reopen and export
    // all consume exactly the same points with no new project fields.
    internal void Ramp(int shape)
    {
        if (!HasRange) return;
        int left = First, right = Last;
        CurvePoint a = Points[left], b = Points[right];
        if (b.At - a.At < 1e-5) return;
        Own(a.At, b.At);
        Points.RemoveRange(left + 1, right - left - 1);
        int pieces = shape == 0 ? 1 : 32;
        for (int i = 1; i < pieces; i++)
        {
            double t = (double)i / pieces;
            double v = shape == 1 ? 1 - (1 - t) * (1 - t) : t * t * (3 - 2 * t);
            Points.Insert(left + i, new(a.At + (b.At - a.At) * t, a.Value + (b.Value - a.Value) * v));
        }
        Anchor = left;
        Focus = left + pieces;
    }

    internal void CopyTo(Clip target)
    {
        target.Tempo = Draft.Tempo.Copy();
        if (target.FadeIn != null && Draft.FadeIn?.Tempo == null) target.FadeIn = target.FadeIn with { Tempo = null };
        if (target.FadeOut != null && Draft.FadeOut?.Tempo == null) target.FadeOut = target.FadeOut with { Tempo = null };
    }
}

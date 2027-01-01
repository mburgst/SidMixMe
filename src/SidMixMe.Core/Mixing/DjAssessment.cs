using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

// Estimates from the actual faders, loops and measured beat patterns. The
// independently rendered stereo penalty is kept separate from these grades.
internal sealed record DjGrades(int Rhythm, int Bass, int Harmony, int Level, int Voices)
{
    internal int Overall => (int)Math.Round((Rhythm + Bass + Harmony + Level + Voices) / 5.0);
}

internal sealed record DjMoment(double Fraction, string What, int Outgoing, int Incoming)
{
    internal string Voices => string.Join(" + ", new[]
    {
        Outgoing > 0 ? $"Out V{Outgoing}" : "",
        Incoming > 0 ? $"In V{Incoming}" : ""
    }.Where(s => s.Length > 0));
}

internal sealed partial class DjAlternative
{
    internal (DjGrades Generated, DjGrades Draft) Evaluate() =>
        (DjMix.Grades(_a, _b, Beats), DjMix.Grades(Left, Right, Beats));

    internal async Task<(double Generated, double Draft)?> EvaluateAudio(StemService stems, CancellationToken token)
    {
        // Keep the worker independent of live fader changes and preview mutes.
        var generated = (_a.Copy(), _b.Copy());
        var edited = (Left.Copy(), Right.Copy());
        int bars = Beats / 4;
        var sources = new[] { generated.Item1.Copy(), generated.Item2.Copy() };
        foreach (var clip in sources) clip.Id = clip.SourceId ?? clip.Id;
        var preview = await DjPreview.Prepare(stems, sources, null, token).ConfigureAwait(false);
        if (preview.Audio(generated.Item1) is not { } l || preview.Audio(generated.Item2) is not { } r) return null;
        double Cost((Clip A, Clip B) pair)
        {
            var decision = pair.B.FadeIn!.Dj!;
            return preview.Rate(pair.A, pair.B, l, r, decision.BassAt ?? 0.5, bars, token, decision.BreakBeats);
        }
        return await Task.Run(() => (Cost(generated), Cost(edited)), token).ConfigureAwait(false);
    }

    internal DjMoment[] Events()
    {
        var items = new List<DjMoment>();
        static int VoiceAt(int index) => index - index / 4 + 1;
        int melody = Choice.Guide > 0 ? Choice.Guide : VoiceFade.Suggested(Right, VoiceTransition.MelodySwap, Entry.From);
        int drum = VoiceFade.Suggested(Right, VoiceTransition.DrumsOnly, Entry.From);
        double Gain(int voice, double t)
        {
            int track = voice - 1 + (voice - 1) / 3;
            return (uint)track < Right.Tracks.Count ?
                Right.Tracks[track].Volume.At(Entry.From + t * (Entry.To - Entry.From)) : 0;
        }
        void EntryOf(int voice, string label)
        {
            if (voice <= 0) return;
            for (int k = 0; k < Beats; k++)
            {
                double t = (k + 0.5) / Beats;
                if (Gain(voice, t) < 0.25 || !DjMix.SoundsHere(Right, Entry, voice, t)) continue;
                items.Add(new((double)k / Beats, label, 0, voice));
                break;
            }
        }
        EntryOf(melody, "Lead enters");
        EntryOf(drum, "Drums enter");
        if (Choice.BassAt is double at)
        {
            if (Choice.BreakBeats > 0) items.Add(new(Math.Max(0, at - (double)Choice.BreakBeats / Beats),
                "Break", VoiceAt(_outBass), VoiceAt(_inBass)));
            items.Add(new(at, "Bass swap", VoiceAt(_outBass), VoiceAt(_inBass)));
        }
        foreach (var (index, track) in Left.Tracks.Index())
        {
            if (index % Clip.TracksPerChip == 3 || track.Mute) continue;
            int voice = VoiceAt(index);
            if (track.Loop is { Dj: true } loop)
            {
                items.Add(new(Position(loop.From), "Loop pickup", voice, 0));
                if (loop.To < loop.Until) items.Add(new(Position(loop.To), "First repeat", voice, 0));
                items.Add(new(Position(loop.Until), "Loop release", voice, 0));
            }
            // Detect the actual rising edges after a voice has faded. A
            // moved bass handle can move a return from its generated time.
            bool closed = false;
            foreach (var point in track.Volume.Points)
            {
                if (point.Dj != DjSide.Exit || point.At < Exit.From || point.At >= Exit.To) continue;
                if (point.Value < 0.05) closed = true;
                else if (closed && point.Value >= 0.15)
                {
                    bool bass = index == _outBass;
                    items.Add(new(Position(point.At), bass ? "Bass / drum return" : "Answer / fill",
                        voice, bass ? VoiceAt(_inBass) : melody));
                    closed = false;
                }
            }
        }
        void Highlights(Clip c, BlendMark mark, bool incoming)
        {
            foreach (var range in c.MustPlay ?? [])
                if (range.From < mark.To && range.To > mark.From)
                    items.Add(new(Math.Max(0, (range.From - mark.From) / (mark.To - mark.From)),
                        incoming ? "Must Play · incoming" : "Must Play · outgoing", 0, 0));
        }
        Highlights(Left, Exit, false);
        Highlights(Right, Entry, true);
        return [.. items.Where(e => e.Fraction is >= 0 and <= 1).OrderBy(e => e.Fraction)];
    }

    internal Mix Isolated(DjMoment moment)
    {
        var result = new Mix { Gain = Mix.Gain, Clips = [Left.Copy(), Right.Copy()] };
        foreach (var (index, clip) in result.Clips.Index())
        {
            int voice = index == 0 ? moment.Outgoing : moment.Incoming;
            clip.Mute = voice == 0;
            foreach (var (track, setting) in clip.Tracks.Index())
                setting.Solo = voice > 0 && track == voice - 1 + (voice - 1) / 3;
        }
        return result;
    }
}

internal static partial class DjMix
{
    internal static bool SoundsHere(Clip clip, BlendMark mark, int voice, double part)
    {
        if (clip.Analysis?.Patterns is not { } grid || voice > grid.Voices) return false;
        int beat = (int)Math.Floor(BeatAt(clip, mark.From + (mark.To - mark.From) * part));
        if (beat < 0) return false;
        var cell = grid.Cell(beat / 4, voice);
        return grid.NotesAt(beat, voice) != 0 || ((cell.Gates | cell.Noise) & (15 << ((beat & 3) * 4))) != 0;
    }

    internal static DjGrades Grades(Clip left, Clip right, int beats)
    {
        Deck Make(Clip c, BlendMark mark)
        {
            var roles = Roles(c, mark.From + (mark.To - mark.From) * 2 / beats)
                ?? throw new InvalidOperationException("The selected voices are no longer available.");
            roles = SeparateBass(c, roles, mark.From);
            if (mark.Dj is { Guide: > 0 } guide) roles = roles with { Melody = guide.Guide };
            return new(c, roles, mark.From, mark.To - mark.From);
        }
        var a = Make(left, left.FadeOut!);
        var b = Make(right, right.FadeIn!);
        double rhythm = 0, bass = 0, harmony = 0, level = 0, crowd = 0, previous = 0;
        for (int i = 0; i < beats; i++)
        {
            double at = (double)i / beats, t = (i + 0.5) / beats;
            double beat = 1.0 / beats;
            int x = a.Mask(a.Roles.Drums, at, beat), y = b.Mask(b.Roles.Drums, at, beat);
            double Gain(Deck d, int v)
            {
                var track = d.Clip.Tracks[TrackIndex(v)];
                return track.Mute ? 0 : d.Gain(v, t) * track.Gain * d.Clip.Gain *
                    d.Clip.LevelFactor * d.Clip.Volume.At(d.At(t));
            }
            double drums = x == 0 ? 0 : Gain(a, a.Roles.Drums);
            double other = y == 0 ? 0 : Gain(b, b.Roles.Drums);
            if (drums + other < 0.12) rhythm++;
            else if ((x & y) == 0) rhythm += Math.Min(drums, other);
            double Low(Deck d) => d.Notes(d.Roles.Bass, t) == 0 ? 0 :
                Gain(d, d.Roles.Bass) * d.Clip.Bass.At(d.At(t));
            double low = Low(a), high = Low(b);
            bass += Math.Max(0, 0.50 - low - high) + Math.Min(low, high);
            double sum = 0, layers = 0;
            foreach (var d in new[] { a, b })
                for (int v = 1; v <= d.Grid.Voices; v++)
                {
                    if (TrackIndex(v) >= d.Clip.Tracks.Count ||
                        d.Notes(v, t) == 0 && d.Mask(v, at, beat) == 0) continue;
                    double amp = Gain(d, v);
                    sum += amp * amp;
                    layers += Math.Clamp(amp, 0, 1);
                    if (d.Clip == left && d.Notes(v, t) != 0 && b.Notes(b.Roles.Melody, t) != 0)
                        harmony += amp * Gain(b, b.Roles.Melody) *
                            Math.Max(0, 0.5 - Compatibility(a, v, b, b.Roles.Melody, t));
                }
            crowd += Math.Max(0, layers - 3.5) * 0.5 + Math.Max(0, 1 - layers);
            sum = Math.Sqrt(sum);
            if (i > 0) level += Math.Abs(sum - previous) / Math.Max(0.01, Math.Max(sum, previous));
            previous = sum;
        }
        int Grade(double cost) => (int)Math.Round(Math.Clamp(100 * (1 - cost / beats), 0, 100));
        return new(Grade(rhythm), Grade(bass), Grade(harmony), Grade(level), Grade(crowd));
    }
}

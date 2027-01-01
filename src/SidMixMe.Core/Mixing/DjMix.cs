using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal enum DjSide { None, Entry, Exit }

/// <summary>Arrange isolated SID voices inside an already matched pair of phrases.
/// The result is ordinary, editable automation and voice loops. Playback needs no analysis.</summary>
internal static partial class DjMix
{
    // SID sample/filter tracks are interleaved after each group of three oscillators.
    private static int Voice(int track) => track % Clip.TracksPerChip == 3 ? 0 : track - track / Clip.TracksPerChip + 1;
    private static int TrackIndex(int voice) => voice - 1 + (voice - 1) / 3;

    internal static IEnumerable<int> LoopVoices(Clip clip) => clip.Tracks.Index()
        .Where(t => t.Item.Loop is { Dj: true }).Select(t => Voice(t.Index));

    internal static int LoopVoice(Clip clip) => LoopVoices(clip).FirstOrDefault();

    private static VoiceRoles? Roles(Clip clip, double at)
    {
        if (clip.Loop is not null || clip.Tracks.Count < Clip.TracksPerChip || clip.Mute ||
            clip.Tracks.Any(t => t.Solo || t.Volume.Points.Any(p => p.Dj == DjSide.None))) return null;

        var section = clip.Analysis?.Sections?.At(clip.ToTune(at));
        if ((section is null ? clip.Analysis?.Roles : section.Roles) is null) return null;
        // Follow the same oscillator selection as the voice controls, including
        // section-specific corrections. Never use a default without analysis.
        var roles = new VoiceRoles(VoiceFade.Suggested(clip, VoiceTransition.BassFirst, at),
            VoiceFade.Suggested(clip, VoiceTransition.DrumsOnly, at),
            VoiceFade.Suggested(clip, VoiceTransition.MelodySwap, at));
        bool Audible(int voice) => voice is >= 1 and <= 9 && TrackIndex(voice) < clip.Tracks.Count
            && clip.Tracks[TrackIndex(voice)] is { Mute: false, Gain: > 0 };
        if (roles.Bass == roles.Melody || !Audible(roles.Bass) || !Audible(roles.Melody)
            || !Audible(roles.Drums) || section is { Loudness: < -48 } or { Energy: < 0.04 }) return null;
        return roles;
    }

    internal static bool Draw(Clip old, Clip next, double start, double end, double anchor, double nextEnd,
        int bars, bool swapBass, out BassReturn? trade)
    {
        trade = null;
        // Use the source grid on each side, including double time. A shared
        // fraction lands on the same downbeat through the two matched glides.
        double bar = (end - start) / bars;
        double entryBar = (nextEnd - anchor) / bars;
        var outgoing = Roles(old, start + bar / 2);
        var incoming = Roles(next, anchor + entryBar / 2);
        if (outgoing is null || incoming is null || bar <= 0.01 || entryBar <= 0.01) return false;
        outgoing = SeparateBass(old, outgoing, start);
        incoming = SeparateBass(next, incoming, anchor);
        int rhythm = outgoing.Drums == outgoing.Melody ? outgoing.Bass : outgoing.Drums;
        var track = old.Tracks[TrackIndex(rhythm)];
        if (track.Loop is not null) return false;

        string? key = old.Analysis?.Sections?.At(start)?.Key ?? MusicKey.OfClip(old);
        string? target = next.Analysis?.Sections?.At(anchor)?.Key ?? MusicKey.OfClip(next);
        bool harmonic = key is not null && target is not null && MusicKey.Fits(key, target);
        bool shared = rhythm == outgoing.Bass;
        // A short pedal works across a key change. Let a compatible drum
        // pattern run for two bars before repeating it.
        int loopBars = harmonic && !shared && bars >= 8 ? 2 : 1;
        double rhythmPeriod = Period(old, rhythm, start, end, bar * loopBars);
        track.Loop = new VoiceLoop(start, start + rhythmPeriod, end) { CrossfadeMs = 4, Dj = true };
        int counter = bars >= 8 ? CounterVoice(old, outgoing, rhythm, start, bar) : 0;
        if (counter > 0)
        {
            double period = Period(old, counter, start, end, bar);
            old.Tracks[TrackIndex(counter)].Loop = new VoiceLoop(start, start + period, end) { CrossfadeMs = 4, Dj = true };
        }
        if (swapBass && (shared || counter == outgoing.Bass))
            trade = FindReturn(old, outgoing.Bass, start, bar, next, incoming, anchor, entryBar, bars);
        bool answer = counter > 0 && counter != outgoing.Bass;
        if (answer && old.Tracks[TrackIndex(counter)].Loop is { } line &&
            FigureFit(old, counter, start, line.To - start, (end - start) / 2,
                next, incoming.Bass, anchor, (nextEnd - anchor) / 2) is < -0.2)
        {
            old.Tracks[TrackIndex(counter)].Loop = null;
            answer = harmonic = false;
        }

        var exit = new Phrase(start, end, DjSide.Exit);
        var entry = new Phrase(anchor, nextEnd, DjSide.Entry);
        for (int i = 0; i < old.Tracks.Count; i++)
        {
            int v = Voice(i);
            Curve fader = old.Tracks[i].Volume;
            if (v == outgoing.Bass)
            {
                if (swapBass) exit.Switch(fader, 0.5, 1, 0);
                else exit.Line(fader, (0, 1), (0.25, 1), (0.65, 0));
                if (trade is { } back) exit.Pulse(fader, back.From, back.To, 1);
                else if (shared && bars >= 4 && swapBass)
                {
                    // The EQ has already removed the low end. Bring back only
                    // two short, progressively quieter attacks of the old groove.
                    exit.Pulse(fader, 0.625, 0.75, 0.55);
                    exit.Pulse(fader, 0.875, 0.9375, 0.32);
                }
            }
            else if (v == rhythm)
            {
                exit.Switch(fader, 0.75, 1, 0);
                if (bars >= 4) exit.Pulse(fader, 0.875, 0.9375, 0.65);
            }
            else if (v == counter && answer)
            {
                exit.Line(fader, (0, 1), (0.125, 0));
                exit.Pulse(fader, 0.25, 0.375, harmonic ? 0.85 : 0.67);
                if (harmonic) exit.Pulse(fader, 0.625, 0.75, 0.52);
            }
            else if (v == outgoing.Melody)
            {
                exit.Line(fader, (0, 1), (0.125, 0));
                if (harmonic && bars >= 4) exit.Pulse(fader, 0.25, 0.375, 0.8);
            }
            // Keep compatible backing parts under the new lead. A fourth SID
            // track is the chip's residual audio, not another pitched voice.
            else if (harmonic && v != 0)
                exit.Line(fader, (0, 1), (0.25, 0.72), (0.5, 0.48), (0.75, 0));
            else exit.Line(fader, (0, 1), (0.125, 0.7), (0.25, 0));
        }

        for (int i = 0; i < next.Tracks.Count; i++)
        {
            int v = Voice(i);
            Curve fader = next.Tracks[i].Volume;
            if (v == incoming.Bass)
            {
                if (swapBass) entry.Switch(fader, 0.5, 0, 1);
                else entry.Line(fader, (0.35, 0), (0.75, 1));
                if (trade is { } back)
                {
                    entry.Switch(fader, back.From, 1, 0);
                    entry.Switch(fader, back.To, 0, 1);
                }
            }
            else if (v == incoming.Melody)
            {
                entry.Line(fader, (0, 0), (0.125, harmonic || answer ? 1 : 0.65));
                if (answer || harmonic && bars >= 4)
                {
                    entry.Switch(fader, 0.25, 1, 0.18);
                    entry.Switch(fader, 0.375, 0.18, 1);
                    if (answer && harmonic)
                    {
                        entry.Switch(fader, 0.625, 1, 0.42);
                        entry.Switch(fader, 0.75, 0.42, 1);
                    }
                }
                else entry.Line(fader, (0.5, 1));
            }
            else if (v == incoming.Drums)
            {
                double swap = shared ? 0.5 : 0.75;
                entry.Line(fader, (swap - 0.25, 0), (swap - 0.125, 0.38));
                entry.Switch(fader, swap, 0.55, 1);
            }
            else if (harmonic && v != 0)
                entry.Line(fader, (0.125, 0), (0.375, 0.52), (0.625, 0.8), (0.75, 1));
            else entry.Line(fader, (0.375, 0), (0.5, 0.8), (0.75, 1));
        }
        if (old.FilterCurve.IsEmpty)
            exit.Line(old.FilterCurve, (0, 0), (0.5, 0), (0.875, 0.24), (1, 0.62));
        return true;
    }

    private readonly record struct Phrase(double From, double To, DjSide Side)
    {
        internal void Line(Curve curve, params (double Fraction, double Gain)[] points)
        {
            foreach (var (fraction, gain) in points)
            {
                var point = new CurvePoint(From + fraction * (To - From), gain) { Dj = Side };
                int index = curve.Points.FindIndex(p => p.At > point.At);
                curve.Points.Insert(index < 0 ? curve.Points.Count : index, point);
            }
        }

        internal void Switch(Curve curve, double at, double before, double after)
        {
            double ramp = Math.Min(0.018 / (To - From), 0.01);
            Line(curve, (at - ramp, before), (at, after));
        }

        internal void Pulse(Curve curve, double from, double to, double gain)
        {
            Switch(curve, from, 0, gain);
            Switch(curve, to, gain, 0);
        }
    }

    internal static void Clear(Clip clip, DjSide side)
    {
        foreach (var track in clip.Tracks)
        {
            track.Volume.Points.RemoveAll(p => p.Dj == side);
            if (side == DjSide.Exit && track.Loop is { Dj: true }) track.Loop = null;
        }
        clip.FilterCurve.Points.RemoveAll(p => p.Dj == side);
    }
}

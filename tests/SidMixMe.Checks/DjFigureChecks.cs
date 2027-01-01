using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class DjFigureChecks
{
    internal static void Run(Action<string, bool> check)
    {
        static DjCell Line(int a, int b, int c, int d, byte height = 66) =>
            new(0x1111, 0, (ushort)((1 << a) | (1 << b) | (1 << c) | (1 << d)), height)
            { BeatNotes = (1UL << a) | (1UL << (12 + b)) | (1UL << (24 + c)) | (1UL << (36 + d)) };

        static DjPatterns Pattern(int length)
        {
            var cells = new DjCell[64 * 3];
            for (int i = 0; i < 64; i++)
            {
                int n = 4 * i;
                cells[3 * i] = Line(n % length, (n + 1) % length, (n + 2) % length, (n + 3) % length, 36);
                cells[3 * i + 1] = new(0x1111, 0x4444, 0, 0);
                cells[3 * i + 2] = Line(0, 0, 0, 0);
            }
            return new(3, cells, [.. Enumerable.Repeat((byte)100, 64)]) { MeasuredBeats = true };
        }

        check("compare whole cycles of 3, 4, 6 and 8 beats on an identical pulse",
            new[] { 3, 4, 6, 8 }.All(n => Pattern(n).LoopBeats(0, 1, 4, 16) == n) &&
            Pattern(6).LoopBeats(0, 1, 4, 5) == 4);
        var form = Pattern(1);
        for (int i = 0; i < 4; i++)
        {
            var line = Line(i, i + 1, i + 2, i + 3);
            form.Cells[i * 3 + 2] = form.Cells[(i + 8) * 3 + 2] = line;
        }
        Array.Clear(form.Cells, 12, 12);
        form.Cells[50] = form.Cells[56] = Line(0, 4, 7, 4);
        form.Cells[53] = form.Cells[59] = Line(2, 5, 9, 5);
        check("distinguish a returning four-bar phrase, a break, a repeated motif and a constant backing",
            form.Part(1) == DjPart.Refrain && form.Part(5) == DjPart.Break && form.Part(10) == DjPart.Refrain &&
            form.Part(17) == DjPart.Motif && form.Part(40) == DjPart.Main && form.Part(64) == DjPart.Main);

        static Clip Tune(string name, int length = 1)
        {
            var roles = new VoiceRoles(1, 2, 3);
            var sections = Enumerable.Range(0, 8).Select(i => new TuneSection(i * 16, i * 16 + 16,
                120, i * 16, 1, roles) { Energy = 0.8, Key = "Am" }).ToArray();
            return new()
            {
                File = name + ".sid", Title = name, Song = 1, Bpm = 120, Length = 128, Out = 128, Key = "Am",
                Tracks = [new(), new(), new(), new()],
                Analysis = new TuneAnalysis(120, 0, "Am", 0)
                { Confidence = 1, Roles = roles, MusicEnd = 128, Patterns = Pattern(length), Sections = new(sections) }
            };
        }

        var source = Tune("moving", 2);
        var lead = Tune("lead");
        var scan = lead.Analysis!.Patterns!;
        scan.Cells[2] = Line(0, 1, 0, 1);
        scan.Cells[5] = Line(1, 0, 1, 0);
        double? Fit(int bar) => DjMix.FigureFit(source, 1, 0, 2, 2, lead, 3, bar * 2, 2);
        check("the same pitch classes in reverse order clash against the moving bass", Fit(0) == 1 && Fit(1) == -1);
        lead.GridByHand = true;
        check("a manual grid disables the detected pitch timeline", Fit(0) == null);

        var six = Tune("six beats", 6);
        var hostile = Tune("clashing lead");
        for (int i = 0; i < 64; i++)
            hostile.Analysis!.Patterns!.Cells[i * 3 + 2] = Line(1, 1, 1, 1);
        bool drawn = DjMix.Draw(six, Tune("entry"), 0, 32, 0, 32, 16, true, out _);
        check("a measured six-beat bass is looped independently of the drum bar",
            drawn && six.Tracks[0].Loop is { From: 0, To: 3 } && six.Tracks[1].Loop is { From: 0, To: 4 });
        check("a common key cannot trigger a bass return against a clashing lead",
            DjMix.Draw(Tune("static"), hostile, 0, 32, 0, 32, 16, true, out var trade) && trade == null);

        var varied = Tune("answers");
        for (int i = 0; i < 64; i++)
            varied.Analysis!.Patterns!.Cells[i * 3 + 2] = new(0x0011, 0, 1, 66) { BeatNotes = 1 | (1UL << 12) };
        var played = Tune("groove", 6);
        var take = new DjTrial("Call & Response", DjTempo.Shared, 0);
        bool applied = DjMix.Perform(played, varied, 64, 96, 0, 32, 16, true, take, out _);
        var bassLoop = played.Tracks[0].Loop;
        var drumLoop = played.Tracks[1].Loop;
        check("separate bass and drum cycles may start after the first bar and finish independently",
            applied && bassLoop != null && drumLoop != null && bassLoop.From != drumLoop.From &&
            bassLoop.Until != drumLoop.Until && bassLoop.To - bassLoop.From == 3);
        var answers = played.Tracks[2].Volume.Points.Where(p => p.At > 68 && p.Value > 0.3).ToArray();
        check("melody replies use real rests and duck the incoming oscillator",
            answers.Length >= 4 && answers.Any(p => varied.Tracks[2].Volume.At(p.At - 64 + 0.02) < 0.2 &&
                varied.Analysis!.Patterns!.NotesAt((int)((p.At - 64 + 0.02) * 2), 3) == 0));
        check("an old bass return never reopens a conflicting lead",
            DjMix.Perform(Tune("old"), hostile, 64, 96, 0, 32, 16, true, new("Bass Exchange", DjTempo.Before, 0), out var reject)
            && reject == null);

        var multi = Tune("two chips");
        var parts = new DjCell[64 * 6];
        for (int i = 0; i < 64; i++)
        {
            parts[6 * i + 1] = new(0x1111, 0x4444, 0, 0);
            parts[6 * i + 2] = Line(1, 1, 1, 1);
            parts[6 * i + 3] = Line(0, 4, 7, 4);
        }
        multi.Analysis = multi.Analysis! with
        {
            Patterns = new(6, parts, [.. Enumerable.Repeat((byte)100, 64)]) { MeasuredBeats = true }
        };
        multi.Tracks.AddRange([new(), new(), new(), new()]);
        check("pair a drum with a compatible figure on another SID and leave both residual channels alone",
            DjMix.Perform(multi, Tune("host"), 64, 96, 0, 32, 16, false, new("Mashup", DjTempo.Shared, 0), out var noSwap)
            && noSwap == null && multi.Tracks[1].Loop != null && multi.Tracks[4].Loop != null &&
            multi.Tracks[3].Loop == null && multi.Tracks[7].Loop == null);
        var early = new DjTrial("Bass Exchange", DjTempo.Before, 0);
        var late = new DjTrial("Groove Transfer", DjTempo.After, 0);
        check("use a different downbeat for an early bass exchange and a long groove",
            DjMix.Perform(Tune("a"), Tune("b"), 64, 96, 0, 32, 16, true, early, out _) &&
            DjMix.Perform(Tune("a"), Tune("b"), 64, 96, 0, 32, 16, true, late, out _) &&
            early.Swap < 0.5 && late.Swap > 0.5);

        var linked = Tune("three over six", 6);
        for (int i = 0; i < 64; i++)
        {
            int k = i * 4;
            linked.Analysis!.Patterns!.Cells[i * 3 + 1] =
                Line(k % 3, (k + 1) % 3, (k + 2) % 3, (k + 3) % 3) with { Noise = 0x4444 };
        }
        check("link complementary three and six beat cycles including their pickup and release",
            DjMix.Perform(linked, Tune("target"), 64, 96, 0, 32, 16, true, new("Groove Transfer", DjTempo.After, 0), out _) &&
            linked.Tracks[0].Loop is { } group && group.To - group.From == 3 && group == linked.Tracks[1].Loop);

        var busy = Tune("busy low band");
        for (int i = 0; i < 64; i++)
            busy.Analysis!.Patterns!.Cells[i * 3] = Line(0, 0, 0, 0, 36) with { Gates = 0x5555 };
        check("even a unison lead cannot force a return over a busy incoming bass",
            DjMix.Perform(Tune("bass"), busy, 64, 96, 0, 32, 16, true, new("Bass Exchange", DjTempo.Before, 0), out var over)
            && over == null);

        var pair = Tune("bass and snare");
        var roles = new VoiceRoles(1, 1, 3);
        pair.Analysis = pair.Analysis! with
        {
            Roles = roles, Sections = new([.. pair.Analysis.Sections!.Items.Select(s => s with { Roles = roles })])
        };
        for (int i = 0; i < 64; i++)
            pair.Analysis.Patterns!.Cells[i * 3] = Line(0, 0, 0, 0, 36) with { Noise = 0x2222 };
        var drums = AutoMix.Build([pair, busy], new AutoMixOptions(Bars: 16, DjMix: true)).Clips;
        var outgoing = drums[0];
        double drop = outgoing.FadeOut!.From + drums[1].FadeIn!.Dj!.BassAt!.Value *
            (outgoing.Out - outgoing.FadeOut.From);
        check("the shared drum oscillator keeps playing several beats over a closed low EQ",
            outgoing.Tracks[0].Volume.At(drop + 1.5) >= 0.5 && outgoing.Bass.At(drop + 1.5) == 0 &&
            outgoing.Tracks[0].Volume.At(outgoing.Out) == 0 && drums[1].Bass.At(drums[1].In + drop - outgoing.FadeOut.From + 1.5) == 1);

        var statement = Tune("replies");
        DjMix.Perform(statement, Tune("host"), 64, 96, 0, 32, 16, true, new("Mashup", DjTempo.Before, 0), out _);
        var points = statement.Tracks[2].Volume.Points;
        double[] phrases = [.. points.Zip(points.Skip(1)).Where(p => p.First.At > 70 &&
            p.First.Value > 0.3 && p.Second.Value == p.First.Value).Select(p => p.Second.At - p.First.At)];
        check("musical answers shorten in stages with space between them",
            phrases.Length >= 3 && phrases[0] > 3.9 && phrases[1] > 1.9 && phrases[^1] > 0.9 &&
            phrases.Zip(phrases.Skip(1)).All(p => p.First + 1e-6 >= p.Second));

        var entries = new List<DjMix.Match>();
        var strongest = DjMix.FindPhrases(Tune("end"), Tune("intro"), new(Bars: 16, DjMix: true), entries)!;
        var alternatives = Blend.Sections(strongest, entries).ToArray();
        check("audition genuinely different cue points and overlap lengths",
            alternatives.Length <= 4 && alternatives.Any(m => m.Bars != strongest.Bars) &&
            alternatives.Any(m => m.Enter != strongest.Enter) && alternatives.Any(m => m.Leave != strongest.Leave));

        // Two independent high voices over one combined kick/bass oscillator.
        var duo = Tune("two answers");
        duo.Analysis = duo.Analysis! with
        {
            Roles = roles, Sections = new([.. duo.Analysis.Sections!.Items.Select(s => s with { Roles = roles })])
        };
        for (int i = 0; i < 64; i++)
        {
            duo.Analysis.Patterns!.Cells[i * 3] = Line(0, 0, 0, 0, 36) with { Noise = 0x2222 };
            duo.Analysis.Patterns.Cells[i * 3 + 1] = Line(7, 7, 7, 7, 54);
        }
        var anchor = Tune("guide");
        var layered = new DjTrial("Mashup", DjTempo.Shared, 0) { Texture = DjTexture.Layered };
        bool connected = DjMix.Perform(duo, anchor, 64, 96, 0, 32, 16, true, layered, out _);
        static bool Returns(Track track) => track.Volume.Points.Zip(track.Volume.Points.Skip(1))
            .Any(p => p.First.Value == 0 && p.Second.Value >= 0.3);
        check("both upper oscillators can answer over an uninterrupted compatible guide",
            connected && layered.Guide == 3 && duo.Tracks.Skip(1).Take(2).All(Returns) &&
            anchor.Tracks[2].Volume.Points.All(p => p.Value >= 0.3));
        var quiet = Tune("quiet");
        quiet.Tracks[2].Gain = 0.12;
        var quietHost = Tune("clash");
        quietHost.Analysis = hostile.Analysis;
        var loudHost = quietHost.Copy();
        DjMix.Perform(quiet, quietHost, 64, 96, 0, 32, 16, true, new("Mashup", DjTempo.Glide, 0), out _);
        DjMix.Perform(Tune("loud"), loudHost, 64, 96, 0, 32, 16, true, new("Mashup", DjTempo.Glide, 0), out _);
        static double Lowest(Clip c) => c.Tracks[2].Volume.Points.Where(p => p.At > 4)
            .Select(p => p.Value).DefaultIfEmpty(1).Min();
        check($"duck more for a loud semitone clash ({Lowest(loudHost):0.00}) than a quiet one ({Lowest(quietHost):0.00})",
            Lowest(loudHost) >= 0.3 && Lowest(loudHost) < Lowest(quietHost));

        var hook = Tune("late hook");
        for (int j = 0; j < 18; j++) hook.Analysis!.Patterns!.Cells[j * 3 + 2] = default;
        for (int j = 18; j < 24; j++)
            hook.Analysis!.Patterns!.Cells[j * 3 + 2] = Line(0, 4, 7, 9) with { Gates = 0x5555 };
        var motif = DjMix.Landmark(hook.Analysis!.Patterns!, 3, 10, 16);
        var choices = new List<DjMix.Match>();
        var phrase = DjMix.FindPhrases(Tune("out"), hook, new(Bars: 16, DjMix: true), choices);
        check("plan backwards from an incoming figure with a quiet pickup",
            motif.Bar == 18 && phrase != null && choices.Any(c => c.Landmark is > 0 and < 0.5 &&
                Math.Abs(c.Enter + c.Landmark.Value * c.Bars * 2 - 36) < 1e-6));
        var switchable = Tune("different pulse");
        switchable.Bpm = 96;
        switchable.Analysis = switchable.Analysis! with { Bpm = 96 };
        choices.Clear();
        DjMix.FindPhrases(Tune("fast"), switchable, new(Bars: 16, DjMix: true), choices);
        check("offer supported both interpretations of a three-against-four pulse",
            choices.Any(m => m.InBpm == 128) && choices.Any(m => m.InBpm == 96));
        choices.Clear();
        DjMix.FindPhrases(Tune("fast"), switchable, new(Bars: 16, DjMix: true, MaxTempoPercent: 2), choices);
        check("an alternate grid never relaxes the tempo limit",
            choices.Count == 0);

        var floor = Tune("floor");
        var arrival = Tune("arrival");
        var planned = new DjTrial("Breakdown", DjTempo.Glide, 0) { Texture = DjTexture.Drop };
        DjMix.Perform(floor, arrival, 64, 96, 0, 32, 16, true, planned, out _);
        double kick = planned.Swap * 32;
        check("a planned break removes upper parts for two beats while the old rhythm continues",
            planned.BreakBeats == 2 && arrival.Tracks[2].Volume.At(kick - 0.4) < 0.1 &&
            floor.Tracks[1].Volume.At(64 + kick - 0.4) > 0.5 && arrival.Tracks[2].Volume.At(kick) > 0.3);
        var muted = Tune("muted repeat");
        muted.Tracks[0].Loop = new VoiceLoop(64, 68, 80) { Dj = true };
        muted.Tracks[0].Volume.Add(67.99, 1);
        muted.Tracks[0].Volume.Add(68, 0);
        check("a loop closing on its first join gets no audible-repeat credit",
            DjMix.RepeatedBeats(muted, 1, 64, 16, 8) == 0);
        muted.Tracks[0].Volume.Add(72, 0);
        muted.Tracks[0].Volume.Add(72.01, 1);
        check("a muted loop can still answer later", DjMix.RepeatedBeats(muted, 1, 64, 16, 8) > 4);

        // Use the same oscillators and source cues when comparing times.
        static DjTrial Plan(DjTexture texture, double at = 0.5) =>
            new("Mashup", DjTempo.Shared, 0) { Texture = texture, BassTarget = at };
        var firstSwap = Plan(DjTexture.Space, 0.375);
        var lastSwap = Plan(DjTexture.Space, 0.6875);
        var leftEarly = Tune("first");
        var leftLate = Tune("last");
        DjMix.Perform(leftEarly, Tune("earlier"), 64, 96, 0, 32, 16, true, firstSwap, out _);
        DjMix.Perform(leftLate, Tune("later"), 64, 96, 0, 32, 16, true, lastSwap, out _);
        check("independent bass targets keep the style, loop sources and cycles",
            firstSwap.Swap == 0.375 && lastSwap.Swap == 0.6875 &&
            leftEarly.Tracks[0].Loop != null && leftEarly.Tracks.Select(t => t.Loop)
                .SequenceEqual(leftLate.Tracks.Select(t => t.Loop)));

        var spaced = Tune("second part");
        spaced.Analysis = duo.Analysis;
        DjMix.Perform(Tune("pickup"), spaced, 64, 96, 0, 32, 16, true, Plan(DjTexture.Space), out _);
        check("leave the guide exposed until a later phrase before opening its backing",
            spaced.Tracks[2].Volume.At(0.1) > 0.3 && spaced.Tracks[1].Volume.At(5) < 0.1 &&
            spaced.Tracks[1].Volume.At(17) > 0.8);
        var cycling = Tune("cycle");
        DjMix.Perform(cycling, Tune("reply"), 64, 96, 0, 32, 16, true, Plan(DjTexture.Cycle), out _);
        var returnPoints = cycling.Tracks[1].Volume.Points.Where(p => p.At > 80 && p.Value > 0.4).ToArray();
        check("a stopped drum loop returns at its original phase for one whole cycle",
            cycling.Tracks[1].Loop is { } cycle && cycling.Tracks[1].Volume.At(81) == 0 &&
            returnPoints.Length == 2 && returnPoints[0].At >= 82 &&
            Math.Abs(Math.IEEERemainder(returnPoints[0].At - cycle.From, cycle.To - cycle.From)) < 0.0001 &&
            Math.Abs(returnPoints[1].At + 0.018 - returnPoints[0].At - (cycle.To - cycle.From)) < 0.0001);

        var freshBusy = Tune("active pedal");
        freshBusy.Analysis = busy.Analysis;
        var replace = Plan(DjTexture.Replace);
        var original = Tune("replace");
        DjMix.Perform(original, freshBusy, 64, 96, 0, 32, 16, true, replace, out var exchange);
        check("a replacement can clear an active bass for one compatible bar",
            exchange is { } fill && replace.Trade && fill.To - fill.From == 1.0 / 16 &&
            original.Tracks[0].Volume.At(64 + fill.From * 32 + 0.2) == 1 &&
            freshBusy.Tracks[0].Volume.At(fill.From * 32 + 0.2) == 0 &&
            freshBusy.Tracks[0].Volume.At(fill.To * 32 + 0.2) == 1);
        var dissonant = Tune("protected");
        dissonant.Analysis = hostile.Analysis;
        check("replacement honours harmony and the project bass switch",
            DjMix.Perform(Tune("old"), dissonant, 64, 96, 0, 32, 16, true, Plan(DjTexture.Replace), out var noClash)
            && noClash == null &&
            DjMix.Perform(Tune("old"), Tune("off"), 64, 96, 0, 32, 16, false, Plan(DjTexture.Replace), out var noReturn)
            && noReturn == null);

        var build = Plan(DjTexture.Rebuild);
        var rebuild = Tune("build");
        var ramp = Tune("build support");
        ramp.Analysis = duo.Analysis;
        DjMix.Perform(rebuild, ramp, 64, 96, 0, 32, 16, true, build, out _);
        check("leave one bar of drums and bass, then rebuild the accompaniment",
            build is { BreakKind: "Build", BreakBeats: 4 } && rebuild.Tracks[1].Volume.At(79) > 0.5 &&
            ramp.Tracks[2].Volume.At(14.5) == 0 && ramp.Tracks[2].Volume.At(16.1) > 0.3 &&
            ramp.Tracks[1].Volume.At(16.3) == 0 && ramp.Tracks[1].Volume.At(18) == 1);
        var isolated = Tune("arpeggio");
        isolated.Analysis!.Patterns!.Cells[7 * 3 + 2] = Line(0, 4, 7, 4);
        var soloPart = Plan(DjTexture.Solo);
        var soloOld = Tune("backing");
        DjMix.Perform(soloOld, isolated, 64, 96, 0, 32, 16, true, soloPart, out _);
        check("isolate a real pitched arpeggio for two beats",
            soloPart is { BreakKind: "Solo", BreakBeats: 2 } &&
            isolated.Tracks[2].Volume.At(15.5) >= 0.3 && soloOld.Tracks.All(t => t.Volume.At(79.5) == 0));
        var stopPart = Plan(DjTexture.Stop);
        var stopping = Tune("stop");
        var restart = Tune("restart");
        restart.Analysis!.Patterns!.Cells[7 * 3 + 2] = default;
        DjMix.Perform(stopping, restart, 64, 96, 0, 32, 16, true, stopPart, out _);
        check("a one-beat stop needs a rest and a fresh downbeat",
            stopPart is { BreakKind: "Stop", BreakBeats: 1 } && stopping.Tracks.All(t => t.Volume.At(79.7) == 0) &&
            restart.Tracks.All(t => t.Volume.At(15.7) == 0) && restart.Tracks[0].Volume.At(16) == 1);
        var evolving = Pattern(1);
        for (int i = 0; i < 16; i++) evolving.Cells[i * 3 + 2] = Line(i % 4, 4, 7, 9);
        check("reward a developing phrase over extending a stationary backing",
            DjMix.Development(evolving, 3, 0, 16) > DjMix.Development(evolving, 3, 0, 4) &&
            DjMix.Development(evolving, 3, 0, 16) > DjMix.Development(Pattern(1), 3, 0, 16));
        static short[] Tone(double hz) => [.. Enumerable.Range(0, 2205)
            .Select(j => (short)(12000 * Math.Sin(2 * Math.PI * hz * j / 44100)))];
        var high = DjAudibility.Measure(Tone(1250), 44100, 1, 1);
        var low = DjAudibility.Measure(Tone(90), 44100, 1, 1);
        var softer = DjAudibility.Measure(Tone(1250), 44100, 0.25, 1);
        check("measure oscillator interference by register and level",
            high.MaskedBy(high) > high.MaskedBy(low) && high.MaskedBy(softer) < high.MaskedBy(high) &&
            DjAudibility.Measure(Tone(90), 44100, 1, 0).Low == 0);

        var rise = new[] { 1, 4, 16, 128 };
        int[] attacks = [1, 2, 1, 4];
        check("match the rhythm and direction of a question, including an inverted answer",
            DjMix.MotifFit(rise, [128, 32, 8, 1], attacks, attacks) >
            DjMix.MotifFit(rise, [1, 1, 1, 1], attacks, attacks) &&
            DjMix.MotifFit(rise, rise, attacks, attacks) > DjMix.MotifFit(rise, rise, attacks, [2, 1, 2, 1]));

        var linkedTake = Tune("two rhythms", 6);
        bool paired = DjMix.Perform(linkedTake, Tune("join"), 64, 96, 0, 32, 16, true, Plan(DjTexture.Ensemble), out _);
        check("compare a common period even when the strongest individual periods are six and four",
            paired && linkedTake.Tracks[0].Loop is { } both && both == linkedTake.Tracks[1].Loop &&
            both.To - both.From == 3);

        var pickup = Tune("preview");
        pickup.Analysis = pickup.Analysis! with
        {
            Roles = roles, Sections = duo.Analysis.Sections
        };
        pickup.Analysis.Patterns!.Cells[2 * 3 + 1] = Line(0, 4, 7, 4);
        var tease = Plan(DjTexture.Space);
        DjMix.Perform(Tune("call"), pickup, 64, 96, 0, 32, 16, true, tease, out _);
        var preview = pickup.Tracks[1].Volume;
        check("open a short melodic pickup, leave room and bring the backing in later",
            tease.HintVoice == 2 && preview.At(4.5) > 0.3 && preview.At(7) == 0 && preview.At(17) > 0.8);
        // A late accompaniment used to leave the teaser unanswered for
        // eight bars. Give each shape its turn, including the silent option.
        (DjTrial Trial, Curve Fader) PreviewWith(DjUsage usage, bool skip = false)
        {
            var donor = Tune("previous set");
            donor.FadeIn = new(0, 16) { Dj = new("Mashup", "Shared", 0.5, 0) { Usage = usage } };
            var target = Tune("pickup and answer");
            target.Analysis = target.Analysis! with { Roles = roles, Sections = duo.Analysis.Sections };
            for (int j = 1; j < 16; j++) target.Analysis.Patterns!.Cells[j * 3 + 1] = Line(0, 4, 7, 4);
            var choice = new DjTrial("Mashup", DjTempo.Shared, 0)
                { Texture = DjTexture.Space, BassTarget = 0.75, SkipPickup = skip };
            DjMix.Perform(donor, target, 64, 96, 0, 32, 16, true, choice, out _);
            return (choice, target.Tracks[1].Volume);
        }
        var previewShapes = new[] { new DjUsage(0, 8, 8, 8, 0), new(8, 0, 8, 8, 0),
            new(8, 8, 0, 8, 0), new(8, 8, 8, 0, 0) }.Select(u => PreviewWith(u)).ToArray();
        check("whole-set pickup history leaves four different lengths and rhythms available",
            previewShapes.Select(p => p.Trial.Pickup).SequenceEqual(
                [DjPickup.Half, DjPickup.Bar, DjPickup.TwoBars, DjPickup.Split]) &&
            PreviewWith(default, true).Trial.Pickup == DjPickup.None);
        check("a distant accompaniment gets an answer within eight beats",
            previewShapes.All(p =>
            {
                var moves = p.Fader.Points.Where(x => x.Value > 0.3).ToArray();
                return moves.Length >= 4 && moves[2].At - moves[1].At is > 0.2 and < 4.1;
            }));
        var noReturnTake = new DjTrial("Mashup", DjTempo.Shared, 0)
            { Texture = DjTexture.Replace, BassTarget = 0.5, SkipReturn = true };
        var noReturnDonor = Tune("same source");
        var noReturnHost = Tune("same groove");
        noReturnHost.Analysis = busy.Analysis;
        DjMix.Perform(noReturnDonor, noReturnHost, 64, 96, 0, 32, 16, true, noReturnTake, out var off);
        check("the control for a bass return keeps the donor loops and exchange",
            off == null && !noReturnTake.Trade && noReturnTake.Swap == replace.Swap &&
            noReturnDonor.Tracks.Select(t => t.Loop).SequenceEqual(original.Tracks.Select(t => t.Loop)));
        var repeatDonor = Tune("avoid the same return");
        var repeatHost = Tune("same rhythm");
        repeatHost.Analysis = busy.Analysis;
        repeatDonor.FadeIn = new(0, 16) { Dj = new("Mashup", "Shared", 0.5, 0)
            { Usage = default(DjUsage).Add(replace) } };
        var secondReturn = Plan(DjTexture.Replace);
        DjMix.Perform(repeatDonor, repeatHost, 64, 96, 0, 32, 16, true, secondReturn, out var changed);
        check("a repeated bass gesture can move to another compatible loop phase",
            changed != null && changed != exchange && secondReturn.ReturnBeats is 2 or 4 or 8);
        var delayed = Tune("carry snare through a tempo change");
        delayed.Analysis = pair.Analysis;
        var bridge = new DjTrial("Drum Bridge", DjTempo.After, 0)
            { Texture = DjTexture.Space, WideTempo = true, BassTarget = 0.5, SkipReturn = true };
        DjMix.Perform(delayed, Tune("pulse"), 64, 96, 0, 32, 16, true, bridge, out _);
        check("retain complementary snare hits until two steady bars on a large tempo change",
            delayed.Tracks[0].Volume.At(82.5) > 0.4 && delayed.Tracks[0].Volume.At(95.9) == 0);
        var echo = Tune("answer after change");
        var yielding = Tune("yield between phrases");
        for (int j = 0; j < 16; j++) yielding.Analysis!.Patterns!.Cells[j * 3 + 2] = Line(0, 4, 7, 4);
        DjMix.Perform(echo, yielding, 64, 96, 0, 32, 16, true, Plan(DjTexture.Space), out _);
        check("a pitched answer follows the clear downbeat within two bars",
            Enumerable.Range(4, 5).Any(i => echo.Tracks[2].Volume.At(80.1 + i * 0.5) > 0.4 &&
                echo.Tracks[2].Volume.At(80.6 + i * 0.5) > 0.4));
        check("give the old response a real gap before the lead comes back",
            yielding.Tracks[2].Volume.Points.Any(p => p.Value == 0 && p.At > 1 &&
                echo.Tracks[2].Volume.At(64.05 + p.At) > 0.4) && yielding.Tracks[2].Volume.At(32) == 1);
        var liftHost = Tune("lift");
        liftHost.Analysis = duo.Analysis;
        var lift = Plan(DjTexture.Lift);
        DjMix.Perform(Tune("floor"), liftHost, 64, 96, 0, 32, 16, true, lift, out _);
        check("expose the hook on the drop before reopening the competing upper part",
            lift.BreakBeats == 2 && liftHost.Tracks[2].Volume.At(15.6) == 0 &&
            liftHost.Tracks[2].Volume.At(16) == 1 && liftHost.Tracks[1].Volume.At(16) == 0 &&
            liftHost.Tracks[1].Volume.At(17) > 0.5);
        var growing = Pattern(1);
        for (int j = 0; j < 4; j++) growing.Cells[3 * j + 2] = default;
        check("look past an eight-bar blend for a sustained ensemble entry, excluding a brief spike",
            DjMix.Growth(growing, 0, 16) > DjMix.Growth(growing, 4, 16) &&
            DjMix.Growth(growing, 0, 7) == 0 && DjMix.Growth(growing, 63, 16) == 0);

        var under = Tune("quiet phrases");
        var shade = Plan(DjTexture.Space);
        DjMix.Perform(under, Tune("lead in front"), 64, 96, 0, 32, 16, true, shade, out _);
        check("soft replies have a changing level, leave the bass alone and close before release",
            shade.Backing is { Count: > 0 } passages && passages.All(p => p.Track == 2 && p.From >= shade.Swap &&
                p.To < 1 && under.Tracks[2].Volume.At(64 + 32 * p.To) < 0.01 &&
                under.Tracks[2].Volume.At(64 + 16 * (p.From + p.To)) is > 0.1 and < 0.45));

        var snare = Tune("carry");
        snare.Analysis = pair.Analysis;
        var intact = Tune("low");
        intact.Analysis = busy.Analysis;
        DjMix.Perform(snare, intact, 64, 96, 0, 32, 16, true, Plan(DjTexture.Space), out _);
        check("carry complementary offbeats from a combined oscillator past the initial bar",
            snare.Tracks[0].Volume.Points.Any(p => p.At > 82 && p.Value is > 0.15 and < 0.5) &&
            snare.Tracks[0].Volume.At(95.9) == 0 && intact.Tracks[0].Volume.At(83) == 1);

        var returnDonor = Tune("late source");
        var newLow = Tune("switched");
        newLow.Analysis = busy.Analysis;
        var alternate = new DjTrial("Mashup", DjTempo.Shared, 0)
            { Texture = DjTexture.Replace, BassTarget = 0.375, BassSource = 2 };
        check("try another source bar and bass handover while keeping the return in phase",
            DjMix.Perform(returnDonor, newLow, 64, 96, 0, 32, 16, true, alternate, out var substitution) &&
            substitution != null && alternate.Swap == 0.375 && returnDonor.Tracks[0].Loop?.From == 68);

        var gesture = new DjShape("Drums", 2, 0.5, 2, false, false, 0.25, 0.2);
        var recent = new DjDecision("Mashup", "Shared", 0.5, 8) { Shape = gesture };
        check("remember repeated breaks across style names for two previous handovers",
            gesture.Repetition(recent) > 0.7 &&
            gesture.Repetition(recent with { Earlier = gesture }) > gesture.Repetition(recent) &&
            gesture.Repetition(recent with { Shape = gesture with { Break = "Solo", Beats = 1 } }) <
                gesture.Repetition(recent));
        var buildUp = Pattern(1);
        for (int j = 2; j < 12; j++) buildUp.Cells[j * 3 + 2] = Line(0, 4, 7, 9) with { Gates = 0x5555 };
        check("prefer a pickup leading into a hook that continues beyond the blend",
            DjMix.BuildUp(buildUp, 3, 0, 8) > DjMix.BuildUp(buildUp, 3, 2, 8));
        check("all new voice gestures keep their automation strictly ordered",
            new[] { under, snare, intact, pickup, linkedTake, returnDonor, newLow }.SelectMany(c => c.Tracks)
                .All(tr => tr.Volume.Points.Zip(tr.Volume.Points.Skip(1)).All(p => p.First.At < p.Second.At)));

        var steady = new float[LoudnessMeter.Rate * 4];
        for (int j = 0; j < steady.Length / 2; j++)
            steady[2 * j] = steady[2 * j + 1] = (float)(0.2 * Math.Sin(2 * Math.PI * 100 * j / LoudnessMeter.Rate));
        double quality = DjPreview.Analyse(steady, 0.5);
        var longPhrase = Enumerable.Repeat(steady, 12).SelectMany(s => s).ToArray();
        double smooth = DjPreview.Analyse(longPhrase, 0.5);
        var dip = (float[])longPhrase.Clone();
        for (int j = 14 * LoudnessMeter.Rate; j < 16 * LoudnessMeter.Rate; j++) dip[j] *= 0.65f;
        double plannedCost = DjPreview.Analyse(dip, 0.5, 2, 8);
        check("credit a deliberate dip over a pulsing bass", plannedCost < DjPreview.Analyse(dip, 0.5, 0, 8));
        Array.Clear(dip, 14 * LoudnessMeter.Rate, 2 * LoudnessMeter.Rate);
        check("never excuse a missing beat as a break", DjPreview.Analyse(dip, 0.5, 2, 8) > plannedCost + 0.25);
        Array.Clear(longPhrase, 7 * LoudnessMeter.Rate * 2, 4 * LoudnessMeter.Rate);
        check("hear a lost bar between the first repeat, the bass exchange and the exit",
            DjPreview.Analyse(longPhrase, 0.5) > smooth + 0.5);
        var hole = (float[])steady.Clone();
        Array.Clear(hole, hole.Length / 3, hole.Length / 3);
        check("rendered bass gaps cost more than an uninterrupted bass", DjPreview.Analyse(hole, 0.5) > quality);
        steady[steady.Length / 2] = steady[steady.Length / 2 + 1] = 1;
        check("a sharp click at a rendered loop boundary is penalised", DjPreview.Analyse(steady, 0.5) > quality);

        var options = new AutoMixOptions(Bars: 16, DjMix: true) { Intensity = SampleIntensity.Creative };
        var mix = new Mix { Clips = AutoMix.Build([Tune("bass"), Tune("next")], options).Clips, Options = options };
        var a = mix.Clips[0];
        var b = mix.Clips[1];
        var eq = a.Bass.Curve.Points.Where(p => p.Dj == DjSide.None).TakeLast(2).ToArray();
        check("open the guide at the cue and finish the short bass ramp on the downbeat",
            eq.Length == 2 && (eq[1].At - eq[0].At) is >= 0.08 and <= 0.18 &&
            b.FadeIn?.Dj?.Guide == 3 && b.Tracks[2].Volume.At(b.In) >= 0.3 &&
            Math.Abs(eq[1].At - a.FadeOut!.From - (a.Out - a.FadeOut.From) * b.FadeIn!.Dj!.BassAt!.Value) < 1e-6);
        check("store the selected arrangement without requiring a PCM cache",
            b.FadeIn?.Dj is { Previews: 0, BassAt: > 0.3 and < 0.7 } decision &&
            Mix.FromJson(mix.ToJson()).Clips[1].FadeIn?.Dj == decision);
        var third = AutoMix.Build([Tune("one"), Tune("two"), Tune("three")], options).Clips;
        check("avoid an immediate repeat between otherwise identical transitions",
            third[1].FadeIn?.Dj?.Style != third[2].FadeIn?.Dj?.Style);
        var faster = Tune("faster");
        faster.Bpm = 128;
        faster.Analysis = faster.Analysis! with { Bpm = 128 };
        var accelerated = AutoMix.Build([Tune("slower"), faster], options with { MaxTempoPercent = 10 }).Clips;
        var solo = new Mix { Clips = [Tune("groove"), faster.Copy()] };
        solo.Clips[1].Start = 128;
        Blend.Edit(solo, solo.Clips[0], solo.Clips[1], null,
            options.Blend with { Style = "Groove Transfer", MaxTempoPercent = 10 });
        check("a forced groove style can use a shared plateau instead of its former fixed tempo",
            solo.Clips[1].FadeIn?.Dj is { Style: "Groove Transfer", Tempo: "Shared" });
        var slow = accelerated[0];
        var fast = accelerated[1];
        check("hold a steady overlap through the tempo change within both limits",
            slow.FadeOut is { } leave && fast.FadeIn is { Dj.Tempo: "Before" or "Shared" or "After" } enter &&
            Math.Abs(slow.Tempo.At(leave.From) - slow.Tempo.At(leave.To)) < 1e-6 &&
            Math.Abs(120 * slow.Tempo.At(leave.From) - 128 * fast.Tempo.At(enter.From)) < 1e-6 &&
            slow.Tempo.Points.Concat(fast.Tempo.Points).All(p => p.Value is >= 0.9 and <= 1.1));
        var pulse = a.Bass.Curve.Points.FirstOrDefault(p => p.Dj == DjSide.Exit && p.Value == 1);
        double at = pulse?.At + 0.5 ?? 0;
        double here = b.In + at - a.FadeOut!.From;
        check("return an earlier bass loop with both EQs and oscillator faders in agreement",
            pulse != null && a.Bass.At(at) == 1 && b.Bass.At(here) == 0 &&
            a.Tracks[0].Volume.At(at) == 1 && b.Tracks[0].Volume.At(here) == 0 &&
            a.Bass.At(at + 4) == 0 && b.Bass.At(here + 4) == 1);
        Clip[] Samples() => [.. mix.Clips.Where(c => c.Sample?.HostId == b.Id).OrderBy(c => c.Start)];
        var samples = Samples();
        check("Creative quotes the earlier bass in a later tune and finds independent inserts",
            samples.Length >= 3 && samples.Any(s => s.File == a.File && s.In == a.Tracks[0].Loop?.From &&
                s.Tracks[0].Loop?.To == a.Tracks[0].Loop?.To));
        var edit = samples[0];
        edit.Gain = 0.53;
        DjMix.ArrangeSamples(mix.Clips, options.Blend);
        var renewed = Samples();
        check("editing one sample leaves space for its siblings when replanning",
            renewed.Length == samples.Length && renewed.Any(s => s.Id == edit.Id && s.Gain == 0.53) &&
            renewed.Zip(renewed.Skip(1)).All(p => MixPlan.EndOf(p.First) + 3 <= p.Second.Start + 1e-6));
        Blend.All(mix, new BlendOptions());
        check("changing mode clears the generated bass trade", !a.Bass.Curve.Points.Concat(b.Bass.Curve.Points)
            .Any(p => p.Dj != DjSide.None));
    }
}

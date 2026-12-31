using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class DjEditorChecks512
{
    // The compact GUI suite supplies the generated pulse SIDs from ProjectFlow.
    internal static Mix Fixture(Clip? first = null, Clip? second = null)
    {
        Clip Tune(string name, double start, Clip? pulse) => new()
        {
            Title = name, File = pulse?.File ?? name + ".sid", Md5 = pulse?.Md5, Song = 1,
            Length = 45, Out = 45, Start = start, Bpm = 120, Key = "Am", Lane = start == 0 ? 0 : 1,
            Tracks = [new(), new(), new(), new()],
            Analysis = new TuneAnalysis(120, 0, "Am", 0) { Roles = new(2, 1, 3), Confidence = 1, MusicEnd = 45 }
        };
        var mix = new Mix { Clips = [Tune("Bed", 0, first), Tune("Pulse", 45, second)], Options = new(DjMix: true) };
        DjMix.ArrangeSamples(mix.Clips, mix.Options.Blend);
        return mix;
    }

    internal static void Run(Action<string, bool> check)
    {
        SampleChecks513.Run(check);
        var mix = Fixture();
        var sample = mix.Clips.First(c => c.Sample != null);
        var host = mix.Decks.Single(c => c.Id == sample.Sample!.HostId);
        var donor = mix.Decks.Single(c => c != host);
        var options = mix.Options!.Blend;
        var before = mix.ToJson();
        var picks = DjMix.Alternatives(mix, sample, options, donor, 1, 0.5, 4);
        check("several on-beat DJ alternatives obey source, voice and loop size",
            picks.Length > 1 && picks.All(c => c.Source == donor && c.Voice == 1 && c.Period == 1 &&
                c.Duration == 4 && c.From % 2 == 0 && c.Role == VoiceRole.Drums));
        var after = picks[0].Build();
        check("DJ alternatives are private, using a single loop and the same slot",
            after.Id == sample.Id && after.Start == sample.Start && after.Lane == sample.Lane &&
            DjMix.SampleInfo(after) == (1, 1, 4) && MixPlan.EndOf(after) == after.Start + 4 &&
            after.Tracks.Count(t => !t.Mute) == 1 && after.Sample!.HostId == host.Id &&
            !MixUpdate.StillAutomatic(after) && before == mix.ToJson());
        check("a requested melody is excluded from DJ samples",
            DjMix.Alternatives(mix, sample, options, donor, 3, 1, 4).Length == 0);
        donor.Analysis = donor.Analysis! with { Key = "C#m" };
        donor.Key = "C#m";
        check("a distant key blocks bass but allows rhythm-only alternatives",
            DjMix.Alternatives(mix, sample, options, donor, 2, 1, 4).Length == 0 &&
            DjMix.Alternatives(mix, sample, options, donor, 1, 1, 4).Length > 0);
        sample.Locked = true;
        check("locked inserts cannot be regenerated", DjMix.Alternatives(mix, sample, options, null, 0, 1, 4).Length == 0);
        sample.Locked = false;
        host.MustPlay = [new(10, 12)];
        check("a borrowed loop never covers a protected passage", DjMix.Alternatives(mix, sample, options, null, 0, 1, 4).Length == 0);
        host.MustPlay = null;
        donor.Start = sample.Start + 2;
        check("requested loops cannot spill into a neighbouring deck",
            DjMix.Alternatives(mix, sample, options, null, 0, 1, 4).Length == 0);
        donor.Start = 45;
        mix.Clips[mix.Clips.IndexOf(sample)] = after;
        DjMix.ArrangeSamples(mix.Clips, options);
        check("replanning preserves the chosen DJ sample once",
            mix.Clips.Single(c => c.Sample?.HostId == host.Id) == after &&
            Mix.FromJson(mix.ToJson()).Clips.Any(c => c.Id == after.Id && DjMix.SampleInfo(c) == (1, 1, 4)));
    }
}

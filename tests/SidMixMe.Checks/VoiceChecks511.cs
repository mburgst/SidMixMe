using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class VoiceChecks511
{
    internal static void Run(Action<string, bool> check, TuneSections parts)
    {
        DjEditorChecks512.Run(check);
        Clip c = new()
        {
            Length = 36, Out = 36, Tracks = [new(), new(), new(), new()],
            Analysis = new TuneAnalysis(120, 0, "C", 0) { Sections = parts, Roles = parts.Items[0].Roles }
        };
        var map = VoiceMap.Detect(c)!;
        check("separated pitches and noise give strong evidence, a silent window has no roles",
            map.Valid(c) && parts.Items[0].VoiceEvidence is { Bass: > 0.9, Drums: > 0.9, Melody: > 0.9 }
            && map.Regions[2].Estimate == default);
        c.UseRoles(map with { Solo = VoiceRole.Bass });
        check("solo follows a moving bass, fades at the boundary and excludes shared samples",
            VoiceFade.Gain(c, 0, 6) == 1 && VoiceFade.Gain(c, 1, 6) == 0 &&
            VoiceFade.Gain(c, 0, 12.004) is > 0.49 and < 0.51 &&
            VoiceFade.Gain(c, 0, 15) == 0 && VoiceFade.Gain(c, 1, 15) == 1 &&
            VoiceFade.Gain(c, 3, 15) == 0 && VoiceFade.Gain(c, 1, 30) == 0);
        c.Tracks[0].Loop = new VoiceLoop(2, 5, 20);
        check("a repeating voice uses its own source section", VoiceFade.Gain(c, 0, 15) == 1);
        c.Tracks[0].Loop = null;
        c.Loop = new(0, 8, 2);
        check("a repeating tune follows the source roles", VoiceFade.Gain(c, 0, 14) == 1);
        c.Loop = null;
        c.UseRoles(map with { Mute = VoiceRole.Bass });
        check("mute follows the changing role and preserves samples", VoiceFade.Gain(c, 0, 6) == 0 &&
            VoiceFade.Gain(c, 1, 15) == 0 && VoiceFade.Gain(c, 3, 15) == 1);
        c.UseRoles(map);
        var settings = new TransitionSettings(4, TransitionShape.Linear, TransitionTempo.Keep, false,
            Voices: VoiceTransition.BassFirst);
        var automatic = VoiceFade.Resolve(c, settings, true, 12)!;
        var chosen = VoiceFade.Resolve(c, settings with { OutVoice = 3 }, false, 33)!;
        c.FadeIn = new BlendMark(0, 24, Voice: automatic);
        c.FadeOut = new BlendMark(30, 36, Voice: chosen);
        check("automatic voice fades follow roles across the overlap, fixed voices stay fixed",
            c.RoleMap == null && automatic.Route is { Length: 3 } && chosen.Route == null &&
            VoiceFade.Gain(c, 0, 6) > 0.7 && VoiceFade.Gain(c, 1, 6) == 0 &&
            VoiceFade.Gain(c, 1, 15) == 1 && VoiceFade.Gain(c, 0, 15) < 0.6);
        var corrected = map.Correct(1, VoiceRole.Bass, 3);
        var saved = new SidMixMe.Gui.Settings();
        var copy = c.Copy();
        copy.Md5 = "00112233445566778899aabbccddeeff";
        copy.Song = 1;
        saved.RememberRoles(copy, corrected with { Solo = VoiceRole.Bass });
        saved = System.Text.Json.JsonSerializer.Deserialize<SidMixMe.Gui.Settings>(
            System.Text.Json.JsonSerializer.Serialize(saved))!;
        copy.File = "elsewhere.sid";
        check("local role corrections follow content, never solo or mute",
            saved.RememberedRoles(copy) is { Active: false } defaults && defaults.Regions[1].Number(VoiceRole.Bass) == 3);
        copy.Song = 2;
        check("different subtunes have independent role corrections", saved.RememberedRoles(copy) == null);
        copy.Song = 1;
        copy.Length = 12;
        check("a changed length cannot restore invalid saved regions", saved.RememberedRoles(copy) == null);
        copy.Length = c.Length;
        saved.RememberRoles(copy, null);
        check("forgetting a saved correction leaves project roles alone", saved.RememberedRoles(copy) == null &&
            corrected.Regions[1].Number(VoiceRole.Bass) == 3);
        c.UseRoles(corrected);
        check("a correction only reroutes the automatic fade and leaves the original estimate intact",
            map.Regions[1].Number(VoiceRole.Bass) == 2 && c.FadeIn.Voice?.Voice == 3 &&
            c.FadeOut.Voice == chosen && VoiceFade.Gain(c, 2, 15) == 1 && VoiceFade.Gain(c, 1, 15) < 0.6);
        var mix = new Mix { Clips = [c] };
        var opened = Mix.FromJson(mix.ToJson()).Clips[0];
        check("voice routes reopen without analysis", opened.Analysis == null &&
            opened.RoleMap?.Regions[1].Number(VoiceRole.Bass) == 3 && VoiceFade.Gain(opened, 2, 15) == 1 &&
            VoiceFade.Gain(opened, 1, 15) < 0.6);
        c.RoleMap = corrected.Correct(1, VoiceRole.Bass, 4);
        bool failed = false;
        try { Mix.FromJson(mix.ToJson()); }
        catch (InvalidDataException) { failed = true; }
        check("reject a correction to a missing oscillator", failed);
        c.ClearRoles();
        check("changing subtunes removes derived routes", c.RoleMap == null && c.FadeIn?.Voice?.Route == null);
        var rapid = new ArpeggioEvidence();
        var scale = new ArpeggioEvidence();
        var slow = new ArpeggioEvidence();
        for (int i = 0; i < 40; i++)
        {
            int pitch = 60 + (i % 3) * 4;
            rapid.Note(i * 0.02, 0.02, pitch);
            scale.Note(i * 0.02, 0.02, 60 + i);
            slow.Note(i * 0.20, 0.20, pitch);
        }
        check("a recurring rapid triad is distinct from a scale or a slow repetition",
            rapid.Repeats > 18 && scale.Repeats == 0 && slow.Repeats == 0);
    }
}

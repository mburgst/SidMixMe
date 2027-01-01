using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void NavigatorAudioChecks(MixNavigator nav, MixDocument document)
    {
        double duration = AutoMix.Duration(document.Mix.Clips);
        var issues = new[]
        {
            new MasterIssue(duration * 0.21, "Limiter") { Kind = MasterProblem.Limiter, Duration = 0.3 },
            new MasterIssue(duration * 0.39, "Level") { Kind = MasterProblem.Level, Duration = 0.2 },
            new MasterIssue(duration * 0.57, "Silence") { Kind = MasterProblem.Silence, Duration = 1.5 },
            new MasterIssue(duration * 0.57, "Mono") { Kind = MasterProblem.Phase, Duration = 0.25 }
        };
        nav.SetReport(new(-16, -1, 4, issues), null, document.Revision);
        nav.Switch(NavigatorMode.AudioCheck);
        Wait(0.1);
        Point Find(int i) => new(nav.Bounds.Width * issues[i].At / duration, 5 + i * 7);
        Check("audio bands resolve coincident silence and mono warnings", nav.Measured &&
            nav.FindingCount == 4 && issues.Index().All(p => nav.FindIssue(Find(p.Index)) == p.Item));
        var point = nav.TranslatePoint(Find(1), _window)!.Value;
        _window.MouseMove(point);
        _window.MouseDown(point, MouseButton.Left);
        _window.MouseUp(point, MouseButton.Left);
        Wait(0.1);
        Check("clicking a measured warning seeks to its exact start", Math.Abs(Named<TimelineView>("Timeline").Playhead - issues[1].At) < 0.001);
        Picture("518-audio-check");
        nav.Switch(NavigatorMode.Timeline);
        Wait(0.1);
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void ReviewFeatures(TimelineView timeline, MixDocument document)
    {
        static T Part<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

        var nav = Named<MixNavigator>("Navigator");
        var list = Named<ListBox>("SetlistBox");
        string initial = document.Snapshot;
        timeline.ZoomToFit();
        timeline.Zoom(4, 0);
        Wait(0.1);
        Point OnMap(double fraction) => nav.TranslatePoint(new Point(nav.Bounds.Width * fraction, 7), _window)!.Value;
        _window.MouseMove(OnMap(0.7));
        _window.MouseDown(OnMap(0.7), MouseButton.Left);
        _window.MouseUp(OnMap(0.7), MouseButton.Left);
        Wait(0.1);
        double after = timeline.OffsetX;
        Check("a click in the overview centres a later part of the set", after > 0 &&
            Math.Abs(timeline.Playhead - AutoMix.Duration(document.Mix.Clips) * 0.7) < 1);
        _window.MouseDown(OnMap(0.7), MouseButton.Left);
        _window.MouseMove(OnMap(0.35), RawInputModifiers.LeftMouseButton);
        _window.MouseUp(OnMap(0.35), MouseButton.Left);
        Check("dragging the navigator scrolls without modifying the project", timeline.OffsetX < after && document.Snapshot == initial);
        Picture("51-navigator");
        NavigatorAudioChecks(nav, document);
        timeline.ZoomToFit();
        int count = document.Mix.Clips.Count;
        var last = document.Mix.Setlist[^1];
        var target = list.ContainerFromIndex(list.ItemCount - 1)!;
        var at = target.TranslatePoint(new Point(61, 8), _window)!.Value;
        _window.MouseMove(at);
        for (int i = 0; i < 2; i++)
        {
            _window.MouseDown(at, MouseButton.Left);
            _window.MouseUp(at, MouseButton.Left);
        }
        Check("the correct duplicate is revealed without appending another clip", document.Mix.Clips.Count == count &&
            document.Selected?.SourceId == last.Id && document.Snapshot == initial);
        document.Edit(() => last.MaxSeconds = 12);
        Check("a changed arrangement invalidates the last navigator measurement", !nav.Measured);
        Check("a new per-tune limit shows up in the setlist", list.Items[^1] is SetlistRow { State: "Δ" });
        var reminder = _window.ConfirmTimelineExport();
        var warn = Dialog("Setlist changes");
        Activate(warn, "Cancel");
        Check("the audio export reminder can be dismissed without rebuilding", WaitFor(() => reminder.IsCompleted, 3) && !reminder.Result);
        document.Undo();
        Check("undo also restores the setlist and timeline link", document.Snapshot == initial);
        timeline.Focus();
        Key(PhysicalKey.T, RawInputModifiers.Control);
        Activate(Dialog("Transitions"), "Guided check…");
        var review = Dialog("Guided check");
        var pairs = Part<ComboBox>(review, "ReviewPair");
        var warnings = Part<CheckBox>(review, "ReviewWarnings");
        warnings.IsChecked = true;
        Check("review can focus on warnings alone", pairs.ItemCount == Blend.Transitions(document.Mix).Count(p => p.HasIssue));
        warnings.IsChecked = false;
        Part<ComboBox>(review, "ReviewBefore").SelectedIndex = 0;
        Part<ComboBox>(review, "ReviewAfter").SelectedIndex = 0;
        if (!_setlist)
        {
            Activate(review, "Play through");
            Check("play through advances after an audible pass", WaitFor(() => pairs.SelectedIndex == 1, 90));
            if (Part<Button>(review, "ReviewPlay").Content as string == "Stop") Activate(review, "Stop");
            pairs.SelectedIndex = 0;
        }
        Activate(review, "Mark checked");
        Check("checking a transition records it and moves to the next", pairs.SelectedIndex == 1 &&
            TransitionReview.Approved(document.Mix, Blend.Transitions(document.Mix)[0]));
        Part<CheckBox>(review, "HideChecked").IsChecked = true;
        Check("checked transitions can be hidden", pairs.ItemCount == 1);
        Picture("52-guided", review);
        Part<CheckBox>(review, "HideChecked").IsChecked = false;
        pairs.SelectedIndex = 0;
        Activate(review, "Edit…");
        Wait(0.2);
        var editor = review.OwnedWindows.OfType<TransitionWindow>().Single();
        Part<ComboBox>(editor, "TransitionPreset").SelectedItem = "Echo Out";
        Activate(editor, "Apply");
        Check("editing an approved pair updates its score and reopens it for listening",
            WaitFor(() => !editor.IsVisible && Part<Button>(review, "ApproveTransition").Content as string == "Mark checked", 3)
            && document.Mix.Clips[0].FadeOut?.Echo == true
            && !TransitionReview.Approved(document.Mix, Blend.Transitions(document.Mix)[0]));
        Activate(review, "Close");
        document.Undo();
        Check("undoing the edit restores the earlier approval", TransitionReview.Approved(document.Mix, Blend.Transitions(document.Mix)[0]));
        document.Undo();
        Check("a check is one undo step and hearing leaves all curves intact", document.Snapshot == initial);

        var current = _window.ClientSize;
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.15);
        var left = new Clip { File = document.Mix.Clips[0].File, Song = 1, Length = 2, Out = 2, Title = "Left",
            FadeOut = new BlendMark(1, 2, Echo: true) };
        var right = new Clip { File = left.File, Song = 1, Length = 2, Out = 2, Start = 1, Title = "Right",
            FadeIn = new BlendMark(0, 1) };
        _window.ShowDjContext(_window, new Mix { Clips = [left, right] }, right);
        var context = Dialog("Check in mix");
        var listen = Part<Button>(context, "ContextHear");
        var mono = Part<CheckBox>(context, "ContextMono");
        var findings = Part<ListBox>(context, "ContextFindings");
        // The approximate cue can already play while the exact report is still pending.
        Check("transition inspection supplies both handover markers after the quick cue",
            WaitFor(() => listen.IsEnabled && Equals(listen.Content, "Hear selection") && findings.ItemCount >= 2, 60));
        context.UpdateLayout();
        Check("transition inspection and mono preview fit at 960 x 600",
            Inside(listen, context) && Inside(mono, context) && Inside(findings, context));
        mono.IsChecked = true;
        Picture("516-context", context);
        Activate(context, "Close");
        Check("inspecting a draft in context does not modify the project", document.Snapshot == initial);
        var probe = new Mix { Clips = [left, right], Gain = 20 };
        var scan = SidMixMe.Audio.MixExport.Inspect(probe, document.Stems, null, default);
        if (WaitFor(() => scan.IsCompletedSuccessfully, 60))
        {
            var issue = scan.Result.Report.Issues.FirstOrDefault();
            Check("the overloaded review fixture has a timed audio warning", issue != null);
            if (issue != null)
            {
                var result = _window.DiagnoseAudio(_window, scan.Result, probe, issue);
                var panel = Dialog("Diagnose audio");
                var start = Part<Button>(panel, "IssueTest");
                Activate(panel, "Test selection");
                Check("audio diagnosis compares an isolated source and fits at 960 x 600",
                    WaitFor(() => Part<Button>(panel, "IssueSuggestion").IsEnabled, 60) &&
                    Inside(start, panel) && Inside(Part<Button>(panel, "IssueApply"), panel) &&
                    Part<ComboBox>(panel, "IssueTarget").ItemCount >= 2);
                Picture("517-diagnosis", panel);
                var local = Part<CheckBox>(panel, "IssueLocal");
                Check("the passage option and test fit together at 960 x 600", local.IsChecked == true && Inside(local, panel));
                Picture("518-local-gain", panel);
                local.IsChecked = false;
                Check("switching correction scope discards the previous trial",
                    !Part<Button>(panel, "IssueApply").IsEnabled && !Part<Button>(panel, "IssueSuggestion").IsEnabled);
                Activate(panel, "Cancel");
                Check("cancelled correction leaves the project untouched", WaitFor(() => result.IsCompleted, 3) &&
                    result.Result is null && document.Snapshot == initial);
            }
        }
        else Check("audio diagnosis fixture can be measured", false);
        int past = document.History.Past;
        document.Edit(() =>
        {
            document.Mix.Clips = [left.Copy(), right.Copy()];
            document.Mix.Gain = 20;
        });
        _window.GuidedAudioCheck();
        var guided = Dialog("Guided audio check");
        var rows = Part<ListBox>(guided, "AudioWarnings");
        var hide = Part<CheckBox>(guided, "AudioPending");
        bool measured = WaitFor(() => rows.ItemCount > 0 && Part<Button>(guided, "AudioIntentional").IsEnabled, 60);
        Check("guided warnings, playback and correction fit together at 960 x 600",
            measured && Inside(rows, guided) && Inside(hide, guided) &&
            guided.GetVisualDescendants().OfType<Button>().Where(b => b.Content is string)
                .All(b => Inside(b, guided)));
        if (measured)
        {
            int warningCount = rows.ItemCount;
            if (!_setlist && warningCount > 1)
            {
                Activate(guided, "Play through");
                Check("audio play through advances without confirming a warning",
                    WaitFor(() => rows.SelectedIndex > 0, 60) && document.Mix.ReviewedAudio == null);
                Activate(guided, "Stop");
                rows.SelectedIndex = 0;
            }
            Activate(guided, "Intentional");
            Check("intentional warnings are hidden in the pending list",
                rows.ItemCount == warningCount - 1 && document.Mix.ReviewedAudio?.Count == 1);
            hide.IsChecked = false;
            rows.SelectedIndex = 0;
            Wait(0.1);
            Picture("519-audio-review", guided);
            Check("showing all warnings can reopen an intentional silence or jump",
                rows.ItemCount == warningCount && Part<Button>(guided, "AudioReopen").IsEnabled);
            Activate(guided, "Reopen");
            Check("reopening removes the saved decision", document.Mix.ReviewedAudio == null);
            Activate(guided, "Mark checked");
            Check("checked audio is remembered in the project", document.Mix.ReviewedAudio?.Count == 1);
        }
        Activate(guided, "Close");
        document.JumpHistory(past - document.History.Past);
        Check("the entire guided audio review can be undone", document.Snapshot == initial);
        _window.Width = current.Width;
        _window.Height = current.Height;
        Wait(0.15);
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static Window Dialog(string name)
    {
        Wait(0.15);
        var dialog = _window.OwnedWindows.Single(w => w.Title?.StartsWith(name, StringComparison.Ordinal) == true);
        Check($"{name} stays within the compact working area",
            dialog.Bounds.Height <= _window.ClientSize.Height && dialog.Bounds.Width <= _window.ClientSize.Width
            && dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Content is string).All(b => Inside(b, dialog)));
        return dialog;
    }

    private static void Activate(Window dialog, string text) => dialog.GetVisualDescendants().OfType<Button>()
        .First(b => b.Content as string == text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void EditorFeatures(TimelineView timeline, MixDocument document)
    {
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.2);
        var list = Named<ListBox>("SetlistBox");
        list.SelectedIndex = 1;
        list.ContainerFromIndex(1)!.Focus();
        Key(PhysicalKey.F2);
        var edit = Dialog("Setlist tune");
        edit.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "PinPosition").IsChecked = true;
        edit.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "DurationMode").SelectedIndex = 2;
        var duration = edit.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "DurationSeconds");
        duration.Text = "0";
        Activate(edit, "Apply");
        Check("invalid cut leaves the tune editor open", edit.IsVisible && !document.Mix.Setlist[1].Pinned);
        duration.Text = "24";
        Picture("26-duration", edit);
        Activate(edit, "Apply");
        Check("the individual length and pin only apply to the selected duplicate",
            document.Mix.Setlist[1] is { Pinned: true, MaxSeconds: 24 } && document.Mix.Setlist[2] is { Pinned: false, MaxSeconds: null });
        document.Undo();
        Check("undo restores both setlist settings", document.Mix.Setlist[1] is { Pinned: false, MaxSeconds: null });
        document.Redo();
        Named<ComboBox>("LimitBox", true).SelectedIndex = 2;
        Named<ComboBox>("BarsBox").SelectedIndex = 1;
        Press("MakeMixButton");
        var rebuild = Dialog("Update the timeline");
        Activate(rebuild, "Rebuild all");
        Check("rebuild offers a preview before any replacement", WaitFor(() =>
            _window.OwnedWindows.Any(w => w.Title?.StartsWith("Mix preview") == true), 120));
        Activate(Dialog("Mix preview"), "Apply");
        Check("the mix respects the limit and the individual cut", WaitFor(() =>
            document.Options.MaxTempoPercent == 10 && document.Mix.Clips[1].Out <= 24
            && Blend.Transitions(document.Mix)[0].Kind == TransitionKind.Faded && !Named<Button>("CancelButton").IsVisible, 120));
        Wait(0.25);
        Picture("26-limit");
        timeline.Focus();
        Key(PhysicalKey.T, RawInputModifiers.Control);
        var review = Dialog("Transitions");
        Picture("27-transitions", review);
        Check("each transition has a loop action and the tempo warning is explained",
            review.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("±10%") == true)
            && review.GetVisualDescendants().OfType<Button>().Count(b => b.Content as string == "Loop") == 2);
        var incoming = document.Mix.Clips[1];
        var (from, to) = MainWindow.PreviewRange(incoming);
        Check("the preview covers the fade plus four seconds on both sides",
            Math.Abs(from + 4 - MixDocument.PlaceOf(incoming, incoming.FadeIn!.From)) < 0.001
            && Math.Abs(to - 4 - MixDocument.PlaceOf(incoming, incoming.FadeIn.To)) < 0.001);
        if (_setlist) review.Close();
        else
        {
            Activate(review, "Loop");
            Check("the review starts a loop on the right clip", WaitFor(() => document.Player.IsLooping, 10) && document.Selected == incoming);
            timeline.Focus();
            Key(PhysicalKey.Space);
            Check("Space exits transition playback", WaitFor(() => !document.Player.IsPlaying, 5));
        }
        Press("RenderButton");
        var audio = Dialog("Audio and cache");
        var outputs = audio.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "OutputDevice");
        var headphones = audio.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "HeadphoneDevice");
        var gain = audio.GetVisualDescendants().OfType<Slider>().Single(c => c.Name == "HeadphoneVolume");
        var buffer = audio.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "AudioBuffer");
        var stats = audio.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "OutputCounts");
        var message = audio.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "OutputStatus");
        Check("output discovery lists the system default, endpoints and any missing-output warning",
            WaitFor(() => document.Player.Devices is { } devices && outputs.ItemCount == devices.Count + 1
                && (devices.Count > 0 || message.Text?.Contains("No audio output") == true), 10)
            && Inside(outputs, audio) && Inside(buffer, audio) && Inside(stats, audio)
            && stats.Text?.Contains("Underruns") == true && stats.Text.Contains("Restarts"));
        Check("optional private monitoring fits the audio panel and defaults to the existing playback path",
            Inside(headphones, audio) && Inside(gain, audio) && headphones.SelectedIndex == 0 && !gain.IsEnabled
            && headphones.ItemCount == outputs.ItemCount && document.Monitor == document.Player);
        Picture("28-audio", audio);
        int previousBuffer = buffer.SelectedIndex;
        buffer.SelectedIndex = Player.BufferSizes.Count - 1;
        Check("the audio buffer changes immediately", document.Player.BufferMilliseconds == 500);
        buffer.SelectedIndex = previousBuffer;
        var automatic = audio.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "AutoBuffer");
        var autoCue = audio.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "AutoCueBuffer");
        automatic.IsChecked = true;
        Check("automatic output buffering is optional and separate from headphones",
            document.Player.AutomaticBuffer && !autoCue.IsEnabled && Inside(automatic, audio) && Inside(autoCue, audio));
        automatic.IsChecked = false;
        Check("manual buffering survives the switch back", !document.Player.AutomaticBuffer &&
            document.Player.BufferMilliseconds == Player.BufferSizes[previousBuffer]);
        var cache = audio.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "CacheSize");
        cache.SelectedIndex = 1;
        Check("changing the cache limit takes immediate effect", document.Stems.CacheBytes == 5L << 30);
        cache.SelectedIndex = 3;
        var profile = audio.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "RenderProfile");
        var previousProfile = document.Stems.Profile;
        profile.SelectedItem = RenderProfile.Live;
        Check("render profile changes immediately in the audio panel", profile.ItemCount == 4 &&
            document.Stems.Profile == RenderProfile.Live && profile.Bounds.Width > 0);
        profile.SelectedItem = previousProfile;
        Activate(audio, "Manage cache…");
        Wait(0.15);
        var manage = audio.OwnedWindows.Single(w => w.Title?.StartsWith("Manage cache") == true);
        var report = manage.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "CacheReport");
        var kinds = manage.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "CacheKind");
        Check("individual disk and session caches fit and exclude queue recovery",
            WaitFor(() => report.Text?.Contains("Export recovery") == true && kinds.IsEnabled, 10)
            && kinds.ItemCount == 6 && Inside(report, manage) && Inside(kinds, manage));
        Picture("59-cache", manage);
        kinds.SelectedIndex = 3;
        Activate(manage, "Clear selected");
        Check("clear only loudness reports from the cache panel", WaitFor(() => kinds.IsEnabled &&
            report.Text?.Contains("Loudness reports    0") == true, 10));
        manage.Close();
        Wait(0.1);
        audio.Close();
        Check("the quality labels distinguish preview, final and failed renders",
            MainWindow.RenderLabel(new ClipSound(null, false, false, 0.5, null)).StartsWith("Rendering")
            && MainWindow.RenderLabel(new ClipSound(null, true, true, 1, null)) == "Final"
            && MainWindow.RenderLabel(new ClipSound(null, false, true, 0, "missing")).Contains("missing"));
        ReviewEditor(timeline, document);
    }

    private static void ProjectSafety(MixDocument document, string source)
    {
        void Complete(Task task)
        {
            if (!WaitFor(() => task.IsCompleted, 60)) throw new TimeoutException("Timed out waiting for project work");
            task.GetAwaiter().GetResult();
        }
        var settings = new Settings();
        for (int i = 0; i < 12; i++) settings.Remember(Path.Combine(_folder, $"test-{i}.sidmix"));
        settings.Remember(settings.Recent[5]);
        Check("Recent keeps ten unique projects with the last one first",
            settings.Recent.Count == 10 && settings.Recent[0].EndsWith("test-6.sidmix") && settings.Recent.Distinct().Count() == 10);
        Complete(_window.OpenProject(source));
        string archive = Path.Combine(_folder, "Background.7z");
        Task packing = _window.ExportProject(archive);
        document.Edit(() => document.Mix.Setlist[0].Title = "Edited while packing");
        Complete(packing);
        Check("background export completes without replacing an edit", File.Exists(archive)
            && document.Mix.Setlist[0].Title == "Edited while packing" && !Named<Button>("CancelButton").IsVisible);
        document.New();
        Task opening = _window.OpenProject(archive);
        document.Edit(() => document.Mix.Gain = 0.4);
        Complete(opening);
        Check("an asynchronous import cannot overwrite later edits", document.IsModified && document.Mix.Gain == 0.4 && document.Mix.Setlist.Count == 0);
        document.New();
        Complete(_window.OpenProject(archive));
        Check("opening a 7z uses its detached snapshot", !document.IsModified && document.Mix.Setlist.Count == 3
            && document.Mix.Setlist[0].Title != "Edited while packing");
        string path = document.FilePath!;
        string original = File.ReadAllText(path);
        Press("RecentButton");
        Check("Recent offers the unpacked project", _window.Menu!.Items.OfType<MenuItem>().First().Header is TextBlock title && title.Text == Path.GetFileName(path));
        _window.Menu.Close();

        string root = Path.Combine(SidMixMe.AppFolders.Data, "recovery");
        for (int i = 0; i < 7; i++)
        {
            document.Edit(() => document.Mix.Setlist[0].Title = $"Version {i}");
            Complete(_window.Autosave());
        }
        Complete(_window.Autosave());
        string[] copies = Directory.GetFiles(root, "*.sidmix").Order().ToArray();
        Check("autosave rotates five distinct versions without touching the source", copies.Length == 5
            && Mix.FromJson(File.ReadAllText(copies[0])).Setlist[0].Title == "Version 2"
            && Mix.FromJson(File.ReadAllText(copies[^1])).Setlist[0].Title == "Version 6"
            && original == File.ReadAllText(path) && document.IsModified);
        Check("another running instance cannot claim this session", !RecoveryStore.Interrupted().Any());
        using (var interrupted = RecoveryStore.Start(path))
            Complete(interrupted.WriteAsync(document.Mix.ToJson()));
        document.New();
        Task<bool> offered = _window.OfferRecovery();
        var dialog = Dialog("Recover a mix");
        Picture("29-recovery", dialog);
        Activate(dialog, "Recover copy");
        Complete(offered);
        Check("recover as a new, unsaved project with the original SID paths", offered.Result && document.IsModified && document.FilePath is null
            && document.Mix.Setlist[0].Title == "Version 6" && document.Mix.Setlist.All(c => File.Exists(c.File)));
        Check("an explicit save retires recovery data and keeps the original intact", document.Save(Path.Combine(_folder, "Recovered.sidmix"))
            && !Directory.EnumerateFiles(root).Any() && original == File.ReadAllText(path));
        document.New();
    }
}

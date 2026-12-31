using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void StudioFeatures(TimelineView timeline, MixDocument document)
    {
        static T Part<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        const RawInputModifiers both = RawInputModifiers.Control | RawInputModifiers.Shift;
        var size = _window.ClientSize;
        string before = document.Snapshot;
        foreach (var (w, h) in new[] { (1024, 768), (1000, 660), (960, 600) })
        {
            _window.Width = w;
            _window.Height = h;
            Wait(0.2);
            var clip = document.Mix.Clips.First(c => !Blend.Protected(document.Mix).Contains(c));
            document.Select(clip);
            timeline.Focus();
            Key(PhysicalKey.K, RawInputModifiers.Control);
            var commands = Dialog("Find a command");
            var query = Part<TextBox>(commands, "CommandQuery");
            query.Text = "mix variants";
            Wait(0.15);
            Check($"command search narrows to the intended action at {w} × {h}",
                Part<ListBox>(commands, "CommandChoices").ItemCount == 1 && Inside(query, commands));
            if (w == 960)
            {
                Activate(commands, "Star");
                Picture("510-commands", commands);
            }
            Activate(commands, "Run");
            var versions = Dialog("Mix variants");
            CheckPreview513(versions);
            if (w == 960)
            {
                Part<TextBox>(versions, "VariantName").Text = "Radio edit";
                Activate(versions, "Save current");
                Check("named variant and palette choices persist independently",
                    document.Mix.Variants is [{ Name: "Radio edit" }] &&
                    Settings.Load().FavouriteCommands.Contains("Mix variants") &&
                    Settings.Load().RecentCommands.FirstOrDefault() == "Mix variants");
                Part<TextBox>(versions, "VariantName").Text = "Extended";
                Activate(versions, "Duplicate");
                Part<TextBox>(versions, "VariantName").Text = "Club edit";
                Activate(versions, "Rename");
                Check("duplicate and rename keep two independent versions",
                    document.Mix.Variants is [{ Name: "Radio edit" }, { Name: "Club edit" }] &&
                    !ReferenceEquals(document.Mix.Variants[0].State, document.Mix.Variants[1].State));
                Check("variant comparison and queue fit", Inside(Part<ComboBox>(versions, "VariantEdge"), versions)
                    && Inside(Part<ComboBox>(versions, "VariantFormat"), versions));
                Picture("510-variants", versions);
                Activate(versions, "Profile…");
                Wait(0.15);
                var profile = versions.OwnedWindows.Single(child => child.Title?.StartsWith("Variant export profile", StringComparison.Ordinal) == true);
                Part<TextBox>(profile, "VariantArtist").Text = "DJ";
                Part<CheckBox>(profile, "VariantMp3").IsChecked = true;
                Part<CheckBox>(profile, "VariantCue").IsChecked = true;
                Part<CheckBox>(profile, "VariantNormalize").IsChecked = true;
                Wait(0.1);
                Check("variant formats, tags, chapters and leveling fit a 960 × 600 window",
                    Inside(Part<TextBox>(profile, "VariantYear"), profile) &&
                    Inside(Part<TextBox>(profile, "VariantLufs"), profile) &&
                    profile.GetVisualDescendants().OfType<Button>().Where(b => b.Content is string).All(b => Inside(b, profile))
                    && profile.Bounds.Height <= h && profile.Bounds.Width <= w);
                Picture("512-profile", profile);
                Activate(profile, "Save profile");
                Wait(0.12);
                Check("edited profile applies only to the selected variant",
                    document.Mix.Variants is [{ Profile: null }, { Profile.Options: { Tags.Artist: "DJ", Cue: true,
                        Additional: SidMixMe.Files.AudioFormats.Mp3, TargetLufs: -16 } }]);
                Activate(versions, "Queue export…");
                Wait(0.15);
                var batch = versions.OwnedWindows.Single(child => child.Title?.StartsWith("Review variant exports", StringComparison.Ordinal) == true);
                Check("batch review is compact and cannot enqueue before checking destinations",
                    Inside(Part<ListBox>(batch, "VariantBatch"), batch) &&
                    Inside(Part<TextBlock>(batch, "VariantSummary"), batch) &&
                    batch.GetVisualDescendants().OfType<Button>().Where(b => b.Content is string).All(b => Inside(b, batch)) &&
                    !batch.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Queue all").IsEnabled);
                Picture("512-batch", batch);
                Activate(batch, "Cancel");
                Wait(0.12);
                if (!_setlist)
                {
                    Activate(versions, "B · Variant");
                    Check("a variant can play before replacing the working copy", WaitFor(() => document.Monitor.IsLooping, 30));
                    Activate(versions, "Stop");
                }
            }
            Activate(versions, "Close");
            Wait(0.1);
            if (w == 960) { document.Undo(); document.Undo(); document.Undo(); document.Undo(); }
            Check("closing the comparison preserves the working mix", before == document.Snapshot);
            document.Select(document.Mix.Clips.First(c => c.Id == clip.Id));
            timeline.Focus();
            Key(PhysicalKey.R, both);
            var recording = Dialog("Record automation");
            CheckPreview513(recording);
            var slider = Part<Slider>(recording, "TakeValue");
            var graph = Part<TakeCurveView>(recording, "TakeGraph");
            var begin = Part<NumericUpDown>(recording, "TakeFrom");
            var end = Part<NumericUpDown>(recording, "TakeTo");
            Check($"punch times, graph and group transformations fit at {w} × {h}",
                Inside(graph, recording) && Inside(begin, recording) && Inside(end, recording) &&
                Inside(Part<Button>(recording, "TakeWiden"), recording) &&
                Inside(Part<CheckBox>(recording, "TakeSmooth"), recording) &&
                Inside(Part<Button>(recording, "TakeKeep"), recording));
            double width = graph.Visible.To - graph.Visible.From;
            begin.Value = (decimal)(graph.Visible.From + width * 0.25);
            end.Value = (decimal)(graph.Visible.From + width * 0.75);
            Check("keyboard-accessible punch selection changes only the private draft",
                Math.Abs(graph.Selection.To - graph.Selection.From - width / 2) < 0.01 && document.Snapshot == before);
            Activate(recording, "All");
            Check("recorder fits the working area and exposes individual SID voices", Inside(slider, recording) &&
                Part<ComboBox>(recording, "TakeLane").ItemCount >= 9);
            if (w != 960) { Activate(recording, "Cancel"); continue; }
            Part<ComboBox>(recording, "TakeMode").SelectedIndex = (int)RecordMode.Write;
            Part<ComboBox>(recording, "TakeLane").SelectedIndex = (int)PatternLane.Filter;
            slider.Value = -40;
            Picture("510-live", recording);
            if (_setlist) { Activate(recording, "Cancel"); continue; }
            Activate(recording, "Record");
            Check("recording monitors a private pass", WaitFor(() => document.Monitor.IsLooping, 30) && before == document.Snapshot);
            Wait(0.2);
            slider.Value = 65;
            Wait(0.2);
            Activate(recording, "Stop");
            Curve rawTake = graph.Draft.Copy();
            Activate(recording, "A · Original");
            Check("original curve can be auditioned before editing", WaitFor(() => document.Monitor.IsLooping, 30));
            Activate(recording, "B · Take");
            var smoothing = Part<CheckBox>(recording, "TakeSmooth");
            var quantise = Part<CheckBox>(recording, "TakeSnap");
            smoothing.IsChecked = quantise.IsChecked = true;
            Wait(0.2);
            Check("B follows smoothing and quantisation before Apply",
                document.Monitor.IsLooping && before == document.Snapshot &&
                graph.Draft.Points.SequenceEqual(graph.Selection.Process(clip, rawTake, true, true).Points));
            Picture("511-take", recording);
            smoothing.IsChecked = quantise.IsChecked = false;
            Activate(recording, "Stop");
            Check("disabling draft processing restores every raw point", graph.Draft.Points.SequenceEqual(rawTake.Points) &&
                WaitFor(() => !document.Monitor.IsLooping, 5));
            if (width > 3)
            {
                begin.Value = (decimal)(graph.Visible.From + width * 0.25);
                end.Value = (decimal)(graph.Visible.From + width * 0.75);
                double centre = (graph.Selection.From + graph.Selection.To) / 2;
                slider.Value = -25;
                Activate(recording, "Record");
                Check("a second pass can punch into the take", WaitFor(() => document.Monitor.IsLooping, 30));
                Wait(0.1);
                Activate(recording, "Stop");
                Check("punch retains both sides of the recorded draft",
                    graph.Draft.At(centre) == -0.25 &&
                    graph.Draft.At(graph.Visible.From) == rawTake.At(graph.Visible.From) &&
                    graph.Draft.At(graph.Visible.To) == rawTake.At(graph.Visible.To) && document.Snapshot == before);
                Activate(recording, "All");
            }
            Activate(recording, "Apply");
            Wait(0.1);
            Check("a live recording becomes an editable filter curve", document.Mix.Clips.First(c => c.Id == clip.Id)
                .FilterCurve.Points.Any(p => Math.Abs(p.Value - 0.65) < 1e-8));
            document.Undo();
            Check("one undo discards the whole live take", document.Snapshot == before);
        }
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.2);
    }
}

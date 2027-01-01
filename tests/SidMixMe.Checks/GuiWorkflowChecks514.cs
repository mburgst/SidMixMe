using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void Search514(MixDocument document, ListBox setlist)
    {
        setlist.SelectedIndex = 0;
        setlist.ContainerFromIndex(0)!.Focus();
        Key(PhysicalKey.F, RawInputModifiers.Control);
        var dialog = Dialog("Find in setlist");
        T Get<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        var results = Get<ListBox>("SetlistResults");
        var query = Get<TextBox>("FindEntry");
        Get<CheckBox>("FindRepeated").IsChecked = true;
        Check("find repeated occurrences of the same SID without modifying the list", WaitFor(() => results.ItemCount >= 2, 20));
        query.Text = "#900";
        Check("subtune is exact", WaitFor(() => results.ItemCount == 0, 3));
        // The two CI fixture filenames deliberately contain identical SID data.
        var first = document.Mix.Setlist[0];
        query.Text = $"#{first.Song} {Path.GetFileName(first.File)}";
        int expected = document.Mix.Setlist.Count(c => c.Song == first.Song && string.Equals(
            Path.GetFileName(c.File), Path.GetFileName(first.File), StringComparison.OrdinalIgnoreCase));
        Check("duplicate, name and subtune filters combine", WaitFor(() => results.ItemCount == expected && Inside(results, dialog), 5));
        results.SelectedIndex = results.ItemCount - 1;
        Picture("514-find", dialog);
        Activate(dialog, "Go to entry");
        Check("reveal the second occurrence by id", WaitFor(() => setlist.SelectedIndex == 2, 4)
            && document.Mix.Setlist.Count == 3);
        if (dialog.IsVisible) dialog.Close();
        int reads = 0;
        var list = Enumerable.Range(0, 1000).Select(i => (i.ToString(), $"folder-{i}/music.sid", 1)).ToArray();
        list[97] = ("97", list[95].Item2, 2);
        var hits = MainWindow.RepeatedEntries(list, path =>
        {
            reads++;
            return path.Contains("folder-95/") || path.Contains("folder-96/") ? "match" : path;
        }, default);
        Check("renamed copies match by content, separate subtunes and identical filenames stay distinct",
            hits.SetEquals(["95", "96"]) && reads == 999);
        Setlists515(document, setlist);
    }

    private static void Navigator514(MixDocument document, Clip sample)
    {
        var nav = Named<MixNavigator>("Navigator");
        var host = document.Mix.Clips.Single(c => c.Id == sample.Sample!.HostId);
        Size size = _window.ClientSize;
        _window.Width = 960;
        _window.Height = 600;
        nav.Switch(NavigatorMode.DJ);
        Wait(0.15);
        var x = (sample.Start + MixPlan.EndOf(sample)) / 2 / AutoMix.Duration(document.Mix.Clips) * nav.Bounds.Width;
        Point On(int lane) => new(x, 1 + (nav.Bounds.Height - 2) * (lane + 0.5) / 3);
        void Pick(int lane)
        {
            Point p = nav.TranslatePoint(On(lane), _window)!.Value;
            _window.MouseMove(p);
            _window.MouseDown(p, MouseButton.Left);
            _window.MouseUp(p, MouseButton.Left);
            Wait(0.1);
        }
        Check("separate hits for the third lane and its host at the same time",
            Inside(nav, _window) && nav.FindDj(On(2))?.Clip == sample && nav.FindDj(On(host.Lane))?.Clip == host);
        Pick(host.Lane);
        Check("DJ overview selects the underlying tune", document.Selected == host);
        Pick(2);
        Check("DJ overview selects the exact third-lane insertion", document.Selected == sample);
        Picture("514-navigator");
        nav.Switch(NavigatorMode.Timeline);
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.1);
    }

    private static void Controls514()
    {
        using var doc = new MixDocument(new Settings());
        var mix = new Mix();
        string file = Path.Combine(_folder, "controls-514.sid");
        File.WriteAllBytes(file, MixChecks.Tune(beat: true));
        for (int i = 0; i < 1000; i++)
            mix.Clips.Add(new Clip { File = file, Song = 1, Length = 6, Start = 6 * i, Out = 6, Bpm = 120,
                Tracks = [new(), new(), new(), new()] });
        mix.StoreVariant("A");
        mix.StoreVariant("B");
        // Attach the project first. Otherwise a settle tick on the empty
        // document may evict the freshly rendered audio before OpenLoaded.
        doc.OpenLoaded(mix, Path.Combine(_folder, "history-test.sidmix"));
        var audio = doc.Stems.FinalSounds([mix.Clips[0]], null, default);
        bool ready = WaitFor(() => audio.IsCompleted, 60) && audio.IsCompletedSuccessfully &&
            audio.Result[0] is { IsFinal: true, Sound: not null };
        Check("rendered audio for the control benchmark", ready);
        if (!ready) return;
        doc.Touch();
        string initial = doc.Snapshot;
        Clip clip = doc.Mix.Clips[15];
        var variant = doc.Mix.Variants![0];
        var originalPlan = doc.Player.Plan;
        Check("all 1000 clips are in the audible plan", originalPlan.Clips.Length == 1000);
        if (originalPlan.Clips.Length != 1000) return;
        var edits = new List<double>();
        var moves = new List<double>();
        for (int i = 0; i < 45; i++)
        {
            long start = Stopwatch.GetTimestamp();
            doc.EditControl(clip, () =>
            {
                clip.Gain = 0.3;
                clip.FilterCurve.Add(3, -0.5);
                clip.Tracks[0].Volume.Add(2, 0.2);
            }, "Controls");
            edits.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            start = Stopwatch.GetTimestamp();
            doc.Undo();
            moves.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        double P95(List<double> samples) => samples.Skip(5).Order().ElementAt(37);
        Console.WriteLine($"History 1000 clips 2 variants edit p95 {P95(edits):F2} ms undo p95 {P95(moves):F2} ms");
        Check("single control edits preserve variant identity and undo to a byte-identical saved project",
            !doc.IsModified && doc.Mix.Variants![0] == variant && doc.Mix.Clips[15] == clip &&
            doc.Snapshot == initial && doc.Mix.ToJson() == initial && doc.History.Bytes < 16000);
        doc.Redo();
        var changedPlan = doc.Player.Plan;
        Check("a control redo shares unchanged audio and leaves the previous plan immutable",
            changedPlan.Clips.Length == 1000 && changedPlan.Clips[15].Clip.Gain == 0.3 && originalPlan.Clips[15].Clip.Gain != 0.3 &&
            ReferenceEquals(originalPlan.Index, changedPlan.Index) &&
            ReferenceEquals(originalPlan.Clips[14], changedPlan.Clips[14]) &&
            !ReferenceEquals(originalPlan.Clips[15], changedPlan.Clips[15]));
        Check("control redo restores both curves and gain", doc.IsModified && clip.FilterCurve.At(3) == -0.5 &&
            clip.Tracks[0].Volume.At(2) == 0.2 && clip.Gain == 0.3);
        doc.BeginControl(clip, "Cancel fader");
        clip.Gain = 0.5;
        doc.Cancel();
        Check("control drag can be cancelled", clip.Gain == 0.3 && doc.History.Past == 1);
        doc.Edit(() => doc.Mix.Clips.RemoveAt(0));
        doc.BeginControl(null, "Master volume");
        doc.Mix.Gain = 0.75;
        doc.End();
        string last = doc.Snapshot;
        doc.JumpHistory(-3);
        Check("mixed history crosses project snapshots in either direction", doc.Snapshot == initial && !doc.IsModified);
        doc.JumpHistory(3);
        Check("jump restores a master edit after structural changes", doc.Mix.ToJson() == last && doc.IsModified);
        var selected = doc.Mix.Clips[0];
        doc.EditControl(selected, () => selected.Solo = true, "Solo");
        Check("solo rebuilds the active set", doc.Player.Plan.Clips is [var only] && only.Clip.Id == selected.Id);
        doc.Undo();
        Check("undo solo restores all audible clips", doc.Player.Plan.Clips.Length == 999);
        DjControls515(doc, file);
    }

    private static void DjControls515(MixDocument doc, string file)
    {
        // Fifty paths for the same synthetic tune share one rendered source.
        string[] paths = [.. Enumerable.Range(0, 50).Select(i => Path.Combine(_folder, $"dj-{i}.sid"))];
        foreach (string path in paths) File.Copy(file, path, true);
        // The previous undo left 999 decks. Restore the full scale before
        // adding 200 samples, including adjacent samples on the same host.
        List<Clip> clips = [.. doc.Mix.Clips];
        var last = Mix.NewEntry(clips[^1]);
        last.Start = MixPlan.EndOf(clips[^1]);
        clips.Add(last);
        int decks = clips.Count;
        for (int i = 0; i < clips.Count; i++) clips[i].File = paths[i % paths.Length];
        for (int i = 0; i < 200; i++)
        {
            Clip host = clips[i / 2];
            var insert = host.Copy();
            double at = i % 2 == 0 ? 1 : 3;
            insert.Id = Guid.NewGuid().ToString("N");
            insert.Lane = 2;
            insert.Start = host.Start + at;
            insert.Out = 1;
            insert.Sample = new DjSample(host.Id, 1, at, at + 1);
            insert.Volume.Add(0.1, 0.1);
            insert.Volume.Add(0.9, 0.9);
            clips.Add(insert);
        }
        doc.Mix.Clips = clips;
        doc.Touch();
        long through = Stopwatch.GetTimestamp();
        var settled = MixPlan.FromSounds(doc.Mix, doc.Stems.Prepare(clips, preview: false, keep: true));
        double settle = Stopwatch.GetElapsedTime(through).TotalMilliseconds;
        Check("one source lookup per path across retention and final playback plan",
            doc.Stems.LastSourceChecks == paths.Length && settled.Clips.Length == 1200);
        if (settled.Clips.Length != 1200) return;
        var timeline = new TimelineView { Document = doc };
        var viewport = new Size(960, 400);
        timeline.Measure(viewport);
        timeline.Arrange(new Rect(viewport));
        List<double> timings = [], voiceTimings = [];
        timeline.SetMode(EditMode.Volume);
        bool found = true;
        for (int i = 0; i < 80; i++)
        {
            int index = (i * 197) % decks;
            long started = Stopwatch.GetTimestamp();
            timeline.OffsetX = clips[index].Start;
            found &= timeline.ClipAt(new Point(42, TimelineView.RulerHeight + 10)) == clips[index];
            found &= timeline.ClipAt(new Point(43, TimelineView.RulerHeight + 12)) == clips[index];
            if (i >= 10) timings.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            long voiceStart = Stopwatch.GetTimestamp();
            timeline.ChooseVoice(clips[index], 1);
            if (i >= 10) voiceTimings.Add(Stopwatch.GetElapsedTime(voiceStart).TotalMilliseconds);
        }
        double hover = timings.Order().ElementAt(66);
        double voice = voiceTimings.Order().ElementAt(66);
        Check($"timeline 1000 decks plus 200 samples scroll and hit-test p95 {hover:F2} ms · voice command p95 {voice:F2} ms",
            decks == 1000 && found && hover < 50 && voice < 50);
        timeline.Document = null;
        var sample = clips[decks];
        string initial = doc.Snapshot;
        List<double> edits = [], undo = [];
        for (int i = 0; i < 45; i++)
        {
            long start = Stopwatch.GetTimestamp();
            doc.EditControl(sample, () => sample.Gain = 0.55, "Sample level");
            edits.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            start = Stopwatch.GetTimestamp();
            doc.Undo();
            undo.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        double P95(List<double> data) => data.Skip(5).Order().ElementAt(37);
        Console.WriteLine($"DJ history 1000 decks plus 200 samples 2 variants edit p95 {P95(edits):F2} ms undo p95 {P95(undo):F2} ms settle {settle:F1} ms sources {doc.Stems.LastSourceChecks}");
        Check("sample edit undo preserves the saved curves", initial == doc.Mix.ToJson());
        doc.Redo();
        var adjusted = doc.Player.Plan;
        var full = MixPlan.Create(doc.Mix, doc.Stems, preview: true);
        bool identical = true;
        float[] a = new float[1024], b = new float[1024];
        var left = new MixRenderer(Player.SampleRate);
        var right = new MixRenderer(Player.SampleRate);
        for (long at = (long)(clips[0].Start * Player.SampleRate); at < (clips[0].Start + 5) * Player.SampleRate; at += 512)
        {
            left.Render(adjusted, at, a);
            right.Render(full, at, b);
            identical &= a.AsSpan().SequenceEqual(b);
        }
        Check("incremental ducking and its sibling are PCM-identical to a full plan", identical &&
            adjusted.Clips[0].Tracks[0].Settings.Volume.Points.Any(p => Math.Abs(p.At - 1.1) < 1e-6));

    }
}

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Mixing;
using SidMixMe.Sid;
using Avalonia.Media.Imaging;

/// <summary>Works the real window with mouse and keys, without a screen, and saves pictures of it.</summary>
internal static class GuiChecks
{
    private static int _failures;
    private static string _folder = "";
    private static MainWindow _window = null!;

    public static int Run(string[] args)
    {
        _folder = args[0];
        Directory.CreateDirectory(_folder);
        Environment.SetEnvironmentVariable(AppFolders.OverrideVariable, Path.Combine(_folder, "data"));
        Settings settings = Settings.Load();
        if (args.Length < 3)
        {
            // Without real tunes, on a build server: two made here, found in a folder of one's own.
            string own = Path.Combine(_folder, "tunes");
            Directory.CreateDirectory(own);
            args = [_folder, Path.Combine(own, "First_Beat.sid"), Path.Combine(own, "Second_Beat.sid")];
            foreach (string file in args[1..])
                File.WriteAllBytes(file, MixChecks.Tune(beat: true));
            (settings.HvscFolder, settings.Folders) = (null, [own]);
            settings.Save();
        }
        // The collection is the one the first tune is from.
        string tune = Path.GetFullPath(args[1]);
        int music = tune.IndexOf($"{Path.DirectorySeparatorChar}MUSICIANS", StringComparison.Ordinal);
        if (music > 0)
        {
            settings.HvscFolder = tune[..music];
            settings.Save();
        }
        AppBuilder.Configure<GuiApp>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        _window = new MainWindow { Width = 1360, Height = 860 };
        _window.Show();
        try { if (_set) Set(args[1..]); else if (_shots) Shots(args[1..]); else Steps(args[1], args[2]); }
        finally { typeof(MainWindow).GetField("_closing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(_window, true); _window.Close(); }
        Console.WriteLine(_failures == 0 ? "All checks passed." : $"{_failures} failed.");
        return _failures == 0 ? 0 : 1;
    }

    private static bool _shots, _set;

    /// <summary>A whole mix of real tunes at their full length, from the search to the export, with times.</summary>
    public static int WholeSet(string[] args)
    {
        _set = true;
        return Run(args);
    }

    private static void Set(string[] tunes)
    {
        TimelineView timeline = Named<TimelineView>("Timeline");
        MixDocument document = timeline.Document!;
        TextBox search = Named<TextBox>("SearchBox");
        ListBox list = Named<ListBox>("TuneList");
        var all = Stopwatch.StartNew();
        // The longest time the window did not answer, for each step.
        double longest = 0;
        var pulse = Stopwatch.StartNew();
        var beat = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        beat.Tick += (_, _) => { longest = Math.Max(longest, pulse.Elapsed.TotalMilliseconds); pulse.Restart(); };
        beat.Start();
        void Step(string what)
        {
            Console.WriteLine($"{all.Elapsed.TotalSeconds,7:F1} s  {what}; window held up {longest:F0} ms at most");
            longest = 0;
        }
        Wait(2);
        Step("window open");
        Named<Button>("AddButton").Focus();
        foreach (string tune in tunes)
        {
            string name = Path.GetFileNameWithoutExtension(tune);
            search.Text = name.Replace('_', ' ');
            int Row() => list.Items.OfType<TuneItem>().ToList().FindIndex(i => string.Equals(Path.GetFullPath(i.File), Path.GetFullPath(tune), StringComparison.OrdinalIgnoreCase));
            if (!WaitFor(() => Row() >= 0, 60))
            {
                Check($"search finds {name}", false);
                continue;
            }
            int before = document.Mix.Clips.Count;
            Step("found");
            list.SelectedIndex = Row();
            var press = Stopwatch.StartNew();
            Press("AddButton");
            Console.WriteLine($"           Add itself {press.ElapsedMilliseconds} ms");
            Check($"added {name}", WaitFor(() => document.Mix.Clips.Count == before + 1, 5));
            Step($"{name}, {document.Mix.Clips[^1].Length:F0} s, {document.Mix.Clips[^1].Tracks.Count / Clip.TracksPerChip} chips");
        }
        if (tunes.Length < 4) return;
        List<Clip> clips = document.Mix.Clips;
        WaitFor(() => clips.All(c => c.Bpm is not null || !document.IsAnalysing(c)), 900);
        Step("tempo and key: " + string.Join(", ", clips.Select(c => $"{c.Bpm:F1} {c.Key}")));
        WaitFor(() => clips.All(c => document.Stems.Peek(c).Sound is { IsLive: false } || document.Stems.Peek(c).Error is not null), 3600);
        Step($"originals rendered, {clips.Sum(c => c.Length):F0} s of music");
        Press("BlendAllButton");
        Wait(1);
        Step(Named<TextBlock>("StatusText").Text!);
        timeline.ZoomToFit();
        Picture("set-1-blended");

        // Playing over every transition, first the previews while all is being rendered anew.
        void Listen(string how, int load)
        {
            using var stop = new CancellationTokenSource();
            Thread[] busy = [.. Enumerable.Range(0, load).Select(_ => new Thread(() => { double x = 1; while (!stop.IsCancellationRequested) x = Math.Sqrt(x + 1); }) { IsBackground = true })];
            foreach (Thread thread in busy) thread.Start();
            int dry = 0, reopened = document.Player.Reopened;
            double late = 0;
            foreach (Clip clip in clips.Skip(1))
            {
                double from = clip.Start + 2;
                int was = document.Player.Underruns;
                document.Player.Play(from);
                WaitFor(() => document.Player.IsPlaying && document.Player.Position > from + 0.01, 5);
                (double at, var clock) = (document.Player.Position, Stopwatch.StartNew());
                Wait(6);
                late = Math.Max(late, Math.Abs(clock.Elapsed.TotalSeconds - (document.Player.Position - at)));
                dry += Math.Max(0, document.Player.Underruns - was);
                document.Player.Stop();
                WaitFor(() => !document.Player.IsPlaying, 3);
            }
            stop.Cancel();
            foreach (Thread thread in busy) thread.Join();
            Check($"{how}: {dry} underruns, device opened again {document.Player.Reopened - reopened} times, off by {late * 1000:F0} ms at most", dry == 0 && late < 0.3);
            Step("listened");
        }
        Listen("playing while rendering", 0);
        WaitFor(() => clips.All(c => document.Stems.Get(c).IsFinal), 7200);
        Step("final renderings");
        foreach (Clip clip in clips)
            if (document.Stems.Get(clip).Error is { } error) Check($"{clip.Title}: {error}", false);
        Listen("playing on a quiet machine", 0);
        Listen($"playing with {Environment.ProcessorCount * 2} busy threads", Environment.ProcessorCount * 2);

        // Work on it: moving, cutting, undoing.
        for (int i = 0; i < 20; i++)
        {
            document.Edit(() => clips[i % clips.Count].Start += 0.01);
            Wait(0.05);
        }
        for (int i = 0; i < 20; i++) { Key(PhysicalKey.Z, RawInputModifiers.Control); Wait(0.02); }
        Step("20 edits and undos");
        clips = document.Mix.Clips;
        string saved = Path.Combine(_folder, "set.sidmix");
        Check("saved and opened", document.Save(saved) && document.Open(saved) && document.Mix.Clips.Count == clips.Count);
        WaitFor(() => document.Mix.Clips.All(c => document.Stems.Get(c).IsFinal), 600);
        Step("opened, everything there");
        foreach (string kind in new[] { "wav", "flac", "mp3" })
        {
            string path = Path.Combine(_folder, "set." + kind);
            Task export = MixExport.ToFile(Mix.FromJson(document.Mix.ToJson()), document.Stems, path, null, default);
            Check(kind, WaitFor(() => export.IsCompleted, 1800) && export.IsCompletedSuccessfully);
            Step($"{kind} of {document.Player.Plan.Length:F0} s, {new FileInfo(path).Length / 1e6:F1} MB");
        }
        Console.WriteLine($"memory {Process.GetCurrentProcess().PeakWorkingSet64 / 1e6:F0} MB at most, cache {new DirectoryInfo(AppFolders.Cache).GetFiles().Sum(f => f.Length) / 1e6:F0} MB");
        beat.Stop();
    }

    private static void Press(string button) => Named<Button>(button).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    /// <summary>The pictures for the README: a small mix of up to three tunes, drawn at twice the size.</summary>
    public static int TakeShots(string[] args)
    {
        _shots = true;
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        return Run(args);
    }

    private static void Shots(string[] tunes)
    {
        _window.SetRenderScaling(2);
        TimelineView timeline = Named<TimelineView>("Timeline");
        MixDocument document = timeline.Document!;
        foreach (string tune in tunes)
            document.Add(tune);
        document.Edit(() =>
        {
            foreach (Clip clip in document.Mix.Clips) clip.Length = clip.Out = 75;
        });
        List<Clip> clips = document.Mix.Clips;
        WaitFor(() => clips.All(c => document.Stems.Peek(c).Sound is { IsLive: false } && !document.IsAnalysing(c)), 600);
        // Each comes in while the one before goes out, and takes its bass at half time.
        for (int i = 1; i < clips.Count; i++)
        {
            clips[i].Start = MixPlan.EndOf(clips[i - 1]) - 18;
            clips[i].Lane = i;
        }
        document.BlendAll();
        document.Edit(() =>
        {
            for (int i = 0; i < clips.Count; i++)
            {
                Clip c = clips[i];
                c.FilterCurve.Add(0, i == 0 ? 0 : 0.7);
                c.FilterCurve.Add(12, 0);
                c.FilterCurve.Add(58, 0);
                c.FilterCurve.Add(75, i == clips.Count - 1 ? 0 : -0.8);
            }
            double beat = 60 / clips[0].Bpm!.Value, from = clips[0].FirstBeat + 32 * beat;
            clips[0].Tracks[2].Loop = new VoiceLoop(from, from + 8 * beat, from + 40 * beat);
        });
        WaitFor(() => clips.All(c => document.Stems.Get(c).IsFinal), 600);
        // The titles are read in the background, which takes minutes the first time.
        Named<TextBox>("SearchBox").Text = "author:hubbard";
        WaitFor(() => !(Named<TextBlock>("SearchStatus").Text ?? "names only").Contains("names only"), 1800);
        document.Select(clips[0]);
        Key(PhysicalKey.Digit2);
        timeline.ZoomToFit();
        WaitFor(() => false, 1);
        Picture("timeline");
        document.Select(clips[1]);
        Key(PhysicalKey.Digit8);
        Picture("filter");
        document.Select(clips[0]);
        Key(PhysicalKey.Digit4);
        for (int i = 0; i < 3; i++) timeline.Zoom(1.5, At(timeline, clips[0], 0.15, 0).X);
        Picture("loop");
        Named<TextBox>("SearchBox").Text = "author:galway 1985-1987";
        WaitFor(() => false, 4);
        WaitFor(() => Named<ListBox>("TuneList").Items.OfType<TuneItem>().Take(9).All(i => i.Facts.Length > 0), 400);
        Named<ListBox>("TuneList").SelectedIndex = 1;
        Picture("search");
    }

    private static T Named<T>(string name) where T : Control => _window.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static void Steps(string first, string second)
    {
        TimelineView timeline = Named<TimelineView>("Timeline");
        MixDocument document = timeline.Document!;
        Picture("1-empty");
        timeline.Document!.Add(first);
        document.Add(second);
        // A minute of each is enough here.
        document.Edit(() =>
        {
            foreach (Clip clip in document.Mix.Clips)
                clip.Length = clip.Out = 60;
            document.Mix.Clips[1].Start = 50;
        });
        timeline.ZoomToFit();
        Clip a = document.Mix.Clips[0], b = document.Mix.Clips[1];
        Check($"the second tune overlaps the first (at {b.Start:F1} s, first ends {MixPlan.EndOf(a):F1} s)", b.Lane == 1 && b.Start < MixPlan.EndOf(a));
        Wait(0.5);
        Picture("2-rendering");
        var clock = Stopwatch.StartNew();
        short[][] early4 = [];
        double earlyRate = 0;
        if (document.Stems.Peek(a).Sound is not { IsLive: false })
        {
            bool early = WaitFor(() => document.Stems.Peek(a).Sound is { IsLive: true } live && live.Track(0).Length > 2 * 44100, 240);
            Check($"playable after {clock.Elapsed.TotalSeconds:F1} s, while it is rendered", early);
            Key(PhysicalKey.Space);
            Wait(1.5);
            Check($"plays meanwhile, at {document.Player.Position:F2} s, peak {Named<ProgressBar>("PeakBar").Value:F2}", document.Player.IsPlaying && Named<ProgressBar>("PeakBar").Value > 0.005);
            Key(PhysicalKey.Space);
            Picture("2b-growing");
            StemSet growing = document.Stems.Peek(a).Sound!;
            early4 = [.. Enumerable.Range(0, 4).Select(t => growing.Track(t).ToArray())];
            earlyRate = growing.SamplesPerSecond;
        }
        bool rendered = WaitFor(() => document.Stems.Peek(a).Sound is { IsLive: false } && document.Stems.Peek(b).Sound is { IsLive: false }, 300);
        Check($"both rendered after {clock.Elapsed.TotalSeconds:F0} s ({a.Length + b.Length:F0} s of music)", rendered);
        if (rendered && early4.Length > 0)
        {
            StemSet final = document.Stems.Peek(a).Sound!;
            Check($"what played early ({early4[0].Length} samples) equals the final tracks",
                Enumerable.Range(0, 4).All(t => final.Track(t).StartsWith(early4[t])));
            Check($"rate {earlyRate:F2}, finally {final.SamplesPerSecond:F2}", Math.Abs(earlyRate - final.SamplesPerSecond) < 1.5);
        }
        WaitFor(() => !document.IsAnalysing(document.Mix.Clips[0]) && !document.IsAnalysing(document.Mix.Clips[1]), 120);
        Check($"beat and key: {a.Bpm:F2} {a.Key}, {b.Bpm:F2} {b.Key}", a.Bpm is not null && b.Bpm is not null);
        Picture("3-two-tunes");

        // Placing: drag the second tune by its title.
        double start = b.Start;
        Point title = At(timeline, b, 0.5, 9);
        Drag(timeline, title, title + new Point(-60, 0), RawInputModifiers.Shift);
        Check($"dragged from {start:F2} to {b.Start:F2} s", Math.Abs(b.Start - (start - 60 / timeline.Scale)) < 0.2);
        Key(PhysicalKey.Z, RawInputModifiers.Control);
        b = document.Mix.Clips[1];
        a = document.Mix.Clips[0];
        Check("undo puts it back", b.Start == start);
        Key(PhysicalKey.Y, RawInputModifiers.Control);
        (a, b) = (document.Mix.Clips[0], document.Mix.Clips[1]);
        Check("redo moves it again", b.Start != start);

        // Trimming: both ends of the second tune, then back.
        double was = b.Start, wasEnd = MixPlan.EndOf(b), dragged = 80 / timeline.Scale;
        Drag(timeline, At(timeline, b, 1, 9) - new Point(2, 0), At(timeline, b, 1, 9) - new Point(82, 0), RawInputModifiers.Shift);
        Check($"right end trimmed by {wasEnd - MixPlan.EndOf(b):F2} s, start stays", Math.Abs(wasEnd - MixPlan.EndOf(b) - dragged) < 0.5 && b.Start == was);
        double shorter = MixPlan.EndOf(b);
        Drag(timeline, At(timeline, b, 0, 9) + new Point(2, 0), At(timeline, b, 0, 9) + new Point(82, 0), RawInputModifiers.Shift);
        Check($"left end trimmed by {b.Start - was:F2} s, the rest keeps its place",
            Math.Abs(b.Start - was - dragged) < 0.5 && Math.Abs(b.In - (b.Start - was)) < 0.01 && Math.Abs(MixPlan.EndOf(b) - shorter) < 0.01);
        Drag(timeline, At(timeline, b, 1, 9) - new Point(2, 0), At(timeline, b, 1, 9) - new Point(42, 0));
        double onBeat = (b.Out - b.FirstBeat) * b.Bpm!.Value / 60;
        Check($"without Shift the end falls on a beat ({onBeat:F3})", Math.Abs(onBeat - Math.Round(onBeat)) < 0.01);
        for (int i = 0; i < 3; i++) Key(PhysicalKey.Z, RawInputModifiers.Control);
        (a, b) = (document.Mix.Clips[0], document.Mix.Clips[1]);
        Check("trims undone", b.In == 0 && b.Start == was && Math.Abs(MixPlan.EndOf(b) - wasEnd) < 1e-6);

        // Mute and solo in the strips: three strips below a header of 52.
        Click(timeline, new Point(At(timeline, a, 0, 0).X + 13, At(timeline, a, 0, 52 + 14).Y));
        Check("M mutes voice 1", a.Tracks[0].Mute && !a.Tracks[1].Mute);
        Click(timeline, new Point(At(timeline, a, 0, 0).X + 32, At(timeline, a, 0, 52 + 28 + 14).Y));
        Check("S solos voice 2", a.Tracks[1].Solo);
        Picture("4-mute-solo");
        Key(PhysicalKey.Z, RawInputModifiers.Control);
        Key(PhysicalKey.Z, RawInputModifiers.Control);
        (a, b) = (document.Mix.Clips[0], document.Mix.Clips[1]);
        Check("both undone", !a.Tracks[0].Mute && !a.Tracks[1].Solo);

        // A fade out on the header.
        Key(PhysicalKey.Digit2);
        Click(timeline, At(timeline, a, 0.7, 19));
        Drag(timeline, At(timeline, a, 0.95, 24), At(timeline, a, 0.95, 49));
        Check($"volume curve with {a.Volume.Points.Count} points, {a.Volume.At(a.Length * 0.95):F2} near the end", a.Volume.Points.Count == 4 && a.Volume.At(a.Length * 0.95) < 0.1);
        Click(timeline, At(timeline, a, 0.5, 52 + 28 + 14));
        Check("a voice has its own curve", a.Tracks[1].Volume.Points.Count == 3);
        Picture("5-volume");

        // Tempo: the end of the first tune gets faster.
        Key(PhysicalKey.Digit3);
        double end = MixPlan.EndOf(a);
        Drag(timeline, At(timeline, a, 0.8, 35), At(timeline, a, 0.8, 28));
        Check($"tempo curve: ends at {MixPlan.EndOf(a):F1} instead of {end:F1} s", a.Tempo.Points.Count == 3 && MixPlan.EndOf(a) < end - 0.5);
        Check("the preview plays meanwhile", !document.Stems.Peek(a).IsExact && document.Player.Plan.Length > 0);
        Picture("6-tempo");

        // A loop on voice 3 of the second tune and one for the whole of it.
        Key(PhysicalKey.Digit4);
        for (int i = 0; i < 4; i++) timeline.Zoom(1.5, At(timeline, b, 0.3, 0).X);
        timeline.OffsetX = b.Start - 2;
        Drag(timeline, OnClip(timeline, b, 10, 52 + 56 + 14), OnClip(timeline, b, 14, 52 + 56 + 14));
        VoiceLoop? voice = b.Tracks[2].Loop;
        double beat = 60 / b.Bpm!.Value;
        Check($"voice loop {voice?.From:F2} to {voice?.To:F2}, {(voice?.To - voice?.From) / beat:F2} beats, until {voice?.Until:F1}",
            voice is not null && Math.Abs((voice.To - voice.From) / beat - Math.Round((voice.To - voice.From) / beat)) < 0.01 && voice.Until == b.Out);
        double length = b.Out;
        Drag(timeline, OnClip(timeline, b, 4, 35), OnClip(timeline, b, 8, 35));
        TuneLoop? whole = b.Loop;
        Check($"tune loop {whole?.From:F2} to {whole?.To:F2} × {whole?.Times}; the clip grows by {b.Out - length:F2} s", whole is { Times: 2 } && Math.Abs(b.Out - length - (whole.To - whole.From)) < 1e-6);
        Picture("7-loops");
        Click(timeline, OnClip(timeline, b, 5, 35), MouseButton.Right);
        Check("right-click removes it", b.Loop is null && Math.Abs(b.Out - length) < 1e-6);

        // Effects: a filter sweep on the header, and the bass of the second tune taken out.
        Key(PhysicalKey.Digit8);
        timeline.ZoomToFit();
        Drag(timeline, At(timeline, a, 0.6, 35), At(timeline, a, 0.6, 48));
        Check($"filter curve, {a.FilterCurve.At(a.Length * 0.6, 0):F2} at its point, open at the end",
            a.FilterCurve.Points.Count == 3 && a.FilterCurve.Points[1].Value < -0.8 && a.FilterCurve.Points[2].Value == 0 && a.UsesFilter && !a.UsesEqualiser);
        Picture("7b-filter");
        Named<RadioButton>("BassCurve").IsChecked = true;
        Check("the button beside the slider chooses the curve", timeline.Mode == EditMode.Bass && Named<RadioButton>("EffectMode").IsChecked == true);
        Drag(timeline, At(timeline, b, 0.5, 35), At(timeline, b, 0.5, 51));
        Check($"bass out in the middle of the second tune ({b.Bass.At(b.Bass.Curve.Points[1].At):F2})", b.Bass.Curve.Points.Count == 3 && b.Bass.Curve.Points[1].Value == 0 && b.UsesEqualiser);
        Named<ScrollViewer>("Inspector").Offset = new Vector(0, 60);
        Picture("7c-bass");
        Click(timeline, At(timeline, b, 0.5, 51), MouseButton.Right);
        Check("right-click removes the point", b.Bass.Curve.IsEmpty && !b.UsesEqualiser);
        Key(PhysicalKey.Digit1);
        Check("back to moving", Named<RadioButton>("MoveMode").IsChecked == true && Named<RadioButton>("BassCurve").IsChecked != true && timeline.Mode == EditMode.Move);

        document.MatchLeader(b);
        double heard = b.Bpm!.Value * b.Speed;
        Check($"matched tempo {heard:F2} BPM", b.Speed is > 0.7 and < 1.42);
        Picture("8-matched");

        // Passing from tune to tune: by key, heard from shortly before, with cues, bars and taps.
        document.Select(b);
        timeline.Focus();
        Key(PhysicalKey.X);
        Console.WriteLine($"      {Named<TextBlock>("StatusText").Text}");
        Check($"X blends the second tune in, {b.FadeIn?.To - b.FadeIn?.From:F1} s of it", b.FadeIn is not null && a.FadeOut is not null && b.Volume.At(b.FadeIn.From) == 0 && Math.Abs(MixPlan.EndOf(a) - MixDocument.PlaceOf(b, b.FadeIn.To)) < 0.001);
        Named<ScrollViewer>("Inspector").Offset = new Vector(0, 0);
        Picture("8b-blended");
        Key(PhysicalKey.K);
        Check($"K makes the keys fit: {MusicKey.OfClip(a)} and {MusicKey.OfClip(b)}, {b.Semitones:F2} semitones", MusicKey.Fits(MusicKey.OfClip(a), MusicKey.OfClip(b)));
        double spot = b.Start + 12;
        Click(timeline, new Point(timeline.ToX(spot), 10));
        document.Select(b);
        timeline.Focus();
        Key(PhysicalKey.C);
        double cue = b.Cues.Count == 1 ? MixDocument.PlaceOf(b, b.Cues[0]) : 0;
        Check($"C sets a cue on the beat nearest to {spot:F2} s, at {cue:F2}", Math.Abs(cue - spot) < 0.4);
        Key(PhysicalKey.Home);
        Key(PhysicalKey.Period);
        Wait(0.1);
        Key(PhysicalKey.B);
        double number = (b.ToTune(b.Cues[0]) - b.FirstBeat) * b.Bpm!.Value / 60;
        Check($"full stop goes to the cue, B begins a bar there (beat {number:F3})", Math.Abs(number) < 0.001);
        Picture("8c-cue");
        double stood = b.Start;
        Key(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Check($"Alt and an arrow move it by {(b.Start - stood) * 1000:F1} ms", Math.Abs(b.Start - stood - 0.005) < 1e-9);
        Key(PhysicalKey.P);
        Check("P plays from 4 s before it comes in", WaitFor(() => document.Player.IsPlaying, 5) && Math.Abs(document.Player.Position - (MixDocument.PlaceOf(b, b.FadeIn!.From) - 4)) < 1);
        Key(PhysicalKey.Space);
        WaitFor(() => !document.Player.IsPlaying, 3);
        var hand = new Random(3);
        (double Bpm, double FirstBeat)? tapped = MixDocument.FromTaps([.. new[] { 0, 1, 2, 3, 5, 6, 7, 8, 9, 10, 11, 12 }.Select(n => 7.3 + n * 0.48 + (hand.NextDouble() - 0.5) * 0.04)]);
        Check($"twelve uneven taps, one beat left out: {tapped?.Bpm:F2} BPM for 125", tapped is { } t && Math.Abs(t.Bpm - 125) < 0.7 && Math.Abs(t.FirstBeat - 7.3) < 0.02);
        Check("three taps are too few", MixDocument.FromTaps([1, 2, 3]) is null);

        // Playing, on whatever device this computer has.
        Key(PhysicalKey.Digit1);
        Click(timeline, new Point(300, 10));
        double from = timeline.ToSeconds(300);
        Key(PhysicalKey.Space);
        bool plays = WaitFor(() => document.Player.IsPlaying, 5);
        clock.Restart();
        // From the bar on the screen: the window takes the player's level for itself.
        double heardPeak = 0;
        for (int i = 0; i < 6; i++)
        {
            WaitFor(() => { heardPeak = Math.Max(heardPeak, Named<ProgressBar>("PeakBar").Value); return false; }, 0.5);
            Console.WriteLine($"      after {clock.Elapsed.TotalSeconds:F2} s at {document.Player.Position - from:F2}, underruns {document.Player.Underruns}");
        }
        double moved = document.Player.Position - from;
        Check($"playing: {moved:F2} s in {clock.Elapsed.TotalSeconds:F2} s, peak {heardPeak:F2}", plays && heardPeak > 0.01 && clock.Elapsed.TotalSeconds - moved is > -0.1 and < 1);
        Key(PhysicalKey.Space);
        Check("space stops", WaitFor(() => !document.Player.IsPlaying, 3));

        // Search, on what is there already.
        TextBox search = Named<TextBox>("SearchBox");
        string name = Path.GetFileNameWithoutExtension(first);
        search.Text = name.Replace('_', ' ');
        ListBox list = Named<ListBox>("TuneList");
        Check($"search finds {name}", WaitFor(() => list.Items.OfType<TuneItem>().Any(t => t.File.EndsWith(name + ".sid")), 20));
        Console.WriteLine($"      {Named<TextBlock>("SearchStatus").Text}");
        // The rows are made anew while the index grows, so the row is looked up each time.
        TuneItem? Known() => list.Items.OfType<TuneItem>().FirstOrDefault(i => string.Equals(Path.GetFullPath(i.File), Path.GetFullPath(a.File), StringComparison.OrdinalIgnoreCase));
        var waited = System.Diagnostics.Stopwatch.StartNew();
        bool shown = WaitFor(() => Known()?.Facts.Length > 0, 400);
        Console.WriteLine($"      {list.Items.OfType<TuneItem>().Count(i => i.Facts.Length > 0)} tunes known after {waited.Elapsed.TotalSeconds:F0} s");
        Check($"tempo and key beside it: {Known()?.Facts}", shown && Known()!.Facts.StartsWith($"{a.Bpm:F0} BPM"));
        Named<CheckBox>("FittingBox").IsChecked = true;
        WaitFor(() => false, 1);
        TuneItem[] sorted = [.. list.Items.OfType<TuneItem>()];
        Check($"fitting first: {sorted.Count(i => i.Fits)} of {sorted.Length} fit", sorted.Zip(sorted.Skip(1)).All(p => p.First.Rank <= p.Second.Rank));
        Picture("9-search");
        Named<CheckBox>("FittingBox").IsChecked = false;
        WaitFor(() => false, 0.5);

        // Listening to a tune of the list, and adding it.
        list.SelectedIndex = 0;
        WaitFor(() => Named<ProgressBar>("PeakBar").Value < 0.005, 3);
        Named<Button>("ListenButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check("Listen plays the marked tune", WaitFor(() => document.Player.IsAuditioning, 5));
        double loudest = 0;
        WaitFor(() => (loudest = Math.Max(loudest, Named<ProgressBar>("PeakBar").Value)) > 0.01, 4);
        Check($"and it can be heard, peak {loudest:F2}", loudest > 0.01);
        Named<Button>("ListenButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check("again stops it", WaitFor(() => !document.Player.IsAuditioning, 3));

        string wav = Path.Combine(_folder, "check.wav");
        clock.Restart();
        var flacType = new Avalonia.Platform.Storage.FilePickerFileType("FLAC, lossless and smaller");
        Check("the chosen format gives the ending, a typed one wins",
            MainWindow.ExportPath("my.mix", flacType) == "my.mix.flac" && MainWindow.ExportPath("a.MP3", flacType) == "a.MP3" && MainWindow.ExportPath("a", null) == "a.wav");
        Task export = MixExport.ToFile(Mix.FromJson(document.Mix.ToJson()), document.Stems, wav, null, default);
        bool written = WaitFor(() => export.IsCompleted, 300) && export.IsCompletedSuccessfully;
        Check($"exported in {clock.Elapsed.TotalSeconds:F0} s", written);
        double seconds = (new FileInfo(wav).Length - 44) / 4.0 / 44100;
        Check($"the file has {seconds:F2} s, the mix {document.Player.Plan.Length:F2} s", Math.Abs(seconds - document.Player.Plan.Length) < 0.01);

        // Dragging the tune out of the list onto the timeline.
        ListBoxItem row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
        Point grab = row.TranslatePoint(new Point(40, 8), _window)!.Value, over = timeline.TranslatePoint(new Point(500, 330), _window)!.Value;
        double place = timeline.ToSeconds(500);
        // The system's own part between the two halves is not there without a screen.
        DataTransfer? carried = null;
        _window.StartDrag = (_, data) => { carried = data; return Task.CompletedTask; };
        _window.MouseMove(grab);
        _window.MouseDown(grab, MouseButton.Left);
        for (int i = 1; i <= 3; i++)
            _window.MouseMove(grab + new Point(0, -5 * i), RawInputModifiers.LeftMouseButton);
        _window.MouseUp(grab, MouseButton.Left);
        Check("a drag out of the list starts", carried is not null);
        _window.DragDrop(over, RawDragEventType.DragEnter, carried!, DragDropEffects.Copy);
        _window.DragDrop(over, RawDragEventType.DragOver, carried!, DragDropEffects.Copy);
        Picture("10-dragging");
        _window.DragDrop(over, RawDragEventType.Drop, carried!, DragDropEffects.Copy);
        Wait(0.3);
        Clip? dropped = document.Mix.Clips.ElementAtOrDefault(2);
        Check($"dropped at {dropped?.Start:F2} s (wanted {place:F2}) on lane {dropped?.Lane}", dropped is not null && Math.Abs(dropped.Start - place) < 1 && dropped.Lane == 2);
        Key(PhysicalKey.Z, RawInputModifiers.Control);
        Check("undo takes it out", document.Mix.Clips.Count == 2);

        string saved = Path.Combine(_folder, "check.sidmix");
        Check("saved and opened again", document.Save(saved) && !document.IsModified && document.Open(saved) && document.Mix.Clips.Count == 2);
    }

    // ---- hands ---------------------------------------------------------------------

    /// <summary>A place in a clip: share of its width, pixels from its top.</summary>
    private static Point At(TimelineView timeline, Clip clip, double share, double down)
    {
        double from = timeline.ToX(clip.Start), to = timeline.ToX(MixPlan.EndOf(clip));
        return new Point(from + (to - from) * share, Top(timeline, clip) + down);
    }

    private static Point OnClip(TimelineView timeline, Clip clip, double seconds, double down) =>
        new(timeline.ToX(clip.Start + seconds), Top(timeline, clip) + down);

    private static double Top(TimelineView timeline, Clip clip) =>
        TimelineView.RulerHeight + 4 - timeline.OffsetY + (clip.Lane == 0 ? 0 : 52 + 28 * timeline.Document!.Mix.Clips.Where(c => c.Lane == 0).Max(c => Shown(timeline, c)) + 8);

    private static int Shown(TimelineView timeline, Clip clip) =>
        3 + (timeline.Document!.Stems.Peek(clip).Sound?.HasSamples[0] == true ? 1 : 0);

    private static void Click(TimelineView timeline, Point at, MouseButton button = MouseButton.Left)
    {
        Point point = timeline.TranslatePoint(at, _window)!.Value;
        _window.MouseMove(point);
        _window.MouseDown(point, button);
        _window.MouseUp(point, button);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Drag(TimelineView timeline, Point from, Point to, RawInputModifiers keys = RawInputModifiers.None)
    {
        Point a = timeline.TranslatePoint(from, _window)!.Value, b = timeline.TranslatePoint(to, _window)!.Value;
        _window.MouseMove(a, keys);
        _window.MouseDown(a, MouseButton.Left, keys);
        for (int i = 1; i <= 8; i++)
            _window.MouseMove(a + (b - a) * i / 8, keys | RawInputModifiers.LeftMouseButton);
        _window.MouseUp(b, MouseButton.Left, keys);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Key(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        _window.KeyPressQwerty(key, modifiers);
        _window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Wait(double seconds) => WaitFor(() => false, seconds);

    private static bool WaitFor(Func<bool> done, double seconds)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            Pump();
            if (done()) return true;
        }
        return done();
    }

    /// <summary>Runs the program's real event loop for a moment. RunJobs alone leaves timers waiting.</summary>
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        using var end = new Timer(_ => Dispatcher.UIThread.Post(() => frame.Continue = false, DispatcherPriority.Background), null, 15, Timeout.Infinite);
        Dispatcher.UIThread.PushFrame(frame);
    }

    private static void Picture(string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using WriteableBitmap? frame = _window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(_folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private static void Check(string what, bool ok)
    {
        if (!ok) _failures++;
        Console.WriteLine($"{(ok ? "ok   " : "FAIL ")} {what}");
    }
}

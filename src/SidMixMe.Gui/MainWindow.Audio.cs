using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private long _reviewedVersion = -1;
    private int _issues;
    private Action<RenderStatus>? _refreshAudio;
    private static readonly int[] CacheSizes = [1, 5, 10, 20, 50];

    private void WireAudio()
    {
        _document.Stems.Profile = _settings.RenderProfile;
        _settings.OutputDevice ??= "";
        _settings.HeadphoneDevice ??= "";
        _settings.HeadphoneVolume = Math.Clamp(_settings.HeadphoneVolume, 0, 100);
        if (!Player.BufferSizes.Contains(_settings.BufferMilliseconds))
            _settings.BufferMilliseconds = Player.DefaultBufferMilliseconds;
        _settings.OutputBuffers ??= new();
        _settings.HeadphoneBuffers ??= new();
        ConfigureMainOutput();
        _document.ConfigureMonitor();
        RenderButton.Click += (_, _) => ShowAudio();
    }

    private void Prioritize() => _document.Stems.Prioritize(_cursor, Timeline.OffsetX,
        Timeline.OffsetX + Timeline.Bounds.Width / Timeline.Scale);

    private void PlayAt(double position)
    {
        if (_document.Monitor == _document.Player) _document.Stems.Audition(null);
        Prioritize();
        _document.Player.Play(position);
    }

    private void ShowTransitionSummary(string mode, AutoMixOptions options)
    {
        // Background beat detection also changes a transition, without making an undo step.
        if (!_document.IsEditing && (_reviewedVersion != _document.ViewVersion || Navigator.AnalysisChanged(_document.Mix)))
        {
            _reviewedVersion = _document.ViewVersion;
            _document.Stems.Budget.Revision = _document.Revision;
            var transitions = Blend.Transitions(_document.Mix);
            _issues = transitions.Count(t => t.HasIssue);
            Navigator.ShowMix(_document.Mix, transitions, _document.Revision);
            _links = SetlistLinks.Of(_document.Mix, transitions);
        }
        TransitionsButton.IsVisible = _document.Mix.Clips.Count > 1;
        RangeButton.IsVisible = _document.Mix.Clips.Count > 0;
        TransitionsButton.Content = _issues == 0 ? "Transitions" : $"Transitions · {_issues} !";
        TransitionsButton.Foreground = Brush.Parse(_issues == 0 ? Colours.Text : Colours.Warning);
        string limit = options.MaxTempoPercent > 0 ? $"±{options.MaxTempoPercent}%  ·  " : "";
        string details = $"{limit}{options.Bars} bars{(options.SwapBass ? "  ·  Bass swap" : "")}";
        TempoHint.Text = _compact && TransitionsButton.IsVisible ? details : $"{mode}  ·  {details}";
        ToolTip.SetTip(TempoHint, $"{mode}  ·  {details}");
    }

    internal static (double From, double To) PreviewRange(Clip clip)
    {
        double begin = clip.FadeIn is { } fade ? MixDocument.PlaceOf(clip, fade.From) : clip.Start;
        double end = clip.FadeIn is { } mark ? MixDocument.PlaceOf(clip, mark.To) : begin;
        return (Math.Max(0, begin - 4), Math.Min(MixPlan.EndOf(clip), end + 4));
    }

    private void HearLoop(Clip clip)
    {
        var (from, to) = PreviewRange(clip);
        if (to - from < 0.05) { Say("This transition is too short to loop."); return; }
        if (_document.Monitor != _document.Player)
        {
            _document.Monitor.PlayLoop(from, to, _document.Player.Plan);
            Say($"Headphone loop · {clip.Title} · Stop in the browser to end preview.");
            return;
        }
        _cursor = from;
        _document.Stems.Audition(null);
        ShowCursor();
        Prioritize();
        _document.Player.PlayLoop(from, to);
        Say($"Repeating {TimelineView.Clock(from, true)} – {TimelineView.Clock(to, true)}  ·  {clip.Title}  ·  Space to stop");
    }

    private void ShowRenderStatus()
    {
        var main = _document.Player;
        var cue = _document.Monitor;
        _document.Stems.ObservePlayback(main.IsPlaying || main.IsAuditioning || cue.IsPlaying || cue.IsAuditioning,
            main.BufferLow || cue.BufferLow);
        RenderStatus status = _document.Stems.Status;
        bool busy = status.Running + status.Queued > 0;
        string text = status switch
        {
            { Total: 0 } => "Audio & cache",
            { Failed: > 0 } => $"Audio · {status.Failed} failed · {status.Ready}/{status.Total} ready",
            _ when busy || _document.PendingRender => $"{(status.HasLiveAudio || status.Ready > 0 ? "Preview" : "Rendering")} · {status.Ready}/{status.Total}",
            _ => $"Final · {status.Ready}/{status.Total}"
        };
        if (_document.Player.IsLooping) text = "Loop  ·  " + text;
        if (_document.Monitor != _document.Player && (_document.Monitor.IsPlaying || _document.Monitor.IsAuditioning)) text = "Headphones  ·  " + text;
        bool missing = _document.Player.WaitingForOutput;
        if (missing) text = "No audio output · Retrying…";
        if (!Equals(RenderButton.Content, text))
        {
            RenderButton.Content = text;
            RenderButton.Foreground = Brush.Parse(missing || status.Failed > 0 ? Colours.Bad : busy ? Colours.Warning : Colours.Text);
        }
        if (busy) Timeline.InvalidateVisual();
        _refreshAudio?.Invoke(status);
    }

    private void ShowAudio()
    {
        var dialog = PanelWindow("Audio and cache", 580);
        var output = OutputPanel(out var refreshOutput);
        var counts = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var storage = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var profile = new ComboBox
        {
            Name = "RenderProfile", ItemsSource = Enum.GetValues<RenderProfile>(),
            SelectedItem = _document.Stems.Profile, Width = 152
        };
        ToolTip.SetTip(profile, "Eco saves power. Balanced reserves CPU for playback. Performance favours rendering. Live keeps one rendering thread during playback.");
        var load = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) };
        profile.SelectionChanged += (_, _) =>
        {
            if (profile.SelectedItem is not RenderProfile choice) return;
            _document.Stems.Profile = _settings.RenderProfile = choice;
            ShowRenderStatus();
        };
        var size = new ComboBox
        {
            Name = "CacheSize", ItemsSource = CacheSizes.Select(n => $"{n} GiB").ToArray(),
            SelectedIndex = Array.IndexOf(CacheSizes, _settings.CacheGiB), Width = 110
        };
        size.SelectionChanged += (_, _) =>
        {
            if (size.SelectedIndex < 0) return;
            _settings.CacheGiB = CacheSizes[size.SelectedIndex];
            _document.Stems.CacheBytes = (long)_settings.CacheGiB << 30;
        };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 14, 0) };
        _refreshAudio = status =>
        {
            refreshOutput();
            counts.Text = $"{status.Ready} of {status.Total} renders ready  ·  {status.Running} active  ·  {status.Queued} queued  ·  {status.Failed} failed";
            storage.Text = $"Disk {status.CacheBytes / 1048576d:N0} MiB  ·  Registers in RAM {status.RecordingBytes / 1048576d:N1} MiB  ·  {_document.Stems.RecordingHits} disk hits";
            bool low = _document.Player.BufferLow || _document.Monitor.BufferLow;
            load.Text = $"Render thread limit: {_document.Stems.RenderThreads}  ·  " +
                (low ? "Protecting audio while the buffer recovers" : "Adapts to playback and headphone preview");
            detail.Text = string.Join("\n", _document.Mix.Clips.OrderBy(c => c.Start).Select(clip =>
            {
                ClipSound sound = _document.Stems.Inspect(clip);
                return $"{TimelineView.Clock(clip.Start, false)}   {clip.Title}   ·   {RenderLabel(sound)}";
            }));
        };
        dialog.Closed += (_, _) => _refreshAudio = null;
        var body = new StackPanel
        {
            Margin = new Thickness(0, 0, 14, 0), Spacing = 12, Children =
            {
                output,
                counts,
                storage,
                new WrapPanel { Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 16, 0), Children =
                        { new TextBlock { Text = "Disk cache limit", VerticalAlignment = VerticalAlignment.Center }, size } },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
                        { new TextBlock { Text = "Render profile", VerticalAlignment = VerticalAlignment.Center }, profile } }
                } },
                load,
                new TextBlock { Text = "Active files stay available even above the limit. Export waits for the final audio.", TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) },
                detail
            }
        };
        var manage = new Button { Content = "Manage cache…" };
        manage.Click += (_, _) => ShowCache(dialog);
        var events = new Button { Content = "Playback events…", Name = "PlaybackHistory" };
        events.Click += (_, _) => ShowPlaybackEvents(dialog);
        var buttons = DialogButtons(dialog, "Close", events, manage);
        Grid.SetRow(buttons, 1);
        dialog.Content = new Grid
        {
            Margin = new Thickness(16), RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 12,
            Children =
            {
                new ScrollViewer
                {
                    Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    MaxHeight = Math.Min(555, ClientSize.Height - 145)
                },
                buttons
            }
        };
        ShowRenderStatus();
        _ = dialog.ShowDialog(this);
    }

    private void ShowCache(Window owner)
    {
        var dialog = PanelWindow("Manage cache", 530);
        var counts = new TextBlock { Name = "CacheReport", Text = "Checking cache…", TextWrapping = TextWrapping.Wrap, MinHeight = 147 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 42, Foreground = Brush.Parse(Colours.Soft) };
        var choice = new ComboBox
        {
            Name = "CacheKind", Width = 235,
            ItemsSource = new[] { "Unused rendered tracks", "Register recordings", "Analysis and browser index", "Loudness reports", "Mixer checkpoints", "DJ audition scores" }
        };
        choice.SelectedIndex = 0;
        var clear = new Button { Content = "Clear selected", IsEnabled = false };
        var refresh = new Button { Content = "Refresh", IsEnabled = false };

        static string Size(long bytes) => bytes switch
        {
            0 => "0 B",
            < 1024 => $"{bytes} B",
            < 1048576 => $"{bytes / 1024d:N1} KiB",
            _ => $"{bytes / 1048576d:N1} MiB"
        };
        async Task Update(CacheKind? remove = null)
        {
            choice.IsEnabled = refresh.IsEnabled = clear.IsEnabled = false;
            status.Text = remove == null ? "Reading…" : "Clearing…";
            try
            {
                var totals = await Task.Run(async () =>
                {
                    if (remove is CacheKind kind) await CacheMaintenance.Clear(_document.Stems, _document.Facts, kind);
                    return CacheMaintenance.Read(_document.Stems, _document.Facts);
                });
                counts.Text = $"Rendered tracks    {Size(totals.Stems)}\n" +
                    $"Register recordings    {Size(totals.Registers)} on disk  ·  {Size(totals.RegisterMemory)} in RAM\n" +
                    $"Browser index    {Size(totals.Index)}\n" +
                    $"Detailed analyses    {Size(totals.Details)}\n" +
                    $"Loudness reports    {Size(totals.LevelBytes)} on disk  ·  {totals.Levels} in RAM\n" +
                    $"Mixer checkpoints    {Size(totals.PointBytes)} on disk  ·  {totals.Points} in RAM\n" +
                    $"DJ audition scores    {Size(totals.AuditionBytes)} · {DjAuditionCache.For(_document.Stems).Statistics}\n" +
                    $"Export recovery    {Size(totals.Recovery)}  ·  managed by the queue";
                status.Text = remove.HasValue ? "Finished. Active files may remain. New work can repopulate the cache."
                    : "Projects, playlists, manual grids, cue points and queued work are preserved. Missing results are regenerated on demand.";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                status.Text = $"Cache unavailable: {e.Message}";
            }
            finally { choice.IsEnabled = refresh.IsEnabled = clear.IsEnabled = true; }
        }
        clear.Click += async (_, _) => { if (choice.SelectedIndex >= 0) await Update((CacheKind)choice.SelectedIndex); };
        refresh.Click += async (_, _) => await Update();
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 12,
                Children =
                {
                    counts, new Separator(),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { choice, clear } },
                    status, DialogButtons(dialog, "Close", refresh)
                }
            }
        };
        _ = dialog.ShowDialog(owner);
        _ = Update();
    }

    internal static string RenderLabel(ClipSound sound) => sound switch
    {
        { Error: { } error } => $"Failed: {error}",
        { IsFinal: true } => "Final",
        { Sound: not null } => $"Preview · {sound.Progress:P0}",
        { Progress: > 0 } => $"Rendering · {sound.Progress:P0}",
        _ => "Queued"
    };
}

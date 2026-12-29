using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Library;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal async void FindBridge(Clip next)
    {
        var mix = _document.Mix;
        int index = mix.Setlist.IndexOf(next);
        if (index <= 0) { Say("Choose the second tune of the pair to bridge."); return; }
        var previous = mix.Setlist[index - 1];
        if (mix.Clips.Any(c => c.SourceId == next.Id && (c.LockTransition || c.Transition != null)))
        {
            Say("Keep the edited pair together. Unlock the transition and restore project defaults before adding a bridge.");
            return;
        }
        var project = _document.Revision;
        Clip[] setlist = [.. mix.Setlist.Select(c => c.Copy())];
        var options = _document.Options;
        double gain = mix.Gain;
        var songs = new Dictionary<string, int>(_settings.Songs);
        var dialog = PanelWindow("Find a bridge", 680);
        using var lifetime = new CancellationTokenSource();
        var cancel = lifetime.Token;
        using var session = new DraftLoop(_document);
        var list = new ListBox { Name = "BridgeList", Height = 122 };
        var intro = new TextBlock { Name = "BridgeIn", TextWrapping = TextWrapping.Wrap };
        var exit = new TextBlock { Name = "BridgeOut", TextWrapping = TextWrapping.Wrap };
        var progress = new TextBlock { Name = "BridgeProgress", TextTrimming = TextTrimming.CharacterEllipsis };
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        session.Status = text => status.Text = text;
        var left = new Button { Content = "Hear first" };
        var right = new Button { Content = "Hear second" };
        var stop = new Button { Content = "Stop" };
        var more = new Button { Content = "Find more" };
        var insert = new Button { Content = "Insert", Classes = { "accent" } };
        List<BridgeTrial> results = [];
        BridgeTrial? Choice() => results.ElementAtOrDefault(list.SelectedIndex);
        void Explain()
        {
            session.Stop();
            var pick = Choice();
            left.IsEnabled = right.IsEnabled = insert.IsEnabled = pick != null;
            intro.Text = pick == null ? "" : $"First   {pick.Into.Score}/100   ·   {pick.Into.Reason}";
            exit.Text = pick == null ? "" : $"Second   {pick.Out.Score}/100   ·   {pick.Out.Reason}";
            ToolTip.SetTip(intro, intro.Text);
            ToolTip.SetTip(exit, exit.Text);
            ToolTip.SetTip(list, pick?.Candidate.File);
        }
        void Hear(bool second)
        {
            if (Choice() is not { } choice) return;
            var (from, to) = PreviewRange(choice.Plan.Clips[index + (second ? 1 : 0)]);
            session.Start(choice.Plan, from, to);
        }
        left.Click += (_, _) => Hear(false);
        right.Click += (_, _) => Hear(true);
        stop.Click += (_, _) => session.Stop();
        list.SelectionChanged += (_, _) => Explain();
        insert.Click += (_, _) =>
        {
            if (Choice() is not { Candidate: var candidate }) return;
            if (project != _document.Revision || _document.IsEditing)
            {
                progress.Text = "The setlist changed. Find a bridge again.";
                return;
            }
            if (MixFile.Md5Of(candidate.File) != candidate.Md5)
            {
                progress.Text = "The selected file changed. Find a bridge again.";
                return;
            }
            if (_document.AddToSetlist(candidate.File, index, candidate.Song) is not { } added) return;
            MarkListed(added.Id);
            dialog.Close();
            Say($"Inserted {added.Title} before {next.Title} in the setlist. The timeline is unchanged.");
        };
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 8, Children =
                {
                    new TextBlock { Text = $"{previous.Title}   →   ?   →   {next.Title}", FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = "Both transitions use an automatic setlist preview. Insert changes only the setlist.", TextWrapping = TextWrapping.Wrap },
                    list, intro, exit, progress,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { left, right, stop, more } },
                    status, DialogButtons(dialog, "Cancel", insert)
                }
            }
        };
        var tried = new HashSet<string>();
        var considered = new HashSet<(string?, int)>(setlist.Select(c => (c.Md5 ?? c.Analysis?.ContentId, c.Song)));
        async Task Measure(Clip clip, bool incoming)
        {
            var analysis = await _document.Facts.Analyse(clip.File, clip.Song, clip.Length, clip.Sound).WaitAsync(cancel).ConfigureAwait(false);
            clip.Analysis = analysis;
            if (incoming && analysis.ContentId is { } hash && _settings.Grids.TryGetValue(SavedGrid.Key(hash, clip.Song), out var saved))
                (clip.Bpm, clip.FirstBeat, clip.GridByHand) = (saved.Bpm, saved.FirstBeat, true);
            else if (!clip.Bpm.HasValue)
                (clip.Bpm, clip.FirstBeat) = (analysis.Bpm, analysis.FirstBeat);
            if (clip.Key == null) (clip.Key, clip.Tuning) = (analysis.Key, analysis.Tuning);
        }
        async Task SearchBatch()
        {
            more.IsEnabled = false;
            progress.Text = "Looking for a match on both sides…";
            IProgress<string> report = new Progress<string>(text =>
            {
                if (!more.IsEnabled && !cancel.IsCancellationRequested) progress.Text = text;
            });
            try
            {
                var added = await Task.Run(async () =>
                {
                    var a = setlist[index - 1];
                    var b = setlist[index];
                    if (a.Analysis is null) await Measure(a, false);
                    if (b.Analysis is null) await Measure(b, false);
                    var ranked = new List<(string File, double Cost)>();
                    var unknown = new List<string>();
                    foreach (string file in _browser.BridgeFiles(cancel).Distinct())
                    {
                        if (tried.Contains(file)) continue;
                        if (_document.Facts.Get(file, songs.GetValueOrDefault(file)) is { } known)
                            ranked.Add((file, BridgeFinder.Cost(a, known, b, options)));
                        else if (unknown.Count < 12) unknown.Add(file);
                    }
                    // Use the entire known index. If that has few suggestions, analyse
                    // a bounded batch of unknown songs, with a way to ask for more.
                    if (ranked.Count < 6)
                    {
                        int scanned = 0;
                        foreach (string file in unknown)
                        {
                            cancel.ThrowIfCancellationRequested();
                            report.Report($"Measuring tempo and key…   {++scanned} of {unknown.Count}");
                            try
                            {
                                int song = songs.GetValueOrDefault(file);
                                await _document.Facts.GridFor(file, song).WaitAsync(cancel);
                                if (_document.Facts.Get(file, song) is { } measured)
                                    ranked.Add((file, BridgeFinder.Cost(a, measured, b, options)));
                            }
                            catch (Exception ex) when (BridgeError(ex)) { tried.Add(file); }
                        }
                    }
                    var found = new List<BridgeTrial>();
                    foreach (var (file, _) in ranked.OrderBy(row => row.Cost).ThenBy(row => row.File, StringComparer.Ordinal))
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (!tried.Add(file)) continue;
                        try
                        {
                            var candidate = _document.NewClip(file, songs.GetValueOrDefault(file));
                            if (!considered.Add((candidate.Md5, candidate.Song))) continue;
                            report.Report($"Checking both transitions…   {found.Count + 1}   ·   {candidate.Title}");
                            await Measure(candidate, true);
                            found.Add(BridgeFinder.Try(setlist, index, candidate, options, gain, cancel));
                            if (found.Count == 6) break;
                        }
                        catch (Exception ex) when (BridgeError(ex)) { }
                    }
                    return found;
                }, cancel);
                cancel.ThrowIfCancellationRequested();
                results = [.. results.Concat(added).OrderByDescending(t => t.Score).ThenBy(t => t.Candidate.Title, StringComparer.Ordinal)];
                list.ItemsSource = results.Select(t =>
                    $"{t.Into.Score,3} → {t.Out.Score,3}   ·   {(t.Candidate.Bpm is double bpm ? $"{bpm:0.#} BPM" : "No grid")}  {t.Candidate.Key}   ·   {t.Candidate.Title}   {t.Candidate.Author}").ToArray();
                if (results.Count > 0) list.SelectedIndex = 0;
                Explain();
                progress.Text = added.Count == 0 ? "No new matches. Try Find more or analyse more tunes under Folders…"
                    : $"{results.Count} {(results.Count == 1 ? "suggestion" : "suggestions")}   ·   Scores for both transitions, out of 100.";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception e) when (BridgeError(e)) { progress.Text = e.Message; }
            finally { more.IsEnabled = true; }
        }
        static bool BridgeError(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or ArgumentException or NotSupportedException;
        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.Opened += async (_, _) => await SearchBatch();
        more.Click += async (_, _) => await SearchBatch();
        Explain();
        await dialog.ShowDialog(this);
    }
}

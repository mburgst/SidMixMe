using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private async void OpenStudioDraft() => await BrowseDrafts(this, null);

    private async Task<bool> BrowseDrafts(Window owner, StudioDraft? studio)
    {
        var dialog = PanelWindow("Studio drafts", 680);
        using var session = new DraftLoop(_document);
        var compare = new PreviewSwitch(session);
        var drafts = new ComboBox { Name = "StudioFiles", HorizontalAlignment = HorizontalAlignment.Stretch };
        var name = new TextBox { Name = "StudioName", Width = 260, MaxLength = 48, PlaceholderText = "Name this draft" };
        var save = new Button { Content = "Save new" };
        var replace = new Button { Content = "Replace saved" };
        var delete = new Button { Content = "Delete saved" };
        var resume = new Button { Content = studio == null ? "Open as copy" : "Resume draft", Classes = { "accent" } };
        var take = new Button { Content = "Use transition" };
        var multiple = new Button { Content = "Select transitions…" };
        var hearA = new Button { Content = "A · Draft" };
        var hearB = new Button { Content = "B · Saved" };
        var stop = new Button { Content = "Stop" };
        var edge = new ComboBox { Name = "StudioPairs", HorizontalAlignment = HorizontalAlignment.Stretch };
        var summary = new TextBlock { Foreground = Brush.Parse(Colours.Accent), TextWrapping = TextWrapping.Wrap };
        var changes = new ListBox { Height = 96 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        session.Status = s => status.Text = s;
        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = studio != null, Children = { name, save, replace }
        };
        var review = new StackPanel
        {
            Spacing = 8, IsVisible = studio != null, Children =
            {
                changes, edge, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
                    Children = { hearA, hearB, stop, compare.Controls } }
            }
        };
        multiple.IsVisible = take.IsVisible = studio != null;
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new TextBlock { Text = "Saved on this computer with references to your SID files. Keep those files available.", TextWrapping = TextWrapping.Wrap },
                line, drafts, summary, review, status, DialogButtons(dialog, "Cancel", delete, take, multiple, resume)
            }
        }};
        var hvsc = _settings.HvscFolder;
        var source = studio?.Mix;
        string? Selected() => drafts.SelectedItem as string;
        Mix? saved = null;
        VariantComparison? differences = null;
        StudioRow[] rows = [];
        VariantEdge[] recipes = [];
        int request = 0;
        bool loading = false;
        Button? confirm = null;
        VariantEdge? Choice() => edge.SelectedItem is StudioRow { Current: { } entry } ?
            recipes.FirstOrDefault(e => e.To == entry.Id) : null;
        void Enable()
        {
            resume.IsEnabled = saved != null;
            delete.IsEnabled = replace.IsEnabled = Selected() != null;
            take.IsEnabled = Choice() != null;
            multiple.IsEnabled = saved != null && differences != null;
            hearA.IsEnabled = hearB.IsEnabled = edge.SelectedItem is StudioRow;
        }
        bool Confirm(Button button)
        {
            if (confirm == button) { confirm = null; return true; }
            confirm = button;
            status.Text = $"Press {button.Content} again to confirm for “{Selected()}”.";
            return false;
        }
        async void Load()
        {
            int generation = ++request;
            session.Stop();
            saved = null;
            confirm = null;
            differences = null;
            changes.ItemsSource = null;
            edge.ItemsSource = null;
            recipes = [];
            summary.Text = "";
            Enable();
            if (Selected() is not { } key) { status.Text = "No saved drafts yet."; return; }
            status.Text = "Reading saved version…";
            try
            {
                var info = await Task.Run(() =>
                {
                    var mix = StudioStorage.Load(key, hvsc);
                    return (mix, diff: source == null ? null : VariantComparison.Between(source, mix),
                        pairs: source == null ? Array.Empty<StudioRow>() : StudioComparison.Rows(source, mix, CompareBy.Transition)
                            .Where(r => r.Current != null && r.Draft != null).ToArray());
                });
                if (generation != request) return;
                saved = info.mix;
                summary.Text = $"{saved.Decks.Count()} tunes   ·   {TimelineView.Clock(AutoMix.Duration(saved.Clips), true)}";
                if (info.diff is { } diff)
                {
                    differences = diff;
                    summary.Text += $"   ·   +{diff.Added} / −{diff.Removed}   ·   {diff.DifferentEdges} different transitions\n" +
                        $"Order {diff.Moved}   ·   Tempo {diff.TempoChanges}   ·   DJ samples {diff.SampleChanges}   ·   Automation {diff.AutomationChanges}";
                    changes.ItemsSource = diff.Details;
                    recipes = diff.Choices;
                    rows = info.pairs;
                    edge.ItemsSource = rows;
                    edge.SelectedIndex = rows.Length == 0 ? -1 : Math.Max(0,
                        Array.FindIndex(rows, r => recipes.Any(e => e.Changed && e.To == r.Current!.Id)));
                }
                status.Text = studio == null ? "Open a working copy. Your saved draft stays unchanged." :
                    "Use one transition or choose Select transitions to preview several together. Resume keeps the setlist pending.";
                Enable();
            }
            catch (Exception ex) { if (generation == request) status.Text = ex.Message; }
        }
        void Reload(string? select)
        {
            loading = true;
            try
            {
                var items = StudioStorage.Names();
                drafts.ItemsSource = items;
                drafts.SelectedIndex = items.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(items, select));
            }
            catch (Exception ex) { status.Text = ex.Message; return; }
            finally { loading = false; }
            Load();
        }
        async void Save(bool overwrite)
        {
            if (source == null) return;
            string key = (overwrite ? Selected() : name.Text)?.Trim() ?? "";
            if (overwrite && !Confirm(replace)) return;
            line.IsEnabled = drafts.IsEnabled = delete.IsEnabled = resume.IsEnabled = take.IsEnabled = multiple.IsEnabled = false;
            request++;
            try
            {
                await Task.Run(() => StudioStorage.Save(key, source, hvsc, overwrite));
                if (!dialog.IsVisible) return;
                name.Text = "";
                Reload(key);
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { line.IsEnabled = drafts.IsEnabled = true; Enable(); }
        }
        void Hear(bool b)
        {
            if (source == null || saved == null || edge.SelectedItem is not StudioRow row) return;
            var (left, right) = row.Regions(source, saved);
            compare.Play(b, left, right);
        }
        hearA.Click += (_, _) => Hear(false);
        hearB.Click += (_, _) => Hear(true);
        stop.Click += (_, _) => session.Stop();
        drafts.SelectionChanged += (_, _) => { if (!loading) Load(); };
        edge.SelectionChanged += (_, _) => { session.Stop(); confirm = null; Enable(); };
        save.Click += (_, _) => Save(false);
        replace.Click += (_, _) => Save(true);
        delete.Click += (_, _) =>
        {
            if (Selected() is not { } key || !Confirm(delete)) return;
            try { StudioStorage.Delete(key); Reload(null); }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        take.Click += (_, _) =>
        {
            if (studio == null || Choice() is not { } recipe) return;
            try { studio.TakeTransition(recipe); dialog.Close(true); }
            catch (InvalidOperationException ex) { status.Text = ex.Message; }
        };
        multiple.Click += async (_, _) =>
        {
            if (studio == null || saved == null || differences == null) return;
            session.Stop();
            if (await TransferTransitions(dialog, studio, saved, differences)) dialog.Close(true);
        };
        resume.Click += (_, _) =>
        {
            if (Selected() is not { } key || saved == null) return;
            try { studio?.Resume(saved, key); dialog.Close(true); }
            catch (InvalidOperationException ex) { status.Text = ex.Message; }
        };
        dialog.Opened += (_, _) => Reload(null);
        dialog.Closed += (_, _) => request++;
        if (!await dialog.ShowDialog<bool>(owner)) return false;
        if (studio == null && saved != null && await MayDiscard())
        {
            _document.OpenLoaded(saved, "Studio.sidmix", recovered: true);
            ShowProject();
            await Autosave();
            await RepairProject(automatic: true);
        }
        return true;
    }
}

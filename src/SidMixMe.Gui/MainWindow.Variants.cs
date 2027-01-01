using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MixDocument
{
    internal void UseVariant(MixVariant entry)
    {
        if (IsEditing || Mix.Variants?.Contains(entry) != true) return;
        Player.Stop();
        Monitor.Stop();
        Edit(() =>
        {
            Mix copy = entry.State.WorkingCopy();
            copy.Options ??= _settings.Defaults;
            copy.Variants = Mix.Variants;
            copy.RestoreSetlists(Mix);
            Mix = copy;
            Select(null);
        }, $"Open {entry.Name}");
        RestoreAnalysis(undo: true);
        Stems.Keep(Mix.Clips);
        ReportMissing();
    }
}

internal sealed partial class MainWindow
{
    private async void ShowVariants()
    {
        if (_document.IsEditing) return;
        using var session = new DraftLoop(_document);
        var dialog = PanelWindow("Mix variants", 692);
        var list = new ListBox { Name = "Variants", Height = 109, SelectionMode = SelectionMode.Multiple };
        var name = new TextBox { Name = "VariantName", MaxLength = 64, Width = 218, PlaceholderText = "Enter a new name" };
        var rename = new Button { Content = "Rename" };
        var duplicate = new Button { Content = "Duplicate" };
        var changes = new ComboBox { Name = "VariantChanges", HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 210 };
        var edge = new ComboBox { Name = "VariantEdge", Width = 396, PlaceholderText = "No shared, editable transition" };
        var take = new Button { Content = "Use transition" };
        var save = new Button { Content = "Save current", IsEnabled = _document.Mix.Tunes.Any() };
        var replace = new Button { Content = "Replace" };
        var remove = new Button { Content = "Delete" };
        var a = new Button { Content = "A · Current" };
        var b = new Button { Content = "B · Variant" };
        var stop = new Button { Content = "Stop" };
        var entire = new CheckBox { Content = "Full duration" };
        var open = new Button { Content = "Open" };
        var export = new Button { Content = "Queue export…" };
        var format = new ComboBox { Name = "VariantFormat", ItemsSource = new[] { "WAV", "FLAC", "MP3" }, SelectedIndex = 0, Width = 105 };
        var profile = new Button { Content = "Profile…" };
        ToolTip.SetTip(profile, "Save formats, tags, chapters and normalization for the selected variant.");
        ToolTip.SetTip(format, "Default format for variants without a saved profile.");
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var status = new TextBlock { Text = "", TextTrimming = TextTrimming.CharacterEllipsis };
        session.Status = s => status.Text = s;
        MixVariant[] Chosen() => [.. list.SelectedItems!.OfType<MixVariant>()];
        MixVariant? Selected() => Chosen() is [var single] ? single : null;
        Button? confirm = null;
        static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            foreach (var c in controls) row.Children.Add(c);
            return row;
        }
        void Changed()
        {
            session.Stop();
            confirm = null;
            var saved = Selected();
            profile.IsEnabled = open.IsEnabled = remove.IsEnabled = rename.IsEnabled = duplicate.IsEnabled = saved != null;
            replace.IsEnabled = saved != null && save.IsEnabled;
            b.IsEnabled = saved?.State.Clips.Count > 0;
            a.IsEnabled = _document.Mix.Clips.Count > 0;
            var chosen = Chosen();
            export.IsEnabled = chosen.Length > 0 && chosen.All(s => s.State.Clips.Count > 0);
            export.Content = chosen.Length > 1 ? $"Queue {chosen.Length} exports…" : "Queue export…";
            format.IsEnabled = chosen.Any(v => v.Profile is null);
            VariantComparison? diff = saved == null ? null : VariantComparison.Between(_document.Mix, saved.State);
            changes.ItemsSource = diff?.Details ?? [];
            changes.IsVisible = changes.ItemCount > 0;
            changes.SelectedIndex = changes.IsVisible ? 0 : -1;
            edge.ItemsSource = diff?.Choices ?? [];
            edge.SelectedIndex = edge.ItemCount > 0 ? Math.Max(0, Array.FindIndex(diff!.Choices, c => c.Changed)) : -1;
            take.IsEnabled = edge.ItemCount > 0;
            static string Length(Mix m) => TimelineView.Clock(AutoMix.Duration(m.Clips), true);
            hint.Text = saved is null ? chosen.Length == 0 ? "Name and save a variant, then save the project to keep it." :
                $"{chosen.Length} selected for export. Select just one to compare, rename or open it." :
                $"Current {Length(_document.Mix)} → variant {Length(saved.State)}   ·   tunes +{diff!.Added} / −{diff.Removed}, {diff.Moved} moved\n" +
                $"{diff.TempoChanges} tempo   ·   {diff.DifferentEdges} transitions   ·   {diff.AutomationChanges} automation   ·   {diff.VoiceChanges} voices   ·   {diff.EffectChanges} effects" +
                (diff.SampleChanges > 0 ? $"   ·   {diff.SampleChanges} DJ samples" : "");
            status.Text = diff is { Ambiguous: > 0 }
                ? $"{diff.Ambiguous} duplicates paired by order. Transfer disabled for those pairs."
                : "• changed pair   ·   Ctrl or Shift for multiple exports   ·   Format applies to unprofiled variants.";
        }
        void Reload(int index)
        {
            list.SelectedItems!.Clear();
            list.ItemsSource = _document.Mix.Variants?.ToArray() ?? [];
            list.SelectedIndex = Math.Min(index, list.ItemCount - 1);
            Changed();
        }
        bool Confirm(Button button)
        {
            if (confirm == button) return true;
            confirm = button;
            status.Text = $"Press {button.Content} again to confirm for “{Selected()?.Name}”.";
            return false;
        }
        list.SelectionChanged += (_, _) => Changed();
        void SaveCurrent()
        {
            string key = name.Text?.Trim() ?? "";
            if (key.Length == 0 || _document.Mix.Variants?.Any(v => v.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) == true)
            { status.Text = "Choose a new name or replace an existing variant."; return; }
            _document.Edit(() => _document.Mix.StoreVariant(key), "Save mix variant");
            name.Text = "";
            Reload(int.MaxValue);
        }
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !save.IsEnabled) return;
            SaveCurrent();
            e.Handled = true;
        };
        save.Click += (_, _) => SaveCurrent();
        void NameSelected(bool copy)
        {
            if (Selected() is not { } entry) return;
            string key = name.Text?.Trim() ?? "";
            var all = _document.Mix.Variants!;
            if (key.Length == 0 || all.Any(v => (copy || v != entry) && v.Name.Equals(key, StringComparison.OrdinalIgnoreCase)))
            { status.Text = "Enter a unique name first."; name.Focus(); return; }
            int index = all.IndexOf(entry);
            _document.Edit(() =>
            {
                if (copy) all.Add(new(key, entry.State.WorkingCopy(), entry.Profile));
                else all[index] = entry with { Name = key };
            }, copy ? "Duplicate mix variant" : "Rename mix variant");
            name.Text = "";
            Reload(copy ? all.Count - 1 : index);
        }
        rename.Click += (_, _) => NameSelected(false);
        duplicate.Click += (_, _) => NameSelected(true);
        edge.SelectionChanged += (_, _) => confirm = null;
        take.Click += (_, _) =>
        {
            if (edge.SelectedItem is not VariantEdge choice || !Confirm(take)) return;
            session.Stop();
            string? result = null;
            _document.Edit(() => result = choice.Apply(_document.Mix), "Use variant transition");
            Changed();
            status.Text = result ?? "This transition does not fit the editable space. Check trims and locks.";
        };
        replace.Click += (_, _) =>
        {
            if (Selected() is not { } entry || !Confirm(replace)) return;
            _document.Edit(() => _document.Mix.StoreVariant(entry.Name, true), "Replace mix variant");
            Reload(list.SelectedIndex);
        };
        remove.Click += (_, _) =>
        {
            if (Selected() is not { } entry || !Confirm(remove)) return;
            _document.Edit(() =>
            {
                var mix = _document.Mix;
                mix.Variants!.Remove(entry);
                if (mix.Variants.Count == 0) mix.Variants = null;
            }, "Delete mix variant");
            Reload(list.SelectedIndex);
        };
        var compare = new PreviewSwitch(session);
        PreviewSwitch.Region? Region(Mix mix)
        {
            if (mix.Clips.Count == 0) return null;
            Clip? current = _document.Mix.Clips.Where(c => c.Start <= _cursor && MixPlan.EndOf(c) > _cursor)
                .OrderByDescending(c => c == _document.Selected).ThenByDescending(c => c.Start).FirstOrDefault();
            Clip? anchor = current is null ? null : mix.Clips.Find(c => c.Id == current.Id && c.File == current.File && c.Song == current.Song)
                ?? mix.Clips.Find(c => c.SourceId != null && c.SourceId == current.SourceId && c.File == current.File && c.Song == current.Song);
            double end = AutoMix.Duration(mix.Clips);
            double start = _cursor < end - 0.1 ? _cursor : 0;
            if (entire.IsChecked == true) { start = 0; anchor = null; }
            else if (anchor != null && MixDocument.PositionIn(current!, _cursor) is double position)
            {
                double at = MixVariant.Position(current!, position, anchor);
                start = MixDocument.PlaceOf(anchor, at);
                // Use the same grid origin for comparison even after a trim.
                anchor = anchor.Copy();
                anchor.In = at;
                anchor.Start = start;
            }
            if (start >= end - 0.05) start = 0;
            var reference = anchor ?? mix.Clips.FirstOrDefault(c => c.Start <= start && MixPlan.EndOf(c) > start)
                ?? mix.Clips.MinBy(c => c.Start)!;
            return new(mix, start, entire.IsChecked == true ? end : Math.Min(end, start + 16), reference);
        }
        void Hear(Mix mix) => compare.Play(mix != _document.Mix, Region(_document.Mix),
            Selected() is { } v ? Region(v.State) : null);
        a.Click += (_, _) => Hear(_document.Mix);
        b.Click += (_, _) => { if (Selected() is { } v) Hear(v.State); };
        stop.Click += (_, _) => session.Stop();
        entire.IsCheckedChanged += (_, _) => session.Stop();
        dialog.KeyDown += (_, e) =>
        {
            if (name.IsKeyboardFocusWithin || e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.A && a.IsEnabled) Hear(_document.Mix);
            else if (e.Key == Key.B && Selected() is { } v) Hear(v.State);
            else return;
            e.Handled = true;
        };
        void OpenSelected()
        {
            if (Selected() is not { } v) return;
            session.Stop();
            _document.UseVariant(v);
            _cursor = 0;
            Timeline.ZoomToFit();
            dialog.Close();
        }
        open.Click += (_, _) => OpenSelected();
        profile.Click += async (_, _) =>
        {
            if (Selected() is not { } entry || format.SelectedItem is not string type) return;
            session.Stop();
            int index = list.SelectedIndex;
            if (await EditVariantProfile(dialog, entry, "." + type.ToLowerInvariant())) Reload(index);
        };
        export.Click += async (_, _) =>
        {
            var chosen = Chosen();
            if (chosen.Length == 0 || format.SelectedItem is not string type) return;
            session.Stop();
            if (!await ReviewVariants(dialog, chosen, "." + type.ToLowerInvariant())) return;
            dialog.Close();
            ShowQueue();
        };
        Reload(0);
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new TextBlock { Text = "Save your project to keep variants. Export leaves the working mix open.", TextWrapping = TextWrapping.Wrap },
                Row(name, save, rename, duplicate), list, hint, changes, Row(edge, take),
                Row(a, b, stop, entire, compare.Controls), status, Row(format, profile, export, replace, remove),
                DialogButtons(dialog, "Close", open)
            }
        }};
        await dialog.ShowDialog(this);
        session.Stop();
    }
}

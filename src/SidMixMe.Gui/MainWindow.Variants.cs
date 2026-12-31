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
        var dialog = PanelWindow("Mix variants", 588);
        var list = new ListBox { Name = "Variants", Height = 122 };
        var name = new TextBox { Name = "VariantName", MaxLength = 64, Width = 260, PlaceholderText = "Name the current arrangement" };
        var save = new Button { Content = "Save current", IsEnabled = _document.Mix.Tunes.Any() };
        var replace = new Button { Content = "Replace" };
        var remove = new Button { Content = "Delete" };
        var a = new Button { Content = "A · Current" };
        var b = new Button { Content = "B · Variant" };
        var stop = new Button { Content = "Stop" };
        var entire = new CheckBox { Content = "Full duration" };
        var open = new Button { Content = "Open" };
        var export = new Button { Content = "Open & export…" };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var status = new TextBlock { Text = "", TextTrimming = TextTrimming.CharacterEllipsis };
        session.Status = s => status.Text = s;
        MixVariant? Selected() => list.SelectedItem as MixVariant;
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
            open.IsEnabled = remove.IsEnabled = saved != null;
            replace.IsEnabled = saved != null && save.IsEnabled;
            b.IsEnabled = export.IsEnabled = saved?.State.Clips.Count > 0;
            a.IsEnabled = _document.Mix.Clips.Count > 0;
            hint.Text = saved is null ? "Name and save a variant, then save the project to keep it." :
                $"Current {TimelineView.Clock(AutoMix.Duration(_document.Mix.Clips), true)} · variant {TimelineView.Clock(AutoMix.Duration(saved.State.Clips), true)}" +
                $" · {saved.State.Setlist.Count} in setlist · {saved.State.Markers.Count} markers. Open replaces the working mix in one undo step.";
            status.Text = "Compare at the playhead. Matching tunes follow the same source position.";
        }
        void Reload(int index)
        {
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
        void Hear(Mix mix)
        {
            if (mix.Clips.Count == 0) return;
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
            session.Compare(mix, start, entire.IsChecked == true ? end : Math.Min(end, start + 16), reference, false);
        }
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
        bool exportAfter = false;
        void OpenSelected(bool queue)
        {
            if (Selected() is not { } v) return;
            session.Stop();
            _document.UseVariant(v);
            _cursor = 0;
            Timeline.ZoomToFit();
            exportAfter = queue;
            dialog.Close();
        }
        open.Click += (_, _) => OpenSelected(false);
        export.Click += (_, _) => OpenSelected(true);
        Reload(0);
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new TextBlock { Text = "Variants are kept inside this project. Save the project after editing.", TextWrapping = TextWrapping.Wrap },
                Row(name, save, replace, remove), list, hint, Row(a, b, stop, entire), status,
                DialogButtons(dialog, "Close", export, open)
            }
        }};
        await dialog.ShowDialog(this);
        session.Stop();
        if (exportAfter) await Export();
    }
}

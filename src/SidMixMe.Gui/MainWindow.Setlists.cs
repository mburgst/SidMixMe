using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MixDocument
{
    internal void ChangeActiveList(Action change, string description)
    {
        Edit(change, description);
        foreach (var clip in Mix.Setlist)
            if (clip.Analysis == null && File.Exists(clip.File)) _ = Analyse(clip);
    }
}

internal sealed partial class MainWindow
{
    private static readonly FilePickerFileType[] SetlistFiles =
    [
        new("SidMixMe setlist (all tune settings)") { Patterns = ["*.json"] },
        new("UTF-8 playlist") { Patterns = ["*.m3u8"] },
        new("Comma-separated list") { Patterns = ["*.csv"] }
    ];

    internal async void ManageSetlists()
    {
        if (_export != null || _document.IsEditing) { Say("Finish the current operation first."); return; }
        var dialog = PanelWindow("Manage setlists", 630);
        var mix = _document.Mix;
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        dialog.Closed += (_, _) => lifetime.Cancel();
        var lists = new ListBox { Name = "ProjectSetlists", Height = 126 };
        var name = new TextBox { Name = "SetlistName", MaxLength = 64, Width = 218, PlaceholderText = "Enter a name" };
        var add = new Button { Content = "New" };
        var rename = new Button { Content = "Rename" };
        var remove = new Button { Content = "Delete…" };
        var use = new Button { Content = "Activate", Classes = { "accent" } };
        var copy = new Button { Content = "Copy selection" };
        var move = new Button { Content = "Move selection" };
        var import = new Button { Content = "Import…" };
        var export = new Button { Content = "Export…" };
        var compare = new Button { Content = "Compare & merge…" };
        var status = new TextBlock { Foreground = Brush.Parse(Colours.Accent), TextWrapping = TextWrapping.Wrap };
        var hint = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var controls = new StackPanel { Spacing = 8 };
        static StackPanel Row(params Control[] items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var control in items) row.Children.Add(control);
            return row;
        }
        controls.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
            "New and Import activate another setlist. The timeline stays as it is until you build or update the mix." });
        controls.Children.Add(lists);
        controls.Children.Add(Row(name, add, rename, use, remove));
        controls.Children.Add(hint);
        controls.Children.Add(Row(copy, move, import, export, compare));
        controls.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
            "JSON keeps all tune settings. M3U8 and CSV keep paths, subtunes, play limits, pins and loudness choices. No music is embedded." });
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children = { controls, status, DialogButtons(dialog, "Close") }
        }};
        NamedSetlist[] all = [];
        bool deleting = false;
        int Index() => lists.SelectedIndex - 1;
        void Selection()
        {
            deleting = false;
            remove.Content = "Delete…";
            status.Text = "";
            int n = MarkedIds().Length;
            hint.Text = n == 0 ? "Select tunes in the active setlist before opening this window to copy or move them." :
                $"{n} selected in {mix.ActiveName}   ·   Choose another list above to copy or move them.";
            ToolTip.SetTip(hint, hint.Text);
            name.Text = lists.SelectedIndex >= 0 ? all[lists.SelectedIndex].Name : "";
            remove.IsEnabled = use.IsEnabled = compare.IsEnabled = Index() >= 0;
            copy.IsEnabled = move.IsEnabled = Index() >= 0 && n > 0;
            rename.IsEnabled = lists.SelectedIndex >= 0;
            export.IsEnabled = lists.SelectedIndex >= 0 && all[lists.SelectedIndex].Tunes.Count > 0;
        }
        void Reload(int select, string result)
        {
            lists.SelectedIndex = -1;
            all = [.. mix.Lists()];
            lists.ItemsSource = all.Select((l, i) => $"{(i == 0 ? "●  Active    " : "     ")}{l.Name}    ·    {l.Tunes.Count} tunes").ToArray();
            lists.SelectedIndex = select;
            Selection();
            status.Text = result;
        }
        bool ReadName(bool fresh, out string value)
        {
            value = name.Text?.Trim() ?? "";
            try { mix.CheckName(value, fresh ? null : all[lists.SelectedIndex].Name); return true; }
            catch (ArgumentException ex) { status.Text = ex.Message; name.Focus(); name.SelectAll(); return false; }
        }
        lists.SelectionChanged += (_, _) => Selection();
        add.Click += (_, _) =>
        {
            if (!ReadName(true, out var value)) return;
            _document.ChangeActiveList(() => mix.AddList(new(value, [])), "New setlist");
            Reload(0, "New active setlist created. Choose another list to switch back.");
        };
        rename.Click += (_, _) =>
        {
            if (!ReadName(false, out var value)) return;
            int index = Index();
            _document.Edit(() =>
            {
                if (index < 0) mix.SetlistName = value;
                else mix.OtherSetlists![index] = all[index + 1] with { Name = value };
            }, "Rename setlist");
            Reload(index + 1, "Setlist renamed.");
        };
        void Activate()
        {
            if (Index() < 0) return;
            int index = Index();
            _document.ChangeActiveList(() => mix.SwitchList(index), "Activate setlist");
            Reload(0, $"Now editing {mix.ActiveName}.");
        }
        use.Click += (_, _) => Activate();
        lists.DoubleTapped += (_, _) => Activate();
        remove.Click += (_, _) =>
        {
            if (!deleting)
            {
                deleting = true;
                remove.Content = "Confirm";
                status.Text = "Delete this inactive setlist? Source files and timeline clips will be kept.";
                return;
            }
            int index = Index();
            _document.Edit(() =>
            {
                mix.OtherSetlists!.RemoveAt(index);
                if (mix.OtherSetlists.Count == 0) mix.OtherSetlists = null;
            }, "Delete setlist");
            Reload(0, "Setlist removed. Use Undo after closing this window to restore it.");
        };
        void Transfer(bool cut)
        {
            var ids = MarkedIds().ToHashSet();
            int index = Index();
            if (index < 0 || ids.Count == 0) return;
            _document.Edit(() => mix.SendEntries(index, ids, cut), cut ? "Move between setlists" : "Copy between setlists");
            Reload(index + 1, $"{ids.Count} {(cut ? "moved" : "copied")} to {all[index + 1].Name}.");
        }
        copy.Click += (_, _) => Transfer(false);
        move.Click += (_, _) => Transfer(true);
        compare.Click += async (_, _) =>
        {
            if (Index() >= 0 && await CompareSetlists(dialog, all[0], all[lists.SelectedIndex]) is { } result)
                Reload(0, result);
        };

        async Task TransferFile(bool read)
        {
            try
            {
                long revision = _document.Revision;
                controls.IsEnabled = false;
                string? hvsc = _settings.HvscFolder;
                if (read)
                {
                    var picked = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = "Import a setlist",
                        FileTypeFilter = [new FilePickerFileType("Setlists") { Patterns = ["*.json", "*.m3u8", "*.csv"] }, .. SetlistFiles]
                    });
                    if (picked.FirstOrDefault()?.TryGetLocalPath() is not string path || token.IsCancellationRequested) return;
                    status.Text = "Reading setlist…";
                    var loaded = await Task.Run(() => SetlistFile.Load(path, hvsc, _document.NewClip, token), token);
                    if (token.IsCancellationRequested) return;
                    if (mix != _document.Mix || revision != _document.Revision)
                        throw new InvalidOperationException("The project changed. Please import again.");
                    string key = mix.AvailableName(loaded.Name);
                    _document.ChangeActiveList(() => mix.AddList(loaded with { Name = key }), "Import setlist");
                    Reload(0, $"Imported {loaded.Tunes.Count} tunes into {key}.");
                }
                else
                {
                    var target = all[lists.SelectedIndex];
                    string safeName = string.Concat(target.Name.Split(Path.GetInvalidFileNameChars()));
                    var choice = await dialog.StorageProvider.SaveFilePickerWithResultAsync(new FilePickerSaveOptions
                    {
                        Title = "Export a setlist", SuggestedFileName = safeName,
                        DefaultExtension = OperatingSystem.IsWindows() ? "json" : null, FileTypeChoices = SetlistFiles
                    });
                    if (choice.File?.TryGetLocalPath() is not string destination || token.IsCancellationRequested) return;
                    var formats = new[] { ".json", ".m3u8", ".csv" };
                    if (!formats.Contains(Path.GetExtension(destination), StringComparer.OrdinalIgnoreCase))
                    {
                        int chosen = Array.IndexOf(SetlistFiles, choice.SelectedFileType);
                        destination += formats[Math.Max(chosen, 0)];
                        if (File.Exists(destination)) throw new IOException("That file already exists. Choose the exact filename to overwrite it.");
                    }
                    var snapshot = target.Copy();
                    status.Text = "Writing setlist…";
                    await Task.Run(() => SetlistFile.Save(destination, snapshot, hvsc), token);
                    if (!token.IsCancellationRequested) status.Text = $"Exported {snapshot.Tunes.Count} tunes to {Path.GetFileName(destination)}.";
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) status.Text = ex.Message; }
            finally { if (!token.IsCancellationRequested) controls.IsEnabled = true; }
        }
        import.Click += async (_, _) => await TransferFile(true);
        export.Click += async (_, _) => await TransferFile(false);
        Reload(0, "Each change can be undone after closing this window.");
        await dialog.ShowDialog(this);
    }
}

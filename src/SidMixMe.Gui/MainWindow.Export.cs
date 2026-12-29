using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Files;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal Task<AudioExportOptions?> ChooseExport(string path)
    {
        Window dialog = PanelWindow("Audio export", 510);
        var form = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 14, 0) };
        TextBox Field(string label, string value = "", int length = 200)
        {
            var box = new TextBox { Name = "Tag" + label, Text = value, MaxLength = length, [Grid.ColumnProperty] = 1 };
            form.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("68,*"), Children =
                {
                    new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, box
                }
            });
            return box;
        }
        var title = Field("Title", Path.GetFileNameWithoutExtension(path));
        var artist = Field("Artist");
        var album = Field("Album");
        var year = Field("Year", "", 4);
        var cue = new CheckBox { Content = "CUE sheet for the mix", Name = "WriteCue" };
        var times = new CheckBox { Content = "Timestamp list for chapters (.txt)", Name = "WriteTimes" };
        var tracks = new CheckBox { Content = "Also export each edited tune as a separate file", Name = "WriteTracks" };
        var estimate = new TextBlock { FontWeight = FontWeight.SemiBold };
        void Estimate()
        {
            string ext = Path.GetExtension(path);
            double size = AudioExportOptions.EstimatedMiB(_document.Mix, ext, tracks.IsChecked == true);
            estimate.Text = $"{ext.TrimStart('.').ToUpperInvariant()}   ·   {TimelineView.Clock(_document.Player.Plan.Length, false)}   ·   about {size:N1} MiB";
        }
        tracks.IsCheckedChanged += (_, _) => Estimate();
        Estimate();
        form.Children.Add(cue);
        form.Children.Add(times);
        form.Children.Add(tracks);
        form.Children.Add(new TextBlock
        {
            Text = "Separate tunes retain cuts, effects and fades. Companion files use the mix name and never replace existing files.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft), FontSize = 12
        });
        var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Bad) };
        year.TextChanged += (_, _) => error.IsVisible = false;
        var start = new Button { Content = "Export", Classes = { "accent" }, IsDefault = true };
        start.Click += (_, _) =>
        {
            string date = year.Text?.Trim() ?? "";
            if (date.Length > 0 && (date.Length != 4 || !date.All(char.IsAsciiDigit)))
            {
                (error.Text, error.IsVisible) = ("Use four digits for the year or leave it empty.", true);
                year.Focus();
                return;
            }
            var tags = new AudioTags(title.Text?.Trim() ?? "", artist.Text?.Trim() ?? "", album.Text?.Trim() ?? "", date);
            dialog.Close(new AudioExportOptions(tags, cue.IsChecked == true, times.IsChecked == true, tracks.IsChecked == true));
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                estimate, new ScrollViewer { Content = form, MaxHeight = Math.Min(385, ClientSize.Height - 200) },
                error, DialogButtons(dialog, "Cancel", start)
            }
        };
        return dialog.ShowDialog<AudioExportOptions?>(this);
    }
}

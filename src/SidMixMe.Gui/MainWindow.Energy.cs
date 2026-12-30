using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private static readonly EnergyGoal?[] Curves = [null, EnergyGoal.WarmUp, EnergyGoal.Party, EnergyGoal.Festival, EnergyGoal.Wave];
    private static readonly string[] CurveNames = ["Off", "Warm-up", "Party", "Festival", "Wave", "Custom"];
    private static string EnergyName(EnergyGoal? goal) => CurveNames[Array.IndexOf(Curves, goal) is >= 0 and var i ? i : Curves.Length];

    private async void ChooseEnergy()
    {
        OptionsButton.Flyout?.Hide();
        var dialog = PanelWindow("Energy goal", 520);
        var goal = _document.Options.Energy;
        var preset = new ComboBox
        {
            Name = "EnergyPreset", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = CurveNames,
            SelectedItem = EnergyName(goal)
        };
        var chart = new EnergyChart { Height = 50 };
        var points = new Grid { ColumnDefinitions = new("80,*,54"), RowDefinitions = new("Auto,Auto,Auto,Auto,Auto") };
        var values = new Slider[5];
        bool setting = false;
        foreach (var (i, label) in new[] { "Start", "25%", "Middle", "75%", "End" }.Index())
        {
            var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var amount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var slider = values[i] = new Slider { Name = $"EnergyPoint{i}", Maximum = 100, TickFrequency = 1,
                SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, Height = 30 };
            Grid.SetRow(name, i);
            Grid.SetRow(slider, i);
            Grid.SetRow(amount, i);
            Grid.SetColumn(slider, 1);
            Grid.SetColumn(amount, 2);
            points.Children.Add(name);
            points.Children.Add(slider);
            points.Children.Add(amount);
            amount.Text = "0%";
            slider.ValueChanged += (_, _) =>
            {
                amount.Text = $"{slider.Value:0}%";
                if (setting) return;
                int Read(int n) => (int)Math.Round(values[n].Value);
                goal = new(Read(0), Read(1), Read(2), Read(3), Read(4));
                preset.SelectedIndex = Curves.Length;
                chart.Show(goal);
            };
        }
        void SetPreset()
        {
            int index = preset.SelectedIndex;
            if (index < 0) return;
            goal = index < Curves.Length ? Curves[index] : goal ?? EnergyGoal.WarmUp;
            setting = true;
            for (int i = 0; i < values.Length; i++) values[i].Value = Math.Round((goal?.At(i / 4.0) ?? 0) * 100);
            setting = false;
            points.IsEnabled = goal != null;
            chart.Show(goal);
        }
        SetPreset();
        preset.SelectionChanged += (_, _) => SetPreset();
        var apply = new Button { Content = "Apply", IsDefault = true, Classes = { "accent" } };
        apply.Click += (_, _) =>
        {
            _document.SetOptions(_document.Options with { Energy = goal });
            dialog.Close();
            Say(goal == null ? "Energy goal off." : $"{EnergyName(goal)} saved. Use Best order to preview the new sequence.");
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8, Children =
            {
                new TextBlock { Text = "Shape the set with Best order", FontWeight = FontWeight.SemiBold },
                preset, chart, points,
                new TextBlock { Text = "0% is the calmest tune in the set and 100% the busiest. Adjust any point for a custom curve. Best order keeps the opener and pinned positions.", TextWrapping = TextWrapping.Wrap },
                DialogButtons(dialog, "Cancel", apply)
            }
        } };
        await dialog.ShowDialog(this);
    }
}

internal sealed class EnergyChart : Control
{
    private static readonly Pen Target = new(Brush.Parse("#F6C678"), 1.5, DashStyle.Dash);
    private static readonly IBrush Fill = Brush.Parse(Colours.Accent);
    private EnergyGoal? _goal;
    private double?[] _values = [];

    internal void Show(EnergyGoal? goal, List<Clip>? clips = null)
    {
        _goal = goal;
        _values = clips == null ? [] : [.. clips.Select(c => EnergyGoal.Activity(c, c.Out))];
        InvalidateVisual();
    }

    internal static void DrawGoal(DrawingContext dc, Size size, EnergyGoal goal, double low, double high)
    {
        Point At(double x) => new(x * size.Width, 2 + (size.Height - 4) * (1 - low - goal.At(x) * (high - low)));
        for (int i = 0; i < 4; i++) dc.DrawLine(Target, At(i * 0.25), At((i + 1) * 0.25));
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brush.Parse("#171D29"), new Rect(Bounds.Size));
        if (_goal == null || Bounds.Height < 5) return;
        double low = _values.Min() ?? 0, high = _values.Max() ?? 1;
        for (int i = 0; i < _values.Length; i++)
        {
            if (_values[i] is not double value) continue;
            double width = Bounds.Width / _values.Length;
            double height = Math.Max(1, value * (Bounds.Height - 4));
            context.FillRectangle(Fill, new Rect(i * width, Bounds.Height - 2 - height, Math.Max(width * 0.8, 0.2), height));
        }
        DrawGoal(context, Bounds.Size, _goal, low, high);
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>
/// How the chips of a tune sound. A tune takes a while to render, so the settings are
/// tried out on the tune itself first, which starts at once, and go into the mix together.
/// </summary>
internal sealed class SoundWindow : Window
{
    private readonly MixDocument _document;
    private readonly Settings _settings;
    private readonly Clip _clip;
    private readonly DispatcherTimer _changed = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly StackPanel _details = new() { Spacing = 5 };
    private readonly List<ComboBox> _choices = [];
    private readonly List<Action> _show = [];
    private readonly Button _listen = new() { Content = "Listen" };
    private bool _showing;

    /// <summary>What the window shows now.</summary>
    internal ChipSound Sound { get; private set; }

    public SoundWindow(MixDocument document, Settings settings, Clip clip, Size available)
    {
        (_document, _settings, _clip, Sound) = (document, settings, clip, clip.Sound ?? ChipSound.Default);
        (Title, SizeToContent, CanResize) = ($"Sound of {clip.Title} - SidMixMe", SizeToContent.Height, false);
        Width = 604;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var top = new StackPanel { Spacing = 5 };
        Choice(top, "Engine", ["libresidfp, the most exact", "SIDLite, simpler and lighter"], s => (int)s.Engine, (s, i) => s with { Engine = (SoundEngine)i },
            "libresidfp computes the analogue circuits of the chip. SIDLite, which comes from cRSID by Hermit, is an alternative with a sound of its own; it has none of the settings below.");
        Choice(top, "Chip", ["As the tune wants it", "6581, the old one", "8580, the new one"], s => (int)s.Chip, (s, i) => s with { Chip = (ChipChoice)i }, "Which SID chip plays the tune.");

        Head("6581");
        Slide("Filter curve", "dark", "bright", s => s.Curve6581, (s, v) => s with { Curve6581 = v }, 0.5, "No two chips of this kind have the same filter. This runs from the darkest to the brightest.");
        Slide("Filter range", "low", "high", s => s.Range6581, (s, v) => s with { Range6581 = v }, 0.5, "How far up the filter opens.");
        Choice(_details, "Filter capacitors", ["470 pF, usual", "2200 pF, very old boards", "330 pF, Martin Galway's"], s => (int)s.Capacitors6581, (s, i) => s with { Capacitors6581 = (FilterCapacitors)i }, "The larger they are, the darker the filter.");
        Slide("Converter leakage", "none", "full", s => s.DacLeakage, (s, v) => s with { DacLeakage = v }, 1, "The converters of the 6581 are not quite straight, which gives it part of its roughness.");
        Slide("Loudness of samples", "average", "loud", s => s.Offset6581, (s, v) => s with { Offset6581 = v }, 1, "How loud samples are that are played through the volume register.");
        Switch("Strong pulse and sawtooth", s => s.StrongPulseSaw, (s, on) => s with { StrongPulseSaw = on }, "Some chips play the two waveforms together much louder.");
        Head("8580");
        Slide("Filter curve", "dark", "bright", s => s.Curve8580, (s, v) => s with { Curve8580 = v }, 0.5, "From the darkest to the brightest chip.");
        Switch("Digi boost", s => s.DigiBoost, (s, on) => s with { DigiBoost = on }, "Makes samples audible that were written for the 6581, as a well-known modification of the chip does.");
        Head("Both chips");
        Choice(_details, "Combined waveforms", ["Average", "Weak", "Strong"], s => (int)s.CombinedWaveforms, (s, i) => s with { CombinedWaveforms = (CombinedWaveforms)i }, "How strongly two waveforms chosen together act on each other.");
        Slide("Noise of the chip", "none", "strong", s => s.Noise, (s, v) => s with { Noise = (int)v }, 5, "A little of it hides the steps of the 16 bits in quiet places.", 8, 1);
        Slide("Bass cut", "1.6 Hz", "16 Hz", s => s.DcBlocker, (s, v) => s with { DcBlocker = v }, 0, "The high-pass behind the chip, which keeps clicks and pumping down.");
        Switch("Filter off", s => s.FilterOff, (s, on) => s with { FilterOff = on }, "Leaves the filter out altogether.");

        _listen.Click += (_, _) => { if (_document.Monitor.IsAuditioning) _document.Monitor.Stop(); else Listen(); };
        ToolTip.SetTip(_listen, "Play the tune from its start with these settings; changes are heard at once");
        var bottom = new WrapPanel
        {
            ItemSpacing = 8, LineSpacing = 6, MaxWidth = 540, Margin = new Thickness(0, 10, 0, 0),
            Children =
            {
                _listen,
                Act("As usual", "Back to the normal sound", () => Change(ChipSound.Default)),
                Act("For all tunes", "Give this sound to every tune of the mix", () => { _document.SetSound(_document.Mix.Clips, Sound); Close(); }),
                Act("For new tunes", "Tunes added from now on begin with this sound", () => { _settings.NewTunes = Sound.Reduced; _settings.Save(); Title = "New tunes will sound like this - SidMixMe"; }),
                Act("OK", "Give this sound to the tune (Enter)", Accept),
                Act("Cancel", "Leave the tune as it is (Esc)", Close)
            }
        };
        ((Button)bottom.Children[^2]).Classes.Add("accent");
        // Keep the engine, chip and audition controls in reach while scrolling the settings.
        var scroll = new ScrollViewer
        {
            Content = _details, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        Grid.SetRow(bottom, 2);
        Content = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"), MaxHeight = available.Height - 64,
            Margin = new Thickness(22, 14, 22, 18), Children = { top, scroll, bottom }
        };

        _changed.Tick += (_, _) => { _changed.Stop(); if (_document.Monitor.IsAuditioning) Listen(); };
        _document.Monitor.Stopped += OnStopped;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            bool open = _choices.Any(b => b.IsDropDownOpen);
            if (open || e.Key is not (Key.Escape or Key.Enter) || e.Key == Key.Enter && FocusManager?.GetFocusedElement() is Button or ComboBox)
                return;
            e.Handled = true;
            if (e.Key == Key.Enter) Accept(); else Close();
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => _listen.Focus();
        Closed += (_, _) =>
        {
            _changed.Stop();
            _document.Monitor.Stopped -= OnStopped;
            if (_document.Monitor.IsAuditioning) _document.Monitor.Stop();
        };
        Show(Sound);
    }

    private void OnStopped(string? error) => Dispatcher.UIThread.Post(() => _listen.Content = _document.Monitor.IsAuditioning ? "Stop" : "Listen");

    private void Listen()
    {
        _document.Audition(_clip.File, _clip.Song, Sound);
        _listen.Content = "Stop";
    }

    private void Accept()
    {
        _document.SetSound([_clip], Sound);
        Close();
    }

    /// <summary>Takes a setting over and lets it be heard.</summary>
    internal void Change(ChipSound sound)
    {
        if (sound == Sound)
            return;
        Show(sound);
        _changed.Stop();
        _changed.Start();
    }

    private void Show(ChipSound sound)
    {
        Sound = sound;
        _showing = true;
        foreach (Action show in _show) show();
        _details.IsEnabled = sound.Engine == SoundEngine.ReSidFp;
        _details.Opacity = _details.IsEnabled ? 1 : 0.4;
        _showing = false;
    }

    // ---- the rows ------------------------------------------------------------------

    private static Button Act(string text, string tip, Action act)
    {
        var button = new Button { Content = text, [ToolTip.TipProperty] = tip };
        button.Click += (_, _) => act();
        return button;
    }

    private void Head(string text) => _details.Children.Add(new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Foreground = Brush.Parse(Colours.Accent), Margin = new Thickness(0, 8, 0, 0) });

    private static void Row(Panel to, string name, Control control, string tip, Control? value = null)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("200,250,90"), Background = Brushes.Transparent, [ToolTip.TipProperty] = tip };
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        if (value is not null)
        {
            Grid.SetColumn(value, 2);
            row.Children.Add(value);
        }
        to.Children.Add(row);
    }

    private void Choice(Panel to, string name, string[] names, Func<ChipSound, int> get, Func<ChipSound, int, ChipSound> set, string tip)
    {
        var box = new ComboBox { ItemsSource = names, HorizontalAlignment = HorizontalAlignment.Stretch };
        _choices.Add(box);
        box.SelectionChanged += (_, _) => { if (!_showing && box.SelectedIndex >= 0) Change(set(Sound, box.SelectedIndex)); };
        _show.Add(() => box.SelectedIndex = get(Sound));
        Row(to, name, box, tip);
    }

    private void Switch(string name, Func<ChipSound, bool> get, Func<ChipSound, bool, ChipSound> set, string tip)
    {
        var box = new CheckBox { MinHeight = 0 };
        box.IsCheckedChanged += (_, _) => { if (!_showing) Change(set(Sound, box.IsChecked == true)); };
        _show.Add(() => box.IsChecked = get(Sound));
        Row(_details, name, box, tip);
    }

    private void Slide(string name, string low, string high, Func<ChipSound, double> get, Func<ChipSound, double, ChipSound> set, double normal, string tip, double most = 1, double step = 0.05)
    {
        var slider = new Slider { Maximum = most, SmallChange = step, LargeChange = step * 4, TickFrequency = step, IsSnapToTickEnabled = true };
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12 };
        slider.ValueChanged += (_, e) => { if (!_showing) Change(set(Sound, Math.Round(e.NewValue, 3))); };
        slider.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.ClickCount != 2) return;
            slider.Value = normal;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        slider.KeyDown += (_, e) => { if (e.Key == Key.D0) { slider.Value = normal; e.Handled = true; } };
        _show.Add(() =>
        {
            double value = get(Sound);
            slider.Value = value;
            text.Text = value == normal ? "usual" : value == 0 ? low : value == most ? high : most == 1 ? $"{value:P0}" : $"{value:0}";
        });
        Row(_details, name, slider, tip, text);
    }
}

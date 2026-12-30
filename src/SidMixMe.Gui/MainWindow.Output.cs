using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private Control OutputPanel(out Action refresh)
    {
        var player = _document.Player;
        static ComboBox DeviceBox(string name) => new()
        {
            Name = name, HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 210,
            ItemTemplate = new FuncDataTemplate<AudioEndpoint>((device, _) => new TextBlock
            {
                Text = device?.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 430
            })
        };
        var output = DeviceBox("OutputDevice");
        var cue = DeviceBox("HeadphoneDevice");
        var level = new Slider
        {
            Name = "HeadphoneVolume", Maximum = 100, Value = _settings.HeadphoneVolume, Width = 126,
            SmallChange = 1, LargeChange = 10, IsEnabled = _settings.HeadphoneDevice.Length > 0
        };
        var gain = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 42 };
        void Volume()
        {
            _settings.HeadphoneVolume = (int)Math.Round(level.Value);
            gain.Text = $"{_settings.HeadphoneVolume}%";
            if (_document.Monitor != player)
                _document.Monitor.MonitorGain = _settings.HeadphoneVolume / 100f;
        }
        Volume();
        level.ValueChanged += (_, _) => Volume();
        var buffer = new ComboBox
        {
            Name = "AudioBuffer", ItemsSource = Player.BufferSizes.Select(n => $"{n} ms").ToArray(),
            SelectedIndex = Player.BufferSizes.ToList().IndexOf(_settings.BufferMilliseconds), Width = 110,
            [Grid.ColumnProperty] = 1
        };
        var counts = new TextBlock
        {
            Name = "OutputCounts", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            [Grid.ColumnProperty] = 2
        };
        var info = new TextBlock { Name = "OutputStatus", TextWrapping = TextWrapping.Wrap };
        bool updating = false;
        output.SelectionChanged += (_, _) =>
        {
            if (updating || output.SelectedItem is not AudioEndpoint device) return;
            if (_document.Monitor != player) _document.Monitor.Stop();
            _settings.OutputDevice = device.Id;
            _settings.OutputDeviceName = device.Id.Length == 0 ? "" : device.Name;
            player.ConfigureOutput(device.Id, _settings.BufferMilliseconds);
        };
        cue.SelectionChanged += (_, _) =>
        {
            if (updating || cue.SelectedItem is not AudioEndpoint device) return;
            if (_document.Monitor != player) _document.Monitor.Stop();
            _settings.HeadphoneDevice = device.Id;
            _settings.HeadphoneName = device.Id.Length == 0 ? "" : device.Name;
            level.IsEnabled = device.Id.Length > 0;
            _document.ConfigureMonitor();
        };
        buffer.SelectionChanged += (_, _) =>
        {
            if (buffer.SelectedIndex < 0) return;
            _settings.BufferMilliseconds = Player.BufferSizes[buffer.SelectedIndex];
            player.ConfigureOutput(_settings.OutputDevice, _settings.BufferMilliseconds);
            _document.ConfigureMonitor();
        };

        IReadOnlyList<AudioEndpoint>? shown = null;
        long scanAt = 0;
        refresh = () =>
        {
            long now = Environment.TickCount64;
            if (now >= scanAt && (scanAt == 0 || !player.IsPlaying && !player.IsAuditioning))
            {
                player.RefreshDevices();
                scanAt = now + 2000;
            }
            var devices = player.Devices;
            bool missing = devices is not null && _settings.OutputDevice.Length > 0 &&
                !devices.Any(d => d.Id == _settings.OutputDevice);
            if (output.ItemsSource is null || shown != devices)
            {
                shown = devices;
                var name = devices?.FirstOrDefault(d => d.IsDefault)?.Name;
                var items = new List<AudioEndpoint> { new("", name is null ? "System default" : $"System default · {name}", true) };
                if (devices is not null) items.AddRange(devices);
                if (_settings.OutputDevice.Length > 0 && (missing || devices is null))
                    items.Add(new(_settings.OutputDevice, (missing ? "Unavailable · " : "") + _settings.OutputDeviceName, false));
                updating = true;
                output.ItemsSource = items;
                output.SelectedIndex = items.FindIndex(d => d.Id == _settings.OutputDevice);
                var monitors = new List<AudioEndpoint> { new("", "Use main output · stops mix", false) };
                if (devices is not null) monitors.AddRange(devices);
                if (!monitors.Any(d => d.Id == _settings.HeadphoneDevice))
                    monitors.Add(new(_settings.HeadphoneDevice, "Unavailable · " + _settings.HeadphoneName, false));
                cue.ItemsSource = monitors;
                cue.SelectedIndex = monitors.FindIndex(d => d.Id == _settings.HeadphoneDevice);
                updating = false;
            }
            counts.Text = $"Underruns {player.Underruns}  ·  Restarts {player.Reopened}";
            string? cueWarning = devices is not null && _settings.HeadphoneDevice.Length > 0
                ? Player.MonitorProblem(_settings.OutputDevice, _settings.HeadphoneDevice, devices) : null;
            bool warn = player.WaitingForOutput || missing || devices is { Count: 0 } || cueWarning is not null;
            info.Foreground = Brush.Parse(warn ? Colours.Warning : Colours.Soft);
            info.Text = cueWarning ?? (warn
                ? "No audio output. Reconnect your device or choose another output. Playback resumes automatically."
                : devices is null ? "Looking for audio devices…"
                : _settings.HeadphoneDevice.Length > 0 ? "Listen and transition previews use headphones. The mix keeps playing."
                : "Choose another device for private previews while the mix plays.");
        };
        return new Border
        {
            Background = Brush.Parse(Colours.Panel), CornerRadius = new CornerRadius(5), Padding = new Thickness(12),
            Child = new StackPanel
            {
                Spacing = 8, Children =
                {
                    new TextBlock { Text = "Audio output", FontWeight = FontWeight.SemiBold }, output,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10, Children =
                        {
                            new TextBlock { Text = "Headphones", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold },
                            level, gain
                        }
                    }, cue,
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 12, Children =
                        {
                            new TextBlock { Text = "Buffer", VerticalAlignment = VerticalAlignment.Center },
                            buffer, counts
                        }
                    },
                    info
                }
            }
        };
    }
}

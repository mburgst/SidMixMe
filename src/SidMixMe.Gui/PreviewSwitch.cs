using Avalonia.Controls;
using Avalonia.Layout;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>One control for manual or bar-synchronous A/B. The player owns the clock;
/// the badge only reports the layer that has reached the listener.</summary>
internal sealed class PreviewSwitch
{
    internal sealed record Region(Mix Mix, double From, double To, Clip Anchor);

    private readonly DraftLoop _session;
    private readonly TextBlock _badge = new() { Text = "A/B", Width = 28, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _level = new() { Name = "PreviewLevel", Content = "Match level" };
    private readonly ComboBox _interval = new()
    {
        Name = "PreviewInterval", Width = 110,
        ItemsSource = new[] { "Manual", "2 bars", "4 bars", "8 bars", "16 bars" }, SelectedIndex = 0
    };
    public StackPanel Controls { get; }
    private Region? _a, _b;
    private bool _useB;

    public PreviewSwitch(DraftLoop session)
    {
        _session = session;
        Controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _badge, _interval, _level } };
        ToolTip.SetTip(_interval, "Alternate on downbeats after the selected number of bars. Both sides need a beat grid.");
        ToolTip.SetTip(_level, "Match preview loudness without changing the mix or export.");
        session.Heard = mix =>
        {
            if (!session.Active) { _a = _b = null; _badge.Text = "A/B"; }
            else if (mix != null) _badge.Text = mix == _a?.Mix ? "A" : "B";
        };
        _interval.SelectionChanged += (_, _) => Refresh();
        _level.IsCheckedChanged += (_, _) => Refresh();
    }

    public bool HearingB => _session.HeardMix is { } heard ? heard == _b?.Mix : _useB;

    private void Refresh()
    {
        if (_session.Active && _interval.SelectedIndex >= 0)
            Play(HearingB, _a, _b);
    }

    public void Play(bool useB, Region? a, Region? b)
    {
        if ((useB ? b : a) is not { } first) return;
        (_a, _b, _useB) = (a, b, useB);
        DraftLoop.Partner? partner = null;
        if (_interval.SelectedIndex > 0 && (useB ? a : b) is { } other)
            partner = new(other.Mix, other.From, other.To, other.Anchor, 1 << _interval.SelectedIndex);
        _badge.Text = "…";
        _session.Compare(first.Mix, first.From, first.To, first.Anchor, _level.IsChecked == true, partner);
        if (_session.Active && _interval.SelectedIndex > 0 && !_session.Alternating)
        {
            _badge.Text = useB ? "B" : "A";
            _session.Status?.Invoke("Manual preview · A/B needs two audible versions with a beat grid.");
        }
    }
}

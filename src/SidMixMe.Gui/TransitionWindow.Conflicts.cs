using Avalonia.Controls;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class TransitionWindow
{
    private readonly ComboBox _regions = new() { Name = "HandoverRegions", Width = 178 };
    private readonly ComboBox _correction = new() { Name = "HandoverFix", Width = 154 };
    private IReadOnlyList<HandoverSpan> _spans = [];
    private bool _refreshing;

    private static string Description(HandoverRisk risk) => risk switch
    {
        HandoverRisk.Clear => "Good fit",
        HandoverRisk.Bass => "Bass overlap",
        HandoverRisk.Melody => "Lead overlap",
        HandoverRisk.Clash => "Strong clash",
        HandoverRisk.Timing => "Beat drift",
        _ => "Uncertain"
    };

    private void WireConflicts()
    {
        void Pick(int index)
        {
            if (_regions.SelectedIndex == index + 1) Hear();
            else _regions.SelectedIndex = index + 1;
            if (!_playing) Toggle();
        }
        void Hear()
        {
            int index = _regions.SelectedIndex - 1;
            if (index >= 0)
            {
                var span = _spans[index];
                _upper.SelectedSpan = _lower.SelectedSpan = index;
                _upper.InvalidateVisual();
                _lower.InvalidateVisual();
                string description = Description(span.Risk);
                _summary.Text = $"{description} · {TimelineView.Clock(span.From, true)} – {TimelineView.Clock(span.To, true)}";
                _summary.Foreground = TransitionWave.Highlight(span.Risk);
                ToolTip.SetTip(_summary, _summary.Text);
                _refreshing = true;
                string[] choices = span.Risk switch
                {
                    HandoverRisk.Melody => ["Melody swap", "Shorter fade", "Bass swap"],
                    HandoverRisk.Timing or HandoverRisk.Clash => ["Shorter fade", "Bass swap", "Melody swap"],
                    _ => ["Bass swap", "Melody swap", "Shorter fade"]
                };
                _correction.ItemsSource = choices.Prepend("Try fix…").Append("In +1 bar").Append("In −1 bar").ToArray();
                _correction.SelectedIndex = 0;
                _correction.IsVisible = true;
                _refreshing = false;
                // Arrow through the list silently while stopped. Clicking
                // the coloured strip also starts the preview (see Pick).
                if (_playing) Listen();
            }
            else ShowVersion(_compare);
        }
        _upper.HearSpan += Pick;
        _lower.HearSpan += Pick;
        _regions.SelectionChanged += (_, _) => { if (!_refreshing && _regions.SelectedIndex >= 0) Hear(); };
        _correction.SelectionChanged += (_, _) =>
        {
            if (_refreshing || _correction.SelectedIndex <= 0 || _correction.SelectedItem is not string fix) return;
            var settings = _compare ? _pair.To.Transition ?? _pair.To.FadeIn?.Automatic ??
                new TransitionSettings(_defaults.Bars, TransitionShape.Mixer, TransitionTempo.Match, _defaults.SwapBass) : Current;
            switch (fix)
            {
                case "Bass swap":
                    Change(settings with { SwapBass = true });
                    break;
                case "Melody swap":
                    Change(settings with { Voices = VoiceTransition.MelodySwap });
                    break;
                case "Shorter fade":
                    Change(settings with { Bars = Math.Max(1, settings.Bars / 2) });
                    break;
                default:
                    Clip source = _pair.To;
                    double start = settings.MixIn ?? Active.Clips[_toIndex].In;
                    double min = source.FadeIn?.WasIn ?? source.In, max = source.FadeOut?.From ?? source.Out;
                    var grid = Beats.Lines(source, Math.Max(min, start - 13), Math.Min(max, start + 13));
                    var direction = fix == "In +1 bar" ? grid.Where(b => b.At > start + 1e-5)
                        : grid.Where(b => b.At < start - 1e-5).Reverse();
                    double? shifted = direction.Skip(3).Select(b => (double?)b.At).FirstOrDefault();
                    if (shifted is null)
                    {
                        Notice("Need four beats in this direction.", true);
                        _correction.SelectedIndex = 0;
                        return;
                    }
                    Change(settings with { MixIn = shifted });
                    break;
            }
        };
        ToolTip.SetTip(_regions, "Choose a span and press Loop to hear it with a second before and after. Whole fade returns to A/B.");
        ToolTip.SetTip(_correction, "Try a correction in B. Apply commits the handover in one step.");
    }

    private void ShowConflicts()
    {
        _refreshing = true;
        var outgoing = Active.Clips[_fromIndex];
        var incoming = Active.Clips[_toIndex];
        _spans = [.. OverlapFit.Inspect(outgoing, incoming).Where(s => s.From < _range.To && s.To > _range.From)];
        _upper.Spans = _lower.Spans = _spans;
        _upper.SelectedSpan = _lower.SelectedSpan = -1;
        _regions.IsVisible = _spans.Count != 0;
        _correction.IsVisible = false;
        _regions.ItemsSource = _spans.Select(s => $"{Description(s.Risk)} · {s.From - incoming.Start:0.#}s")
            .Prepend("Whole fade").ToArray();
        _regions.SelectedIndex = 0;
        _refreshing = false;
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class TransitionWindow
{
    private readonly ComboBox _snap = Choice("PointSnap"), _voices = Choice("VoiceTransition");
    private readonly ComboBox _outVoice = Choice("OutgoingVoice"), _inVoice = Choice("IncomingVoice");
    private readonly NumericUpDown _mixOut = TimeBox("MixOut"), _mixIn = TimeBox("MixIn");

    private static NumericUpDown TimeBox(string name) => new()
    {
        Name = name, Minimum = 0, Increment = 0.001m, FormatString = "0.000", HorizontalAlignment = HorizontalAlignment.Stretch
    };

    internal static string VoiceName(VoiceTransition mode) => mode switch
    {
        VoiceTransition.Off => "Whole tune",
        VoiceTransition.BassFirst => "Bass First",
        VoiceTransition.DrumsOnly => "Drums Only",
        VoiceTransition.MelodySwap => "Melody Swap",
        VoiceTransition.VoiceByVoice => "Voice by Voice",
        VoiceTransition.FilterSweep => "Filter Sweep",
        _ => mode.ToString()
    };

    private Grid Points()
    {
        var suggest = new Button { Content = "Suggest" };
        var clear = new Button { Content = "Reset points" };
        _snap.ItemsSource = new[] { "Beat", "Bar", "Free" };
        _snap.SelectedIndex = 0;
        ToolTip.SetTip(_snap, "Drag a white marker or click in a waveform. Hold Shift to bypass snapping.");
        ToolTip.SetTip(suggest, "Try your cues or the measured intro, rhythm and ending for this length.");
        ToolTip.SetTip(clear, "Let this transition find its own entry and exit again.");
        ToolTip.SetTip(_mixOut, "Start of the fade on the outgoing tune, in seconds. Use the arrows to nudge by 1 ms.");
        ToolTip.SetTip(_mixIn, "Start of the fade on the incoming tune, in seconds. Use the arrows to nudge by 1 ms.");
        void Link(TransitionWave wave, NumericUpDown number, bool incoming)
        {
            wave.Cursor = new Cursor(StandardCursorType.SizeWestEast);
            ToolTip.SetTip(wave, "Click or drag to set the start. Shift bypasses snapping.\n" +
                "Click the lower strip to hear an estimate. Green fits, yellow drifts,\n" +
                "orange flags bass, purple flags leads, red a strong clash and grey uncertainty.");
            number.ValueChanged += (_, _) =>
            {
                if (_sync) return;
                double? at = number.Value is decimal value ? (double)value : null;
                Change(incoming ? Current with { MixIn = at } : Current with { MixOut = at });
            };
            wave.PointChanged += (value, free) =>
            {
                Clip clip = incoming ? _pair.To : _pair.From;
                double first = incoming ? clip.FadeIn?.WasIn ?? clip.In : Math.Max(clip.In, clip.FadeIn?.Tempo?.To ?? clip.FadeIn?.To ?? 0);
                double last = incoming ? clip.FadeOut?.Tempo?.From ?? clip.FadeOut?.From ?? clip.Out : clip.FadeOut?.WasOut ?? clip.Out;
                if (last <= first) return;
                double at = Math.Round(Math.Clamp(value, first, last), 3);
                if (!free && _snap.SelectedIndex != 2 && clip.Bpm is double bpm)
                {
                    double bar = 240 / bpm;
                    at = Beats.Lines(clip, Math.Max(first, at - bar), Math.Min(last, at + bar))
                        .Where(b => _snap.SelectedIndex == 0 || b.Number % 4 == 0)
                        .Select(b => b.At).DefaultIfEmpty(at).MinBy(beat => Math.Abs(beat - at));
                }
                Change(incoming ? Current with { MixIn = at } : Current with { MixOut = at });
            };
        }
        Link(_upper, _mixOut, false);
        Link(_lower, _mixIn, true);
        suggest.Click += (_, _) =>
        {
            var points = Blend.SuggestPoints(_pair.From, _pair.To, Current.Bars, Current.Shape == TransitionShape.HardCut);
            Change(Current with { MixOut = points.MixOut, MixIn = points.MixIn });
        };
        clear.Click += (_, _) => Change(Current with { MixOut = null, MixIn = null });
        return Row("Auto,1.3*,Auto,1.3*,Auto,1*,Auto,Auto", Label("Mix-out"), _mixOut, Label("Mix-in"), _mixIn,
            Label("Snap"), _snap, suggest, clear);
    }

    private Grid VoiceControls()
    {
        _voices.ItemsSource = Enum.GetValues<VoiceTransition>().Select(VoiceName).ToArray();
        _voices.SelectionChanged += (_, _) =>
        {
            if (_sync || _voices.SelectedIndex < 0) return;
            Change(Current with { Voices = (VoiceTransition)_voices.SelectedIndex });
        };
        _outVoice.SelectionChanged += (_, _) =>
        {
            if (!_sync && _outVoice.SelectedIndex >= 0) Change(Current with { OutVoice = _outVoice.SelectedIndex });
        };
        _inVoice.SelectionChanged += (_, _) =>
        {
            if (!_sync && _inVoice.SelectedIndex >= 0) Change(Current with { InVoice = _inVoice.SelectedIndex });
        };
        string role = "Override the suggested voice, or pick the first one for a sequence. Cyan, green and pink show the three oscillator fades.";
        ToolTip.SetTip(_outVoice, role);
        ToolTip.SetTip(_inVoice, role);
        return Row("Auto,1.5*,Auto,1*,Auto,1*", Label("SID voices"), _voices, Label("Out"), _outVoice, Label("In"), _inVoice);
    }

    private void ShowPoints(TransitionSettings settings, bool cut)
    {
        _voices.SelectedIndex = (int)settings.Voices;
        _voices.IsEnabled = !cut;
        ToolTip.SetTip(_voices, settings.Voices switch
        {
            VoiceTransition.BassFirst => "Hand the bass over first, then the remaining voices.",
            VoiceTransition.DrumsOnly => "Keep the outgoing rhythm on its own before the new tune joins it.",
            VoiceTransition.MelodySwap => "Exchange the two lead voices at the centre of the blend.",
            VoiceTransition.VoiceByVoice => "Crossfade one oscillator pair at a time.",
            VoiceTransition.Breakdown => "Drop the oscillators in sequence, then build the next tune up.",
            VoiceTransition.FilterSweep => "High-pass the outgoing tune and open the incoming low-pass filter.",
            _ => "Mix the entire tune or choose a SID-specific handover."
        });
        void Select(ComboBox box, Clip clip, int number)
        {
            int voices = Math.Clamp(clip.Tracks.Count / SidMixMe.Mixing.Clip.TracksPerChip * 3, 3, 9);
            var rendered = (_draft ?? _original).Clips[box == _inVoice ? _toIndex : _fromIndex];
            var fade = box == _inVoice ? rendered.FadeIn : rendered.FadeOut;
            double? at = fade is null ? null : (fade.From + fade.To) / 2;
            int suggestion = Math.Clamp(VoiceFade.Suggested(clip, settings.Voices, at), 1, voices);
            string label = clip.Analysis?.Roles is not null ? "Auto" : "Default";
            box.ItemsSource = Enumerable.Range(1, voices).Select(v => voices == 3 ? $"Voice {v}" : $"SID {(v - 1) / 3 + 1} · {(v - 1) % 3 + 1}")
                .Prepend($"{label} · {suggestion}").ToArray();
            box.SelectedIndex = number > voices ? 0 : number;
            box.IsEnabled = !cut && settings.Voices is not (VoiceTransition.Off or VoiceTransition.FilterSweep);
        }
        Select(_outVoice, _pair.From, settings.OutVoice);
        Select(_inVoice, _pair.To, settings.InVoice);
    }

    private void ShowTimes()
    {
        _sync = true;
        var mix = _draft ?? _original;
        Clip a = mix.Clips[_fromIndex], b = mix.Clips[_toIndex];
        ShowPoints(Current, Current.Shape == TransitionShape.HardCut);
        _mixOut.Value = (decimal)Math.Round(_choice?.MixOut ?? a.FadeOut?.From ?? a.Out, 3);
        _mixIn.Value = (decimal)Math.Round(_choice?.MixIn ?? b.FadeIn?.From ?? b.In, 3);
        _sync = false;
    }
}

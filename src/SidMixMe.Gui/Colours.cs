using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>
/// The ground is neutral, so that colour can say something: each tune has one of its
/// own, and so has each kind of curve, the same on its button and on its line.
/// </summary>
internal static class Colours
{
    public const string Ground = "#13151A", Panel = "#1C1F26", Outline = "#3A404D", Text = "#E8EBF1", Soft = "#A3ACBB", Accent = "#4CB8FF",
        Warning = "#FFC04A", Bad = "#FF6B61";

    public sealed record Tune(string Name, IBrush Wave, IBrush Dimmed, IBrush Off, IBrush Back, IBrush SelectedBack, IBrush Title);

    public static readonly Tune[] Tunes =
    [
        Of("Blue", "#5BA8FF"), Of("Orange", "#FF9F4A"), Of("Green", "#5FD38D"), Of("Pink", "#F27EB4"),
        Of("Yellow", "#E3C44A"), Of("Violet", "#A98BFF"), Of("Teal", "#45D0CF"), Of("Red", "#FF7B72")
    ];

    public static Tune OfClip(Mix mix, Clip clip) => Tunes[Math.Abs(clip.Colour ?? mix.Clips.IndexOf(clip)) % Tunes.Length];

    /// <summary>The colour fewest tunes of the mix have.</summary>
    public static int Next(Mix mix) => Enumerable.Range(0, Tunes.Length).MinBy(i => mix.Clips.Count(c => OfClip(mix, c) == Tunes[i]));

    public static Color OfMode(EditMode mode) => Color.Parse(mode switch
    {
        EditMode.Volume => "#FFE27A", EditMode.Tempo => "#5CE1FF", EditMode.Loop => "#7DF09A",
        EditMode.Bass => "#FF8A70", EditMode.Mid => "#FFC46B", EditMode.Treble => "#C9A6FF", EditMode.Filter => "#FF8FD0",
        _ => Text
    });

    private static Tune Of(string name, string colour)
    {
        Color full = Color.Parse(colour), ground = Color.Parse(Ground), grey = Color.Parse("#4A505D");
        return new Tune(name, new SolidColorBrush(full), new SolidColorBrush(Mixed(full, ground, 0.55)), new SolidColorBrush(grey),
            new SolidColorBrush(Mixed(full, ground, 0.17)), new SolidColorBrush(Mixed(full, ground, 0.30)), new SolidColorBrush(Mixed(full, Colors.White, 0.45)));
    }

    private static Color Mixed(Color a, Color b, double share)
    {
        byte Part(byte x, byte y) => (byte)Math.Round(x * share + y * (1 - share));
        return Color.FromRgb(Part(a.R, b.R), Part(a.G, b.G), Part(a.B, b.B));
    }
}

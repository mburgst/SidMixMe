using System.Text.Json.Serialization;
using SidMixMe.Files;

namespace SidMixMe.Mixing;

// Destinations belong to a batch, never to the portable project.
internal sealed record VariantProfile(string Primary, AudioExportOptions Options)
{
    internal string Formats => string.Join(" + ", Options.Extensions(Primary).Select(e => e[1..].ToUpperInvariant()));

    internal void Validate()
    {
        if (Primary is not (".wav" or ".flac" or ".mp3") || Options is not { Range: null, Separate: false } ||
            (Options.Additional & ~(AudioFormats.Wav | AudioFormats.Flac | AudioFormats.Mp3)) != 0)
            throw new InvalidDataException("Choose WAV, FLAC or MP3 for the full variant.");
        if (Options.TargetLufs is double level && !(level is >= -35 and <= -8 && level == Math.Truncate(level)))
            throw new InvalidDataException("Use a whole number from -35 to -8 LUFS.");
        if (Options.Tags is { } tags && (tags.Title.Length > 200 || tags.Artist.Length > 200 ||
            tags.Album.Length > 200 || tags.Year.Length != 0 && (tags.Year.Length != 4 || !tags.Year.All(char.IsAsciiDigit))))
            throw new InvalidDataException("Use up to 200 characters per tag and a four-digit year or no year.");
    }
}

internal sealed record MixVariant(string Name, Mix State, VariantProfile? Profile = null)
{
    // Arranged seconds diverge after a loop edit. Preserve the actual SID
    // position, and the repetition number when it still exists in the target.
    internal static double Position(Clip source, double arranged, Clip target)
    {
        double tune = source.ToTune(arranged);
        if (target.Loop is { } loop && tune >= loop.From)
        {
            double length = loop.To - loop.From;
            double repeat = tune >= loop.To ? loop.Times - 1 : 0;
            if (tune < loop.To && source.Loop is { } old && tune >= old.From && tune < old.To)
                repeat = Math.Clamp(Math.Round((arranged - tune) / (old.To - old.From)), 0, loop.Times - 1);
            tune += length * repeat;
        }
        return Math.Clamp(tune, target.In, target.Out);
    }

    public override string ToString()
    {
        var duration = TimeSpan.FromSeconds(Math.Round(Math.Min(86_399_999, AutoMix.Duration(State.Clips))));
        string formats = Profile is null ? "" : $"   ·   {Profile.Formats}";
        return $"{Name}   ·   {State.Decks.Count()} tunes   ·   {(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}{formats}";
    }
}

public sealed partial class Mix
{
    // Flat snapshots keep clip identities for comparison. No embedded audio,
    // undo stack or copies of other variants go into a variant.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool QuickMix { get; set; }

    [JsonInclude] internal List<MixVariant>? Variants { get; set; }
    [JsonIgnore] internal IEnumerable<Clip> ProjectTunes =>
        Tunes.Concat(ParkedTunes).Concat((Variants ?? []).SelectMany(v => v.State.Tunes.Concat(v.State.ParkedTunes)));

    private void ValidateVariants()
    {
        if (Variants is null) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Variants)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 64 || item.Name != item.Name.Trim() ||
                !names.Add(item.Name) || item.State is not { Variants: null })
                throw new InvalidDataException("A mix variant is invalid or nested.");
            item.Profile?.Validate();
            Validate(item.State);
        }
    }

    internal Mix WorkingCopy(bool preview = false) => new()
    {
        Version = Version, Gain = Gain, Options = Options, QuickMix = QuickMix,
        AppliedSetlist = AppliedSetlist is { } applied ? applied with { Choices = new(applied.Choices) } : null,
        ReviewedTransitions = ReviewedTransitions is null ? null : new(ReviewedTransitions),
        ReviewedAudio = ReviewedAudio is null ? null : new(ReviewedAudio),
        Clips = [.. Clips.Select(c => preview && c.Sample == null ? c : c.Copy())],
        SetlistName = SetlistName, Setlist = preview ? Setlist : [.. Setlist.Select(c => c.Copy())],
        Markers = [.. Markers], Range = Range
    };

    internal void StoreVariant(string name, bool replace = false)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 64) throw new ArgumentException("Enter a name of up to 64 characters.");
        var items = Variants ??= [];
        int index = items.FindIndex(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && !replace) throw new ArgumentException("This name already exists. Choose another or replace it.");
        var saved = new MixVariant(name, WorkingCopy(), index < 0 ? null : items[index].Profile);
        if (index < 0) items.Add(saved);
        else items[index] = saved;
    }
}

using System.Buffers.Binary;
using System.Text;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;

/// <summary>Read the finished files independently, including lengths, character
/// encodings and padding. Use only the test suite's two synthetic SIDs.</summary>
internal static class ExportChecks54
{
    private static readonly AudioTags Tags = new("Tëst " + new string('A', 70), "Renée", "Mix = 東京", "2026");
    private static readonly AudioExportOptions Extras = new(Tags, Cue: true, Tracklist: true, Separate: true);

    public static async Task Run(Action<string, bool> check)
    {
        string folder = Directory.CreateTempSubdirectory("sidmixme-export-").FullName;
        try
        {
            string PathOf(string name) => Path.Combine(folder, name);
            File.WriteAllBytes(PathOf("tone.sid"), MixChecks.Tune(beat: false));
            File.WriteAllBytes(PathOf("beat.sid"), MixChecks.Tune(beat: true));
            var first = new Clip { File = PathOf("tone.sid"), Song = 1, Title = "A/B", Author = "Jörg", Start = 0.25, Length = 2, Out = 1.25,
                Tracks = [new(), new(), new(), new()] };
            // No saved per-voice settings. A retimed export must use the default arrangement.
            var second = new Clip { File = PathOf("beat.sid"), Song = 1, Title = "Pulse", Author = "Bea", Lane = 1,
                Start = 1.25, Length = 2, In = 0.125, Out = 1.625, Speed = 1.5 };
            // Deliberately stored out of playing order. The clips overlap for 0.25 seconds.
            var mix = new Mix { Gain = 0.65, Clips = [second, first] };
            string before = mix.ToJson();
            using var stems = new StemService(C64Roms.None, Player.SampleRate);
            string wav = PathOf("Mix.wav"), flac = PathOf("Mix.flac"), mp3 = PathOf("Mix.mp3");
            string plain = PathOf("Plain.wav");
            File.WriteAllText(wav, "replace only this file");
            var progress = new List<double>();
            await MixExport.ToFile(mix, stems, wav, Extras, (stage, done) => { if (stage != "Rendering voices") progress.Add(done); }, default);
            await MixExport.ToFile(mix, stems, flac, new(Tags), null, default);
            await MixExport.ToFile(mix, stems, mp3, new(Tags), null, default);
            await MixExport.ToFile(mix, stems, plain, null, default);
            check("writing the mix and its tracks leaves the mix unchanged and reports monotonic progress",
                before == mix.ToJson() && progress is [_, .., 1] && progress.SequenceEqual(progress.Order()));
            FileChecks.Exports(check, plain, flac, mp3);
            var (tags, pcm) = Wave(wav);
            check("RIFF INFO contains all four UTF-8 fields after the exact untagged samples",
                tags == Tags && File.ReadAllBytes(plain).AsSpan(44).SequenceEqual(pcm));
            check("FLAC Vorbis comments preserve UTF-8 and embedded equals signs", Flac(flac) == Tags);
            check("ID3v2.3 text frames have a BOM and the tag size is syncsafe", Mp3(mp3) == Tags);
            string[] tracks = Directory.GetFiles(PathOf("Mix tracks")).Order().ToArray();
            check("separate tracks follow playback order and unsafe filename characters are replaced",
                tracks.Select(Path.GetFileName).SequenceEqual(["01 - A_B.wav", "02 - Pulse.wav"]));
            foreach (var (index, clip) in new[] { first, second }.Index())
            {
                var (trackTags, trackPcm) = Wave(tracks[index]);
                var single = clip.Copy();
                single.Start = 0;
                if (index == 1) single.Tracks = [new(), new(), new(), new()];
                await MixExport.ToFile(new Mix { Gain = mix.Gain, Clips = [single] }, stems, plain, null, default);
                check($"track {index + 1} has its own tags and the exact solo audio with trim, speed and master gain",
                    trackTags == (Tags with { Title = clip.Title, Artist = clip.Author })
                    && trackPcm.Length == (index == 0 ? 1.25 : 1) * Player.SampleRate * 6
                    && trackPcm.Any(b => b != 0) && File.ReadAllBytes(plain).AsSpan(44).SequenceEqual(trackPcm));
            }
            bool Estimate(string extension, bool separate, double expectedBytes) =>
                Math.Abs(AudioExportOptions.EstimatedMiB(mix, extension, separate) * 1048576 - expectedBytes) < 1;
            check("estimated sizes count the timeline once plus each trimmed, retimed track when requested",
                Estimate(".wav", false, 2.25 * Player.SampleRate * 6) && Estimate(".WAV", true, 4.5 * Player.SampleRate * 6)
                && Estimate(".mp3", true, 4.5 * 40000) && Estimate(".flac", false, 2.25 * Player.SampleRate * 6 * 0.6));
            string[] cue = File.ReadAllLines(PathOf("Mix.cue"));
            check("the exported CUE points at the chosen file and rounds the pregap and indices to CD frames",
                cue.Contains("FILE \"Mix.wav\" WAVE") && cue.Contains("    INDEX 00 00:00:00")
                && cue.Where(s => s.Contains("INDEX 01")).SequenceEqual(["    INDEX 01 00:00:19", "    INDEX 01 00:01:19"])
                && File.ReadAllLines(PathOf("Mix.txt")).SequenceEqual(["00:00 Jörg - A/B", "00:01 Bea - Pulse"]));
            Clip[] late = [new() { Start = 61.999, Title = "Intro\nend" }, new() { Start = 3661.4, Title = "\"Last\"", Author = "DJ" }];
            string longCue = ExportFiles.CueSheet(late, Tags, "a.MP3");
            check("chapter hours, introductory silence, line breaks, quotes and CUE frame rollover",
                ExportFiles.Chapters(late).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                    .SequenceEqual(["00:00 Intro", "01:01 Intro end", "01:01:01 DJ - 'Last'"])
                && longCue.Contains("FILE \"a.MP3\" MP3") && longCue.Contains("INDEX 01 01:02:00")
                && longCue.Contains("INDEX 01 61:01:30") && longCue.Contains("TITLE \"'Last'\""));
            await Preserve(check, Directory.CreateDirectory(PathOf("preserve")).FullName, mix, stems);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static async Task Preserve(Action<string, bool> check, string folder, Mix mix, StemService stems)
    {
        string FileAt(string name) => Path.Combine(folder, name);
        string main = FileAt("Old.wav"), project = FileAt("Old.sidmix");
        string[] guards = [main, main + ".tmp", project + ".tmp", FileAt(".sidmixme-other.tmp")];
        foreach (var path in guards) File.WriteAllText(path, "unchanged");
        bool Intact() => guards.All(path => File.ReadAllText(path) == "unchanged")
            && !Directory.EnumerateFileSystemEntries(folder, ".sidmixme-*").Except(guards).Any();
        bool NoExtras() => !File.Exists(FileAt("Old.cue")) && !File.Exists(FileAt("Old.txt")) && !Directory.Exists(FileAt("Old tracks"));
        using var stop = new CancellationTokenSource();
        bool cancelled = false;
        try
        {
            await MixExport.ToFile(mix, stems, main, Extras,
                (stage, _) => { if (stage.StartsWith("Writing tune", StringComparison.Ordinal)) stop.Cancel(); }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { cancelled = true; }
        check("cancelling during a separate file preserves the old mix and removes every staged file", cancelled && Intact() && NoExtras());

        var collision = Mix.FromJson(mix.ToJson());
        collision.Clips[0].Start = collision.Clips[1].Start + 0.001;
        bool failed = false;
        try { await MixExport.ToFile(collision, stems, main, Extras, null, default); }
        catch (InvalidOperationException) { failed = true; }
        check("two starts in the same CUE frame fail without publishing a partial export", failed && Intact() && NoExtras());

        using (var left = new ExportFiles(main, Extras))
        using (var right = new ExportFiles(main, Extras))
        {
            check("simultaneous exports stage independently on the destination volume",
                left.Main != right.Main && Path.GetDirectoryName(Path.GetDirectoryName(left.Main)) == folder);
            File.WriteAllText(left.Main, "new");
            File.WriteAllText(left.Track(1, "tone"), "new");
            File.WriteAllText(FileAt("Old.txt"), "arrived during export");
            failed = false;
            try { left.Finish([mix.Clips[1]], Tags, default); }
            catch (IOException) { failed = true; }
        }
        check("a late tracklist collision rolls back the CUE and preserves both existing files",
            failed && Intact() && !File.Exists(FileAt("Old.cue")) && !Directory.Exists(FileAt("Old tracks"))
            && File.ReadAllText(FileAt("Old.txt")) == "arrived during export");
        File.WriteAllText(FileAt("Old.cue"), "keep cue");
        Directory.CreateDirectory(FileAt("Old tracks"));
        File.WriteAllText(FileAt("Old tracks/keep"), "keep track");
        int refused = 0;
        foreach (var option in new AudioExportOptions[] { new(Cue: true), new(Tracklist: true), new(Separate: true) })
        {
            try { using var output = new ExportFiles(main, option); }
            catch (IOException) { refused++; }
        }
        check("existing side files and folders each prevent an overwrite", refused == 3 && Intact()
            && File.ReadAllText(FileAt("Old.cue")) == "keep cue" && File.ReadAllText(FileAt("Old.txt")) == "arrived during export"
            && File.ReadAllText(FileAt("Old tracks/keep")) == "keep track");

        File.WriteAllText(project, "replace");
        MixFile.Save(project, mix, null);
        string saved = File.ReadAllText(project);
        var expected = Mix.FromJson(mix.ToJson());
        foreach (Clip entry in expected.Tunes)
            entry.Md5 ??= MixFile.Md5Of(File.ReadAllBytes(entry.File));
        check("saving replaces only the selected mix file and fingerprints personal SIDs",
            Intact() && MixFile.Load(project, null).ToJson() == expected.ToJson());
        var broken = Mix.FromJson(mix.ToJson());
        broken.Clips[0].Out = 0;
        failed = false;
        try { MixFile.Save(project, broken, null); }
        catch (InvalidDataException) { failed = true; }
        check("invalid project data cannot damage the earlier save", failed && Intact() && File.ReadAllText(project) == saved);
        string blocked = Directory.CreateDirectory(FileAt("blocked.sidmix")).FullName;
        failed = false;
        try { MixFile.Save(blocked, mix, null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
        check("failed project rename cleans only its own unique temporary file", failed && Directory.Exists(blocked) && Intact());
    }

    private static (AudioTags Tags, byte[] Pcm) Wave(string path)
    {
        using var file = new BinaryReader(File.OpenRead(path));
        string Id() => Encoding.ASCII.GetString(file.ReadBytes(4));
        if (Id() != "RIFF" || file.ReadInt32() != file.BaseStream.Length - 8 || Id() != "WAVE") throw new InvalidDataException();
        file.BaseStream.Position = 36;
        if (Id() != "data") throw new InvalidDataException();
        var pcm = file.ReadBytes(file.ReadInt32());
        if (Id() != "LIST" || file.ReadInt32() != file.BaseStream.Length - file.BaseStream.Position || Id() != "INFO")
            throw new InvalidDataException();
        var fields = new Dictionary<string, string>();
        while (file.BaseStream.Position < file.BaseStream.Length)
        {
            string id = Id();
            int count = file.ReadInt32();
            fields.Add(id, Encoding.UTF8.GetString(file.ReadBytes(count - 1)));
            if (file.ReadByte() != 0 || (count % 2 == 1 && file.ReadByte() != 0)) throw new InvalidDataException();
        }
        return (new(fields["INAM"], fields["IART"], fields["IPRD"], fields["ICRD"]), pcm);
    }

    private static AudioTags Flac(string path)
    {
        using var file = new BinaryReader(File.OpenRead(path));
        string Text() => Encoding.UTF8.GetString(file.ReadBytes(file.ReadInt32()));
        file.BaseStream.Position = 42; // marker and STREAMINFO
        if (file.ReadByte() != 0x84) throw new InvalidDataException();
        int size = file.ReadByte() << 16 | file.ReadByte() << 8 | file.ReadByte();
        _ = Text(); // vendor
        var fields = new Dictionary<string, string>();
        for (int count = file.ReadInt32(); count > 0; count--)
        {
            var entry = Text().Split('=', 2);
            fields.Add(entry[0], entry[1]);
        }
        if (file.BaseStream.Position != 46 + size) throw new InvalidDataException();
        return new(fields["TITLE"], fields["ARTIST"], fields["ALBUM"], fields["DATE"]);
    }

    private static AudioTags Mp3(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        if (!file.AsSpan(0, 6).SequenceEqual("ID3\u0003\0\0"u8)) throw new InvalidDataException();
        int size = 0;
        foreach (byte value in file.AsSpan(6, 4))
        {
            if (value >= 128) throw new InvalidDataException();
            size = size * 128 + value;
        }
        var fields = new Dictionary<string, string>();
        int at = 10;
        while (at < 10 + size)
        {
            string id = Encoding.ASCII.GetString(file, at, 4);
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at + 4));
            if (file[at + 10] != 1 || file[at + 11] != 255 || file[at + 12] != 254) throw new InvalidDataException();
            fields.Add(id, Encoding.Unicode.GetString(file, at + 13, length - 3));
            at += 10 + length;
        }
        if (at != 10 + size || file[at] != 255) throw new InvalidDataException();
        return new(fields["TIT2"], fields["TPE1"], fields["TALB"], fields["TYER"]);
    }
}

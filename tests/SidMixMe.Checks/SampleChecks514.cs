using SidMixMe;
using SidMixMe.Files;
using SidMixMe.Library;
using SidMixMe.Mixing;

internal static class SampleChecks514
{
    internal static void Run(Action<string, bool> check, LibrarySample sample, Clip inserted)
    {
        string root = Directory.CreateDirectory(Path.Combine(AppFolders.Data, $"samples-{Guid.NewGuid():N}")).FullName;
        try
        {
            var entry = sample with { Collection = "Late night", Tags = "pulse, break" };
            var other = entry with { Name = "Another", Id = Guid.NewGuid().ToString("N"), Voice = 2 };
            string archive = Path.Combine(root, "samples.7z"), imports = Path.Combine(root, "imports");
            ProjectPackage.ExportSamples(archive, [entry, other], default).GetAwaiter().GetResult();
            var incoming = ProjectPackage.ImportSamples(archive, imports, new HashSet<string>(), default).GetAwaiter().GetResult();
            check("a portable 7z library carries one verified SID for two independent voices",
                incoming.Length == 2 && incoming[0].File != entry.File && incoming[0].File == incoming[1].File &&
                incoming[0] == entry with { File = incoming[0].File } && incoming[1] == other with { File = incoming[0].File } &&
                LibrarySample.Available(incoming, default).Length == 2 && Directory.GetFiles(imports, "*.sid", SearchOption.AllDirectories).Length == 1);

            var duplicate = ProjectPackage.ImportSamples(archive, imports, incoming.Select(e => e.Id).ToHashSet(), default).GetAwaiter().GetResult();
            check("reimport leaves existing bookmarks and sources alone", duplicate.Length == 0 && Directory.GetDirectories(imports).Length == 1);
            bool cancelled = false;
            try { ProjectPackage.ExportSamples(archive, [entry], new CancellationToken(true)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            bool invalid = false;
            try { ProjectPackage.ExportSamples(archive, [entry with { Md5 = new string('0', 32) }], default).GetAwaiter().GetResult(); }
            catch (InvalidDataException) { invalid = true; }
            check("a cancelled or changed-source library export keeps the previous archive intact",
                cancelled && invalid && ProjectPackage.ImportSamples(archive, imports, new HashSet<string> { entry.Id }, default)
                    .GetAwaiter().GetResult() is [{ Voice: 2 }]);

            string project = Path.Combine(root, "sample.sidmix");
            var mix = new Mix { Clips = [inserted.Copy()] };
            mix.StoreVariant("Different timeline");
            File.WriteAllText(project, mix.ToJson());
            var usage = SampleUsage.Read([inserted], null, [project], root, default);
            check("sample use matches voice, song and loop across projects and variants without double counting recent files",
                usage.Count(incoming[0]) == 3 && usage.Projects(entry)?.Count == 2 && usage.Count(other) == 0);

            string old = incoming[0].File, moved = Path.ChangeExtension(old, ".renamed.sid");
            File.Move(old, moved);
            File.WriteAllBytes(old, MixChecks.Tune(true, 23));
            var repaired = LibrarySample.Repair(incoming, [Path.GetDirectoryName(old)!], default);
            check("sample repair rechecks changed and renamed SIDs and relinks only exact content",
                repaired.Length == 2 && repaired.All(e => e.File == moved) &&
                LibrarySample.Repair([entry with { Md5 = new string('0', 32) }], [imports], default).Length == 0);
            VerifyIndex(check, root, entry);
        }
        finally { Directory.Delete(root, true); }
    }

    private static void VerifyIndex(Action<string, bool> check, string root, LibrarySample sample)
    {
        string catalog = Directory.CreateDirectory(Path.Combine(root, "hvsc")).FullName;
        var index = new ContentIndex(root);
        string name = Path.Combine(catalog, "moved.sid");
        File.Copy(sample.File, name);
        check("fingerprint reads a new SID", index.Fingerprint(name) == sample.Md5);
        for (int i = 1; i < 100_000; i++)
            index.Register(Path.Combine(catalog, $"Other{i}.sid"), i.ToString("x32"), 1, 200);
        index.Flush();
        var reload = new ContentIndex(root);
        SourceProblem Problem() => new("unknown.sid", sample.Md5, [sample.Song], false);
        var hit = Problem();
        int reads = ProjectRepair.SearchIndexed([hit], [catalog], reload);
        Console.WriteLine($"Content index 100000 paths, {reads} SID reads for one moved source.");
        check("100000 stored paths need one verified SID read after restart",
            reads == 1 && hit.Selection?.File == name);

        var stamp = File.GetLastWriteTimeUtc(name);
        string moved = Path.Combine(catalog, "next.sid");
        File.Move(name, moved);
        File.WriteAllBytes(name, MixChecks.Tune(true, 23));
        File.SetLastWriteTimeUtc(name, stamp);
        var next = Problem();
        ProjectRepair.SearchIndexed([next], [catalog], reload);
        check("the index rejects replaced bytes with an unchanged timestamp and finds the renamed original",
            next.Selection?.File == moved && reload.Fingerprint(name) != sample.Md5);
        var outside = Problem();
        ProjectRepair.SearchIndexed([outside], [Path.Combine(root, "no-such-root")], reload);
        check("indexed paths outside the requested roots are ignored", outside.Selection == null);
        File.WriteAllBytes(Path.Combine(root, "sid-content-v1.bin"), [1, 2]);
        var fallback = Problem();
        ProjectRepair.SearchIndexed([fallback], [catalog], new ContentIndex(root));
        check("a truncated index falls back to the same checked repair", fallback.Selection?.File == moved);
    }

    // The manual Linux comparison job can afford an actual 100k-file walk.
    // The regular --mix suite uses the same lookup against synthetic metadata.
    internal static int Benchmark()
    {
        const int count = 100_000;
        string root = Directory.CreateDirectory(Path.Combine(AppFolders.Data, $"content-{Guid.NewGuid():N}")).FullName;
        try
        {
            string catalog = Path.Combine(root, "songs");
            byte[] sid = MixChecks.Tune(true);
            for (int i = 0; i < count; i++)
            {
                string folder = Path.Combine(catalog, (i / 1000).ToString());
                if (i % 1000 == 0) Directory.CreateDirectory(folder);
                // Change only the 32-byte PSID title.
                System.Text.Encoding.ASCII.GetBytes(i.ToString("D6"), sid.AsSpan(22, 6));
                File.WriteAllBytes(Path.Combine(folder, $"{i}.sid"), sid);
            }
            string hash = MixFile.Md5Of(sid);
            SourceProblem Missing() => new("renamed.sid", hash, [1], false);
            var before = Missing();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            int cold = ProjectRepair.SearchIndexed([before], [catalog], new ContentIndex(root));
            double coldMs = timer.Elapsed.TotalMilliseconds;
            var after = Missing();
            timer.Restart();
            int warm = ProjectRepair.SearchIndexed([after], [catalog], new ContentIndex(root));
            double warmMs = timer.Elapsed.TotalMilliseconds;
            Console.WriteLine($"contentFiles={count} coldReads={cold} warmReads={warm} coldMs={coldMs:F1} warmMs={warmMs:F1}");
            return before.Selection?.Md5 == hash && before.Selection.File == after.Selection?.File &&
                cold == count && warm > 0 && warm <= cold / 10 ? 0 : 1;
        }
        finally { Directory.Delete(root, true); }
    }
}

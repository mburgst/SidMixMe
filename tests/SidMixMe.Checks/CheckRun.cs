using System.Diagnostics;
using SidMixMe;

/// <summary>
/// Keep the owner of the temporary directory outside the test process. Even a
/// failed check may still have memory-mapped stems or background writers when
/// it returns. Once the process exits, Windows has released all their handles.
/// </summary>
internal static class CheckRun
{
    private const string Worker = "SIDMIXME_CHECKS_WORKER";

    public static bool IsWorker => Environment.GetEnvironmentVariable(Worker) is { Length: > 0 } path
        && path == Environment.GetEnvironmentVariable(AppFolders.OverrideVariable);

    // The launcher owns the build until this worker exits. Each part reuses
    // the same executable but gets a fresh process, profile and audio cache.
    public static int Review(string[] args)
    {
        string[] all = ["core", "mix", "setlist", "gui"];
        string[] parts = args.Length > 2 ? args[2..] : all;
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]) || parts.Except(all).Any())
        {
            Console.Error.WriteLine("Usage: --review <output folder> [core mix setlist gui]");
            return 2;
        }

        foreach (string part in parts)
        {
            Console.WriteLine($"Checking {part}");
            string[] arguments = part switch
            {
                "core" => [Path.Combine(AppFolders.Data, "no-library")],
                "mix" => ["--mix"],
                _ => ["--" + part, Path.Combine(args[1], part)]
            };
            int result = Start(arguments);
            if (result != 0) return result;
        }
        return 0;
    }

    internal static ProcessStartInfo Prebuilt()
    {
        string host = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test host.");
        var start = new ProcessStartInfo(host) { UseShellExecute = false };
        // CI uses "dotnet SidMixMe.Checks.dll". Local runs can use the executable.
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(CheckRun).Assembly.Location);
        return start;
    }

    public static int Start(string[] args, Func<string, ProcessStartInfo>? build = null)
    {
        DirectoryInfo run = Directory.CreateTempSubdirectory("sidmixme-checks-");
        int result = 1;
        try
        {
            var start = build?.Invoke(run.FullName) ?? Prebuilt();
            foreach (string arg in args)
                start.ArgumentList.Add(arg);

            // Redirect both the app profile and nested CreateTempSubdirectory calls.
            foreach (string key in new[] { Worker, AppFolders.OverrideVariable, "TEMP", "TMP", "TMPDIR" })
                start.Environment[key] = run.FullName;

            using var child = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the checks.");
            void Cancel(object? sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { } // The same Ctrl+C already stopped the child.
            }
            Console.CancelKeyPress += Cancel;
            try
            {
                child.WaitForExit();
                result = child.ExitCode;
            }
            finally { Console.CancelKeyPress -= Cancel; }
        }
        finally
        {
            if (!Remove(run) && result == 0) result = 1;
        }
        return result;
    }

    private static bool Remove(DirectoryInfo run)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                run.Delete(recursive: true);
                return true;
            }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 6)
                {
                    Console.Error.WriteLine($"FAIL  Could not remove {run.FullName}: {e.Message}");
                    return false;
                }
                Thread.Sleep(50 << attempt);
            }
        }
    }
}

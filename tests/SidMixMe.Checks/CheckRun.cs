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

    private static ProcessStartInfo Prebuilt()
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

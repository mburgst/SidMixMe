using System.Diagnostics;
using System.Reflection;

// Keep the build of the worker and both of its project references inside the
// directory owned by this invocation. Nothing shared is cleaned by name.
if (CheckRun.IsWorker)
    throw new InvalidOperationException("The checks build produced another launcher.");

Assembly launcher = Assembly.GetExecutingAssembly();
string project = launcher.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ChecksProject").Value!;
string configuration = launcher.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;

return CheckRun.Start(args, folder =>
{
    var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
    {
        ArgumentList =
        {
            "run", "--project", project, "--configuration", configuration,
            "--no-launch-profile", "--disable-build-servers",
            "--artifacts-path", Path.Combine(folder, "build"), "--"
        }
    };
    return start;
});

using Avalonia;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal static class Program
{
    internal static Task<Settings>? Startup { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--export", { } mix, { } wav])
            return Export(mix, wav);
        Startup = Task.Run(Settings.Load);
        LinuxFonts.BindHarfBuzz();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Writes a mix as WAV, FLAC, MP3 or packed project without opening a window.</summary>
    private static int Export(string mix, string wav)
    {
        try
        {
            using var stems = new StemService(MixDocument.FindRoms(), Player.SampleRate);
            string? hvsc = Settings.Load().HvscFolder;
            Mix loaded = MixFile.Load(ProjectPackage.IsPackage(mix) ? ProjectPackage.Import(mix) : mix, hvsc);
            if (ProjectPackage.IsPackage(wav))
                ProjectPackage.Export(wav, loaded, hvsc);
            else
                MixExport.ToFile(loaded, stems, wav, null, default).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<GuiApp>().UsePlatformDetect().WithInterFont().LogToTrace();
}

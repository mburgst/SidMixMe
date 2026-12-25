using Avalonia;

namespace SidMixMe.Gui;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        LinuxFonts.BindHarfBuzz();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<GuiApp>().UsePlatformDetect().WithInterFont().LogToTrace();
}

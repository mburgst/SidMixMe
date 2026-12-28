using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace SidMixMe.Gui;

internal sealed partial class GuiApp : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(desktop.Args?.FirstOrDefault(File.Exists));
            if (window.Screens.Primary is { } screen)
                window.FitToScreen(screen.WorkingArea.Size.ToSize(screen.Scaling));
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}

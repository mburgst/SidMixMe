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
            var window = new MainWindow(desktop.Args?.FirstOrDefault(File.Exists), Program.Startup?.GetAwaiter().GetResult());
            // An X11 desktop can have displays but no designated primary or window manager.
            // Keep the compact XAML defaults if the platform supplies no usable geometry.
            var screen = window.Screens.Primary ?? window.Screens.All.FirstOrDefault();
            if (screen is not null)
            {
                var area = screen.WorkingArea.Intersect(screen.Bounds);
                if (area.Width <= 0 || area.Height <= 0) area = screen.Bounds;
                window.FitToScreen(area.Size.ToSize(screen.Scaling));
            }
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}

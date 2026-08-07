using System;
using Avalonia;

namespace DesktopPet;

/// <summary>
/// Native entry point. Kept minimal so the Avalonia AppBuilder can be
/// configured before any UI, DI, or logging subsystem spins up.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}

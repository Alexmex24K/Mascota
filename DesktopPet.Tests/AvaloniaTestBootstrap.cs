namespace DesktopPet.Tests;

internal static class AvaloniaTestBootstrap
{
    private static readonly object Gate = new();
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        lock (Gate)
        {
            if (_initialized)
            {
                return;
            }

            if (Avalonia.Application.Current is null)
            {
                DesktopPet.Program.BuildAvaloniaApp().SetupWithoutStarting();
            }

            _initialized = true;
        }
    }
}

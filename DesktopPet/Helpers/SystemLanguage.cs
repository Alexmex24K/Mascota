using System.Runtime.InteropServices;

namespace DesktopPet.Helpers;

/// <summary>
/// Reads the OS UI language directly via Win32 rather than CultureInfo — the project
/// builds with InvariantGlobalization, which makes CultureInfo report the invariant
/// culture regardless of the system's actual language.
/// </summary>
public static partial class SystemLanguage
{
    private const int LangSpanish = 0x0A;

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();

    public static bool IsSpanish => (GetUserDefaultUILanguage() & 0x3FF) == LangSpanish;

    public static string ExitLabel => IsSpanish ? "Salir" : "Exit";
}

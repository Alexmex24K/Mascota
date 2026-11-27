using System;
using System.Globalization;
using System.Text;

namespace DesktopPet.Core.Assistant;

/// <summary>
/// Detects when a user prompt refers to something currently visible on screen so the assistant
/// captures a screenshot automatically without requiring an extra click every time.
/// </summary>
public static class ScreenVisionIntent
{
    private static readonly string[] Phrases =
    {
        "en pantalla",
        "en mi pantalla",
        "en la pantalla",
        "esta pantalla",
        "mi pantalla",
        "la pantalla",
        "ves esto",
        "que ves",
        "ves aqui",
        "ves ahi",
        "mira esto",
        "mira aqui",
        "mira ahi",
        "mira mi",
        "mira la",
        "lee esto",
        "que dice aqui",
        "que dice ahi",
        "que pone aqui",
        "que pone ahi",
        "este error",
        "ese error",
        "esta ventana",
        "esta imagen",
        "esta foto",
        "este codigo",
        "este texto",
        "este video",
        "esta cancion",
        "esta pagina",
        "este sitio",
        "sobre esto",
        "explicame esto",
        "resumeme esto",
        "que es esto",
        "de que trata",
        "traduce esto",
        "que estoy viendo",
        "que tengo abierto",
        "captura",
        "screenshot",
        "on screen",
        "my screen",
        "this screen",
        "look at this",
        "what do you see",
        "what does this say",
        "this error",
        "this window",
    };

    public static bool NeedsScreen(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return false;
        }

        var normalized = RemoveDiacritics(prompt).ToLowerInvariant();
        foreach (var phrase in Phrases)
        {
            if (normalized.Contains(phrase, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string RemoveDiacritics(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}

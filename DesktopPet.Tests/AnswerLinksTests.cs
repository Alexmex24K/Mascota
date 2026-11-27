using DesktopPet.Core.Assistant;
using Xunit;

namespace DesktopPet.Tests;

public sealed class AnswerLinksTests
{
    [Fact]
    public void Extract_MarkdownLink_CollapsesToLabelAndReturnsLink()
    {
        var (body, link) = AnswerLinks.Extract("Puedes verlo en [la documentación](https://learn.microsoft.com/dotnet).");

        Assert.Equal("Puedes verlo en la documentación.", body);
        Assert.NotNull(link);
        Assert.Equal("https://learn.microsoft.com/dotnet", link!.Url);
        Assert.Equal("Abrir learn.microsoft.com en el navegador", link.Label);
    }

    [Fact]
    public void Extract_StandaloneSourceLine_StripsLineAndExtractsUrl()
    {
        var input = "El pulpo tiene tres corazones.\nFuente: https://www.nationalgeographic.com/animals/octopus.";

        var (body, link) = AnswerLinks.Extract(input);

        Assert.Equal("El pulpo tiene tres corazones.", body);
        Assert.NotNull(link);
        Assert.Equal("https://www.nationalgeographic.com/animals/octopus", link!.Url);
        Assert.Equal("Abrir nationalgeographic.com en el navegador", link.Label);
    }

    [Fact]
    public void Extract_UnsafeScheme_ReturnsNullLink()
    {
        var (_, link) = AnswerLinks.Extract("Abre [archivo](file:///C:/Windows/win.ini) o [js](javascript:alert(1)).");

        Assert.Null(link);
    }

    [Fact]
    public void SearchFor_ShortQuestion_QuotesQuestionInLabel()
    {
        var link = AnswerLinks.SearchFor("pulpo morado", "https://example.com/?q={0}");

        Assert.Equal("https://example.com/?q=pulpo%20morado", link.Url);
        Assert.Equal("Buscar \"pulpo morado\" en el navegador", link.Label);
    }

    [Fact]
    public void SearchFor_LongQuestion_UsesGenericLabel()
    {
        var longQuestion = new string('a', 60);
        var link = AnswerLinks.SearchFor(longQuestion, "https://example.com/?q={0}");

        Assert.Equal("Buscar el tema completo en el navegador", link.Label);
    }
}

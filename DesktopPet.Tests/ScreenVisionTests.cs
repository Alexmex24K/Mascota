using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopPet.Tests;

public sealed class ScreenVisionTests
{
    private sealed class CapturingHttpHandler : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var json = """{"choices":[{"message":{"content":"Veo un editor de codigo."}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }

    [Theory]
    [InlineData("¿Qué ves en mi pantalla?", true)]
    [InlineData("Mira este error por favor", true)]
    [InlineData("lee esto que dice ahí", true)]
    [InlineData("What do you see on screen?", true)]
    [InlineData("Cuantos corazones tiene un pulpo?", false)]
    [InlineData("Resume la segunda guerra mundial", false)]
    public void NeedsScreen_DetectsVisualPromptsAccurately(string prompt, bool expected)
    {
        Assert.Equal(expected, ScreenVisionIntent.NeedsScreen(prompt));
    }

    [Fact]
    public async Task AskAsync_WithImageDataUrl_SendsOpenAiMultimodalImageUrlPayload()
    {
        var handler = new CapturingHttpHandler();
        var envName = "VISIONTEST_API_KEY";
        Environment.SetEnvironmentVariable(envName, "fake-key");
        try
        {
            var settings = new AssistantProviderSettings
            {
                Name = "visiontest",
                BaseUrl = "https://api.example.invalid/v1",
                Model = "gemini-3.5-flash-lite",
                MaxTokens = 1000,
            };
            var provider = new OpenAiCompatibleProvider(
                settings,
                new ApiKeyStore(NullLogger<ApiKeyStore>.Instance),
                new HttpClient(handler),
                TimeSpan.FromSeconds(5),
                NullLogger.Instance);

            var result = await provider.AskAsync(
                Array.Empty<ChatTurn>(),
                "Que ves en pantalla?",
                "data:image/png;base64,iVBORw0KGgo=",
                CancellationToken.None);

            Assert.Equal(AskOutcome.Answered, result.Outcome);
            Assert.NotNull(handler.LastBody);
            Assert.Contains("\"type\":\"image_url\"", handler.LastBody);
            Assert.Contains("data:image/png;base64,iVBORw0KGgo=", handler.LastBody);
            Assert.Contains("\"type\":\"text\"", handler.LastBody);
        }
        finally
        {
            Environment.SetEnvironmentVariable(envName, null);
        }
    }
}

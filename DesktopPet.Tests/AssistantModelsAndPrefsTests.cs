using System;
using System.IO;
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

public sealed class AssistantModelsAndPrefsTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    [Fact]
    public async Task ListModelsAsync_Gemini_KeepsOnlyGemini4AndTop3Lightweight()
    {
        var json = """
        {
          "data": [
            { "id": "models/gemini-4-carbon" },
            { "id": "models/gemini-4-hydrogen" },
            { "id": "models/gemini-4-neon" },
            { "id": "models/gemini-3.5-flash-lite" },
            { "id": "models/gemini-3.8-flash" },
            { "id": "models/gemini-3.1-flash-lite" },
            { "id": "models/gemini-2.5-flash" },
            { "id": "models/gemini-2.5-pro" },
            { "id": "models/gemini-2.0-flash" },
            { "id": "models/text-embedding-004" },
            { "id": "models/imagen-3.0-generate-002" },
            { "id": "models/veo-2.0-generate-001" }
          ]
        }
        """;

        var settings = new AssistantProviderSettings
        {
            Name = "gemini",
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
            Model = "gemini-2.5-flash",
        };
        var provider = new OpenAiCompatibleProvider(
            settings,
            new ApiKeyStore(NullLogger<ApiKeyStore>.Instance),
            new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            }))),
            TimeSpan.FromSeconds(2),
            NullLogger.Instance);

        var models = await provider.ListModelsAsync("fake-gemini-key", CancellationToken.None);

        Assert.Equal(
            [
                "gemini-4-hydrogen",
                "gemini-4-neon",
                "gemini-4-carbon",
                "gemini-3.5-flash-lite",
                "gemini-3.8-flash",
                "gemini-3.1-flash-lite",
            ],
            models);
    }

    [Fact]
    public void AssistantPrefsStore_SavesAndReappliesModelAndReasoningEffort()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"desktoppet-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var provider = new AssistantProviderSettings { Name = "gemini", Model = "gemini-2.5-flash", ReasoningEffort = "" };
            var store = new AssistantPrefsStore(NullLogger<AssistantPrefsStore>.Instance, tempFile);
            store.Save(provider, "gemini-2.5-pro", "high");

            var reloaded = new AssistantPrefsStore(NullLogger<AssistantPrefsStore>.Instance, tempFile);
            var freshSettings = new AssistantSettings
            {
                Providers = [new AssistantProviderSettings { Name = "gemini", Model = "gemini-2.5-flash", ReasoningEffort = "" }],
            };
            reloaded.ApplyTo(freshSettings);

            Assert.Equal("gemini-2.5-pro", freshSettings.Providers[0].Model);
            Assert.Equal("high", freshSettings.Providers[0].ReasoningEffort);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}

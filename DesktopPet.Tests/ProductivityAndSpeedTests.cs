using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Input;
using DesktopPet.Core.Rendering;
using DesktopPet.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopPet.Tests;

public sealed class ProductivityAndSpeedTests
{
    private sealed class SseHttpHandler : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var sse =
                "data: {\"choices\":[{\"delta\":{\"content\":\"<think>plan\"}}]}\n\n" +
                "data: {\"choices\":[{\"delta\":{\"content\":\"</think>Hola \"}}]}\n\n" +
                "data: {\"choices\":[{\"delta\":{\"content\":\"mundo!\"}}]}\n\n" +
                "data: [DONE]\n\n";

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8),
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return response;
        }
    }

    [Fact]
    public void ExtractStreamDelta_AndStripLiveThinkBlock_HandleSseCorrectly()
    {
        Assert.Equal("Hola", OpenAiCompatibleProvider.ExtractStreamDelta("data: {\"choices\":[{\"delta\":{\"content\":\"Hola\"}}]}"));
        Assert.Null(OpenAiCompatibleProvider.ExtractStreamDelta("data: [DONE]"));
        Assert.Null(OpenAiCompatibleProvider.ExtractStreamDelta(": keepalive"));

        Assert.Equal(string.Empty, OpenAiCompatibleProvider.StripLiveThinkBlock("<think>razonando todavia"));
        Assert.Equal("Respuesta final", OpenAiCompatibleProvider.StripLiveThinkBlock("<think>razonando</think> Respuesta final"));
        Assert.Equal("Directo", OpenAiCompatibleProvider.StripLiveThinkBlock("  Directo"));
    }

    [Fact]
    public async Task AskStreamAsync_StreamsVisibleTokensAndAppliesMinimalEffortInFastMode()
    {
        var handler = new SseHttpHandler();
        const string envName = "STREAMTEST_API_KEY";
        Environment.SetEnvironmentVariable(envName, "fake-key");
        try
        {
            var settings = new AssistantProviderSettings
            {
                Name = "streamtest",
                BaseUrl = "https://api.example.invalid/v1",
                Model = "gemini-3.5-flash-lite",
                ReasoningEffort = "medium",
                MaxTokens = 2048,
            };
            var provider = new OpenAiCompatibleProvider(
                settings,
                new ApiKeyStore(NullLogger<ApiKeyStore>.Instance),
                new HttpClient(handler),
                TimeSpan.FromSeconds(5),
                NullLogger.Instance);

            var partials = new List<string>();
            var result = await provider.AskStreamAsync(
                Array.Empty<ChatTurn>(),
                "Saluda",
                null,
                text => partials.Add(text),
                CancellationToken.None,
                fastMode: true);

            Assert.Equal(AskOutcome.Answered, result.Outcome);
            Assert.Equal("Hola mundo!", result.Answer);
            Assert.Equal(new[] { "Hola ", "Hola mundo!" }, partials);
            Assert.NotNull(handler.LastBody);
            Assert.Contains("\"stream\":true", handler.LastBody);
            Assert.Contains("\"reasoning_effort\":\"minimal\"", handler.LastBody);
        }
        finally
        {
            Environment.SetEnvironmentVariable(envName, null);
        }
    }

    [Fact]
    public void ResolveEffectiveEffort_UsesLowForGemini4And38FlashAndMinimalForFlashLite()
    {
        Assert.Equal("low", OpenAiCompatibleProvider.ResolveEffectiveEffort("gemini-4-hydrogen", "medium", fastMode: true));
        Assert.Equal("low", OpenAiCompatibleProvider.ResolveEffectiveEffort("gemini-3.8-flash", "medium", fastMode: true));
        Assert.Equal("minimal", OpenAiCompatibleProvider.ResolveEffectiveEffort("gemini-3.5-flash-lite", "medium", fastMode: true));
        Assert.Equal("low", OpenAiCompatibleProvider.ResolveEffectiveEffort("gemini-4-hydrogen", "low", fastMode: false));
        Assert.Equal(string.Empty, OpenAiCompatibleProvider.ResolveEffectiveEffort("gemini-4-hydrogen", "", fastMode: true));
    }

    [Fact]
    public void ResolveEffectiveModel_AndFallback_RouteGemini4ToFastFlashLite()
    {
        Assert.Equal("gemini-3.5-flash-lite", OpenAiCompatibleProvider.ResolveEffectiveModel("gemini", "gemini-4-hydrogen", fastMode: true));
        Assert.Equal("gemini-4-hydrogen", OpenAiCompatibleProvider.ResolveEffectiveModel("gemini", "gemini-4-hydrogen", fastMode: false));
        Assert.Equal("gemini-3.5-flash-lite", OpenAiCompatibleProvider.ResolveFallbackModel("gemini", "gemini-4-hydrogen", null));
        Assert.Equal("gemini-3.8-flash", OpenAiCompatibleProvider.ResolveFallbackModel("gemini", "gemini-3.5-flash-lite", null));
        Assert.Null(OpenAiCompatibleProvider.ResolveFallbackModel("openrouter", "meta-llama/llama-3.3-70b-instruct:free", null));
    }

    [Fact]
    public void EncodeBgraToJpegDataUrl_DownscalesTo1024AndProducesValidJpeg()
    {
        var pixels = new byte[1600 * 900 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xAA;
            pixels[i + 1] = 0x57;
            pixels[i + 2] = 0x8E;
            pixels[i + 3] = 0x00;
        }

        var dataUrl = Win32ScreenCaptureService.EncodeBgraToJpegDataUrl(
            pixels, 1600, 900, out var dstW, out var dstH, out var jpegBytes);

        Assert.Equal(1024, dstW);
        Assert.Equal(576, dstH);
        Assert.True(jpegBytes > 200);
        Assert.StartsWith("data:image/jpeg;base64,", dataUrl);
        var bytes = Convert.FromBase64String(dataUrl["data:image/jpeg;base64,".Length..]);
        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xD8, bytes[1]);
    }

    [Theory]
    [InlineData("Alt+Space", true, "Alt+Space")]
    [InlineData("ctrl + shift + p", true, "Ctrl+Shift+P")]
    [InlineData("Ctrl+F9", true, "Ctrl+F9")]
    [InlineData("Space", false, "")]
    [InlineData("P", false, "")]
    [InlineData("", false, "")]
    public void HotkeySpec_TryParseAndFormat_ValidatesModifiers(string input, bool expectedOk, string expectedFormatted)
    {
        var ok = HotkeySpec.TryParse(input, out var spec);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedFormatted, spec.Format());
        }
    }

    [Fact]
    public void ReminderIntentParser_ParsesLocalCommandsAndIgnoresGeneralQuestions()
    {
        var r1 = ReminderIntentParser.Parse("Avísame en 15 min revisar el horno");
        Assert.Equal(ReminderCommandKind.AddReminder, r1.Kind);
        Assert.Equal(TimeSpan.FromMinutes(15), r1.Duration);
        Assert.Equal("revisar el horno", r1.Label);

        var r2 = ReminderIntentParser.Parse("pon un pomodoro de 30 min");
        Assert.Equal(ReminderCommandKind.StartPomodoroWork, r2.Kind);
        Assert.Equal(TimeSpan.FromMinutes(30), r2.Duration);

        var r3 = ReminderIntentParser.Parse("cancela el pomodoro");
        Assert.Equal(ReminderCommandKind.CancelPomodoro, r3.Kind);

        var r4 = ReminderIntentParser.Parse("¿Qué es la técnica pomodoro?");
        Assert.Equal(ReminderCommandKind.None, r4.Kind);
    }

    [Fact]
    public void ConversationStore_StartNewThread_ResetsActiveContextWithoutErasingHistory()
    {
        var store = new ConversationStore(20, NullLogger<ConversationStore>.Instance);
        store.Clear();
        store.Append(ChatTurn.FromUser("Pregunta vieja"));
        store.Append(ChatTurn.FromAssistant("Respuesta vieja"));
        Assert.Equal(2, store.RecentContext(8, 5000).Count);

        store.StartNewThread();
        Assert.Empty(store.RecentContext(8, 5000));
        Assert.Equal(2, store.All.Count);

        store.Append(ChatTurn.FromUser("Tema nuevo"));
        Assert.Single(store.RecentContext(8, 5000));
        Assert.Equal("Tema nuevo", store.RecentContext(8, 5000)[0].Content);
        Assert.Equal(3, store.All.Count);
        store.Clear();
    }

    [Fact]
    public void PetThemePalette_RemapBgraPixels_RemapsAllFiveNativeColorsAndPreservesAlpha()
    {
        var classic = PetThemePalette.Classic;
        var coral = PetThemePalette.Coral;

        // 6 pixels: transparent + the 5 native octopus colors (BGRA)
        byte[] src =
        {
            0, 0, 0, 0,
            classic.Ink.B, classic.Ink.G, classic.Ink.R, 255,
            classic.Shadow.B, classic.Shadow.G, classic.Shadow.R, 255,
            classic.Main.B, classic.Main.G, classic.Main.R, 255,
            classic.Accent.B, classic.Accent.G, classic.Accent.R, 255,
            classic.Light.B, classic.Light.G, classic.Light.R, 255,
        };

        var dst = PetThemePalette.RemapBgraPixels(src, coral);

        // Pixel 0 stays transparent
        Assert.Equal(0, dst[3]);
        // Pixel 3 (Main) became Coral.Main
        Assert.Equal(coral.Main.B, dst[12]);
        Assert.Equal(coral.Main.G, dst[13]);
        Assert.Equal(coral.Main.R, dst[14]);
        Assert.Equal(255, dst[15]);
        // Pixel 4 (Accent) became Coral.Accent
        Assert.Equal(coral.Accent.B, dst[16]);
        Assert.Equal(coral.Accent.G, dst[17]);
        Assert.Equal(coral.Accent.R, dst[18]);
    }

    [Fact]
    public void SpriteAtlasLoader_LoadsCompanionMusicAtlasAndRemapsBothPalettes()
    {
        AvaloniaTestBootstrap.EnsureInitialized();

        var config = new ConfigurationService(NullLogger<ConfigurationService>.Instance);
        config.Load();
        var loader = new SpriteAtlasLoader(NullLogger<SpriteAtlasLoader>.Instance);
        var atlas = loader.Load(config.Animations);

        Assert.True(atlas.HasMusicAtlas);
        Assert.Equal(224, atlas.Bitmap.PixelSize.Width);
        Assert.Equal(224, atlas.Bitmap.PixelSize.Height);

        var baseNormal = atlas.GetBitmap(musicActive: false);
        var baseMusic = atlas.GetBitmap(musicActive: true);
        Assert.NotSame(baseNormal, baseMusic);
        Assert.Equal(baseNormal.PixelSize, baseMusic.PixelSize);

        atlas.ApplyPalette(PetThemePalette.Coral);
        var coralNormal = atlas.GetBitmap(musicActive: false);
        var coralMusic = atlas.GetBitmap(musicActive: true);
        Assert.NotSame(baseNormal, coralNormal);
        Assert.NotSame(baseMusic, coralMusic);
        Assert.NotSame(coralNormal, coralMusic);

        atlas.ApplyPalette(PetThemePalette.Classic);
        Assert.Same(baseNormal, atlas.GetBitmap(musicActive: false));
        Assert.Same(baseMusic, atlas.GetBitmap(musicActive: true));
    }
}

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

public sealed class OpenAiCompatibleProviderTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private static OpenAiCompatibleProvider CreateProvider(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder,
        TimeSpan? timeout = null)
    {
        var settings = new AssistantProviderSettings
        {
            Name = "test-provider",
            BaseUrl = "https://api.example.invalid/v1",
            Model = "test-model",
            MaxTokens = 100,
        };
        var keys = new ApiKeyStore(NullLogger<ApiKeyStore>.Instance);
        var http = new HttpClient(new StubHttpHandler(responder));
        return new OpenAiCompatibleProvider(settings, keys, http, timeout ?? TimeSpan.FromSeconds(2), NullLogger.Instance);
    }

    [Fact]
    public async Task TryKeyAsync_ValidJsonWithThinkBlock_StripsThinkAndReturnsAnswer()
    {
        var json = """{"choices":[{"message":{"content":"<think>razonamiento interno</think>\nHola mundo"}}]}""";
        var provider = CreateProvider((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }));

        var result = await provider.TryKeyAsync("fake-key", CancellationToken.None);

        Assert.Equal(AskOutcome.Answered, result.Outcome);
        Assert.Equal("Hola mundo", result.Answer);
    }

    [Fact]
    public async Task TryKeyAsync_Html200Response_ReturnsRejectedInsteadOfThrowing()
    {
        var provider = CreateProvider((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body>Portal cautivo</body></html>", Encoding.UTF8, "text/html"),
        }));

        var result = await provider.TryKeyAsync("fake-key", CancellationToken.None);

        Assert.Equal(AskOutcome.Rejected, result.Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, AskOutcome.Rejected)]
    [InlineData(HttpStatusCode.Forbidden, AskOutcome.Rejected)]
    [InlineData(HttpStatusCode.NotFound, AskOutcome.BadRequest)]
    [InlineData(HttpStatusCode.BadRequest, AskOutcome.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError, AskOutcome.Unreachable)]
    public async Task TryKeyAsync_HttpErrors_MapToExpectedOutcome(HttpStatusCode status, AskOutcome expected)
    {
        var provider = CreateProvider((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent("{\"error\":\"detail\"}", Encoding.UTF8, "application/json"),
        }));

        var result = await provider.TryKeyAsync("fake-key", CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task TryKeyAsync_CallerCancelled_RethrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var provider = CreateProvider(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.TryKeyAsync("fake-key", cts.Token));
    }
}

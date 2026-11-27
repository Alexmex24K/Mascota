using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopPet.Tests;

public sealed class AnswerLinkValidatorTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private sealed class StubProvider(string answer) : IAssistantProvider
    {
        public string Name => "stub";
        public bool IsConfigured => true;
        public Task<AskResult> AskAsync(System.Collections.Generic.IReadOnlyList<ChatTurn> context, string prompt, CancellationToken token)
            => Task.FromResult(AskResult.Answered(answer));
    }

    private sealed class StubConfig : IConfigurationService
    {
        public PetSettings Settings { get; } = new();
        public BehaviourConfig Behaviour { get; } = new();
        public AnimationSheetConfig Animations { get; } = new();
        public void Load() { }
    }

    private sealed class FixedValidator(bool result) : IAnswerLinkValidator
    {
        public Task<bool> IsReachableAsync(string url, CancellationToken token) => Task.FromResult(result);
    }

    [Fact]
    public async Task IsReachableAsync_Head200_ReturnsTrue()
    {
        var http = new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var validator = new AnswerLinkValidator(http, NullLogger<AnswerLinkValidator>.Instance);

        Assert.True(await validator.IsReachableAsync("https://example.com/page", CancellationToken.None));
    }

    [Fact]
    public async Task IsReachableAsync_Head405ThenGet200_ReturnsTrue()
    {
        var http = new HttpClient(new StubHttpHandler((req, _) =>
        {
            var code = req.Method == HttpMethod.Head ? HttpStatusCode.MethodNotAllowed : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(code));
        }));
        var validator = new AnswerLinkValidator(http, NullLogger<AnswerLinkValidator>.Instance);

        Assert.True(await validator.IsReachableAsync("https://example.com/no-head", CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.Gone, false)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    public async Task IsReachableAsync_StatusCodes_MatchPolicy(HttpStatusCode status, bool expected)
    {
        var http = new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(status))));
        var validator = new AnswerLinkValidator(http, NullLogger<AnswerLinkValidator>.Instance);

        Assert.Equal(expected, await validator.IsReachableAsync("https://example.com/test", CancellationToken.None));
    }

    [Fact]
    public async Task IsReachableAsync_NetworkError_ReturnsFalse()
    {
        var http = new HttpClient(new StubHttpHandler((_, _) => throw new HttpRequestException("DNS failure")));
        var validator = new AnswerLinkValidator(http, NullLogger<AnswerLinkValidator>.Instance);

        Assert.False(await validator.IsReachableAsync("https://nonexistent.invalid/x", CancellationToken.None));
    }

    [Fact]
    public async Task AssistantService_UnreachableCitedUrl_FallsBackToSearchLink()
    {
        var store = new ConversationStore(10, NullLogger<ConversationStore>.Instance);
        var service = new AssistantService(
            [new StubProvider("Los pulpos tienen 3 corazones.\nhttps://dead.invalid/octopus")],
            store,
            new StubConfig(),
            new FixedValidator(false),
            NullLogger<AssistantService>.Instance);

        var answer = await service.AskAsync("cuantos corazones tiene un pulpo", CancellationToken.None);

        Assert.True(answer.Ok);
        Assert.True(answer.LinkWasVerified);
        Assert.NotNull(answer.VerifiedLink);
        Assert.StartsWith("https://www.google.com/search?q=", answer.VerifiedLink!.Url);
        Assert.Equal("Los pulpos tienen 3 corazones.", answer.Text);
    }
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopPet.Core.Assistant;

/// <summary>Why an attempt at one provider ended, so the chain knows whether trying the next is worth it.</summary>
public enum AskOutcome
{
    /// <summary>Got an answer.</summary>
    Answered,

    /// <summary>No key configured for this provider, so it was skipped without a request.</summary>
    NotConfigured,

    /// <summary>The key itself was refused: wrong, revoked, or out of quota. 401 or 403.</summary>
    Rejected,

    /// <summary>Reached and authenticated, but the request was wrong — most often a model that no longer exists. Says nothing about the key.</summary>
    BadRequest,

    /// <summary>Never heard from: timeout, DNS failure, connection refused, 5xx.</summary>
    Unreachable,
}

public sealed record AskResult(AskOutcome Outcome, string? Answer, string? Detail)
{
    public static readonly AskResult NotConfigured = new(AskOutcome.NotConfigured, null, null);

    public static AskResult Answered(string answer) => new(AskOutcome.Answered, answer, null);

    public static AskResult Rejected(string detail) => new(AskOutcome.Rejected, null, detail);

    public static AskResult BadRequest(string detail) => new(AskOutcome.BadRequest, null, detail);

    public static AskResult Unreachable(string detail) => new(AskOutcome.Unreachable, null, detail);
}

/// <summary>
/// One place that can answer a prompt. Implementations never throw — every failure comes back as
/// an <see cref="AskOutcome"/> so <see cref="AssistantService"/> can decide whether to fall
/// through to the next provider in the configured order.
/// </summary>
public interface IAssistantProvider
{
    /// <summary>Short name as written in <c>assistant.providers</c> and in the logs.</summary>
    string Name { get; }

    /// <summary>True when this provider has the credentials it needs to be worth calling.</summary>
    bool IsConfigured { get; }

    Task<AskResult> AskAsync(IReadOnlyList<ChatTurn> context, string prompt, CancellationToken token);

    /// <summary>Multimodal overload accepting an optional base64 image data URL of the user's screen.</summary>
    Task<AskResult> AskAsync(IReadOnlyList<ChatTurn> context, string prompt, string? imageDataUrl, CancellationToken token)
        => AskAsync(context, prompt, token);

    /// <summary>
    /// Streaming overload that invokes <paramref name="onPartialAnswer"/> as visible reply text
    /// arrives from the model. Providers without SSE support fall back cleanly to <see cref="AskAsync"/>.
    /// </summary>
    Task<AskResult> AskStreamAsync(
        IReadOnlyList<ChatTurn> context,
        string prompt,
        string? imageDataUrl,
        Action<string> onPartialAnswer,
        CancellationToken token,
        bool fastMode = false)
        => AskAsync(context, prompt, imageDataUrl, token);
}

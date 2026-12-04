using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Assistant;

/// <summary>
/// A reply on its way to the bubble. <paramref name="Question"/> rides along so that an answer too
/// long for the frame can offer a search for what was actually asked, rather than the bubble having
/// to invent a topic from the truncated text. When <paramref name="LinkWasVerified"/> is true,
/// <paramref name="VerifiedLink"/> has already been extracted and reachability-checked.
/// </summary>
public sealed record AssistantAnswer(
    bool Ok,
    string Text,
    string? ProviderName,
    string Question = "",
    AnswerLink? VerifiedLink = null,
    bool LinkWasVerified = false,
    AnswerLink? PendingLink = null,
    double ElapsedSeconds = 0);

/// <summary>
/// Asks the configured providers in order until one answers, remembers both halves of the
/// exchange, and hands back something the bubble can always display — including when nothing
/// worked, since a pet that silently ignores a question is worse than one that admits it failed.
/// </summary>
public sealed class AssistantService
{
    private readonly IReadOnlyList<IAssistantProvider> _providers;
    private readonly ConversationStore _store;
    private readonly AssistantSettings _settings;
    private readonly IAnswerLinkValidator _linkValidator;
    private readonly IScreenCaptureService? _screenCapture;
    private readonly ILogger<AssistantService> _logger;

    public AssistantService(
        IEnumerable<IAssistantProvider> providers,
        ConversationStore store,
        IConfigurationService config,
        IAnswerLinkValidator linkValidator,
        ILogger<AssistantService> logger,
        IScreenCaptureService? screenCapture = null)
    {
        _providers = providers.ToArray();
        _store = store;
        _settings = config.Settings.Assistant;
        _linkValidator = linkValidator;
        _screenCapture = screenCapture;
        _logger = logger;

        var configured = _providers.Where(p => p.IsConfigured).Select(p => p.Name).ToArray();
        if (configured.Length == 0)
        {
            // Built from the configured list rather than hardcoded, so the advice cannot drift out
            // of step with which providers actually exist.
            var expected = string.Join(" / ", _providers.Select(p => $"{p.Name.ToUpperInvariant()}_API_KEY"));
            // Information, not Warning: having no key is the normal state of a fresh install, not
            // a fault. At Warning it was the first thing in every new user's log and read like
            // something had gone wrong on first run.
            _logger.LogInformation(
                "Assistant has no usable provider: no API key yet. Connect from the chat slot, or set {Expected}.",
                expected.Length == 0 ? "an API key" : expected);
        }
        else
        {
            _logger.LogInformation("Assistant provider order: {Order}", string.Join(" then ", configured));
        }
    }

    public ConversationStore History => _store;

    /// <summary>The first provider in the configured order — the one the login window signs into.</summary>
    public IAssistantProvider? Primary => _providers.Count > 0 ? _providers[0] : null;

    /// <summary>
    /// Checks a key against the live service before it is trusted, so a bad one is caught while
    /// the user is still looking at the field they typed it into rather than surfacing later as
    /// an unexplained failure in a bubble.
    /// </summary>
    public async Task<AskResult> TryKeyAsync(string providerName, string key, CancellationToken token)
    {
        var provider = _providers.FirstOrDefault(p => string.Equals(p.Name, providerName, StringComparison.OrdinalIgnoreCase));

        if (provider is not OpenAiCompatibleProvider openAi)
        {
            return AskResult.Rejected("proveedor desconocido");
        }

        return await openAi.TryKeyAsync(key, token);
    }

    /// <summary>Queries the provider's <c>/models</c> endpoint using either the candidate key or the stored key.</summary>
    public async Task<IReadOnlyList<string>> ListModelsAsync(string providerName, string apiKey, CancellationToken token)
    {
        var provider = _providers.FirstOrDefault(p => string.Equals(p.Name, providerName, StringComparison.OrdinalIgnoreCase));
        if (provider is not OpenAiCompatibleProvider openAi)
        {
            return Array.Empty<string>();
        }

        return await openAi.ListModelsAsync(apiKey, token);
    }

    /// <summary>True when at least one provider has a key, so the UI can say why nothing will happen.</summary>
    public bool IsUsable => _providers.Any(p => p.IsConfigured);

    /// <summary>Warms up the primary configured provider's TLS/HTTP2 connection in the background.</summary>
    public async Task WarmUpAsync(CancellationToken token)
    {
        var active = _providers.FirstOrDefault(p => p.IsConfigured);
        if (active is OpenAiCompatibleProvider openAi)
        {
            await openAi.WarmUpConnectionAsync(token);
        }
    }

    /// <summary>
    /// Validates a candidate link asynchronously after the answer bubble is already on screen so
    /// slow websites never delay showing the assistant's text.
    /// </summary>
    public async Task<AnswerLink> ValidateLinkAsync(AnswerLink candidate, string prompt, CancellationToken token)
    {
        var reachable = await _linkValidator.IsReachableAsync(candidate.Url, token);
        return reachable
            ? candidate
            : AnswerLinks.SearchFor(prompt, _settings.SearchUrlTemplate);
    }

    public async Task<AssistantAnswer> AskStreamAsync(
        string prompt,
        Action<string, string>? onPartialAnswer,
        CancellationToken token,
        bool includeScreen = false,
        bool fastMode = false)
    {
        var started = DateTime.UtcNow;
        prompt = prompt.Trim();
        if (prompt.Length == 0)
        {
            return new AssistantAnswer(false, "No escribiste nada.", null);
        }

        if (!IsUsable)
        {
            return new AssistantAnswer(false, "Todavia no me has conectado. Pulsa el engranaje del cajon para hacerlo.", null);
        }

        string? imageDataUrl = null;
        if ((includeScreen || ScreenVisionIntent.NeedsScreen(prompt)) && _screenCapture is not null)
        {
            imageDataUrl = await Task.Run(() => _screenCapture.CaptureScreenDataUrl(), token);
            if (imageDataUrl is not null)
            {
                _logger.LogInformation("Attached screen capture to assistant prompt");
            }
        }

        var context = _store.RecentContext(_settings.ContextTurns, _settings.ContextCharBudget);
        _logger.LogDebug("Streaming ask with {Count} remembered messages (screen={HasScreen}, fast={Fast})", context.Count, imageDataUrl is not null, fastMode);

        var failures = new List<string>();

        foreach (var provider in _providers)
        {
            token.ThrowIfCancellationRequested();

            var result = await provider.AskStreamAsync(
                context,
                prompt,
                imageDataUrl,
                partial => onPartialAnswer?.Invoke(partial, provider.Name),
                token,
                fastMode);

            switch (result.Outcome)
            {
                case AskOutcome.Answered when result.Answer is not null:
                {
                    var elapsed = (DateTime.UtcNow - started).TotalSeconds;
                    _logger.LogInformation("{Provider} streamed answer ({Chars} chars in {Sec:F2}s)", provider.Name, result.Answer.Length, elapsed);
                    _store.Append(ChatTurn.FromUser(prompt));
                    _store.Append(ChatTurn.FromAssistant(result.Answer));

                    var (body, candidateLink) = AnswerLinks.Extract(result.Answer);
                    var displayText = body.Length > 0 ? body : result.Answer.Trim();
                    return new AssistantAnswer(
                        Ok: true,
                        Text: displayText,
                        ProviderName: provider.Name,
                        Question: prompt,
                        VerifiedLink: null,
                        LinkWasVerified: candidateLink is null,
                        PendingLink: candidateLink,
                        ElapsedSeconds: elapsed);
                }

                case AskOutcome.NotConfigured:
                    break;

                default:
                    failures.Add($"{provider.Name}: {result.Detail}");
                    _logger.LogWarning("{Provider} did not answer — {Detail}", provider.Name, result.Detail);
                    break;
            }
        }

        _logger.LogWarning("No provider answered. {Failures}", string.Join(" | ", failures));
        return new AssistantAnswer(false, "No pude responder ahora mismo. Inténtalo en un momento.", null);
    }

    public async Task<AssistantAnswer> AskAsync(string prompt, CancellationToken token, bool includeScreen = false)
    {
        prompt = prompt.Trim();
        if (prompt.Length == 0)
        {
            return new AssistantAnswer(false, "No escribiste nada.", null);
        }

        if (!IsUsable)
        {
            return new AssistantAnswer(false, "Todavia no me has conectado. Pulsa el engranaje del cajon para hacerlo.", null);
        }

        string? imageDataUrl = null;
        if ((includeScreen || ScreenVisionIntent.NeedsScreen(prompt)) && _screenCapture is not null)
        {
            imageDataUrl = _screenCapture.CaptureScreenDataUrl();
            if (imageDataUrl is not null)
            {
                _logger.LogInformation("Attached screen capture to assistant prompt");
            }
        }

        var context = _store.RecentContext(_settings.ContextTurns, _settings.ContextCharBudget);
        _logger.LogDebug("Asking with {Count} remembered messages as context (screen={HasScreen})", context.Count, imageDataUrl is not null);

        var failures = new List<string>();

        foreach (var provider in _providers)
        {
            token.ThrowIfCancellationRequested();

            var result = await provider.AskAsync(context, prompt, imageDataUrl, token);

            switch (result.Outcome)
            {
                case AskOutcome.Answered when result.Answer is not null:
                    _logger.LogInformation("{Provider} answered in {Chars} characters", provider.Name, result.Answer.Length);
                    _store.Append(ChatTurn.FromUser(prompt));
                    _store.Append(ChatTurn.FromAssistant(result.Answer));

                    var (body, candidateLink) = AnswerLinks.Extract(result.Answer);
                    AnswerLink? verifiedLink = null;
                    if (candidateLink is not null)
                    {
                        var reachable = await _linkValidator.IsReachableAsync(candidateLink.Url, token);
                        verifiedLink = reachable
                            ? candidateLink
                            : AnswerLinks.SearchFor(prompt, _settings.SearchUrlTemplate);
                    }

                    var displayText = body.Length > 0 ? body : result.Answer.Trim();
                    return new AssistantAnswer(true, displayText, provider.Name, prompt, verifiedLink, LinkWasVerified: true);

                case AskOutcome.NotConfigured:
                    // Silent: an unconfigured provider is a deliberate gap, not a fault worth reporting.
                    break;

                default:
                    failures.Add($"{provider.Name}: {result.Detail}");
                    _logger.LogWarning("{Provider} did not answer — {Detail}", provider.Name, result.Detail);
                    break;
            }
        }

        // Nothing worked. The question is deliberately not recorded: remembering a prompt with no
        // reply would poison the context of the next attempt with a dangling turn.
        _logger.LogWarning("No provider answered. {Failures}", string.Join(" | ", failures));
        return new AssistantAnswer(false, "No pude responder ahora mismo. Inténtalo en un momento.", null);
    }
}

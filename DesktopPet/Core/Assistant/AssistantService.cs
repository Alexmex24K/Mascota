using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopPet.Core.Actions;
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
    private const int MaxAgentSteps = 4;

    private const string AgentToolsCatalogPrompt =
        "Tienes acceso a herramientas seguras en el PC Windows del usuario. " +
        "SOLO si el usuario te pide actuar en su PC, investigar algo actual en internet, leer/buscar/organizar archivos, subir a la nube, manejar ventanas/portapapeles o reproducir musica, emite UNA etiqueta al final con el formato exacto [[TOOL:nombre|{\"clave\":\"valor\"}]] (si es una pregunta normal de conversacion, responde directo sin etiqueta).\n" +
        "Herramientas disponibles:\n" +
        "- web_search_read {\"query\":\"...\"} (busca en internet y te devuelve resultados reales para explicar)\n" +
        "- fetch_webpage {\"url\":\"https://...\"} (lee el contenido de una pagina web)\n" +
        "- open_url {\"url\":\"https://...\"} (abre una pagina en el navegador del usuario)\n" +
        "- web_search_open {\"query\":\"...\"} (abre Google en el navegador)\n" +
        "- spotify_play {\"query\":\"...\"} | youtube_play {\"query\":\"...\"} | media_control {\"action\":\"play|pause|next|prev\"} | volume_control {\"mode\":\"set|up|down|mute|unmute\",\"level\":\"50\"}\n" +
        "- open_app {\"name\":\"...\"} | open_folder {\"folder\":\"downloads|documents|desktop|pictures|onedrive|wifi|bluetooth|display|sound\"} | compose_email {\"to\":\"...\",\"subject\":\"...\",\"body\":\"...\"}\n" +
        "- list_windows {} | window_control {\"mode\":\"focus|minimize|maximize\",\"title\":\"...\"}\n" +
        "- clipboard_read {} | clipboard_write {\"text\":\"...\"}\n" +
        "- list_directory {\"folder\":\"downloads|documents|desktop|onedrive\"} | find_files {\"query\":\"...\",\"folder\":\"\"} | search_in_files {\"query\":\"...\",\"folder\":\"\"} | read_text_file {\"path\":\"...\"} | reveal_in_explorer {\"path\":\"...\"}\n" +
        "- write_text_file {\"path\":\"Escritorio/nota.md\",\"content\":\"...\"} | file_organize {\"operation\":\"create_folder|copy|move\",\"source\":\"...\",\"destination\":\"...\"}\n" +
        "- cloud_upload {\"file\":\"nombre_o_ruta\",\"cloud\":\"OneDrive|Google Drive|Dropbox|Mega\"}\n" +
        "- system_vitals {} | take_screenshot {} | lock_screen {} | run_cli_command {\"command\":\"...\"}\n" +
        "Cuando recibas [RESULTADO HERRAMIENTA], usalo para completar el siguiente paso (si hace falta otra herramienta) o dar la respuesta final clara y breve al usuario sin etiquetas.";

    private readonly IReadOnlyList<IAssistantProvider> _providers;
    private readonly ConversationStore _store;
    private readonly AssistantSettings _settings;
    private readonly IAnswerLinkValidator _linkValidator;
    private readonly IScreenCaptureService? _screenCapture;
    private readonly IDesktopActionExecutor? _actionExecutor;
    private readonly ILogger<AssistantService> _logger;

    public AssistantService(
        IEnumerable<IAssistantProvider> providers,
        ConversationStore store,
        IConfigurationService config,
        IAnswerLinkValidator linkValidator,
        ILogger<AssistantService> logger,
        IScreenCaptureService? screenCapture = null,
        IDesktopActionExecutor? actionExecutor = null)
    {
        _providers = providers.ToArray();
        _store = store;
        _settings = config.Settings.Assistant;
        _linkValidator = linkValidator;
        _screenCapture = screenCapture;
        _actionExecutor = actionExecutor;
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
        bool fastMode = false,
        Func<ActionConfirmationRequest, Task<bool>>? confirmAsync = null,
        Action<string>? onToolStatus = null)
    {
        var started = DateTime.UtcNow;
        prompt = prompt.Trim();
        if (prompt.Length == 0)
        {
            return new AssistantAnswer(false, "No escribiste nada.", null);
        }

        // Fast-path 0 ms local execution for direct unambiguous Windows commands (Spotify, YouTube,
        // volume, media, apps, windows, vitals, screenshots, lock screen) without spending an API call.
        if (_actionExecutor is { CommandsEnabled: true })
        {
            var localAction = DesktopCommandParser.ParseLocal(prompt);
            if (localAction is not null)
            {
                onToolStatus?.Invoke(_actionExecutor.GetProgressLabel(localAction));
                var localResult = await _actionExecutor.ExecuteAsync(localAction, confirmAsync, token);
                var elapsedLocal = (DateTime.UtcNow - started).TotalSeconds;
                return new AssistantAnswer(
                    Ok: localResult.Ok || localResult.UserCancelled,
                    Text: localResult.Summary,
                    ProviderName: "pulpo",
                    Question: prompt,
                    LinkWasVerified: true,
                    ElapsedSeconds: elapsedLocal);
            }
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

        var workingContext = new List<ChatTurn>(_store.RecentContext(_settings.ContextTurns, _settings.ContextCharBudget));
        var toolsEnabled = _actionExecutor is { CommandsEnabled: true };
        if (toolsEnabled)
        {
            workingContext.Insert(0, new ChatTurn("system", AgentToolsCatalogPrompt, DateTime.UtcNow));
        }

        var currentPrompt = prompt;
        string? currentImage = imageDataUrl;
        string? lastProviderName = null;
        var executedSteps = new List<string>();

        for (var step = 0; step < MaxAgentSteps; step++)
        {
            var (ok, rawAnswer, providerName, failures) = await AskProvidersStreamOnceAsync(
                workingContext,
                currentPrompt,
                currentImage,
                onPartialAnswer,
                token,
                fastMode);

            if (!ok || rawAnswer is null)
            {
                if (executedSteps.Count > 0)
                {
                    return new AssistantAnswer(true, string.Join("\n", executedSteps), lastProviderName ?? "pulpo", prompt, LinkWasVerified: true, ElapsedSeconds: (DateTime.UtcNow - started).TotalSeconds);
                }

                _logger.LogWarning("No provider answered. {Failures}", string.Join(" | ", failures));
                return new AssistantAnswer(false, "No pude responder ahora mismo. Inténtalo en un momento.", null);
            }

            lastProviderName = providerName;
            currentImage = null; // Attach screenshot only on step 0.

            var cleanedText = DesktopCommandParser.ExtractAiToolCall(rawAnswer, out var toolAction);
            if (!toolsEnabled || toolAction is null || _actionExecutor is null)
            {
                return FinalizeStreamedAnswer(prompt, cleanedText.Length > 0 ? cleanedText : rawAnswer, providerName!, started);
            }

            // Execute the requested tool and feed its observation back if the AI needs to inspect/explain it.
            onToolStatus?.Invoke(_actionExecutor.GetProgressLabel(toolAction));
            var toolResult = await _actionExecutor.ExecuteAsync(toolAction, confirmAsync, token);
            executedSteps.Add(toolResult.Summary);

            if (toolResult.UserCancelled)
            {
                return FinalizeStreamedAnswer(prompt, toolResult.Summary, "pulpo", started);
            }

            // Single-step fire-and-forget actions with an already-written user reply finish in 1 round-trip!
            if (cleanedText.Length > 0 && IsFireAndForget(toolAction.Kind) && toolResult.Ok)
            {
                return FinalizeStreamedAnswer(prompt, cleanedText, providerName!, started);
            }

            if (step == MaxAgentSteps - 1)
            {
                var finalMsg = cleanedText.Length > 0 ? $"{cleanedText}\n{toolResult.Summary}" : toolResult.Summary;
                return FinalizeStreamedAnswer(prompt, finalMsg, providerName!, started);
            }

            // Continue the multi-step reasoning loop with the real tool observation.
            workingContext.Add(ChatTurn.FromUser(currentPrompt));
            workingContext.Add(ChatTurn.FromAssistant(rawAnswer));
            var observation = string.IsNullOrWhiteSpace(toolResult.ObservationForAi) ? toolResult.Summary : toolResult.ObservationForAi;
            currentPrompt = $"[RESULTADO HERRAMIENTA {toolAction.Kind} | ok={toolResult.Ok}]\n{observation}\n\nSi necesitas otra herramienta para completar la peticion, emítela ahora; si ya tienes todo, responde claramente al usuario sin ninguna etiqueta [[TOOL:...]].";
        }

        return FinalizeStreamedAnswer(prompt, string.Join("\n", executedSteps), lastProviderName ?? "pulpo", started);
    }

    private AssistantAnswer FinalizeStreamedAnswer(string originalPrompt, string finalAnswer, string providerName, DateTime started)
    {
        var elapsed = (DateTime.UtcNow - started).TotalSeconds;
        _logger.LogInformation("{Provider} completed answer ({Chars} chars in {Sec:F2}s)", providerName, finalAnswer.Length, elapsed);
        _store.Append(ChatTurn.FromUser(originalPrompt));
        _store.Append(ChatTurn.FromAssistant(finalAnswer));

        var (body, candidateLink) = AnswerLinks.Extract(finalAnswer);
        var displayText = body.Length > 0 ? body : finalAnswer.Trim();
        return new AssistantAnswer(
            Ok: true,
            Text: displayText,
            ProviderName: providerName,
            Question: originalPrompt,
            VerifiedLink: null,
            LinkWasVerified: candidateLink is null,
            PendingLink: candidateLink,
            ElapsedSeconds: elapsed);
    }

    private async Task<(bool Ok, string? Answer, string? ProviderName, List<string> Failures)> AskProvidersStreamOnceAsync(
        IReadOnlyList<ChatTurn> context,
        string prompt,
        string? imageDataUrl,
        Action<string, string>? onPartialAnswer,
        CancellationToken token,
        bool fastMode)
    {
        var failures = new List<string>();

        foreach (var provider in _providers)
        {
            token.ThrowIfCancellationRequested();

            var result = await provider.AskStreamAsync(
                context,
                prompt,
                imageDataUrl,
                partial =>
                {
                    if (onPartialAnswer is null) return;
                    var visible = DesktopCommandParser.StripLiveToolTag(partial);
                    if (!string.IsNullOrWhiteSpace(visible))
                    {
                        onPartialAnswer(visible, provider.Name);
                    }
                },
                token,
                fastMode);

            switch (result.Outcome)
            {
                case AskOutcome.Answered when result.Answer is not null:
                    return (true, result.Answer, provider.Name, failures);

                case AskOutcome.NotConfigured:
                    break;

                default:
                    failures.Add($"{provider.Name}: {result.Detail}");
                    _logger.LogWarning("{Provider} did not answer — {Detail}", provider.Name, result.Detail);
                    break;
            }
        }

        return (false, null, null, failures);
    }

    private static bool IsFireAndForget(DesktopActionKind kind) => kind is
        DesktopActionKind.SpotifyPlay or
        DesktopActionKind.YoutubePlay or
        DesktopActionKind.MediaControl or
        DesktopActionKind.VolumeControl or
        DesktopActionKind.OpenApp or
        DesktopActionKind.OpenFolder or
        DesktopActionKind.OpenUrl or
        DesktopActionKind.WebSearchOpen or
        DesktopActionKind.ComposeEmail or
        DesktopActionKind.RevealInExplorer or
        DesktopActionKind.LockScreen or
        DesktopActionKind.TakeScreenshot;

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

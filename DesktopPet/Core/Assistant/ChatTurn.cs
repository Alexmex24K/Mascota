using System;

namespace DesktopPet.Core.Assistant;

/// <summary>One line of the conversation, as stored on disk and as replayed back to the model.</summary>
/// <param name="Role">"user" or "assistant" — the wire values every OpenAI-compatible endpoint expects.</param>
public sealed record ChatTurn(string Role, string Content, DateTime TimestampUtc)
{
    public const string User = "user";
    public const string Assistant = "assistant";

    public static ChatTurn FromUser(string content) => new(User, content, DateTime.UtcNow);

    public static ChatTurn FromAssistant(string content) => new(Assistant, content, DateTime.UtcNow);
}

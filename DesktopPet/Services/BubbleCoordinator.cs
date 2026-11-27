using System;
using DesktopPet.Core.Behaviour;

namespace DesktopPet.Services;

/// <summary>
/// Coordinates the two speech bubbles that share the anchor above the pet's head
/// (<see cref="UI.MusicBubbleWindow"/> and <see cref="UI.AssistantBubbleWindow"/>) so they never
/// draw on top of each other and never release the pet's "stand still for bubble" pause while the
/// other bubble is still on screen.
///
/// The assistant always wins over the now-playing bubble: an answer is something the user
/// explicitly asked for, whereas a track change is ambient. If the music bubble is already up
/// when an answer arrives, it retracts cleanly; if a track changes while an answer is being read,
/// the music bubble skips showing rather than painting over the prose.
/// </summary>
public sealed class BubbleCoordinator
{
    private readonly IBehaviourEngine _behaviour;
    private bool _assistantActive;
    private bool _musicActive;

    public BubbleCoordinator(IBehaviourEngine behaviour)
    {
        _behaviour = behaviour;
    }

    public bool IsAssistantActive => _assistantActive;
    public bool IsMusicActive => _musicActive;

    /// <summary>Raised when the assistant needs the space above the pet and the music bubble is currently up.</summary>
    public event Action? DismissMusicRequested;

    /// <summary>Claims the bubble slot for an assistant answer, dismissing the music bubble if visible.</summary>
    public void BeginAssistant()
    {
        if (!_assistantActive)
        {
            _assistantActive = true;
            _behaviour.PauseForBubble();
        }

        if (_musicActive)
        {
            DismissMusicRequested?.Invoke();
        }
    }

    /// <summary>Releases the assistant's claim once its retract animation finishes.</summary>
    public void EndAssistant()
    {
        if (!_assistantActive)
        {
            return;
        }

        _assistantActive = false;
        _behaviour.ResumeFromBubble();
    }

    /// <summary>
    /// Attempts to claim the bubble slot for a track announcement. Returns <see langword="false"/>
    /// while an assistant answer is on screen so ambient music never obscures what the user is reading.
    /// </summary>
    public bool TryBeginMusic()
    {
        if (_assistantActive)
        {
            return false;
        }

        if (!_musicActive)
        {
            _musicActive = true;
            _behaviour.PauseForBubble();
        }

        return true;
    }

    /// <summary>Releases the music bubble's claim once its retract animation finishes.</summary>
    public void EndMusic()
    {
        if (!_musicActive)
        {
            return;
        }

        _musicActive = false;
        _behaviour.ResumeFromBubble();
    }
}

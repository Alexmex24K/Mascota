namespace DesktopPet.Core.Behaviour;

/// <summary>
/// The autonomous decision-maker. Listens for the state machine finishing
/// whatever it was doing and picks the next action from a weighted,
/// cooldown-gated table — occasionally overridden by a reaction to the
/// mouse cursor.
/// </summary>
public interface IBehaviourEngine
{
    void Update(double deltaSeconds);

    /// <summary>Called when the user clicks the pet — triggers a brief idle-variety reaction.</summary>
    void NotifyClicked();

    /// <summary>
    /// True while the pet is hiding, the cursor has sat still for a while, and it's
    /// currently showing the "peek" variant instead of the depth-indexed submerge frame.
    /// Read by the render layer, which owns the actual hard either/or draw choice.
    /// </summary>
    bool IsHidePeeking { get; }

    /// <summary>
    /// Called when the now-playing bubble starts emerging: freezes the pet in its resting
    /// pose, facing whichever way it already was, for as long as the bubble is up. A no-op if
    /// the pet is currently asleep, mid proximity-reaction, or already paused for a bubble —
    /// none of those should ever be interrupted by a purely decorative bubble.
    /// </summary>
    void PauseForBubble();

    /// <summary>
    /// Called once the now-playing bubble has fully retracted: resumes whatever the pet was
    /// doing before it paused (keeps walking the same way, or just goes back to being
    /// autonomously idle) — unless something more important (sleep, a proximity reaction)
    /// already took over in the meantime, in which case this is a no-op.
    /// </summary>
    void ResumeFromBubble();
}

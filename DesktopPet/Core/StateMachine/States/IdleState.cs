using System;

namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// The restful default. Lowest priority — everything can interrupt it. When system music is
/// playing and MusicVibe is enabled, seamlessly plays the 4-frame headphones animation instead of
/// standard Idle without interfering with fleeing, hiding, jumping, or speech bubbles.
/// </summary>
public sealed class IdleState : TimedAmbientStateBase
{
    public override PetStateId Id => PetStateId.Idle;
    public override int Priority => 0;
    protected override string ClipName => "Idle";

    public override void Enter(PetContext context, StateParameters parameters)
    {
        base.Enter(context, parameters);
        if (context.IsMusicVibing)
        {
            context.Animation.PlayAuthoritative("MusicVibe");
        }
    }

    public override void Update(PetContext context, double deltaSeconds)
    {
        var desired = context.IsMusicVibing ? "MusicVibe" : "Idle";
        if (!string.Equals(context.Animation.CurrentClipName, desired, StringComparison.OrdinalIgnoreCase))
        {
            context.Animation.PlayAuthoritative(desired);
        }
    }
}

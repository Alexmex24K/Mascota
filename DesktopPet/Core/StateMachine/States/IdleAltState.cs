namespace DesktopPet.Core.StateMachine.States;

/// <summary>A second resting pose, alternated with <see cref="IdleState"/> for idle variety and reused for the click reaction.</summary>
public sealed class IdleAltState : TimedAmbientStateBase
{
    public override PetStateId Id => PetStateId.IdleAlt;
    public override int Priority => 0;
    protected override string ClipName => "IdleAlt";
}

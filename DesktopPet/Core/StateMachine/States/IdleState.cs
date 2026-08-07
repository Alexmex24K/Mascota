namespace DesktopPet.Core.StateMachine.States;

/// <summary>The restful default. Lowest priority — everything can interrupt it.</summary>
public sealed class IdleState : TimedAmbientStateBase
{
    public override PetStateId Id => PetStateId.Idle;
    public override int Priority => 0;
    protected override string ClipName => "Idle";
}

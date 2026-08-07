namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Long, high-priority rest, entered only via <see cref="PetStateMachine.ForceTransition"/>
/// when the mouse has been still for too long, and exited the same way the
/// instant it moves again — it deliberately sits outside the normal
/// weighted behaviour table and priority gate.
/// </summary>
public sealed class SleepingState : TimedAmbientStateBase
{
    public override PetStateId Id => PetStateId.Sleeping;
    public override int Priority => 60;
    protected override string ClipName => "Sleep";
}

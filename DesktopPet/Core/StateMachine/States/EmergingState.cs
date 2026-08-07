namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// The one-shot "coming back up" animation, forced the instant the cursor
/// backs out of hideDistance after the pet was hiding. Never picked by the
/// weighted behaviour table — only <see cref="Behaviour.BehaviourEngine"/>
/// forces it directly, mirroring how <see cref="SleepingState"/> is entered.
/// </summary>
public sealed class EmergingState : OneShotStateBase
{
    public override PetStateId Id => PetStateId.Emerging;
    public override int Priority => 55;
    protected override string ClipName => "Emerge";
}

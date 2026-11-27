namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// The one-shot "coming back up" animation, forced the instant the cursor
/// backs out of the hide hitbox after the pet was hiding. Never picked by the
/// weighted behaviour table — only <see cref="Behaviour.BehaviourEngine"/>
/// forces it directly, mirroring how <see cref="SleepingState"/> is entered.
/// </summary>
public sealed class EmergingState : OneShotStateBase
{
    public override PetStateId Id => PetStateId.Emerging;
    public override int Priority => 55;
    protected override string ClipName => "Emerge";

    public override void Enter(PetContext context, StateParameters parameters)
    {
        context.Particles.EmitSplashBurst(0, 10, 7);

        // Almost every entry into this state interrupts a descent that never finished — the
        // cursor touched the hitbox and pulled straight back out. Start the ascent from the
        // depth actually reached rather than from the bottom, or the pet drops to fully
        // submerged for one frame before rising, which reads as a glitch at the very moment
        // the player is watching the boundary.
        if (SubmersionPose.DepthOf(context.Animation) is { } depth)
        {
            context.Animation.PlayAuthoritativeAt(ClipName, 1.0 - depth);
            return;
        }

        base.Enter(context, parameters);
    }
}

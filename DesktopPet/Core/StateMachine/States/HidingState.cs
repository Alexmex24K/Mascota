namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Plays "Submerge" once as a real time-driven animation (never picks a frame off live cursor
/// distance) and then just holds its last frame, submerged, for as long as the cursor stays
/// inside the fixed hide hitbox — <see cref="Behaviour.BehaviourEngine"/> is the only thing
/// that ever leaves this state, forcing <see cref="EmergingState"/> once the cursor backs off.
/// </summary>
public sealed class HidingState : IPetState
{
    private double _bubbleCooldown;

    public PetStateId Id => PetStateId.Hiding;
    public int Priority => 65;

    public void Enter(PetContext context, StateParameters parameters)
    {
        _bubbleCooldown = 0.6;
        context.Particles.EmitSplashBurst(0, 14, 6);

        // Coming straight back down out of a surfacing that never finished: carry the water line
        // across instead of restarting dry. Emerge runs surfaced-ward, so its progress read
        // backwards is exactly how deep the pet still is, which is where Submerge should resume.
        if (SubmersionPose.DepthOf(context.Animation) is { } depth)
        {
            context.Animation.PlayAuthoritativeAt("Submerge", depth);
            return;
        }

        context.Animation.PlayAuthoritative("Submerge");
    }

    public void Update(PetContext context, double deltaSeconds)
    {
        _bubbleCooldown -= deltaSeconds;
        if (_bubbleCooldown <= 0)
        {
            context.Particles.EmitBubble(0, 12);
            _bubbleCooldown = 0.7 + context.Random.NextDouble() * 0.9;
        }
    }

    public void Exit(PetContext context)
    {
    }

    /// <summary>Unbounded, the same trick Sleeping/fleeing use — only a forced transition ends this.</summary>
    public bool IsFinished(PetContext context) => false;
}

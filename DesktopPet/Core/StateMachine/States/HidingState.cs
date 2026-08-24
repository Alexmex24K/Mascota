namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Plays "Submerge" once as a real time-driven animation (never picks a frame off live cursor
/// distance) and then just holds its last frame, submerged, for as long as the cursor stays
/// inside the fixed hide hitbox — <see cref="Behaviour.BehaviourEngine"/> is the only thing
/// that ever leaves this state, forcing <see cref="EmergingState"/> once the cursor backs off.
/// </summary>
public sealed class HidingState : IPetState
{
    public PetStateId Id => PetStateId.Hiding;
    public int Priority => 65;

    public void Enter(PetContext context, StateParameters parameters)
    {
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
    }

    public void Exit(PetContext context)
    {
    }

    /// <summary>Unbounded, the same trick Sleeping/fleeing use — only a forced transition ends this.</summary>
    public bool IsFinished(PetContext context) => false;
}

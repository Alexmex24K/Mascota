using System;

namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Carries the pet in a straight line to the house button in the functions drawer, then holds it
/// there waiting to be faded out — being sent away shouldn't teleport it, it should look like it
/// went. The button hangs at the top of the screen, so this is a diagonal climb through the air
/// rather than a walk: the body is flown along the direct vector to the target with physics
/// switched off (<see cref="Physics.PhysicsBody.IsWeightless"/>), since gravity and the ground
/// line exist precisely to stop the pet from leaving the floor.
///
/// Like <see cref="SleepingState"/> and <see cref="HidingState"/> this never finishes on its own;
/// <see cref="UI.MainWindow"/> watches for arrival, plays the fade, and forces the way out.
/// </summary>
public sealed class GoingHomeState : IPetState
{
    /// <summary>
    /// How close to the target counts as arrived. Has to exceed a frame's worth of travel or the
    /// pet oscillates around the target forever, overshooting a little each tick and turning back.
    /// </summary>
    public const double ArrivalTolerance = 6.0;

    private double _targetX;
    private double _targetY;
    private bool _arrived;

    public PetStateId Id => PetStateId.GoingHome;

    /// <summary>Above every ambient behaviour and every proximity reaction — once it's heading home, nothing outbids it.</summary>
    public int Priority => 100;

    /// <summary>True once the pet has reached the house and is holding there, ready to be faded out.</summary>
    public bool HasArrived => _arrived;

    public void Enter(PetContext context, StateParameters parameters)
    {
        _targetX = parameters.TargetX;
        _targetY = parameters.TargetY;
        _arrived = false;

        var body = context.Body;
        body.IsWeightless = true;
        body.IsGrounded = false;
        body.VelocityX = 0;
        body.VelocityY = 0;
        body.DesiredVelocityX = 0;
        body.FacingDirection = _targetX >= body.X ? 1 : -1;

        // The idle clip is the octopus's floating pose — the right read for drifting up through
        // the air. Walk is a set of tentacles pushing against a floor that isn't there any more.
        context.Animation.PlayAuthoritative("Idle");
    }

    public void Update(PetContext context, double deltaSeconds)
    {
        if (_arrived)
        {
            return;
        }

        var body = context.Body;
        var dx = _targetX - body.X;
        var dy = _targetY - body.Y;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        var step = context.Settings.RunSpeed * deltaSeconds;

        if (distance <= ArrivalTolerance || step >= distance)
        {
            body.X = _targetX;
            body.Y = _targetY;
            _arrived = true;
            return;
        }

        body.X += dx / distance * step;
        body.Y += dy / distance * step;

        // Only re-aim the facing while there's still meaningful horizontal travel left; right at
        // the target dx dithers around zero and would flip the sprite back and forth.
        if (Math.Abs(dx) > 1)
        {
            body.FacingDirection = dx > 0 ? 1 : -1;
        }
    }

    public void Exit(PetContext context)
    {
        // Hands the body back to physics. Whatever comes next decides where it belongs — a return
        // from the house repositions it on the ground, while cancelling mid-flight simply lets it
        // fall from wherever it had got to.
        var body = context.Body;
        body.IsWeightless = false;
        body.DesiredVelocityX = 0;
        body.VelocityX = 0;
        body.VelocityY = 0;
    }

    /// <summary>Unbounded — MainWindow owns when the trip ends, not the clock.</summary>
    public bool IsFinished(PetContext context) => false;
}

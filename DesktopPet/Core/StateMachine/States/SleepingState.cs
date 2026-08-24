namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// Long, high-priority rest, entered only via <see cref="PetStateMachine.ForceTransition"/>
/// when the mouse has been still for too long, and exited the same way the
/// instant it moves again — it deliberately sits outside the normal
/// weighted behaviour table and priority gate.
/// </summary>
public sealed class SleepingState : TimedAmbientStateBase
{
    private const string SleepLoopClipName = "SleepLoop";

    public override PetStateId Id => PetStateId.Sleeping;
    public override int Priority => 60;
    protected override string ClipName => "Sleep";

    /// <summary>
    /// "Sleep" plays through its full 6-frame row once (non-looping); the instant it
    /// finishes, hand off to "SleepLoop" for the ongoing breathing bob. Checking
    /// CurrentClipName here means this only fires once — once SleepLoop is current,
    /// the condition no longer matches.
    /// </summary>
    public override void Update(PetContext context, double deltaSeconds)
    {
        base.Update(context, deltaSeconds);

        if (context.Animation.CurrentClipName == ClipName && !context.Animation.IsPlaying)
        {
            context.Animation.PlayAuthoritative(SleepLoopClipName);
        }
    }
}

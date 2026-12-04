namespace DesktopPet.Core.StateMachine.States;

/// <summary>
/// The restful default. Lowest priority — everything can interrupt it.
/// Music headphones are rendered seamlessly across all states via <see cref="Animation.SpriteAtlas.GetBitmap"/>.
/// </summary>
public sealed class IdleState : TimedAmbientStateBase
{
    public override PetStateId Id => PetStateId.Idle;
    public override int Priority => 0;
    protected override string ClipName => "Idle";
}
